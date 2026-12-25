using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using DriverFlow.Core.Backup;
using DriverFlow.Core.Devices;
using DriverFlow.Core.Installation;
using DriverFlow.Core.Scanning;
using DriverFlow.Windows.Helper;
using DriverFlow.Windows.Packages;
using DriverFlow.Windows.Security;

namespace DriverFlow.Helper.Tests;

/// <summary>Reads permissions only. Nothing here changes a protected folder.</summary>
public class InstallLocationGuardTests
{
    private static readonly string ProgramFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

    [Fact]
    public void Windows_own_program_folders_pass() => Assert.Null(InstallLocationGuard.FindProblem(Path.Combine(ProgramFiles, "Windows NT")));

    [Fact]
    public void Folders_outside_program_files_fail()
    {
        string[] folders = [AppContext.BaseDirectory, ProgramFiles, ProgramFiles + " Copy\\App", Path.Combine(ProgramFiles, "..", "Users"), Path.Combine(ProgramFiles, "DriverFlow no such folder")];
        Assert.All(folders, f => Assert.NotNull(InstallLocationGuard.FindProblem(f)));
    }

    [Fact]
    public void A_folder_the_person_can_write_to_fails()
    {
        var folder = Directory.CreateTempSubdirectory("driverflow-test-");
        try { Assert.NotNull(InstallLocationGuard.FindProblem(folder)); }
        finally { folder.Delete(); }
    }

    [Fact]
    public void The_backup_folder_permissions_pass_and_any_extra_write_access_fails()
    {
        Assert.Null(InstallLocationGuard.FindProblem("x", ProtectedBackupStore.ProtectedSecurity()));
        var users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
        foreach (var right in new[] { FileSystemRights.WriteData, FileSystemRights.Delete, FileSystemRights.ChangePermissions, FileSystemRights.TakeOwnership, FileSystemRights.Modify })
        {
            var security = ProtectedBackupStore.ProtectedSecurity();
            security.AddAccessRule(new(users, right, AccessControlType.Allow));
            Assert.NotNull(InstallLocationGuard.FindProblem("x", security));
        }

        var owned = ProtectedBackupStore.ProtectedSecurity();
        owned.SetOwner(users);
        Assert.NotNull(InstallLocationGuard.FindProblem("x", owned));
    }
}

/// <summary>Backup and restore in a temporary folder with a stand-in for PnPUtil. No driver is touched.</summary>
public sealed class ProtectedBackupStoreTests : IDisposable, IPnpUtil, IDeviceInventory, IDriverPackageCatalog, IHelperConsent
{
    private readonly string _base = Directory.CreateTempSubdirectory("driverflow-test-").FullName;
    private readonly List<string> _added = [];
    private readonly List<RestoreApproval> _asked = [];
    private readonly Dictionary<string, int> _exportCodes = [];
    private int _addCode;
    private bool _approve = true, _signed = true, _matches = true;
    private string? _folderProblem;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private string Root => Path.Combine(_base, "DriverFlow", "Backups");
    private ProtectedBackupStore Store => new(Root, this, new(_ => _signed, (_, _) => _matches, p => Directory.CreateDirectory(p), _ => _folderProblem, _ => _signed));
    private HelperOperations Operations => new(this, this, Store, this);

    public void Dispose() => Directory.Delete(_base, recursive: true);

    Task<int> IPnpUtil.ExportAsync(string name, string target)
    {
        if (_exportCodes.TryGetValue(name, out var code)) return Task.FromResult(code);
        File.WriteAllText(Path.Combine(target, "sample.inf"), "[Version]\r\nSignature=\"$WINDOWS NT$\"\r\nClass=Net\r\nProvider=%P%\r\nDriverVer=03/04/2024,5.6.7.8\r\n[Strings]\r\nP=\"Contoso\"\r\n");
        File.WriteAllText(Path.Combine(target, "sample.sys"), "binary " + name);
        return Task.FromResult(0);
    }

    Task<int> IPnpUtil.ExpandAsync(string cab, string target) => throw new InvalidOperationException();
    Task<int> IPnpUtil.AddAndInstallAsync(string inf) { _added.Add(inf); return Task.FromResult(_addCode); }
    Task<InventoryResult> IDeviceInventory.ReadAsync(CancellationToken t) => Task.FromResult(new InventoryResult([], 0));
    Task<IReadOnlyList<DriverPackage>> IDriverPackageCatalog.ListAsync(IReadOnlyList<DeviceRecord> d, CancellationToken t) =>
        Task.FromResult<IReadOnlyList<DriverPackage>>([new() { PublishedName = "oem1.inf" }, new() { PublishedName = "oem2.inf" }]);
    Task<bool> IHelperConsent.ApproveRestoreAsync(RestoreApproval r, CancellationToken t) { _asked.Add(r); return Task.FromResult(_approve); }
    Task<bool> IInstallConsent.ApproveAsync(ApprovalRequest r, CancellationToken t) => throw new InvalidOperationException();
    Task<bool> IInstallConsent.ContinueWithoutAsync(string s, CancellationToken t) => throw new InvalidOperationException();

    private async Task<Guid> SaveAsync(params string[] names)
    {
        var outcome = await Store.ExportAsync(names, Ct);
        Assert.True(outcome.Succeeded, string.Join(" ", outcome.Problems));
        return outcome.BackupId!.Value;
    }

    [Fact]
    public async Task Exported_packages_are_described_and_listed()
    {
        var id = await SaveAsync("oem1.inf", "OEM1.INF", "oem2.inf");
        var stored = Assert.Single(await new BackupLibrary(Root).ListAsync());
        Assert.Equal(id, stored.Manifest.Id);
        Assert.Equal(["oem1.inf", "oem2.inf"], stored.Manifest.Packages.Select(p => p.PublishedName));
        var first = stored.Manifest.Packages[0];
        Assert.Equal(("Contoso", "Net", "5.6.7.8", new DateOnly(2024, 3, 4), 2), (first.Provider, first.ClassName, first.Version, first.Date!.Value, first.Files.Count));
    }

    [Fact]
    public async Task A_partial_export_is_never_called_a_success()
    {
        _exportCodes["oem2.inf"] = 5;
        var partial = await Store.ExportAsync(["oem1.inf", "oem2.inf"], Ct);
        Assert.Equal((false, 1, true), (partial.Succeeded, partial.Exported, partial.BackupId is not null));
        var none = await Store.ExportAsync(["oem2.inf"], Ct);
        Assert.Equal((false, 0, false), (none.Succeeded, none.Exported, none.BackupId is not null));
        Assert.Single(Directory.GetDirectories(Root));
    }

    [Fact]
    public async Task An_unsafe_folder_or_name_stops_the_export()
    {
        Assert.False((await Store.ExportAsync([@"..\x.inf"], Ct)).Succeeded);
        _folderProblem = "Someone else owns it.";
        var outcome = await Store.ExportAsync(["oem1.inf"], Ct);
        Assert.Contains("not safe", Assert.Single(outcome.Problems));
        Assert.Empty(Directory.GetFiles(_base, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Restore_adds_only_the_packages_that_were_asked_for()
    {
        var id = await SaveAsync("oem1.inf", "oem2.inf");
        var outcome = await Operations.RestoreAsync(id, ["oem2.inf"], Ct);
        Assert.Equal((SessionEnd.Completed, RestoreState.Added), (outcome.End, Assert.Single(outcome.Packages).State));
        Assert.Equal(Path.Combine(Root, id.ToString("D"), "oem2.inf", "sample.inf"), Assert.Single(_added));
    }

    [Theory]
    [InlineData("signature")]
    [InlineData("device")]
    [InlineData("tampered")]
    [InlineData("folder")]
    [InlineData("unknown")]
    public async Task Restore_is_blocked_before_anyone_is_asked(string reason)
    {
        var id = await SaveAsync("oem1.inf");
        if (reason == "signature") _signed = false;
        if (reason == "device") _matches = false;
        if (reason == "folder") _folderProblem = "Someone else owns it.";
        if (reason == "unknown") id = Guid.NewGuid();
        if (reason == "tampered") File.AppendAllText(Path.Combine(Root, id.ToString("D"), "oem1.inf", "sample.sys"), "!");
        Assert.Equal(SessionEnd.Blocked, (await Operations.RestoreAsync(id, ["oem1.inf"], Ct)).End);
        Assert.Empty(_asked);
        Assert.Empty(_added);
    }

    [Fact]
    public async Task Declining_the_approval_changes_nothing()
    {
        var id = await SaveAsync("oem1.inf");
        _approve = false;
        Assert.Equal(SessionEnd.ApprovalDeclined, (await Operations.RestoreAsync(id, ["oem1.inf"], Ct)).End);
        Assert.Empty(_added);
    }

    [Fact]
    public async Task Files_changed_while_the_approval_was_open_are_not_used()
    {
        var id = await SaveAsync("oem1.inf");
        var approved = Store.Inspect(id, ["oem1.inf"], []).Packages.Select(p => p.Package).ToList();
        File.AppendAllText(Path.Combine(Root, id.ToString("D"), "oem1.inf", "sample.sys"), "!");
        Assert.Equal(RestoreState.Skipped, Assert.Single(await Store.RestoreAsync(id, approved, [], Ct)).State);
        Assert.Empty(_added);
    }

    [Theory]
    [InlineData(0, RestoreState.Added)]
    [InlineData(259, RestoreState.Added)]
    [InlineData(3010, RestoreState.RestartRequired)]
    [InlineData(5, RestoreState.Failed)]
    public async Task Windows_exit_codes_are_reported_as_they_are(int code, RestoreState state)
    {
        var id = await SaveAsync("oem1.inf");
        _addCode = code;
        var result = Assert.Single((await Operations.RestoreAsync(id, ["oem1.inf"], Ct)).Packages);
        Assert.Equal(state, result.State);
        Assert.Equal(code is 259 or 5, result.Message is not null);
    }

    [Fact]
    public async Task Backup_requests_are_limited_to_packages_windows_lists()
    {
        Assert.Equal(1, (await Operations.BackUpAsync(false, ["oem1.inf", "oem99.inf"], Ct)).Exported);
        Assert.Equal(2, (await Operations.BackUpAsync(true, [], Ct)).Exported);
        Assert.False((await Operations.BackUpAsync(false, ["oem99.inf"], Ct)).Succeeded);
    }
}
