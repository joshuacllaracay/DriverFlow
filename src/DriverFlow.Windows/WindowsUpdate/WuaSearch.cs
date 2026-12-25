using System.Runtime.InteropServices;
using DriverFlow.Core.Offers;
using DriverFlow.Core.Scanning;
using Windows.Win32.System.UpdateAgent;

namespace DriverFlow.Windows.WindowsUpdate;

internal sealed record WuaHit(IUpdate Update, DriverOffer Offer);

internal sealed record WuaSearchOutcome(IReadOnlyList<WuaHit> Hits, bool HadWarnings, bool OptionalQueryRejected, int Unreadable);

/// <summary>Runs driver searches through the update service Windows is configured to use.</summary>
internal sealed class WuaSearch(IUpdateSession3 session)
{
    /// <summary>Criteria documented by Microsoft. Windows adds DeploymentAction='Installation' to it.</summary>
    public const string RecommendedCriteria = "IsInstalled=0 and IsHidden=0 and Type='Driver'";
    private const string OptionalAction = " and DeploymentAction='OptionalInstallation'";

    /// <summary>All driver offers, or only the given packages.</summary>
    public async Task<WuaSearchOutcome> RunAsync(IReadOnlyList<PackageIdentity>? only, CancellationToken token)
    {
        IReadOnlyList<string> clauses = only is null
            ? [RecommendedCriteria]
            : [.. only.Select(id => $"{RecommendedCriteria} and UpdateID='{id.UpdateId:D}' and RevisionNumber={id.Revision}")];

        try
        {
            // OR is supported at the top level only, so each alternative is a complete clause.
            var all = clauses.Concat(clauses.Select(c => c + OptionalAction)).Select(c => $"({c})");
            return await SearchAsync(string.Join(" or ", all), token).ConfigureAwait(false);
        }
        catch (COMException ex) when (ex.HResult == WindowsUpdateErrors.InvalidCriteria)
        {
            // OptionalInstallation is a documented DeploymentAction value but not a documented search
            // value. Where Windows rejects it, the documented query still runs and the gap is reported.
            var criteria = clauses.Count == 1 ? clauses[0] : string.Join(" or ", clauses.Select(c => $"({c})"));
            return await SearchAsync(criteria, token).ConfigureAwait(false) with { OptionalQueryRejected = true };
        }
    }

    private async Task<WuaSearchOutcome> SearchAsync(string criteria, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var searcher = session.CreateUpdateSearcher();
        searcher.Online = true;

        var completed = new SearchCompleted();
        var job = WuaInterop.WithBstr(criteria, c => searcher.BeginSearch(c, completed, null!));
        await using (token.Register(() => Task.Run(() => TryAbort(job))).ConfigureAwait(false))
        {
            // After an abort WUA still raises the callback. The bound stops a stuck service from holding the UI.
            var cancelled = Task.Delay(Timeout.Infinite, token);
            if (await Task.WhenAny(completed.Task, cancelled).ConfigureAwait(false) == cancelled)
            {
                await Task.WhenAny(completed.Task, Task.Delay(TimeSpan.FromSeconds(3), CancellationToken.None)).ConfigureAwait(false);
                GC.KeepAlive(searcher);
                throw new OperationCanceledException(token);
            }
        }

        var result = searcher.EndSearch(job);
        if (result.ResultCode == OperationResultCode.orcAborted) throw new OperationCanceledException(token);

        var hits = new List<WuaHit>();
        var unreadable = 0;
        var updates = result.Updates;
        for (var i = 0; i < updates.Count; i++)
        {
            try
            {
                var update = updates.get_Item(i);
                if (WuaOfferReader.Read(update) is { } offer) hits.Add(new(update, offer));
                else unreadable++;
            }
            catch (Exception ex) when (ex is COMException or InvalidCastException)
            {
                unreadable++;
            }
        }

        var warned = result.ResultCode == OperationResultCode.orcSucceededWithErrors || result.Warnings is { Count: > 0 };
        return new(hits, warned, false, unreadable);
    }

    private static void TryAbort(ISearchJob job)
    {
        try { job.RequestAbort(); }
        catch (COMException) { /* It finished first. */ }
    }
}

/// <summary>Turns one WUA update into the app's own record so no COM object outlives the search.</summary>
internal static class WuaOfferReader
{
    public static DriverOffer? Read(IUpdate update)
    {
        if (update is not IWindowsDriverUpdate driver) return null;
        var identity = update.Identity;
        if (!Guid.TryParse(WuaInterop.Take(identity.UpdateID), out var id)) return null;

        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var classes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Add(ids, WuaInterop.Take(driver.DriverHardwareID));
        Add(classes, WuaInterop.Take(driver.DriverClass));
        if (update is IWindowsDriverUpdate4 { WindowsDriverUpdateEntries: { } entries })
        {
            for (var i = 0; i < entries.Count; i++)
            {
                var entry = entries.get_Item(i);
                Add(ids, WuaInterop.Take(entry.DriverHardwareID));
                Add(classes, WuaInterop.Take(entry.DriverClass));
            }
        }

        var behavior = update.InstallationBehavior;
        return new DriverOffer
        {
            Identity = new PackageIdentity(id, identity.RevisionNumber),
            Title = WuaInterop.Take(update.Title) ?? "Unnamed driver package",
            Source = "Windows Update",
            TargetIds = [.. ids],
            DriverClass = SingleClass(classes),
            Manufacturer = WuaInterop.Take(driver.DriverManufacturer),
            Provider = WuaInterop.Take(driver.DriverProvider),
            Model = WuaInterop.Take(driver.DriverModel),
            DriverDate = WuaInterop.ToDate(driver.DriverVerDate),
            Version = null, // WUA publishes a driver date, not a driver version.
            MaxDownloadBytes = (decimal)update.MaxDownloadSize is > 0 and var size ? (long)size : null,
            BrowseOnly = update is IWindowsDriverUpdate3 v3 ? (bool)v3.BrowseOnly : null,
            IsOptionalDeployment = update.DeploymentAction == DeploymentAction.daOptionalInstallation,
            IsHidden = update.IsHidden,
            RequiresLicense = !update.EulaAccepted,
            MayRequestInput = behavior is not null && behavior.CanRequestUserInput,
            MayRequireRestart = behavior is not null && behavior.RebootBehavior != InstallationRebootBehavior.irbNeverReboots,
            SupportUrl = WuaInterop.Take(update.SupportUrl),
            Description = WuaInterop.Take(update.Description),
        };
    }

    // One firmware entry makes the whole package firmware. Mixed classes leave the type unknown.
    private static string? SingleClass(HashSet<string> classes) =>
        classes.Contains("Firmware") ? "Firmware" : classes.Count == 1 ? classes.First() : null;

    private static void Add(HashSet<string> set, string? value)
    {
        if (value is not null) set.Add(value);
    }
}

public sealed class WindowsUpdateOfferSource : IDriverOfferSource
{
    public string Name => "Windows Update";

    public Task<OfferSearchResult> SearchAsync(CancellationToken cancellationToken) => Task.Run(async () =>
    {
        try
        {
            var outcome = await new WuaSearch(WuaInterop.CreateSession()).RunAsync(null, cancellationToken).ConfigureAwait(false);
            var limitation = Limitation(outcome);
            return new OfferSearchResult
            {
                Status = limitation is null ? SearchStatus.Succeeded : SearchStatus.Partial,
                Source = Name,
                Offers = [.. outcome.Hits.Select(h => h.Offer)],
                Limitation = limitation,
            };
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException)
        {
            return new OfferSearchResult { Status = WindowsUpdateErrors.Classify(ex.HResult), Source = Name, HResult = ex.HResult };
        }
    }, cancellationToken);

    private static string? Limitation(WuaSearchOutcome outcome)
    {
        var parts = new List<string>();
        if (outcome.HadWarnings) parts.Add("Windows Update reported that its results may be incomplete.");
        if (outcome.OptionalQueryRejected) parts.Add("This version of Windows did not accept the query for optional drivers, so some may be missing.");
        if (outcome.Unreadable > 0) parts.Add(outcome.Unreadable == 1 ? "One package could not be read and was left out." : $"{outcome.Unreadable} packages could not be read and were left out.");
        return parts.Count == 0 ? null : string.Join(" ", parts);
    }
}
