using DriverFlow.App.ViewModels;
using DriverFlow.Core.Installation;
using DriverFlow.Core.Offers;

namespace DriverFlow.App.Services;

public enum SummaryAction
{
    Close,
    Retry,
    Restart,
}

/// <summary>One package in the summary: what happened, and why when it did not work.</summary>
public sealed record SummaryLine(string Device, string Title, string Result, string? Detail, RowTone Tone);

/// <summary>What became of every package the person approved, problems first.</summary>
public sealed record UpdateSummary(string Heading, string? Message, IReadOnlyList<SummaryLine> Lines, bool CanRetry, bool NeedsRestart)
{
    public static UpdateSummary From(InstallOutcome outcome, IReadOnlyList<VerificationResult> verified, IReadOnlyList<MatchedOffer> packages)
    {
        var results = packages.Select(p => (Package: p, Outcome: outcome.Packages.FirstOrDefault(o => o.Identity == p.Identity))).ToList();
        var installed = results.Count(r => r.Outcome is { WindowsReportedSuccess: true });
        var failed = results.Count(r => StateOf(r.Outcome, outcome.End) is PackageState.Failed or PackageState.Cancelled);
        return new(
            installed == packages.Count ? installed == 1 ? "The update was installed" : $"All {installed} updates were installed"
                : installed == 0 ? "No update was installed" : $"{installed} of {packages.Count} updates were installed",
            outcome.Message,
            [.. results.OrderBy(r => Order(StateOf(r.Outcome, outcome.End))).Select(r => Line(r.Package, r.Outcome, outcome.End, verified.FirstOrDefault(v => v.Identity == r.Package.Identity)))],
            failed > 0,
            outcome.RestartRequired);
    }

    // The helper gives no result for a package it never reached.
    private static PackageState StateOf(PackageOutcome? outcome, SessionEnd end) =>
        outcome?.State ?? (end == SessionEnd.Cancelled ? PackageState.Cancelled : PackageState.Failed);

    private static int Order(PackageState state) => state switch
    {
        PackageState.Failed => 0,
        PackageState.Cancelled => 1,
        PackageState.RestartRequired => 2,
        PackageState.Skipped => 3,
        _ => 4,
    };

    private static SummaryLine Line(MatchedOffer package, PackageOutcome? outcome, SessionEnd end, VerificationResult? check)
    {
        var state = StateOf(outcome, end);
        var first = package.Targets.FirstOrDefault()?.Device.Name ?? package.Offer.Title;
        var device = package.Targets.Count > 1 ? $"{first} and {Describe.Count(package.Targets.Count - 1, "other device", "other devices")}" : first;
        var (result, tone) = state switch
        {
            PackageState.Succeeded => ("Installed", RowTone.Good),
            PackageState.RestartRequired => ("Installed, restart to finish", RowTone.Accent),
            PackageState.Skipped => ("Not needed", RowTone.Neutral),
            PackageState.Cancelled => ("Cancelled", RowTone.Neutral),
            _ => ("Failed", RowTone.Caution),
        };
        return new(device, package.Offer.Title, result, Detail(state, outcome, end, check), tone);
    }

    private static string? Detail(PackageState state, PackageOutcome? outcome, SessionEnd end, VerificationResult? check) => state switch
    {
        PackageState.Succeeded or PackageState.RestartRequired when check is { State: VerificationState.DriverChanged, VersionAfter: { } now } =>
            check.VersionBefore is { } before && before != now ? $"Version {before} was replaced by {now}." : $"Now on version {now}.",
        PackageState.Succeeded or PackageState.RestartRequired => check is null ? null : Describe.Verification(check),
        PackageState.Cancelled => "You stopped the update before this one was installed. Nothing was changed.",
        PackageState.Failed when outcome is null => end == SessionEnd.HelperLost ? "The result is unknown. Scan again to see the current state." : "This one was not started. Nothing was changed.",
        PackageState.Failed => (outcome!.Message ?? "Windows gave no reason.") + Describe.Code(outcome.HResult) + " The current driver stays in use.",
        _ => outcome?.Message,
    };
}
