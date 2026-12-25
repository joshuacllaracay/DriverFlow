using System.Windows.Controls;
using DriverFlow.App.Services;
using DriverFlow.Core.Offers;
using DriverFlow.Core.Selection;
using SelectionMode = DriverFlow.Core.Selection.SelectionMode;

namespace DriverFlow.App.Views;

public sealed record PlanItem(string Title, string Targets, string Facts, string? Hidden);

/// <summary>Shows a frozen plan. Nothing in here can add or remove a package.</summary>
public partial class PlanView : UserControl
{
    public PlanView(SelectionPlan plan, PlanDecision defaults)
    {
        InitializeComponent();
        RestorePoint.IsChecked = defaults.CreateRestorePoint;
        BackUp.IsChecked = defaults.BackUpCurrentDrivers;
        DataContext = new PlanSummary(plan);
    }

    public PlanDecision Decision => new(RestorePoint.IsChecked == true, BackUp.IsChecked == true);

    public static string TitleFor(SelectionPlan plan) =>
        plan.IsBlocked ? "Choose one package per device"
        : plan.Count == 0 ? "Nothing to update"
        : plan.Count == 1 ? "Update 1 package?" : $"Update {plan.Count} packages?";
}

public sealed class PlanSummary(SelectionPlan plan)
{
    public bool CanProceed => plan.CanProceed;

    public string Intro => plan.IsBlocked
        ? $"More than one selected package is for {string.Join(", ", plan.Conflicts.Select(c => c.DeviceName).Distinct())}. Clear one of them, then try again."
        : plan.Count == 0 ? "None of these packages can be installed. Scan again to refresh the list."
        : plan.Mode switch
        {
            SelectionMode.All => "All eligible recommended packages, whatever the current view shows." + (plan.Packages.Any(p => p.Match.Importance == OfferImportance.Optional) ? " Optional packages are included because you asked for them." : ""),
            SelectionMode.Selected => plan.HiddenCount == 0 ? "Exactly the packages you ticked." : $"Exactly the packages you ticked, including {plan.HiddenCount} that the current view hides.",
            _ => "Only this package. Ticked rows are not affected.",
        } + (plan.Count > 1 ? $" Total download: {Describe.TotalSize([.. plan.Packages.Select(p => p.Match.Offer)])}." : "");

    public IReadOnlyList<PlanItem> Items { get; } = [.. plan.Packages.Select(p => new PlanItem(
        p.Match.Offer.Title,
        "For " + string.Join(", ", p.Match.Targets.Select(t => t.Device.Name)),
        $"{(p.Match.Identity.IsCatalog ? $"Version {p.Match.Offer.Version}. " : p.Match.Importance == OfferImportance.Optional ? "Optional. " : "")}{p.Match.Offer.Source}. {Describe.Size(p.Match.Offer)}."
            + (p.Match.Offer.MayRequireRestart ? " May need a restart." : "") + (p.Match.Offer.RequiresLicense ? " Has license terms." : ""),
        p.HiddenByFilter && plan.Mode != SelectionMode.Single ? "Hidden by the current view" : null))];

    public string? CatalogNote
    {
        get
        {
            var count = plan.Packages.Count(p => p.Match.Identity.IsCatalog);
            if (count == 0) return null;
            return "Packages from Microsoft's Update Catalog are signed by Microsoft, but Windows Update did not pick them for this PC. Keep both boxes below ticked, so that you can go back."
                + (count > 5 ? " It is safer to update a few at a time. If something then goes wrong, you know which driver caused it." : "");
        }
    }

    public bool HasLeftOut => plan.Excluded.Count > 0;
    public string LeftOutHeader => $"{Describe.Count(plan.Excluded.Count, "package is", "packages are")} not included";
    public string LeftOut => string.Join(Environment.NewLine, plan.Excluded.Select(e => $"{e.Title}: {Describe.Exclusion(e)}"));
}
