using System.Windows;

namespace DriverFlow.Helper;

public partial class ApprovalWindow : Window
{
    public ApprovalWindow(ApprovalModel model)
    {
        InitializeComponent();
        DataContext = model;
        // Enter must not approve by accident, so Cancel has both the focus and the default action.
        Loaded += (_, _) => { Activate(); Decline.Focus(); };
    }

    private void OnApprove(object sender, RoutedEventArgs e)
    {
        if (DataContext is ApprovalModel { CanApprove: true }) DialogResult = true;
    }
}
