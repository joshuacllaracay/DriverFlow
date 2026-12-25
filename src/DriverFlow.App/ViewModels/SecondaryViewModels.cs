using System.Globalization;
using System.IO;
using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DriverFlow.App.Services;
using DriverFlow.Core.Storage;
using DriverFlow.Core.SystemInfo;
using DriverFlow.Windows.Shell;
using DriverFlow.Windows.SystemInfo;

namespace DriverFlow.App.ViewModels;

public sealed class HistoryRow(HistoryEntry entry)
{
    public string When => entry.When.LocalDateTime.ToString("g", CultureInfo.CurrentCulture);
    public string Kind => entry.Kind.ToString();
    public string Title => entry.Title;
    public string Result => entry.Result;
    public string? Detail => entry.Detail;
}

public sealed partial class HistoryViewModel(AppSession session, IDialogs dialogs) : ObservableObject, IRefreshable
{
    [ObservableProperty] public partial IReadOnlyList<HistoryRow> Entries { get; private set; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ClearCommand))]
    public partial bool HasEntries { get; private set; }

    public async Task RefreshAsync()
    {
        Entries = [.. (await session.Store.LoadHistoryAsync(500)).Select(e => new HistoryRow(e))];
        HasEntries = Entries.Count > 0;
    }

    [RelayCommand(CanExecute = nameof(HasEntries))]
    private async Task ClearAsync()
    {
        if (!await dialogs.ConfirmAsync("Clear history?", "This deletes the list of past scans and installs from this PC. Backups, settings and ignored packages stay.", "Clear history")) return;
        await session.Store.ClearHistoryAsync();
        await RefreshAsync();
    }
}

public sealed partial class SystemViewModel(AppSession session, ISystemSummaryReader reader, IDialogs dialogs, IShellServices shell) : ObservableObject, IRefreshable
{
    private SystemSummary? _summary;

    [ObservableProperty] public partial IReadOnlyList<DetailLine> Lines { get; private set; } = [];
    [ObservableProperty] public partial string Activity { get; private set; } = "";
    [ObservableProperty] public partial string SupportText { get; private set; } = "";
    [ObservableProperty] public partial bool HasSupport { get; private set; }

    public async Task RefreshAsync()
    {
        _summary ??= await reader.ReadAsync();
        var s = _summary;
        Lines =
        [
            new("PC", $"{s.Manufacturer} {s.Model}".Trim()),
            new("Windows", $"{s.WindowsName}, build {s.WindowsBuild}, {s.Architecture}"),
            new("Processor", s.Processor ?? "Not available"),
            new("Memory", s.MemoryBytes is { } m ? $"{(m / 1073741824.0).ToString("0.#", CultureInfo.CurrentCulture)} GB" : "Not available"),
            new("Firmware", $"{s.FirmwareVendor} {s.FirmwareVersion} {s.FirmwareDate}".Trim()),
        ];
        var support = OemSupport.FindForPc(s);
        HasSupport = support is not null;
        SupportText = support is null ? "" : $"Open {support.Vendor} support";
    }

    [RelayCommand]
    private void OpenSupport()
    {
        if (_summary is { } s && OemSupport.FindForPc(s) is { } link) shell.OpenWebPage(link.Url);
    }

    [RelayCommand]
    private async Task ExportAsync()
    {
        _summary ??= await reader.ReadAsync();
        if (dialogs.AskSaveFile($"DriverFlow report {DateTime.Now:yyyy-MM-dd}.txt") is not { } path) return;
        try
        {
            await File.WriteAllTextAsync(path, SystemReport.Build(_summary, session.Snapshot, AboutViewModel.AppVersion, DateTimeOffset.Now));
            Activity = $"Saved to {path}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Activity = "The report could not be saved there.";
        }
    }
}

public sealed record IgnoredRow(IgnoredPackage Package)
{
    public string Title => Package.Title;
    public string Since => $"Ignored since {Package.Since.LocalDateTime.ToString("d", CultureInfo.CurrentCulture)}. Only this revision is ignored.";
}

public sealed partial class SettingsViewModel : ObservableObject, IRefreshable
{
    private readonly AppSession _session;
    private readonly IScanScheduler _scheduler;
    private readonly IShellServices _shell;
    private readonly string _backupFolder;
    private bool _loading;

    public SettingsViewModel(AppSession session, IScanScheduler scheduler, IShellServices shell, string backupFolder)
    {
        (_session, _scheduler, _shell, _backupFolder) = (session, scheduler, shell, backupFolder);
        session.PropertyChanged += (_, e) => { if (e.PropertyName is nameof(AppSession.Settings) or nameof(AppSession.Ignored)) Load(); };
        Load();
    }

    [ObservableProperty] public partial AppTheme Theme { get; set; }
    [ObservableProperty] public partial bool SearchCatalog { get; set; }
    [ObservableProperty] public partial bool ScanAtLaunch { get; set; }
    [ObservableProperty] public partial bool WeeklyScan { get; set; }
    [ObservableProperty] public partial bool NotifyWhenDone { get; set; }
    [ObservableProperty] public partial bool CreateRestorePoint { get; set; }
    [ObservableProperty] public partial bool BackUpBeforeInstall { get; set; }
    [ObservableProperty] public partial string Problem { get; private set; } = "";
    [ObservableProperty] public partial IReadOnlyList<IgnoredRow> Ignored { get; private set; } = [];
    [ObservableProperty] public partial bool HasIgnored { get; private set; }
    public string BackupFolder => _backupFolder;
    public IReadOnlyList<AppTheme> Themes { get; } = [AppTheme.System, AppTheme.Light, AppTheme.Dark];

    public Task RefreshAsync() { Load(); return Task.CompletedTask; }

    private void Load()
    {
        _loading = true;
        var s = _session.Settings;
        (Theme, SearchCatalog, ScanAtLaunch, WeeklyScan, NotifyWhenDone, CreateRestorePoint, BackUpBeforeInstall) =
            (s.Theme, s.SearchCatalog, s.ScanAtLaunch, s.WeeklyScan, s.NotifyWhenDone, s.CreateRestorePoint, s.BackUpBeforeInstall);
        Ignored = [.. _session.Ignored.Select(i => new IgnoredRow(i))];
        HasIgnored = Ignored.Count > 0;
        _loading = false;
    }

    partial void OnThemeChanged(AppTheme value) => Save(s => s with { Theme = value });
    partial void OnSearchCatalogChanged(bool value) => Save(s => s with { SearchCatalog = value });
    partial void OnScanAtLaunchChanged(bool value) => Save(s => s with { ScanAtLaunch = value });
    partial void OnNotifyWhenDoneChanged(bool value) => Save(s => s with { NotifyWhenDone = value });
    partial void OnCreateRestorePointChanged(bool value) => Save(s => s with { CreateRestorePoint = value });
    partial void OnBackUpBeforeInstallChanged(bool value) => Save(s => s with { BackUpBeforeInstall = value });

    partial void OnWeeklyScanChanged(bool value)
    {
        if (!_loading) _ = SetWeeklyAsync(value);
    }

    private async Task SetWeeklyAsync(bool enabled)
    {
        Problem = "";
        if (await _scheduler.SetWeeklyScanAsync(enabled))
        {
            await _session.SaveSettingsAsync(_session.Settings with { WeeklyScan = enabled });
            return;
        }

        Problem = "Windows did not change the weekly scan. The setting was put back.";
        Load();
    }

    private void Save(Func<AppSettings, AppSettings> change)
    {
        if (!_loading) _ = _session.SaveSettingsAsync(change(_session.Settings));
    }

    [RelayCommand]
    private Task RestoreIgnoredAsync(IgnoredRow row) => _session.RestoreAsync(row.Package.Identity);

    [RelayCommand]
    private void OpenBackupFolder() => Problem = _shell.OpenFolder(_backupFolder) ? "" : "The backup folder is created with the first backup.";
}

public sealed class AboutViewModel
{
    public static string AppVersion { get; } = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "";
    public string Version => $"Version {AppVersion}";
    public IReadOnlyList<DetailLine> Components { get; } =
    [
        new("WPF-UI", "MIT License"),
        new(".NET Community Toolkit", "MIT License"),
        new("Microsoft.Data.Sqlite", "MIT License"),
        new("SQLitePCLRaw", "Apache License 2.0"),
        new("SQLite", "Public domain"),
        new(".NET", "Microsoft .NET Library License"),
    ];
}
