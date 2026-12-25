using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text.RegularExpressions;
using Windows.Win32;

namespace DriverFlow.Windows.Helper;

/// <summary>Start-up arguments. Anything unexpected makes the helper exit without doing anything.</summary>
public sealed partial record HelperArguments(string PipeName, int ParentId)
{
    [GeneratedRegex(@"\ADriverFlow-[0-9a-f]{32}\z", RegexOptions.CultureInvariant)]
    private static partial Regex PipePattern();

    public static HelperArguments? Parse(IReadOnlyList<string> args) =>
        args is ["--pipe", var pipe, "--parent", var parent]
        && PipePattern().IsMatch(pipe)
        && int.TryParse(parent, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var id) && id > 0
            ? new(pipe, id) : null;
}

public static class HelperConnection
{
    /// <summary>
    /// Connects to the app and confirms that the pipe belongs to DriverFlow.App.exe from this same
    /// protected folder. Returns null when anything about the other side is not as expected.
    /// </summary>
    public static async Task<NamedPipeClientStream?> OpenAsync(HelperArguments arguments, string expectedAppPath, CancellationToken token)
    {
        // Anonymous: the lower-privileged side must not be able to borrow the helper's identity.
        var pipe = new NamedPipeClientStream(".", arguments.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Anonymous);
        try
        {
            await pipe.ConnectAsync(15000, token).ConfigureAwait(false);
            if (PInvoke.GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var server) && server == (uint)arguments.ParentId && RunsFrom(arguments.ParentId, expectedAppPath))
                return pipe;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException)
        {
            // Falls through to the refusal below.
        }

        await pipe.DisposeAsync().ConfigureAwait(false);
        return null;
    }

    private static bool RunsFrom(int processId, string expectedPath)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return string.Equals(process.MainModule?.FileName, Path.GetFullPath(expectedPath), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }
}
