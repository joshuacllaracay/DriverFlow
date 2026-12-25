using DriverFlow.App.Services;
using DriverFlow.App.ViewModels;
using DriverFlow.Core.Installation;
using DriverFlow.Core.Offers;
using DriverFlow.Core.Scanning;
using DriverFlow.Tests.Fakes;

namespace DriverFlow.Tests.App;

/// <summary>From each button, through the confirmation, to the identities the helper is asked for.</summary>
public class WorkflowTests
{
    private static readonly PackageIdentity A = Make.Id(1), B = Make.Id(2), C = Make.Id(3), D = Make.Id(4), E = Make.Id(5);

    private sealed record Rig(FakePc Pc, AppSession Session, ResultsViewModel Results, ProgressViewModel Progress)
    {
        public ResultRow Row(PackageIdentity id) => Results.VisibleRows.Single(r => r.Offer?.Identity == id);
        public InstallRequest Request => Assert.Single(Pc.Requests);
    }

    // A and B recommended, C optional, D firmware, E ignored. Device A sorts apart so a search can hide C.
    private static async Task<Rig> Scanned(Action<FakePc>? setup = null)
    {
        var pc = new FakePc
        {
            Devices = [Make.Device("A"), Make.Device("B"), Make.Device("C"), Make.Device("D"), Make.Device("E"), Make.Device("X", problem: 43)],
            IgnoredPackages = [new(E, "E", DateTimeOffset.Now)],
        };
        pc.Search = pc.Search with { Offers = [Make.Offer(1, "A"), Make.Offer(2, "B"), Make.Offer(3, "C", optional: true), Make.Offer(4, "D", driverClass: "Firmware"), Make.Offer(5, "E")] };
        setup?.Invoke(pc);
        var session = new AppSession(pc, pc, pc, pc);
        var progress = new ProgressViewModel(pc, pc);
        var workflow = new UpdateWorkflow(session, pc, pc, pc, progress);
        progress.Retry = workflow.RetryAsync;
        var results = new ResultsViewModel(session, workflow, pc, pc);
        await session.LoadAsync();
        await session.ScanAsync(online: true);
        return new(pc, session, results, progress);
    }

    [Fact]
    public async Task Update_on_a_row_sends_that_row_only_while_others_are_ticked_and_hidden()
    {
        var rig = await Scanned();
        rig.Row(B).IsChecked = true;
        rig.Row(C).IsChecked = true;
        rig.Results.SearchText = "Device A";
        await rig.Results.UpdateRowCommand.ExecuteAsync(rig.Row(A));
        Assert.Equal([A], rig.Request.Packages);
    }

    [Fact]
    public async Task Update_selected_confirms_and_sends_ticked_rows_including_the_hidden_one()
    {
        var rig = await Scanned();
        rig.Row(B).IsChecked = true;
        rig.Row(C).IsChecked = true;
        rig.Results.SearchText = "Device B";
        Assert.Equal("Update selected (2)", rig.Results.UpdateSelectedText);
        Assert.Contains("1 hidden", rig.Results.SelectionSummary);
        await rig.Results.UpdateSelectedCommand.ExecuteAsync(null);
        Assert.Equal([B, C], Assert.Single(rig.Pc.Plans).Identities);
        Assert.Equal(1, rig.Pc.Plans[0].HiddenCount);
        Assert.Equal([B, C], rig.Request.Packages);
    }

    [Fact]
    public async Task Update_all_sends_recommended_only_until_optional_is_switched_on()
    {
        var rig = await Scanned();
        rig.Results.SearchText = "Device C";
        Assert.Equal("Update all (2)", rig.Results.UpdateAllText);
        await rig.Results.UpdateAllCommand.ExecuteAsync(null);
        Assert.Equal([A, B], rig.Request.Packages);
        Assert.Equal([E], rig.Request.Ignored);

        var second = await Scanned();
        second.Results.IncludeOptional = true;
        Assert.Equal("Update all (3)", second.Results.UpdateAllText);
    }

    [Fact]
    public async Task Buttons_are_off_with_nothing_to_send_and_left_out_rows_have_no_action()
    {
        var rig = await Scanned();
        Assert.False(rig.Results.UpdateSelectedCommand.CanExecute(null));
        rig.Results.Filter = ResultFilter.LeftOut;
        Assert.Equal(new[] { D, E }, rig.Results.VisibleRows.Select(r => r.Offer!.Identity).Order());
        Assert.All(rig.Results.VisibleRows, r => Assert.False(rig.Results.UpdateRowCommand.CanExecute(r)));
        Assert.All(rig.Results.VisibleRows, r => r.IsChecked = true);
        Assert.False(rig.Results.UpdateSelectedCommand.CanExecute(null));
    }

    [Fact]
    public async Task Select_all_ticks_visible_eligible_rows_only()
    {
        var rig = await Scanned();
        rig.Results.SearchText = "Device B";
        rig.Results.ToggleAllVisibleCommand.Execute(null);
        Assert.Equal([B], rig.Results.CheckedPackages);
        rig.Results.SearchText = "";
        Assert.Null(rig.Results.AllVisibleChecked);
        rig.Results.ToggleAllVisibleCommand.Execute(null);
        Assert.Equal([A, B, C], rig.Results.CheckedPackages.Order());
        rig.Results.ToggleAllVisibleCommand.Execute(null);
        Assert.Empty(rig.Results.CheckedPackages);
    }

    [Fact]
    public async Task Backing_out_of_the_confirmation_sends_nothing()
    {
        var rig = await Scanned(pc => pc.Decide = _ => null);
        await rig.Results.UpdateAllCommand.ExecuteAsync(null);
        Assert.Empty(rig.Pc.Requests);
    }

    [Fact]
    public async Task A_scan_only_copy_explains_itself_and_sends_nothing()
    {
        var rig = await Scanned(pc => pc.Availability = new(false, "Portable."));
        await rig.Results.UpdateAllCommand.ExecuteAsync(null);
        Assert.Empty(rig.Pc.Requests);
        Assert.Equal("Portable.", Assert.Single(rig.Pc.Messages).Message);
    }

    [Fact]
    public async Task A_changed_revision_on_rescan_clears_the_tick()
    {
        var rig = await Scanned();
        rig.Row(A).IsChecked = true;
        rig.Row(B).IsChecked = true;
        rig.Pc.Search = rig.Pc.Search with { Offers = [Make.Offer(1, "A", revision: 2), Make.Offer(2, "B")] };
        await rig.Session.ScanAsync(online: true);
        Assert.Equal([B], rig.Results.CheckedPackages);
        Assert.True(rig.Row(B).IsChecked);
    }

    [Fact]
    public async Task Ignoring_a_package_removes_it_and_restoring_brings_it_back()
    {
        var rig = await Scanned();
        rig.Row(A).IsChecked = true;
        await rig.Results.IgnoreCommand.ExecuteAsync(rig.Row(A));
        Assert.Equal("Update all (1)", rig.Results.UpdateAllText);
        Assert.Empty(rig.Results.CheckedPackages);
        rig.Results.Filter = ResultFilter.LeftOut;
        await rig.Results.RestoreCommand.ExecuteAsync(rig.Row(A));
        Assert.Equal("Update all (2)", rig.Results.UpdateAllText);
        Assert.Equal(1, rig.Pc.SearchCalls);
    }

    [Fact]
    public async Task Partial_success_is_verified_recorded_and_only_the_failure_is_retried()
    {
        var rig = await Scanned();
        rig.Pc.Install = (_, _) =>
        {
            rig.Pc.Devices[0] = rig.Pc.Devices[0] with { DriverVersion = "2.0.0.0", InfName = "oem9.inf" };
            return new() { End = SessionEnd.Completed, Packages = [new(A, "A", PackageState.Succeeded), new(B, "B", PackageState.Failed, unchecked((int)0x80240016), "Busy.")] };
        };
        await rig.Results.UpdateAllCommand.ExecuteAsync(null);
        Assert.Contains("Verified", rig.Progress.Items.Single(i => i.Identity == A).Note);
        Assert.Contains("0x80240016", rig.Progress.Items.Single(i => i.Identity == B).Note);
        Assert.Contains(rig.Pc.History, h => h.Title == "B" && h.Result == "Failed");
        Assert.DoesNotContain(rig.Results.VisibleRows, r => r.Offer?.Identity == A);

        await rig.Progress.RetryFailedCommand.ExecuteAsync(null);
        Assert.Equal([B], rig.Pc.Requests[1].Packages);
        Assert.Equal(2, rig.Pc.Plans.Count);
    }

    [Fact]
    public async Task Reported_success_without_a_changed_driver_is_not_called_verified()
    {
        var rig = await Scanned();
        await rig.Results.UpdateRowCommand.ExecuteAsync(rig.Row(A));
        Assert.Contains("previous driver", Assert.Single(rig.Progress.Items).Note);
    }

    [Fact]
    public async Task Restart_happens_only_after_a_second_confirmation()
    {
        var rig = await Scanned(pc => pc.Agree = false);
        rig.Pc.Install = (_, _) => new() { End = SessionEnd.Completed, Packages = [new(A, "A", PackageState.RestartRequired)] };
        await rig.Results.UpdateRowCommand.ExecuteAsync(rig.Row(A));
        Assert.True(rig.Progress.NeedsRestart);
        await rig.Progress.RestartNowCommand.ExecuteAsync(null);
        Assert.Equal(0, rig.Pc.Restarts);
        rig.Pc.Agree = true;
        await rig.Progress.RestartNowCommand.ExecuteAsync(null);
        Assert.Equal(1, rig.Pc.Restarts);
    }

    [Theory]
    [InlineData(SessionEnd.ElevationDeclined)]
    [InlineData(SessionEnd.HelperLost)]
    [InlineData(SessionEnd.Blocked)]
    public async Task A_session_that_ends_early_never_shows_success(SessionEnd end)
    {
        var rig = await Scanned();
        rig.Pc.Install = (_, _) => InstallOutcome.Ended(end, "Why.");
        await rig.Results.UpdateAllCommand.ExecuteAsync(null);
        Assert.DoesNotContain(rig.Progress.Items, i => i.State is PackageState.Succeeded or PackageState.RestartRequired);
        Assert.False(rig.Progress.IsRunning);
        Assert.False(rig.Session.IsBusy);
        Assert.Equal("Why.", rig.Progress.Message);
    }

    [Fact]
    public async Task An_unexpected_error_ends_the_session_as_unknown_instead_of_running_forever()
    {
        var rig = await Scanned();
        rig.Pc.Install = (_, _) => throw new InvalidOperationException();
        await rig.Results.UpdateRowCommand.ExecuteAsync(rig.Row(A));
        Assert.False(rig.Progress.IsRunning);
        Assert.False(rig.Session.IsBusy);
        Assert.Contains("unknown", Assert.Single(rig.Progress.Items).Note);
        Assert.Contains("0x", rig.Progress.Message);
    }

    [Theory]
    [InlineData(SearchStatus.Offline)]
    [InlineData(SearchStatus.AccessDenied)]
    [InlineData(SearchStatus.Failed)]
    public async Task Failed_searches_show_devices_and_a_reason_and_do_not_count_as_a_successful_scan(SearchStatus status)
    {
        var rig = await Scanned(pc => pc.Search = new() { Status = status, Source = "Windows Update", HResult = -1 });
        Assert.True(rig.Results.HasNotice);
        Assert.Equal(6, rig.Results.VisibleRows.Count);
        Assert.Null(rig.Session.LastSuccessfulScan);
    }

    // A network card with a newer catalog package, a storage controller with one, and a card that is current.
    private static Task<Rig> ScannedWithCatalog() => Scanned(pc =>
    {
        var disk = CatalogSamples.Card("5555") with { ClassName = "SCSIAdapter" };
        pc.Devices = [Make.Device("A"), CatalogSamples.Card(), disk, CatalogSamples.Card("8888") with { DriverDate = DateOnly.FromDateTime(DateTime.Now) }, Make.Device("Z") with { InfName = "usb.inf" }];
        pc.Compared = new()
        {
            Status = SearchStatus.Succeeded,
            Offers =
            [
                DriverFlow.Core.Catalog.CatalogRule.ToOffer(CatalogSamples.Package(1, "3.0.0.0", new(2026, 1, 1), ids: @"PCI\VEN_AAAA&DEV_1234"))!,
                DriverFlow.Core.Catalog.CatalogRule.ToOffer(CatalogSamples.Package(2, "3.0.0.0", new(2026, 1, 1), "Contoso SCSIAdapter Driver Update", ids: @"PCI\VEN_AAAA&DEV_5555"))!,
            ],
            Checks = new Dictionary<string, DriverFlow.Core.Catalog.CatalogCheck>
            {
                [CatalogSamples.Card().InstanceId] = new(DriverFlow.Core.Catalog.CatalogState.Newer, "3.0.0.0"),
                [disk.InstanceId] = new(DriverFlow.Core.Catalog.CatalogState.Newer, "3.0.0.0"),
                [CatalogSamples.Card("8888").InstanceId] = new(DriverFlow.Core.Catalog.CatalogState.NoNewer),
            },
        };
    });

    [Fact]
    public async Task Catalog_updates_show_their_version_and_are_sent_only_when_chosen()
    {
        var rig = await ScannedWithCatalog();
        var id = PackageIdentity.ForCatalog(CatalogSamples.Id(1));
        var row = rig.Row(id);
        Assert.Equal(("Card 1234", "2.0.0.0", "3.0.0.0", "Newer version"), (row.Name, row.CurrentVersion, row.OfferedVersion, row.Status));
        Assert.Equal("Updates (2)", rig.Results.UpdatesLabel);
        rig.Results.IncludeOptional = true;
        Assert.Equal("Update all (2)", rig.Results.UpdateAllText);
        rig.Results.IncludeOptional = false;
        Assert.Equal("Update all (1)", rig.Results.UpdateAllText);
        await rig.Results.UpdateAllCommand.ExecuteAsync(null);
        Assert.Equal([A], rig.Request.Packages);
        rig.Pc.Requests.Clear();
        await rig.Results.UpdateRowCommand.ExecuteAsync(row);
        Assert.Equal([id], rig.Request.Packages);
        Assert.Null(rig.Request.Validate());
    }

    [Fact]
    public async Task Sizes_are_shown_sorted_and_added_up()
    {
        var rig = await Scanned(pc => pc.Search = pc.Search with
        {
            Offers = [Make.Offer(1, "A") with { MaxDownloadBytes = 5_000_000 }, Make.Offer(2, "B") with { MaxDownloadBytes = 2048 }, Make.Offer(3, "C", optional: true)],
        });
        string[] Order(ResultSort sort) { rig.Results.Sort = sort; return [.. rig.Results.VisibleRows.Select(r => r.Name)]; }
        Assert.Equal(["Device B", "Device A", "Device C"], Order(ResultSort.SmallestDownload));
        Assert.Equal(["Device A", "Device B", "Device C"], Order(ResultSort.LargestDownload));
        Assert.Equal((Describe.Size(rig.Row(A).Offer!.Offer), "Up to 2 KB", "Size not given"), (rig.Row(A).SizeText, rig.Row(B).SizeText, rig.Row(C).SizeText));
        rig.Row(B).IsChecked = true;
        Assert.EndsWith("Download: up to 2 KB", rig.Results.SelectionSummary);
        rig.Row(C).IsChecked = true;
        Assert.EndsWith("Download: at least 2 KB", rig.Results.SelectionSummary);
        Assert.Contains("Download: up to", rig.Results.UpdateAllHint);
    }

    [Fact]
    public async Task The_summary_names_every_package_with_its_reason_and_puts_problems_first()
    {
        var rig = await Scanned();
        rig.Pc.Install = (r, _) =>
        {
            rig.Pc.Devices[1] = rig.Pc.Devices[1] with { DriverVersion = "2.0.0.0" };
            return new()
            {
                End = SessionEnd.Completed,
                Packages = [new(B, "b", PackageState.RestartRequired), new(A, "a", PackageState.Failed, unchecked((int)0x80240022), "The server could not be reached."), new(C, "c", PackageState.Skipped, null, "Windows kept the current driver.")],
            };
        };
        foreach (var id in new[] { A, B, C }) rig.Row(id).IsChecked = true;
        await rig.Results.UpdateSelectedCommand.ExecuteAsync(null);
        var summary = Assert.Single(rig.Pc.Summaries);
        Assert.Equal(("1 of 3 updates were installed", true, true), (summary.Heading, summary.CanRetry, summary.NeedsRestart));
        Assert.Equal([("Device A", "Failed"), ("Device B", "Installed, restart to finish"), ("Device C", "Not needed")], summary.Lines.Select(l => (l.Device, l.Result)));
        Assert.Equal("The server could not be reached. Code 0x80240022. The current driver stays in use.", summary.Lines[0].Detail);
        Assert.Equal("Version 1.0.0.0 was replaced by 2.0.0.0.", summary.Lines[1].Detail);
        Assert.Equal("Windows kept the current driver.", summary.Lines[2].Detail);
        Assert.False(rig.Session.IsBusy);
    }

    [Fact]
    public async Task Try_again_in_the_summary_confirms_and_sends_only_the_failed_ones()
    {
        var rig = await Scanned();
        rig.Pc.Install = (r, _) => new() { End = SessionEnd.Completed, Packages = [.. r.Packages.Select(p => new PackageOutcome(p, "t", p == A && rig.Pc.Requests.Count == 1 ? PackageState.Failed : PackageState.Succeeded))] };
        rig.Pc.AfterSummary = s => s.CanRetry ? SummaryAction.Retry : SummaryAction.Close;
        await rig.Results.UpdateAllCommand.ExecuteAsync(null);
        Assert.Equal([2, 1], rig.Pc.Requests.Select(r => r.Packages.Count));
        Assert.Equal([A], rig.Pc.Requests[1].Packages);
        Assert.Equal(["1 of 2 updates were installed", "The update was installed"], rig.Pc.Summaries.Select(s => s.Heading));
        Assert.Equal(2, rig.Pc.Plans.Count);
    }

    [Fact]
    public async Task Restart_in_the_summary_still_asks_first_and_saying_no_shows_no_summary()
    {
        var rig = await Scanned();
        rig.Pc.Install = (r, _) => new() { End = SessionEnd.Completed, Packages = [new(r.Packages[0], "t", PackageState.RestartRequired)] };
        rig.Pc.AfterSummary = _ => SummaryAction.Restart;
        rig.Pc.Agree = false;
        await rig.Results.UpdateRowCommand.ExecuteAsync(rig.Row(A));
        Assert.Equal((0, 1), (rig.Pc.Restarts, rig.Pc.Messages.Count));
        rig.Pc.Summaries.Clear();
        foreach (var end in new[] { SessionEnd.ElevationDeclined, SessionEnd.ApprovalDeclined })
        {
            rig.Pc.Install = (_, _) => InstallOutcome.Ended(end);
            await rig.Results.UpdateRowCommand.ExecuteAsync(rig.Row(B));
        }

        Assert.Empty(rig.Pc.Summaries);
        rig.Pc.AfterSummary = _ => SummaryAction.Close;
        rig.Pc.Install = (_, _) => InstallOutcome.Ended(SessionEnd.Blocked, "Windows needs a restart first.");
        await rig.Results.UpdateRowCommand.ExecuteAsync(rig.Row(B));
        Assert.Equal(("No update was installed", "Windows needs a restart first.", true), (rig.Pc.Summaries[0].Heading, rig.Pc.Summaries[0].Message, rig.Pc.Summaries[0].CanRetry));
    }

    [Fact]
    public async Task Downloads_show_percent_size_and_position()
    {
        var rig = await Scanned(pc => pc.Search = pc.Search with
        {
            Offers = [Make.Offer(1, "A") with { MaxDownloadBytes = 20 << 20 }, Make.Offer(2, "B") with { MaxDownloadBytes = 10 << 20 }],
        });
        var progress = rig.Progress;
        progress.Begin([.. rig.Session.Snapshot!.Offers.Where(o => o.IsSelectable)], new CancellationTokenSource());
        progress.Stage(InstallStage.Downloading);
        progress.Package(new(A, PackageState.Downloading));
        var first = progress.Items.Single(i => i.Identity == A);
        Assert.Equal("Starting the download", first.StateText);
        Assert.Equal("Downloading 1 of 2", progress.Headline);
        progress.Package(PackageProgress.Of(A, PackageState.Downloading, new(25, 5 << 20, 20 << 20)));
        Assert.Equal(("Downloading, 25% (5.0 of 20.0 MB)", 25, false), (first.StateText, first.BarValue, first.IsIndeterminate));
        Assert.Equal("Together: 5.0 of 30.0 MB", progress.TotalText);
        progress.Package(new(A, PackageState.Downloaded));
        Assert.Equal("Downloaded 20 MB, waiting to install", first.StateText);
        progress.Package(PackageProgress.Of(B, PackageState.Downloading, new(50, 5 << 20, 10 << 20)));
        Assert.Equal(("Downloading 2 of 2", "Together: 25.0 of 30.0 MB"), (progress.Headline, progress.TotalText));
        progress.Stage(InstallStage.Installing);
        progress.Package(new(A, PackageState.Installing));
        Assert.Equal(("Installing 1 of 2", null, "Installing"), (progress.Headline, progress.TotalText, first.StateText));
    }

    [Theory]
    [InlineData(1L, "1 KB")]
    [InlineData(500_000L, "488 KB")]
    [InlineData(30_000_000L, "29 MB")]
    public void Sizes_use_a_fitting_unit(long bytes, string text) => Assert.Equal(text, Describe.Bytes(bytes));

    [Fact]
    public async Task Up_to_date_lists_compared_and_built_in_drivers_and_nothing_uncertain()
    {
        var rig = await ScannedWithCatalog();
        rig.Results.ChooseFilterCommand.Execute(ResultFilter.UpToDate);
        Assert.Equal([("Card 8888", "Up to date"), ("Device Z", "Windows driver")], rig.Results.VisibleRows.Select(r => (r.Name, r.Status)));
        Assert.Equal("Up to date (2)", rig.Results.UpToDateLabel);
        rig.Results.ChooseFilterCommand.Execute(ResultFilter.LeftOut);
        var disk = rig.Results.VisibleRows.Single(r => r.Name == "Card 5555");
        Assert.Equal(("Storage driver", false), (disk.Status, disk.IsSelectable));
    }

    [Fact]
    public async Task The_catalog_can_be_switched_off_and_is_not_used_for_a_device_check()
    {
        var rig = await ScannedWithCatalog();
        Assert.Equal(1, rig.Pc.CatalogCalls);
        await rig.Session.ScanAsync(online: false);
        await rig.Session.SaveSettingsAsync(rig.Session.Settings with { SearchCatalog = false });
        await rig.Session.ScanAsync(online: true);
        Assert.Equal(1, rig.Pc.CatalogCalls);
        Assert.False(rig.Results.HasNotice);
    }

    [Fact]
    public async Task An_incomplete_comparison_is_said_openly()
    {
        var rig = await Scanned(pc => pc.Compared = new() { Status = SearchStatus.Partial, Problem = "1 of 2 drivers could not be compared." });
        Assert.Equal((true, "1 of 2 drivers could not be compared."), (rig.Results.HasNotice, rig.Results.NoticeMessage));
        var managed = await Scanned(pc => pc.BlockedReason = "Managed.");
        Assert.Equal("Managed.", managed.Results.NoticeMessage);
    }

    // Device O runs an old NVIDIA driver and Windows Update offers nothing for it.
    private static Task<Rig> ScannedWithOldDriver(string provider = "NVIDIA", int daysOld = 800) => Scanned(pc =>
        pc.Devices = [Make.Device("A"), Make.Device("O") with { DriverProvider = provider, InfName = "oem7.inf", DriverDate = DateOnly.FromDateTime(DateTime.Now.AddDays(-daysOld)) }]);

    [Fact]
    public async Task An_older_driver_opens_its_makers_page_and_is_never_an_update()
    {
        var rig = await ScannedWithOldDriver();
        Assert.Equal("Older drivers (1)", rig.Results.OlderLabel);
        Assert.Equal("Update all (1)", rig.Results.UpdateAllText);
        rig.Results.ChooseFilterCommand.Execute(ResultFilter.OlderDrivers);
        var row = Assert.Single(rig.Results.VisibleRows);
        Assert.Equal((true, false, "2 years old"), (row.CanVisitMaker, row.IsSelectable, row.Status));
        Assert.False(rig.Results.UpdateRowCommand.CanExecute(row));
        rig.Results.OpenSupportCommand.Execute(row);
        Assert.Equal("www.nvidia.com", Assert.Single(rig.Pc.Opened).Host);
        await rig.Results.UpdateAllCommand.ExecuteAsync(null);
        Assert.Equal([A], rig.Request.Packages);
    }

    [Fact]
    public async Task An_unknown_maker_falls_back_to_the_pc_maker()
    {
        var rig = await ScannedWithOldDriver("Contoso");
        rig.Results.ChooseFilterCommand.Execute(ResultFilter.OlderDrivers);
        Assert.False(rig.Results.VisibleRows[0].CanVisitMaker);
        Assert.Contains(rig.Results.VisibleRows[0].Details, d => d.Value.Contains("no link for this maker"));
        rig.Results.PcMaker = DriverFlow.Core.SystemInfo.OemSupport.Find("Acer");
        var row = Assert.Single(rig.Results.VisibleRows);
        Assert.Equal(("Open Acer support", false), (row.SupportText, row.HasPcSupport));
    }

    [Fact]
    public async Task A_known_maker_and_the_pc_maker_are_both_offered()
    {
        var rig = await ScannedWithOldDriver();
        rig.Results.PcMaker = DriverFlow.Core.SystemInfo.OemSupport.Find("Acer");
        rig.Results.ChooseFilterCommand.Execute(ResultFilter.OlderDrivers);
        var row = Assert.Single(rig.Results.VisibleRows);
        Assert.Equal(("Open NVIDIA support", "Open Acer support"), (row.SupportText, row.PcSupportText));
        rig.Results.OpenPcSupportCommand.Execute(row);
        Assert.Equal("www.acer.com", Assert.Single(rig.Pc.Opened).Host);
    }

    [Fact]
    public async Task Chipset_parts_show_as_one_row_that_leads_to_the_pc_maker()
    {
        var rig = await Scanned(pc => pc.Devices = [.. new[] { "P", "Q" }.Select((k, i) => Make.Device(k, classGuid: new Guid("4d36e97d-e325-11ce-bfc1-08002be10318"), className: "System")
            with { DriverProvider = "Intel Corporation", InfName = $"oem{i + 5}.inf", DriverVersion = $"{i}.0" })]);
        rig.Results.PcMaker = DriverFlow.Core.SystemInfo.OemSupport.Find("Acer");
        rig.Results.ChooseFilterCommand.Execute(ResultFilter.OlderDrivers);
        var row = Assert.Single(rig.Results.VisibleRows);
        Assert.Equal(("Chipset and system parts", "Open Acer support", false, false), (row.Name, row.SupportText, row.HasPcSupport, row.HasHardwareId));
        Assert.Contains(row.Details, d => d.Label == "Parts" && d.Value.Contains("Device P") && d.Value.Contains("Device Q"));
    }

    [Fact]
    public async Task Recent_drivers_are_not_listed_as_older()
    {
        var rig = await ScannedWithOldDriver(daysOld: 200);
        Assert.Equal("Older drivers (0)", rig.Results.OlderLabel);
        rig.Results.ChooseFilterCommand.Execute(ResultFilter.OlderDrivers);
        Assert.Equal((true, "No older drivers"), (rig.Results.IsEmpty, rig.Results.EmptyTitle));
    }

    [Fact]
    public async Task Problem_devices_without_a_package_offer_help_and_their_hardware_id()
    {
        var rig = await Scanned();
        rig.Results.Filter = ResultFilter.Attention;
        var row = Assert.Single(rig.Results.VisibleRows);
        rig.Results.CopyHardwareIdCommand.Execute(row);
        Assert.Equal(@"TEST\VEN_X", rig.Pc.Clipboard);
        Assert.Contains(row.Details, d => d.Label == "What you can do");
    }

    [Fact]
    public async Task History_never_contains_hardware_or_instance_ids()
    {
        var rig = await Scanned();
        await rig.Results.UpdateAllCommand.ExecuteAsync(null);
        Assert.NotEmpty(rig.Pc.History);
        Assert.DoesNotContain(rig.Pc.History, h => (h.Title + h.Result + h.Detail).Contains(@"TEST\"));
    }
}
