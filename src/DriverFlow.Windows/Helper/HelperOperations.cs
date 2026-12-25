using DriverFlow.Core.Backup;
using DriverFlow.Core.Installation;
using DriverFlow.Core.Scanning;
using DriverFlow.Windows.Catalog;
using DriverFlow.Windows.Packages;
using DriverFlow.Windows.Security;
using DriverFlow.Windows.WindowsUpdate;

namespace DriverFlow.Windows.Helper;

public sealed record RestoreApproval(DateTimeOffset BackupDate, IReadOnlyList<BackedUpPackage> Packages, IReadOnlyList<RestoredPackage> LeftOut);

/// <summary>Approvals that only the helper's own elevated window can give.</summary>
public interface IHelperConsent : IInstallConsent
{
    Task<bool> ApproveRestoreAsync(RestoreApproval request, CancellationToken token);
}

/// <summary>Connects each allowed request to the Windows components that carry it out.</summary>
public sealed class HelperOperations(IDeviceInventory inventory, IDriverPackageCatalog catalog, ProtectedBackupStore backups, IHelperConsent consent) : IHelperOperations
{
    public Task<InstallOutcome> InstallAsync(InstallRequest request, IInstallProgressSink progress, CancellationToken token) => Task.Run(async () =>
    {
        var windowsUpdate = new WuaPackageGateway();
        using var client = new CatalogClient();
        using var fromCatalog = new CatalogPackageGateway(client, inventory, new PnpUtil(), CatalogPackageGateway.DefaultRoot, ProtectedBackupStore.Checks.Windows);
        var gateway = new RoutedGateway(windowsUpdate, fromCatalog);
        var safety = new SafetySteps(backups);
        try
        {
            if (request.Packages.Any(p => p.IsCatalog) && CatalogSource.FindPolicy() is { } policy) return InstallOutcome.Ended(SessionEnd.Blocked, policy);
            return await new InstallOrchestrator(inventory, gateway, windowsUpdate, consent, safety, progress).RunAsync(request, token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return InstallOutcome.Ended(SessionEnd.Blocked, $"{WindowsUpdateErrors.Describe(ex.HResult)} Code 0x{ex.HResult:X8}.");
        }
        finally
        {
            safety.Complete();
        }
    }, CancellationToken.None);

    public Task<BackupOutcome> BackUpAsync(bool allThirdParty, IReadOnlyList<string> publishedNames, CancellationToken token) => Task.Run(async () =>
    {
        var present = (await catalog.ListAsync([], token).ConfigureAwait(false)).Select(p => p.PublishedName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var names = allThirdParty ? [.. present] : publishedNames.Where(present.Contains).ToList();
        return names.Count == 0
            ? new BackupOutcome(false, null, 0, ["None of the chosen packages is in the driver store any more."])
            : await backups.ExportAsync(names, token).ConfigureAwait(false);
    }, CancellationToken.None);

    public Task<RestoreOutcome> RestoreAsync(Guid backupId, IReadOnlyList<string> publishedNames, CancellationToken token) => Task.Run(async () =>
    {
        var devices = (await inventory.ReadAsync(token).ConfigureAwait(false)).Devices;
        var (manifest, packages, problem) = backups.Inspect(backupId, publishedNames, devices);
        if (manifest is null) return new RestoreOutcome(SessionEnd.Blocked, [], problem);

        var leftOut = packages.Where(p => p.Problem is not null).Select(p => new RestoredPackage(p.Package.PublishedName, RestoreState.Skipped, p.Problem)).ToList();
        var usable = packages.Where(p => p.Problem is null).Select(p => p.Package).ToList();
        if (usable.Count == 0) return new RestoreOutcome(SessionEnd.Blocked, leftOut, "None of these packages can be restored on this PC.");
        if (!await consent.ApproveRestoreAsync(new(manifest.CreatedAt, usable, leftOut), token).ConfigureAwait(false))
            return new RestoreOutcome(SessionEnd.ApprovalDeclined, leftOut);

        var restored = await backups.RestoreAsync(backupId, usable, devices, token).ConfigureAwait(false);
        return new RestoreOutcome(token.IsCancellationRequested ? SessionEnd.Cancelled : SessionEnd.Completed, [.. restored, .. leftOut]);
    }, CancellationToken.None);

    private sealed class SafetySteps(ProtectedBackupStore backups) : ISafetySteps
    {
        private readonly RestorePointService _restorePoint = new();
        public Task<SafetyResult> CreateRestorePointAsync(CancellationToken token) => Task.Run(_restorePoint.Create, token);

        public async Task<SafetyResult> BackUpAsync(IReadOnlyList<string> publishedInfNames, CancellationToken token)
        {
            var outcome = await backups.ExportAsync(publishedInfNames, token).ConfigureAwait(false);
            return new(outcome.Succeeded, outcome.Problems.Count == 0 ? null : string.Join(" ", outcome.Problems.Take(3)));
        }

        public void Complete() => _restorePoint.Complete();
    }
}
