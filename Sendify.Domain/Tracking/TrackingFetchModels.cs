namespace Sendify.Domain.Tracking;

public sealed record TrackingFetchRequest(
    string ReferenceNumber,
    string LanguageRegion = "en-GB_GB",
    int? TimeoutMs = null,
    string? CorrelationId = null);

public enum TrackingFetchErrorCode
{
    None = 0,
    NotFound,
    InvalidReferenceNumber,
    BlockedByAntiBot,
    RateLimited,
    AccessDenied,
    ServiceUnavailable,
    BrowserStartupFailed,
    NavigationFailed,
    UnexpectedPageShape,
    UpstreamUnavailable,
    ParseError,
    Timeout,
    Unknown
}

public sealed record TrackingFetchResult
{
    public string CorrelationId { get; init; } = string.Empty;
    public bool Success { get; init; }
    public string Strategy { get; init; } = string.Empty;
    public string ReferenceNumber { get; init; } = string.Empty;
    public TrackingFetchErrorCode ErrorCode { get; init; } = TrackingFetchErrorCode.None;
    public string? ErrorMessage { get; init; }
    public int? HttpStatusCode { get; init; }
    public bool CaptchaHeaderDetected { get; init; }
    public DateTimeOffset FetchedAtUtc { get; init; }
    public ShipmentTrackingData? ParsedData { get; init; }
}
