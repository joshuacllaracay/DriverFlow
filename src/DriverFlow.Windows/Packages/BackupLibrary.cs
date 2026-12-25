using DriverFlow.Core.Backup;

namespace DriverFlow.Windows.Packages;

public sealed record StoredBackup(string Folder, BackupManifest Manifest);

public interface IBackupLibrary
{
    string Root { get; }
    Task<IReadOnlyList<StoredBackup>> ListAsync();

    /// <summary>Copies a backup with the person's own rights, so the elevated helper never writes to a chosen path.</summary>
    Task<string> CopyToAsync(StoredBackup backup, string destination);
}

/// <summary>
/// Backups live in one folder that only administrators can change. Everyone on the PC can read it,
/// so listing and copying need no elevation.
/// </summary>
public sealed class BackupLibrary(string root) : IBackupLibrary
{
    public static string DefaultRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "DriverFlow", "Backups");

    public string Root { get; } = root;

    public Task<IReadOnlyList<StoredBackup>> ListAsync() => Task.Run<IReadOnlyList<StoredBackup>>(() =>
    {
        if (!Directory.Exists(Root)) return [];
        return [.. Directory.EnumerateDirectories(Root)
            .Select(folder => (Folder: folder, Manifest: BackupValidator.TryRead(folder)))
            .Where(b => b.Manifest is not null && string.Equals(Path.GetFileName(b.Folder), b.Manifest.Id.ToString("D"), StringComparison.OrdinalIgnoreCase))
            .Select(b => new StoredBackup(b.Folder, b.Manifest!))
            .OrderByDescending(b => b.Manifest.CreatedAt)];
    });

    public Task<string> CopyToAsync(StoredBackup backup, string destination) => Task.Run(() =>
    {
        var target = Path.Combine(destination, $"DriverFlow backup {backup.Manifest.CreatedAt:yyyy-MM-dd HHmm}");
        for (var n = 2; Directory.Exists(target); n++) target = Path.Combine(destination, $"DriverFlow backup {backup.Manifest.CreatedAt:yyyy-MM-dd HHmm} ({n})");
        foreach (var file in Directory.EnumerateFiles(backup.Folder, "*", SearchOption.AllDirectories))
        {
            var copy = Path.Combine(target, Path.GetRelativePath(backup.Folder, file));
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(file, copy);
        }

        return target;
    });
}
