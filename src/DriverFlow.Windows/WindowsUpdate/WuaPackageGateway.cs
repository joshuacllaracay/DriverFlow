using System.Runtime.InteropServices;
using DriverFlow.Core.Installation;
using DriverFlow.Core.Offers;
using Windows.Win32;
using Windows.Win32.System.UpdateAgent;

namespace DriverFlow.Windows.WindowsUpdate;

/// <summary>
/// Downloads and installs through Windows Update Agent. It can act only on packages its own search
/// returned, and Windows applies its usual signature and ranking rules to each of them.
/// </summary>
public sealed class WuaPackageGateway : IPackageGateway, IInstallGuards
{
    private const int SearchBatch = 10;
    private static readonly TimeSpan ProgressInterval = TimeSpan.FromMilliseconds(500);
    private readonly Dictionary<PackageIdentity, IUpdate> _resolved = [];
    private readonly IUpdateSession3 _session = WuaInterop.CreateSession();

    public async Task<IReadOnlyList<ResolvedPackage>> ResolveAsync(IReadOnlyList<PackageIdentity> identities, CancellationToken token)
    {
        var search = new WuaSearch(_session);
        var packages = new List<ResolvedPackage>();
        foreach (var batch in identities.Chunk(SearchBatch))
        {
            var outcome = await search.RunAsync(batch, token).ConfigureAwait(false);
            foreach (var hit in outcome.Hits.Where(h => batch.Contains(h.Offer.Identity)))
            {
                if (!_resolved.TryAdd(hit.Offer.Identity, hit.Update)) continue;
                var license = hit.Offer.RequiresLicense
                    ? WuaInterop.Take(hit.Update.EulaText) ?? "Windows Update marks this package as having license terms but supplied no text."
                    : null;
                packages.Add(new(hit.Offer, license));
            }
        }

        return packages;
    }

    public Task AcceptLicenseAsync(PackageIdentity identity)
    {
        var update = _resolved[identity];
        if (!update.EulaAccepted) update.AcceptEula();
        return Task.CompletedTask;
    }

    public async Task<OperationResult> DownloadAsync(PackageIdentity identity, Action<StepProgress> progress, CancellationToken token)
    {
        var update = _resolved[identity];
        if (update.IsDownloaded) return new(true);

        var downloader = _session.CreateUpdateDownloader();
        downloader.Updates = Only(update);
        var done = new DownloadCallbacks();
        var job = downloader.BeginDownload(done, done, null!);
        try
        {
            var aborted = false;
            while (!job.IsCompleted)
            {
                if (token.IsCancellationRequested && !aborted)
                {
                    job.RequestAbort();
                    aborted = true;
                }

                progress(ReadDownload(job));
                await Task.WhenAny(done.Completed, Task.Delay(ProgressInterval, CancellationToken.None)).ConfigureAwait(false);
            }

            var result = downloader.EndDownload(job).GetUpdateResult(0);
            token.ThrowIfCancellationRequested();
            return new(result.ResultCode == OperationResultCode.orcSucceeded, result.HResult);
        }
        finally
        {
            TryCleanUp(job.CleanUp);
        }
    }

    public async Task<OperationResult> InstallAsync(PackageIdentity identity, Action<StepProgress> progress)
    {
        var installer = _session.CreateUpdateInstaller();
        installer.AllowSourcePrompts = false;
        installer.Updates = Only(_resolved[identity]);
        if (installer is IUpdateInstaller2 quiet) quiet.ForceQuiet = true;

        var done = new InstallCallbacks();
        var job = installer.BeginInstall(done, done, null!);
        try
        {
            while (!job.IsCompleted)
            {
                progress(new(TryRead(() => job.GetProgress().CurrentUpdatePercentComplete)));
                await Task.WhenAny(done.Completed, Task.Delay(ProgressInterval)).ConfigureAwait(false);
            }

            var result = installer.EndInstall(job).GetUpdateResult(0);

            // IUpdateInstaller4.Commit is left out on purpose. It is needed for feature updates only and
            // may be called just once, right before a restart, which this app never forces.
            return new(result.ResultCode == OperationResultCode.orcSucceeded, result.HResult, result.RebootRequired);
        }
        finally
        {
            TryCleanUp(job.CleanUp);
        }
    }

    // Progress is only for display. Failing to read it says nothing about the package, so the bar just loses its number.
    internal static int? TryRead(Func<int> read)
    {
        try { return read(); }
        catch (COMException) { return null; }
    }

    private static StepProgress ReadDownload(IDownloadJob job)
    {
        try
        {
            var now = job.GetProgress();
            var total = (long)(decimal)now.TotalBytesToDownload;
            return total > 0 ? new(now.PercentComplete, (long)(decimal)now.TotalBytesDownloaded, total) : new(now.PercentComplete);
        }
        catch (Exception ex) when (ex is COMException or OverflowException)
        {
            return default;
        }
    }

    private static void TryCleanUp(Action cleanUp)
    {
        try { cleanUp(); }
        catch (COMException) { /* The result is already known. */ }
    }

    public bool IsRestartPending() =>
        ((ISystemInformation)new SystemInformation()).RebootRequired || _session.CreateUpdateInstaller().RebootRequiredBeforeInstallation;

    public bool IsInstallerBusy() => _session.CreateUpdateInstaller().IsBusy;

    public long FreeSystemDriveBytes() => new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!).AvailableFreeSpace;

    private static IUpdateCollection Only(IUpdate update)
    {
        var collection = (IUpdateCollection)new UpdateCollection();
        collection.Add(update);
        return collection;
    }

    [ComVisible(true)]
    private sealed class DownloadCallbacks : IDownloadProgressChangedCallback, IDownloadCompletedCallback
    {
        private readonly TaskCompletionSource _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task Completed => _done.Task;
        public void Invoke(IDownloadJob downloadJob, IDownloadProgressChangedCallbackArgs callbackArgs) { }
        public void Invoke(IDownloadJob downloadJob, IDownloadCompletedCallbackArgs callbackArgs) => _done.TrySetResult();
    }

    [ComVisible(true)]
    private sealed class InstallCallbacks : IInstallationProgressChangedCallback, IInstallationCompletedCallback
    {
        private readonly TaskCompletionSource _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task Completed => _done.Task;
        public void Invoke(IInstallationJob installationJob, IInstallationProgressChangedCallbackArgs callbackArgs) { }
        public void Invoke(IInstallationJob installationJob, IInstallationCompletedCallbackArgs callbackArgs) => _done.TrySetResult();
    }
}
