using DriverFlow.Core.Backup;
using DriverFlow.Core.Catalog;
using DriverFlow.Core.Devices;
using DriverFlow.Core.Installation;
using DriverFlow.Core.Offers;
using DriverFlow.Core.Scanning;
using DriverFlow.Windows.Packages;

namespace DriverFlow.Windows.Catalog;

/// <summary>
/// Installs catalog packages in the elevated helper. It starts from a package ID and nothing else: the
/// address, checksum, devices and type are all looked up again here. Files stay in a folder that only
/// administrators can change, and Windows checks the signature and decides whether the driver ranks better.
/// </summary>
public sealed class CatalogPackageGateway(ICatalogDownloads catalog, IDeviceInventory inventory, IPnpUtil pnputil, string root, ProtectedBackupStore.Checks checks) : IPackageGateway, IDisposable
{
    private readonly Dictionary<PackageIdentity, DriverOffer> _offers = [];
    private readonly Dictionary<PackageIdentity, string> _downloaded = [];
    private readonly string _folder = Path.Combine(root, Guid.NewGuid().ToString("D"));

    public static string DefaultRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "DriverFlow", "Downloads");

    public async Task<IReadOnlyList<ResolvedPackage>> ResolveAsync(IReadOnlyList<PackageIdentity> identities, CancellationToken token)
    {
        var packages = new List<ResolvedPackage>();
        foreach (var identity in identities.Where(i => i.IsCatalog))
        {
            try
            {
                if (CatalogRule.ToOffer(await catalog.GetDetailsAsync(identity.UpdateId, token).ConfigureAwait(false)) is not { } offer || offer.Identity != identity) continue;
                _offers[identity] = offer;
                packages.Add(new(offer, null));
            }
            catch (Exception ex) when (ex is HttpRequestException or CatalogFormatException or CatalogBusyException || (ex is TaskCanceledException && !token.IsCancellationRequested))
            {
                // Left out here, so the person sees it as not available and nothing is installed.
            }
        }

        return packages;
    }

    public Task AcceptLicenseAsync(PackageIdentity identity) => Task.CompletedTask;

    public async Task<OperationResult> DownloadAsync(PackageIdentity identity, Action<StepProgress> progress, CancellationToken token)
    {
        try
        {
            return await FetchAsync(identity, progress, token).ConfigureAwait(false);
        }
        catch (CatalogBusyException)
        {
            return Failed("Microsoft's Update Catalog is busy. Try this one again in 5 to 10 minutes.");
        }
        catch (HttpRequestException)
        {
            return Failed("Microsoft's download server could not be reached, also after several tries. Check your internet connection, then try again.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Failed($"The download could not be saved on this PC (0x{ex.HResult:X8}).");
        }
    }

    private async Task<OperationResult> FetchAsync(PackageIdentity identity, Action<StepProgress> progress, CancellationToken token)
    {
        _ = _offers[identity];
        var files = await catalog.GetFilesAsync(identity.UpdateId, token).ConfigureAwait(false);
        if (files is not [{ Url: var url } file] || !url.AbsolutePath.EndsWith(".cab", StringComparison.OrdinalIgnoreCase))
            return Failed("The catalog did not name exactly one driver file for this package.");

        var folder = Path.Combine(_folder, identity.UpdateId.ToString("D"));
        foreach (var path in new[] { Path.GetDirectoryName(root)!, root, _folder, folder })
        {
            checks.CreateFolder(path);
            if (checks.FindFolderProblem(path) is { } problem) return Failed($"The download folder is not safe to use. {problem}");
        }

        var cab = Path.Combine(folder, "package.cab");
        await using (var stream = new FileStream(cab, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            if (!await catalog.DownloadAsync(file, stream, progress, token).ConfigureAwait(false))
                return Failed("The downloaded file does not match Microsoft's checksum, so it was not used.");
        }

        _downloaded[identity] = folder;
        return new(true);
    }

    public async Task<OperationResult> InstallAsync(PackageIdentity identity, Action<StepProgress> progress)
    {
        progress(default);
        var offer = _offers[identity];
        var folder = _downloaded[identity];
        var content = Path.Combine(folder, "content");
        checks.CreateFolder(content);
        if (await pnputil.ExpandAsync(Path.Combine(folder, "package.cab"), content).ConfigureAwait(false) != 0) return Failed("The driver file could not be unpacked.");
        if (Directory.EnumerateFileSystemEntries(content, "*", SearchOption.AllDirectories).Any(e => BackupValidator.HasReparsePoint(content, e)))
            return Failed("The driver file holds redirected folders, so it was not used.");

        // Read again now: an earlier package in this session may already have updated the same device.
        var devices = (await inventory.ReadAsync(CancellationToken.None).ConfigureAwait(false)).Devices.Where(d => CatalogRule.IsUpdateFor(offer, d)).ToList();
        if (devices.Count == 0) return Unneeded("The device already has this driver or a better one.");

        // The title said what type this is. The driver itself has the final word.
        var infs = Directory.EnumerateFiles(content, "*.inf", SearchOption.AllDirectories)
            .Where(i => string.Equals(DriverPackageCatalog.Read(i, Path.GetFileName(i)).ClassName, offer.DriverClass, StringComparison.OrdinalIgnoreCase) && checks.MatchesDevice(i, devices)).ToList();
        if (infs.Count == 0) return Failed("The package holds no driver of the expected type for this device.");
        if (!infs.All(checks.IsSignedByMicrosoft)) return Failed("Windows could not confirm Microsoft's signature on this driver.");

        var restart = false;
        var changed = false;
        foreach (var inf in infs)
        {
            var code = await pnputil.AddAndInstallAsync(inf).ConfigureAwait(false);
            if (code is not (PnpUtil.Success or PnpUtil.RestartRequired or PnpUtil.NoBetterMatch)) return Failed($"Windows refused the driver (code {code}).");
            restart |= code == PnpUtil.RestartRequired;
            changed |= code != PnpUtil.NoBetterMatch;
        }

        return changed ? new(true, 0, restart) : Unneeded("Windows kept the current driver because it ranks higher for this device.");
    }

    private static OperationResult Failed(string message) => new(false, Message: message);
    private static OperationResult Unneeded(string message) => new(false, Message: message, NotNeeded: true);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Only administrators can touch what is left. It is harmless and is not used again.
        }
    }
}

/// <summary>Sends each package to the source it came from.</summary>
public sealed class RoutedGateway(IPackageGateway windowsUpdate, IPackageGateway catalog) : IPackageGateway
{
    private IPackageGateway For(PackageIdentity identity) => identity.IsCatalog ? catalog : windowsUpdate;

    public async Task<IReadOnlyList<ResolvedPackage>> ResolveAsync(IReadOnlyList<PackageIdentity> identities, CancellationToken token)
    {
        var packages = new List<ResolvedPackage>();
        foreach (var part in identities.GroupBy(i => i.IsCatalog))
            packages.AddRange(await For(part.First()).ResolveAsync([.. part], token).ConfigureAwait(false));
        return packages;
    }

    public Task AcceptLicenseAsync(PackageIdentity identity) => For(identity).AcceptLicenseAsync(identity);
    public Task<OperationResult> DownloadAsync(PackageIdentity identity, Action<StepProgress> progress, CancellationToken token) => For(identity).DownloadAsync(identity, progress, token);
    public Task<OperationResult> InstallAsync(PackageIdentity identity, Action<StepProgress> progress) => For(identity).InstallAsync(identity, progress);
}
