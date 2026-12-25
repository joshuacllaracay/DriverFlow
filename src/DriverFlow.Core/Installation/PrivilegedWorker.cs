using DriverFlow.Core.Backup;

namespace DriverFlow.Core.Installation;

/// <summary>Whether this copy of the app may install drivers, and if not, why.</summary>
public sealed record WorkerAvailability(bool IsAvailable, string? Reason = null);

/// <summary>The app's only route to anything that needs administrator rights.</summary>
public interface IPrivilegedWorker
{
    WorkerAvailability Availability { get; }

    /// <summary>
    /// Cancelling asks the helper to stop after the current package. The task still completes with
    /// the real outcome, because a running installation is left to finish.
    /// </summary>
    Task<InstallOutcome> InstallAsync(InstallRequest request, IInstallProgressSink progress, CancellationToken token);
    Task<BackupOutcome> BackUpAsync(bool allThirdParty, IReadOnlyList<string> publishedNames, CancellationToken token);
    Task<RestoreOutcome> RestoreAsync(Guid backupId, IReadOnlyList<string> publishedNames, CancellationToken token);
}
