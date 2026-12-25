using System.Runtime.InteropServices;
using DriverFlow.Core.SystemInfo;
using Microsoft.Win32;
using Windows.Win32;
using Windows.Win32.System.SystemInformation;

namespace DriverFlow.Windows.SystemInfo;

public interface ISystemSummaryReader
{
    Task<SystemSummary> ReadAsync();
}

public sealed class SystemSummaryReader : ISystemSummaryReader
{
    public Task<SystemSummary> ReadAsync() => Task.Run(Read);

    private static SystemSummary Read()
    {
        const string Bios = @"HARDWARE\DESCRIPTION\System\BIOS";
        const string Current = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";
        var build = Environment.OSVersion.Version.Build;
        // Windows 11 still calls itself Windows 10 in ProductName, so the build number decides.
        var edition = Text(Current, "EditionID") switch { "Core" or "CoreSingleLanguage" => " Home", "Professional" => " Pro", "Enterprise" => " Enterprise", "Education" => " Education", _ => "" };
        var revision = Registry.LocalMachine.OpenSubKey(Current)?.GetValue("UBR") as int?;
        return new SystemSummary
        {
            Manufacturer = Text(Bios, "SystemManufacturer"),
            BoardManufacturer = Text(Bios, "BaseBoardManufacturer"),
            Model = Text(Bios, "SystemProductName"),
            Processor = Text(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString"),
            MemoryBytes = Memory(),
            WindowsName = (build >= 22000 ? "Windows 11" : "Windows 10") + edition + (Text(Current, "DisplayVersion") is { } v ? $" {v}" : ""),
            WindowsBuild = revision is null ? $"{build}" : $"{build}.{revision}",
            Architecture = RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant(),
            FirmwareVendor = Text(Bios, "BIOSVendor"),
            FirmwareVersion = Text(Bios, "BIOSVersion"),
            FirmwareDate = Text(Bios, "BIOSReleaseDate"),
        };
    }

    private static string? Text(string key, string value)
    {
        using var opened = Registry.LocalMachine.OpenSubKey(key);
        return opened?.GetValue(value) is string text && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;
    }

    private static long? Memory()
    {
        var status = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        return PInvoke.GlobalMemoryStatusEx(ref status) ? (long)status.ullTotalPhys : null;
    }
}
