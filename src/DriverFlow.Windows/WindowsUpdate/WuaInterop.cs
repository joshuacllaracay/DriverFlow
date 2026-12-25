using System.Globalization;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.UpdateAgent;

namespace DriverFlow.Windows.WindowsUpdate;

/// <summary>
/// Small ownership helpers over the CsWin32-generated Windows Update Agent interfaces.
/// Call from a thread-pool (MTA) thread only: these objects must not be tied to the UI thread.
/// </summary>
internal static class WuaInterop
{
    public const string ClientId = "DriverFlow";

    public static IUpdateSession3 CreateSession()
    {
        var session = (IUpdateSession3)new UpdateSession();
        WithBstr(ClientId, id => session.ClientApplicationID = id);
        return session;
    }

    /// <summary>Reads and frees a BSTR the callee allocated.</summary>
    public static unsafe string? Take(BSTR value)
    {
        if (value.Value is null) return null;
        try
        {
            var text = value.ToString().Trim();
            return text.Length == 0 ? null : text;
        }
        finally
        {
            PInvoke.SysFreeString(value);
        }
    }

    public static void WithBstr(string text, Action<BSTR> use) => WithBstr<object?>(text, b => { use(b); return null; });

    public static T WithBstr<T>(string text, Func<BSTR, T> use)
    {
        var bstr = (BSTR)Marshal.StringToBSTR(text);
        try
        {
            return use(bstr);
        }
        finally
        {
            PInvoke.SysFreeString(bstr);
        }
    }

    public static DateOnly? ToDate(double oleDate)
    {
        // Zero means no date. Old dates are kept: Intel, for one, stamps chipset packages 1968-07-18.
        if (oleDate is not (>= 366 and < 2958466)) return null;
        return DateOnly.FromDateTime(DateTime.FromOADate(oleDate));
    }

    public static string Hex(int hresult) => "0x" + hresult.ToString("X8", CultureInfo.InvariantCulture);
}

[ComVisible(true)]
internal sealed class SearchCompleted : ISearchCompletedCallback
{
    private readonly TaskCompletionSource _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task Task => _done.Task;
    public void Invoke(ISearchJob searchJob, ISearchCompletedCallbackArgs callbackArgs) => _done.TrySetResult();
}
