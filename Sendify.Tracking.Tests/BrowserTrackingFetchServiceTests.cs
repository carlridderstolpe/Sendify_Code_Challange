using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Sendify.Domain.Tracking;
using Sendify.Tracking;
using Sendify.Tracking.Services;

namespace Sendify.Tracking.Tests;

public sealed class BrowserTrackingFetchServiceTests
{
    [Fact]
    public async Task FetchAsync_ReturnsInvalidReference_WhenReferenceIsMissing()
    {
        var service = CreateService();

        var result = await service.FetchAsync(new TrackingFetchRequest(""));

        Assert.False(result.Success);
        Assert.Equal(TrackingFetchErrorCode.InvalidReferenceNumber, result.ErrorCode);
        Assert.NotEmpty(result.CorrelationId);
    }

    [Fact]
    public async Task FetchAsync_UsesProvidedCorrelationId()
    {
        var service = CreateService();
        const string correlationId = "test-correlation-id";

        var result = await service.FetchAsync(new TrackingFetchRequest("", CorrelationId: correlationId));

        Assert.Equal(correlationId, result.CorrelationId);
    }

    [Fact]
    public async Task FetchAsync_LiveReference_ReturnsStructuredData()
    {
        // Test config precedence: environment variable overrides appsettings.Test.json.
        var settings = LoadLiveTestSettings();
        var liveTestEnabled = ResolveBoolOverride("ENABLE_LIVE_TRACKING_TEST", settings.Enabled);

        if (!liveTestEnabled)
        {
            return;
        }

        var trackingReference = ResolveStringOverride("TRACKING_REFERENCE", settings.ReferenceNumber);
        if (string.IsNullOrWhiteSpace(trackingReference))
        {
            Assert.Fail("Tracking reference is required when live test is enabled. Set TrackingLiveTest:ReferenceNumber or TRACKING_REFERENCE.");
        }

        var languageRegion = ResolveStringOverride("TRACKING_LANGUAGE_REGION", settings.LanguageRegion) ?? "en-GB_GB";
        var service = CreateService(settings);
        var result = await service.FetchAsync(new TrackingFetchRequest(trackingReference, languageRegion));

        Assert.True(result.Success);
        Assert.NotNull(result.ParsedData);
        Assert.NotEmpty(result.ParsedData!.Packages);
    }

    private static BrowserTrackingFetchService CreateService(TrackingLiveTestSettings? settings = null)
    {
        var resolvedSettings = settings ?? new TrackingLiveTestSettings();

        var options = Options.Create(new TrackingFetchOptions
        {
            TimeoutMs = resolvedSettings.TimeoutMs,
            RetryCount = resolvedSettings.RetryCount,
            RetryDelayMs = resolvedSettings.RetryDelayMs
        });

        return new BrowserTrackingFetchService(
            NullLogger<BrowserTrackingFetchService>.Instance,
            options);
    }

    private static TrackingLiveTestSettings LoadLiveTestSettings()
    {
        var configuration = new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.Test.json", optional: true)
            .Build();

        return configuration.GetSection("TrackingLiveTest").Get<TrackingLiveTestSettings>() ?? new TrackingLiveTestSettings();
    }

    private static bool ResolveBoolOverride(string variableName, bool fallback)
    {
        var raw = Environment.GetEnvironmentVariable(variableName);
        return bool.TryParse(raw, out var parsed) ? parsed : fallback;
    }

    private static string? ResolveStringOverride(string variableName, string? fallback)
    {
        var raw = Environment.GetEnvironmentVariable(variableName);
        return string.IsNullOrWhiteSpace(raw) ? fallback : raw.Trim();
    }
}

public sealed class TrackingLiveTestSettings
{
    public bool Enabled { get; init; }
    public string? ReferenceNumber { get; init; }
    public string LanguageRegion { get; init; } = "en-GB_GB";
    public int TimeoutMs { get; init; } = 5000;
    public int RetryCount { get; init; }
    public int RetryDelayMs { get; init; }
}
