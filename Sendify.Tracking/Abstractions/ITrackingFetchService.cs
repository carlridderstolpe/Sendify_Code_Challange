using Sendify.Domain.Tracking;

namespace Sendify.Tracking.Abstractions;

public interface ITrackingFetchService
{
    Task<TrackingFetchResult> FetchAsync(TrackingFetchRequest request, CancellationToken cancellationToken = default);
}
