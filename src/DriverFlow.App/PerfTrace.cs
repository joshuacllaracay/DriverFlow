using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace DriverFlow.App;

/// <summary>
/// Writes start-up and scan timings when DRIVERFLOW_PERF names a file. Off otherwise. Only times are written.
/// </summary>
internal static class PerfTrace
{
    private static readonly string? File = Environment.GetEnvironmentVariable("DRIVERFLOW_PERF");

    public static bool IsOn => !string.IsNullOrEmpty(File);

    public static void Mark(string name)
    {
        if (string.IsNullOrEmpty(File)) return;
        using var process = Process.GetCurrentProcess();
        var elapsed = (DateTime.Now - process.StartTime).TotalMilliseconds;
        System.IO.File.AppendAllText(File, string.Create(CultureInfo.InvariantCulture, $"{name} {elapsed:F0}{Environment.NewLine}"));
    }
}
