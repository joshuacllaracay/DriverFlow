using System.IO;
using System.Security.Principal;
using System.Windows;
using System.Windows.Threading;
using DriverFlow.Core.Ipc;
using DriverFlow.Windows.Devices;
using DriverFlow.Windows.Helper;
using DriverFlow.Windows.Packages;
using DriverFlow.Windows.Security;

namespace DriverFlow.Helper;

/// <summary>
/// The only part of DriverFlow that runs with administrator rights. It serves one request from the
/// app that started it, asks for approval in its own window, and exits.
/// </summary>
public static class Program
{
    private const int Refused = 2;
    private const int Failed = 3;

    [STAThread]
    public static int Main(string[] args)
    {
        var folder = AppContext.BaseDirectory;
        if (HelperArguments.Parse(args) is not { } arguments || !IsElevated() || InstallLocationGuard.FindProblem(folder) is not null) return Refused;

        // The approval window lives on this thread. Windows Update work runs on background threads.
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Startup += async (_, _) => app.Shutdown(await ServeAsync(arguments, Path.Combine(folder, "DriverFlow.App.exe"), app.Dispatcher));
        return app.Run();
    }

    private static async Task<int> ServeAsync(HelperArguments arguments, string appPath, Dispatcher dispatcher)
    {
        try
        {
            await using var pipe = await HelperConnection.OpenAsync(arguments, appPath, CancellationToken.None);
            if (pipe is null) return Refused;
            using var channel = new MessageChannel(pipe);
            var backups = new ProtectedBackupStore(BackupLibrary.DefaultRoot, new PnpUtil(), ProtectedBackupStore.Checks.Windows);
            var operations = new HelperOperations(new SetupApiDeviceInventory(), new DriverPackageCatalog(), backups, new WindowConsent(dispatcher));
            await new HelperSession(channel, operations).RunAsync();
            return 0;
        }
        catch (Exception ex) when (ex is IOException or ProtocolException or OperationCanceledException)
        {
            return Failed;
        }
    }

    private static bool IsElevated()
    {
        using var user = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator);
    }
}
