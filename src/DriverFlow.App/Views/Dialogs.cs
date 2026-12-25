using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using DriverFlow.App.Services;
using DriverFlow.Core.Selection;
using Microsoft.Win32;
using Wpf.Ui.Controls;

namespace DriverFlow.App.Views;

public sealed class Dialogs(Window owner, ContentDialogHost host) : IDialogs
{
    public async Task<PlanDecision?> ConfirmPlanAsync(SelectionPlan plan, PlanDecision defaults)
    {
        var view = new PlanView(plan, defaults);
        var dialog = Create(PlanView.TitleFor(plan), view);
        dialog.IsPrimaryButtonEnabled = plan.CanProceed;
        dialog.PrimaryButtonText = "Continue";
        dialog.CloseButtonText = plan.CanProceed ? "Cancel" : "Close";
        return await dialog.ShowAsync() == ContentDialogResult.Primary && plan.CanProceed ? view.Decision : null;
    }

    public async Task<bool> ConfirmAsync(string title, string message, string action)
    {
        var dialog = Create(title, Text(message));
        dialog.PrimaryButtonText = action;
        dialog.CloseButtonText = "Cancel";
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    public async Task ShowAsync(string title, string message)
    {
        var dialog = Create(title, Text(message));
        dialog.CloseButtonText = "Close";
        await dialog.ShowAsync();
    }

    public async Task<SummaryAction> ShowSummaryAsync(UpdateSummary summary)
    {
        var dialog = Create(summary.Heading, new SummaryView(summary));
        // An empty text hides a button.
        if (summary.CanRetry) dialog.PrimaryButtonText = "Try again";
        if (summary.NeedsRestart) dialog.SecondaryButtonText = "Restart now";
        dialog.CloseButtonText = summary.NeedsRestart ? "Restart later" : "Close";
        return await dialog.ShowAsync() switch
        {
            ContentDialogResult.Primary => SummaryAction.Retry,
            ContentDialogResult.Secondary => SummaryAction.Restart,
            _ => SummaryAction.Close,
        };
    }

    public string? AskSaveFile(string suggestedName)
    {
        var dialog = new SaveFileDialog { FileName = suggestedName, DefaultExt = ".txt", Filter = "Text file (*.txt)|*.txt" };
        return dialog.ShowDialog(owner) == true ? dialog.FileName : null;
    }

    public string? AskFolder(string title)
    {
        var dialog = new OpenFolderDialog { Title = title };
        return dialog.ShowDialog(owner) == true ? dialog.FolderName : null;
    }

    public void CopyText(string text)
    {
        try { Clipboard.SetText(text); }
        catch (COMException) { /* Another program holds the clipboard. Clicking again works. */ }
    }

    private ContentDialog Create(string title, object content) => new(host)
    {
        Title = title,
        Content = content,
        DialogMaxWidth = 640,
        DefaultButton = ContentDialogButton.Close,
    };

    private static System.Windows.Controls.TextBlock Text(string message)
    {
        var text = new System.Windows.Controls.TextBlock { Text = message, MaxWidth = 520, HorizontalAlignment = HorizontalAlignment.Left };
        text.SetResourceReference(FrameworkElement.StyleProperty, "Body");
        return text;
    }
}
