using System.Globalization;
using DriverFlow.Core.Backup;
using DriverFlow.Core.Devices;
using Windows.Win32;
using Windows.Win32.Devices.DeviceAndDriverInstallation;

namespace DriverFlow.Windows.Packages;

public interface IDriverPackageCatalog
{
    /// <summary>Third-party packages in the driver store. Needs no administrator rights.</summary>
    Task<IReadOnlyList<DriverPackage>> ListAsync(IReadOnlyList<DeviceRecord> devices, CancellationToken token);
}

/// <summary>Reads oemNN.inf directly. PnPUtil's text output is translated, so it is not parsed.</summary>
public sealed class DriverPackageCatalog : IDriverPackageCatalog
{
    public static string InfFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "INF");

    public Task<IReadOnlyList<DriverPackage>> ListAsync(IReadOnlyList<DeviceRecord> devices, CancellationToken token) => Task.Run<IReadOnlyList<DriverPackage>>(() =>
    {
        var users = devices.Where(d => d.UsesThirdPartyPackage).ToLookup(d => d.InfName!, d => d.Name, StringComparer.OrdinalIgnoreCase);
        var packages = new List<DriverPackage>();
        foreach (var file in Directory.EnumerateFiles(InfFolder, "oem*.inf"))
        {
            token.ThrowIfCancellationRequested();
            var name = Path.GetFileName(file);
            if (BackupRules.IsPublishedInfName(name)) packages.Add(Read(file, name) with { UsedBy = [.. users[name].Order(StringComparer.CurrentCultureIgnoreCase)] });
        }

        return packages.OrderBy(p => p.UsedBy.Count == 0).ThenBy(p => p.Provider, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(p => p.ClassName, StringComparer.CurrentCultureIgnoreCase).ThenBy(p => p.PublishedName, StringComparer.OrdinalIgnoreCase).ToList();
    }, token);

    public static unsafe DriverPackage Read(string file, string publishedName)
    {
        var package = new DriverPackage { PublishedName = publishedName };
        var inf = PInvoke.SetupOpenInfFile(file, null, INF_STYLE.INF_STYLE_WIN4);
        if (inf is null || inf == (void*)-1) return package;
        try
        {
            // DriverVer = mm/dd/yyyy,w.x.y.z in every culture.
            var hasDate = DateOnly.TryParseExact(Field(inf, "DriverVer", 1), ["M/d/yyyy", "M-d-yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var date);
            return package with
            {
                Provider = Field(inf, "Provider", 1),
                ClassName = Field(inf, "Class", 1),
                Version = Field(inf, "DriverVer", 2),
                Date = hasDate ? date : null,
            };
        }
        finally
        {
            PInvoke.SetupCloseInfFile(inf);
        }
    }

    private static unsafe string? Field(void* inf, string key, uint index)
    {
        if (!PInvoke.SetupFindFirstLine(inf, "Version", key, out var line)) return null;
        Span<char> buffer = stackalloc char[512];
        if (!PInvoke.SetupGetStringField(in line, index, buffer, out var length) || length < 2) return null;
        var text = new string(buffer[..(int)(length - 1)]).Trim();
        return text.Length == 0 ? null : text;
    }
}
