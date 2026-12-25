using System.IO;
using System.Net.Http;
using DriverFlow.Core.Catalog;
using DriverFlow.Core.Devices;
using DriverFlow.Core.Installation;
using DriverFlow.Core.Offers;
using DriverFlow.Core.Scanning;
using DriverFlow.Windows.Catalog;
using DriverFlow.Windows.Packages;

namespace DriverFlow.Helper.Tests;

/// <summary>The elevated catalog route in a temporary folder with stand-ins for the website and Windows' tools.</summary>
public sealed class CatalogInstallTests : IDisposable, ICatalogDownloads, IDeviceInventory, IPnpUtil
{
    private static readonly PackageIdentity Id = PackageIdentity.ForCatalog(new Guid(7, 0, 0, new byte[8]));
    private readonly string _base = Directory.CreateTempSubdirectory("driverflow-test-").FullName;
    private readonly List<string> _added = [];
    private List<CatalogFile> _files = [new(new Uri("https://a.windowsupdate.com/x.cab"), new byte[32])];
    private string _infClass = "Net", _version = "2.0.0.0", _arch = "AMD64";
    private Exception? _broken;
    private bool _checksum = true, _signed = true, _matches = true, _reachable = true;
    private int _addCode, _expandCode;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private string Root => Path.Combine(_base, "DriverFlow", "Downloads");
    private CatalogPackageGateway Gateway => new(this, this, this, Root, new(_ => _signed, (_, d) => _matches && d.Count > 0, p => Directory.CreateDirectory(p), _ => null, _ => _signed));

    public void Dispose() => Directory.Delete(_base, recursive: true);

    Task<IReadOnlyList<CatalogRow>> ICatalogClient.SearchAsync(string id, CancellationToken t) => throw new InvalidOperationException("The helper never searches.");
    Task<CatalogDetails> ICatalogClient.GetDetailsAsync(Guid id, CancellationToken t) => !_reachable ? throw new HttpRequestException()
        : Task.FromResult(new CatalogDetails { Id = id, Title = "Contoso Net Driver Update (3.0.0.0)", Version = "3.0.0.0", Date = new(2026, 1, 1), Architecture = _arch, HardwareIds = [@"PCI\VEN_AAAA&DEV_1234"] });
    Task<IReadOnlyList<CatalogFile>> ICatalogDownloads.GetFilesAsync(Guid id, CancellationToken t) => Task.FromResult<IReadOnlyList<CatalogFile>>(_files);
    async Task<bool> ICatalogDownloads.DownloadAsync(CatalogFile f, Stream to, Action<StepProgress> p, CancellationToken t) { if (_broken is not null) throw _broken; await to.WriteAsync(new byte[10], t); p(new(100, 10, 10)); return _checksum; }
    Task<InventoryResult> IDeviceInventory.ReadAsync(CancellationToken t) => Task.FromResult(new InventoryResult([new()
    {
        InstanceId = @"PCI\X\1", Name = "Card", HardwareIds = [@"PCI\VEN_AAAA&DEV_1234"], MatchingDeviceId = @"PCI\VEN_AAAA&DEV_1234", ClassName = "Net",
        ProblemCode = 0, InfName = "oem1.inf", DriverVersion = _version, DriverDate = new(2025, 1, 1), DriverProvider = "Contoso",
    }], 0));
    Task<int> IPnpUtil.ExportAsync(string n, string t) => throw new InvalidOperationException();
    Task<int> IPnpUtil.AddAndInstallAsync(string inf) { _added.Add(Path.GetFileName(inf)); return Task.FromResult(_addCode); }
    Task<int> IPnpUtil.ExpandAsync(string cab, string target)
    {
        Assert.True(File.Exists(cab));
        File.WriteAllText(Path.Combine(target, "card.inf"), $"[Version]\r\nSignature=\"$WINDOWS NT$\"\r\nClass={_infClass}\r\nProvider=Contoso\r\nDriverVer=01/01/2026,3.0.0.0\r\n");
        File.WriteAllText(Path.Combine(target, "addon.inf"), "[Version]\r\nSignature=\"$WINDOWS NT$\"\r\nClass=Extension\r\nProvider=Contoso\r\nDriverVer=01/01/2026,3.0.0.0\r\n");
        return Task.FromResult(_expandCode);
    }

    private async Task<OperationResult> Run()
    {
        using var gateway = Gateway;
        var resolved = Assert.Single(await gateway.ResolveAsync([Id], Ct));
        Assert.Equal(Id, resolved.Offer.Identity);
        var download = await gateway.DownloadAsync(Id, _ => { }, Ct);
        return download.Succeeded ? await gateway.InstallAsync(Id, _ => { }) : download;
    }

    [Fact]
    public async Task The_matching_driver_is_added_and_the_download_is_removed()
    {
        Assert.Equal((true, false), ((await Run()) is var r && r.Succeeded, r.RestartRequired));
        Assert.Equal(["card.inf"], _added);
        Assert.Empty(Directory.GetFiles(_base, "*", SearchOption.AllDirectories));
        _addCode = 3010;
        Assert.True((await Run()).RestartRequired);
    }

    [Theory]
    [InlineData("checksum", "checksum")]
    [InlineData("signature", "signature")]
    [InlineData("type", "expected type")]
    [InlineData("device", "expected type")]
    [InlineData("files", "exactly one")]
    [InlineData("kind", "exactly one")]
    [InlineData("unpack", "unpacked")]
    public async Task Any_doubt_stops_the_package_before_windows_sees_it(string problem, string message)
    {
        if (problem == "checksum") _checksum = false;
        if (problem == "signature") _signed = false;
        if (problem == "type") _infClass = "Extension";
        if (problem == "device") _matches = false;
        if (problem == "files") _files.Add(_files[0]);
        if (problem == "kind") _files = [new(new Uri("https://a.windowsupdate.com/x.exe"), new byte[32])];
        if (problem == "unpack") _expandCode = 1;
        var result = await Run();
        Assert.False(result.Succeeded || result.NotNeeded);
        Assert.Contains(message, result.Message);
        Assert.Empty(_added);
    }

    [Fact]
    public async Task A_download_that_does_not_work_says_why()
    {
        _broken = new HttpRequestException();
        Assert.Contains("could not be reached", (await Run()).Message);
        _broken = new CatalogBusyException();
        Assert.Contains("busy", (await Run()).Message);
        _broken = new IOException();
        Assert.Contains("could not be saved", (await Run()).Message);
        Assert.Empty(_added);
    }

    [Fact]
    public async Task Windows_keeping_its_driver_is_not_reported_as_an_update_or_a_failure()
    {
        _addCode = 259;
        var kept = await Run();
        Assert.Equal((false, true), (kept.Succeeded, kept.NotNeeded));
        _added.Clear();
        _version = "3.0.0.0";
        Assert.True((await Run()).NotNeeded);
        Assert.Empty(_added);
        (_version, _addCode) = ("2.0.0.0", 5);
        Assert.Contains("code 5", (await Run()).Message);
    }

    [Fact]
    public async Task Packages_that_cannot_be_confirmed_are_not_resolved()
    {
        using var gateway = Gateway;
        Assert.Empty(await gateway.ResolveAsync([new(Id.UpdateId, 3)], Ct));
        _arch = "ARM64";
        Assert.Empty(await gateway.ResolveAsync([Id], Ct));
        (_arch, _reachable) = ("AMD64", false);
        Assert.Empty(await gateway.ResolveAsync([Id], Ct));
    }
}
