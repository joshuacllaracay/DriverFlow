using System.Windows;
using DriverFlow.App.Services;
using DriverFlow.App.ViewModels;
using DriverFlow.App.Views;
using DriverFlow.Core.Catalog;
using DriverFlow.Core.Installation;
using DriverFlow.Core.Scanning;
using DriverFlow.Core.Storage;
using DriverFlow.Core.SystemInfo;
using DriverFlow.Windows.Catalog;
using DriverFlow.Windows.Devices;
using DriverFlow.Windows.Helper;
using DriverFlow.Windows.Packages;
using DriverFlow.Windows.Shell;
using DriverFlow.Windows.Storage;
using DriverFlow.Windows.SystemInfo;
using DriverFlow.Windows.WindowsUpdate;

namespace DriverFlow.App;

/// <summary>Everything the app needs from Windows.</summary>
public sealed record AppServices(
    IDeviceInventory Inventory,
    IDriverOfferSource Source,
    ICatalogSource Catalog,
    IUserStore Store,
    IPrivilegedWorker Worker,
    IDriverPackageCatalog Packages,
    IBackupLibrary Backups,
    ISystemSummaryReader SystemSummary,
    IScanScheduler Scheduler,
    IShellServices Shell)
{
    /// <summary>The only wiring the shipped app uses.</summary>
    public static AppServices ForThisPc() => new(
        new SetupApiDeviceInventory(),
        new WindowsUpdateOfferSource(),
        new CatalogSource(),
        new SqliteUserStore(SqliteUserStore.DefaultPath),
        new HelperClient(),
        new DriverPackageCatalog(),
        new BackupLibrary(BackupLibrary.DefaultRoot),
        new SystemSummaryReader(),
        new TaskSchedulerScanScheduler(),
        new ShellServices());
}

/// <summary>Builds the window and view models, then connects them.</summary>
public sealed class CompositionRoot
{
    private readonly IPrivilegedWorker _worker;
    private readonly ISystemSummaryReader _summary;

    public CompositionRoot(AppServices services, IDialogs? dialogs = null)
    {
        (_worker, _summary) = (services.Worker, services.SystemSummary);
        Window = new MainWindow();
        dialogs ??= Window.CreateDialogs();
        Session = new AppSession(services.Inventory, services.Source, services.Store, services.Catalog);
        Progress = new ProgressViewModel(dialogs, services.Shell);
        var workflow = new UpdateWorkflow(Session, services.Worker, dialogs, Window, Progress);
        Progress.Retry = workflow.RetryAsync;
        Results = new ResultsViewModel(Session, workflow, dialogs, services.Shell);

        Window.IsInstalling = () => Session.IsWorking;
        Window.AddPage<DashboardPage>(() => new DashboardViewModel(Session, Window, Results.ShowOlderDrivers));
        Window.AddPage<ResultsPage>(() => Results);
        Window.AddPage<ProgressPage>(() => Progress);
        Window.AddPage<BackupPage>(() => new BackupViewModel(Session, services.Inventory, services.Packages, services.Backups, services.Worker, dialogs, services.Shell));
        Window.AddPage<HistoryPage>(() => new HistoryViewModel(Session, dialogs));
        Window.AddPage<SystemPage>(() => new SystemViewModel(Session, services.SystemSummary, dialogs, services.Shell));
        Window.AddPage<SettingsPage>(() => new SettingsViewModel(Session, services.Scheduler, services.Shell, services.Backups.Root));
        Window.AddPage<AboutPage>(() => new AboutViewModel());

        if (PerfTrace.IsOn) Session.PropertyChanged += (_, e) => TraceScan(e.PropertyName);
        Session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AppSession.Settings)) Window.ApplyTheme(Session.Settings.Theme);
            if (e.PropertyName == nameof(AppSession.IsBusy) && !Session.IsBusy && Session.Settings.NotifyWhenDone && !Window.IsActive)
                services.Shell.FlashTaskbar(Window.Handle);
        };
    }

    // Records when a scan starts and when its first local results have been drawn.
    private void TraceScan(string? property)
    {
        if (property == nameof(AppSession.IsScanning) && Session.IsScanning) PerfTrace.Mark("scan");
        if (property == nameof(AppSession.Snapshot) && Session.Snapshot is { Devices.Count: > 0, Stage: var stage })
            Window.Dispatcher.BeginInvoke(() => PerfTrace.Mark($"drawn-{stage}"), System.Windows.Threading.DispatcherPriority.ContextIdle);
    }

    public MainWindow Window { get; }
    public AppSession Session { get; }
    public ResultsViewModel Results { get; }
    public ProgressViewModel Progress { get; }

    /// <summary>Shows the window first. Settings load afterwards, and a scan starts only if asked for.</summary>
    public async Task StartAsync(bool scanRequested)
    {
        Window.Loaded += (_, _) => Window.Go(AppPage.Dashboard);
        Window.ContentRendered += (_, _) => PerfTrace.Mark("window");
        Window.Show();
        // Reads the permissions of every installed file, so it must not wait for a click on the UI thread.
        _ = Task.Run(() => _worker.Availability);
        try
        {
            await Session.LoadAsync();
        }
        catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or System.IO.IOException or UnauthorizedAccessException)
        {
            await Window.CreateDialogs().ShowAsync("Settings could not be opened", "DriverFlow is using its default settings. Changes may not be saved.");
        }

        Results.PcMaker = OemSupport.FindForPc(await _summary.ReadAsync());
        if (scanRequested || Session.Settings.ScanAtLaunch) await Session.ScanAsync(online: true);
    }
}
