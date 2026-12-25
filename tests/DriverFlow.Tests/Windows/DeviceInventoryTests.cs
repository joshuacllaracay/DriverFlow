using System.Diagnostics;
using DriverFlow.Windows.Devices;

namespace DriverFlow.Tests.Windows;

public class DeviceInventoryTests
{
    // Reads this PC's device list. Output holds counts and times only, never names or IDs.
    [Fact]
    public async Task Present_devices_are_read_once_each_with_usable_fields()
    {
        var ct = TestContext.Current.CancellationToken;
        var inventory = new SetupApiDeviceInventory();
        var times = new List<double>();
        for (var i = 0; i < 5; i++)
        {
            var clock = Stopwatch.StartNew();
            await inventory.ReadAsync(ct);
            times.Add(clock.Elapsed.TotalMilliseconds);
        }

        var result = await inventory.ReadAsync(ct);
        TestContext.Current.TestOutputHelper!.WriteLine(
            $"devices={result.Devices.Count} unreadable={result.UnreadableDevices} withDriver={result.Devices.Count(d => d.HasInstalledDriver)} " +
            $"thirdParty={result.Devices.Count(d => d.UsesThirdPartyPackage)} withDate={result.Devices.Count(d => d.DriverDate is not null)} " +
            $"noStatus={result.Devices.Count(d => d.ProblemCode is null)} problems={result.Devices.Count(d => d.ProblemCode > 0)} " +
            $"ms={string.Join(",", times.Select(t => t.ToString("F0")))}");

        Assert.True(result.Devices.Count > 20);
        Assert.Equal(result.Devices.Count, result.Devices.Select(d => d.InstanceId).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Contains(result.Devices, d => d.HardwareIds.Count > 0 && d.ClassGuid is not null && d.DriverVersion is not null && d.DriverDate is not null);
        // Counts, so that a failure never prints this PC's hardware IDs.
        Assert.Equal(0, result.Devices.Count(d => (d.Name + d.InstanceId + d.DriverVersion).Contains('\0')));
        // Intel stamps chipset packages 1968-07-18 on purpose, so old dates are valid data.
        Assert.Equal(0, result.Devices.Count(d => d.DriverDate is { } date && (date.Year < 1960 || date.Year > DateTime.Now.Year + 1)));
    }

    [Fact]
    public async Task A_cancelled_read_stops() =>
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new SetupApiDeviceInventory().ReadAsync(new CancellationToken(true)));
}
