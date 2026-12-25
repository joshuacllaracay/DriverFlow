using System.IO;
using System.Runtime;
using System.Windows;
using System.Windows.Threading;
using DriverFlow.App.Services;
using DriverFlow.Windows.Shell;
using DriverFlow.Windows.Storage;

namespace DriverFlow.App;

public static class Program
{
    private const string InstanceName = @"Local\DriverFlow.App.Instance";

    [STAThread]
    public static int Main(string[] args)
    {
        PerfTrace.Mark("main");
        using var activate = new EventWaitHandle(false, EventResetMode.AutoReset, InstanceName, out var first);
        if (!first)
        {
            // One window per person. A second start brings the first one forward.
            activate.Set();
            return 0;
        }

        // The installer looks for this name before it replaces or removes files.
        using var running = new Mutex(false, "DriverFlow.App.Running");
        ReplayStartupProfile();
        var app = new App { ShutdownMode = ShutdownMode.OnMainWindowClose };
        app.InitializeComponent();
        PerfTrace.Mark("styles");
        app.Startup += async (_, _) =>
        {
            var root = new CompositionRoot(AppServices.ForThisPc());
            app.MainWindow = root.Window;
            PerfTrace.Mark("created");
            var wait = ThreadPool.RegisterWaitForSingleObject(activate, (_, _) => app.Dispatcher.BeginInvoke(() =>
            {
                if (root.Window.WindowState == WindowState.Minimized) root.Window.WindowState = WindowState.Normal;
                root.Window.Activate();
            }), null, Timeout.Infinite, executeOnlyOnce: false);
            app.Exit += (_, _) => wait.Unregister(null);
            await root.StartAsync(args.Contains(TaskSchedulerScanScheduler.ScanArgument, StringComparer.OrdinalIgnoreCase));
        };
        app.DispatcherUnhandledException += OnUnhandled;
        return app.Run();
    }

    // .NET notes which methods start-up needs and compiles them on spare cores next time. The file holds method names only.
    private static void ReplayStartupProfile()
    {
        try
        {
            var folder = Path.GetDirectoryName(SqliteUserStore.DefaultPath)!;
            Directory.CreateDirectory(folder);
            ProfileOptimization.SetProfileRoot(folder);
            ProfileOptimization.StartProfile("startup.profile");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Start-up is slower without it, and nothing else changes.
        }
    }

    // A failed page or command should not take a running installation's window with it.
    private static void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        MessageBox.Show($"Something went wrong in DriverFlow (0x{e.Exception.HResult:X8}, {e.Exception.GetType().Name}). You can keep using it. If this repeats, restart DriverFlow.",
            "DriverFlow", MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}
