using System.Collections.Concurrent;
using DriverFlow.Core.Devices;
using DriverFlow.Core.Offers;
using DriverFlow.Core.Scanning;

namespace DriverFlow.Core.Catalog;

/// <summary>Reads the catalog's website. Implementations keep to the catalog's own address.</summary>
public interface ICatalogClient
{
    Task<IReadOnlyList<CatalogRow>> SearchAsync(string hardwareId, CancellationToken token);
    Task<CatalogDetails> GetDetailsAsync(Guid id, CancellationToken token);
}

public enum CatalogState
{
    /// <summary>The catalog could not be asked about this device, or DriverFlow does not look it up.</summary>
    NotChecked,

    /// <summary>The catalog has no package for this model, or it is not clear whether one of them is newer.</summary>
    NotListed,

    /// <summary>The catalog has packages, and none is newer than the installed driver.</summary>
    NoNewer,
    Newer,

    /// <summary>
    /// The driver belongs to a set of parts from one release, and the catalog has no newer version that fits
    /// all of them. A mix of versions can cause trouble, so none is offered.
    /// </summary>
    IncompleteSet,
}

public sealed record CatalogCheck(CatalogState State, string? NewestVersion = null);

public sealed record CatalogResult
{
    public required SearchStatus Status { get; init; }
    public IReadOnlyList<DriverOffer> Offers { get; init; } = [];

    /// <summary>By device instance ID, in any letter case.</summary>
    public IReadOnlyDictionary<string, CatalogCheck> Checks { get; init; } = new Dictionary<string, CatalogCheck>();
    public string? Problem { get; init; }

    /// <summary>True when the catalog has nothing newer than the driver this device uses now.</summary>
    public bool IsUpToDate(DeviceRecord device) => Checks.TryGetValue(device.InstanceId, out var check)
        && (check.State == CatalogState.NoNewer
            || (check is { State: CatalogState.Newer, NewestVersion: { } newest } && device.DriverVersion is { } now && CatalogRule.CompareVersions(now, newest) >= 0));
}

public sealed record CatalogProgress(int Done, int Total);

public interface ICatalogSource
{
    /// <summary>Null when the catalog may be used on this PC, otherwise the reason it may not.</summary>
    string? BlockedReason { get; }
    Task<CatalogResult> FindAsync(IReadOnlyList<DeviceRecord> devices, Action<CatalogProgress> progress, CancellationToken token);
}

/// <summary>Looks up each different driver on this PC once, two at a time.</summary>
public sealed class CatalogFinder(ICatalogClient client, int windowsBuild)
{
    private const int AtOnce = 2;

    // Newer entries come first. One that fits is nearly always among the first few.
    private const int MaxDetails = 6;
    private const int MaxSetVersions = 3;

    // After this many drivers went without an answer the catalog is left alone until the next scan.
    private const int GiveUpAfter = 3;

    private readonly ConcurrentDictionary<string, Lazy<Task<IReadOnlyList<CatalogRow>>>> _searches = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<Guid, Lazy<Task<CatalogDetails>>> _details = new();

    /// <summary>Devices of one model on one driver share a lookup.</summary>
    private sealed class Entry(DeviceRecord device, IReadOnlyList<string> ids, IReadOnlyList<string> members)
    {
        public DeviceRecord Device => device;
        public IReadOnlyList<string> Ids => ids;
        public IReadOnlyList<string> Members => members;
        public CatalogState State { get; set; }

        /// <summary>True when the catalog has packages for this very model.</summary>
        public bool IsListed { get; set; }

        /// <summary>Rows that may be newer than the installed driver, newest first.</summary>
        public List<CatalogRow> Candidates { get; set; } = [];
        public DriverOffer? Choice { get; set; }
    }

    public async Task<CatalogResult> FindAsync(IReadOnlyList<DeviceRecord> devices, Action<CatalogProgress> progress, CancellationToken token)
    {
        var entries = devices.Select(d => (Device: d, Ids: CatalogRule.SearchIds(d))).Where(x => x.Ids.Count > 0)
            .GroupBy(x => $"{string.Join('|', x.Ids)}|{x.Device.DriverVersion}|{x.Device.ClassName}", StringComparer.OrdinalIgnoreCase)
            .Select(g => new Entry(g.First().Device, g.First().Ids, [.. g.Select(x => x.Device.InstanceId)])).ToList();

        // Separate packages with one maker, version and date were released together and may depend on each other.
        var jobs = entries.GroupBy(e => e.Device.InfName is null || e.Device.DriverVersion is null ? e.Device.InstanceId
            : $"{e.Device.DriverProvider}|{e.Device.DriverVersion}|{e.Device.DriverDate}", StringComparer.OrdinalIgnoreCase)
            .SelectMany(g => g.Select(e => e.Device.InfName).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1 ? [g.ToList()] : g.Select(e => new List<Entry> { e })).ToList();

        int done = 0, failed = 0, unanswered = 0, unread = 0;
        progress(new(0, entries.Count));
        await Parallel.ForEachAsync(jobs, new ParallelOptions { MaxDegreeOfParallelism = AtOnce, CancellationToken = token }, async (job, stop) =>
        {
            try
            {
                if (Volatile.Read(ref unanswered) >= GiveUpAfter) throw new CatalogBusyException();
                foreach (var entry in job) await SearchAsync(entry, stop).ConfigureAwait(false);
                await (job.Count == 1 ? ChooseAsync(job[0], stop) : ChooseTogetherAsync(job, stop)).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !stop.IsCancellationRequested)
            {
                // A failed lookup leaves the driver, or its whole set, unchecked. It never turns into "up to date".
                foreach (var entry in job) (entry.State, entry.Choice) = (CatalogState.NotChecked, null);
                Interlocked.Add(ref failed, job.Count);
                if (ex is CatalogFormatException) Interlocked.Increment(ref unread);
                else Interlocked.Increment(ref unanswered);
            }

            progress(new(Interlocked.Add(ref done, job.Count), entries.Count));
        }).ConfigureAwait(false);

        ShareChoices(entries);

        var checks = new Dictionary<string, CatalogCheck>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            foreach (var member in entry.Members) checks[member] = new(entry.State, entry.Choice?.Version);
        }

        return new()
        {
            Status = failed == 0 ? SearchStatus.Succeeded : failed < entries.Count ? SearchStatus.Partial : SearchStatus.Failed,
            Offers = [.. entries.Select(e => e.Choice).OfType<DriverOffer>().DistinctBy(o => o.Identity)],
            Checks = checks,
            Problem = failed == 0 ? null
                : unread > 0 ? "Microsoft's Update Catalog answered in a form this version of DriverFlow does not understand, so some drivers were not compared."
                : $"Microsoft's Update Catalog is busy or could not be reached. {failed} of {entries.Count} drivers were not compared. What was found is remembered, so scan again in 5 to 10 minutes to do the rest.",
        };
    }

    // The catalog often has one version in several packages. Where one of them serves more devices, all of those use it.
    private static void ShareChoices(List<Entry> entries)
    {
        var chosen = entries.Where(e => e.Choice?.DriverClass is not null).Select(e => e.Choice!).DistinctBy(o => o.Identity)
            .OrderByDescending(o => entries.Count(e => CatalogRule.IsUpdateFor(o, e.Device))).ThenBy(o => o.Identity).ToList();
        foreach (var entry in entries.Where(e => e.Choice?.DriverClass is not null))
        {
            entry.Choice = chosen.First(o => o.Identity == entry.Choice!.Identity
                || (o.Version == entry.Choice.Version && o.DriverDate == entry.Choice.DriverDate && CatalogRule.IsUpdateFor(o, entry.Device)));
        }
    }

    private async Task SearchAsync(Entry entry, CancellationToken token)
    {
        var rows = new Dictionary<Guid, CatalogRow>();
        for (var i = 0; i < entry.Ids.Count; i++)
        {
            // A search also finds longer IDs that start the same way. If it fit on one page, a longer ID adds nothing.
            if (i > 0 && rows.Count < CatalogPage.PageSize && entry.Ids[i].StartsWith(entry.Ids[i - 1], StringComparison.OrdinalIgnoreCase)) continue;
            var hits = await _searches.GetOrAdd(entry.Ids[i], key => new(() => client.SearchAsync(key, token))).Value.ConfigureAwait(false);
            // Only the ID the current driver matched proves that this model is in the catalog.
            entry.IsListed |= i == 0 && hits.Count > 0;
            foreach (var row in hits) rows.TryAdd(row.Id, row);
        }

        entry.Candidates = [.. rows.Values.Where(r => CatalogRule.FitsWindows(r.Products, windowsBuild) && MayBeNewer(r, entry.Device))
            .OrderByDescending(r => r.Date).ThenByDescending(r => r.Version, Comparer<string>.Create(CatalogRule.CompareVersions))];
    }

    private async Task ChooseAsync(Entry entry, CancellationToken token)
    {
        var sure = entry.Candidates.Count <= MaxDetails;
        DriverOffer? unclear = null;
        foreach (var row in entry.Candidates.Take(MaxDetails))
        {
            var (offer, complete) = await ReadAsync(row, token).ConfigureAwait(false);
            if (offer is null) sure &= complete;
            else if (CatalogRule.IsUpdateFor(offer, entry.Device))
            {
                (entry.State, entry.Choice) = (CatalogState.Newer, offer);
                return;
            }
            else if (CatalogRule.MayBeUpdateFor(offer, entry.Device)) unclear ??= offer;
            else sure &= complete;
        }

        entry.Choice = unclear;
        entry.State = unclear is not null ? CatalogState.Newer : entry.IsListed && sure ? CatalogState.NoNewer : CatalogState.NotListed;
    }

    // The newest version that every part of the set can have, or nothing for any of them. The search lists
    // already show which versions all parts share, so details are read for those only.
    private async Task ChooseTogetherAsync(List<Entry> set, CancellationToken token)
    {
        foreach (var version in set[0].Candidates.Select(r => r.Version).Distinct().Where(v => set.TrueForAll(e => e.Candidates.Exists(r => r.Version == v))).Take(MaxSetVersions))
        {
            var choices = new List<DriverOffer>();
            foreach (var entry in set)
            {
                DriverOffer? fit = null;
                foreach (var row in entry.Candidates.Where(r => r.Version == version).Take(MaxSetVersions))
                {
                    if ((await ReadAsync(row, token).ConfigureAwait(false)).Offer is not { } offer || !CatalogRule.IsUpdateFor(offer, entry.Device)) continue;
                    fit = offer;
                    break;
                }

                if (fit is null) break;
                choices.Add(fit);
            }

            if (choices.Count < set.Count) continue;
            for (var i = 0; i < set.Count; i++) (set[i].State, set[i].Choice) = (CatalogState.Newer, choices[i]);
            return;
        }

        var hasNewer = set.Exists(e => e.Candidates.Count > 0);
        foreach (var entry in set) entry.State = hasNewer ? CatalogState.IncompleteSet : entry.IsListed ? CatalogState.NoNewer : CatalogState.NotListed;
    }

    /// <summary>No offer means that the package is not for this kind of PC, or that its page could not be read.</summary>
    private async Task<(DriverOffer? Offer, bool IsComplete)> ReadAsync(CatalogRow row, CancellationToken token)
    {
        try
        {
            var info = await _details.GetOrAdd(row.Id, key => new(() => client.GetDetailsAsync(key, token))).Value.ConfigureAwait(false);
            return (CatalogRule.ToOffer(info with { Size = row.Size ?? info.Size }), info.HasAllHardwareIds);
        }
        catch (CatalogFormatException)
        {
            return (null, false);
        }
    }

    // The list shows dates one day early at times, so this first look allows for a day. The details decide.
    private static bool MayBeNewer(CatalogRow row, DeviceRecord device) =>
        device.ProblemCode == 28 || CatalogRule.IsNewer(row.Version, row.Date?.AddDays(1), device);
}
