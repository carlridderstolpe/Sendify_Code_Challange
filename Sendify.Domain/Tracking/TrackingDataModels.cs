namespace Sendify.Domain.Tracking;

public sealed record ShipmentTrackingData
{
    public ShipmentInfo Shipment { get; init; } = new();
    public IReadOnlyList<TrackingEvent> ShipmentHistory { get; init; } = [];
    public IReadOnlyList<PackageInfo> Packages { get; init; } = [];
    public IReadOnlyList<PackageTimeline> PackageHistories { get; init; } = [];
}

public sealed record ShipmentInfo
{
    public string? ReferenceNumber { get; init; }
    public PartyInfo Sender { get; init; } = new();
    public PartyInfo Receiver { get; init; } = new();
    public string? CollectFrom { get; init; }
    public string? DeliverTo { get; init; }
    public string? ShipmentEta { get; init; }
    public string? ScheduledDeparture { get; init; }
    public string? AgreedDeliveryDate { get; init; }
    public string? EstimatedDeliveryDate { get; init; }
    public string? TotalWeight { get; init; }
    public string? TotalVolume { get; init; }
    public string? LoadingMeters { get; init; }
    public int? PieceCount { get; init; }
}

public sealed record PartyInfo
{
    public string? Name { get; init; }
    public string? Address { get; init; }
}

public sealed record PackageInfo
{
    public string PackageId { get; init; } = string.Empty;
    public string? LatestEvent { get; init; }
    public string? LatestCountry { get; init; }
    public string? LatestCity { get; init; }
    public string? LatestDateTimeRaw { get; init; }
    public string? Weight { get; init; }
    public string? Dimensions { get; init; }
    public int? PieceCount { get; init; }
}

public sealed record PackageTimeline
{
    public string PackageId { get; init; } = string.Empty;
    public IReadOnlyList<TrackingEvent> Events { get; init; } = [];
}

public sealed record TrackingEvent
{
    public string? Event { get; init; }
    public string? Location { get; init; }
    public string? Country { get; init; }
    public string? DateTimeRaw { get; init; }
    public string? Reason { get; init; }
}
