using DriverFlow.Core.Offers;
using DriverFlow.Core.Scanning;
using DriverFlow.Core.Selection;

namespace DriverFlow.Core.Installation;

/// <summary>
/// The elevated install sequence. It trusts nothing in the request except the identities: each one
/// is resolved, matched, classified and approved again before anything on the PC changes.
/// </summary>
public sealed class InstallOrchestrator(
    IDeviceInventory inventory,
    IPackageGateway gateway,
    IInstallGuards guards,
    IInstallConsent consent,
    ISafetySteps safety,
    IInstallProgressSink progress)
{
    private const long DiskMargin = 512L * 1024 * 1024;
    private readonly Dictionary<PackageIdentity, PackageOutcome> _outcomes = [];
    private string? _note;

    public async Task<InstallOutcome> RunAsync(InstallRequest request, CancellationToken token)
    {
        if (request.Validate() is { } invalid) return InstallOutcome.Ended(SessionEnd.Blocked, invalid);
        try
        {
            return await RunCoreAsync(request, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            foreach (var id in request.Packages.Where(id => !_outcomes.ContainsKey(id)))
                Record(id, id.ToString(), PackageState.Cancelled);
            return Finish(request, SessionEnd.Cancelled);
        }
    }

    private async Task<InstallOutcome> RunCoreAsync(InstallRequest request, CancellationToken token)
    {
        progress.Stage(InstallStage.CheckingPackages);
        if (guards.IsRestartPending())
            return InstallOutcome.Ended(SessionEnd.Blocked, "Windows needs a restart to finish an earlier change. Restart, then try again.");
        if (guards.IsInstallerBusy())
            return InstallOutcome.Ended(SessionEnd.Blocked, "Windows is installing something else. Try again when it finishes.");

        var devices = await inventory.ReadAsync(token).ConfigureAwait(false);
        var resolved = (await gateway.ResolveAsync(request.Packages, token).ConfigureAwait(false))
            .Where(r => request.Packages.Contains(r.Offer.Identity))
            .GroupBy(r => r.Offer.Identity).ToDictionary(g => g.Key, g => g.First());
        var catalog = new OfferMatcher(devices.Devices).Match(resolved.Values.Select(r => r.Offer), request.Ignored.ToHashSet());
        var plan = SelectionPlanner.Plan(catalog, SelectionRequest.ForSelected(request.Packages.ToHashSet()));

        foreach (var left in plan.Excluded)
        {
            Record(left.Identity, resolved.TryGetValue(left.Identity, out var r) ? r.Offer.Title : left.Title,
                PackageState.Skipped, message: Explain(left));
        }

        if (plan.IsBlocked)
            return Finish(request, SessionEnd.Blocked, "Two of the chosen packages are for the same device. Choose one of them.");
        if (plan.Count == 0)
            return Finish(request, SessionEnd.Blocked, "None of the chosen packages can be installed on this PC now.");

        var needed = plan.Packages.Sum(p => p.Match.Offer.MaxDownloadBytes ?? 0) * 2 + DiskMargin;
        if (guards.FreeSystemDriveBytes() < needed)
            return Finish(request, SessionEnd.Blocked, $"Free up some disk space first. About {needed / (1024 * 1024):N0} MB is needed on the Windows drive.");

        // The approved list is fixed here. Nothing after this point can add to it.
        var approved = plan.Packages.Select(p => p.Match).ToList();
        progress.Stage(InstallStage.WaitingForApproval);
        var items = approved.Select(m => new ApprovalItem(m, resolved[m.Identity].LicenseText)).ToList();
        if (!await consent.ApproveAsync(new(items, [.. _outcomes.Values], request.CreateRestorePoint, request.BackUpCurrentDrivers), token).ConfigureAwait(false))
            return Finish(request, SessionEnd.ApprovalDeclined);

        if (!await RunSafetyStepsAsync(request, approved, token).ConfigureAwait(false))
            return Finish(request, SessionEnd.ApprovalDeclined);

        foreach (var item in items.Where(i => i.LicenseText is not null))
            await gateway.AcceptLicenseAsync(item.Package.Identity).ConfigureAwait(false);

        // Everything is downloaded before anything is installed, because a network driver update can
        // drop the connection. Network packages also go last.
        var staged = await DownloadAsync(approved, token).ConfigureAwait(false);
        await InstallAsync([.. staged.OrderBy(m => IsNetwork(m) ? 1 : 0)], token).ConfigureAwait(false);
        return Finish(request, token.IsCancellationRequested ? SessionEnd.Cancelled : SessionEnd.Completed);
    }

    private async Task<bool> RunSafetyStepsAsync(InstallRequest request, List<MatchedOffer> approved, CancellationToken token)
    {
        if (request.CreateRestorePoint)
        {
            progress.Stage(InstallStage.CreatingRestorePoint);
            var result = await safety.CreateRestorePointAsync(token).ConfigureAwait(false);
            _note = result.Note;
            if (!result.Succeeded && !await consent.ContinueWithoutAsync($"A restore point could not be created. {result.Problem}", token).ConfigureAwait(false))
                return false;
        }

        if (request.BackUpCurrentDrivers)
        {
            progress.Stage(InstallStage.BackingUp);
            var infs = approved.SelectMany(m => m.Targets).Where(t => t.Device.UsesThirdPartyPackage)
                .Select(t => t.Device.InfName!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (infs.Count == 0) return true;
            var result = await safety.BackUpAsync(infs, token).ConfigureAwait(false);
            if (!result.Succeeded && !await consent.ContinueWithoutAsync($"The current drivers could not be backed up. {result.Problem}", token).ConfigureAwait(false))
                return false;
        }

        return true;
    }

    private async Task<List<MatchedOffer>> DownloadAsync(List<MatchedOffer> approved, CancellationToken token)
    {
        progress.Stage(InstallStage.Downloading);
        var staged = new List<MatchedOffer>();
        foreach (var package in approved)
        {
            if (token.IsCancellationRequested)
            {
                Record(package, PackageState.Cancelled);
                continue;
            }

            progress.Package(new(package.Identity, PackageState.Downloading));
            var result = await GuardedAsync(() => gateway.DownloadAsync(package.Identity,
                p => progress.Package(PackageProgress.Of(package.Identity, PackageState.Downloading, p)), token), token).ConfigureAwait(false);
            if (result is null) Record(package, PackageState.Cancelled);
            else if (!result.Succeeded) RecordFailure(package, result);
            else
            {
                staged.Add(package);
                progress.Package(new(package.Identity, PackageState.Downloaded));
            }
        }

        return staged;
    }

    private async Task InstallAsync(List<MatchedOffer> staged, CancellationToken token)
    {
        if (staged.Count > 0) progress.Stage(InstallStage.Installing);
        foreach (var package in staged)
        {
            if (token.IsCancellationRequested)
            {
                Record(package, PackageState.Cancelled);
                continue;
            }

            progress.Package(new(package.Identity, PackageState.Installing));
            var result = await GuardedAsync(() => gateway.InstallAsync(package.Identity,
                p => progress.Package(PackageProgress.Of(package.Identity, PackageState.Installing, p))), token).ConfigureAwait(false);
            if (result is null) Record(package, PackageState.Cancelled);
            else if (!result.Succeeded) RecordFailure(package, result);
            else Record(package, result.RestartRequired ? PackageState.RestartRequired : PackageState.Succeeded, result.HResult);
        }
    }

    // One package's failure is recorded against that package and never ends the batch.
    private static async Task<OperationResult?> GuardedAsync(Func<Task<OperationResult>> operation, CancellationToken token)
    {
        try
        {
            return await operation().ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return null;
        }
        catch (OperationCanceledException)
        {
            // A time limit, not a decision by the person. Calling it cancelled would hide the failure.
            return new OperationResult(false, Message: "It took too long to get an answer, so this one was stopped. Try it again.");
        }
        catch (Exception ex)
        {
            return new OperationResult(false, ex.HResult);
        }
    }

    private void RecordFailure(MatchedOffer package, OperationResult result) =>
        Record(package, result.NotNeeded ? PackageState.Skipped : PackageState.Failed, result.HResult == 0 ? null : result.HResult, result.Message ?? WindowsUpdateErrors.Describe(result.HResult));

    private void Record(MatchedOffer package, PackageState state, int? hresult = null, string? message = null) =>
        Record(package.Identity, package.Offer.Title, state, hresult, message);

    private void Record(PackageIdentity id, string title, PackageState state, int? hresult = null, string? message = null)
    {
        _outcomes[id] = new(id, title, state, hresult, message);
        progress.Package(new(id, state, null, hresult, message));
    }

    private InstallOutcome Finish(InstallRequest request, SessionEnd end, string? message = null)
    {
        progress.Stage(InstallStage.Finished);
        return new()
        {
            End = end,
            Message = message ?? _note,
            Packages = [.. request.Packages.Where(_outcomes.ContainsKey).Select(id => _outcomes[id])],
        };
    }

    private static bool IsNetwork(MatchedOffer m) =>
        m.Targets.Any(t => string.Equals(t.Device.ClassName, "Net", StringComparison.OrdinalIgnoreCase));

    private static string Explain(ExcludedPackage package) => package.Reason switch
    {
        ExclusionReason.NoLongerOffered when package.Identity.IsCatalog => "It is no longer an update for this PC, or Microsoft's catalog could not be reached. Scan again.",
        ExclusionReason.NoLongerOffered => "Windows Update no longer offers this exact revision. Scan again.",
        _ => package.Eligibility switch
        {
            OfferEligibility.Firmware => "Firmware and BIOS packages are never installed by DriverFlow.",
            OfferEligibility.StorageDriver => "DriverFlow does not replace drivers for storage that Windows may start from.",
            OfferEligibility.Ignored => "You chose to ignore this package.",
            OfferEligibility.HiddenByWindows => "This update is hidden in Windows Update.",
            OfferEligibility.NoMatchingDevice => "No present device matches this package any more.",
            OfferEligibility.AmbiguousMatch => "It is unclear which device this package is for.",
            _ => "This package's type could not be confirmed.",
        },
    };
}
