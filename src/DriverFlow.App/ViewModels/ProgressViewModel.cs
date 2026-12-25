using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DriverFlow.App.Services;
using DriverFlow.Core.Installation;
using DriverFlow.Core.Offers;
using DriverFlow.Windows.Shell;

namespace DriverFlow.App.ViewModels;

public sealed partial class ProgressItem(MatchedOffer package) : ObservableObject
{
    public PackageIdentity Identity => package.Identity;
    public string Title => package.Offer.Title;
    public string Targets => string.Join(", ", package.Targets.Select(t => t.Device.Name));

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StateText), nameof(IsRunning), nameof(IsIndeterminate), nameof(Tone))]
    public partial PackageState State { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StateText), nameof(IsIndeterminate), nameof(BarValue))]
    public partial int? Percent { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StateText))]
    public partial long? DoneBytes { get; set; }

    /// <summary>What the source reports while it downloads. Before that, the size from the scan.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StateText))]
    public partial long? TotalBytes { get; set; } = package.Offer.MaxDownloadBytes;

    [ObservableProperty] public partial string? Note { get; set; }

    public bool IsRunning => State is PackageState.Downloading or PackageState.Installing;

    // A percentage is shown only when Windows reports one.
    public bool IsIndeterminate => IsRunning && Percent is null;
    public int BarValue => Percent ?? 0;
    public string StateText => State switch
    {
        PackageState.Downloading when Percent is { } p && DoneBytes is { } done && TotalBytes is { } total => $"Downloading, {p}% ({Describe.Transfer(done, total)})",
        PackageState.Downloading when DoneBytes is { } done => $"Downloading, {Describe.Bytes(done)}",
        PackageState.Downloading when Percent is null => "Starting the download",
        PackageState.Downloaded when TotalBytes is { } total => $"Downloaded {Describe.Bytes(total)}, waiting to install",
        _ when IsRunning && Percent is { } p => $"{Describe.Package(State)}, {p}%",
        _ => Describe.Package(State),
    };

    /// <summary>Everything downloaded so far for this package. Null when its size is unknown.</summary>
    internal (long Done, long Total)? Download => TotalBytes is not { } total ? null
        : (State switch { PackageState.Waiting => 0, PackageState.Downloading => Math.Min(DoneBytes ?? 0, total), _ => total }, total);
    public RowTone Tone => State switch
    {
        PackageState.Succeeded => RowTone.Good,
        PackageState.Failed or PackageState.RestartRequired => RowTone.Caution,
        PackageState.Downloading or PackageState.Installing => RowTone.Accent,
        _ => RowTone.Neutral,
    };
}

public sealed partial class ProgressViewModel(IDialogs dialogs, IShellServices shell) : ObservableObject, IInstallProgressSink
{
    private CancellationTokenSource? _cancel;
    private SynchronizationContext? _ui;
    private Dictionary<PackageIdentity, ProgressItem> _byId = [];
    private int _session;
    private InstallStage _stage;

    /// <summary>Set by the composition root; the workflow and this page refer to each other.</summary>
    public Func<IReadOnlySet<PackageIdentity>, Task>? Retry { get; set; }

    [ObservableProperty] public partial IReadOnlyList<ProgressItem> Items { get; private set; } = [];
    [ObservableProperty] public partial string Headline { get; private set; } = "Nothing is running";
    [ObservableProperty] public partial string? TotalText { get; private set; }
    [ObservableProperty] public partial string? Message { get; private set; } = "Updates you start appear here.";
    [ObservableProperty] public partial bool IsRunning { get; private set; }
    [ObservableProperty] public partial bool NeedsRestart { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RetryFailedCommand))]
    public partial bool HasFailures { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    public partial bool CanCancel { get; private set; }

    public void Begin(IReadOnlyList<MatchedOffer> packages, CancellationTokenSource cancel)
    {
        _session++;
        _ui = SynchronizationContext.Current;
        _cancel = cancel;
        Items = [.. packages.Select(p => new ProgressItem(p))];
        _byId = Items.ToDictionary(i => i.Identity);
        _stage = InstallStage.StartingHelper;
        TotalText = null;
        Headline = Describe.Stage(InstallStage.StartingHelper);
        Message = "Your screen may flicker or the network may drop briefly while a driver is replaced.";
        NeedsRestart = HasFailures = false;
        IsRunning = CanCancel = true;
    }

    public void Stage(InstallStage stage) => OnUi(() =>
    {
        _stage = stage;
        ShowCounts();
    });

    // "Downloading 2 of 5", and the size of everything together when there is more than one package.
    private void ShowCounts()
    {
        if (_stage == InstallStage.Finished) return;
        var started = _stage == InstallStage.Downloading ? Items.Count(i => i.State != PackageState.Waiting)
            : _stage == InstallStage.Installing ? Items.Count(i => i.State is not (PackageState.Waiting or PackageState.Downloading or PackageState.Downloaded)) : 0;
        Headline = Items.Count > 1 && started > 0 ? $"{Describe.Stage(_stage)} {started} of {Items.Count}" : Describe.Stage(_stage);
        var known = Items.Select(i => i.Download).OfType<(long Done, long Total)>().ToList();
        TotalText = _stage == InstallStage.Downloading && Items.Count > 1 && known.Count == Items.Count
            ? $"Together: {Describe.Transfer(known.Sum(k => k.Done), known.Sum(k => k.Total))}" : null;
    }

    public void Package(PackageProgress update) => OnUi(() =>
    {
        if (!_byId.TryGetValue(update.Identity, out var item)) return;
        (item.Percent, item.DoneBytes) = (update.Percent, update.DoneBytes);
        if (update.TotalBytes is { } total) item.TotalBytes = total;
        item.State = update.State;
        if (update.Message is not null) item.Note = update.Message + Describe.Code(update.HResult);
        ShowCounts();
    });

    public void Finish(InstallOutcome outcome, IReadOnlyList<VerificationResult> verified)
    {
        _session++;
        _cancel = null;
        TotalText = null;
        IsRunning = CanCancel = false;
        foreach (var package in outcome.Packages)
        {
            if (!_byId.TryGetValue(package.Identity, out var item)) continue;
            item.Percent = null;
            item.State = package.State;
            var check = verified.FirstOrDefault(v => v.Identity == package.Identity);
            var text = check is null ? "" : Describe.Verification(check);
            item.Note = text.Length > 0 ? text : package.Message is null ? null : package.Message + Describe.Code(package.HResult);
        }

        // Anything the helper gave no result for did not run, except when the connection was lost.
        var reported = outcome.Packages.Select(p => p.Identity).ToHashSet();
        foreach (var item in Items.Where(i => !reported.Contains(i.Identity)))
        {
            item.Percent = null;
            item.State = outcome.End == SessionEnd.HelperLost ? PackageState.Failed : PackageState.Cancelled;
            if (outcome.End == SessionEnd.HelperLost) item.Note = "The result is unknown. Scan again to see the current state.";
        }

        HasFailures = outcome.Packages.Any(p => p.State is PackageState.Failed or PackageState.Cancelled);
        NeedsRestart = outcome.RestartRequired;
        var ok = outcome.Packages.Count(p => p.WindowsReportedSuccess);
        Headline = outcome.End == SessionEnd.Completed
            ? ok == Items.Count ? "All packages were installed" : $"{ok} of {Describe.Count(Items.Count, "package", "packages")} installed"
            : Describe.End(outcome.End);
        Message = outcome.Message;
    }

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel()
    {
        CanCancel = false;
        Message = "Stopping. A package that is already installing will finish first.";
        _cancel?.Cancel();
    }

    [RelayCommand(CanExecute = nameof(HasFailures))]
    private Task RetryFailedAsync() =>
        Retry?.Invoke(Items.Where(i => i.State is PackageState.Failed or PackageState.Cancelled).Select(i => i.Identity).ToHashSet()) ?? Task.CompletedTask;

    [RelayCommand]
    private void RestartLater()
    {
        NeedsRestart = false;
        Message = "Restart Windows when it suits you. Scan again afterwards to confirm the result.";
    }

    [RelayCommand]
    private async Task RestartNowAsync()
    {
        if (!await dialogs.ConfirmAsync("Restart Windows now?", "Save your work first. Open apps will be closed. DriverFlow does not continue installing after the restart.", "Restart now")) return;
        if (!shell.RestartWindows()) await dialogs.ShowAsync("Windows did not restart", "Restart from the Start menu instead.");
    }

    private void OnUi(Action action)
    {
        var session = _session;
        void Run() { if (session == _session) action(); }
        if (_ui is null) Run();
        else _ui.Post(_ => Run(), null);
    }
}
