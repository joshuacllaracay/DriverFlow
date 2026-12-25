using DriverFlow.Core.Offers;

namespace DriverFlow.Core.Storage;

public enum AppTheme
{
    System,
    Light,
    Dark,
}

public sealed record AppSettings
{
    public AppTheme Theme { get; init; } = AppTheme.System;

    /// <summary>Compare drivers with Microsoft's Update Catalog as well.</summary>
    public bool SearchCatalog { get; init; } = true;
    public bool ScanAtLaunch { get; init; }
    public bool WeeklyScan { get; init; }
    public bool NotifyWhenDone { get; init; } = true;
    public bool CreateRestorePoint { get; init; } = true;
    public bool BackUpBeforeInstall { get; init; } = true;
}

public enum HistoryKind
{
    Scan,
    Install,
    Backup,
    Restore,
}

/// <summary>One line of local history. It must never hold hardware IDs, serial numbers or account data.</summary>
public sealed record HistoryEntry(DateTimeOffset When, HistoryKind Kind, string Title, string Result, string? Detail = null);

public sealed record IgnoredPackage(PackageIdentity Identity, string Title, DateTimeOffset Since);

/// <summary>Per-user local storage. Nothing here leaves the PC.</summary>
public interface IUserStore
{
    Task<AppSettings> LoadSettingsAsync();
    Task SaveSettingsAsync(AppSettings settings);
    Task<IReadOnlyList<IgnoredPackage>> LoadIgnoredAsync();
    Task IgnoreAsync(IgnoredPackage package);
    Task RestoreIgnoredAsync(PackageIdentity identity);
    Task AddHistoryAsync(HistoryEntry entry);
    Task<IReadOnlyList<HistoryEntry>> LoadHistoryAsync(int limit);
    Task ClearHistoryAsync();
    Task<DateTimeOffset?> LoadLastSuccessfulScanAsync();
    Task SaveLastSuccessfulScanAsync(DateTimeOffset when);
}
