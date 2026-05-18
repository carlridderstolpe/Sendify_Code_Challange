using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Playwright;
using Sendify.Domain.Tracking;
using Sendify.Tracking.Abstractions;

namespace Sendify.Tracking.Services;

public sealed partial class BrowserTrackingFetchService(
    ILogger<BrowserTrackingFetchService> logger,
    IOptions<TrackingFetchOptions> options) : ITrackingFetchService
{
    // "strategy" is returned to callers/logs so behavior can be traced if we later add more fetch implementations.
    private const string StrategyName = "playwright-browser";
    private const string TrackingPageBaseUrl = "https://mydsv.dsv.com/app/tracking-public/";
    private const string PublicApiPath = "/nges-portal/api/public/tracking/v1";
    private const int MaxRetryJitterMs = 250;

    public async Task<TrackingFetchResult> FetchAsync(TrackingFetchRequest request, CancellationToken cancellationToken = default)
    {
        // Normalize once and reuse so logs/results are consistent across retries.
        var normalizedReference = (request.ReferenceNumber ?? string.Empty).Trim();
        var correlationId = string.IsNullOrWhiteSpace(request.CorrelationId)
            ? Guid.NewGuid().ToString("n")
            : request.CorrelationId!;

        var fetchOptions = options.Value;
        // Per-request timeout override is supported for callers that need stricter SLA than global defaults.
        var timeoutMs = request.TimeoutMs ?? fetchOptions.TimeoutMs;
        var retryCount = Math.Max(0, fetchOptions.RetryCount);
        var retryDelayMs = Math.Max(0, fetchOptions.RetryDelayMs);

        using var logScope = logger.BeginScope(new Dictionary<string, object?>
        {
            ["correlationId"] = correlationId,
            ["referenceNumber"] = normalizedReference,
            ["strategy"] = StrategyName
        });

        if (string.IsNullOrWhiteSpace(normalizedReference))
        {
            return LogAndBuildFailure(
                normalizedReference,
                TrackingFetchErrorCode.InvalidReferenceNumber,
                "Reference number is required.",
                correlationId);
        }

        for (var attempt = 0; attempt <= retryCount; attempt++)
        {
            var isLastAttempt = attempt == retryCount;
            var attemptResult = await ExecuteAttemptAsync(
                normalizedReference,
                request.LanguageRegion,
                timeoutMs,
                correlationId,
                cancellationToken);

            if (attemptResult.Success)
            {
                return attemptResult;
            }

            if (isLastAttempt || !ShouldRetry(attemptResult.ErrorCode))
            {
                return attemptResult;
            }

            // Retry is intentionally limited to transient categories (see ShouldRetry).
            logger.LogWarning(
                "Retrying tracking fetch due to transient failure. attempt={Attempt} maxAttempts={MaxAttempts} errorCode={ErrorCode}",
                attempt + 1,
                retryCount + 1,
                attemptResult.ErrorCode);

            if (retryDelayMs > 0)
            {
                var delayWithJitterMs = retryDelayMs + Random.Shared.Next(0, MaxRetryJitterMs + 1);
                await Task.Delay(delayWithJitterMs, cancellationToken);
            }
        }

        return BuildFailure(
            normalizedReference,
            TrackingFetchErrorCode.Unknown,
            "Tracking fetch loop exited unexpectedly.",
            correlationId);
    }

    private async Task<TrackingFetchResult> ExecuteAttemptAsync(
        string normalizedReference,
        string languageRegion,
        int timeoutMs,
        string correlationId,
        CancellationToken cancellationToken)
    {
        // Playwright resources are opened per attempt and always closed in finally.
        IPlaywright? playwright = null;
        IBrowser? browser = null;
        IBrowserContext? context = null;
        IPage? page = null;

        int? capturedStatus = null;
        var captchaHeaderDetected = false;
        var browserStarted = false;
        var navigationStarted = false;

        try
        {
            playwright = await Playwright.CreateAsync();
            browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });
            context = await browser.NewContextAsync(new BrowserNewContextOptions { Locale = "en-GB" });
            page = await context.NewPageAsync();
            browserStarted = true;

            page.Response += async (_, response) =>
            {
                // We only classify status/challenge from the tracking API response, not unrelated assets.
                if (!response.Url.Contains(PublicApiPath, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                capturedStatus = response.Status;
                var headers = await response.AllHeadersAsync();

                if (headers.Keys.Any(k => k.Contains("captcha", StringComparison.OrdinalIgnoreCase)))
                {
                    captchaHeaderDetected = true;
                }

            };

            var url = BuildTrackingUrl(normalizedReference, languageRegion);
            logger.LogInformation("Navigating to tracking page: {TrackingUrl}", url);

            navigationStarted = true;
            await page.GotoAsync(url, new PageGotoOptions
            {
                Timeout = timeoutMs,
                WaitUntil = WaitUntilState.NetworkIdle
            });

            // Give dynamic tables time to render before selector-based extraction.
            await page.WaitForTimeoutAsync(5000);

            // Distinguish anti-bot challenge from pure rate limit for clearer caller behavior.
            if (TryClassifyChallengeOrRateLimit(
                    normalizedReference,
                    correlationId,
                    capturedStatus,
                    captchaHeaderDetected,
                    out var challengeOrRateLimitResult))
            {
                return challengeOrRateLimitResult;
            }

            if (TryClassifyHttpStatusFailure(
                    normalizedReference,
                    correlationId,
                    capturedStatus,
                    captchaHeaderDetected,
                    out var statusFailureResult))
            {
                return statusFailureResult;
            }

            var parsedData = await ParseDomAsync(page, normalizedReference);
            if (parsedData is null || parsedData.Packages.Count == 0)
            {
                // Empty parsed payload can mean either "not found" or a page shape drift.
                var notFoundOnPage = await IsShipmentNotFoundOnPageAsync(page);
                var errorCode = capturedStatus == 404 || notFoundOnPage
                    ? TrackingFetchErrorCode.NotFound
                    : TrackingFetchErrorCode.UnexpectedPageShape;
                var message = capturedStatus == 404
                    ? "Tracking reference not found."
                    : errorCode == TrackingFetchErrorCode.NotFound
                        ? "Tracking reference not found."
                        : "Page loaded, but expected tracking elements were not present.";

                logger.LogWarning(
                    "Tracking fetch failed: {ErrorCode}. status={StatusCode}",
                    errorCode,
                    capturedStatus);

                return BuildFailure(
                    normalizedReference,
                    errorCode,
                    message,
                    correlationId,
                    capturedStatus,
                    captchaHeaderDetected);
            }

            return new TrackingFetchResult
            {
                CorrelationId = correlationId,
                Success = true,
                Strategy = StrategyName,
                ReferenceNumber = normalizedReference,
                HttpStatusCode = capturedStatus,
                CaptchaHeaderDetected = captchaHeaderDetected,
                FetchedAtUtc = DateTimeOffset.UtcNow,
                ParsedData = parsedData
            };
        }
        catch (TimeoutException ex)
        {
            logger.LogWarning(ex, "Tracking fetch timed out");
            return BuildFailure(normalizedReference, TrackingFetchErrorCode.Timeout, ex.Message, correlationId);
        }
        catch (PlaywrightException ex)
        {
            var mappedCode = MapPlaywrightException(ex, browserStarted, navigationStarted);
            logger.LogError(ex, "Playwright failure mapped to {ErrorCode}", mappedCode);
            return BuildFailure(normalizedReference, mappedCode, ex.Message, correlationId, capturedStatus, captchaHeaderDetected);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Unknown fetch failure");
            return BuildFailure(normalizedReference, TrackingFetchErrorCode.Unknown, ex.Message, correlationId, capturedStatus, captchaHeaderDetected);
        }
        finally
        {
            if (page is not null) await page.CloseAsync();
            if (context is not null) await context.CloseAsync();
            if (browser is not null) await browser.CloseAsync();
            playwright?.Dispose();
        }
    }

    private async Task<ShipmentTrackingData?> ParseDomAsync(IPage page, string referenceNumber)
    {
        // Parser is intentionally based on stable data-test attributes instead of visual text/positions.
        const string script = """
        (() => {
          const text = (sel, root = document) => {
            const el = root.querySelector(sel);
            return el && el.textContent ? el.textContent.trim() : null;
          };
          const q = (sel, root = document) => Array.from(root.querySelectorAll(sel));

          const shipment = {
            referenceNumber: null,
            shipperPlace: text('[data-test="shipper_place_value"]'),
            consigneePlace: text('[data-test="consignee_place_value"]'),
            collectFrom: text('[data-test="collect_from_value"]'),
            deliverTo: text('[data-test="deliver_to_value"]'),
            numberOfPieces: text('[data-test="number_of_pieces_value"]'),
            totalWeight: text('[data-test="total_weight_value"]'),
            totalVolume: text('[data-test="total_volume_value"]'),
            shipmentEta: text('[data-test="shipment_eta_value"]'),
            scheduledDeparture: text('[data-test="scheduled_departure_value"]'),
            agreedDeliveryDate: text('[data-test="agreed_delivery_date_value"]'),
            estimatedDeliveryDate: text('[data-test="estimated_delivery_date_value"]'),
            loadingMeters: text('[data-test="loading_meters_value"]')
          };

          const historyRows = q('td[data-test^="shipment_status_history_event_"]');
          const shipmentHistory = historyRows.map((eventCell) => {
            const key = eventCell.getAttribute('data-test') || '';
            const idx = key.split('_').slice(-2, -1)[0];
            return {
              event: eventCell.textContent?.trim() || null,
              location: text(`[data-test="shipment_status_history_location_${idx}_value"]`),
              dateTimeRaw: text(`[data-test="shipment_status_history_date_${idx}_value"]`),
              reason: text(`[data-test="shipment_status_history_reasons_${idx}_value"]`)
            };
          });

          const packageRows = q('span[data-test^="package_id_"][data-test$="_value"]');
          const packageCards = packageRows.map((idEl) => {
            const packageIdRaw = idEl.textContent?.trim() || null;
            const idx = (idEl.getAttribute('data-test') || '').split('_')[2] || '';
            const row = idEl.closest('tr');
            const accordion = idEl.closest('es-accordion');

            const events = accordion
              ? q('mat-row.cdk-row', accordion).map((er) => {
                  const cells = er.querySelectorAll('mat-cell');
                  return {
                    event: cells[0]?.textContent?.trim() || null,
                    country: cells[1]?.textContent?.trim() || null,
                    location: cells[2]?.textContent?.trim() || null,
                    dateTimeRaw: cells[3]?.textContent?.trim() || null
                  };
                })
              : [];

            return {
              packageIdRaw,
              latestEvent: row ? text(`[data-test="event_${idx}_value"]`, row) : null,
              latestCountry: row ? text(`[data-test="country_${idx}_value"]`, row) : null,
              latestCity: row ? text(`[data-test="city_${idx}_value"]`, row) : null,
              latestDateTimeRaw: row ? text(`[data-test="date_${idx}_value"]`, row) : null,
              weight: row ? text(`[data-test="weight_${idx}_value"]`, row) : null,
              dimensions: row ? text(`[data-test="dimensions_${idx}_value"]`, row) : null,
              pieceCount: row ? text(`[data-test="piece_count_${idx}_value"]`, row) : null,
              events
            };
          });

          return { shipment, shipmentHistory, packageCards };
        })();
        """;

        var domRaw = await page.EvaluateAsync<JsonElement>(script);

        if (!domRaw.TryGetProperty("packageCards", out var packagesElement) || packagesElement.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var shipmentInfo = BuildShipmentInfo(domRaw, referenceNumber);

        var shipmentHistory = BuildShipmentHistory(domRaw);
        var packages = new List<PackageInfo>();
        var timelines = new List<PackageTimeline>();

        foreach (var packageEl in packagesElement.EnumerateArray())
        {
            var packageId = NormalizePackageId(packageEl.GetPropertyOrNull("packageIdRaw"));
            if (string.IsNullOrWhiteSpace(packageId))
            {
                // Ignore malformed rows rather than failing the whole shipment parse.
                continue;
            }

            packages.Add(new PackageInfo
            {
                PackageId = packageId,
                LatestEvent = packageEl.GetPropertyOrNull("latestEvent"),
                LatestCountry = packageEl.GetPropertyOrNull("latestCountry"),
                LatestCity = packageEl.GetPropertyOrNull("latestCity"),
                LatestDateTimeRaw = packageEl.GetPropertyOrNull("latestDateTimeRaw"),
                Weight = packageEl.GetPropertyOrNull("weight"),
                Dimensions = packageEl.GetPropertyOrNull("dimensions"),
                PieceCount = ParseInteger(packageEl.GetPropertyOrNull("pieceCount"))
            });

            var events = new List<TrackingEvent>();
            if (packageEl.TryGetProperty("events", out var eventsEl) && eventsEl.ValueKind == JsonValueKind.Array)
            {
                // Event order is preserved from UI table order (most recent/oldest depends on upstream view).
                foreach (var evt in eventsEl.EnumerateArray())
                {
                    events.Add(new TrackingEvent
                    {
                        Event = evt.GetPropertyOrNull("event"),
                        Country = evt.GetPropertyOrNull("country"),
                        Location = evt.GetPropertyOrNull("location"),
                        DateTimeRaw = evt.GetPropertyOrNull("dateTimeRaw")
                    });
                }
            }

            timelines.Add(new PackageTimeline
            {
                PackageId = packageId,
                Events = events
            });
        }

        return new ShipmentTrackingData
        {
            Shipment = shipmentInfo,
            Packages = packages,
            PackageHistories = timelines,
            ShipmentHistory = shipmentHistory
        };
    }

    private static ShipmentInfo BuildShipmentInfo(JsonElement domRaw, string referenceNumber)
    {
        if (!domRaw.TryGetProperty("shipment", out var shipmentRaw) || shipmentRaw.ValueKind != JsonValueKind.Object)
        {
            // Return object with reference so callers still get identity even on partial parse.
            return new ShipmentInfo { ReferenceNumber = referenceNumber };
        }

        return new ShipmentInfo
        {
            ReferenceNumber = referenceNumber,
            Sender = ParseParty(shipmentRaw.GetPropertyOrNull("shipperPlace")),
            Receiver = ParseParty(shipmentRaw.GetPropertyOrNull("consigneePlace")),
            CollectFrom = shipmentRaw.GetPropertyOrNull("collectFrom"),
            DeliverTo = shipmentRaw.GetPropertyOrNull("deliverTo"),
            ShipmentEta = shipmentRaw.GetPropertyOrNull("shipmentEta"),
            ScheduledDeparture = shipmentRaw.GetPropertyOrNull("scheduledDeparture"),
            AgreedDeliveryDate = shipmentRaw.GetPropertyOrNull("agreedDeliveryDate"),
            EstimatedDeliveryDate = shipmentRaw.GetPropertyOrNull("estimatedDeliveryDate"),
            TotalWeight = shipmentRaw.GetPropertyOrNull("totalWeight"),
            TotalVolume = shipmentRaw.GetPropertyOrNull("totalVolume"),
            LoadingMeters = shipmentRaw.GetPropertyOrNull("loadingMeters"),
            PieceCount = ParseInteger(shipmentRaw.GetPropertyOrNull("numberOfPieces"))
        };
    }

    private static List<TrackingEvent> BuildShipmentHistory(JsonElement domRaw)
    {
        var history = new List<TrackingEvent>();
        if (!domRaw.TryGetProperty("shipmentHistory", out var historyRaw) || historyRaw.ValueKind != JsonValueKind.Array)
        {
            // Missing history is valid for early shipment states.
            return history;
        }

        foreach (var evt in historyRaw.EnumerateArray())
        {
            history.Add(new TrackingEvent
            {
                Event = evt.GetPropertyOrNull("event"),
                Location = evt.GetPropertyOrNull("location"),
                DateTimeRaw = evt.GetPropertyOrNull("dateTimeRaw"),
                Reason = evt.GetPropertyOrNull("reason")
            });
        }

        return history;
    }

    private static string? NormalizePackageId(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        // Prefer the trailing token because labels often prefix the actual ID text.
        var trimmed = raw.Trim();
        var suffix = Regex.Match(trimmed, @"([A-Za-z0-9-]{8,})$");
        if (suffix.Success)
        {
            return suffix.Groups[1].Value;
        }

        var any = Regex.Match(trimmed, @"[A-Za-z0-9-]{8,}");
        return any.Success ? any.Value : trimmed;
    }

    private static PartyInfo ParseParty(string? coupled)
    {
        if (string.IsNullOrWhiteSpace(coupled))
        {
            return new PartyInfo();
        }

        // UI often emits "Name - Address" in one string; split when that pattern exists.
        var value = coupled.Trim();
        var splitDash = value.Split(" - ", 2, StringSplitOptions.TrimEntries);
        if (splitDash.Length == 2)
        {
            return new PartyInfo
            {
                Name = EmptyToNull(splitDash[0]),
                Address = EmptyToNull(splitDash[1])
            };
        }

        return new PartyInfo
        {
            Name = null,
            Address = value
        };
    }

    private static string? EmptyToNull(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private static int? ParseInteger(string? rawValue)
    {
        if (string.IsNullOrWhiteSpace(rawValue))
        {
            return null;
        }

        // Numeric fields may include units/text; extract first digit group instead of strict parsing.
        return int.TryParse(Regex.Match(rawValue, @"\d+").Value, out var parsed) ? parsed : null;
    }

    private static TrackingFetchResult BuildFailure(
        string referenceNumber,
        TrackingFetchErrorCode code,
        string message,
        string correlationId,
        int? httpStatusCode = null,
        bool captchaHeaderDetected = false)
    {
        // Centralized failure object creation keeps error payload shape consistent across all paths.
        return new TrackingFetchResult
        {
            CorrelationId = correlationId,
            Success = false,
            Strategy = StrategyName,
            ReferenceNumber = referenceNumber,
            ErrorCode = code,
            ErrorMessage = message,
            HttpStatusCode = httpStatusCode,
            CaptchaHeaderDetected = captchaHeaderDetected,
            FetchedAtUtc = DateTimeOffset.UtcNow
        };
    }

    private TrackingFetchResult LogAndBuildFailure(string referenceNumber, TrackingFetchErrorCode code, string message, string correlationId)
    {
        logger.LogWarning(
            "Tracking fetch failed: {ErrorCode}. reference={ReferenceNumber} strategy={Strategy}. message={Message}",
            code,
            referenceNumber,
            StrategyName,
            message);

        return BuildFailure(referenceNumber, code, message, correlationId);
    }

    private static bool ShouldRetry(TrackingFetchErrorCode errorCode)
    {
        return errorCode is TrackingFetchErrorCode.Timeout
            or TrackingFetchErrorCode.NavigationFailed
            or TrackingFetchErrorCode.ServiceUnavailable
            or TrackingFetchErrorCode.UpstreamUnavailable
            or TrackingFetchErrorCode.Unknown;
    }

    private bool TryClassifyChallengeOrRateLimit(
        string normalizedReference,
        string correlationId,
        int? capturedStatus,
        bool captchaHeaderDetected,
        out TrackingFetchResult failureResult)
    {
        failureResult = default!;
        if (!captchaHeaderDetected && capturedStatus != 429)
        {
            return false;
        }

        var errorCode = captchaHeaderDetected
            ? TrackingFetchErrorCode.BlockedByAntiBot
            : TrackingFetchErrorCode.RateLimited;
        var errorMessage = errorCode == TrackingFetchErrorCode.RateLimited
            ? "Tracking request was rate limited by upstream."
            : "Tracking request was challenged by anti-bot protection.";

        logger.LogWarning(
            "Tracking fetch failed: {ErrorCode}. status={StatusCode} captcha={CaptchaHeader}",
            errorCode,
            capturedStatus,
            captchaHeaderDetected);

        failureResult = BuildFailure(
            normalizedReference,
            errorCode,
            errorMessage,
            correlationId,
            capturedStatus,
            captchaHeaderDetected);

        return true;
    }

    private static bool TryClassifyHttpStatusFailure(
        string normalizedReference,
        string correlationId,
        int? capturedStatus,
        bool captchaHeaderDetected,
        out TrackingFetchResult failureResult)
    {
        failureResult = default!;
        if (capturedStatus == 403)
        {
            failureResult = BuildFailure(
                normalizedReference,
                TrackingFetchErrorCode.AccessDenied,
                "Tracking request was denied by upstream (403).",
                correlationId,
                capturedStatus,
                captchaHeaderDetected);
            return true;
        }

        if (capturedStatus is >= 500 and <= 599)
        {
            failureResult = BuildFailure(
                normalizedReference,
                TrackingFetchErrorCode.ServiceUnavailable,
                $"Tracking upstream returned server error ({capturedStatus}).",
                correlationId,
                capturedStatus,
                captchaHeaderDetected);
            return true;
        }

        return false;
    }

    private static TrackingFetchErrorCode MapPlaywrightException(
        PlaywrightException exception,
        bool browserStarted,
        bool navigationStarted)
    {
        // Use execution phase + message fingerprints to produce actionable infrastructure errors.
        var message = exception.Message ?? string.Empty;
        var lower = message.ToLowerInvariant();

        if (!browserStarted)
        {
            return TrackingFetchErrorCode.BrowserStartupFailed;
        }

        if (lower.Contains("net::")
            || lower.Contains("dns")
            || lower.Contains("name not resolved")
            || lower.Contains("connection refused")
            || lower.Contains("connection reset")
            || lower.Contains("ssl")
            || lower.Contains("tls"))
        {
            return TrackingFetchErrorCode.NavigationFailed;
        }

        return navigationStarted
            ? TrackingFetchErrorCode.UpstreamUnavailable
            : TrackingFetchErrorCode.BrowserStartupFailed;
    }

    private static async Task<bool> IsShipmentNotFoundOnPageAsync(IPage page)
    {
        // Detect human-facing "not found" UX states when HTTP status is not explicit.
        const string script = """
        (() => {
          const lower = (s) => (s || '').toLowerCase();

          const notFoundSelectors = [
            '[data-test*="no_result"]',
            '[data-test*="not_found"]',
            '[data-test*="no_shipment"]',
            '[data-test*="no_reference"]',
            '[data-test*="error_message"]'
          ];

          for (const sel of notFoundSelectors) {
            const nodes = Array.from(document.querySelectorAll(sel));
            for (const node of nodes) {
              const text = lower(node.textContent || '');
              if (text.length > 0) {
                return true;
              }
            }
          }

          const bodyText = lower(document.body?.innerText || '');
          const phrases = [
            'no shipment found',
            'shipment not found',
            'reference not found',
            'no result found',
            'no results found',
            'no tracking information'
          ];

          return phrases.some((phrase) => bodyText.includes(phrase));
        })();
        """;

        return await page.EvaluateAsync<bool>(script);
    }

    private static string BuildTrackingUrl(string referenceNumber, string languageRegion)
    {
        // Inputs are escaped to avoid malformed query strings from caller-provided values.
        return $"{TrackingPageBaseUrl}?language_region={Uri.EscapeDataString(languageRegion)}&refNumber={Uri.EscapeDataString(referenceNumber)}";
    }

}

file static class JsonElementExtensions
{
    public static string? GetPropertyOrNull(this JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var prop) || prop.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return prop.ValueKind == JsonValueKind.String ? prop.GetString() : prop.ToString();
    }
}
