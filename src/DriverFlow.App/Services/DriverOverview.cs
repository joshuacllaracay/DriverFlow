using DriverFlow.Core.Devices;
using DriverFlow.Core.Offers;
using DriverFlow.Core.Scanning;

namespace DriverFlow.App.Services;

/// <summary>What a scan showed about a driver that has no update to install.</summary>
public enum DriverStanding
{
    /// <summary>Not compared, or the comparison said nothing certain.</summary>
    Unknown,

    /// <summary>Microsoft's catalog has nothing newer for this model.</summary>
    UpToDate,

    /// <summary>Comes with Windows, and Windows Update keeps it current.</summary>
    BuiltIn,

    /// <summary>The maker does not publish this model's driver in Microsoft's catalog.</summary>
    NotListed,

    /// <summary>No newer version fits all the parts that belong together.</summary>
    IncompleteSet,
}

/// <summary>Sorts every device of a scan into one place, so that the dashboard and the results agree.</summary>
public sealed class DriverOverview
{
    private readonly Dictionary<string, DriverStanding> _standing = new(StringComparer.OrdinalIgnoreCase);

    public DriverOverview(ScanSnapshot? scan, DateOnly today)
    {
        if (scan is null) return;
        Older = DriverAge.FindOlder(scan.Devices, scan.Offers, today);
        Updates = [.. scan.Offers.Where(o => o.IsSelectable)];

        // A driver with a newer version, even one that DriverFlow does not install, is not up to date.
        var newer = scan.Offers.Where(o => o.Eligibility is not OfferEligibility.NoMatchingDevice).SelectMany(o => o.Targets).Select(t => t.Device.InstanceId);
        var elsewhere = newer.Concat(Older.SelectMany(o => o.Devices).Select(d => d.InstanceId)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var device in scan.Devices)
        {
            if (elsewhere.Contains(device.InstanceId) || !device.HasInstalledDriver || DeviceHealth.FromProblemCode(device.ProblemCode).NeedsAttention) continue;
            _standing[device.InstanceId] = IsBuiltIn(device) ? scan.Search?.HasUsableOffers == true ? DriverStanding.BuiltIn : DriverStanding.Unknown
                : scan.Catalog?.IsUpToDate(device) == true ? DriverStanding.UpToDate
                : scan.Catalog?.Checks.GetValueOrDefault(device.InstanceId)?.State switch
                {
                    Core.Catalog.CatalogState.NotListed => DriverStanding.NotListed,
                    Core.Catalog.CatalogState.IncompleteSet => DriverStanding.IncompleteSet,
                    _ => DriverStanding.Unknown,
                };
        }

        UpToDateCount = _standing.Values.Count(s => s is DriverStanding.UpToDate or DriverStanding.BuiltIn);
    }

    public IReadOnlyList<OlderDriver> Older { get; } = [];
    public IReadOnlyList<MatchedOffer> Updates { get; } = [];
    public int UpToDateCount { get; }
    public DriverStanding StandingOf(DeviceRecord device) => _standing.GetValueOrDefault(device.InstanceId);

    private static bool IsBuiltIn(DeviceRecord device) =>
        !device.UsesThirdPartyPackage || device.DriverProvider?.StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase) == true;
}
