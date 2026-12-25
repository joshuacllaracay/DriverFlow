using DriverFlow.App;
using DriverFlow.App.Services;
using DriverFlow.Core.Backup;
using DriverFlow.Core.Catalog;
using DriverFlow.Core.Devices;
using DriverFlow.Core.Installation;
using DriverFlow.Core.Offers;
using DriverFlow.Core.Scanning;
using DriverFlow.Core.Selection;
using DriverFlow.Core.Storage;
using DriverFlow.Core.SystemInfo;
using DriverFlow.Windows.Packages;
using DriverFlow.Windows.Shell;
using DriverFlow.Windows.SystemInfo;

namespace DriverFlow.Tests.Fakes;

/// <summary>Stand-ins for everything outside the app. They exist only in the test project.</summary>
internal sealed class FakePc : IDeviceInventory, IDriverOfferSource, IPrivilegedWorker, IUserStore, IDriverPackageCatalog,
    IBackupLibrary, ISystemSummaryReader, IScanScheduler, ICatalogSource, IShellServices, IDialogs, INavigator
{
    public List<DeviceRecord> Devices = [];
    public OfferSearchResult Search = new() { Status = SearchStatus.Succeeded, Source = "Windows Update" };
    public List<InstallRequest> Requests = [];
    public Func<InstallRequest, IInstallProgressSink, InstallOutcome> Install = (r, _) => new() { End = SessionEnd.Completed, Packages = [.. r.Packages.Select(p => new PackageOutcome(p, "t", PackageState.Succeeded))] };
    public WorkerAvailability Availability { get; set; } = new(true);
    public Func<SelectionPlan, PlanDecision?> Decide = _ => new(true, true);
    public bool Agree = true;
    public List<SelectionPlan> Plans = [];
    public List<(string Title, string Message)> Messages = [];
    public List<AppPage> Visited = [];
    public List<IgnoredPackage> IgnoredPackages = [];
    public List<HistoryEntry> History = [];
    public AppSettings Settings = new();
    public DateTimeOffset? LastScan;
    public string? Clipboard;
    public List<Uri> Opened = [];
    public int Restarts, SearchCalls;

    public CatalogResult Compared = new() { Status = SearchStatus.Succeeded };
    public string? BlockedReason { get; set; }
    public int CatalogCalls;
    public Task<CatalogResult> FindAsync(IReadOnlyList<DeviceRecord> devices, Action<CatalogProgress> progress, CancellationToken token) { CatalogCalls++; progress(new(1, 1)); return Task.FromResult(Compared); }

    public AppServices Services => new(this, this, this, this, this, this, this, this, this, this);

    public string Name => "Windows Update";
    public string Root => @"C:\ProgramData\DriverFlow\Backups";
    public Task<InventoryResult> ReadAsync(CancellationToken t) => Task.FromResult(new InventoryResult([.. Devices], 0));
    public Task<OfferSearchResult> SearchAsync(CancellationToken t) { SearchCalls++; return Task.FromResult(Search); }
    public Task<InstallOutcome> InstallAsync(InstallRequest request, IInstallProgressSink progress, CancellationToken token) { Requests.Add(request); return Task.FromResult(Install(request, progress)); }
    public Task<BackupOutcome> BackUpAsync(bool all, IReadOnlyList<string> names, CancellationToken t) => Task.FromResult(new BackupOutcome(true, Guid.NewGuid(), names.Count, []));
    public Task<RestoreOutcome> RestoreAsync(Guid id, IReadOnlyList<string> names, CancellationToken t) => Task.FromResult(new RestoreOutcome(SessionEnd.Completed, []));

    public Task<AppSettings> LoadSettingsAsync() => Task.FromResult(Settings);
    public Task SaveSettingsAsync(AppSettings settings) { Settings = settings; return Task.CompletedTask; }
    public Task<IReadOnlyList<IgnoredPackage>> LoadIgnoredAsync() => Task.FromResult<IReadOnlyList<IgnoredPackage>>([.. IgnoredPackages]);
    public Task IgnoreAsync(IgnoredPackage package) { IgnoredPackages.Add(package); return Task.CompletedTask; }
    public Task RestoreIgnoredAsync(PackageIdentity id) { IgnoredPackages.RemoveAll(i => i.Identity == id); return Task.CompletedTask; }
    public Task AddHistoryAsync(HistoryEntry entry) { History.Insert(0, entry); return Task.CompletedTask; }
    public Task<IReadOnlyList<HistoryEntry>> LoadHistoryAsync(int limit) => Task.FromResult<IReadOnlyList<HistoryEntry>>([.. History]);
    public Task ClearHistoryAsync() { History.Clear(); return Task.CompletedTask; }
    public Task<DateTimeOffset?> LoadLastSuccessfulScanAsync() => Task.FromResult(LastScan);
    public Task SaveLastSuccessfulScanAsync(DateTimeOffset when) { LastScan = when; return Task.CompletedTask; }

    public Task<IReadOnlyList<DriverPackage>> ListAsync(IReadOnlyList<DeviceRecord> devices, CancellationToken t) => Task.FromResult<IReadOnlyList<DriverPackage>>(
    [
        new() { PublishedName = "oem1.inf", Provider = "Contoso", ClassName = "Net", Version = "1.0.0.0", Date = new(2023, 1, 1), UsedBy = ["Contoso Wi-Fi Adapter"] },
        new() { PublishedName = "oem2.inf", Provider = "Fabrikam", ClassName = "Media", Version = "4.2.0.0", Date = new(1968, 7, 18) },
    ]);
    public Task<IReadOnlyList<StoredBackup>> ListAsync() => Task.FromResult<IReadOnlyList<StoredBackup>>([]);
    public Task<string> CopyToAsync(StoredBackup backup, string destination) => Task.FromResult(destination);
    public Task<SystemSummary> ReadAsync() => Task.FromResult(new SystemSummary { Manufacturer = "Contoso", Model = "Laptop 5", Processor = "Contoso CPU", MemoryBytes = 17179869184, WindowsName = "Windows 11 Home", WindowsBuild = "26100.1", Architecture = "x64", FirmwareVendor = "Contoso", FirmwareVersion = "1.10" });
    public Task<bool> SetWeeklyScanAsync(bool enabled) => Task.FromResult(true);
    public bool OpenWebPage(Uri url) { Opened.Add(url); return true; }
    public bool OpenFolder(string folder) => true;
    public bool OpenDeviceManager() => true;
    public bool RestartWindows() { Restarts++; return true; }
    public void FlashTaskbar(nint window) { }

    public Task<PlanDecision?> ConfirmPlanAsync(SelectionPlan plan, PlanDecision defaults) { Plans.Add(plan); return Task.FromResult(plan.CanProceed ? Decide(plan) : null); }
    public Task<bool> ConfirmAsync(string title, string message, string action) { Messages.Add((title, message)); return Task.FromResult(Agree); }
    public List<UpdateSummary> Summaries = [];
    public Func<UpdateSummary, SummaryAction> AfterSummary = _ => SummaryAction.Close;
    public Task<SummaryAction> ShowSummaryAsync(UpdateSummary summary) { Summaries.Add(summary); return Task.FromResult(AfterSummary(summary)); }
    public Task ShowAsync(string title, string message) { Messages.Add((title, message)); return Task.CompletedTask; }
    public string? AskSaveFile(string suggestedName) => null;
    public string? AskFolder(string title) => null;
    public void CopyText(string text) => Clipboard = text;
    public void Go(AppPage page) => Visited.Add(page);
}
