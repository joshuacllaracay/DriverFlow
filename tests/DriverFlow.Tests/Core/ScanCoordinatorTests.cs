using DriverFlow.Core.Offers;
using DriverFlow.Core.Scanning;
using DriverFlow.Tests.Fakes;

namespace DriverFlow.Tests.Core;

public class ScanCoordinatorTests
{
    private sealed class Inventory(Func<CancellationToken, Task<InventoryResult>> read) : IDeviceInventory
    {
        public int Calls;
        public Task<InventoryResult> ReadAsync(CancellationToken t) { Interlocked.Increment(ref Calls); return read(t); }
    }

    private sealed class Source(Func<CancellationToken, Task<OfferSearchResult>> search) : IDriverOfferSource
    {
        public int Calls;
        public string Name => "Test";
        public Task<OfferSearchResult> SearchAsync(CancellationToken t) { Interlocked.Increment(ref Calls); return search(t); }
    }

    private static Inventory OneDevice() => new(_ => Task.FromResult(new InventoryResult([Make.Device("A")], 0)));
    private static OfferSearchResult Found(SearchStatus status = SearchStatus.Succeeded) => new() { Status = status, Source = "Test", Offers = [Make.Offer(1, "A")] };
    private static IReadOnlySet<PackageIdentity> NoneIgnored() => new HashSet<PackageIdentity>();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Local_devices_are_published_while_the_online_search_is_pending()
    {
        var release = new TaskCompletionSource<OfferSearchResult>();
        var localRows = new TaskCompletionSource<ScanSnapshot>();
        var coordinator = new ScanCoordinator(OneDevice(), new Source(_ => release.Task));
        var run = coordinator.RunAsync(true, NoneIgnored, s => { if (s.Stage == ScanStage.SearchingOnline) localRows.TrySetResult(s); }, Ct);
        var early = await localRows.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        Assert.Single(early.Devices);
        Assert.Empty(early.Offers);
        Assert.False(run.IsCompleted);
        release.SetResult(Found());
        Assert.Single((await run)!.Offers);
    }

    [Fact]
    public async Task A_second_scan_is_refused_while_one_is_running()
    {
        var release = new TaskCompletionSource<OfferSearchResult>();
        var inventory = OneDevice();
        var coordinator = new ScanCoordinator(inventory, new Source(_ => release.Task));
        var first = coordinator.RunAsync(true, NoneIgnored, _ => { }, Ct);
        Assert.Null(await coordinator.RunAsync(true, NoneIgnored, _ => { }, Ct));
        release.SetResult(Found());
        await first;
        Assert.Equal(1, inventory.Calls);
        Assert.False(coordinator.IsRunning);
    }

    [Fact]
    public async Task Local_only_scan_never_calls_the_online_source()
    {
        var source = new Source(_ => Task.FromResult(Found()));
        var result = await new ScanCoordinator(OneDevice(), source).RunAsync(false, NoneIgnored, _ => { }, Ct);
        Assert.Equal(0, source.Calls);
        Assert.Equal(SearchStatus.NotRequested, result!.Search!.Status);
        Assert.Single(result.Devices);
    }

    [Theory]
    [InlineData(SearchStatus.Offline)]
    [InlineData(SearchStatus.AccessDenied)]
    [InlineData(SearchStatus.BlockedByPolicy)]
    [InlineData(SearchStatus.ServiceUnavailable)]
    public async Task Search_failures_keep_local_devices_and_stay_distinct_from_an_empty_success(SearchStatus status)
    {
        var result = await new ScanCoordinator(OneDevice(), new Source(_ => Task.FromResult(Found(status)))).RunAsync(true, NoneIgnored, _ => { }, Ct);
        Assert.Equal(status, result!.Search!.Status);
        Assert.False(result.Search.HasUsableOffers);
        Assert.Empty(result.Offers);
        Assert.Single(result.Devices);
    }

    [Fact]
    public async Task A_throwing_source_becomes_a_failed_search_with_its_code()
    {
        var result = await new ScanCoordinator(OneDevice(), new Source(_ => throw new System.Runtime.InteropServices.COMException("x", unchecked((int)0x80240FFF)))).RunAsync(true, NoneIgnored, _ => { }, Ct);
        Assert.Equal(SearchStatus.Failed, result!.Search!.Status);
        Assert.Equal(unchecked((int)0x80240FFF), result.Search.HResult);
    }

    [Fact]
    public async Task Cancelling_keeps_the_local_rows_and_allows_another_scan()
    {
        var coordinator = new ScanCoordinator(OneDevice(), new Source(async t => { await Task.Delay(Timeout.Infinite, t); return Found(); }));
        var result = await coordinator.RunAsync(true, NoneIgnored, s => { if (s.Stage == ScanStage.SearchingOnline) coordinator.Cancel(); }, Ct);
        Assert.Equal(SearchStatus.Cancelled, result!.Search!.Status);
        Assert.Single(result.Devices);
        Assert.NotNull(await coordinator.RunAsync(false, NoneIgnored, _ => { }, Ct));
    }

    [Fact]
    public async Task Without_an_inventory_no_offer_becomes_selectable()
    {
        var broken = new Inventory(_ => throw new InvalidOperationException());
        var result = await new ScanCoordinator(broken, new Source(_ => Task.FromResult(Found()))).RunAsync(true, NoneIgnored, _ => { }, Ct);
        Assert.NotNull(result!.InventoryError);
        Assert.Empty(result.Offers);
    }

    [Fact]
    public async Task Nothing_is_published_after_the_scan_finishes()
    {
        var stages = new List<ScanStage>();
        await new ScanCoordinator(OneDevice(), new Source(_ => Task.FromResult(Found()))).RunAsync(true, NoneIgnored, s => { lock (stages) stages.Add(s.Stage); }, Ct);
        Assert.Equal([ScanStage.ReadingDevices, ScanStage.SearchingOnline, ScanStage.Finished], stages);
    }
}
