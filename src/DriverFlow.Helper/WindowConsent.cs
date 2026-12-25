using System.Windows;
using System.Windows.Threading;
using DriverFlow.Core.Installation;
using DriverFlow.Windows.Helper;

namespace DriverFlow.Helper;

/// <summary>
/// Asks in the helper's own elevated window. Windows does not let normal programs send clicks or
/// keys to it, so another program cannot approve on someone's behalf.
/// </summary>
internal sealed class WindowConsent(Dispatcher dispatcher) : IHelperConsent
{
    public Task<bool> ApproveAsync(ApprovalRequest request, CancellationToken token) => ShowAsync(() => ApprovalModel.For(request), token);

    public Task<bool> ApproveRestoreAsync(RestoreApproval request, CancellationToken token) => ShowAsync(() => ApprovalModel.For(request), token);

    public Task<bool> ContinueWithoutAsync(string whatFailed, CancellationToken token) => ShowAsync(() => new ApprovalModel
    {
        Heading = "Continue without this safety step?",
        Intro = whatFailed + " Nothing has been installed yet.",
        ApproveText = "Continue anyway",
        Lines = [],
    }, token);

    private async Task<bool> ShowAsync(Func<ApprovalModel> model, CancellationToken token) => await dispatcher.InvokeAsync(() =>
    {
        if (token.IsCancellationRequested) return false;
        var window = new ApprovalWindow(model());
        using var closing = token.Register(() => dispatcher.BeginInvoke(window.Close));
        return window.ShowDialog() == true;
    });
}
