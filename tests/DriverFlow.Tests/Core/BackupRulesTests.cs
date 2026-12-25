using System.IO;
using DriverFlow.Core.Backup;

namespace DriverFlow.Tests.Core;

public sealed class BackupRulesTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("driverflow-test-").FullName;
    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Theory]
    [InlineData("oem1.inf", true)]
    [InlineData("OEM123.INF", true)]
    [InlineData("oem.inf", false)]
    [InlineData("oem1.inf.exe", false)]
    [InlineData("*", false)]
    [InlineData("netwtw.inf", false)]
    [InlineData(null, false)]
    public void Only_published_names_are_accepted(string? name, bool ok) => Assert.Equal(ok, BackupRules.IsPublishedInfName(name));

    [Theory]
    [InlineData(@"oem1.inf\x.inf", true)]
    [InlineData(@"..\x.inf", false)]
    [InlineData(@"a\..\..\x.inf", false)]
    [InlineData(@"C:\x.inf", false)]
    [InlineData(@"\\server\share\x.inf", false)]
    [InlineData(@"\x.inf", false)]
    [InlineData("a/../x.inf", false)]
    [InlineData("x.inf:stream", false)]
    [InlineData("x.inf.", false)]
    [InlineData("", false)]
    public void Manifest_paths_cannot_leave_the_backup(string path, bool ok) => Assert.Equal(ok, BackupRules.IsContainedRelativePath(path));

    private BackupManifest Save()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "oem1.inf"));
        File.WriteAllText(Path.Combine(folder.FullName, "x.inf"), "[Version]");
        File.WriteAllText(Path.Combine(folder.FullName, "x.sys"), "driver");
        var manifest = new BackupManifest
        {
            Format = 1, Id = Guid.NewGuid(), CreatedAt = DateTimeOffset.Now,
            Packages = [new() { PublishedName = "oem1.inf", InfPath = @"oem1.inf\x.inf", Files = BackupValidator.Describe(_root, folder.FullName) }],
        };
        File.WriteAllText(Path.Combine(_root, BackupManifest.FileName), BackupValidator.Serialize(manifest));
        return manifest;
    }

    [Fact]
    public void An_untouched_backup_validates()
    {
        Save();
        var read = BackupValidator.TryRead(_root);
        Assert.NotNull(read);
        Assert.Empty(BackupValidator.Check(_root, Assert.Single(read.Packages)));
    }

    [Theory]
    [InlineData("change")]
    [InlineData("delete")]
    [InlineData("add")]
    public void Any_change_to_the_stored_files_is_reported(string what)
    {
        var package = Save().Packages[0];
        var sys = Path.Combine(_root, "oem1.inf", "x.sys");
        if (what == "change") File.WriteAllText(sys, "DRIVER");
        else if (what == "delete") File.Delete(sys);
        else File.WriteAllText(Path.Combine(_root, "oem1.inf", "extra.dll"), "");
        Assert.NotEmpty(BackupValidator.Check(_root, package));
    }

    [Fact]
    public void A_manifest_that_points_outside_or_is_unreadable_is_rejected()
    {
        var manifest = Save();
        var file = Path.Combine(_root, BackupManifest.FileName);
        File.WriteAllText(file, BackupValidator.Serialize(manifest with { Packages = [manifest.Packages[0] with { InfPath = @"..\x.inf" }] }));
        Assert.Null(BackupValidator.TryRead(_root));
        File.WriteAllText(file, BackupValidator.Serialize(manifest with { Format = 99 }));
        Assert.Null(BackupValidator.TryRead(_root));
        File.WriteAllText(file, "{");
        Assert.Null(BackupValidator.TryRead(_root));
    }
}
