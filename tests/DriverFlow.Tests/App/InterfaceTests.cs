using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DriverFlow.App;
using DriverFlow.App.Services;
using DriverFlow.App.Views;
using DriverFlow.Core.Devices;
using DriverFlow.Core.Installation;
using DriverFlow.Core.Offers;
using DriverFlow.Core.Scanning;
using DriverFlow.Core.Selection;
using DriverFlow.Core.Storage;
using DriverFlow.Tests.Fakes;
using DriverFlow.Windows.Devices;
using DriverFlow.Windows.Helper;
using DriverFlow.Windows.WindowsUpdate;

namespace DriverFlow.Tests.App;

/// <summary>
/// Opens the real window off screen with stand-in services and visits every page. Set
/// DRIVERFLOW_SNAPSHOTS to a folder to keep pictures.
/// </summary>
public class InterfaceTests
{
    private static FakePc SamplePc()
    {
        DeviceRecord Named(string key, string name, string cls, int problem = 0, Guid? guid = null, string maker = "Contoso") =>
            Make.Device(key, problem, guid ?? new Guid(key.GetHashCode(), 1, 1, new byte[8]), cls) with { Name = name, Manufacturer = maker };
        var pc = new FakePc
        {
            Devices =
            [
                Named("W", "Contoso Wi-Fi 7 Adapter", "Net"), Named("G", "Fabrikam Graphics 9000 Laptop GPU with a long product name", "Display", maker: "Fabrikam"),
                Named("S", "Contoso High Definition Audio", "Media"), Named("U", "Unknown USB device", "USB", problem: 28), Named("F", "System firmware", "Firmware"),
                Named("C", "Integrated camera", "Camera", problem: 43, maker: "Realtek"), Named("T", "Precision touchpad", "HIDClass", problem: 22),
                Named("V", "NVIDIA GeForce RTX Laptop GPU", "Display", guid: Make.DisplayClass, maker: "NVIDIA") with { DriverProvider = "NVIDIA", InfName = "oem31.inf", DriverVersion = "32.0.15.8180" },
                Named("L", "Killer E3100G 2.5 Gigabit Ethernet Controller", "Net", guid: Make.NetClass, maker: "Killer") with { DriverProvider = "Killer", InfName = "oem32.inf", DriverVersion = "10.75.324.2025" },
                Named("M", "Killer second port", "Net", guid: Make.NetClass, maker: "Killer") with { DriverProvider = "Killer", InfName = "oem32.inf", DriverVersion = "10.75.324.2025" },
                Named("I", "Intel(R) Serial IO UART Host Controller", "System", guid: new("4d36e97d-e325-11ce-bfc1-08002be10318"), maker: "Intel") with { DriverProvider = "Intel Corporation", InfName = "oem33.inf", DriverVersion = "5.123.1.1030" },
                Named("J", "Thunderbolt(TM) Controller", "System", guid: new("4d36e97d-e325-11ce-bfc1-08002be10318"), maker: "Intel") with { DriverProvider = "Intel Corporation", InfName = "oem34.inf", DriverVersion = "1.41.1420.0" },
                CatalogSamples.Card("1111") with { Name = "Realtek Audio", ClassName = "MEDIA", DriverProvider = "Realtek Semiconductor Corp.", DriverVersion = "6.0.10001.1" },
                CatalogSamples.Card("2222") with { Name = "Killer(R) Wi-Fi 6 AX1650i 160MHz Wireless Network Adapter", DriverVersion = "24.0.2.1" },
                CatalogSamples.Card("3333") with { Name = "Intel RST VMD Controller 467F", ClassName = "SCSIAdapter", DriverVersion = "20.2.7.1026" },
                .. Enumerable.Range(1, 40).Select(i => Named($"N{i}", $"System device {i}", "System") with { InfName = "machine.inf", DriverProvider = "Microsoft" }),
            ],
            Compared = Catalog(),
            LastScan = new DateTimeOffset(2026, 1, 5, 9, 30, 0, TimeSpan.Zero),
            History = [new(new DateTimeOffset(2026, 1, 5, 9, 30, 0, TimeSpan.Zero), HistoryKind.Install, "Contoso - Net - 22.1", "Windows reports success", "Verified: the device now uses version 22.1.")],
        };
        pc.Search = pc.Search with
        {
            Offers =
            [
                Make.Offer(1, "W", title: "Contoso - Net - 22.150.0.6") with { MaxDownloadBytes = 18_000_000, MayRequireRestart = true },
                Make.Offer(2, "G", title: "Fabrikam - Display - 31.0.101", driverClass: "Display") with { MaxDownloadBytes = 640_000_000 },
                Make.Offer(3, "S", optional: true, title: "Contoso - Media - 6.0.1", driverClass: "Media") with { MaxDownloadBytes = 2_100_000 },
                Make.Offer(4, "F", driverClass: "Firmware", title: "Contoso - Firmware - 1.12"),
                Make.Offer(5, "U", title: "Contoso - USB - 3.3", driverClass: "USB") with { RequiresLicense = true, MaxDownloadBytes = 340_000 },
            ],
        };
        return pc;
    }

    private static DriverFlow.Core.Catalog.CatalogResult Catalog()
    {
        DriverOffer Offer(int n, string key, string title, string version) => DriverFlow.Core.Catalog.CatalogRule.ToOffer(
            CatalogSamples.Package(n, version, new(2026, 11, 10), title, ids: $@"PCI\VEN_AAAA&DEV_{key}") with { Size = n * 6_400_000 })!;
        return new()
        {
            Status = SearchStatus.Succeeded,
            Offers = [Offer(2, "1111", "Realtek Semiconductor Corp. MEDIA Driver Update", "6.0.10069.1"), Offer(4, "2222", "Intel net Driver Update", "24.40.0.4"), Offer(3, "3333", "Intel Corporation SCSIAdapter Driver Update", "20.2.13.1038")],
        };
    }

    private static void OnStaThread(Func<Task> test)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            var dispatcher = Dispatcher.CurrentDispatcher;
            dispatcher.UnhandledException += (_, e) => { failure ??= e.Exception; e.Handled = true; dispatcher.InvokeShutdown(); };
            dispatcher.BeginInvoke(async () =>
            {
                try { await test(); }
                catch (Exception ex) { failure ??= ex; }
                finally { dispatcher.InvokeShutdown(); }
            });
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(60)), "The window did not finish in time.");
        if (failure is not null) throw new InvalidOperationException(failure.ToString());
    }

    private static async Task Settle()
    {
        for (var i = 0; i < 3; i++)
        {
            await Task.Delay(40);
            await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        }
    }

    private static void Save(FrameworkElement element, string name, double scale)
    {
        if (Environment.GetEnvironmentVariable("DRIVERFLOW_SNAPSHOTS") is not { Length: > 0 } folder) return;
        var bitmap = new RenderTargetBitmap((int)(element.ActualWidth * scale), (int)(element.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        var backing = new DrawingVisual();
        using (var context = backing.RenderOpen())
            context.DrawRectangle((Brush)Application.Current.FindResource("ApplicationBackgroundBrush"), null, new Rect(0, 0, element.ActualWidth, element.ActualHeight));
        bitmap.Render(backing);
        bitmap.Render(element);
        var encoder = new PngBitmapEncoder { Frames = { BitmapFrame.Create(bitmap) } };
        Directory.CreateDirectory(folder);
        using var file = File.Create(Path.Combine(folder, name + ".png"));
        encoder.Save(file);
    }

    private static IEnumerable<T> Find<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var inner in Find<T>(child)) yield return inner;
        }
    }

    // WPF allows one Application per process, so every step shares this one window.
    [Fact]
    public void Every_page_opens_in_both_themes_and_at_common_scales() => OnStaThread(async () =>
    {
        var app = new global::DriverFlow.App.App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.InitializeComponent();
        var pc = SamplePc();
        var root = new CompositionRoot(pc.Services);
        var window = root.Window;
        (window.WindowStartupLocation, window.Left, window.Top, window.ShowActivated, window.ShowInTaskbar) = (WindowStartupLocation.Manual, -20000, -20000, false, false);
        await root.StartAsync(scanRequested: false);
        await Settle();
        var content = (FrameworkElement)window.Content;
        await root.Session.SaveSettingsAsync(root.Session.Settings with { Theme = AppTheme.Light });
        await Settle();
        Assert.Equal(0, pc.SearchCalls);
        Save(content, "dashboard-start-light", 1);

        await root.Session.ScanAsync(online: true);
        foreach (var theme in new[] { AppTheme.Light, AppTheme.Dark })
        {
            await root.Session.SaveSettingsAsync(root.Session.Settings with { Theme = theme });
            foreach (var page in Enum.GetValues<AppPage>())
            {
                window.Go(page);
                await Settle();
                Assert.NotEmpty(Find<Page>(content));
                Save(content, $"{page}-{theme}".ToLowerInvariant(), 1);
            }
        }

        window.Go(AppPage.Results);
        root.Results.VisibleRows[0].IsExpanded = true;
        root.Results.VisibleRows[1].IsChecked = true;
        await Settle();
        Save(content, "results-details-dark", 1);

        root.Results.VisibleRows[0].IsExpanded = false;
        root.Results.Sort = global::DriverFlow.App.ViewModels.ResultSort.SmallestDownload;
        root.Results.VisibleRows[0].IsChecked = true;
        await root.Session.SaveSettingsAsync(root.Session.Settings with { Theme = AppTheme.Light });
        await Settle();
        Save(content, "results-updates-light", 1);
        root.Results.VisibleRows[0].IsChecked = false;
        root.Results.Sort = global::DriverFlow.App.ViewModels.ResultSort.Name;
        root.Results.ChooseFilterCommand.Execute(global::DriverFlow.App.ViewModels.ResultFilter.UpToDate);
        await Settle();
        Save(content, "results-uptodate-light", 1);
        await root.Session.SaveSettingsAsync(root.Session.Settings with { Theme = AppTheme.Dark });

        root.Results.PcMaker = DriverFlow.Core.SystemInfo.OemSupport.Find("Acer");
        root.Results.ShowOlderDrivers();
        root.Results.VisibleRows[0].IsExpanded = true;
        root.Results.VisibleRows[2].IsExpanded = true;
        await Settle();
        Save(content, "results-older-dark", 1);
        await root.Session.SaveSettingsAsync(root.Session.Settings with { Theme = AppTheme.Light });
        await Settle();
        Save(content, "results-older-light", 1);
        Assert.Equal(3, Find<Wpf.Ui.Controls.Button>(content).Count(b => b.IsVisible && Equals(b.Content, "Website")));

        root.Results.Filter = global::DriverFlow.App.ViewModels.ResultFilter.AllDevices;
        await Settle();
        var realized = Find<ListBoxItem>(content).Count();
        Assert.InRange(realized, 1, 30);
        Assert.True(root.Results.VisibleRows.Count > realized, "The list is not virtualized.");

        // Every reachable control needs a name for screen readers.
        foreach (var control in Find<Control>(content).Where(c => c is Button or CheckBox or ComboBox or TextBox && c.IsVisible && c.Focusable))
        {
            var peer = System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(control);
            if (control.TemplatedParent is null) Assert.False(string.IsNullOrWhiteSpace(peer?.GetName()), $"{control.GetType().Name} on Results has no accessible name.");
        }

        root.Results.Filter = global::DriverFlow.App.ViewModels.ResultFilter.Updates;
        root.Progress.Begin([.. root.Session.Snapshot!.Offers.Where(o => o.IsSelectable)], new CancellationTokenSource());
        window.Go(AppPage.Progress);
        root.Progress.Stage(InstallStage.Downloading);
        root.Progress.Package(new(Make.Id(1), PackageState.Downloaded));
        root.Progress.Package(PackageProgress.Of(Make.Id(2), PackageState.Downloading, new(45, 288_000_000, 640_000_000)));
        await Settle();
        Save(content, "progress-downloading-dark", 1);
        root.Progress.Stage(InstallStage.Installing);
        root.Progress.Package(new(Make.Id(1), PackageState.Installing, 40));
        root.Progress.Package(new(Make.Id(2), PackageState.Failed, null, unchecked((int)0x80240016), "Another installation is running, or Windows needs a restart first."));
        window.Go(AppPage.Progress);
        await Settle();
        Save(content, "progress-running-dark", 1);

        await root.Session.SaveSettingsAsync(root.Session.Settings with { Theme = AppTheme.Light });
        var plan = SelectionPlanner.Plan(root.Session.Snapshot!.Offers, SelectionRequest.ForSelected(Make.Set(Make.Id(1), Make.Id(3), PackageIdentity.ForCatalog(CatalogSamples.Id(2))), Make.Set(Make.Id(1))));
        var dialog = window.CreateDialogs().ConfirmPlanAsync(plan, new(true, true));
        await Settle();
        await Task.Delay(300);
        Save(content, "confirm-light", 1);
        Assert.Single(Find<PlanView>(content));
        Find<Wpf.Ui.Controls.ContentDialog>(content).Single().Hide(Wpf.Ui.Controls.ContentDialogResult.None);
        Assert.Null(await dialog);

        var offers = root.Session.Snapshot!.Offers.Where(o => o.IsSelectable).Take(4).ToList();
        var report = UpdateSummary.From(new()
        {
            End = SessionEnd.Completed,
            Packages =
            [
                new(offers[0].Identity, "", PackageState.Succeeded), new(offers[1].Identity, "", PackageState.RestartRequired),
                new(offers[2].Identity, "", PackageState.Failed, null, "Microsoft's download server could not be reached, also after several tries. Check your internet connection, then try again."),
                new(offers[3].Identity, "", PackageState.Skipped, null, "Windows kept the current driver because it ranks higher for this device."),
            ],
        }, [new(offers[0].Identity, VerificationState.DriverChanged, "24.0.2.1", "24.40.0.4"), new(offers[1].Identity, VerificationState.DriverChanged, "5.1.36.5", "5.1.36.15")], offers);
        var ending = window.CreateDialogs().ShowSummaryAsync(report);
        await Settle();
        await Task.Delay(300);
        Save(content, "summary-light", 1);
        Assert.Single(Find<SummaryView>(content));
        Assert.Equal(["Try again", "Restart now", "Restart later"], Find<Button>(content).Where(b => b.IsVisible && b.Content is "Try again" or "Restart now" or "Restart later").Select(b => (string)b.Content));
        Find<Wpf.Ui.Controls.ContentDialog>(content).Single().Hide(Wpf.Ui.Controls.ContentDialogResult.None);
        Assert.Equal(SummaryAction.Close, await ending);

        // 150% on a 1280 x 800 logical desktop leaves this much room.
        window.Go(AppPage.Results);
        foreach (var (scale, width, height) in new[] { (1.25, 900.0, 620.0), (1.5, 720.0, 500.0) })
        {
            (window.Width, window.Height) = (width, height);
            await Settle();
            Save(content, $"results-{scale * 100:F0}", scale);
            var update = Find<Wpf.Ui.Controls.Button>(content).Last(b => b.IsVisible && Equals(b.Content, root.Results.UpdateAllText));
            var corner = update.TransformToAncestor(content).Transform(new Point(update.ActualWidth, update.ActualHeight));
            Assert.True(corner.X <= content.ActualWidth && corner.Y <= content.ActualHeight, $"Update all is cut off at {scale:P0}.");

            // The row buttons must stay whole and inside the list too.
            var list = Find<ListBox>(content).Single(l => l.IsVisible);
            var actions = Find<Wpf.Ui.Controls.Button>(list).Where(b => b.IsVisible && b.Content is "Update" or "Install").ToList();
            Assert.NotEmpty(actions);
            foreach (var action in actions)
            {
                var right = action.TransformToAncestor(list).Transform(new Point(action.ActualWidth, 0)).X;
                Assert.True(right <= list.ActualWidth && action.ActualWidth >= 80, $"A row button is cut off at {scale:P0}.");
            }

            foreach (var box in Find<CheckBox>(list).Where(c => c.IsVisible))
                Assert.True(LayoutInformation.GetLayoutClip(box) is null, "A check box is clipped.");
        }

        window.Close();
    });

    [Fact]
    public void The_shipped_wiring_uses_real_services_only()
    {
        var services = AppServices.ForThisPc();
        Assert.IsType<SetupApiDeviceInventory>(services.Inventory);
        Assert.IsType<WindowsUpdateOfferSource>(services.Source);
        Assert.IsType<HelperClient>(services.Worker);
        object[] all = [services.Inventory, services.Source, services.Store, services.Worker, services.Packages, services.Backups, services.SystemSummary, services.Scheduler, services.Shell];
        Assert.All(all, s => Assert.StartsWith("DriverFlow.Windows", s.GetType().Assembly.GetName().Name));
        Assert.False(services.Worker.Availability.IsAvailable, "A development build must never be able to start the elevated helper.");
    }
}
