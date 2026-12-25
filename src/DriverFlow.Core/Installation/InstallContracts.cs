using DriverFlow.Core.Offers;

namespace DriverFlow.Core.Installation;

/// <summary>A package as the elevated helper resolved it for itself, with its license if one is pending.</summary>
public sealed record ResolvedPackage(DriverOffer Offer, string? LicenseText);

/// <param name="NotNeeded">Nothing went wrong and nothing changed, for example because Windows ranks the current driver higher.</param>
public sealed record OperationResult(bool Succeeded, int HResult = 0, bool RestartRequired = false, string? Message = null, bool NotNeeded = false);

/// <summary>Downloads and installs through the operating system's update service.</summary>
public interface IPackageGateway
{
    /// <summary>Asks the update service again for exactly these identities. Missing ones are left out.</summary>
    Task<IReadOnlyList<ResolvedPackage>> ResolveAsync(IReadOnlyList<PackageIdentity> identities, CancellationToken token);
    Task AcceptLicenseAsync(PackageIdentity identity);
    Task<OperationResult> DownloadAsync(PackageIdentity identity, Action<StepProgress> progress, CancellationToken token);

    /// <summary>Takes no cancellation token on purpose: a running installation is always left to finish.</summary>
    Task<OperationResult> InstallAsync(PackageIdentity identity, Action<StepProgress> progress);
}

public interface IInstallGuards
{
    bool IsRestartPending();
    bool IsInstallerBusy();
    long FreeSystemDriveBytes();
}

public sealed record ApprovalItem(MatchedOffer Package, string? LicenseText);

public sealed record ApprovalRequest(IReadOnlyList<ApprovalItem> Items, IReadOnlyList<PackageOutcome> LeftOut, bool CreateRestorePoint, bool BackUpCurrentDrivers);

/// <summary>Consent collected by the elevated helper in its own window.</summary>
public interface IInstallConsent
{
    /// <summary>True only when the person approves this list and every license in it.</summary>
    Task<bool> ApproveAsync(ApprovalRequest request, CancellationToken token);

    /// <summary>A safety step failed. True to continue without it.</summary>
    Task<bool> ContinueWithoutAsync(string whatFailed, CancellationToken token);
}

/// <param name="Note">Something worth telling afterwards that needs no decision.</param>
public sealed record SafetyResult(bool Succeeded, string? Problem = null, string? Note = null);

public interface ISafetySteps
{
    Task<SafetyResult> CreateRestorePointAsync(CancellationToken token);

    /// <summary>Exports the third-party packages these devices use now.</summary>
    Task<SafetyResult> BackUpAsync(IReadOnlyList<string> publishedInfNames, CancellationToken token);
}

public interface IInstallProgressSink
{
    void Stage(InstallStage stage);
    void Package(PackageProgress progress);
}
