using DriverFlow.Core.Offers;

namespace DriverFlow.Core.Devices;

/// <summary>Devices whose maker-supplied drivers can be looked up together, oldest first. Months is the oldest age.</summary>
public sealed record OlderDriver(string Key, IReadOnlyList<DeviceRecord> Devices, int Months)
{
    /// <summary>Several chipset parts with drivers of their own.</summary>
    public bool IsChipset => Key == "chipset" && Devices.Count > 1;
}

/// <summary>
/// Finds drivers old enough to be worth a look on the maker's site. Age says nothing about whether a
/// newer driver exists, so the result is a hint and never an update.
/// </summary>
public static class DriverAge
{
    public const int OlderAfterMonths = 12;

    private static readonly Guid Display = new("4d36e968-e325-11ce-bfc1-08002be10318");

    private static readonly Guid Chipset = new("4d36e97d-e325-11ce-bfc1-08002be10318"); // Named "System" in Windows.

    // Setup classes, because class names can be missing. These are parts whose makers publish drivers for people to install.
    private static readonly HashSet<Guid> Classes =
    [
        Display,
        new("4d36e96c-e325-11ce-bfc1-08002be10318"), // Media
        new("4d36e972-e325-11ce-bfc1-08002be10318"), // Net
        new("e0cbf06c-cd8b-4647-bb8a-263b43f0f974"), // Bluetooth
        new("36fc9e60-c465-11cf-8056-444553540000"), // USB
        Chipset,
        new("4d36e96a-e325-11ce-bfc1-08002be10318"), // Hdc
        new("4d36e97b-e325-11ce-bfc1-08002be10318"), // SCSIAdapter
        new("ca3e7ab9-b4c3-4ae6-8251-579ef933890f"), // Camera
        new("6bdd1fc6-810f-11d0-bec7-08002be2092f"), // Image
        new("4d36e979-e325-11ce-bfc1-08002be10318"), // Printer
        new("4d36e96f-e325-11ce-bfc1-08002be10318"), // Mouse
        new("4d36e96b-e325-11ce-bfc1-08002be10318"), // Keyboard
        new("745a17a0-74d3-11d0-b6fe-00a0c90f57da"), // HIDClass
        new("53d29ef7-377c-4d14-864b-eb3a85769359"), // Biometric
    ];

    /// <summary>
    /// False for the fixed old dates some makers stamp on purpose so that Windows ranks a package low.
    /// Intel, for one, uses 1968.
    /// </summary>
    public static bool IsRealDate(DateOnly date) => date.Year >= 1990;

    /// <summary>Whole months since the driver's date. Null without a usable date.</summary>
    public static int? InMonths(DateOnly? date, DateOnly today)
    {
        if (date is not { } made || !IsRealDate(made) || made > today) return null;
        var months = (today.Year - made.Year) * 12 + today.Month - made.Month;
        return today.Day < made.Day ? months - 1 : months;
    }

    /// <summary>
    /// The version as the maker's site writes it, or null when that is the same. NVIDIA's own number is the
    /// last five digits of the Windows one: 32.0.15.8180 is 581.80.
    /// </summary>
    public static string? MakerVersion(DeviceRecord device)
    {
        if (device.ClassGuid != Display || device.DriverProvider?.StartsWith("NVIDIA", StringComparison.OrdinalIgnoreCase) != true) return null;
        var parts = device.DriverVersion?.Split('.') ?? [];
        if (parts.Length != 4 || !parts.All(p => p.Length > 0 && p.All(char.IsAsciiDigit))) return null;
        var digits = parts[2] + parts[3].PadLeft(4, '0');
        return digits.Length < 5 ? null : $"{digits[^5..^2]}.{digits[^2..]}";
    }

    /// <summary>
    /// One entry per driver release, so that parts sharing one are not counted twice. Chipset parts come as a
    /// bundle from the PC maker and form a single entry.
    /// </summary>
    public static IReadOnlyList<OlderDriver> FindOlder(IEnumerable<DeviceRecord> devices, IEnumerable<MatchedOffer> offers, DateOnly today)
    {
        // A driver with an update on offer belongs under Updates. Add-on packages leave the driver itself as old as it was.
        var updated = offers.Where(o => o.IsSelectable && o.Role == PackageRole.Base)
            .SelectMany(o => o.Targets).Select(t => t.Device.InfName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. devices.Where(d => IsCandidate(d) && !updated.Contains(d.InfName) && InMonths(d.DriverDate, today) >= OlderAfterMonths)
            .GroupBy(d => d.ClassGuid == Chipset ? "chipset" : $"{d.DriverProvider}|{d.DriverVersion}|{d.DriverDate:yyyyMMdd}".ToLowerInvariant())
            .Select(g => new OlderDriver(g.Key, [.. g.OrderBy(d => d.DriverDate).ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)], g.Max(d => InMonths(d.DriverDate, today)!.Value)))
            .OrderByDescending(o => o.Months).ThenBy(o => o.Devices[0].Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    // Drivers from Microsoft come with Windows and are updated by it. ROOT and SWD devices are software, not hardware.
    private static bool IsCandidate(DeviceRecord d) =>
        d.UsesThirdPartyPackage
        && d.ClassGuid is { } type && Classes.Contains(type)
        && d.DriverProvider?.StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase) != true
        && !d.InstanceId.StartsWith(@"ROOT\", StringComparison.OrdinalIgnoreCase)
        && !d.InstanceId.StartsWith(@"SWD\", StringComparison.OrdinalIgnoreCase);
}
