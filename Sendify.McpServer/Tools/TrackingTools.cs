using System.ComponentModel;
using ModelContextProtocol.Server;
using Sendify.Domain.Tracking;
using Sendify.Tracking.Abstractions;

namespace Sendify.McpServer.Tools;

[McpServerToolType]
public sealed class TrackingTools(ITrackingFetchService trackingFetchService)
{
    [McpServerTool]
    [Description("Fetch shipment tracking information from DB Schenker public tracking by reference number. Returns structured sender/receiver, package details, shipment history, and per-package events.")]
    public Task<TrackingFetchResult> GetDbSchenkerTracking(
        [Description("DB Schenker tracking reference number, e.g. '1806290829' or 'VAN5022058'.")]
        string referenceNumber,
        [Description("Optional language_region format used by tracking page, default 'en-GB_GB'.")]
        string? languageRegion = null,
        CancellationToken cancellationToken = default)
    {
        // Tool layer stays thin on purpose: normalize tool args, delegate all behavior to tracking service.
        var request = new TrackingFetchRequest(
            ReferenceNumber: referenceNumber,
            LanguageRegion: string.IsNullOrWhiteSpace(languageRegion) ? "en-GB_GB" : languageRegion);

        return trackingFetchService.FetchAsync(request, cancellationToken);
    }
}
