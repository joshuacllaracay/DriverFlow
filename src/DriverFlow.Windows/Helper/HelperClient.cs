using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using DriverFlow.Core.Backup;
using DriverFlow.Core.Installation;
using DriverFlow.Core.Ipc;
using DriverFlow.Windows.Security;
using Windows.Win32;

namespace DriverFlow.Windows.Helper;

/// <summary>
/// Starts the elevated helper for one request and talks to it over a private pipe. Windows shows its
/// own UAC prompt; the helper then shows the final list and asks again in its own window.
/// </summary>
public sealed class HelperClient : IPrivilegedWorker
{
    public const string HelperFileName = "DriverFlow.Helper.exe";
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(30);
    private readonly string _folder;
    private readonly Lazy<WorkerAvailability> _availability;

    public HelperClient() : this(AppContext.BaseDirectory) { }

    internal HelperClient(string folder)
    {
        _folder = folder;
        _availability = new(() => Check(folder));
    }

    public WorkerAvailability Availability => _availability.Value;

    private static WorkerAvailability Check(string folder)
    {
        if (!File.Exists(Path.Combine(folder, HelperFileName)))
            return new(false, "This is the portable, scan-only version. Install DriverFlow to update drivers.");
        return InstallLocationGuard.FindProblem(folder) is { } problem
            ? new(false, $"Updates are off because this copy is not protected against changes. {problem} Install DriverFlow to update drivers.")
            : new(true);
    }

    public async Task<InstallOutcome> InstallAsync(InstallRequest request, IInstallProgressSink progress, CancellationToken token)
    {
        progress.Stage(InstallStage.StartingHelper);
        var (reply, end, message) = await ExchangeAsync(new InstallMessage(request), progress, token).ConfigureAwait(false);
        return reply is InstallResultMessage result ? result.Outcome : InstallOutcome.Ended(end, message);
    }

    public async Task<BackupOutcome> BackUpAsync(bool allThirdParty, IReadOnlyList<string> publishedNames, CancellationToken token)
    {
        var (reply, _, message) = await ExchangeAsync(new BackupMessage(allThirdParty, publishedNames), null, token).ConfigureAwait(false);
        return reply is BackupResultMessage result ? result.Outcome : new(false, null, 0, [message ?? "The backup did not finish."]);
    }

    public async Task<RestoreOutcome> RestoreAsync(Guid backupId, IReadOnlyList<string> publishedNames, CancellationToken token)
    {
        var (reply, end, message) = await ExchangeAsync(new RestoreMessage(backupId, publishedNames), null, token).ConfigureAwait(false);
        return reply is RestoreResultMessage result ? result.Outcome : new(end, [], message);
    }

    private async Task<(HelperMessage? Reply, SessionEnd End, string? Message)> ExchangeAsync(HelperMessage request, IInstallProgressSink? progress, CancellationToken token)
    {
        // Checked again at the moment of use, not only when the window opened.
        if (await Task.Run(() => Check(_folder), CancellationToken.None).ConfigureAwait(false) is { IsAvailable: false } unavailable) return (null, SessionEnd.HelperUnavailable, unavailable.Reason);

        var pipeName = $"DriverFlow-{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16))}";
        var nonce = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        await using var pipe = CreatePipe(pipeName);
        Process helper;
        try
        {
            helper = await Task.Run(() => Process.Start(new ProcessStartInfo(Path.Combine(_folder, HelperFileName))
            {
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = Environment.SystemDirectory,
                ArgumentList = { "--pipe", pipeName, "--parent", Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture) },
            })!, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return (null, SessionEnd.ElevationDeclined, "Administrator approval was declined. Nothing was changed.");
        }
        catch (Win32Exception ex)
        {
            return (null, SessionEnd.HelperUnavailable, $"The DriverFlow helper could not start (error {ex.NativeErrorCode}).");
        }

        using (helper)
        {
            try
            {
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    timeout.CancelAfter(ConnectTimeout);
                    await pipe.WaitForConnectionAsync(timeout.Token).ConfigureAwait(false);
                }

                if (!PInvoke.GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var client) || client != (uint)helper.Id)
                    return (null, SessionEnd.HelperUnavailable, "Another program answered instead of the DriverFlow helper. Nothing was changed.");

                return await ConverseAsync(new MessageChannel(pipe), nonce, request, progress, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                return (null, SessionEnd.HelperUnavailable, "The DriverFlow helper did not respond. Nothing was changed.");
            }
            catch (OperationCanceledException)
            {
                return (null, SessionEnd.Cancelled, null);
            }
            catch (Exception ex) when (ex is IOException or ProtocolException)
            {
                return (null, SessionEnd.HelperLost, "The connection to the DriverFlow helper was lost. Scan again to see the current state.");
            }
        }
    }

    internal static async Task<(HelperMessage? Reply, SessionEnd End, string? Message)> ConverseAsync(
        MessageChannel channel, string nonce, HelperMessage request, IInstallProgressSink? progress, CancellationToken token)
    {
        await channel.WriteAsync(new HelloMessage(HelloMessage.CurrentProtocol, nonce), token).ConfigureAwait(false);
        if (await channel.ReadAsync(token).ConfigureAwait(false) is not HelloMessage hello
            || hello.Protocol != HelloMessage.CurrentProtocol
            || !string.Equals(hello.Nonce, nonce, StringComparison.Ordinal))
        {
            return (null, SessionEnd.HelperUnavailable, "The DriverFlow helper is a different version. Reinstall DriverFlow.");
        }

        await channel.WriteAsync(request, token).ConfigureAwait(false);

        // From here on cancellation is a request, not an abort: the helper decides when it is safe to stop.
        await using var registration = token.Register(() => _ = SendCancelAsync(channel)).ConfigureAwait(false);
        while (true)
        {
            var message = await channel.ReadAsync(CancellationToken.None).ConfigureAwait(false);
            switch (message)
            {
                case null: return (null, SessionEnd.HelperLost, "The DriverFlow helper closed before it reported a result. Scan again to see the current state.");
                case StageMessage stage: progress?.Stage(stage.Stage); break;
                case ProgressMessage update: progress?.Package(update.Progress); break;
                case InstallResultMessage or BackupResultMessage or RestoreResultMessage: return (message, SessionEnd.Completed, null);
                default: throw new ProtocolException("The helper sent an unexpected message.");
            }
        }
    }

    private static async Task SendCancelAsync(MessageChannel channel)
    {
        try { await channel.WriteAsync(new CancelMessage(), CancellationToken.None).ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { /* The helper already finished. */ }
    }

    // Administrators is needed when a standard user approves UAC with a different account.
    internal static NamedPipeServerStream CreatePipe(string name)
    {
        var security = new PipeSecurity();
        using var user = WindowsIdentity.GetCurrent();
        security.AddAccessRule(new(user.User!, PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        security.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        return NamedPipeServerStreamAcl.Create(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance, 65536, 65536, security);
    }
}
