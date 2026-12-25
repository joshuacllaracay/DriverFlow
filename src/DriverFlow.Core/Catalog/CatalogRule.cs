using System.Globalization;
using System.Text.RegularExpressions;
using DriverFlow.Core.Devices;
using DriverFlow.Core.Offers;

namespace DriverFlow.Core.Catalog;

/// <summary>
/// Decides whether a catalog package is an update for a device. The catalog lists every package ever
/// published, for every PC, so a match needs more proof here than one that Windows Update offers.
/// The app and the elevated helper use this same rule.
/// </summary>
public static partial class CatalogRule
{
    public const string SourceName = "Microsoft Update Catalog";

    [GeneratedRegex(@"^\d{1,9}(\.\d{1,9}){1,3}$", RegexOptions.CultureInvariant)]
    private static partial Regex VersionPattern();

    // "Windows 11 Client, version 24H2 and later", "Windows - Client, version 21H2 and later", "Windows 10, Vibranium
    // and later". Editions in S mode take no other drivers, and server versions are not meant.
    [GeneratedRegex(@"Windows (?<name>10|11( Client)?|- Client)(?! S\b)(,\s*|\s+)(version (?<release>\w{4})\s+|[A-Za-z][A-Za-z ]{0,40}?\s+)?and later", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 1000)]
    private static partial Regex ProductPattern();

    // First builds of each release. An unknown release counts as newer than this PC.
    private static readonly Dictionary<string, int> Builds = new(StringComparer.OrdinalIgnoreCase)
    {
        ["21H2"] = 22000, ["22H2"] = 22621, ["23H2"] = 22631, ["24H2"] = 26100, ["25H2"] = 26200, ["26H1"] = 28000,
    };

    // ID forms that name a hardware or component model. Others can hold addresses or names people chose.
    private static readonly string[] SearchableIds = [@"PCI\", @"USB\", @"HDAUDIO\", @"INTELAUDIO\", @"ACPI\", @"HID\", @"SWC\"];

    private static readonly HashSet<string> StorageClasses = new(StringComparer.OrdinalIgnoreCase) { "SCSIAdapter", "HDC", "DiskDrive", "Volume" };

    /// <summary>Windows starts from these. A wrong one can leave the PC unable to start.</summary>
    public static bool IsStorage(string? driverClass) => driverClass is not null && StorageClasses.Contains(driverClass);

    /// <summary>The model IDs to look up for a device, most precise first. Empty means the device is not looked up.</summary>
    public static IReadOnlyList<string> SearchIds(DeviceRecord device)
    {
        if (string.IsNullOrEmpty(device.ClassName) || device.ClassGuid == PackageTypePolicy.FirmwareClass) return [];
        var missing = device.ProblemCode == 28;
        // A placeholder date marks packages that only give a part its name. There is nothing in them to update.
        if (!missing && device.DriverDate is { } date && !DriverAge.IsRealDate(date)) return [];
        if (!missing && (!device.UsesThirdPartyPackage || device.DriverProvider?.StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase) == true)) return [];

        var ids = device.HardwareIds.Concat(device.CompatibleIds).ToList();
        string?[] wanted =
        [
            missing ? null : device.MatchingDeviceId,
            // A package made for this exact PC model is at least as precise as any current match.
            ids.FirstOrDefault(i => i.Contains("SUBSYS_", StringComparison.OrdinalIgnoreCase) && !i.Contains("REV_", StringComparison.OrdinalIgnoreCase)),
            // Shortest form that still names vendor and model. It cannot replace a more precise current match.
            missing ? ids.Where(i => ModelPattern().IsMatch(i)).MinBy(i => i.Length) : null,
        ];
        return [.. wanted.OfType<string>().Where(i => SearchableIds.Any(p => i.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
            .Select(i => i.ToUpperInvariant()).Distinct()];
    }

    [GeneratedRegex(@"^(PCI\\VEN_\w{4}&DEV_\w{4}|USB\\VID_\w{4}&PID_\w{4}(&MI_\w{2})?|HDAUDIO\\FUNC_\w{2}&VEN_\w{4}&DEV_\w{4}|ACPI\\VEN_\w{4}&DEV_\w{4}|HID\\VID_\w{4}&PID_\w{4}(&MI_\w{2})?(&COL\w{2})?)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ModelPattern();

    /// <summary>True when one of the listed Windows versions covers this PC.</summary>
    public static bool FitsWindows(string products, int build) =>
        ProductPattern().Matches(products).Any(m => m.Groups["name"].Value == "10"
            || !m.Groups["release"].Success
            || (Builds.TryGetValue(m.Groups["release"].Value, out var first) && first <= build));

    /// <summary>Turns details into an offer, or null when the package is not for 64-bit Windows PCs or its version is unusable.</summary>
    public static DriverOffer? ToOffer(CatalogDetails details)
    {
        if (!details.Architecture.Contains("AMD64", StringComparison.OrdinalIgnoreCase) || !VersionPattern().IsMatch(details.Version) || details.Date is null) return null;
        return new()
        {
            Identity = PackageIdentity.ForCatalog(details.Id),
            Title = details.Title,
            Source = SourceName,
            TargetIds = details.HardwareIds,
            DriverClass = ClassFromTitle(details.Title),
            Provider = details.Provider,
            DriverDate = details.Date,
            Version = details.Version,
            MaxDownloadBytes = details.Size,
            // Windows Update did not choose this package for this PC, so it is never "recommended".
            BrowseOnly = true,
            MayRequestInput = details.MayRequestInput,
            MayRequireRestart = details.MayRequireRestart,
        };
    }

    // The catalog's own class field says "Other hardware" for most packages. Titles carry the setup class:
    // "Intel net Driver Update (24.40.0.4)" or "Intel - System - 1.41.1423.0". Without one the type is unknown.
    private static string? ClassFromTitle(string title)
    {
        var match = TitleClass().Match(title);
        return match.Success ? match.Groups["class"].Value : null;
    }

    [GeneratedRegex(@"(\s-\s(?<class>[A-Za-z]{3,24})\s-\s|\s(?<class>Display|Net|MEDIA|System|SoftwareComponent|Bluetooth|Camera|Image|USB|USBDevice|HIDClass|SCSIAdapter|HDC|MTD|Mouse|Keyboard|Monitor|Printer|PrintQueue|Biometric|Sensor|Ports|Extension|Firmware|SecurityDevices|Battery|AudioProcessingObject|ComputeAccelerator|Modem|SmartCardReader|WPD)\sDriver Update\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 1000)]
    private static partial Regex TitleClass();

    /// <summary>
    /// True when the package fits the device at least as precisely as its current driver, is of the same
    /// class, and is newer by both date and version. Windows compares precision first and date second, so
    /// a package that fails here would not replace the current driver anyway.
    /// </summary>
    public static bool IsUpdateFor(DriverOffer offer, DeviceRecord device) =>
        string.Equals(offer.DriverClass, device.ClassName, StringComparison.OrdinalIgnoreCase) && Fits(offer, device);

    /// <summary>
    /// Like <see cref="IsUpdateFor"/> for a package that does not say what type it is. It may be an add-on for
    /// the device and not a newer driver, so it is shown as unclear and never installed.
    /// </summary>
    public static bool MayBeUpdateFor(DriverOffer offer, DeviceRecord device) => offer.DriverClass is null && Fits(offer, device);

    private static bool Fits(DriverOffer offer, DeviceRecord device)
    {
        var rank = Rank(device, offer.TargetIds);
        if (rank < 0) return false;
        if (device.ProblemCode == 28) return true;
        if (device.MatchingDeviceId is not { } current || !device.UsesThirdPartyPackage) return false;
        var currentRank = Rank(device, [current]);
        return currentRank >= 0 && rank <= currentRank && IsNewer(offer.Version, offer.DriverDate, device);
    }

    /// <summary>Position of the best matching ID in Windows' own order, or -1.</summary>
    private static int Rank(DeviceRecord device, IReadOnlyList<string> targets)
    {
        var wanted = targets.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var position = 0;
        foreach (var id in device.HardwareIds.Concat(device.CompatibleIds))
        {
            if (wanted.Contains(id)) return position;
            position++;
        }

        return -1;
    }

    /// <summary>Both must agree: a later date with a lower version, or the reverse, is not called newer.</summary>
    public static bool IsNewer(string? version, DateOnly? date, DeviceRecord device)
    {
        if (version is null || date is not { } offered || device.DriverVersion is not { } installed || device.DriverDate is not { } made) return false;
        // Placeholder dates such as Intel's 1968 can only be compared with each other.
        if (DriverAge.IsRealDate(offered) != DriverAge.IsRealDate(made)) return false;
        return CompareVersions(version, installed) > 0 && offered >= made;
    }

    public static int CompareVersions(string a, string b)
    {
        var x = Parts(a);
        var y = Parts(b);
        for (var i = 0; i < 4; i++)
        {
            if (x[i] != y[i]) return x[i].CompareTo(y[i]);
        }

        return 0;

        static long[] Parts(string version)
        {
            var parts = new long[4];
            var text = version.Split('.');
            for (var i = 0; i < Math.Min(4, text.Length); i++) _ = long.TryParse(text[i], NumberStyles.None, CultureInfo.InvariantCulture, out parts[i]);
            return parts;
        }
    }
}
