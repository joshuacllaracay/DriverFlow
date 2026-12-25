using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using DriverFlow.Tests.Fakes;
using DriverFlow.Windows.Catalog;
using DriverFlow.Windows.Packages;

namespace DriverFlow.Tests.Windows;

/// <summary>The web client against invented answers. No request leaves this PC.</summary>
public class CatalogClientTests
{
    private sealed class Answers(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<Uri> Asked = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) { Asked.Add(request.RequestUri!); return Task.FromResult(answer(request)); }
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
        public Task Wait(TimeSpan time, CancellationToken token) { Now += time; return Task.CompletedTask; }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static HttpResponseMessage Ok(byte[] body) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };

    [Theory]
    [InlineData("https://catalog.s.download.windowsupdate.com/c/x.cab", true)]
    [InlineData("https://dl.delivery.mp.microsoft.com/x.cab", true)]
    [InlineData("http://catalog.s.download.windowsupdate.com/c/x.cab", false)]
    [InlineData("https://windowsupdate.com.example.org/x.cab", false)]
    [InlineData("https://evilwindowsupdate.com/x.cab", false)]
    [InlineData("https://a@b.windowsupdate.com/x.cab", false)]
    [InlineData("https://b.windowsupdate.com:8443/x.cab", false)]
    [InlineData("file://b.windowsupdate.com/x.cab", false)]
    public void Files_come_only_from_microsofts_own_servers(string url, bool ok) => Assert.Equal(ok, CatalogClient.IsMicrosoftDownload(new Uri(url)));

    [Fact]
    public async Task A_file_counts_only_with_the_right_checksum_and_server()
    {
        byte[] body = [1, 2, 3];
        var site = new Answers(_ => Ok(body));
        using var client = new CatalogClient(site);
        var good = new Uri("https://a.windowsupdate.com/x.cab");
        var seen = new List<DriverFlow.Core.Installation.StepProgress>();
        Assert.True(await client.DownloadAsync(new(good, SHA256.HashData(body)), new MemoryStream(), seen.Add, Ct));
        Assert.Equal([new(0, 0, 3), new(100, 3, 3)], new[] { seen[0], seen[^1] });
        Assert.False(await client.DownloadAsync(new(good, new byte[32]), new MemoryStream(), _ => { }, Ct));
        site.Asked.Clear();
        Assert.False(await client.DownloadAsync(new(new Uri("https://example.org/x.cab"), SHA256.HashData(body)), new MemoryStream(), _ => { }, Ct));
        Assert.Empty(site.Asked);
    }

    [Fact]
    public async Task Pages_are_asked_again_after_a_pause_and_only_from_the_catalog()
    {
        var call = 0;
        var waits = new List<TimeSpan>();
        var site = new Answers(_ => ++call switch
        {
            1 => new(HttpStatusCode.ServiceUnavailable),
            2 => Ok(System.Text.Encoding.UTF8.GetBytes(CatalogSamples.Busy)),
            _ => Ok(System.Text.Encoding.UTF8.GetBytes(CatalogSamples.Search())),
        });
        using var client = new CatalogClient(site, (time, _) => { waits.Add(time); return Task.CompletedTask; });
        Assert.Empty(await client.SearchAsync(@"PCI\VEN_AAAA&DEV_1234", Ct));
        Assert.Equal(3, site.Asked.Count);
        Assert.Equal(2, waits.Count);
        Assert.InRange(waits[0].TotalSeconds, 4, 5.1);
        Assert.True(waits[1] > waits[0]);
        Assert.All(site.Asked, u => Assert.Equal("https://www.catalog.update.microsoft.com/Search.aspx?q=PCI%5CVEN_AAAA%26DEV_1234", u.AbsoluteUri));
    }

    [Fact]
    public async Task A_lost_connection_is_tried_twice_and_not_waited_for()
    {
        var waits = new List<TimeSpan>();
        var site = new Answers(_ => throw new HttpRequestException("offline"));
        using var client = new CatalogClient(site, (time, _) => { waits.Add(time); return Task.CompletedTask; });
        await Assert.ThrowsAsync<HttpRequestException>(() => client.SearchAsync("PCI", Ct));
        Assert.Equal(2, site.Asked.Count);
        Assert.InRange(waits.Sum(w => w.TotalSeconds), 0, 2.1);
    }

    [Fact]
    public async Task A_download_starts_over_after_a_lost_connection_a_time_limit_or_a_short_answer()
    {
        byte[] body = [1, 2, 3, 4];
        var call = 0;
        var site = new Answers(_ => ++call switch
        {
            1 => throw new TaskCanceledException("time limit"),
            2 => throw new HttpRequestException("lost"),
            3 => Short(),
            _ => Ok(body),
        });
        static HttpResponseMessage Short() { var answer = Ok([1, 2]); answer.Content.Headers.ContentLength = 4; return answer; }
        using var client = new CatalogClient(site, (_, _) => Task.CompletedTask);
        var file = new DriverFlow.Core.Catalog.CatalogFile(new("https://a.windowsupdate.com/x.cab"), SHA256.HashData(body));
        var saved = new MemoryStream();
        Assert.True(await client.DownloadAsync(file, saved, _ => { }, Ct));
        Assert.Equal(body, saved.ToArray());
        call = -10;
        var never = new Answers(_ => throw new TaskCanceledException("time limit"));
        using var offline = new CatalogClient(never, (_, _) => Task.CompletedTask);
        await Assert.ThrowsAsync<HttpRequestException>(() => offline.DownloadAsync(file, new MemoryStream(), _ => { }, Ct));
        Assert.Equal(4, never.Asked.Count);
        using var stopped = new CancellationTokenSource();
        await stopped.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => offline.DownloadAsync(file, new MemoryStream(), _ => { }, stopped.Token));
    }

    private sealed class Line(IPAddress address) : IDisposable
    {
        public IPAddress Address => address;
        public bool Closed;
        public void Dispose() => Closed = true;
    }

    [Fact]
    public async Task A_silent_address_does_not_hold_up_the_one_that_answers()
    {
        var six = IPAddress.Parse("2001:db8::1");
        var four = IPAddress.Parse("192.0.2.1");
        var silentStopped = false;
        var clock = Stopwatch.StartNew();
        using var line = await FastConnect.RaceAsync([six, four], async (address, token) =>
        {
            if (address.Equals(four)) return new Line(address);
            try { await Task.Delay(Timeout.Infinite, token); }
            finally { silentStopped = true; }
            return new Line(address);
        }, TimeSpan.FromMilliseconds(50), Ct);
        Assert.Equal(four, line.Address);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5));
        await Task.Delay(50, Ct);
        Assert.True(silentStopped);
        Assert.Equal([six, four, IPAddress.IPv6Loopback], FastConnect.Alternate([six, IPAddress.IPv6Loopback, four]));
        // Refused at once: no waiting. All refused: the reason comes back.
        using var second = await FastConnect.RaceAsync([six, four], (address, _) => address.Equals(six) ? Task.FromException<Line>(new IOException()) : Task.FromResult(new Line(address)), TimeSpan.FromSeconds(30), Ct);
        await Assert.ThrowsAsync<IOException>(() => FastConnect.RaceAsync<Line>([six, four], (_, _) => Task.FromException<Line>(new IOException()), TimeSpan.FromSeconds(30), Ct));
    }

    [Fact]
    public async Task Lookups_slow_down_once_the_site_was_busy()
    {
        var call = 0;
        var waits = new List<TimeSpan>();
        var site = new Answers(_ => Ok(System.Text.Encoding.UTF8.GetBytes(++call == 1 ? CatalogSamples.Busy : CatalogSamples.Search())));
        using var client = new CatalogClient(site, (time, _) => { waits.Add(time); return Task.CompletedTask; });
        await client.SearchAsync("A", Ct);
        waits.Clear();
        await client.SearchAsync("B", Ct);
        Assert.True(waits[0].TotalSeconds > 1.4);
    }

    [Fact]
    public async Task A_site_that_gives_no_answer_is_left_alone_after_a_while()
    {
        var clock = new Clock();
        var start = clock.Now;
        var site = new Answers(_ => Ok(System.Text.Encoding.UTF8.GetBytes(CatalogSamples.Busy)));
        using var client = new CatalogClient(site, clock.Wait, null, clock);
        for (var i = 0; i < 3; i++) await Assert.ThrowsAsync<DriverFlow.Core.Catalog.CatalogBusyException>(() => client.SearchAsync("PCI", Ct));
        Assert.InRange((clock.Now - start).TotalSeconds, 60, 100);
        Assert.InRange(site.Asked.Count, 5, 8);
    }

    [Fact]
    public async Task Answers_are_remembered_between_starts_without_naming_the_hardware()
    {
        var folder = Directory.CreateTempSubdirectory("driverflow-test-").FullName;
        try
        {
            var file = Path.Combine(folder, "catalog.db");
            var package = CatalogSamples.Package(1, "3.0", new(2026, 1, 1), ids: @"PCI\VEN_AAAA&DEV_1234");
            var site = new Answers(r => Ok(System.Text.Encoding.UTF8.GetBytes(r.RequestUri!.AbsolutePath.Contains("Search") ? CatalogSamples.Search(CatalogSamples.Row(package)) : CatalogSamples.Details(package))));
            for (var i = 0; i < 2; i++)
            {
                using var client = new CatalogClient(site, cache: new DriverFlow.Windows.Storage.CatalogCache(file));
                Assert.Equal(package.Id, Assert.Single(await client.SearchAsync(@"PCI\VEN_BBBB&DEV_7777", Ct)).Id);
                Assert.Equal([@"PCI\VEN_AAAA&DEV_1234"], (await client.GetDetailsAsync(package.Id, Ct)).HardwareIds);
            }

            Assert.Equal(2, site.Asked.Count);
            var cache = new DriverFlow.Windows.Storage.CatalogCache(file);
            Assert.Null(cache.Get<DriverFlow.Core.Catalog.CatalogDetails>("other", TimeSpan.FromDays(1)));
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Assert.DoesNotContain("VEN_BBBB", System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(file)));
            File.WriteAllText(file, "damaged");
            Assert.Null(new DriverFlow.Windows.Storage.CatalogCache(file).Get<DriverFlow.Core.Catalog.CatalogDetails>("x", TimeSpan.FromDays(1)));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>
    /// Packs a driver that is already on this PC into a cabinet file in a temporary folder, then unpacks and
    /// checks it the way the helper does with a download. Nothing is installed.
    /// </summary>
    [Fact]
    public async Task An_unpacked_driver_keeps_a_signature_that_windows_confirms()
    {
        var store = Path.Combine(Environment.SystemDirectory, "DriverStore", "FileRepository");
        var source = Directory.EnumerateDirectories(store).Where(d => Directory.GetDirectories(d).Length == 0)
            .Where(d => Directory.GetFiles(d) is { Length: >= 3 and < 12 } files && files.Sum(f => new FileInfo(f).Length) < 2_000_000)
            .SelectMany(d => Directory.GetFiles(d, "*.inf")).FirstOrDefault(InfInspector.IsSignedByMicrosoft);
        Assert.SkipWhen(source is null, "No small signed driver was found on this PC.");
        var work = Directory.CreateTempSubdirectory("driverflow-test-").FullName;
        try
        {
            var files = Directory.GetFiles(Path.GetDirectoryName(source)!);
            await File.WriteAllLinesAsync(Path.Combine(work, "list.ddf"),
                [".OPTION EXPLICIT", ".Set CabinetNameTemplate=package.cab", $".Set DiskDirectoryTemplate=\"{work}\"", ".Set MaxDiskSize=0", ".Set Cabinet=on", ".Set Compress=on", .. files.Select(f => $"\"{f}\"")], Ct);
            using var pack = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "makecab.exe"), ["/F", "list.ddf"]) { WorkingDirectory = work, CreateNoWindow = true, RedirectStandardOutput = true })!;
            await pack.StandardOutput.ReadToEndAsync(Ct);
            await pack.WaitForExitAsync(Ct);
            Assert.Equal(0, pack.ExitCode);

            var target = Directory.CreateDirectory(Path.Combine(work, "content")).FullName;
            Assert.Equal(0, await new PnpUtil().ExpandAsync(Path.Combine(work, "package.cab"), target));
            Assert.Equal(files.Select(Path.GetFileName).Order(StringComparer.OrdinalIgnoreCase), Directory.GetFiles(target).Select(Path.GetFileName).Order(StringComparer.OrdinalIgnoreCase));
            var inf = Path.Combine(target, Path.GetFileName(source)!);
            Assert.True(InfInspector.IsSignedByMicrosoft(inf));

            // One changed byte must end the trust.
            await File.AppendAllTextAsync(inf, "; changed", Ct);
            Assert.False(InfInspector.IsSignedByMicrosoft(inf));
        }
        finally { Directory.Delete(work, recursive: true); }
    }
}
