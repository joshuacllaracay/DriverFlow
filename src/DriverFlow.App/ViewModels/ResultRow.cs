using CommunityToolkit.Mvvm.ComponentModel;
using DriverFlow.App.Services;
using DriverFlow.Core.Devices;
using DriverFlow.Core.Offers;
using DriverFlow.Core.SystemInfo;

namespace DriverFlow.App.ViewModels;

public enum RowTone
{
    Neutral,
    Good,
    Accent,
    Caution,
}

public sealed record DetailLine(string Label, string Value);

/// <summary>
/// One line in the results: either a package with its target devices, or a device without a usable
/// package. The key is stable, so filters and sorting never confuse two rows.
/// </summary>
public sealed partial class ResultRow : ObservableObject
{
    private readonly Action<ResultRow>? _checkedChanged;

    private readonly DateOnly _today;
    private readonly OlderDriver? _older;
    private readonly SupportLink? _pcMaker;
    private readonly DriverStanding _standing;

    private ResultRow(string key, DeviceRecord? device, MatchedOffer? offer, Action<ResultRow>? checkedChanged, DateOnly today = default, SupportLink? pcMaker = null, OlderDriver? older = null, DriverStanding standing = default)
    {
        (_today, _pcMaker, _older, _standing) = (today, pcMaker, older, standing);
        Key = key;
        Device = device;
        Offer = offer;
        _checkedChanged = checkedChanged;
        Health = DeviceHealth.FromProblemCode(device?.ProblemCode);
    }

    public static ResultRow ForOffer(MatchedOffer offer, Action<ResultRow> checkedChanged) =>
        new("package:" + offer.Identity, offer.Targets.FirstOrDefault()?.Device, offer, checkedChanged);

    public static ResultRow ForDevice(DeviceRecord device, DateOnly today, SupportLink? pcMaker, DriverStanding standing = default) =>
        new("device:" + device.InstanceId, device, null, null, today, pcMaker, standing: standing);

    /// <summary>A driver that is old enough to look up on its maker's site. DriverFlow has no package for it.</summary>
    public static ResultRow ForOlderDriver(OlderDriver older, DateOnly today, SupportLink? pcMaker) =>
        new("driver:" + older.Key, older.Devices[0], null, null, today, pcMaker, older);

    public string Key { get; }
    public DeviceRecord? Device { get; }
    public MatchedOffer? Offer { get; }
    public DeviceHealth Health { get; }

    [ObservableProperty] public partial bool IsChecked { get; set; }
    [ObservableProperty] public partial bool IsExpanded { get; set; }

    partial void OnIsCheckedChanged(bool value) => _checkedChanged?.Invoke(this);

    public bool IsSelectable => Offer is { IsSelectable: true };
    public bool IsExcludedOffer => Offer is { IsSelectable: false };
    public bool CanIgnore => IsSelectable;
    public bool CanRestore => Offer?.Eligibility == OfferEligibility.Ignored;
    public bool IsUpToDate => _standing is DriverStanding.UpToDate or DriverStanding.BuiltIn;
    public bool IsFromCatalog => Offer is { } o && o.Identity.IsCatalog;
    public Uri? CatalogPage => IsFromCatalog ? new Uri($"https://www.catalog.update.microsoft.com/ScopedViewInline.aspx?updateid={Offer!.Identity.UpdateId:D}") : null;
    public bool IsOlderDriver => _older is not null;
    public bool NeedsAttention => Offer is null && Health.NeedsAttention;

    private bool IsChipset => _older is { IsChipset: true };

    public string Name => IsChipset ? "Chipset and system parts" : Device?.Name ?? Offer!.Offer.Title;
    public string Subtitle => IsChipset ? $"{_older!.Devices.Count} parts with drivers over a year old"
        : _older is { Devices.Count: > 1 } shared ? $"{Device!.DriverProvider}. Same driver as {Describe.Count(shared.Devices.Count - 1, "other device", "other devices")}"
        : Offer is null ? Join(Device!.ClassName, Device.Manufacturer)
        : Offer.Targets.Count > 1 ? $"{Offer.Offer.Title}. Affects {Offer.Targets.Count} devices" : Offer.Offer.Title;

    public string CurrentVersion => IsChipset ? "Several versions" : Device is null ? "" : Device.DriverVersion ?? "No driver";
    public string CurrentDate => IsChipset ? $"Oldest {Describe.Date(Device!.DriverDate)}" : Device is null || Device.DriverVersion is null ? "" : Describe.Date(Device.DriverDate);
    public string OfferedVersion => Offer is null ? "" : Offer.Offer.Version ?? "Version not given";
    public string OfferedDate => Offer is null ? "" : Describe.Date(Offer.Offer.DriverDate);
    public string SourceAndSize => Offer is null ? "" : $"{Offer.Offer.Source}. {Describe.Size(Offer.Offer)}";
    public long? DownloadBytes => Offer?.Offer.MaxDownloadBytes;
    public string SizeText => IsSelectable ? Describe.Size(Offer!.Offer) : "";

    public string Status => Offer switch
    {
        null when _older is not null => IsChipset ? "Up to " + Describe.Age(_older.Months) : Describe.Age(_older.Months),
        null when _standing != DriverStanding.Unknown && Health.Kind == DeviceHealthKind.Working => Describe.Standing(_standing),
        null => Health.Label,
        { IsSelectable: false } => Describe.Eligibility(Offer.Eligibility),
        { InstallsMissingDriver: true } => "Driver available",
        _ when IsFromCatalog => "Newer version",
        { Importance: OfferImportance.Optional } => "Optional",
        _ => "Recommended",
    };

    public RowTone Tone => Offer switch
    {
        null when _older is not null => RowTone.Neutral,
        null => Health.NeedsAttention ? RowTone.Caution : Health.Kind == DeviceHealthKind.Working ? RowTone.Good : RowTone.Neutral,
        { IsSelectable: true } when IsFromCatalog || Offer.Importance == OfferImportance.Recommended => RowTone.Accent,
        _ => RowTone.Neutral,
    };

    public string ActionText => Offer is { InstallsMissingDriver: true } ? "Install" : "Update";
    public string ActionName => $"{ActionText} {Name}";
    public string CheckName => $"Select {Name}";
    public string AccessibleSummary => string.Join(". ", new[] { Name, Subtitle, Status, CurrentVersion.Length > 0 ? "Current " + CurrentVersion : "", SizeText.Length > 0 ? "Download " + SizeText : "" }.Where(s => s.Length > 0));

    public string? HardwareId => IsChipset ? null : Device?.HardwareIds.FirstOrDefault() ?? Device?.CompatibleIds.FirstOrDefault();

    private SupportLink? DeviceMaker => OemSupport.FindForDevice(Device?.DriverProvider, Device?.Manufacturer);

    // The PC maker is offered only where a driver from its site could matter, not on every built-in Windows device.
    private bool MayNeedPcMaker => Offer is null && (NeedsAttention || Device!.UsesThirdPartyPackage);

    /// <summary>The part's maker, or the PC's maker when the part's is not known.</summary>
    public SupportLink? Support => IsSelectable ? null : IsChipset ? _pcMaker ?? DeviceMaker : DeviceMaker ?? (MayNeedPcMaker ? _pcMaker : null);
    public string SupportText => Support is { } s ? $"Open {s.Vendor} support" : "";
    public bool HasSupport => Support is not null;
    public SupportLink? PcSupport => MayNeedPcMaker && !IsChipset && _pcMaker?.Vendor != Support?.Vendor ? _pcMaker : null;
    public string PcSupportText => PcSupport is { } s ? $"Open {s.Vendor} support" : "";
    public bool HasPcSupport => PcSupport is not null;
    public bool CanVisitMaker => IsOlderDriver && HasSupport;
    public string VisitName => $"{SupportText} for {Name}";
    public bool HasHardwareId => HardwareId is not null;

    public IReadOnlyList<DetailLine> Details
    {
        get
        {
            var lines = new List<DetailLine>();
            if (Offer is { } match)
            {
                if (!match.IsSelectable) lines.Add(new("Why it is left out", Describe.EligibilityDetail(match.Eligibility)));
                lines.Add(new("Package", match.Offer.Title));
                lines.Add(new(match.Targets.Count == 1 ? "Applies to" : "Applies to all of", match.Targets.Count == 0 ? "No present device" : string.Join(Environment.NewLine, match.Targets.Select(t => t.Device.Name))));
                if (match.Targets.Any(t => t.Kind == MatchKind.CompatibleId)) lines.Add(new("Match", "By compatible ID, which is more general than a hardware ID"));
                lines.Add(new("Offered driver", $"{OfferedVersion}, {OfferedDate}"));
                lines.Add(new("Source", SourceAndSize));
                if (match.Offer.RequiresLicense) lines.Add(new("License", "You will be asked to accept license terms"));
                if (match.Offer.MayRequireRestart) lines.Add(new("Restart", "May need a restart"));
                lines.Add(IsFromCatalog ? new("Catalog entry", match.Identity.UpdateId.ToString("D")) : new("Revision", match.Identity.ToString()));
            }

            if (IsChipset)
            {
                lines.Add(new("Parts", string.Join(Environment.NewLine, _older!.Devices.Select(d => $"{d.Name}, {d.DriverVersion}, {Describe.Date(d.DriverDate)}"))));
            }
            else if (Device is { } device)
            {
                if (Offer is null || Health.Kind != DeviceHealthKind.Working) lines.Add(new("Device status", Health.Explanation));
                if (Describe.StandingDetail(_standing) is { Length: > 0 } standing) lines.Add(new("Driver check", standing));
                lines.Add(new("Current driver", device.DriverVersion is null ? "None installed" : Join(device.DriverProvider, device.DriverVersion, Describe.Date(device.DriverDate))));
                if (device.DriverVersion is not null && DriverAge.InMonths(device.DriverDate, _today) is { } months && Offer is null)
                    lines.Add(new("Driver age", Describe.Age(months)));
                if (device.InfName is not null) lines.Add(new("Driver package", device.InfName));
                if (_older is { Devices.Count: > 1 }) lines.Add(new("Devices", string.Join(Environment.NewLine, _older.Devices.Select(d => d.Name))));
            }

            if (_older is not null) lines.Add(new("What you can do", OlderAdvice));

            if (NeedsAttention) lines.Add(new("What you can do", HasSupport
                ? "Windows Update offered no package for this device. Look for a driver on the maker's official support page."
                : "Windows Update offered no package for this device. Copy the hardware ID and look for it on your PC maker's support page."));
            return lines;
        }
    }

    private string OlderAdvice
    {
        get
        {
            if (IsChipset)
            {
                return (Support is null ? "Look on your PC or motherboard maker's support page for this model" : $"Open {Support.Vendor}'s official page, find your model,")
                    + " and look for a chipset package newer than these. Such packages update the parts together. If the PC works well, you can also leave them.";
            }

            var version = DriverAge.MakerVersion(Device!) is { } own ? $"{own} (Windows shows it as {CurrentVersion})" : CurrentVersion;
            var compare = $"compare its latest version with {version}. If it is newer, you can install it from there.";
            var start = Support is null ? $"DriverFlow has no link for this maker. Look for its official support page and {compare}" : $"Open {Support.Vendor}'s official page and {compare}";
            return start + (HasPcSupport ? $" On a laptop, look at {PcSupport!.Vendor} first, because PC makers often adapt drivers." : "") + " If the device works well, you can also leave it.";
        }
    }

    private static string Join(params string?[] parts) => string.Join(", ", parts.Where(p => !string.IsNullOrWhiteSpace(p)));
}
