using DriverFlow.App.ViewModels;
using DriverFlow.Core.Installation;
using DriverFlow.Core.Offers;
using DriverFlow.Core.Selection;
using DriverFlow.Core.Storage;

namespace DriverFlow.App.Services;

/// <summary>The one path from any update button to the elevated helper.</summary>
public sealed class UpdateWorkflow(AppSession session, IPrivilegedWorker worker, IDialogs dialogs, INavigator navigator, ProgressViewModel progress)
{
    public async Task StartAsync(SelectionRequest request)
    {
        if (session.IsBusy || session.Snapshot is not { } scan) return;
        var plan = SelectionPlanner.Plan(scan.Offers, request);
        var defaults = new PlanDecision(session.Settings.CreateRestorePoint, session.Settings.BackUpBeforeInstall);
        if (await dialogs.ConfirmPlanAsync(plan, defaults) is not { } decision || !plan.CanProceed || session.IsBusy) return;
        if (!worker.Availability.IsAvailable)
        {
            await dialogs.ShowAsync("Updates are off in this copy", worker.Availability.Reason!);
            return;
        }

        var packages = plan.Packages.Select(p => p.Match).ToList();
        UpdateSummary? summary = null;
        session.IsWorking = true;
        try
        {
            using var cancel = new CancellationTokenSource();
            progress.Begin(packages, cancel);
            navigator.Go(AppPage.Progress);
            var outcome = await InstallAsync(new InstallRequest
            {
                Packages = plan.Identities,
                Ignored = [.. session.Ignored.Select(i => i.Identity)],
                CreateRestorePoint = decision.CreateRestorePoint,
                BackUpCurrentDrivers = decision.BackUpCurrentDrivers,
            }, cancel.Token);

            // The helper's word is not the last one: devices are read again to see what changed.
            var verified = outcome.Packages.Any(p => p.WindowsReportedSuccess) || outcome.End == SessionEnd.HelperLost
                ? await session.VerifyAsync(outcome, packages) : [];
            progress.Finish(outcome, verified);
            // Saying no to Windows or to the final list needs no report. Everything else does.
            if (outcome.End is not (SessionEnd.ElevationDeclined or SessionEnd.ApprovalDeclined)) summary = UpdateSummary.From(outcome, verified, packages);
            await RecordAsync(outcome, verified);
        }
        finally
        {
            session.IsWorking = false;
        }

        if (summary is null) return;
        switch (await dialogs.ShowSummaryAsync(summary))
        {
            case SummaryAction.Retry: await progress.RetryFailedCommand.ExecuteAsync(null); break;
            case SummaryAction.Restart: await progress.RestartNowCommand.ExecuteAsync(null); break;
        }
    }

    // An unexpected error must not leave the page running forever, and the real state is then unknown.
    private async Task<InstallOutcome> InstallAsync(InstallRequest request, CancellationToken token)
    {
        try
        {
            return await worker.InstallAsync(request, progress, token);
        }
        catch (Exception ex)
        {
            return InstallOutcome.Ended(SessionEnd.HelperLost, $"DriverFlow lost track of the installation (0x{ex.HResult:X8}). Scan again to see the current state.");
        }
    }

    /// <summary>Retrying goes through the planner and the confirmation again, like any other request.</summary>
    public Task RetryAsync(IReadOnlySet<PackageIdentity> failed)
    {
        navigator.Go(AppPage.Results);
        return StartAsync(SelectionRequest.ForSelected(failed));
    }

    private async Task RecordAsync(InstallOutcome outcome, IReadOnlyList<VerificationResult> verified)
    {
        var now = DateTimeOffset.Now;
        if (outcome.Packages.Count == 0)
        {
            await session.Store.AddHistoryAsync(new(now, HistoryKind.Install, "Driver update", Describe.End(outcome.End), outcome.Message));
            return;
        }

        foreach (var package in outcome.Packages)
        {
            var check = verified.FirstOrDefault(v => v.Identity == package.Identity);
            var detail = string.Join(" ", new[] { check is null ? null : Describe.Verification(check), package.Message, Describe.Code(package.HResult).Trim() }.Where(s => !string.IsNullOrEmpty(s)));
            await session.Store.AddHistoryAsync(new(now, HistoryKind.Install, package.Title, Describe.Package(package.State), detail.Length == 0 ? null : detail));
        }
    }
}
