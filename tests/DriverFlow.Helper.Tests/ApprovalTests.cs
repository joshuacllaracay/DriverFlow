using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DriverFlow.Core.Devices;
using DriverFlow.Core.Installation;
using DriverFlow.Core.Offers;

namespace DriverFlow.Helper.Tests;

public class ApprovalTests
{
    private static ApprovalItem Item(int n, string title, string device, bool optional = false, string? license = null)
    {
        var offer = new DriverOffer { Identity = new(new Guid(n, 0, 0, new byte[8]), 1), Title = title, Source = "Windows Update", TargetIds = [$"TEST\\{n}"], DriverClass = "Net", BrowseOnly = optional, DriverDate = new(2024, 5, 6), MayRequireRestart = n == 1 };
        var record = new DeviceRecord { InstanceId = $"TEST\\{n}\\0", Name = device, HardwareIds = [$"TEST\\{n}"], ClassName = "Net" };
        return new(new OfferMatcher([record]).Match([offer], new HashSet<PackageIdentity>())[0], license);
    }

    private static ApprovalRequest Request => new(
        [Item(1, "Contoso - Net - 22.150.0.6", "Contoso Wi-Fi 7 Adapter"), Item(2, "Fabrikam - Media - 6.0.1", "Fabrikam Audio", optional: true, license: string.Concat(Enumerable.Repeat("Sample license terms used only by this test. ", 30)))],
        [new(new(new Guid(3, 0, 0, new byte[8]), 1), "Contoso - USB - 3.3", PackageState.Skipped, null, "No longer offered for this PC.")], true, true);

    [Fact]
    public void Every_license_must_be_accepted_before_approval()
    {
        var model = ApprovalModel.For(Request);
        var changes = 0;
        model.PropertyChanged += (_, e) => changes += e.PropertyName == nameof(ApprovalModel.CanApprove) ? 1 : 0;
        Assert.False(model.CanApprove);
        model.Lines.Single(l => l.HasLicense).IsAccepted = true;
        Assert.True(model.CanApprove);
        model.Lines.Single(l => l.HasLicense).IsAccepted = false;
        Assert.False(model.CanApprove);
        Assert.Equal(2, changes);
        Assert.Equal("Install 2 packages", model.ApproveText);
        Assert.Contains("restore point and a backup", model.Intro);
    }

    /// <summary>Shows the real window off screen. Set DRIVERFLOW_SNAPSHOTS to a folder to keep pictures.</summary>
    [Fact]
    public void The_window_starts_on_cancel_and_approves_only_when_allowed()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { Check(); }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "The window did not finish in time.");
        if (failure is not null) throw new InvalidOperationException(failure.ToString());
    }

#pragma warning disable WPF0001 // Windows' own Fluent theme for WPF is still marked experimental.
    private static void Check()
    {
        foreach (var theme in new[] { ThemeMode.Light, ThemeMode.Dark })
        {
            var model = ApprovalModel.For(Request);
            var window = new ApprovalWindow(model) { ThemeMode = theme, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000, ShowActivated = false, ShowInTaskbar = false };
            window.Show();
            Settle();
            var approve = (Button)window.FindName("Approve");
            var decline = (Button)window.FindName("Decline");
            Assert.True(decline is { IsDefault: true, IsCancel: true });
            Assert.False(approve.IsDefault);
            Assert.False(approve.IsEnabled);
            Assert.Same(decline, System.Windows.Input.FocusManager.GetFocusedElement(window));
            Save(window, theme.Value.ToLowerInvariant());
            model.Lines.Single(l => l.HasLicense).IsAccepted = true;
            Settle();
            Assert.True(approve.IsEnabled);
            Assert.InRange(window.ActualHeight, 200, 720);
            window.Close();
        }
    }
#pragma warning restore WPF0001

    private static void Settle()
    {
        for (var i = 0; i < 3; i++) Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    }

    private static void Save(Window window, string name)
    {
        if (Environment.GetEnvironmentVariable("DRIVERFLOW_SNAPSHOTS") is not { Length: > 0 } folder) return;
        var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        // Windows draws the backdrop behind the window, so a picture needs its own.
        var backing = new DrawingVisual();
        using (var context = backing.RenderOpen())
            context.DrawRectangle(name == "dark" ? new SolidColorBrush(Color.FromRgb(32, 32, 32)) : Brushes.WhiteSmoke, null, new Rect(0, 0, window.ActualWidth, window.ActualHeight));
        bitmap.Render(backing);
        bitmap.Render(window);
        var encoder = new PngBitmapEncoder { Frames = { BitmapFrame.Create(bitmap) } };
        Directory.CreateDirectory(folder);
        using var file = File.Create(Path.Combine(folder, $"helper-approval-{name}.png"));
        encoder.Save(file);
    }
}
