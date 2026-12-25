using System.Globalization;
using System.Text;
using DriverFlow.Core.Devices;
using DriverFlow.Core.Offers;
using DriverFlow.Core.Scanning;

namespace DriverFlow.Core.SystemInfo;

/// <summary>Facts about this PC. No serial number, computer name or account name is ever collected.</summary>
public sealed record SystemSummary
{
    public string? Manufacturer { get; init; }
    public string? Model { get; init; }

    /// <summary>Maker of the mainboard. Self-built PCs often name no PC maker.</summary>
    public string? BoardManufacturer { get; init; }
    public string? Processor { get; init; }
    public long? MemoryBytes { get; init; }
    public required string WindowsName { get; init; }
    public required string WindowsBuild { get; init; }
    public string? Architecture { get; init; }
    public string? FirmwareVendor { get; init; }
    public string? FirmwareVersion { get; init; }
    public string? FirmwareDate { get; init; }
}

/// <summary>Builds the shareable report. It is redacted by construction: IDs are never written.</summary>
public static class SystemReport
{
    public static string Build(SystemSummary system, ScanSnapshot? scan, string appVersion, DateTimeOffset now)
    {
        var text = new StringBuilder();
        text.AppendLine("DriverFlow system report");
        text.AppendLine(CultureInfo.InvariantCulture, $"Created {now:yyyy-MM-dd HH:mm} by DriverFlow {appVersion}");
        text.AppendLine("Left out: hardware IDs, device instance IDs, serial numbers, computer name, account name, and the names of");
        text.AppendLine("Bluetooth, phone, printer, sound output and network devices, because people often choose those themselves.");
        text.AppendLine().AppendLine("System");
        Line("PC", Join(system.Manufacturer, system.Model));
        Line("Windows", $"{system.WindowsName}, build {system.WindowsBuild}, {system.Architecture}");
        Line("Processor", system.Processor);
        Line("Memory", system.MemoryBytes is { } bytes ? string.Create(CultureInfo.InvariantCulture, $"{bytes / 1073741824.0:0.#} GB") : null);
        Line("Firmware", Join(system.FirmwareVendor, system.FirmwareVersion, system.FirmwareDate));

        if (scan is null)
        {
            text.AppendLine().AppendLine("No scan has been run in this session.");
            return text.ToString();
        }

        text.AppendLine().AppendLine("Online search");
        Line("Source", scan.Search?.Source);
        Line("Result", scan.Search?.Status.ToString());
        if (scan.Search?.HResult is { } hr) Line("Code", $"0x{hr:X8}");
        Line("Packages offered", scan.Offers.Count.ToString(CultureInfo.InvariantCulture));

        var attention = scan.Devices.Select(d => (Device: d, Health: DeviceHealth.FromProblemCode(d.ProblemCode))).Where(x => x.Health.NeedsAttention).ToList();
        text.AppendLine().AppendLine(CultureInfo.InvariantCulture, $"Devices that need attention ({attention.Count})");
        foreach (var (device, health) in attention) text.AppendLine(CultureInfo.InvariantCulture, $"  {ShareableName(device)}: {health.Explanation}");

        text.AppendLine().AppendLine(CultureInfo.InvariantCulture, $"Packages offered ({scan.Offers.Count})");
        foreach (var offer in scan.Offers) text.AppendLine(CultureInfo.InvariantCulture, $"  {offer.Offer.Title}: {offer.Importance}, {offer.Eligibility}");

        text.AppendLine().AppendLine(CultureInfo.InvariantCulture, $"Present devices ({scan.Devices.Count})");
        foreach (var group in scan.Devices.GroupBy(d => d.ClassName ?? "Other").OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"  {group.Key}");
            foreach (var d in group.OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase))
                text.AppendLine(CultureInfo.InvariantCulture, $"    {ShareableName(d)} | {d.DriverProvider ?? "no provider"} | {d.DriverVersion ?? "no version"} | {d.DriverDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "no date"}");
        }

        return text.ToString();

        void Line(string label, string? value) => text.AppendLine(CultureInfo.InvariantCulture, $"  {label}: {(string.IsNullOrWhiteSpace(value) ? "not available" : value)}");
    }

    /// <summary>Names from a driver are safe to share. Names a person can set, such as "Ana's phone", are not.</summary>
    private static string ShareableName(DeviceRecord device)
    {
        var chosen = device.InstanceId.StartsWith("BTH", StringComparison.OrdinalIgnoreCase)
            || device.InstanceId.StartsWith(@"SWD\", StringComparison.OrdinalIgnoreCase)
            || device.ClassName is "WPD" or "Bluetooth" or "PrintQueue" or "Printer" or "AudioEndpoint" or "Image" or "DiskDrive" or "Volume";
        return chosen ? $"{device.ClassName ?? "Unknown"} device (name left out)" : device.Name;
    }

    private static string Join(params string?[] parts) => string.Join(" ", parts.Where(p => !string.IsNullOrWhiteSpace(p)));
}
