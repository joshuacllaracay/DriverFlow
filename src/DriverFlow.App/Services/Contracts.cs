using DriverFlow.Core.Selection;

namespace DriverFlow.App.Services;

public enum AppPage
{
    Dashboard,
    Results,
    Progress,
    Backup,
    History,
    System,
    Settings,
    About,
}

public interface INavigator
{
    void Go(AppPage page);
}

/// <summary>The choices made in the confirmation dialog. The plan itself cannot be changed there.</summary>
public sealed record PlanDecision(bool CreateRestorePoint, bool BackUpCurrentDrivers);

public interface IDialogs
{
    /// <summary>Shows exactly which packages will be requested. Null when the person backs out.</summary>
    Task<PlanDecision?> ConfirmPlanAsync(SelectionPlan plan, PlanDecision defaults);
    Task<bool> ConfirmAsync(string title, string message, string action);
    Task ShowAsync(string title, string message);

    /// <summary>Tells what became of each package after updating.</summary>
    Task<SummaryAction> ShowSummaryAsync(UpdateSummary summary);
    string? AskSaveFile(string suggestedName);
    string? AskFolder(string title);
    void CopyText(string text);
}

/// <summary>Implemented by pages that read data when they are shown.</summary>
public interface IRefreshable
{
    Task RefreshAsync();
}
