using DriverFlow.Core.Offers;
using DriverFlow.Core.Selection;
using DriverFlow.Tests.Fakes;

namespace DriverFlow.Tests.Core;

public class SelectionPlannerTests
{
    // A and B recommended, C optional, D firmware, E ignored.
    private static readonly PackageIdentity A = Make.Id(1), B = Make.Id(2), C = Make.Id(3), D = Make.Id(4), E = Make.Id(5);

    private static IReadOnlyList<MatchedOffer> Scenario() => Make.Catalog(
        [Make.Device("A"), Make.Device("B"), Make.Device("C"), Make.Device("D"), Make.Device("E")],
        [Make.Offer(1, "A"), Make.Offer(2, "B"), Make.Offer(3, "C", optional: true), Make.Offer(4, "D", driverClass: "Firmware"), Make.Offer(5, "E")],
        E);

    [Fact]
    public void Row_action_prepares_only_that_row_whatever_is_checked()
    {
        var request = SelectionRequest.ForSingle(A) with { Checked = Make.Set(B, C) };
        Assert.Equal([A], SelectionPlanner.Plan(Scenario(), request).Identities);
    }

    [Fact]
    public void Selected_prepares_exactly_the_checked_rows_and_flags_the_hidden_one()
    {
        var plan = SelectionPlanner.Plan(Scenario(), SelectionRequest.ForSelected(Make.Set(B, C), visible: Make.Set(A, B)));
        Assert.Equal([B, C], plan.Identities);
        Assert.Equal(1, plan.HiddenCount);
        Assert.Equal(C, plan.Packages.Single(p => p.HiddenByFilter).Identity);
        Assert.True(plan.CanProceed);
    }

    [Fact]
    public void Update_all_takes_recommended_only_and_ignores_filters_and_checks()
    {
        var request = SelectionRequest.ForAll(visible: Make.Set(A)) with { Checked = Make.Set(C) };
        var plan = SelectionPlanner.Plan(Scenario(), request);
        Assert.Equal([A, B], plan.Identities);
        Assert.Contains(plan.Excluded, x => x.Identity == C && x.Reason == ExclusionReason.OptionalNotRequested);
    }

    [Fact]
    public void Update_all_adds_optional_packages_only_on_opt_in() =>
        Assert.Equal([A, B, C], SelectionPlanner.Plan(Scenario(), SelectionRequest.ForAll(includeOptional: true)).Identities);

    [Fact]
    public void Firmware_and_ignored_packages_never_enter_any_plan()
    {
        var catalog = Scenario();
        SelectionRequest[] requests =
        [
            SelectionRequest.ForSingle(D), SelectionRequest.ForSingle(E),
            SelectionRequest.ForSelected(Make.Set(A, B, C, D, E)), SelectionRequest.ForAll(includeOptional: true),
        ];
        foreach (var plan in requests.Select(r => SelectionPlanner.Plan(catalog, r)))
        {
            Assert.DoesNotContain(D, plan.Identities);
            Assert.DoesNotContain(E, plan.Identities);
        }
    }

    [Fact]
    public void Empty_selection_cannot_proceed() =>
        Assert.False(SelectionPlanner.Plan(Scenario(), SelectionRequest.ForSelected(Make.Set())).CanProceed);

    [Fact]
    public void Single_without_a_row_cannot_proceed() =>
        Assert.False(SelectionPlanner.Plan(Scenario(), new SelectionRequest { Mode = SelectionMode.Single }).CanProceed);

    [Fact]
    public void Optional_only_results_leave_update_all_empty_but_rows_usable()
    {
        var catalog = Make.Catalog([Make.Device("A")], [Make.Offer(1, "A", optional: true)]);
        Assert.Equal(0, SelectionPlanner.Plan(catalog, SelectionRequest.ForAll()).Count);
        Assert.Equal([A], SelectionPlanner.Plan(catalog, SelectionRequest.ForSingle(A)).Identities);
        Assert.Equal([A], SelectionPlanner.Plan(catalog, SelectionRequest.ForSelected(Make.Set(A))).Identities);
    }

    [Fact]
    public void A_changed_revision_is_not_substituted()
    {
        var catalog = Make.Catalog([Make.Device("A")], [Make.Offer(1, "A", revision: 2)]);
        var plan = SelectionPlanner.Plan(catalog, SelectionRequest.ForSelected(Make.Set(Make.Id(1, 1))));
        Assert.Empty(plan.Identities);
        Assert.Equal(ExclusionReason.NoLongerOffered, Assert.Single(plan.Excluded).Reason);
    }

    [Fact]
    public void Tied_recommended_packages_leave_update_all_and_the_newest_does_not_win()
    {
        var older = Make.Offer(1, "A") with { DriverDate = new DateOnly(2020, 1, 1) };
        var newer = Make.Offer(2, "A") with { DriverDate = new DateOnly(2025, 1, 1), Version = "9.9" };
        var catalog = Make.Catalog([Make.Device("A"), Make.Device("B")], [older, newer, Make.Offer(3, "B")]);
        var plan = SelectionPlanner.Plan(catalog, SelectionRequest.ForAll());
        Assert.Equal([Make.Id(3)], plan.Identities);
        Assert.True(plan.CanProceed);
        Assert.Equal(2, plan.Excluded.Count(x => x.Reason == ExclusionReason.CompetingPackages));
    }

    [Fact]
    public void Checking_two_packages_for_one_device_blocks_the_plan_until_one_is_chosen()
    {
        var catalog = Make.Catalog([Make.Device("A")], [Make.Offer(1, "A"), Make.Offer(2, "A")]);
        var both = SelectionPlanner.Plan(catalog, SelectionRequest.ForSelected(Make.Set(A, B)));
        Assert.True(both.IsBlocked);
        Assert.False(both.CanProceed);
        Assert.Equal([A], SelectionPlanner.Plan(catalog, SelectionRequest.ForSingle(A)).Identities);
    }

    [Fact]
    public void Recommended_beats_optional_for_the_same_device_when_optional_is_opted_in()
    {
        var catalog = Make.Catalog([Make.Device("A")], [Make.Offer(1, "A"), Make.Offer(2, "A", optional: true)]);
        var plan = SelectionPlanner.Plan(catalog, SelectionRequest.ForAll(includeOptional: true));
        Assert.Equal([A], plan.Identities);
        Assert.Equal(ExclusionReason.RecommendedPreferred, Assert.Single(plan.Excluded).Reason);
    }

    [Fact]
    public void An_extension_package_does_not_compete_with_the_base_driver()
    {
        var catalog = Make.Catalog([Make.Device("A")], [Make.Offer(1, "A"), Make.Offer(2, "A", driverClass: "Extension")]);
        Assert.Equal(2, SelectionPlanner.Plan(catalog, SelectionRequest.ForAll()).Count);
    }

    [Fact]
    public void Plan_is_frozen_when_the_checked_set_changes_later()
    {
        var ticked = Make.Set(B);
        var plan = SelectionPlanner.Plan(Scenario(), SelectionRequest.ForSelected(ticked));
        ticked.Add(A);
        Assert.Equal([B], plan.Identities);
    }
}
