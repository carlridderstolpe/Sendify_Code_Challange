using Sendify.Domain.Tracking;
using Sendify.McpServer.Tools;
using Sendify.Tracking.Abstractions;

namespace Sendify.McpServer.Tests;

public sealed class TrackingToolsTests
{
    [Fact]
    public async Task GetDbSchenkerTracking_UsesDefaultLanguageRegion_WhenMissing()
    {
        var service = new FakeTrackingFetchService();
        var tool = new TrackingTools(service);

        await tool.GetDbSchenkerTracking("1806290829", null, CancellationToken.None);

        Assert.NotNull(service.LastRequest);
        Assert.Equal("en-GB_GB", service.LastRequest!.LanguageRegion);
    }

    [Fact]
    public async Task GetDbSchenkerTracking_PassesReferenceToService()
    {
        var service = new FakeTrackingFetchService();
        var tool = new TrackingTools(service);

        await tool.GetDbSchenkerTracking("VAN5022058", "en-GB_GB", CancellationToken.None);

        Assert.NotNull(service.LastRequest);
        Assert.Equal("VAN5022058", service.LastRequest!.ReferenceNumber);
    }

    private sealed class FakeTrackingFetchService : ITrackingFetchService
    {
        public TrackingFetchRequest? LastRequest { get; private set; }

        public Task<TrackingFetchResult> FetchAsync(TrackingFetchRequest request, CancellationToken cancellationToken = default)
        {
            LastRequest = request;
            return Task.FromResult(new TrackingFetchResult
            {
                CorrelationId = "test",
                Success = true,
                Strategy = "fake",
                ReferenceNumber = request.ReferenceNumber,
                ParsedData = new ShipmentTrackingData()
            });
        }
    }
}
