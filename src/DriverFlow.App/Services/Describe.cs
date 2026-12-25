using System.Globalization;
using DriverFlow.Core.Devices;
using DriverFlow.Core.Installation;
using DriverFlow.Core.Offers;
using DriverFlow.Core.Scanning;
using DriverFlow.Core.Selection;

namespace DriverFlow.App.Services;

/// <summary>Every status sentence the interface shows, in one place.</summary>
public static class Describe
{
    public static string SearchStatus(SearchStatus status) => status switch
    {
        Core.Scanning.SearchStatus.Succeeded => "Windows Update search finished",
        Core.Scanning.SearchStatus.Partial => "Windows Update returned partial results",
        Core.Scanning.SearchStatus.Cancelled => "Search cancelled",
        Core.Scanning.SearchStatus.Offline => "Windows Update could not be reached",
        Core.Scanning.SearchStatus.AccessDenied => "Windows denied access to the update service",
        Core.Scanning.SearchStatus.BlockedByPolicy => "Your organization's policy blocks update searches",
        Core.Scanning.SearchStatus.ServiceUnavailable => "The Windows Update service is not available",
        Core.Scanning.SearchStatus.NotRequested => "Local devices only",
        _ => "The Windows Update search failed",
    };

    public static string SearchAdvice(OfferSearchResult search) => search.Status switch
    {
        Core.Scanning.SearchStatus.Partial => search.Limitation ?? "Some packages may be missing.",
        Core.Scanning.SearchStatus.Cancelled => "Your devices are listed below. Scan again to look for drivers.",
        Core.Scanning.SearchStatus.Offline => "Your devices are listed below. Check the internet connection, then scan again.",
        Core.Scanning.SearchStatus.AccessDenied => "Your devices are listed below. Ask the person who manages this PC.",
        Core.Scanning.SearchStatus.BlockedByPolicy => "Your devices are listed below. DriverFlow follows this policy and does not work around it.",
        Core.Scanning.SearchStatus.ServiceUnavailable => "Your devices are listed below. The service may be turned off or busy. Try again later.",
        Core.Scanning.SearchStatus.Failed => "Your devices are listed below. Try again later." + Code(search.HResult),
        _ => "",
    };

    /// <summary>The one thing about a scan's coverage worth telling. Null when everything was checked.</summary>
    public static (string Title, string Message)? Notice(ScanSnapshot? scan)
    {
        if (scan is null) return null;
        if (scan.InventoryError is { } error) return ("The device list is not available", error);
        if (scan.Search is { Status: not (Core.Scanning.SearchStatus.Succeeded or Core.Scanning.SearchStatus.NotRequested) } search) return (SearchStatus(search.Status), SearchAdvice(search));
        if (scan.CatalogBlocked is { } blocked) return ("Only Windows Update was searched", blocked);
        if (scan.Catalog is { Problem: { } problem }) return ("Not every driver was compared", problem);
        return null;
    }

    public static string Standing(DriverStanding standing) => standing switch
    {
        DriverStanding.UpToDate => "Up to date",
        DriverStanding.BuiltIn => "Windows driver",
        DriverStanding.NotListed => "Not in the catalog",
        DriverStanding.IncompleteSet => "Kept as a set",
        _ => "",
    };

    public static string StandingDetail(DriverStanding standing) => standing switch
    {
        DriverStanding.UpToDate => "Microsoft's Update Catalog has no newer driver for this model.",
        DriverStanding.BuiltIn => "This driver comes with Windows. Windows Update keeps it current.",
        DriverStanding.IncompleteSet => "This driver belongs to a set of parts that were released together. Microsoft's catalog has no newer version that fits all of them. A mix can cause trouble, so DriverFlow leaves the set as it is.",
        DriverStanding.NotListed => "The maker does not publish this driver in Microsoft's Update Catalog, so it could not be compared.",
        _ => "",
    };

    public static string Code(int? hresult) => hresult is { } hr && hr != 0 ? $" Code 0x{hr:X8}." : "";

    public static string Eligibility(OfferEligibility eligibility) => eligibility switch
    {
        OfferEligibility.Ignored => "Ignored",
        OfferEligibility.HiddenByWindows => "Hidden in Windows Update",
        OfferEligibility.NoMatchingDevice => "No matching device",
        OfferEligibility.AmbiguousMatch => "Unclear match",
        OfferEligibility.Firmware => "Firmware",
        OfferEligibility.UncertainType => "Unclear type",
        OfferEligibility.StorageDriver => "Storage driver",
        _ => "Available",
    };

    public static string EligibilityDetail(OfferEligibility eligibility) => eligibility switch
    {
        OfferEligibility.Ignored => "You chose to ignore this revision. Restore it to make it available again.",
        OfferEligibility.HiddenByWindows => "This update is hidden in Windows Update, so DriverFlow leaves it alone.",
        OfferEligibility.NoMatchingDevice => "None of this PC's present devices matches this package.",
        OfferEligibility.AmbiguousMatch => "This package could apply to several devices and it is not clear which one it is for.",
        OfferEligibility.Firmware => "DriverFlow does not install firmware or BIOS updates. Use Windows Update or your PC maker's tool.",
        OfferEligibility.StorageDriver => "Windows starts from storage, and a wrong driver can stop the PC from starting. DriverFlow shows that a newer one exists but does not install it. Use your PC maker's package for your exact model.",
        OfferEligibility.UncertainType => "Its description did not say clearly what kind of package this is, so DriverFlow does not install it.",
        _ => "",
    };

    public static string Exclusion(ExcludedPackage package) => package.Reason switch
    {
        ExclusionReason.NoLongerOffered => "No longer offered",
        ExclusionReason.OptionalNotRequested => "Optional",
        ExclusionReason.CompetingPackages => "Another package targets the same device",
        ExclusionReason.RecommendedPreferred => "A recommended package targets the same device",
        _ => Eligibility(package.Eligibility ?? OfferEligibility.UncertainType),
    };

    public static string Stage(InstallStage stage) => stage switch
    {
        InstallStage.StartingHelper => "Waiting for administrator approval",
        InstallStage.CheckingPackages => "Checking the packages with Windows Update again",
        InstallStage.WaitingForApproval => "Waiting for your approval in the DriverFlow helper window",
        InstallStage.CreatingRestorePoint => "Creating a restore point",
        InstallStage.BackingUp => "Backing up the current drivers",
        InstallStage.Downloading => "Downloading",
        InstallStage.Installing => "Installing",
        _ => "Finished",
    };

    public static string Package(PackageState state) => state switch
    {
        PackageState.Waiting => "Waiting",
        PackageState.Downloading => "Downloading",
        PackageState.Downloaded => "Downloaded, waiting to install",
        PackageState.Installing => "Installing",
        PackageState.Succeeded => "Windows reports success",
        PackageState.RestartRequired => "Restart needed to finish",
        PackageState.Failed => "Failed",
        PackageState.Skipped => "Skipped",
        _ => "Cancelled",
    };

    public static string Verification(VerificationResult result) => result.State switch
    {
        VerificationState.DriverChanged when result.VersionAfter is not null && result.VersionBefore != result.VersionAfter
            => $"Verified: the device now uses version {result.VersionAfter}.",
        VerificationState.DriverChanged => "Verified: the device now uses the new package.",
        VerificationState.Unchanged => "The device still uses its previous driver. Windows may rank that one higher.",
        VerificationState.AwaitingRestart => "This will be checked after a restart. Scan again then.",
        VerificationState.DeviceNotPresent => "The device is not present right now, so the result could not be checked.",
        VerificationState.NotMeasurable => "This package adds to the existing driver, so the driver version stays the same.",
        _ => "",
    };

    public static string End(SessionEnd end) => end switch
    {
        SessionEnd.Completed => "Finished",
        SessionEnd.Cancelled => "Cancelled",
        SessionEnd.ElevationDeclined => "Administrator approval was declined",
        SessionEnd.ApprovalDeclined => "You did not approve the packages",
        SessionEnd.Blocked => "Nothing was installed",
        SessionEnd.HelperUnavailable => "The helper could not start",
        _ => "The connection to the helper was lost",
    };

    /// <summary>Windows Update gives an upper limit. The catalog gives the real size.</summary>
    public static string Size(DriverOffer offer) => offer.MaxDownloadBytes is { } bytes
        ? (offer.Identity.IsCatalog ? "" : "Up to ") + Bytes(bytes) : "Size not given";

    /// <summary>The download of several packages together, or null when there are none.</summary>
    public static string? TotalSize(IReadOnlyCollection<DriverOffer> offers)
    {
        if (offers.Count == 0) return null;
        var known = offers.Where(o => o.MaxDownloadBytes is not null).ToList();
        if (known.Count == 0) return "size not given";
        return (known.Count < offers.Count ? "at least " : known.Exists(o => !o.Identity.IsCatalog) ? "up to " : "") + Bytes(known.Sum(o => o.MaxDownloadBytes!.Value));
    }

    /// <summary>"5.7 of 12.7 MB", with both numbers in the unit of the total.</summary>
    public static string Transfer(long done, long total)
    {
        var (factor, unit, format) = total switch
        {
            < 1024 * 1024 => (1024.0, "KB", "N0"),
            < 1024 * 1024 * 1024 => (1024.0 * 1024, "MB", "N1"),
            _ => (1024.0 * 1024 * 1024, "GB", "N2"),
        };
        return $"{(Math.Min(done, total) / factor).ToString(format, CultureInfo.CurrentCulture)} of {(total / factor).ToString(format, CultureInfo.CurrentCulture)} {unit}";
    }

    public static string Bytes(long bytes)
    {
        const double Kilo = 1024, Mega = Kilo * 1024, Giga = Mega * 1024;
        return bytes switch
        {
            < 1024 * 1024 => $"{Math.Max(1, bytes / Kilo).ToString("N0", CultureInfo.CurrentCulture)} KB",
            < 10 * 1024 * 1024 => $"{(bytes / Mega).ToString("N1", CultureInfo.CurrentCulture)} MB",
            < 1024 * 1024 * 1024 => $"{(bytes / Mega).ToString("N0", CultureInfo.CurrentCulture)} MB",
            _ => $"{(bytes / Giga).ToString("N1", CultureInfo.CurrentCulture)} GB",
        };
    }

    public static string Date(DateOnly? date) => date switch
    {
        null => "No date",
        { } fixedDate when !DriverAge.IsRealDate(fixedDate) => "Placeholder date set by the maker",
        _ => date.Value.ToString("d", CultureInfo.CurrentCulture),
    };

    public static string Age(int months) => months < 1 ? "Less than a month old"
        : months < 24 ? $"{Count(months, "month", "months")} old" : $"{months / 12} years old";

    public static string Count(int n, string one, string many) => $"{n.ToString("N0", CultureInfo.CurrentCulture)} {(n == 1 ? one : many)}";
}
