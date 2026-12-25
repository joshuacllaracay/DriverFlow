using System.Collections.Concurrent;
using System.Net.Http;
using DriverFlow.Core.Catalog;
using DriverFlow.Core.Devices;
using DriverFlow.Core.Offers;
using DriverFlow.Core.Scanning;
using DriverFlow.Tests.Fakes;
using static DriverFlow.Tests.Fakes.CatalogSamples;

namespace DriverFlow.Tests.Core;

public class CatalogPageTests
{
    [Fact]
    public void Search_and_details_pages_are_read()
    {
        var package = Package(1, "3.1.0.0", new(2026, 5, 6), "A &amp; B Net Driver Update", ids: [@"pci\ven_aaaa&dev_1234", @"PCI\VEN_AAAA&DEV_1234", @"pci\ven_aaaa&dev_9999"]);
        var row = Assert.Single(CatalogPage.ParseSearch(Search(Row(package))));
        Assert.Equal((Id(1), "A & B Net Driver Update (3.1.0.0)", "3.1.0.0", new DateOnly(2026, 5, 5), 1000L), (row.Id, row.Title, row.Version, row.Date!.Value, row.Size!.Value));
        var details = CatalogPage.ParseDetails(Id(1), Details(package));
        Assert.Equal(("3.1.0.0", new DateOnly(2026, 5, 6), "AMD64", "Contoso", false, true), (details.Version, details.Date!.Value, details.Architecture, details.Provider, details.MayRequestInput, details.MayRequireRestart));
        Assert.Equal([@"pci\ven_aaaa&dev_1234", @"pci\ven_aaaa&dev_9999"], details.HardwareIds);
        Assert.Equal(2_621_440, details.Size);
    }

    [Fact]
    public void No_results_differ_from_a_page_that_is_not_understood()
    {
        Assert.Empty(CatalogPage.ParseSearch(Search()));
        Assert.Throws<CatalogFormatException>(() => CatalogPage.ParseSearch("<html>Service unavailable</html>"));
        Assert.Throws<CatalogBusyException>(() => CatalogPage.ParseSearch(CatalogSamples.Busy));
        Assert.Throws<CatalogFormatException>(() => CatalogPage.ParseSearch(CatalogSamples.Busy + "<table id=\"ctl00_catalogBody_updateMatches\"></table>"));
        Assert.Throws<CatalogFormatException>(() => CatalogPage.ParseDetails(Id(1), "<html></html>"));
        // Details of another package must never be taken for the requested one.
        Assert.Throws<CatalogFormatException>(() => CatalogPage.ParseDetails(Id(2), Details(Package(1, "1.0", new(2026, 1, 1)))));
    }

    [Fact]
    public void Download_entries_without_a_checksum_are_left_out()
    {
        var hash = Convert.ToBase64String(new byte[32]);
        var files = CatalogPage.ParseDownload($"""
            downloadInformation[0].files[0].url = 'https://a.windowsupdate.com/x.cab';
            downloadInformation[0].files[0].sha256 = '{hash}';
            downloadInformation[0].files[1].url = 'https://a.windowsupdate.com/y.cab';
            downloadInformation[0].files[2].url = 'https://a.windowsupdate.com/z.cab';
            downloadInformation[0].files[2].sha256 = 'AAAA';
            """);
        Assert.Equal("https://a.windowsupdate.com/x.cab", Assert.Single(files).Url.AbsoluteUri);
    }
}

public class CatalogRuleTests
{
    private const string Precise = @"PCI\VEN_AAAA&DEV_1234&SUBSYS_00011025";
    private const string General = @"PCI\VEN_AAAA&DEV_1234";
    private static readonly DateOnly Later = new(2026, 1, 1);

    private static bool IsUpdate(CatalogDetails package, DeviceRecord? device = null) => CatalogRule.ToOffer(package) is { } offer && CatalogRule.IsUpdateFor(offer, device ?? Card());

    [Fact]
    public void A_newer_package_for_the_same_model_is_an_update()
    {
        Assert.True(IsUpdate(Package(1, "2.1.0.0", Later, ids: General)));
        Assert.True(IsUpdate(Package(1, "2.1.0.0", Later, ids: Precise)));
        Assert.True(IsUpdate(Package(1, "2.1.0.0", Later, "Contoso - Net -", ids: General) with { Title = "Contoso - Net - 2.1.0.0" }));
    }

    [Fact]
    public void Date_and_version_must_both_be_newer()
    {
        Assert.False(IsUpdate(Package(1, "2.0.0.0", Later, ids: General)));
        Assert.False(IsUpdate(Package(1, "1.9.0.0", Later, ids: General)));
        Assert.False(IsUpdate(Package(1, "3.0.0.0", new(2025, 2, 28), ids: General)));
        Assert.True(IsUpdate(Package(1, "2.0.0.1", new(2025, 3, 1), ids: General)));
    }

    [Fact]
    public void Placeholder_dates_are_compared_only_with_each_other()
    {
        var intel = Card() with { DriverDate = new(1968, 7, 18) };
        Assert.False(IsUpdate(Package(1, "3.0.0.0", Later, ids: General), intel));
        Assert.True(IsUpdate(Package(1, "3.0.0.0", new(1968, 7, 18), ids: General), intel));
    }

    [Fact]
    public void Other_processors_types_and_models_are_never_updates()
    {
        Assert.False(IsUpdate(Package(1, "3.0.0.0", Later, arch: "ARM64", ids: General)));
        Assert.True(IsUpdate(Package(1, "3.0.0.0", Later, arch: "ARM64 , AMD64", ids: General)));
        Assert.False(IsUpdate(Package(1, "3.0.0.0", Later, "Contoso Extension Driver Update", ids: General)));
        Assert.False(IsUpdate(Package(1, "3.0.0.0", Later, "Contoso MEDIA Driver Update", ids: General)));
        Assert.False(IsUpdate(Package(1, "3.0.0.0", Later, ids: @"PCI\VEN_AAAA&DEV_1234&SUBSYS_00020000")));
        Assert.False(IsUpdate(Package(1, "n/a", Later, ids: General)));
    }

    [Fact]
    public void A_less_precise_match_than_the_current_driver_is_not_an_update()
    {
        var tailored = Card() with { MatchingDeviceId = Precise.ToLowerInvariant() };
        Assert.False(IsUpdate(Package(1, "3.0.0.0", Later, ids: General), tailored));
        Assert.True(IsUpdate(Package(1, "3.0.0.0", Later, ids: Precise), tailored));
        Assert.False(IsUpdate(Package(1, "3.0.0.0", Later, ids: General), Card() with { MatchingDeviceId = null }));
        Assert.False(IsUpdate(Package(1, "3.0.0.0", Later, ids: General), Card() with { InfName = "netrtl.inf" }));
    }

    [Fact]
    public void A_missing_driver_takes_any_package_of_the_right_type()
    {
        var missing = Card() with { ProblemCode = 28, InfName = null, DriverVersion = null, DriverDate = null, MatchingDeviceId = null };
        Assert.True(IsUpdate(Package(1, "1.0", new(2020, 1, 1), ids: General), missing));
        Assert.Equal([Precise, General], CatalogRule.SearchIds(missing));
    }

    [Fact]
    public void A_package_of_unknown_type_is_shown_as_unclear_and_cannot_be_chosen()
    {
        var offer = CatalogRule.ToOffer(Package(1, "3.0.0.0", Later, "Contoso Driver Update", ids: General))!;
        Assert.False(CatalogRule.IsUpdateFor(offer, Card()));
        Assert.Equal(OfferEligibility.UncertainType, Assert.Single(Make.Catalog([Card()], [offer])).Eligibility);
    }

    [Theory]
    [InlineData("Windows 11 Client,  version 24H2 and later,  Servicing Drivers", 26100, true)]
    [InlineData("Windows 11 Client,  version 24H2 and later,  Servicing Drivers", 22631, false)]
    [InlineData("Windows 11 Client,  version 99H9 and later,  Servicing Drivers", 26300, false)]
    [InlineData("Windows 10,  version 1809 and later,  Servicing Drivers", 26100, true)]
    [InlineData("Windows 10 Version 1803 and Later Servicing Drivers", 26100, true)]
    [InlineData("Windows 10 and later drivers", 26100, true)]
    [InlineData("Windows 10, Vibranium and later, Servicing Drivers", 26100, true)]
    [InlineData("Windows 10 Fall Creators Update and Later Servicing Drivers", 26100, true)]
    [InlineData("Windows - Client, version 21H2 and later, Servicing Drivers", 26100, true)]
    [InlineData("Windows 11 Client, version 26H1 and later, Servicing Drivers", 26300, false)]
    [InlineData("Windows 11 Client S, version 22H2 and later, Servicing Drivers", 26300, false)]
    [InlineData("Windows Server 2019 and later, Servicing Drivers", 26300, false)]
    [InlineData("Windows - Server,  version 21H2 and later,  Servicing Drivers", 26100, false)]
    [InlineData("Windows 7", 26100, false)]
    [InlineData("Windows 10 S", 26100, false)]
    public void The_windows_version_has_to_fit(string products, int build, bool fits) => Assert.Equal(fits, CatalogRule.FitsWindows(products, build));

    [Fact]
    public void Only_model_ids_are_looked_up()
    {
        Assert.Equal([General, Precise], CatalogRule.SearchIds(Card()));
        Assert.Equal([Precise], CatalogRule.SearchIds(Card() with { MatchingDeviceId = Precise }));
        Assert.Empty(CatalogRule.SearchIds(Card() with { InfName = "netrtl.inf" }));
        Assert.Empty(CatalogRule.SearchIds(Card() with { DriverProvider = "Microsoft" }));
        Assert.Empty(CatalogRule.SearchIds(Card() with { DriverDate = new(1968, 7, 18) }));
        Assert.Empty(CatalogRule.SearchIds(Card() with { HardwareIds = [@"BTHENUM\Dev_A1B2C3D4E5F6"], CompatibleIds = [], MatchingDeviceId = @"BTHENUM\Dev_A1B2C3D4E5F6" }));
        Assert.Empty(CatalogRule.SearchIds(Card() with { ClassGuid = PackageTypePolicy.FirmwareClass }));
        Assert.DoesNotContain(CatalogRule.SearchIds(Card()), i => i.Contains("SERIAL"));
    }

    [Fact]
    public void Storage_ignored_and_firmware_packages_stay_out_of_every_plan()
    {
        DeviceRecord disk = Card("5555") with { ClassName = "SCSIAdapter", ClassGuid = new("4d36e97b-e325-11ce-bfc1-08002be10318") };
        DriverOffer Offer(int n, string title, string key) => CatalogRule.ToOffer(Package(n, "3.0.0.0", Later, title, ids: $@"PCI\VEN_AAAA&DEV_{key}"))!;
        var catalog = Make.Catalog([Card(), disk], [Offer(1, "Contoso SCSIAdapter Driver Update", "5555"), Offer(2, "Contoso Net Driver Update", "1234")], PackageIdentity.ForCatalog(Id(2)));
        Assert.Equal([OfferEligibility.StorageDriver, OfferEligibility.Ignored], catalog.OrderByDescending(o => o.Eligibility).Select(o => o.Eligibility));
        Assert.Equal(OfferEligibility.UncertainType, Make.Catalog([Card()], [Offer(3, "Contoso Net Driver Update firmware", "1234")])[0].Eligibility);
    }

    [Fact]
    public void The_choice_of_windows_update_replaces_the_catalog_for_that_device()
    {
        var fromCatalog = CatalogRule.ToOffer(Package(1, "3.0.0.0", Later, ids: [General, @"PCI\VEN_AAAA&DEV_7777"]))!;
        var fromWindows = Make.Offer(2, "x") with { TargetIds = [Precise] };
        var both = Make.Catalog([Card(), Card("7777")], [fromCatalog, fromWindows]);
        Assert.Equal(["Card 7777"], both.Single(o => o.Identity.IsCatalog).Targets.Select(t => t.Device.Name));
        Assert.Single(Make.Catalog([Card()], [fromCatalog, fromWindows]));
        Assert.All(both.Where(o => o.Identity.IsCatalog), o => Assert.Equal(OfferImportance.Optional, o.Importance));
    }
}

public class CatalogFinderTests
{
    private sealed class Site : ICatalogClient
    {
        public List<CatalogDetails> Packages = [];
        public string Products = Windows11;
        public ConcurrentBag<string> Searches = [];
        public ConcurrentBag<Guid> Looked = [];
        public Func<string, Exception?> Fail = _ => null;

        public Task<IReadOnlyList<CatalogRow>> SearchAsync(string id, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Searches.Add(id);
            return Fail(id) is { } error ? Task.FromException<IReadOnlyList<CatalogRow>>(error)
                : Task.FromResult<IReadOnlyList<CatalogRow>>([.. Packages.Where(p => p.HardwareIds.Any(h => h.Contains(id, StringComparison.OrdinalIgnoreCase))).Select(p => Row(p, Products))]);
        }

        public Task<CatalogDetails> GetDetailsAsync(Guid id, CancellationToken token) { Looked.Add(id); return Task.FromResult(Packages.Single(p => p.Id == id)); }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static Task<CatalogResult> Find(Site site, params DeviceRecord[] devices) => new CatalogFinder(site, 26100).FindAsync(devices, _ => { }, Ct);
    private static string General(string key = "1234") => $@"PCI\VEN_AAAA&DEV_{key}";

    [Fact]
    public async Task The_newest_fitting_package_is_offered()
    {
        var site = new Site
        {
            Packages =
            [
                Package(1, "2.5.0.0", new(2025, 9, 1), ids: General()), Package(2, "2.9.0.0", new(2026, 2, 1), ids: General()),
                Package(3, "3.0.0.0", new(2026, 3, 1), arch: "ARM64", ids: General()), Package(4, "3.1.0.0", new(2026, 4, 1), ids: General() + "&SUBSYS_99999999"),
            ],
        };
        var result = await Find(site, Card());
        Assert.Equal("2.9.0.0", Assert.Single(result.Offers).Version);
        Assert.Equal(new CatalogCheck(CatalogState.Newer, "2.9.0.0"), result.Checks[Card().InstanceId]);
        Assert.False(result.IsUpToDate(Card()));
        // After the update the same result says so without another search.
        Assert.True(result.IsUpToDate(Card() with { DriverVersion = "2.9.0.0" }));
    }

    [Fact]
    public async Task Up_to_date_needs_proof()
    {
        async Task<CatalogState> State(params CatalogDetails[] packages) => (await Find(new Site { Packages = [.. packages] }, Card())).Checks[Card().InstanceId].State;
        Assert.Equal(CatalogState.NoNewer, await State(Package(1, "2.0.0.0", new(2025, 3, 1), ids: General())));
        Assert.Equal(CatalogState.NotListed, await State());
        // A newer package whose list of models is cut off might be for this device.
        var many = Enumerable.Range(0, 300).Select(i => $@"PCI\VEN_AAAA&DEV_1234&SUBSYS_{i:X8}").ToArray();
        Assert.Equal(CatalogState.NotListed, await State(Package(1, "2.0.0.0", new(2025, 3, 1), ids: General()), Package(2, "3.0.0.0", new(2026, 1, 1), ids: many)));
        // So might a newer package that does not say what type it is.
        Assert.Equal(CatalogState.Newer, await State(Package(1, "3.0.0.0", new(2026, 1, 1), "Contoso Driver Update", ids: General())));
    }

    [Fact]
    public async Task Devices_of_one_model_share_lookups()
    {
        var site = new Site { Packages = [Package(1, "3.0.0.0", new(2026, 1, 1), ids: General())] };
        var result = await Find(site, Card(), Card() with { InstanceId = "second" }, Card() with { InstanceId = "third" });
        Assert.Single(site.Searches);
        Assert.Single(site.Looked);
        Assert.False(result.IsUpToDate(Card()));
        Assert.Single(result.Offers);
        Assert.Equal(3, result.Checks.Count);
    }

    [Fact]
    public async Task A_failed_lookup_is_reported_and_never_means_up_to_date()
    {
        var site = new Site { Packages = [Package(1, "3.0.0.0", new(2026, 1, 1), ids: General())], Fail = id => id.Contains("7777") ? new HttpRequestException() : null };
        var partial = await Find(site, Card(), Card("7777"));
        Assert.Equal(SearchStatus.Partial, partial.Status);
        Assert.Contains("1 of 2", partial.Problem);
        Assert.Contains("scan again", partial.Problem);
        Assert.Equal(CatalogState.NotChecked, partial.Checks[Card("7777").InstanceId].State);
        Assert.Single(partial.Offers);
        var changed = await Find(new Site { Fail = _ => new CatalogFormatException("x") }, Card());
        Assert.Equal(SearchStatus.Failed, changed.Status);
        Assert.Contains("does not understand", changed.Problem);
    }

    [Fact]
    public async Task The_longer_id_is_looked_up_only_when_the_shorter_one_has_more_than_a_page()
    {
        var site = new Site { Packages = [.. Enumerable.Range(1, 25).Select(i => Package(i, "1.0", new(2024, 1, 1), ids: General()))] };
        await Find(site, Card());
        Assert.Equal([General(), General() + "&SUBSYS_00011025"], site.Searches.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_busy_catalog_is_left_alone_after_a_few_tries()
    {
        var site = new Site { Fail = _ => new CatalogBusyException() };
        var result = await Find(site, [.. Enumerable.Range(1, 30).Select(i => Card($"{i:X4}"))]);
        Assert.Equal(SearchStatus.Failed, result.Status);
        Assert.InRange(site.Searches.Count, 3, 6);
        Assert.All(result.Checks.Values, c => Assert.Equal(CatalogState.NotChecked, c.State));
    }

    [Fact]
    public async Task Parts_released_together_are_updated_to_one_common_version_or_not_at_all()
    {
        var a = Card("000A");
        var b = Card("000B") with { InfName = "oem10.inf" };
        CatalogDetails P(int n, string version, int month, string key) => Package(n, version, new(2026, month, 1), ids: General(key));
        var both = await Find(new Site { Packages = [P(1, "3.0", 1, "000A"), P(2, "4.0", 2, "000A"), P(3, "3.0", 1, "000B")] }, a, b);
        Assert.Equal(["3.0", "3.0"], both.Offers.Select(o => o.Version));
        var mixed = await Find(new Site { Packages = [P(2, "4.0", 2, "000A"), P(3, "3.0", 1, "000B")] }, a, b);
        Assert.Empty(mixed.Offers);
        Assert.All(mixed.Checks.Values, c => Assert.Equal(CatalogState.IncompleteSet, c.State));
        Assert.False(mixed.IsUpToDate(a));
        // The lists already show that no version is shared, so no package has to be opened.
        var site = new Site { Packages = [P(2, "4.0", 2, "000A"), P(3, "3.0", 1, "000B")] };
        await Find(site, a, b);
        Assert.Empty(site.Looked);
        Assert.All((await Find(new Site { Packages = [P(1, "2.0.0.0", 1, "000A"), P(2, "2.0.0.0", 1, "000B")] }, a, b)).Checks.Values, c => Assert.Equal(CatalogState.NoNewer, c.State));
        // The same package for both parts is one release already.
        Assert.Single((await Find(new Site { Packages = [P(2, "4.0", 2, "000A")] }, a, b with { InfName = "oem9.inf" })).Offers);
    }

    [Fact]
    public async Task One_package_is_enough_where_it_serves_several_devices()
    {
        var site = new Site { Packages = [Package(1, "3.0", new(2026, 1, 1), ids: General("000A")), Package(2, "3.0", new(2026, 1, 1), ids: [General("000A"), General("000B")])] };
        var result = await Find(site, Card("000A"), Card("000B"));
        Assert.Equal(PackageIdentity.ForCatalog(Id(2)), Assert.Single(result.Offers).Identity);
    }

    [Fact]
    public async Task Cancelling_stops_the_comparison() =>
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new CatalogFinder(new Site(), 26100).FindAsync([Card()], _ => { }, new CancellationToken(true)));

    [Fact]
    public async Task The_scan_asks_the_catalog_only_when_it_may()
    {
        var pc = new FakePc { Devices = [Card()] };
        Task<ScanSnapshot?> Scan(bool online, bool include) => new ScanCoordinator(pc, pc, null, pc).RunAsync(online, () => new HashSet<PackageIdentity>(), _ => { }, Ct, include);
        Assert.Null((await Scan(false, true))!.Catalog);
        Assert.Null((await Scan(true, false))!.Catalog);
        pc.BlockedReason = "Managed.";
        var blocked = (await Scan(true, true))!;
        Assert.Equal((0, "Managed."), (pc.CatalogCalls, blocked.CatalogBlocked));
        pc.BlockedReason = null;
        pc.Search = pc.Search with { Status = SearchStatus.Offline };
        pc.Compared = pc.Compared with { Offers = [CatalogRule.ToOffer(Package(1, "3.0.0.0", new(2026, 1, 1), ids: General()))!] };
        Assert.Single((await Scan(true, true))!.Offers);
        Assert.Equal(1, pc.CatalogCalls);
    }
}
