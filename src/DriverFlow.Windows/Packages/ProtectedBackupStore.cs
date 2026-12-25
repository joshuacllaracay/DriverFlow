using System.Security.AccessControl;
using System.Security.Principal;
using DriverFlow.Core.Backup;
using DriverFlow.Core.Devices;
using DriverFlow.Core.Installation;
using DriverFlow.Windows.Security;

namespace DriverFlow.Windows.Packages;

/// <summary>
/// The elevated side of backup and restore. All paths come from this class: requests carry only a
/// backup ID and published names. Folders are created so that only administrators can change them,
/// and are checked again on every use.
/// </summary>
public sealed class ProtectedBackupStore(string root, IPnpUtil pnputil, ProtectedBackupStore.Checks checks)
{
    /// <summary>Windows-specific checks, replaceable so tests never need elevation.</summary>
    public sealed record Checks(Func<string, bool> IsSigned, Func<string, IReadOnlyList<DeviceRecord>, bool> MatchesDevice, Action<string> CreateFolder, Func<string, string?> FindFolderProblem, Func<string, bool> IsSignedByMicrosoft)
    {
        public static Checks Windows { get; } = new(InfInspector.IsSigned, InfInspector.MatchesAnyDevice, CreateProtected, FindProblem, InfInspector.IsSignedByMicrosoft);
    }

    public async Task<BackupOutcome> ExportAsync(IReadOnlyList<string> publishedNames, CancellationToken token)
    {
        var id = Guid.NewGuid();
        var folder = Path.Combine(root, id.ToString("D"));
        var problems = new List<string>();
        var packages = new List<BackedUpPackage>();
        try
        {
            foreach (var path in new[] { Path.GetDirectoryName(root)!, root, folder })
            {
                checks.CreateFolder(path);
                if (checks.FindFolderProblem(path) is { } problem) return new(false, null, 0, [$"The backup folder is not safe to use. {problem}"]);
            }

            foreach (var name in publishedNames.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (token.IsCancellationRequested) { problems.Add("The backup was cancelled before it was complete."); break; }
                if (await ExportOneAsync(folder, name).ConfigureAwait(false) is { } package) packages.Add(package);
                else problems.Add($"{name} could not be exported.");
            }

            if (packages.Count == 0)
            {
                Directory.Delete(folder, recursive: true);
                return new(false, null, 0, problems);
            }

            var manifest = new BackupManifest { Format = BackupManifest.CurrentFormat, Id = id, CreatedAt = DateTimeOffset.Now, Packages = packages };
            await File.WriteAllTextAsync(Path.Combine(folder, BackupManifest.FileName), BackupValidator.Serialize(manifest), CancellationToken.None).ConfigureAwait(false);

            // Read it back from disk: a backup that cannot be validated is not a backup.
            if (BackupValidator.TryRead(folder) is not { } stored) problems.Add("The saved backup could not be read back.");
            else problems.AddRange(stored.Packages.SelectMany(p => BackupValidator.Check(folder, p)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            problems.Add($"The backup could not be written (0x{ex.HResult:X8}).");
        }

        return new(problems.Count == 0, packages.Count > 0 ? id : null, packages.Count, problems);
    }

    private async Task<BackedUpPackage?> ExportOneAsync(string folder, string name)
    {
        if (!BackupRules.IsPublishedInfName(name)) return null;
        var target = Path.Combine(folder, name.ToLowerInvariant());
        checks.CreateFolder(target);
        if (await pnputil.ExportAsync(name, target).ConfigureAwait(false) != PnpUtil.Success) return null;

        var infs = Directory.GetFiles(target, "*.inf");
        if (infs.Length != 1) return null;
        var facts = DriverPackageCatalog.Read(infs[0], name);
        return new()
        {
            PublishedName = name.ToLowerInvariant(),
            InfPath = Path.GetRelativePath(folder, infs[0]),
            Provider = facts.Provider,
            ClassName = facts.ClassName,
            Version = facts.Version,
            Date = facts.Date,
            Files = BackupValidator.Describe(folder, target),
        };
    }

    /// <summary>Finds a backup and says for each requested package whether it may be restored.</summary>
    public (BackupManifest? Manifest, IReadOnlyList<(BackedUpPackage Package, string? Problem)> Packages, string? Problem) Inspect(
        Guid id, IReadOnlyList<string> publishedNames, IReadOnlyList<DeviceRecord> devices)
    {
        var folder = Path.Combine(root, id.ToString("D"));
        foreach (var path in new[] { Path.GetDirectoryName(root)!, root, folder })
        {
            if (!Directory.Exists(path)) return (null, [], "The backup was not found.");
            if (checks.FindFolderProblem(path) is { } problem) return (null, [], $"The backup folder is not safe to use. {problem}");
        }

        if (BackupValidator.TryRead(folder) is not { } manifest || manifest.Id != id) return (null, [], "The backup is damaged.");
        var wanted = publishedNames.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return (manifest, [.. manifest.Packages.Where(p => wanted.Contains(p.PublishedName)).Select(p => (p, FindPackageProblem(folder, p, devices)))], null);
    }

    private string? FindPackageProblem(string folder, BackedUpPackage package, IReadOnlyList<DeviceRecord> devices)
    {
        if (BackupValidator.Check(folder, package).FirstOrDefault() is { } damage) return damage;
        var inf = Path.Combine(folder, package.InfPath);
        if (!checks.IsSigned(inf)) return "Windows could not confirm its signature.";
        return checks.MatchesDevice(inf, devices) ? null : "No present device matches it.";
    }

    public async Task<IReadOnlyList<RestoredPackage>> RestoreAsync(Guid id, IReadOnlyList<BackedUpPackage> approved, IReadOnlyList<DeviceRecord> devices, CancellationToken token)
    {
        var folder = Path.Combine(root, id.ToString("D"));
        var results = new List<RestoredPackage>();
        foreach (var package in approved)
        {
            if (token.IsCancellationRequested)
            {
                results.Add(new(package.PublishedName, RestoreState.Skipped, "Cancelled."));
                continue;
            }

            // Checked once more right before use, after the time the approval window was open.
            if (FindPackageProblem(folder, package, devices) is { } problem)
            {
                results.Add(new(package.PublishedName, RestoreState.Skipped, problem));
                continue;
            }

            var code = await pnputil.AddAndInstallAsync(Path.Combine(folder, package.InfPath)).ConfigureAwait(false);
            results.Add(code switch
            {
                PnpUtil.Success => new(package.PublishedName, RestoreState.Added),
                PnpUtil.RestartRequired => new(package.PublishedName, RestoreState.RestartRequired),
                PnpUtil.NoBetterMatch => new(package.PublishedName, RestoreState.Added, "The package is available, but Windows kept the driver it ranks higher. Use Roll Back Driver in Device Manager to go back by hand."),
                _ => new(package.PublishedName, RestoreState.Failed, $"Windows refused the package (code {code})."),
            });
        }

        return results;
    }

    // Does nothing when the folder exists. The check that follows then judges what is there.
    private static void CreateProtected(string path) => new DirectoryInfo(path).Create(ProtectedSecurity());

    internal static DirectorySecurity ProtectedSecurity()
    {
        var security = new DirectorySecurity();
        var administrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.SetOwner(administrators);
        const InheritanceFlags All = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        security.AddAccessRule(new(administrators, FileSystemRights.FullControl, All, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl, All, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null), FileSystemRights.ReadAndExecute, All, PropagationFlags.None, AccessControlType.Allow));
        return security;
    }

    private static string? FindProblem(string path) => InstallLocationGuard.FindProblem(new DirectoryInfo(path));
}
