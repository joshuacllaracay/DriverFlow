using System.Windows.Controls;
using DriverFlow.App.Services;

namespace DriverFlow.App.Views;

/// <summary>The result of every package, shown once after updating.</summary>
public partial class SummaryView : UserControl
{
    public SummaryView(UpdateSummary summary)
    {
        InitializeComponent();
        DataContext = summary;
    }
}
