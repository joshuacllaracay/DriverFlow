using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DriverFlow.App.Services;
using DriverFlow.Core.Devices;
using DriverFlow.Core.Offers;
using DriverFlow.Core.Scanning;
using DriverFlow.Core.Selection;
using DriverFlow.Core.SystemInfo;
using DriverFlow.Windows.Shell;

namespace DriverFlow.App.ViewModels;

public enum ResultFilter
{
    Updates,
    UpToDate,
    Attention,
    OlderDrivers,
    AllDevices,
    LeftOut,
}

public enum ResultSort
{
    Name,
    Category,
    DriverDate,
    SmallestDownload,
    LargestDownload,
}

public sealed partial class ResultsViewModel : ObservableObject
{
    private readonly AppSession _session;
    private readonly UpdateWorkflow _workflow;
    private readonly IDialogs _dialogs;
    private readonly IShellServices _shell;
    private readonly HashSet<PackageIdentity> _checked = [];
    private IReadOnlyList<ResultRow> _rows = [];
    private IReadOnlyList<ResultRow> _older = [];
    private SupportLink? _pcMaker;
    private bool _syncing;

    public ResultsViewModel(AppSession session, UpdateWorkflow workflow, IDialogs dialogs, IShellServices shell)
    {
        (_session, _workflow, _dialogs, _shell) = (session, workflow, dialogs, shell);
        session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AppSession.Snapshot)) Rebuild();
            if (e.PropertyName == nameof(AppSession.IsBusy)) RefreshCommands();
        };
        Rebuild();
    }

    [ObservableProperty] public partial IReadOnlyList<ResultRow> VisibleRows { get; private set; } = [];
    [ObservableProperty] public partial string SearchText { get; set; } = "";
    [ObservableProperty] public partial ResultFilter Filter { get; set; } = ResultFilter.Updates;
    [ObservableProperty] public partial ResultSort Sort { get; set; } = ResultSort.Name;
    [ObservableProperty] public partial bool IncludeOptional { get; set; }

    [ObservableProperty] public partial string UpdatesLabel { get; private set; } = "";
    [ObservableProperty] public partial string AttentionLabel { get; private set; } = "";
    [ObservableProperty] public partial string UpToDateLabel { get; private set; } = "";
    [ObservableProperty] public partial string OlderLabel { get; private set; } = "";
    [ObservableProperty] public partial bool ShowsOlderDrivers { get; private set; }
    [ObservableProperty] public partial string OlderHint { get; private set; } = "";
    [ObservableProperty] public partial string DevicesLabel { get; private set; } = "";
    [ObservableProperty] public partial string LeftOutLabel { get; private set; } = "";
    [ObservableProperty] public partial string UpdateSelectedText { get; private set; } = "";
    [ObservableProperty] public partial string UpdateAllText { get; private set; } = "";
    [ObservableProperty] public partial string UpdateAllHint { get; private set; } = "";
    [ObservableProperty] public partial string OptionalText { get; private set; } = "";
    [ObservableProperty] public partial bool HasOptional { get; private set; }
    [ObservableProperty] public partial string SelectionSummary { get; private set; } = "";
    [ObservableProperty] public partial bool? AllVisibleChecked { get; private set; } = false;
    [ObservableProperty] public partial bool HasSelectableRows { get; private set; }
    [ObservableProperty] public partial string EmptyTitle { get; private set; } = "";
    [ObservableProperty] public partial string EmptyMessage { get; private set; } = "";
    [ObservableProperty] public partial bool IsEmpty { get; private set; } = true;
    [ObservableProperty] public partial string? NoticeTitle { get; private set; }
    [ObservableProperty] public partial string? NoticeMessage { get; private set; }
    [ObservableProperty] public partial bool HasNotice { get; private set; }

    internal IReadOnlySet<PackageIdentity> CheckedPackages => _checked;
    private IReadOnlyList<MatchedOffer> Catalog => _session.Snapshot?.Offers ?? [];
    private HashSet<PackageIdentity> VisiblePackages => [.. VisibleRows.Where(r => r.Offer is not null).Select(r => r.Offer!.Identity)];

    partial void OnSearchTextChanged(string value) => ApplyView();
    partial void OnFilterChanged(ResultFilter value) => ApplyView();
    partial void OnSortChanged(ResultSort value) => ApplyView();
    partial void OnIncludeOptionalChanged(bool value) => RefreshCounts();

    /// <summary>The maker of this PC, for parts whose own maker has no known page.</summary>
    public SupportLink? PcMaker
    {
        get => _pcMaker;
        set
        {
            if (_pcMaker == value) return;
            _pcMaker = value;
            Rebuild();
        }
    }

    public void ShowOlderDrivers() => ChooseFilter(ResultFilter.OlderDrivers);

    private void Rebuild()
    {
        // Keep the previous rows on screen until the new device list is there.
        if (_rows.Count > 0 && _session.Snapshot is { Stage: ScanStage.ReadingDevices }) return;

        var today = DateOnly.FromDateTime(DateTime.Now);
        var overview = new DriverOverview(_session.Snapshot, today);
        var expanded = _rows.Concat(_older).Where(r => r.IsExpanded).Select(r => r.Key).ToHashSet();
        var firstRows = _rows.Count == 0;
        // Once a scan has its answer, a package that vanished, changed revision or stopped being
        // eligible loses its check mark. Until then the marks wait.
        if (_session.Snapshot is { Stage: ScanStage.Finished }) _checked.IntersectWith(Catalog.Where(o => o.IsSelectable).Select(o => o.Identity));

        var rows = new List<ResultRow>();
        var covered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var offer in Catalog)
        {
            rows.Add(ResultRow.ForOffer(offer, OnRowChecked));
            if (offer.IsSelectable) covered.UnionWith(offer.Targets.Select(t => t.Device.InstanceId));
        }

        rows.AddRange((_session.Snapshot?.Devices ?? []).Where(d => !covered.Contains(d.InstanceId)).Select(d => ResultRow.ForDevice(d, today, _pcMaker, overview.StandingOf(d))));
        var older = overview.Older.Select(o => ResultRow.ForOlderDriver(o, today, _pcMaker)).ToList();
        foreach (var row in older) row.IsExpanded = expanded.Contains(row.Key);
        _syncing = true;
        foreach (var row in rows)
        {
            row.IsExpanded = expanded.Contains(row.Key);
            row.IsChecked = row.IsSelectable && _checked.Contains(row.Offer!.Identity);
        }

        _syncing = false;
        (_rows, _older) = (rows, older);
        UpdatesLabel = $"Updates ({rows.Count(r => r.IsSelectable)})";
        UpToDateLabel = $"Up to date ({rows.Count(r => r.IsUpToDate)})";
        AttentionLabel = $"Needs attention ({rows.Count(r => r.NeedsAttention)})";
        OlderLabel = $"Older drivers ({older.Count})";
        DevicesLabel = $"All devices ({_session.Snapshot?.Devices.Count ?? 0})";
        LeftOutLabel = $"Left out ({rows.Count(r => r.IsExcludedOffer)})";

        // Local rows arrive before the online search ends, so show devices until there are updates.
        var finished = _session.Snapshot?.Stage == ScanStage.Finished;
        if (firstRows && rows.Count > 0 && !finished) Filter = ResultFilter.AllDevices;
        else if (finished && Filter == ResultFilter.AllDevices && rows.Any(r => r.IsSelectable) && !_userChoseFilter) Filter = ResultFilter.Updates;
        else if (finished && firstRows && !rows.Any(r => r.IsSelectable)) Filter = ResultFilter.AllDevices;

        var notice = finished ? Describe.Notice(_session.Snapshot) : null;
        HasNotice = notice is not null;
        (NoticeTitle, NoticeMessage) = (notice?.Title, notice?.Message);
        ApplyView();
    }

    private bool _userChoseFilter;

    [RelayCommand]
    private void ChooseFilter(ResultFilter filter)
    {
        _userChoseFilter = true;
        Filter = filter;
    }

    private void ApplyView()
    {
        IEnumerable<ResultRow> rows = Filter switch
        {
            ResultFilter.Updates => _rows.Where(r => r.IsSelectable),
            ResultFilter.UpToDate => _rows.Where(r => r.IsUpToDate),
            ResultFilter.Attention => _rows.Where(r => r.NeedsAttention),
            ResultFilter.OlderDrivers => _older,
            ResultFilter.LeftOut => _rows.Where(r => r.IsExcludedOffer),
            _ => _rows.Where(r => !r.IsExcludedOffer),
        };
        OlderHint = "These drivers are more than a year old. "
            + (_session.Snapshot?.Search?.HasUsableOffers == true ? "Microsoft has no newer one that DriverFlow can install, but the maker's site may have one. " : "The maker's site may have a newer one. ")
            + "Age alone is not a fault, so a device that works well can stay as it is.";
        ShowsOlderDrivers = Filter == ResultFilter.OlderDrivers && _older.Count > 0;
        var text = SearchText.Trim();
        if (text.Length > 0) rows = rows.Where(r => Matches(r, text));
        rows = Sort switch
        {
            ResultSort.Category => rows.OrderBy(r => r.Device?.ClassName ?? "", StringComparer.CurrentCultureIgnoreCase).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase),
            // Rows without a download or a known size go last either way.
            ResultSort.SmallestDownload => rows.OrderBy(r => r.DownloadBytes ?? long.MaxValue).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase),
            ResultSort.LargestDownload => rows.OrderByDescending(r => r.DownloadBytes ?? -1).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase),
            // Missing and placeholder dates say nothing about age, so they go last.
            ResultSort.DriverDate => rows.OrderBy(r => r.Device?.DriverDate is { } d && DriverAge.IsRealDate(d) ? d : DateOnly.MaxValue).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase),
            _ => rows.OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase),
        };
        VisibleRows = [.. rows.ThenByKey()];
        HasSelectableRows = VisibleRows.Any(r => r.IsSelectable);
        DescribeEmpty(text);
        RefreshCounts();
    }

    private static bool Matches(ResultRow row, string text) =>
        new[] { row.Name, row.Subtitle, row.Status, row.CurrentVersion, row.Device?.ClassName, row.Device?.Manufacturer, row.Device?.DriverProvider }
            .Concat(row.Offer?.Targets.Select(t => t.Device.Name) ?? [])
            .Any(s => s?.Contains(text, StringComparison.CurrentCultureIgnoreCase) == true);

    private void DescribeEmpty(string search)
    {
        IsEmpty = VisibleRows.Count == 0;
        var scan = _session.Snapshot;
        (EmptyTitle, EmptyMessage) = (scan, search.Length, Filter) switch
        {
            (null, _, _) => ("No scan yet", "Choose Scan now on the dashboard to list your devices and look for drivers."),
            (_, > 0, _) => ("No matches", "No row in this view contains that text."),
            ({ Stage: not ScanStage.Finished }, _, ResultFilter.Updates or ResultFilter.UpToDate) => ("Still searching", "Your drivers are still being compared. Your devices are under All devices."),
            ({ Search.Status: SearchStatus.NotRequested }, _, ResultFilter.UpToDate) => ("Not compared yet", "This check only listed your devices. Choose Scan now to compare their drivers."),
            (_, _, ResultFilter.UpToDate) => ("Nothing confirmed as up to date", "No driver could be compared in this scan."),
            ({ Search.HasUsableOffers: false }, _, ResultFilter.Updates) => ("No update results", "This scan did not get an answer from Windows Update."),
            (_, _, ResultFilter.Updates) => ("No updates offered", "Microsoft has no newer drivers for this PC right now. Your PC maker may publish others."),
            (_, _, ResultFilter.Attention) => ("Nothing needs attention", "Windows reports no device problems."),
            (_, _, ResultFilter.OlderDrivers) => ("No older drivers", "No maker's driver on this PC is known to be more than a year old."),
            (_, _, ResultFilter.LeftOut) => ("Nothing left out", "Ignored, firmware, storage and unclear packages appear here."),
            _ => ("No devices", "No devices to show."),
        };
    }

    private void OnRowChecked(ResultRow row)
    {
        if (_syncing || row.Offer is null) return;
        if (row.IsChecked && row.IsSelectable) _checked.Add(row.Offer.Identity);
        else _checked.Remove(row.Offer.Identity);
        RefreshCounts();
    }

    // Button counts come from the same planner that prepares the packages, never from row counts.
    private void RefreshCounts()
    {
        var visible = VisiblePackages;
        var selected = SelectionPlanner.Plan(Catalog, SelectionRequest.ForSelected(_checked, visible));
        var all = SelectionPlanner.Plan(Catalog, SelectionRequest.ForAll(IncludeOptional, visible));
        var optional = Catalog.Count(o => o.IsSelectable && o.Importance == OfferImportance.Optional);

        SelectedCount = selected.Count;
        AllCount = all.Count;
        UpdateSelectedText = $"Update selected ({selected.Count})";
        UpdateAllText = $"Update all ({all.Count})";
        HasOptional = optional > 0;
        OptionalText = $"Include {Describe.Count(optional, "optional package", "optional packages")} in Update all";

        var download = Describe.TotalSize([.. selected.Packages.Select(p => p.Match.Offer)]);
        UpdateAllHint = "All eligible recommended packages, whatever this view shows"
            + (Describe.TotalSize([.. all.Packages.Select(p => p.Match.Offer)]) is { } total ? $". Download: {total}" : "");
        SelectionSummary = selected.Count == 0
            ? all.Count == 0 && optional > 0 ? "Only optional updates were found. Tick the ones you want." : "Nothing selected"
            : selected.HiddenCount == 0 ? $"{selected.Count} selected. Download: {download}" : $"{selected.Count} selected, {selected.HiddenCount} hidden by the current view. Download: {download}";

        var eligible = VisibleRows.Where(r => r.IsSelectable).ToList();
        var ticked = eligible.Count(r => r.IsChecked);
        AllVisibleChecked = ticked == 0 ? false : ticked == eligible.Count ? true : null;
        RefreshCommands();
    }

    [ObservableProperty] public partial int SelectedCount { get; private set; }
    [ObservableProperty] public partial int AllCount { get; private set; }

    private void RefreshCommands()
    {
        UpdateSelectedCommand.NotifyCanExecuteChanged();
        UpdateAllCommand.NotifyCanExecuteChanged();
        UpdateRowCommand.NotifyCanExecuteChanged();
        IgnoreCommand.NotifyCanExecuteChanged();
        RestoreCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private void ToggleAllVisible()
    {
        var eligible = VisibleRows.Where(r => r.IsSelectable).ToList();
        var check = eligible.Any(r => !r.IsChecked);
        _syncing = true;
        foreach (var row in eligible)
        {
            row.IsChecked = check;
            if (check) _checked.Add(row.Offer!.Identity);
            else _checked.Remove(row.Offer!.Identity);
        }

        _syncing = false;
        RefreshCounts();
    }

    private bool CanStart => !_session.IsBusy;
    private bool CanUpdateSelected => CanStart && SelectedCount > 0;
    private bool CanUpdateAll => CanStart && AllCount > 0;
    private bool CanUpdateRow(ResultRow? row) => CanStart && row is { IsSelectable: true };

    [RelayCommand(CanExecute = nameof(CanUpdateRow))]
    private Task UpdateRowAsync(ResultRow? row) => _workflow.StartAsync(SelectionRequest.ForSingle(row!.Offer!.Identity, VisiblePackages));

    [RelayCommand(CanExecute = nameof(CanUpdateSelected))]
    private Task UpdateSelectedAsync() => _workflow.StartAsync(SelectionRequest.ForSelected(_checked.ToHashSet(), VisiblePackages));

    [RelayCommand(CanExecute = nameof(CanUpdateAll))]
    private Task UpdateAllAsync() => _workflow.StartAsync(SelectionRequest.ForAll(IncludeOptional, VisiblePackages));

    [RelayCommand(CanExecute = nameof(CanUpdateRow))]
    private Task IgnoreAsync(ResultRow? row) => _session.IgnoreAsync(row!.Offer!);

    private bool CanRestoreRow(ResultRow? row) => CanStart && row is { CanRestore: true };

    [RelayCommand(CanExecute = nameof(CanRestoreRow))]
    private Task RestoreAsync(ResultRow? row) => _session.RestoreAsync(row!.Offer!.Identity);

    [RelayCommand]
    private void CopyHardwareId(ResultRow? row)
    {
        if (row?.HardwareId is { } id) _dialogs.CopyText(id);
    }

    [RelayCommand]
    private void OpenSupport(ResultRow? row)
    {
        if (row?.Support is { } link) _shell.OpenWebPage(link.Url);
    }

    [RelayCommand]
    private void OpenCatalogPage(ResultRow? row)
    {
        if (row?.CatalogPage is { } page) _shell.OpenWebPage(page);
    }

    [RelayCommand]
    private void OpenPcSupport(ResultRow? row)
    {
        if (row?.PcSupport is { } link) _shell.OpenWebPage(link.Url);
    }

    [RelayCommand]
    private void OpenDeviceManager() => _shell.OpenDeviceManager();
}

internal static class RowOrdering
{
    /// <summary>Breaks ties by the stable key so equal names keep their order between refreshes.</summary>
    public static IEnumerable<ResultRow> ThenByKey(this IEnumerable<ResultRow> rows) =>
        rows is IOrderedEnumerable<ResultRow> ordered ? ordered.ThenBy(r => r.Key, StringComparer.Ordinal) : rows;
}
