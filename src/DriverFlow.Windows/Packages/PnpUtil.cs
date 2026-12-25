using System.Diagnostics;
using DriverFlow.Core.Backup;

namespace DriverFlow.Windows.Packages;

public interface IPnpUtil
{
    /// <summary>Copies one published package out of the driver store. Returns the exit code.</summary>
    Task<int> ExportAsync(string publishedName, string targetFolder);

    /// <summary>Adds a package and lets Windows install it where it ranks best. Never restarts the PC.</summary>
    Task<int> AddAndInstallAsync(string infPath);

    /// <summary>Unpacks a cabinet file with Windows' own tool. Returns the exit code.</summary>
    Task<int> ExpandAsync(string cabinet, string targetFolder);
}

/// <summary>
/// Runs Windows' own PnPUtil from System32 with fixed switches. Its text output is translated, so
/// only exit codes are used.
/// </summary>
public sealed class PnpUtil : IPnpUtil
{
    public const int Success = 0;

    /// <summary>No present device matches, or a device already uses a better or newer driver.</summary>
    public const int NoBetterMatch = 259;
    public const int RestartRequired = 3010;

    public Task<int> ExportAsync(string publishedName, string targetFolder) =>
        BackupRules.IsPublishedInfName(publishedName)
            ? RunAsync("pnputil.exe", "/export-driver", publishedName, targetFolder)
            : throw new ArgumentException("Not a published driver package name.", nameof(publishedName));

    public Task<int> AddAndInstallAsync(string infPath) => RunAsync("pnputil.exe", "/add-driver", infPath, "/install");

    public Task<int> ExpandAsync(string cabinet, string targetFolder) => RunAsync("expand.exe", "-F:*", cabinet, targetFolder);

    private static async Task<int> RunAsync(string tool, params string[] arguments)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, tool), arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Environment.SystemDirectory,
        };
        using var process = Process.Start(start) ?? throw new InvalidOperationException($"{tool} did not start.");
        await process.WaitForExitAsync().ConfigureAwait(false);
        return process.ExitCode;
    }
}
