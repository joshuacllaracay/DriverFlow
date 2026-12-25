using System.IO;
using System.Text;
using DriverFlow.Core.Storage;
using DriverFlow.Tests.Fakes;
using DriverFlow.Windows.Devices;
using DriverFlow.Windows.Packages;
using DriverFlow.Windows.Storage;
using Microsoft.Data.Sqlite;

namespace DriverFlow.Tests.Windows;

public sealed class StorageTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("driverflow-test-").FullName;
    private string File_ => Path.Combine(_folder, "sub", "test.db");
    private SqliteUserStore Open() => new(File_);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public async Task Everything_is_still_there_after_reopening()
    {
        var when = new DateTimeOffset(2026, 2, 3, 4, 5, 6, 789, TimeSpan.FromHours(-3));
        var settings = new AppSettings { Theme = AppTheme.Dark, ScanAtLaunch = true, NotifyWhenDone = false, CreateRestorePoint = false };
        var first = Open();
        Assert.Equal(new AppSettings(), await first.LoadSettingsAsync());
        Assert.Null(await first.LoadLastSuccessfulScanAsync());
        await first.SaveSettingsAsync(settings);
        await first.SaveLastSuccessfulScanAsync(when);
        await first.IgnoreAsync(new(Make.Id(1, 2), "Package 'one'", when));
        await first.IgnoreAsync(new(Make.Id(2), "Package two", when));
        await first.RestoreIgnoredAsync(Make.Id(2));
        await first.AddHistoryAsync(new(when, HistoryKind.Install, "a", "b"));
        await first.AddHistoryAsync(new(when, HistoryKind.Backup, "c", "d", "e"));

        var again = Open();
        Assert.Equal(settings, await again.LoadSettingsAsync());
        Assert.Equal(when, await again.LoadLastSuccessfulScanAsync());
        Assert.Equal(new IgnoredPackage(Make.Id(1, 2), "Package 'one'", when), Assert.Single(await again.LoadIgnoredAsync()));
        Assert.Equal(["c", "a"], (await again.LoadHistoryAsync(10)).Select(h => h.Title));
        Assert.Single(await again.LoadHistoryAsync(1));
    }

    [Fact]
    public async Task Cleared_history_cannot_be_read_back_from_the_files()
    {
        const string Marker = "text-that-must-disappear";
        var store = Open();
        for (var i = 0; i < 50; i++) await store.AddHistoryAsync(new(DateTimeOffset.Now, HistoryKind.Scan, Marker, Marker, Marker));
        Assert.True(OnDisk(Marker));
        await store.ClearHistoryAsync();
        Assert.Empty(await store.LoadHistoryAsync(10));
        Assert.False(OnDisk(Marker), "Deleted text is still in the database files.");
    }

    private bool OnDisk(string text) => Directory.GetFiles(Path.GetDirectoryName(File_)!).Any(f =>
    {
        // Another test may close all database connections at any moment, and SQLite then removes its side files.
        if (OpenOrNull(f) is not { } opened) return false;
        using var stream = opened;
        var bytes = new byte[stream.Length];
        // The shared-memory file has locked regions, and it never holds content.
        if (f.EndsWith("-shm", StringComparison.Ordinal)) return false;
        stream.ReadExactly(bytes);
        return bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(text)) >= 0;
    });

    private static FileStream? OpenOrNull(string file)
    {
        try { return new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); }
        catch (FileNotFoundException) { return null; }
    }

    [Fact]
    public async Task Parallel_writes_are_all_kept()
    {
        var store = Open();
        await Task.WhenAll(Enumerable.Range(0, 40).Select(i => store.AddHistoryAsync(new(DateTimeOffset.Now, HistoryKind.Scan, $"{i}", "ok"))));
        Assert.Equal(40, (await store.LoadHistoryAsync(100)).Count);
    }
}

/// <summary>Reads this PC's published INF files. Output holds counts only.</summary>
public class PackageCatalogTests
{
    [Fact]
    public async Task Published_packages_are_listed_and_linked_to_devices()
    {
        var ct = TestContext.Current.CancellationToken;
        var devices = (await new SetupApiDeviceInventory().ReadAsync(ct)).Devices;
        var packages = await new DriverPackageCatalog().ListAsync(devices, ct);
        var used = devices.Where(d => d.UsesThirdPartyPackage).Select(d => d.InfName!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        TestContext.Current.TestOutputHelper!.WriteLine($"packages={packages.Count} inUse={packages.Count(p => p.UsedBy.Count > 0)} withVersion={packages.Count(p => p.Version is not null)} withDate={packages.Count(p => p.Date is not null)}");
        Assert.SkipWhen(packages.Count == 0, "This PC has no third-party driver packages.");
        Assert.Equal(0, used.Count(u => !packages.Any(p => p.PublishedName.Equals(u, StringComparison.OrdinalIgnoreCase))));
        Assert.Equal(0, packages.Count(p => p.Provider is null || p.Version is null || p.Date is null));
        Assert.Equal(0, packages.Count(p => p.Provider!.Contains('%')));

        // A device's own INF must match it, and Windows must confirm the signature.
        var sample = devices.First(d => d.UsesThirdPartyPackage);
        var inf = Path.Combine(DriverPackageCatalog.InfFolder, sample.InfName!);
        Assert.True(InfInspector.MatchesAnyDevice(inf, [sample]));
        Assert.False(InfInspector.MatchesAnyDevice(inf, [Make.Device("ZZ")]));
        Assert.True(InfInspector.IsSigned(inf));
    }

    [Fact]
    public void An_unsigned_inf_is_never_trusted()
    {
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, "[Version]\r\nSignature=\"$WINDOWS NT$\"\r\nClass=Net\r\n");
            Assert.False(InfInspector.IsSigned(file));
        }
        finally { File.Delete(file); }
    }
}
