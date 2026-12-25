using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DriverFlow.App.Services;
using DriverFlow.Core.Devices;
using DriverFlow.Core.Offers;
using DriverFlow.Core.Scanning;
using DriverFlow.Core.Selection;

namespace DriverFlow.App.ViewModels;

public sealed partial class DashboardViewModel : ObservableObject
{
    private readonly AppSession _session;
    private readonly INavigator _navigator;
    private readonly Action _showOlder;

    public DashboardViewModel(AppSession session, INavigator navigator, Action showOlder)
    {
        (_session, _navigator, _showOlder) = (session, navigator, showOlder);
        session.PropertyChanged += (_, _) => Refresh();
        Refresh();
    }

    [ObservableProperty] public partial bool IsScanning { get; private set; }
    [ObservableProperty] public partial string Headline { get; private set; } = "";
    [ObservableProperty] public partial string Message { get; private set; } = "";
    [ObservableProperty] public partial string LastScan { get; private set; } = "";
    [ObservableProperty] public partial bool HasResults { get; private set; }
    [ObservableProperty] public partial string UpToDateCount { get; private set; } = "";
    [ObservableProperty] public partial string DeviceNote { get; private set; } = "";
    [ObservableProperty] public partial string AttentionCount { get; private set; } = "";
    [ObservableProperty] public partial string OlderCount { get; private set; } = "";
    [ObservableProperty] public partial bool HasOlder { get; private set; }
    [ObservableProperty] public partial string UpdateCount { get; private set; } = "";
    [ObservableProperty] public partial string UpdateNote { get; private set; } = "";
    [ObservableProperty] public partial string? NoticeTitle { get; private set; }
    [ObservableProperty] public partial string? NoticeMessage { get; private set; }
    [ObservableProperty] public partial bool HasNotice { get; private set; }

    private void Refresh()
    {
        var scan = _session.Snapshot;
        IsScanning = _session.IsScanning;
        LastScan = _session.LastSuccessfulScan is { } when
            ? $"Last successful scan: {when.LocalDateTime.ToString("f", CultureInfo.CurrentCulture)}, from Windows Update"
            : "No successful scan yet";

        (Headline, Message) = scan switch
        {
            null => ("Find drivers for this PC", "DriverFlow lists your devices and asks Windows Update for matching drivers. Nothing is installed until you approve it."),
            { Stage: ScanStage.ReadingDevices } => ("Reading this PC's devices", "This takes a moment."),
            { Stage: ScanStage.SearchingOnline } => ("Looking for newer drivers", $"{Describe.Count(scan.Devices.Count, "device", "devices")} found. Windows Update can take a few minutes to answer.{Compared}"),
            { Stage: ScanStage.ComparingCatalog } => ("Comparing with Microsoft's Update Catalog", $"Windows Update has answered.{Compared}"),
            _ when scan.InventoryError is not null => ("The scan did not finish", scan.InventoryError),
            _ => Summarize(scan),
        };

        HasResults = scan is { Devices.Count: > 0 };
        if (scan is not null)
        {
            var attention = scan.Devices.Count(d => DeviceHealth.FromProblemCode(d.ProblemCode).NeedsAttention);
            var overview = new DriverOverview(scan, DateOnly.FromDateTime(DateTime.Now));
            var recommended = overview.Updates.Count(o => o.Importance == OfferImportance.Recommended);
            var known = scan.Search?.HasUsableOffers == true || scan.Catalog?.Offers.Count > 0;
            UpToDateCount = known ? overview.UpToDateCount.ToString("N0", CultureInfo.CurrentCulture) : "Not checked";
            DeviceNote = $"of {Describe.Count(scan.Devices.Count, "device", "devices")}";
            AttentionCount = attention.ToString("N0", CultureInfo.CurrentCulture);
            var older = overview.Older.Count;
            OlderCount = older.ToString("N0", CultureInfo.CurrentCulture);
            HasOlder = older > 0;
            UpdateCount = known ? overview.Updates.Count.ToString("N0", CultureInfo.CurrentCulture) : "Not checked";
            UpdateNote = known && overview.Updates.Count > 0 ? $"{recommended} recommended by Windows" : "";
        }

        var notice = scan is { Stage: ScanStage.Finished, InventoryError: null } ? Describe.Notice(scan) : null;
        HasNotice = notice is not null;
        (NoticeTitle, NoticeMessage) = (notice?.Title, notice?.Message);
        ScanCommand.NotifyCanExecuteChanged();
        CheckDevicesCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
    }

    private string Compared => _session.CatalogProgress is { Total: > 0 } p ? $" {p.Done} of {p.Total} drivers compared with Microsoft's Update Catalog. This can take a few minutes when the site is busy." : "";

    private static (string, string) Summarize(ScanSnapshot scan)
    {
        var selectable = scan.Offers.Count(o => o.IsSelectable);
        var attention = scan.Devices.Count(d => DeviceHealth.FromProblemCode(d.ProblemCode).NeedsAttention);
        var problems = attention == 0 ? "Windows reports no device problems." : $"Windows reports a problem with {Describe.Count(attention, "device", "devices")}.";
        return scan.Search?.HasUsableOffers == true || selectable > 0
            ? selectable == 0 ? ("No newer drivers found", problems + " Your PC maker may publish drivers that Microsoft does not have.")
                : ($"{Describe.Count(selectable, "driver update", "driver updates")} found", problems)
            : ("Your devices are listed", problems + " Newer drivers were not looked for.");
    }

    private bool CanScan => !_session.IsBusy;

    [RelayCommand(CanExecute = nameof(CanScan))]
    private Task ScanAsync() => _session.ScanAsync(online: true);

    [RelayCommand(CanExecute = nameof(CanScan))]
    private Task CheckDevicesAsync() => _session.ScanAsync(online: false);

    [RelayCommand(CanExecute = nameof(IsScanning))]
    private void Cancel() => _session.CancelScan();

    [RelayCommand]
    private void ViewOlder()
    {
        _showOlder();
        _navigator.Go(AppPage.Results);
    }

    [RelayCommand]
    private void ViewResults() => _navigator.Go(AppPage.Results);
}
