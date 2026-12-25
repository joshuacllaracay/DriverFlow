using DriverFlow.Core.Offers;

namespace DriverFlow.Core.Selection;

public enum SelectionMode
{
    Single,
    Selected,
    All,
}

public sealed record SelectionRequest
{
    public required SelectionMode Mode { get; init; }

    /// <summary>The row whose button was pressed. Used only by <see cref="SelectionMode.Single"/>.</summary>
    public PackageIdentity? Single { get; init; }

    /// <summary>Checked packages across all filters. Used only by <see cref="SelectionMode.Selected"/>.</summary>
    public IReadOnlySet<PackageIdentity> Checked { get; init; } = new HashSet<PackageIdentity>();

    /// <summary>Packages the current filter shows. Affects hidden markers only, never membership.</summary>
    public IReadOnlySet<PackageIdentity>? Visible { get; init; }

    /// <summary>Explicit opt-in for optional packages in <see cref="SelectionMode.All"/>.</summary>
    public bool IncludeOptional { get; init; }

    public static SelectionRequest ForSingle(PackageIdentity id, IReadOnlySet<PackageIdentity>? visible = null) =>
        new() { Mode = SelectionMode.Single, Single = id, Visible = visible };

    public static SelectionRequest ForSelected(IReadOnlySet<PackageIdentity> ids, IReadOnlySet<PackageIdentity>? visible = null) =>
        new() { Mode = SelectionMode.Selected, Checked = ids, Visible = visible };

    public static SelectionRequest ForAll(bool includeOptional = false, IReadOnlySet<PackageIdentity>? visible = null) =>
        new() { Mode = SelectionMode.All, IncludeOptional = includeOptional, Visible = visible };
}

public enum ExclusionReason
{
    NoLongerOffered,
    NotEligible,
    OptionalNotRequested,
    CompetingPackages,
    RecommendedPreferred,
}

public sealed record PlannedPackage(MatchedOffer Match, bool HiddenByFilter)
{
    public PackageIdentity Identity => Match.Identity;
}

public sealed record ExcludedPackage(PackageIdentity Identity, string Title, ExclusionReason Reason, OfferEligibility? Eligibility = null);

/// <summary>Packages that would fill the same slot on the same device.</summary>
public sealed record PackageConflict(IReadOnlyList<PackageIdentity> Packages, string DeviceName);

/// <summary>An immutable answer to "what exactly will happen if I continue?".</summary>
public sealed record SelectionPlan
{
    public required SelectionMode Mode { get; init; }
    public IReadOnlyList<PlannedPackage> Packages { get; init; } = [];
    public IReadOnlyList<ExcludedPackage> Excluded { get; init; } = [];
    public IReadOnlyList<PackageConflict> Conflicts { get; init; } = [];
    public int Count => Packages.Count;
    public int HiddenCount => Packages.Count(p => p.HiddenByFilter);

    /// <summary>An explicit selection holds competing packages, so the person must choose one.</summary>
    public bool IsBlocked => Mode == SelectionMode.Selected && Conflicts.Count > 0;
    public bool CanProceed => Count > 0 && !IsBlocked;
    public IReadOnlyList<PackageIdentity> Identities => Packages.Select(p => p.Identity).ToList();
}

/// <summary>The only place that turns a button press into a list of packages.</summary>
public static class SelectionPlanner
{
    public static SelectionPlan Plan(IReadOnlyList<MatchedOffer> catalog, SelectionRequest request)
    {
        var byId = catalog.ToDictionary(o => o.Identity);
        return request.Mode switch
        {
            SelectionMode.Single => PlanExact(byId, request, request.Single is { } id ? [id] : []),
            SelectionMode.Selected => PlanExact(byId, request, request.Checked.Order()),
            SelectionMode.All => PlanAll(catalog, request),
            _ => throw new ArgumentOutOfRangeException(nameof(request)),
        };
    }

    private static SelectionPlan PlanExact(Dictionary<PackageIdentity, MatchedOffer> byId, SelectionRequest request, IEnumerable<PackageIdentity> wanted)
    {
        var chosen = new List<MatchedOffer>();
        var excluded = new List<ExcludedPackage>();
        foreach (var id in wanted)
        {
            if (!byId.TryGetValue(id, out var match))
                excluded.Add(new(id, "Package no longer offered", ExclusionReason.NoLongerOffered));
            else if (!match.IsSelectable)
                excluded.Add(new(id, match.Offer.Title, ExclusionReason.NotEligible, match.Eligibility));
            else
                chosen.Add(match);
        }

        return Build(request, chosen, excluded, FindConflicts(chosen));
    }

    private static SelectionPlan PlanAll(IReadOnlyList<MatchedOffer> catalog, SelectionRequest request)
    {
        var chosen = new List<MatchedOffer>();
        var excluded = new List<ExcludedPackage>();
        foreach (var match in catalog)
        {
            if (!match.IsSelectable)
                excluded.Add(new(match.Identity, match.Offer.Title, ExclusionReason.NotEligible, match.Eligibility));
            else if (match.Importance == OfferImportance.Optional && !request.IncludeOptional)
                excluded.Add(new(match.Identity, match.Offer.Title, ExclusionReason.OptionalNotRequested));
            else
                chosen.Add(match);
        }

        // An optional package gives way to a recommended one for the same device. No other tie is
        // broken here: a higher version or a later date does not prove a better match.
        foreach (var optional in chosen.Where(o => o.Importance == OfferImportance.Optional).ToList())
        {
            if (!chosen.Any(o => o.Importance == OfferImportance.Recommended && o.CompetesWith(optional))) continue;
            chosen.Remove(optional);
            excluded.Add(new(optional.Identity, optional.Offer.Title, ExclusionReason.RecommendedPreferred));
        }

        var conflicts = FindConflicts(chosen);
        var tied = conflicts.SelectMany(c => c.Packages).ToHashSet();
        excluded.AddRange(chosen.Where(o => tied.Contains(o.Identity))
            .Select(o => new ExcludedPackage(o.Identity, o.Offer.Title, ExclusionReason.CompetingPackages)));
        chosen.RemoveAll(o => tied.Contains(o.Identity));
        return Build(request, chosen, excluded, conflicts);
    }

    private static SelectionPlan Build(SelectionRequest request, List<MatchedOffer> chosen, List<ExcludedPackage> excluded, IReadOnlyList<PackageConflict> conflicts) =>
        new()
        {
            Mode = request.Mode,
            Packages = chosen.Select(o => new PlannedPackage(o, request.Visible is { } v && !v.Contains(o.Identity))).ToList(),
            Excluded = excluded,
            Conflicts = conflicts,
        };

    public static IReadOnlyList<PackageConflict> FindConflicts(IReadOnlyList<MatchedOffer> packages)
    {
        var slots = new Dictionary<(string Device, PackageRole Role), (string Name, List<PackageIdentity> Packages)>();
        foreach (var package in packages)
        {
            foreach (var target in package.Targets)
            {
                var key = (target.Device.InstanceId.ToUpperInvariant(), package.Role);
                if (!slots.TryGetValue(key, out var slot)) slots[key] = slot = (target.Device.Name, []);
                slot.Packages.Add(package.Identity);
            }
        }

        return slots.Values.Where(s => s.Packages.Count > 1).Select(s => new PackageConflict(s.Packages, s.Name)).ToList();
    }
}
