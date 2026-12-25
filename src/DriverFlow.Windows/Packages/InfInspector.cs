using System.Runtime.InteropServices;
using System.Text;
using DriverFlow.Core.Devices;
using Windows.Win32;
using Windows.Win32.Devices.DeviceAndDriverInstallation;

namespace DriverFlow.Windows.Packages;

/// <summary>Read-only questions about an INF file.</summary>
public static class InfInspector
{
    /// <summary>True only when Windows verifies the INF through its catalog. Every doubt is a no.</summary>
    public static bool IsSigned(string infPath)
    {
        var signer = new SP_INF_SIGNER_INFO_V2_W { cbSize = (uint)Marshal.SizeOf<SP_INF_SIGNER_INFO_V2_W>() };
        return PInvoke.SetupVerifyInfFile(infPath, null, ref signer);
    }

    /// <summary>True only for drivers that Microsoft itself signed after its hardware program checked them.</summary>
    public static bool IsSignedByMicrosoft(string infPath)
    {
        var signer = new SP_INF_SIGNER_INFO_V2_W { cbSize = (uint)Marshal.SizeOf<SP_INF_SIGNER_INFO_V2_W>() };
        return PInvoke.SetupVerifyInfFile(infPath, null, ref signer)
            && signer.DigitalSigner.ToString().StartsWith("Microsoft Windows", StringComparison.Ordinal);
    }

    /// <summary>True when the INF names a hardware or compatible ID of one of these devices.</summary>
    public static bool MatchesAnyDevice(string infPath, IReadOnlyList<DeviceRecord> devices)
    {
        var ids = devices.SelectMany(d => d.HardwareIds.Concat(d.CompatibleIds)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var line in File.ReadLines(infPath, Detect(infPath)))
        {
            var comment = line.IndexOf(';');
            var text = comment < 0 ? line : line[..comment];
            if (!text.Contains('=')) continue;
            foreach (var part in text[(text.IndexOf('=') + 1)..].Split(','))
            {
                if (ids.Contains(part.Trim().Trim('"'))) return true;
            }
        }

        return false;
    }

    private static Encoding Detect(string path)
    {
        Span<byte> start = stackalloc byte[4];
        using var stream = File.OpenRead(path);
        var read = stream.ReadAtLeast(start, 4, throwOnEndOfStream: false);
        // Some INF files are UTF-16 without a byte order mark. ASCII text then has a zero in byte 2.
        return read >= 2 && ((start[0] == 0xFF && start[1] == 0xFE) || start[1] == 0) ? Encoding.Unicode : Encoding.Latin1;
    }
}
