using System.Diagnostics;
using DriverFlow.Core.Catalog;
using DriverFlow.Core.Offers;

namespace DriverFlow.Core.Scanning;

/// <summary>
/// Runs one scan at a time. Local inventory is published as soon as it is ready while the online
/// search is still running, and nothing from a superseded scan is ever published.
/// </summary>
public sealed class ScanCoordinator(IDeviceInventory inventory, IDriverOfferSource source, TimeProvider? time = null, ICatalogSource? catalog = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Lock _gate = new();
    private CancellationTokenSource? _current;
    private long _scanId;

    /// <summary>Raised from background threads while the catalog is compared.</summary>
    public event Action<CatalogProgress>? CatalogProgressed;

    public bool IsRunning { get { lock (_gate) return _current is not null; } }

    /// <summary>Returns null when a scan is already running.</summary>
    public async Task<ScanSnapshot?> RunAsync(bool online, Func<IReadOnlySet<PackageIdentity>> ignored, Action<ScanSnapshot> publish, CancellationToken cancellationToken = default, bool includeCatalog = false)
    {
        CancellationTokenSource cts;
        long id;
        lock (_gate)
        {
            if (_current is not null) return null;
            _current = cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            id = ++_scanId;
        }

        try
        {
            return await RunCoreAsync(id, online, online && includeCatalog ? catalog : null, ignored, publish, cts.Token).ConfigureAwait(false);
        }
        finally
        {
            lock (_gate) _current = null;
            cts.Dispose();
        }
    }

    public void Cancel()
    {
        lock (_gate) _current?.Cancel();
    }

    private async Task<ScanSnapshot> RunCoreAsync(long id, bool online, ICatalogSource? from, Func<IReadOnlySet<PackageIdentity>> ignored, Action<ScanSnapshot> publish, CancellationToken token)
    {
        var clock = Stopwatch.StartNew();
        var snapshot = new ScanSnapshot { ScanId = id, Stage = ScanStage.ReadingDevices, StartedAt = _time.GetLocalNow() };
        publish(snapshot);

        // Both start now. They touch unrelated Windows components, so neither waits for the other.
        var inventoryTask = Task.Run(() => inventory.ReadAsync(token), CancellationToken.None);
        var searchClock = Stopwatch.StartNew();
        var searchTask = online ? Task.Run(() => SearchSafelyAsync(token), CancellationToken.None) : null;

        InventoryResult devices;
        string? inventoryError = null;
        try
        {
            devices = await inventoryTask.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            devices = new([], 0);
            inventoryError = "The scan was cancelled before the device list was complete.";
        }
        catch (Exception ex)
        {
            devices = new([], 0);
            inventoryError = $"Windows could not list this PC's devices (0x{ex.HResult:X8}).";
        }

        snapshot = snapshot with
        {
            Stage = searchTask is null ? ScanStage.Matching : ScanStage.SearchingOnline,
            Devices = devices.Devices,
            UnreadableDevices = devices.UnreadableDevices,
            InventoryDuration = clock.Elapsed,
            InventoryError = inventoryError,
        };
        publish(snapshot);

        // The catalog needs the device list first. It then runs beside the Windows Update search.
        var blocked = from?.BlockedReason;
        var catalogClock = Stopwatch.StartNew();
        var catalogTask = from is not null && blocked is null && inventoryError is null
            ? Task.Run(() => CompareSafelyAsync(from, devices.Devices, token), CancellationToken.None) : null;

        var search = searchTask is null
            ? new OfferSearchResult { Status = SearchStatus.NotRequested, Source = source.Name }
            : await searchTask.ConfigureAwait(false);
        TimeSpan? searchDuration = searchTask is null ? null : searchClock.Elapsed;

        CatalogResult? compared = null;
        if (catalogTask is not null)
        {
            if (!catalogTask.IsCompleted)
            {
                snapshot = snapshot with { Stage = ScanStage.ComparingCatalog, Search = search, SearchDuration = searchDuration, Offers = Match([]) };
                publish(snapshot);
            }

            compared = await catalogTask.ConfigureAwait(false);
        }

        // Without an inventory there is nothing to match against, so no offer may become selectable.
        IReadOnlyList<MatchedOffer> Match(IReadOnlyList<DriverOffer> more) => inventoryError is null
            ? new OfferMatcher(devices.Devices).Match([.. search.HasUsableOffers ? search.Offers : [], .. more], ignored()) : [];

        snapshot = snapshot with
        {
            Stage = ScanStage.Finished,
            Offers = Match(compared?.Offers ?? []),
            Search = search,
            Catalog = compared,
            CatalogBlocked = blocked,
            CatalogDuration = compared is null ? null : catalogClock.Elapsed,
            SearchDuration = searchDuration,
            FinishedAt = _time.GetLocalNow(),
        };
        publish(snapshot);
        return snapshot;
    }

    private async Task<CatalogResult> CompareSafelyAsync(ICatalogSource from, IReadOnlyList<Devices.DeviceRecord> devices, CancellationToken token)
    {
        try
        {
            return await from.FindAsync(devices, p => CatalogProgressed?.Invoke(p), token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return new() { Status = SearchStatus.Cancelled };
        }
        catch (Exception ex)
        {
            return new() { Status = SearchStatus.Failed, Problem = $"Microsoft's Update Catalog could not be compared (0x{ex.HResult:X8})." };
        }
    }

    private async Task<OfferSearchResult> SearchSafelyAsync(CancellationToken token)
    {
        try
        {
            return await source.SearchAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return new() { Status = SearchStatus.Cancelled, Source = source.Name };
        }
        catch (Exception ex)
        {
            return new() { Status = SearchStatus.Failed, Source = source.Name, HResult = ex.HResult };
        }
    }
}
