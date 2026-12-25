using DriverFlow.Core.Devices;
using DriverFlow.Core.Installation;
using DriverFlow.Core.Offers;
using DriverFlow.Core.Scanning;
using DriverFlow.Tests.Fakes;

namespace DriverFlow.Tests.Core;

public class InstallOrchestratorTests
{
    private sealed class Rig : IDeviceInventory, IPackageGateway, IInstallGuards, IInstallConsent, ISafetySteps, IInstallProgressSink
    {
        public List<DeviceRecord> Devices = [Make.Device("A"), Make.Device("B"), Make.Device("C", className: "Media", classGuid: Make.DisplayClass)];
        public List<ResolvedPackage> Offered = [];
        public List<string> Log = [];
        public List<PackageProgress> Progress = [];
        public ApprovalRequest? Asked;
        public bool Approve = true, ContinueWithout, RestartPending, Busy;
        public long Free = long.MaxValue;
        public SafetyResult Restore = new(true), Backup = new(true);
        public Dictionary<PackageIdentity, OperationResult> Downloads = [], Installs = [];
        public Action<string>? OnStep;

        public void Offer(DriverOffer offer, string? license = null) => Offered.Add(new(offer, license));
        public Task<InstallOutcome> Run(InstallRequest request, CancellationToken? token = null) =>
            new InstallOrchestrator(this, this, this, this, this, this).RunAsync(request, token ?? TestContext.Current.CancellationToken);
        public Task<InstallOutcome> Run(params PackageIdentity[] ids) => Run(new InstallRequest { Packages = ids });

        private void Step(string text) { Log.Add(text); OnStep?.Invoke(text); }
        public Task<InventoryResult> ReadAsync(CancellationToken t) => Task.FromResult(new InventoryResult(Devices, 0));
        public Task<IReadOnlyList<ResolvedPackage>> ResolveAsync(IReadOnlyList<PackageIdentity> ids, CancellationToken t) => Task.FromResult<IReadOnlyList<ResolvedPackage>>(Offered);
        public Task AcceptLicenseAsync(PackageIdentity id) { Step($"license {id.UpdateId.ToByteArray()[0]}"); return Task.CompletedTask; }
        public Task<OperationResult> DownloadAsync(PackageIdentity id, Action<StepProgress> p, CancellationToken t)
        {
            Step($"download {id.UpdateId.ToByteArray()[0]}");
            t.ThrowIfCancellationRequested();
            return Task.FromResult(Downloads.GetValueOrDefault(id, new(true)));
        }
        public Task<OperationResult> InstallAsync(PackageIdentity id, Action<StepProgress> p)
        {
            Step($"install {id.UpdateId.ToByteArray()[0]}");
            return Task.FromResult(Installs.GetValueOrDefault(id, new(true)));
        }
        public bool IsRestartPending() => RestartPending;
        public bool IsInstallerBusy() => Busy;
        public long FreeSystemDriveBytes() => Free;
        public Task<bool> ApproveAsync(ApprovalRequest r, CancellationToken t) { Asked = r; Step("approve"); return Task.FromResult(Approve); }
        public Task<bool> ContinueWithoutAsync(string what, CancellationToken t) { Step("continue?"); return Task.FromResult(ContinueWithout); }
        public Task<SafetyResult> CreateRestorePointAsync(CancellationToken t) { Step("restore point"); return Task.FromResult(Restore); }
        public Task<SafetyResult> BackUpAsync(IReadOnlyList<string> infs, CancellationToken t) { Step("backup " + string.Join(",", infs)); return Task.FromResult(Backup); }
        public void Stage(InstallStage stage) { }
        public void Package(PackageProgress p) => Progress.Add(p);
    }

    private static readonly PackageIdentity P1 = Make.Id(1), P2 = Make.Id(2), P3 = Make.Id(3);

    [Fact]
    public async Task Everything_is_downloaded_before_the_first_install_and_network_goes_last()
    {
        var rig = new Rig();
        rig.Offer(Make.Offer(1, "A"));
        rig.Offer(Make.Offer(3, "C", driverClass: "Media"));
        var outcome = await rig.Run(P1, P3);
        Assert.Equal(["approve", "download 1", "download 3", "install 3", "install 1"], rig.Log);
        Assert.Equal(SessionEnd.Completed, outcome.End);
        Assert.All(outcome.Packages, p => Assert.Equal(PackageState.Succeeded, p.State));
    }

    [Fact]
    public async Task Nothing_is_downloaded_when_approval_is_declined()
    {
        var rig = new Rig { Approve = false };
        rig.Offer(Make.Offer(1, "A"), "Terms");
        Assert.Equal(SessionEnd.ApprovalDeclined, (await rig.Run(P1)).End);
        Assert.Equal(["approve"], rig.Log);
    }

    [Fact]
    public async Task Extra_packages_from_the_update_service_never_reach_approval_or_install()
    {
        var rig = new Rig();
        rig.Offer(Make.Offer(1, "A"));
        rig.Offer(Make.Offer(2, "B"));
        await rig.Run(P1);
        Assert.Equal(P1, Assert.Single(rig.Asked!.Items).Package.Identity);
        Assert.DoesNotContain("install 2", rig.Log);
    }

    [Fact]
    public async Task A_different_revision_is_skipped_instead_of_substituted()
    {
        var rig = new Rig();
        rig.Offer(Make.Offer(1, "A", revision: 2));
        var outcome = await rig.Run(P1);
        Assert.Equal(SessionEnd.Blocked, outcome.End);
        Assert.Equal(PackageState.Skipped, Assert.Single(outcome.Packages).State);
        Assert.Empty(rig.Log);
    }

    [Fact]
    public async Task Firmware_ignored_hidden_and_unmatched_packages_are_refused_by_the_helper_too()
    {
        var rig = new Rig();
        rig.Offer(Make.Offer(1, "A", driverClass: "Firmware"));
        rig.Offer(Make.Offer(2, "B"));
        rig.Offer(Make.Offer(3, "gone"));
        rig.Offer(Make.Offer(4, "C", driverClass: "Media") with { IsHidden = true });
        var outcome = await rig.Run(new InstallRequest { Packages = [P1, P2, P3, Make.Id(4)], Ignored = [P2] });
        Assert.Equal(SessionEnd.Blocked, outcome.End);
        Assert.All(outcome.Packages, p => Assert.Equal(PackageState.Skipped, p.State));
        Assert.Equal(4, outcome.Packages.Count);
        Assert.Empty(rig.Log);
    }

    [Fact]
    public async Task Competing_packages_stop_the_session_before_approval()
    {
        var rig = new Rig();
        rig.Offer(Make.Offer(1, "A"));
        rig.Offer(Make.Offer(2, "A"));
        Assert.Equal(SessionEnd.Blocked, (await rig.Run(P1, P2)).End);
        Assert.Empty(rig.Log);
    }

    [Fact]
    public async Task One_failure_does_not_stop_the_others_and_keeps_its_code()
    {
        var rig = new Rig();
        rig.Offer(Make.Offer(1, "A"));
        rig.Offer(Make.Offer(2, "B"));
        rig.Offer(Make.Offer(3, "C", driverClass: "Media"));
        rig.Downloads[P1] = new(false, unchecked((int)0x80072EE7));
        rig.Installs[P2] = new(true, RestartRequired: true);
        var outcome = await rig.Run(P1, P2, P3);
        Assert.Equal([PackageState.Failed, PackageState.RestartRequired, PackageState.Succeeded], outcome.Packages.Select(p => p.State));
        Assert.Equal(unchecked((int)0x80072EE7), outcome.Packages[0].HResult);
        Assert.Contains("internet", outcome.Packages[0].Message);
        Assert.True(outcome.RestartRequired);
        Assert.DoesNotContain("install 1", rig.Log);
    }

    [Fact]
    public async Task Cancelling_during_an_install_lets_it_finish_and_stops_the_rest()
    {
        using var cts = new CancellationTokenSource();
        var rig = new Rig { OnStep = s => { if (s == "install 1") cts.Cancel(); } };
        rig.Offer(Make.Offer(1, "A"));
        rig.Offer(Make.Offer(2, "B"));
        var outcome = await rig.Run(new InstallRequest { Packages = [P1, P2] }, cts.Token);
        Assert.Equal(SessionEnd.Cancelled, outcome.End);
        Assert.Equal([PackageState.Succeeded, PackageState.Cancelled], outcome.Packages.Select(p => p.State));
    }

    [Fact]
    public async Task Cancelling_during_download_installs_nothing()
    {
        using var cts = new CancellationTokenSource();
        var rig = new Rig { OnStep = s => { if (s == "download 1") cts.Cancel(); } };
        rig.Offer(Make.Offer(1, "A"));
        rig.Offer(Make.Offer(2, "B"));
        var outcome = await rig.Run(new InstallRequest { Packages = [P1, P2] }, cts.Token);
        Assert.All(outcome.Packages, p => Assert.Equal(PackageState.Cancelled, p.State));
        Assert.DoesNotContain(rig.Log, s => s.StartsWith("install"));
    }

    [Theory]
    [InlineData(true, false, long.MaxValue)]
    [InlineData(false, true, long.MaxValue)]
    [InlineData(false, false, 1024L)]
    public async Task Pending_restart_busy_installer_and_low_disk_block_the_session(bool restart, bool busy, long free)
    {
        var rig = new Rig { RestartPending = restart, Busy = busy, Free = free };
        rig.Offer(Make.Offer(1, "A"));
        var outcome = await rig.Run(P1);
        Assert.Equal(SessionEnd.Blocked, outcome.End);
        Assert.NotNull(outcome.Message);
        Assert.Empty(rig.Log);
    }

    [Theory]
    [InlineData(false, SessionEnd.ApprovalDeclined)]
    [InlineData(true, SessionEnd.Completed)]
    public async Task A_failed_safety_step_needs_an_explicit_decision(bool goOn, SessionEnd expected)
    {
        var rig = new Rig { Restore = new(false, "Off."), ContinueWithout = goOn };
        rig.Offer(Make.Offer(1, "A"));
        Assert.Equal(expected, (await rig.Run(new InstallRequest { Packages = [P1], CreateRestorePoint = true })).End);
        Assert.Equal(goOn, rig.Log.Contains("install 1"));
    }

    [Fact]
    public async Task Safety_steps_and_licenses_come_after_approval_and_before_download()
    {
        var rig = new Rig();
        rig.Offer(Make.Offer(1, "A"), "Terms");
        await rig.Run(new InstallRequest { Packages = [P1], CreateRestorePoint = true, BackUpCurrentDrivers = true });
        Assert.Equal(["approve", "restore point", "backup oem1.inf", "license 1", "download 1", "install 1"], rig.Log);
        Assert.Equal("Terms", rig.Asked!.Items[0].LicenseText);
    }

    [Fact]
    public async Task A_time_limit_is_a_failure_and_not_a_cancellation()
    {
        var rig = new Rig();
        rig.Offer(Make.Offer(1, "A"));
        rig.OnStep = step => { if (step.StartsWith("download", StringComparison.Ordinal)) throw new TaskCanceledException(); };
        var outcome = await rig.Run(P1);
        Assert.Equal((SessionEnd.Completed, PackageState.Failed), (outcome.End, outcome.Packages[0].State));
        Assert.Contains("too long", outcome.Packages[0].Message);
    }

    [Fact]
    public async Task A_reused_restore_point_is_mentioned_afterwards_and_never_asked_about()
    {
        var rig = new Rig { Restore = new(true, Note: "Windows reused the restore point.") };
        rig.Offer(Make.Offer(1, "A"));
        var outcome = await rig.Run(new InstallRequest { Packages = [Make.Id(1)], CreateRestorePoint = true });
        Assert.Equal((SessionEnd.Completed, "Windows reused the restore point."), (outcome.End, outcome.Message));
        Assert.DoesNotContain("continue?", rig.Log);
    }

    [Fact]
    public async Task Malformed_requests_are_refused()
    {
        var rig = new Rig();
        Assert.Equal(SessionEnd.Blocked, (await rig.Run()).End);
        Assert.Equal(SessionEnd.Blocked, (await rig.Run(P1, P1)).End);
        Assert.Equal(SessionEnd.Blocked, (await rig.Run(new PackageIdentity(Guid.Empty, 0))).End);
        Assert.Equal(SessionEnd.Blocked, (await rig.Run([.. Enumerable.Range(1, 65).Select(i => Make.Id(i))])).End);
        Assert.Empty(rig.Log);
    }

    [Fact]
    public void Verification_separates_reported_success_from_a_changed_driver()
    {
        var before = Make.Device("A");
        var catalog = Make.Catalog([before, Make.Device("B")], [Make.Offer(1, "A"), Make.Offer(2, "B"), Make.Offer(3, "A", driverClass: "Extension")]);
        var after = new[] { before with { DriverVersion = "2.0.0.0", InfName = "oem2.inf" }, Make.Device("B") };
        VerificationState State(PackageIdentity id, PackageState state, params DeviceRecord[] now) =>
            Assert.Single(InstallVerifier.Verify(new() { End = SessionEnd.Completed, Packages = [new(id, "t", state)] }, catalog, now)).State;

        Assert.Equal(VerificationState.DriverChanged, State(P1, PackageState.Succeeded, after));
        Assert.Equal(VerificationState.Unchanged, State(P2, PackageState.Succeeded, after));
        Assert.Equal(VerificationState.AwaitingRestart, State(P2, PackageState.RestartRequired, after));
        Assert.Equal(VerificationState.NotMeasurable, State(P3, PackageState.Succeeded, before));
        Assert.Equal(VerificationState.DeviceNotPresent, State(P1, PackageState.Succeeded));
        Assert.Equal(VerificationState.NotInstalled, State(P1, PackageState.Failed, after));
    }
}
