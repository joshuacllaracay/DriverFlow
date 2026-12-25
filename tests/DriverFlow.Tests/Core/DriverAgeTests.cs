using DriverFlow.Core.Devices;
using DriverFlow.Core.SystemInfo;
using DriverFlow.Tests.Fakes;

namespace DriverFlow.Tests.Core;

public class DriverAgeTests
{
    private static readonly DateOnly Today = new(2026, 6, 15);

    private static DeviceRecord Device(string key, DateOnly? date, string inf = "oem1.inf") =>
        Make.Device(key) with { DriverDate = date, InfName = inf };

    private static IReadOnlyList<OlderDriver> Find(params DeviceRecord[] devices) => DriverAge.FindOlder(devices, [], Today);

    [Theory]
    [InlineData("2025-06-15", 12)]
    [InlineData("2025-06-16", 11)]
    [InlineData("2026-06-15", 0)]
    [InlineData("2020-01-31", 76)]
    [InlineData("2026-06-16", null)]
    [InlineData("1968-07-18", null)]
    public void Age_counts_whole_months_and_ignores_placeholder_and_future_dates(string date, int? months) =>
        Assert.Equal(months, DriverAge.InMonths(DateOnly.Parse(date, System.Globalization.CultureInfo.InvariantCulture), Today));

    [Fact]
    public void Only_drivers_of_a_year_or_more_are_listed_oldest_first()
    {
        var found = Find(Device("A", new(2025, 6, 15), "oem1.inf"), Device("B", new(2025, 6, 16), "oem2.inf"), Device("C", new(2019, 1, 1), "oem3.inf"), Device("D", null, "oem4.inf"));
        Assert.Equal(["Device C", "Device A"], found.Select(f => f.Devices[0].Name));
    }

    [Fact]
    public void Devices_on_the_same_driver_release_are_counted_once()
    {
        var older = Assert.Single(Find(Device("B", new(2020, 1, 1)), Device("A", new(2020, 1, 1), "oem2.inf"), Device("C", new(2020, 1, 1))));
        Assert.False(older.IsChipset);
        Assert.Equal(["Device A", "Device B", "Device C"], older.Devices.Select(d => d.Name));
    }

    [Fact]
    public void Chipset_parts_form_one_entry_whatever_their_versions()
    {
        DeviceRecord Part(string key, int year) => Device(key, new(year, 1, 1), $"oem{key.Length + year}.inf") with { ClassGuid = new Guid("4d36e97d-e325-11ce-bfc1-08002be10318"), DriverVersion = $"{year}.0.0.0" };
        var found = Find(Part("A", 2023), Part("B", 2019), Part("C", 2026), Device("N", new(2024, 1, 1)));
        Assert.Equal(2, found.Count);
        Assert.True(found[0].IsChipset);
        Assert.Equal(["Device B", "Device A"], found[0].Devices.Select(d => d.Name));
        Assert.Equal(89, found[0].Months);
        Assert.False(Assert.Single(Find(Part("A", 2023))).IsChipset);
    }

    [Theory]
    [InlineData("Acer", "Intel", "Acer")]
    [InlineData("System manufacturer", "ASUSTeK COMPUTER INC.", "ASUS")]
    [InlineData("To Be Filled By O.E.M.", null, null)]
    public void Self_built_pcs_use_the_mainboard_maker(string? pc, string? board, string? vendor) =>
        Assert.Equal(vendor, OemSupport.FindForPc(new() { Manufacturer = pc, BoardManufacturer = board, WindowsName = "", WindowsBuild = "" })?.Vendor);

    [Fact]
    public void Built_in_virtual_and_unrelated_devices_are_left_out()
    {
        var old = new DateOnly(2006, 6, 21);
        Assert.Empty(Find(
            Device("A", old, "netrtl.inf"),
            Device("B", old) with { DriverProvider = "Microsoft" },
            Device("C", old) with { InstanceId = @"ROOT\NET\0000" },
            Device("D", old) with { InstanceId = @"SWD\VPN\0" },
            Device("E", old) with { ClassGuid = new Guid("5c4c3332-344d-483c-8739-259e934c9cc8") },
            Device("F", old) with { ClassGuid = null }));
    }

    [Fact]
    public void An_offered_update_replaces_the_hint_but_an_add_on_or_an_ignored_package_does_not()
    {
        DeviceRecord[] devices = [Device("A", new(2020, 1, 1))];
        Assert.Empty(DriverAge.FindOlder(devices, Make.Catalog(devices, [Make.Offer(1, "A")]), Today));
        Assert.Single(DriverAge.FindOlder(devices, Make.Catalog(devices, [Make.Offer(1, "A", driverClass: "Extension")]), Today));
        Assert.Single(DriverAge.FindOlder(devices, Make.Catalog(devices, [Make.Offer(1, "A")], Make.Id(1)), Today));
    }

    [Theory]
    [InlineData("NVIDIA", "32.0.15.8180", "581.80")]
    [InlineData("NVIDIA", "31.0.15.5186", "551.86")]
    [InlineData("NVIDIA", "32.0.16.0123", "601.23")]
    [InlineData("NVIDIA", "unknown", null)]
    [InlineData("NVIDIA", null, null)]
    [InlineData("Intel Corporation", "32.0.101.7080", null)]
    public void Nvidia_versions_are_shown_as_its_site_writes_them(string provider, string? version, string? expected) =>
        Assert.Equal(expected, DriverAge.MakerVersion(Make.Device("G", classGuid: Make.DisplayClass) with { DriverProvider = provider, DriverVersion = version }));

    [Theory]
    [InlineData("NVIDIA", "Contoso", "NVIDIA")]
    [InlineData("Microsoft", "Intel Corporation", "Intel")]
    [InlineData("Killer", null, "Intel")]
    [InlineData("Microsoft", "Microsoft", null)]
    [InlineData("Contoso", null, null)]
    [InlineData(null, null, null)]
    public void The_link_goes_to_the_part_maker_and_never_to_surface_support(string? provider, string? manufacturer, string? vendor) =>
        Assert.Equal(vendor, OemSupport.FindForDevice(provider, manufacturer)?.Vendor);
}
