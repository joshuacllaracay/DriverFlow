using System.ComponentModel;
using DriverFlow.Core.Backup;
using DriverFlow.Core.Installation;
using DriverFlow.Core.Offers;
using DriverFlow.Windows.Helper;

namespace DriverFlow.Helper;

public sealed class ApprovalLine(string title, string targets, string facts, string? license) : INotifyPropertyChanged
{
    private bool _accepted;
    public event PropertyChangedEventHandler? PropertyChanged;
    public string Title => title;
    public string Targets => targets;
    public string Facts => facts;
    public string? License => license;
    public bool HasLicense => license is not null;
    public string AcceptText => $"I accept the license terms for {title}";

    public bool IsAccepted
    {
        get => _accepted;
        set
        {
            _accepted = value;
            PropertyChanged?.Invoke(this, new(nameof(IsAccepted)));
        }
    }
}

/// <summary>The final list. It is read-only: people can approve all of it or none of it.</summary>
public sealed class ApprovalModel : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public required string Heading { get; init; }
    public required string Intro { get; init; }
    public required string ApproveText { get; init; }
    public required IReadOnlyList<ApprovalLine> Lines { get; init; }
    public string LeftOut { get; init; } = "";
    public bool HasLeftOut => LeftOut.Length > 0;
    public bool CanApprove => Lines.All(l => !l.HasLicense || l.IsAccepted);

    private ApprovalModel Watch()
    {
        foreach (var line in Lines) line.PropertyChanged += (_, _) => PropertyChanged?.Invoke(this, new(nameof(CanApprove)));
        return this;
    }

    public static ApprovalModel For(ApprovalRequest request)
    {
        var count = request.Items.Count;
        var before = (request.CreateRestorePoint, request.BackUpCurrentDrivers) switch
        {
            (true, true) => " First, a restore point and a backup of the current drivers will be created.",
            (true, false) => " First, a restore point will be created.",
            (false, true) => " First, the current drivers will be backed up.",
            _ => "",
        };
        return new ApprovalModel
        {
            Heading = count == 1 ? "Install this package?" : $"Install these {count} packages?",
            Intro = $"This list was checked with Microsoft again just now.{before} The screen may flicker and the network may drop for a moment.",
            ApproveText = count == 1 ? "Install" : $"Install {count} packages",
            Lines = [.. request.Items.Select(i => new ApprovalLine(
                i.Package.Offer.Title,
                "For " + string.Join(", ", i.Package.Targets.Select(t => t.Device.Name)),
                string.Join(". ", new[]
                {
                    i.Package.Offer.Source,
                    i.Package.Importance == OfferImportance.Optional ? "Optional" : "Recommended",
                    i.Package.Offer.DriverDate is { } d ? $"Driver date {d:d}" : null,
                    i.Package.Offer.MaxDownloadBytes is { } bytes ? $"Download {Math.Max(0.1, bytes / 1048576.0):N1} MB" : null,
                    i.Package.Offer.MayRequireRestart ? "May need a restart" : null,
                    i.Package.Offer.Version is { } version ? $"Version {version}" : $"Revision {i.Package.Identity.Revision}",
                }.Where(s => s is not null)),
                i.LicenseText))],
            LeftOut = string.Join(Environment.NewLine, request.LeftOut.Select(p => $"{p.Title}: {p.Message}")),
        }.Watch();
    }

    public static ApprovalModel For(RestoreApproval request) => new ApprovalModel
    {
        Heading = request.Packages.Count == 1 ? "Restore this package?" : $"Restore these {request.Packages.Count} packages?",
        Intro = $"From the backup made on {request.BackupDate.LocalDateTime:g}. Windows decides which driver ranks best for each device and may keep the current one.",
        ApproveText = "Restore",
        Lines = [.. request.Packages.Select(Line)],
        LeftOut = string.Join(Environment.NewLine, request.LeftOut.Select(p => $"{p.PublishedName}: {p.Message}")),
    }.Watch();

    private static ApprovalLine Line(BackedUpPackage p) =>
        new($"{p.Provider ?? "Unknown publisher"}, {p.ClassName ?? "unknown category"}", $"Version {p.Version ?? "not given"}", $"Signature confirmed. Backed up from {p.PublishedName}", null);
}
