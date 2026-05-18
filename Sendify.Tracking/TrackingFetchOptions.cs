namespace Sendify.Tracking;

public sealed class TrackingFetchOptions
{
    public const string SectionName = "TrackingFetch";

    public int TimeoutMs { get; set; } = 30000;
    public int RetryCount { get; set; } = 1;
    public int RetryDelayMs { get; set; } = 750;
}
