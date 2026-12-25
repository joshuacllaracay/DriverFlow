using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace DriverFlow.Windows.Shell;

/// <summary>Small actions that leave the app. Each one runs only from an explicit click.</summary>
public interface IShellServices
{
    bool OpenWebPage(Uri url);
    bool OpenFolder(string folder);
    bool OpenDeviceManager();
    bool RestartWindows();
    void FlashTaskbar(nint window);
}

public sealed class ShellServices : IShellServices
{
    public bool OpenWebPage(Uri url) => url is { IsAbsoluteUri: true, Scheme: "https" } && Start(new(url.AbsoluteUri) { UseShellExecute = true });

    public bool OpenFolder(string folder) => Directory.Exists(folder)
        && Start(new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")) { ArgumentList = { Path.GetFullPath(folder) } });

    public bool OpenDeviceManager() => Start(new(Path.Combine(Environment.SystemDirectory, "mmc.exe")) { UseShellExecute = true, ArgumentList = { Path.Combine(Environment.SystemDirectory, "devmgmt.msc") } });

    public bool RestartWindows() => Start(new(Path.Combine(Environment.SystemDirectory, "shutdown.exe")) { ArgumentList = { "/r", "/t", "0" }, CreateNoWindow = true });

    public void FlashTaskbar(nint window)
    {
        var info = new FLASHWINFO
        {
            cbSize = (uint)Marshal.SizeOf<FLASHWINFO>(),
            hwnd = (HWND)window,
            dwFlags = FLASHWINFO_FLAGS.FLASHW_TRAY | FLASHWINFO_FLAGS.FLASHW_TIMERNOFG,
            uCount = 3,
        };
        PInvoke.FlashWindowEx(in info);
    }

    private static bool Start(ProcessStartInfo info)
    {
        try
        {
            using var process = Process.Start(info);
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or FileNotFoundException)
        {
            return false;
        }
    }
}

public interface IScanScheduler
{
    /// <summary>Turns the weekly scan task for this user on or off. False when Windows refuses.</summary>
    Task<bool> SetWeeklyScanAsync(bool enabled);
}

/// <summary>A normal-rights Task Scheduler entry, created only when the person switches it on.</summary>
public sealed class TaskSchedulerScanScheduler : IScanScheduler
{
    public const string ScanArgument = "--scan";

    public Task<bool> SetWeeklyScanAsync(bool enabled) => Task.Run(() =>
    {
        using var user = WindowsIdentity.GetCurrent();
        var name = $@"DriverFlow weekly scan {user.User!.Value}";
        string[] arguments = enabled
            ? ["/Create", "/F", "/TN", name, "/SC", "WEEKLY", "/D", "SUN", "/ST", "10:00", "/RL", "LIMITED", "/IT", "/TR", $"\"{Environment.ProcessPath}\" {ScanArgument}"]
            : ["/Delete", "/F", "/TN", name];
        try
        {
            using var process = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), arguments) { CreateNoWindow = true })!;
            return process.WaitForExit(15000) && process.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
    });
}
