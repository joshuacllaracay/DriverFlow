using DriverFlow.Core.Devices;
using DriverFlow.Core.Offers;
using DriverFlow.Tests.Fakes;

namespace DriverFlow.Tests.Core;

public class OfferMatcherTests
{
    [Fact]
    public void Duplicate_identities_collapse_and_keep_every_target()
    {
        var match = Assert.Single(Make.Catalog([Make.Device("A"), Make.Device("B")], [Make.Offer(1, "A"), Make.Offer(1, "B")]));
        Assert.Equal(2, match.Targets.Count);
        Assert.Equal(OfferEligibility.Eligible, match.Eligibility);
    }

    [Theory]
    [InlineData(false, false, OfferImportance.Recommended)]
    [InlineData(false, true, OfferImportance.Optional)]
    [InlineData(true, false, OfferImportance.Optional)]
    [InlineData(false, null, OfferImportance.Optional)]
    public void Disagreeing_duplicates_take_the_more_restrictive_importance(bool? first, bool? second, OfferImportance expected) =>
        Assert.Equal(expected, Assert.Single(Make.Catalog([Make.Device("A")], [Make.Offer(1, "A", first), Make.Offer(1, "A", second)])).Importance);

    [Fact]
    public void Unknown_browse_only_is_treated_as_optional() =>
        Assert.Equal(OfferImportance.Optional, Assert.Single(Make.Catalog([Make.Device("A")], [Make.Offer(1, "A", optional: null)])).Importance);

    [Fact]
    public void Optional_deployment_is_optional_even_when_not_browse_only() =>
        Assert.Equal(OfferImportance.Optional, Assert.Single(Make.Catalog([Make.Device("A")], [Make.Offer(1, "A") with { IsOptionalDeployment = true }])).Importance);

    [Fact]
    public void Matching_ignores_case_but_never_uses_the_display_name()
    {
        var byId = Make.Offer(1, "x") with { TargetIds = [@"test\ven_a"] };
        var byName = Make.Offer(2, "x", title: "Device A") with { TargetIds = [], Model = "Device A" };
        var catalog = Make.Catalog([Make.Device("A")], [byId, byName]);
        Assert.Equal(OfferEligibility.Eligible, catalog.Single(o => o.Identity == Make.Id(1)).Eligibility);
        Assert.Equal(OfferEligibility.NoMatchingDevice, catalog.Single(o => o.Identity == Make.Id(2)).Eligibility);
    }

    [Fact]
    public void A_shared_package_lists_every_target_device()
    {
        var twin = Make.Device("A") with { InstanceId = @"TEST\A\1", Name = "Twin" };
        var match = Assert.Single(Make.Catalog([Make.Device("A"), twin], [Make.Offer(1, "A")]));
        Assert.Equal(["Device A", "Twin"], match.Targets.Select(t => t.Device.Name));
        Assert.True(match.IsSelectable);
    }

    [Fact]
    public void A_generic_compatible_id_reaching_several_devices_is_ambiguous()
    {
        DeviceRecord[] devices = [Make.Device("A", compatible: [@"TEST\GENERIC"]), Make.Device("B", compatible: [@"TEST\GENERIC"])];
        var offer = Make.Offer(1, "x") with { TargetIds = [@"TEST\GENERIC"] };
        Assert.Equal(OfferEligibility.AmbiguousMatch, Assert.Single(Make.Catalog(devices, [offer])).Eligibility);
        Assert.Equal(MatchKind.CompatibleId, Assert.Single(Assert.Single(Make.Catalog(devices[..1], [offer])).Targets).Kind);
    }

    [Fact]
    public void A_hardware_id_shared_by_different_classes_is_ambiguous()
    {
        var other = Make.Device("A", classGuid: Make.DisplayClass) with { InstanceId = @"TEST\A\1" };
        Assert.Equal(OfferEligibility.AmbiguousMatch, Assert.Single(Make.Catalog([Make.Device("A"), other], [Make.Offer(1, "A")])).Eligibility);
    }

    [Fact]
    public void Firmware_is_excluded_by_class_id_or_device_class_without_help_from_the_title()
    {
        var byClass = Make.Offer(1, "A", driverClass: "firmware");
        var byId = Make.Offer(2, "A") with { TargetIds = [@"UEFI\RES_{00000000-0000-0000-0000-000000000001}"] };
        var byDevice = Make.Offer(3, "F");
        var firmwareDevice = Make.Device("F", classGuid: PackageTypePolicy.FirmwareClass, className: null);
        Assert.All(Make.Catalog([Make.Device("A"), firmwareDevice], [byClass, byId, byDevice]),
            o => Assert.Equal(OfferEligibility.Firmware, o.Eligibility));
    }

    [Theory]
    [InlineData("Contoso Dock Firmware 1.2", "Net")]
    [InlineData("Contoso BIOS 1.2", "System")]
    [InlineData("Contoso - Net - 1.2", null)]
    [InlineData("Contoso - Net - 1.2", " ")]
    public void Unclear_package_types_fail_closed(string title, string? driverClass) =>
        Assert.Equal(OfferEligibility.UncertainType,
            Assert.Single(Make.Catalog([Make.Device("A")], [Make.Offer(1, "A", title: title) with { DriverClass = driverClass }])).Eligibility);

    [Fact]
    public void Hidden_and_invalid_offers_are_never_selectable()
    {
        var hidden = Make.Offer(1, "A") with { IsHidden = true };
        var invalid = Make.Offer(2, "A") with { Identity = new PackageIdentity(Guid.Empty, 1) };
        Assert.Equal(OfferEligibility.HiddenByWindows, Assert.Single(Make.Catalog([Make.Device("A")], [hidden, invalid])).Eligibility);
    }

    [Theory]
    [InlineData("00000001-0000-0000-0000-000000000000/7", true)]
    [InlineData("00000001-0000-0000-0000-000000000000/-1", false)]
    [InlineData("00000001-0000-0000-0000-000000000000/ 7", false)]
    [InlineData("00000000-0000-0000-0000-000000000000/7", false)]
    [InlineData("00000001-0000-0000-0000-000000000000' or IsInstalled=1/7", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Identity_parsing_is_strict(string? text, bool valid) => Assert.Equal(valid, PackageIdentity.TryParse(text, out _));

    [Theory]
    [InlineData(28, DeviceHealthKind.MissingDriver)]
    [InlineData(22, DeviceHealthKind.Disabled)]
    [InlineData(0, DeviceHealthKind.Working)]
    [InlineData(14, DeviceHealthKind.NeedsRestart)]
    [InlineData(43, DeviceHealthKind.Problem)]
    [InlineData(999, DeviceHealthKind.Problem)]
    public void Problem_codes_are_described_without_claiming_corruption(int code, DeviceHealthKind kind)
    {
        var health = DeviceHealth.FromProblemCode(code);
        Assert.Equal(kind, health.Kind);
        Assert.DoesNotContain("corrupt", health.Explanation, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(DeviceHealthKind.Unknown, DeviceHealth.FromProblemCode(null).Kind);
    }
}
