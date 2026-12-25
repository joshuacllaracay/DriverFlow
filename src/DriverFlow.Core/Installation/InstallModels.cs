using DriverFlow.Core.Offers;

namespace DriverFlow.Core.Installation;

public enum PackageState
{
    Waiting,
    Downloading,
    Downloaded,
    Installing,
    Succeeded,
    RestartRequired,
    Failed,
    Skipped,
    Cancelled,
}

public enum InstallStage
{
    StartingHelper,
    CheckingPackages,
    WaitingForApproval,
    CreatingRestorePoint,
    BackingUp,
    Downloading,
    Installing,
    Finished,
}

public enum SessionEnd
{
    Completed,
    Cancelled,
    ElevationDeclined,
    ApprovalDeclined,
    Blocked,
    HelperUnavailable,
    HelperLost,
}

/// <summary>How far one step is. Sizes are known for downloads only, and null always means "not reported".</summary>
public readonly record struct StepProgress(int? Percent, long? DoneBytes = null, long? TotalBytes = null);

public sealed record PackageProgress(PackageIdentity Identity, PackageState State, int? Percent = null, int? HResult = null, string? Message = null, long? DoneBytes = null, long? TotalBytes = null)
{
    public static PackageProgress Of(PackageIdentity identity, PackageState state, StepProgress step) =>
        new(identity, state, step.Percent, DoneBytes: step.DoneBytes, TotalBytes: step.TotalBytes);
}

public sealed record PackageOutcome(PackageIdentity Identity, string Title, PackageState State, int? HResult = null, string? Message = null)
{
    /// <summary>Windows accepted the package. Whether a device now uses it is checked separately.</summary>
    public bool WindowsReportedSuccess => State is PackageState.Succeeded or PackageState.RestartRequired;
}

public sealed record InstallOutcome
{
    public required SessionEnd End { get; init; }
    public IReadOnlyList<PackageOutcome> Packages { get; init; } = [];
    public string? Message { get; init; }
    public bool RestartRequired => Packages.Any(p => p.State == PackageState.RestartRequired);
    public static InstallOutcome Ended(SessionEnd end, string? message = null) => new() { End = end, Message = message };
}

/// <summary>What the normal-user app may ask the elevated helper to install: identities, nothing else.</summary>
public sealed record InstallRequest
{
    public const int MaxPackages = 64;
    public required IReadOnlyList<PackageIdentity> Packages { get; init; }

    /// <summary>Packages the person chose to ignore. The helper refuses them even if requested.</summary>
    public IReadOnlyList<PackageIdentity> Ignored { get; init; } = [];
    public bool CreateRestorePoint { get; init; }
    public bool BackUpCurrentDrivers { get; init; }

    public string? Validate()
    {
        if (Packages.Count is 0 or > MaxPackages) return $"Between 1 and {MaxPackages} packages can be requested.";
        if (Ignored.Count > 4096) return "Too many ignored packages.";
        if (Packages.Concat(Ignored).Any(p => !p.IsValid)) return "A package identity is not valid.";
        return Packages.Distinct().Count() != Packages.Count ? "A package was requested twice." : null;
    }
}
