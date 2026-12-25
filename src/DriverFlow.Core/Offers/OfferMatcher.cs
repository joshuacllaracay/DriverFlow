using DriverFlow.Core.Catalog;
using DriverFlow.Core.Devices;

namespace DriverFlow.Core.Offers;

/// <summary>Matches offers to present devices by hardware or compatible ID through one index.</summary>
public sealed class OfferMatcher
{
    private readonly IReadOnlyList<DeviceRecord> _devices;
    private readonly Dictionary<string, List<DeviceRecord>> _byHardwareId = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<DeviceRecord>> _byCompatibleId = new(StringComparer.OrdinalIgnoreCase);

    public OfferMatcher(IEnumerable<DeviceRecord> devices)
    {
        _devices = [.. devices];
        foreach (var device in _devices)
        {
            Index(_byHardwareId, device.HardwareIds, device);
            Index(_byCompatibleId, device.CompatibleIds, device);
        }
    }

    /// <summary>
    /// Matches every distinct offer. Duplicates of the same identity are merged so that target IDs
    /// reported by separate results are all kept.
    /// </summary>
    public IReadOnlyList<MatchedOffer> Match(IEnumerable<DriverOffer> offers, IReadOnlySet<PackageIdentity> ignored)
    {
        var merged = new Dictionary<PackageIdentity, DriverOffer>();
        foreach (var offer in offers)
        {
            if (!offer.Identity.IsValid) continue;
            merged[offer.Identity] = merged.TryGetValue(offer.Identity, out var existing) ? Merge(existing, offer) : offer;
        }

        var fromWindows = merged.Values.Where(o => !o.Identity.IsCatalog).Select(o => MatchOne(o, ignored)).ToList();
        // Where Windows Update offers a package itself, its choice stands and the catalog is not needed.
        var served = fromWindows.Where(m => m.IsSelectable && m.Role != PackageRole.Extension)
            .SelectMany(m => m.Targets).Select(t => t.Device.InstanceId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return fromWindows
            .Concat(merged.Values.Where(o => o.Identity.IsCatalog).Select(o => MatchCatalog(o, served, ignored)).Where(m => m.Targets.Count > 0))
            .OrderBy(o => o.Importance)
            .ThenBy(o => o.Offer.Title, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(o => o.Identity)
            .ToList();
    }

    private MatchedOffer MatchOne(DriverOffer offer, IReadOnlySet<PackageIdentity> ignored)
    {
        var targets = FindTargets(offer);
        return new MatchedOffer
        {
            Offer = offer,
            Targets = targets,
            Role = PackageTypePolicy.RoleOf(offer),
            // An unreadable BrowseOnly flag must not promote a package into Update All.
            Importance = offer.BrowseOnly == false && !offer.IsOptionalDeployment
                ? OfferImportance.Recommended
                : OfferImportance.Optional,
            Eligibility = Decide(offer, targets, ignored),
        };
    }

    // A catalog package targets exactly the devices it would update. The rule already checks class and precision.
    private MatchedOffer MatchCatalog(DriverOffer offer, HashSet<string> served, IReadOnlySet<PackageIdentity> ignored)
    {
        List<DeviceMatch> targets = [.. _devices.Where(d => !served.Contains(d.InstanceId) && (CatalogRule.IsUpdateFor(offer, d) || CatalogRule.MayBeUpdateFor(offer, d)))
            .OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(d => d.InstanceId, StringComparer.OrdinalIgnoreCase)
            .Select(d => new DeviceMatch(d, MatchKind.HardwareId))];
        var type = PackageTypePolicy.Evaluate(offer, targets);
        return new MatchedOffer
        {
            Offer = offer,
            Targets = targets,
            Role = PackageTypePolicy.RoleOf(offer),
            Importance = OfferImportance.Optional,
            Eligibility = type != OfferEligibility.Eligible ? type
                : ignored.Contains(offer.Identity) ? OfferEligibility.Ignored
                : CatalogRule.IsStorage(offer.DriverClass) ? OfferEligibility.StorageDriver
                : OfferEligibility.Eligible,
        };
    }

    private static OfferEligibility Decide(DriverOffer offer, IReadOnlyList<DeviceMatch> targets, IReadOnlySet<PackageIdentity> ignored)
    {
        var type = PackageTypePolicy.Evaluate(offer, targets);
        if (type == OfferEligibility.Firmware) return type;
        if (offer.IsHidden) return OfferEligibility.HiddenByWindows;
        if (ignored.Contains(offer.Identity)) return OfferEligibility.Ignored;
        if (targets.Count == 0) return OfferEligibility.NoMatchingDevice;
        if (type != OfferEligibility.Eligible) return type;
        return IsAmbiguous(targets) ? OfferEligibility.AmbiguousMatch : OfferEligibility.Eligible;
    }

    // A compatible ID is generic by design. One that reaches several devices, or an ID shared by
    // devices of different classes, does not say which device the package is meant for.
    private static bool IsAmbiguous(IReadOnlyList<DeviceMatch> targets)
    {
        if (targets.Count == 1) return false;
        if (targets.Any(t => t.Kind == MatchKind.CompatibleId)) return true;
        return targets.Select(t => t.Device.ClassGuid).Where(g => g is not null).Distinct().Count() > 1;
    }

    private List<DeviceMatch> FindTargets(DriverOffer offer)
    {
        var found = new Dictionary<string, DeviceMatch>(StringComparer.OrdinalIgnoreCase);
        Collect(_byHardwareId, MatchKind.HardwareId);

        // Compatible IDs matter only when no device matches by hardware ID.
        if (found.Count == 0) Collect(_byCompatibleId, MatchKind.CompatibleId);
        return found.Values.OrderBy(m => m.Device.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(m => m.Device.InstanceId, StringComparer.OrdinalIgnoreCase).ToList();

        void Collect(Dictionary<string, List<DeviceRecord>> index, MatchKind kind)
        {
            foreach (var id in offer.TargetIds)
            {
                if (!index.TryGetValue(id.Trim(), out var devices)) continue;
                foreach (var device in devices) found.TryAdd(device.InstanceId, new DeviceMatch(device, kind));
            }
        }
    }

    // Where duplicates disagree, the more restrictive value wins.
    private static DriverOffer Merge(DriverOffer a, DriverOffer b) => a with
    {
        TargetIds = a.TargetIds.Union(b.TargetIds, StringComparer.OrdinalIgnoreCase).ToList(),
        BrowseOnly = a.BrowseOnly == b.BrowseOnly ? a.BrowseOnly : a.BrowseOnly == true || b.BrowseOnly == true ? true : null,
        DriverClass = Conflicting(a.DriverClass, b.DriverClass) ? null : a.DriverClass ?? b.DriverClass,
        IsOptionalDeployment = a.IsOptionalDeployment || b.IsOptionalDeployment,
        IsHidden = a.IsHidden || b.IsHidden,
        RequiresLicense = a.RequiresLicense || b.RequiresLicense,
        MayRequestInput = a.MayRequestInput || b.MayRequestInput,
        MayRequireRestart = a.MayRequireRestart || b.MayRequireRestart,
    };

    private static bool Conflicting(string? a, string? b) =>
        a is not null && b is not null && !string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static void Index(Dictionary<string, List<DeviceRecord>> index, IReadOnlyList<string> ids, DeviceRecord device)
    {
        foreach (var id in ids)
        {
            if (string.IsNullOrWhiteSpace(id)) continue;
            if (!index.TryGetValue(id, out var list)) index[id] = list = [];
            if (!list.Contains(device)) list.Add(device);
        }
    }
}
