using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DriverFlow.App.ViewModels;

namespace DriverFlow.App.Views;

public partial class ResultsPage : Page
{
    private const double CompactWidth = 760;

    public static readonly DependencyProperty IsCompactProperty =
        DependencyProperty.Register(nameof(IsCompact), typeof(bool), typeof(ResultsPage), new PropertyMetadata(false));

    public ResultsPage() => InitializeComponent();

    /// <summary>True when the version columns do not fit, as in a small window or at high scaling.</summary>
    public bool IsCompact
    {
        get => (bool)GetValue(IsCompactProperty);
        private set => SetValue(IsCompactProperty, value);
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e) => IsCompact = e.NewSize.Width < CompactWidth;

    // On a focused row, Space ticks it and Enter opens its details.
    private void OnRowKeyDown(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is not ListBoxItem { DataContext: ResultRow row }) return;
        if (e.Key == Key.Space && row.IsSelectable) row.IsChecked = !row.IsChecked;
        else if (e.Key == Key.Enter) row.IsExpanded = !row.IsExpanded;
        else return;
        e.Handled = true;
    }

    private void OnFind(object sender, ExecutedRoutedEventArgs e) => SearchBox.Focus();
}
