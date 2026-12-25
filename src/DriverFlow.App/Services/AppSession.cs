using CommunityToolkit.Mvvm.ComponentModel;
using DriverFlow.Core.Catalog;
using DriverFlow.Core.Devices;
using DriverFlow.Core.Installation;
using DriverFlow.Core.Offers;
using DriverFlow.Core.Scanning;
using DriverFlow.Core.Storage;

namespace DriverFlow.App.Services;

/// <summary>
/// State shared by every page: the current scan, settings and ignored packages. All members are used
/// from the UI thread; slow work runs elsewhere and comes back through the captured context.
/// </summary>
public sealed partial class AppSession(IDeviceInventory inventory, IDriverOfferSource source, IUserStore store, ICatalogSource? catalog = null) : ObservableObject
{
    private readonly ScanCoordinator _coordinator = new(inventory, source, catalog: catalog);
    private long _shownScan;

    [ObservableProperty] public partial ScanSnapshot? Snapshot { get; private set; }
    [ObservableProperty] public partial CatalogProgress? CatalogProgress { get; private set; }
    [ObservableProperty] public partial AppSettings Settings { get; private set; } = new();
    [ObservableProperty] public partial DateTimeOffset? LastSuccessfulScan { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    public partial bool IsScanning { get; private set; }

    /// <summary>An install, backup or restore is running in the elevated helper.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    public partial bool IsWorking { get; set; }

    public bool IsBusy => IsScanning || IsWorking;
    public IReadOnlyList<IgnoredPackage> Ignored { get; private set; } = [];
    public IUserStore Store => store;

    /// <summary>Raised when a scan ends, with true for a scan that produced results.</summary>
    public event Action<ScanSnapshot>? ScanFinished;

    public async Task LoadAsync()
    {
        Settings = await store.LoadSettingsAsync();
        Ignored = await store.LoadIgnoredAsync();
        LastSuccessfulScan = await store.LoadLastSuccessfulScanAsync();
    }

    public async Task SaveSettingsAsync(AppSettings settings)
    {
        Settings = settings;
        await store.SaveSettingsAsync(settings);
    }

    public async Task ScanAsync(bool online)
    {
        if (IsBusy) return;
        IsScanning = true;
        CatalogProgress = null;
        var ui = SynchronizationContext.Current;
        void Progressed(CatalogProgress p)
        {
            if (ui is null) CatalogProgress = p;
            else ui.Post(_ => CatalogProgress = p, null);
        }

        _coordinator.CatalogProgressed += Progressed;
        try
        {
            var ignored = Ignored.Select(i => i.Identity).ToHashSet();
            var final = await _coordinator.RunAsync(online, () => ignored, snapshot =>
            {
                if (ui is null) Show(snapshot);
                else ui.Post(_ => Show(snapshot), null);
            }, includeCatalog: Settings.SearchCatalog);
            if (final is null) return;
            Show(final);
            await RecordScanAsync(final);
            ScanFinished?.Invoke(final);
        }
        finally
        {
            _coordinator.CatalogProgressed -= Progressed;
            IsScanning = false;
        }
    }

    public void CancelScan() => _coordinator.Cancel();

    // Posted callbacks can arrive late or out of order. Only news about the newest scan is shown.
    private void Show(ScanSnapshot snapshot)
    {
        if (snapshot.ScanId < _shownScan || (snapshot.ScanId == _shownScan && Snapshot is { } shown && snapshot.Stage <= shown.Stage)) return;
        _shownScan = snapshot.ScanId;
        Snapshot = snapshot;
    }

    private async Task RecordScanAsync(ScanSnapshot scan)
    {
        if (scan.InventoryError is not null) return;
        var status = scan.Search!.Status;
        if (scan.Search.HasUsableOffers)
        {
            LastSuccessfulScan = scan.FinishedAt;
            await store.SaveLastSuccessfulScanAsync(scan.FinishedAt!.Value);
        }

        var offered = scan.Offers.Count(o => o.IsSelectable);
        await store.AddHistoryAsync(new(scan.FinishedAt!.Value, HistoryKind.Scan,
            status == SearchStatus.NotRequested ? "Device check" : "Scan",
            status is SearchStatus.Succeeded or SearchStatus.Partial ? $"{Describe.Count(offered, "package", "packages")} available"
            : status == SearchStatus.NotRequested ? $"{scan.Devices.Count} devices found" : Describe.SearchStatus(status),
            $"{scan.Devices.Count} devices"));
    }

    public async Task IgnoreAsync(MatchedOffer offer)
    {
        await store.IgnoreAsync(new(offer.Identity, offer.Offer.Title, DateTimeOffset.Now));
        await ReloadIgnoredAsync();
    }

    public async Task RestoreAsync(PackageIdentity identity)
    {
        await store.RestoreIgnoredAsync(identity);
        await ReloadIgnoredAsync();
    }

    private async Task ReloadIgnoredAsync()
    {
        Ignored = await store.LoadIgnoredAsync();
        OnPropertyChanged(nameof(Ignored));
        if (Snapshot is { } scan) Rematch(scan.Devices, scan.Offers.Select(o => o.Offer));
    }

    /// <summary>Reads devices again after an install and checks what really changed.</summary>
    public async Task<IReadOnlyList<VerificationResult>> VerifyAsync(InstallOutcome outcome, IReadOnlyList<MatchedOffer> packages)
    {
        InventoryResult after;
        try
        {
            after = await inventory.ReadAsync(CancellationToken.None);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return [];
        }

        // Installed packages leave the list now. The others stay selectable until the next scan.
        var done = outcome.Packages.Where(p => p.WindowsReportedSuccess).Select(p => p.Identity).ToHashSet();
        if (Snapshot is { } scan) Rematch(after.Devices, scan.Offers.Select(o => o.Offer).Where(o => !done.Contains(o.Identity)));
        return InstallVerifier.Verify(outcome, packages, after.Devices);
    }

    private void Rematch(IReadOnlyList<DeviceRecord> devices, IEnumerable<DriverOffer> offers)
    {
        if (Snapshot is not { } scan) return;
        Snapshot = scan with { Devices = devices, Offers = new OfferMatcher(devices).Match(offers, Ignored.Select(i => i.Identity).ToHashSet()) };
    }
}
