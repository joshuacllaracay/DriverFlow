using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DriverFlow.Core.Backup;

/// <summary>A third-party package in the Windows driver store, whether or not a device uses it.</summary>
public sealed record DriverPackage
{
    /// <summary>Name Windows gave the package, such as oem12.inf.</summary>
    public required string PublishedName { get; init; }
    public string? Provider { get; init; }
    public string? ClassName { get; init; }
    public string? Version { get; init; }
    public DateOnly? Date { get; init; }

    /// <summary>Present devices whose active driver comes from this package. Empty means store only.</summary>
    public IReadOnlyList<string> UsedBy { get; init; } = [];
}

public sealed record BackupFile(string Path, long Size, string Sha256);

public sealed record BackedUpPackage
{
    public required string PublishedName { get; init; }
    public required string InfPath { get; init; }
    public string? Provider { get; init; }
    public string? ClassName { get; init; }
    public string? Version { get; init; }
    public DateOnly? Date { get; init; }
    public required IReadOnlyList<BackupFile> Files { get; init; }
}

public sealed record BackupManifest
{
    public const int CurrentFormat = 1;
    public const string FileName = "manifest.json";
    public required int Format { get; init; }
    public required Guid Id { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
    public required IReadOnlyList<BackedUpPackage> Packages { get; init; }
}

public sealed record BackupOutcome(bool Succeeded, Guid? BackupId, int Exported, IReadOnlyList<string> Problems);

public enum RestoreState
{
    /// <summary>Windows accepted the package and made it available to matching devices.</summary>
    Added,
    RestartRequired,
    Failed,
    Skipped,
}

public sealed record RestoredPackage(string PublishedName, RestoreState State, string? Message = null);

public sealed record RestoreOutcome(Installation.SessionEnd End, IReadOnlyList<RestoredPackage> Packages, string? Message = null);

public static partial class BackupRules
{
    public const int MaxPackages = 512;

    [GeneratedRegex(@"\Aoem[0-9]{1,6}\.inf\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PublishedInf();

    public static bool IsPublishedInfName(string? name) => name is not null && PublishedInf().IsMatch(name);

    /// <summary>True for a relative path made of plain names, so it cannot leave its folder.</summary>
    public static bool IsContainedRelativePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > 400 || Path.IsPathRooted(path) || path.Contains(':')) return false;
        return path.Split('\\', '/').All(part => part.Length > 0 && part is not ("." or "..") && part.TrimEnd(' ', '.').Length == part.Length
            && part.IndexOfAny(Path.GetInvalidFileNameChars()) < 0);
    }
}

public static class BackupValidator
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, MaxDepth = 8 };

    public static string Serialize(BackupManifest manifest) => JsonSerializer.Serialize(manifest, Json);

    public static BackupManifest? TryRead(string folder)
    {
        try
        {
            var file = new FileInfo(Path.Combine(folder, BackupManifest.FileName));
            if (!file.Exists || file.Length > 32 * 1024 * 1024) return null;
            var manifest = JsonSerializer.Deserialize<BackupManifest>(File.ReadAllText(file.FullName), Json);
            return manifest is { Format: BackupManifest.CurrentFormat } && manifest.Packages.All(IsWellFormed) ? manifest : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool IsWellFormed(BackedUpPackage p) =>
        BackupRules.IsPublishedInfName(p.PublishedName)
        && BackupRules.IsContainedRelativePath(p.InfPath)
        && p.InfPath.EndsWith(".inf", StringComparison.OrdinalIgnoreCase)
        && p.Files.Count > 0
        && p.Files.All(f => BackupRules.IsContainedRelativePath(f.Path))
        && p.Files.Any(f => string.Equals(f.Path, p.InfPath, StringComparison.OrdinalIgnoreCase));

    /// <summary>Lists what is wrong with a stored package. Empty means every file is present and unchanged.</summary>
    public static IReadOnlyList<string> Check(string folder, BackedUpPackage package)
    {
        var problems = new List<string>();
        var known = package.Files.Select(f => Path.GetFullPath(Path.Combine(folder, f.Path))).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var file in package.Files)
        {
            var path = Path.Combine(folder, file.Path);
            if (HasReparsePoint(folder, path)) problems.Add($"{file.Path} is redirected to another location.");
            else if (!File.Exists(path)) problems.Add($"{file.Path} is missing.");
            else if (new FileInfo(path).Length != file.Size || Hash(path) != file.Sha256) problems.Add($"{file.Path} has changed since the backup.");
        }

        var packageFolder = Path.GetDirectoryName(Path.Combine(folder, package.InfPath))!;
        if (Directory.Exists(packageFolder)
            && Directory.EnumerateFiles(packageFolder, "*", SearchOption.AllDirectories).Any(f => !known.Contains(Path.GetFullPath(f))))
        {
            problems.Add("The folder holds files that were not part of the backup.");
        }

        return problems;
    }

    public static IReadOnlyList<BackupFile> Describe(string root, string packageFolder) =>
        [.. Directory.EnumerateFiles(packageFolder, "*", SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase)
            .Select(f => new BackupFile(Path.GetRelativePath(root, f), new FileInfo(f).Length, Hash(f)))];

    public static bool HasReparsePoint(string root, string path)
    {
        var stop = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        for (var current = Path.GetFullPath(path); current is not null && current.Length >= stop.Length; current = Path.GetDirectoryName(current))
        {
            var info = new FileInfo(current);
            if ((File.Exists(current) || Directory.Exists(current)) && info.Attributes.HasFlag(FileAttributes.ReparsePoint)) return true;
        }

        return false;
    }

    private static string Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }
}
