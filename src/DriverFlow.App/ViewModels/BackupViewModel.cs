using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DriverFlow.App.Services;
using DriverFlow.Core.Backup;
using DriverFlow.Core.Installation;
using DriverFlow.Core.Scanning;
using DriverFlow.Core.Storage;
using DriverFlow.Windows.Packages;
using DriverFlow.Windows.Shell;

namespace DriverFlow.App.ViewModels;

public sealed partial class PackageRow(DriverPackage package, Action changed) : ObservableObject
{
    public DriverPackage Package => package;
    public string Name => string.Join(", ", new[] { package.Provider ?? "Unknown publisher", package.ClassName }.Where(s => s is not null));
    public string Version => package.Version ?? "No version";
    public string Date => Describe.Date(package.Date);
    public string Use => package.UsedBy.Count == 0 ? "In the driver store only, not used by a present device" : "Used by " + string.Join(", ", package.UsedBy);
    public string PublishedName => package.PublishedName;
    public string CheckName => $"Select {Name} {package.PublishedName}";
    [ObservableProperty] public partial bool IsChecked { get; set; }
    partial void OnIsCheckedChanged(bool value) => changed();
}

public sealed class BackupRow(StoredBackup backup)
{
    public StoredBackup Backup => backup;
    public string Title => backup.Manifest.CreatedAt.LocalDateTime.ToString("f", CultureInfo.CurrentCulture);
    public string Summary => $"{Describe.Count(backup.Manifest.Packages.Count, "package", "packages")}: "
        + string.Join(", ", backup.Manifest.Packages.Select(p => p.Provider ?? p.PublishedName).Distinct().Take(6));
}

public sealed partial class BackupViewModel : ObservableObject, IRefreshable
{
    private readonly AppSession _session;
    private readonly IDeviceInventory _inventory;
    private readonly IDriverPackageCatalog _catalog;
    private readonly IBackupLibrary _library;
    private readonly IPrivilegedWorker _worker;
    private readonly IDialogs _dialogs;
    private readonly IShellServices _shell;

    public BackupViewModel(AppSession session, IDeviceInventory inventory, IDriverPackageCatalog catalog, IBackupLibrary library, IPrivilegedWorker worker, IDialogs dialogs, IShellServices shell)
    {
        (_session, _inventory, _catalog, _library, _worker, _dialogs, _shell) = (session, inventory, catalog, library, worker, dialogs, shell);
        session.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(AppSession.IsBusy)) RefreshCommands(); };
    }

    [ObservableProperty] public partial IReadOnlyList<PackageRow> Packages { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<BackupRow> Backups { get; private set; } = [];
    [ObservableProperty] public partial bool HasBackups { get; private set; }
    [ObservableProperty] public partial bool IsLoading { get; private set; }
    [ObservableProperty] public partial string Activity { get; private set; } = "";
    [ObservableProperty] public partial string BackUpSelectedText { get; private set; } = "Back up selected (0)";
    [ObservableProperty] public partial string BackUpAllText { get; private set; } = "Back up all";
    public string Location => _library.Root;
    public bool IsScanOnly => !_worker.Availability.IsAvailable;
    public string? ScanOnlyReason => _worker.Availability.Reason;

    public async Task RefreshAsync()
    {
        IsLoading = true;
        try
        {
            var devices = _session.Snapshot?.Devices is { Count: > 0 } known ? known : (await _inventory.ReadAsync(CancellationToken.None)).Devices;
            var keep = Packages.Where(p => p.IsChecked).Select(p => p.PublishedName).ToHashSet();
            Packages = [.. (await _catalog.ListAsync(devices, CancellationToken.None)).Select(p => new PackageRow(p, RefreshCommands) { IsChecked = keep.Contains(p.PublishedName) })];
            Backups = [.. (await _library.ListAsync()).Select(b => new BackupRow(b))];
            HasBackups = Backups.Count > 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Activity = "The list of driver packages could not be read.";
        }
        finally
        {
            IsLoading = false;
            RefreshCommands();
        }
    }

    private void RefreshCommands()
    {
        BackUpSelectedText = $"Back up selected ({Packages.Count(p => p.IsChecked)})";
        BackUpAllText = $"Back up all ({Packages.Count})";
        BackUpSelectedCommand.NotifyCanExecuteChanged();
        BackUpAllCommand.NotifyCanExecuteChanged();
        RestoreCommand.NotifyCanExecuteChanged();
    }

    private bool CanWork => !_session.IsBusy && !IsScanOnly;
    private bool CanBackUpSelected => CanWork && Packages.Any(p => p.IsChecked);
    private bool CanBackUpAll => CanWork && Packages.Count > 0;

    [RelayCommand(CanExecute = nameof(CanBackUpSelected))]
    private Task BackUpSelectedAsync() => BackUpAsync(false, [.. Packages.Where(p => p.IsChecked).Select(p => p.PublishedName)]);

    [RelayCommand(CanExecute = nameof(CanBackUpAll))]
    private Task BackUpAllAsync() => BackUpAsync(true, []);

    private async Task BackUpAsync(bool all, IReadOnlyList<string> names)
    {
        _session.IsWorking = true;
        Activity = "Backing up. Windows will ask for administrator approval.";
        try
        {
            var outcome = await _worker.BackUpAsync(all, names, CancellationToken.None);
            Activity = outcome.Succeeded
                ? $"{Describe.Count(outcome.Exported, "package was", "packages were")} backed up and checked."
                : $"The backup is not complete. {string.Join(" ", outcome.Problems.Take(3))}";
            await _session.Store.AddHistoryAsync(new(DateTimeOffset.Now, HistoryKind.Backup, "Driver backup", outcome.Succeeded ? Describe.Count(outcome.Exported, "package", "packages") : "Not complete", outcome.Problems.FirstOrDefault()));
        }
        finally
        {
            _session.IsWorking = false;
        }

        await RefreshAsync();
    }

    private bool CanRestore(BackupRow? row) => CanWork && row is not null;

    [RelayCommand(CanExecute = nameof(CanRestore))]
    private async Task RestoreAsync(BackupRow? row)
    {
        var backup = row!.Backup;
        var damaged = await Task.Run(() => backup.Manifest.Packages.SelectMany(p => BackupValidator.Check(backup.Folder, p)).Take(3).ToList());
        if (damaged.Count > 0)
        {
            await _dialogs.ShowAsync("This backup cannot be restored", string.Join(Environment.NewLine, damaged));
            return;
        }

        if (!await _dialogs.ConfirmAsync("Restore these packages?",
            $"{string.Join(Environment.NewLine, backup.Manifest.Packages.Take(12).Select(p => $"{p.Provider ?? p.PublishedName}, {p.ClassName}, {p.Version}"))}{(backup.Manifest.Packages.Count > 12 ? $"{Environment.NewLine}and {backup.Manifest.Packages.Count - 12} more" : "")}{Environment.NewLine}{Environment.NewLine}"
            + "Windows adds the packages to its driver store and uses the best match for each device. If a newer driver ranks higher, Windows keeps it. To go back by hand, open Device Manager, open the device's properties, and choose Driver, then Roll Back Driver.",
            "Restore")) return;

        _session.IsWorking = true;
        Activity = "Restoring. Windows will ask for administrator approval.";
        try
        {
            var outcome = await _worker.RestoreAsync(backup.Manifest.Id, [.. backup.Manifest.Packages.Select(p => p.PublishedName)], CancellationToken.None);
            var added = outcome.Packages.Count(p => p.State is RestoreState.Added or RestoreState.RestartRequired);
            Activity = outcome.End != SessionEnd.Completed ? $"{Describe.End(outcome.End)}. {outcome.Message}"
                : $"Windows accepted {added} of {Describe.Count(outcome.Packages.Count, "package", "packages")}."
                    + (outcome.Packages.Any(p => p.State == RestoreState.RestartRequired) ? " Restart Windows to finish." : "")
                    + (outcome.Packages.FirstOrDefault(p => p.Message is not null) is { } first ? $" {first.Message}" : "")
                    + " Scan again to see which driver each device uses.";
            await _session.Store.AddHistoryAsync(new(DateTimeOffset.Now, HistoryKind.Restore, "Driver restore", $"{added} of {backup.Manifest.Packages.Count} accepted", outcome.Message));
        }
        finally
        {
            _session.IsWorking = false;
        }

        await RefreshAsync();
    }

    [RelayCommand]
    private async Task CopyBackupAsync(BackupRow? row)
    {
        if (row is null || _dialogs.AskFolder("Choose where to copy this backup") is not { } folder) return;
        try
        {
            Activity = $"Copied to {await _library.CopyToAsync(row.Backup, folder)}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Activity = "The backup could not be copied to that folder.";
        }
    }

    [RelayCommand]
    private void OpenLocation() { if (!_shell.OpenFolder(_library.Root)) Activity = "The backup folder is created with the first backup."; }

    [RelayCommand]
    private void OpenDeviceManager() => _shell.OpenDeviceManager();
}
