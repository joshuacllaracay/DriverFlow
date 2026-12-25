using System.ComponentModel;
using System.Windows;
using System.Windows.Interop;
using DriverFlow.App.Services;
using DriverFlow.App.Views;
using DriverFlow.Core.Storage;
using Wpf.Ui.Abstractions;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace DriverFlow.App;

public partial class MainWindow : FluentWindow, INavigator, INavigationViewPageProvider
{
    private readonly Dictionary<Type, Func<FrameworkElement>> _factories = [];
    private readonly Dictionary<Type, FrameworkElement> _pages = [];
    private bool _narrow;

    public MainWindow()
    {
        InitializeComponent();
        Navigation.SetPageProviderService(this);
        // The pane folds when the window gets narrow. It can still be opened by hand.
        SizeChanged += (_, e) =>
        {
            var narrow = e.NewSize.Width < 960;
            if (narrow != _narrow) Navigation.IsPaneOpen = !(_narrow = narrow);
        };
        Navigation.Navigated += async (_, e) => await RefreshAsync(e.Page);
    }

    public Func<bool> IsInstalling { get; set; } = () => false;
    public Dialogs CreateDialogs() => new(this, DialogHost);

    public void AddPage<T>(Func<object> viewModel) where T : FrameworkElement, new() =>
        _factories[typeof(T)] = () => new T { DataContext = viewModel() };

    // Pages are built on first visit, so the first window does not pay for all of them.
    public object? GetPage(Type pageType)
    {
        if (_pages.TryGetValue(pageType, out var page)) return page;
        return _factories.TryGetValue(pageType, out var create) ? _pages[pageType] = create() : null;
    }

    public void Go(AppPage page) => Navigation.Navigate(page switch
    {
        AppPage.Results => typeof(ResultsPage),
        AppPage.Progress => typeof(ProgressPage),
        AppPage.Backup => typeof(BackupPage),
        AppPage.History => typeof(HistoryPage),
        AppPage.System => typeof(SystemPage),
        AppPage.Settings => typeof(SettingsPage),
        AppPage.About => typeof(AboutPage),
        _ => typeof(DashboardPage),
    });

    public void ApplyTheme(AppTheme theme)
    {
        if (theme == AppTheme.System)
        {
            ApplicationThemeManager.ApplySystemTheme();
            SystemThemeWatcher.Watch(this, WindowBackdropType);
            return;
        }

        if (IsLoaded) SystemThemeWatcher.UnWatch(this);
        ApplicationThemeManager.Apply(theme == AppTheme.Dark ? ApplicationTheme.Dark : ApplicationTheme.Light, WindowBackdropType);
    }

    public nint Handle => new WindowInteropHelper(this).Handle;

    protected override async void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (!IsInstalling()) return;
        // The helper would finish its current package anyway. Staying open keeps the result visible.
        e.Cancel = true;
        await CreateDialogs().ShowAsync("Drivers are being changed", "Wait for this to finish, or cancel it on the Progress page. Then close DriverFlow.");
    }

    private static async Task RefreshAsync(object? page)
    {
        if ((page as FrameworkElement)?.DataContext is IRefreshable refreshable) await refreshable.RefreshAsync();
    }
}
