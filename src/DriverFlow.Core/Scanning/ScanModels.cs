using DriverFlow.Core.Catalog;
using DriverFlow.Core.Devices;
using DriverFlow.Core.Offers;

namespace DriverFlow.Core.Scanning;

public enum SearchStatus
{
    NotRequested,
    Succeeded,
    Partial,
    Cancelled,
    Offline,
    AccessDenied,
    BlockedByPolicy,
    ServiceUnavailable,
    Failed,
}

/// <summary>Outcome of asking an update source. An empty success is distinct from every failure.</summary>
public sealed record OfferSearchResult
{
    public required SearchStatus Status { get; init; }
    public required string Source { get; init; }
    public IReadOnlyList<DriverOffer> Offers { get; init; } = [];
    public int? HResult { get; init; }

    /// <summary>What was left out, when <see cref="Status"/> is <see cref="SearchStatus.Partial"/>.</summary>
    public string? Limitation { get; init; }
    public bool HasUsableOffers => Status is SearchStatus.Succeeded or SearchStatus.Partial;
}

public sealed record InventoryResult(IReadOnlyList<DeviceRecord> Devices, int UnreadableDevices);

public interface IDeviceInventory
{
    /// <summary>Reads present devices from this PC. Never uses the network.</summary>
    Task<InventoryResult> ReadAsync(CancellationToken cancellationToken);
}

/// <summary>The update service Windows is set up to use.</summary>
public interface IDriverOfferSource
{
    string Name { get; }
    Task<OfferSearchResult> SearchAsync(CancellationToken cancellationToken);
}

public enum ScanStage
{
    ReadingDevices,
    SearchingOnline,

    /// <summary>Windows Update has answered. The catalog is still being compared.</summary>
    ComparingCatalog,
    Matching,
    Finished,
}

public sealed record ScanSnapshot
{
    public required long ScanId { get; init; }
    public required ScanStage Stage { get; init; }
    public IReadOnlyList<DeviceRecord> Devices { get; init; } = [];
    public int UnreadableDevices { get; init; }
    public IReadOnlyList<MatchedOffer> Offers { get; init; } = [];
    public OfferSearchResult? Search { get; init; }

    /// <summary>Null when the catalog was not asked.</summary>
    public CatalogResult? Catalog { get; init; }

    /// <summary>Why the catalog was left out although it is switched on.</summary>
    public string? CatalogBlocked { get; init; }
    public TimeSpan? CatalogDuration { get; init; }
    public TimeSpan? InventoryDuration { get; init; }
    public TimeSpan? SearchDuration { get; init; }
    public DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset? FinishedAt { get; init; }
    public string? InventoryError { get; init; }
}
