using System.Threading.Channels;
using DriverFlow.Core.Backup;
using DriverFlow.Core.Installation;
using DriverFlow.Core.Ipc;

namespace DriverFlow.Windows.Helper;

/// <summary>The privileged work the helper can do. There is one method per allowed request.</summary>
public interface IHelperOperations
{
    Task<InstallOutcome> InstallAsync(InstallRequest request, IInstallProgressSink progress, CancellationToken token);
    Task<BackupOutcome> BackUpAsync(bool allThirdParty, IReadOnlyList<string> publishedNames, CancellationToken token);
    Task<RestoreOutcome> RestoreAsync(Guid backupId, IReadOnlyList<string> publishedNames, CancellationToken token);
}

/// <summary>
/// The helper's side of one conversation: greet, take a single request, report, finish. A closed
/// connection counts as cancel, so the helper never keeps working for an app that is gone.
/// </summary>
public sealed class HelperSession(MessageChannel channel, IHelperOperations operations)
{
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);

    public async Task RunAsync()
    {
        HelperMessage request;
        using (var timeout = new CancellationTokenSource(RequestTimeout))
        {
            if (await channel.ReadAsync(timeout.Token).ConfigureAwait(false) is not HelloMessage hello) throw new ProtocolException("A greeting was expected.");
            await channel.WriteAsync(new HelloMessage(HelloMessage.CurrentProtocol, hello.Nonce), timeout.Token).ConfigureAwait(false);
            if (hello.Protocol != HelloMessage.CurrentProtocol) return;
            request = await channel.ReadAsync(timeout.Token).ConfigureAwait(false) ?? throw new ProtocolException("A request was expected.");
        }

        using var cancel = new CancellationTokenSource();
        using var stopListening = new CancellationTokenSource();
        var listener = ListenForCancelAsync(cancel, stopListening.Token);
        var outbox = new Outbox(channel);
        var pump = outbox.PumpAsync();
        HelperMessage result = request switch
        {
            InstallMessage m => new InstallResultMessage(await operations.InstallAsync(m.Request, outbox, cancel.Token).ConfigureAwait(false)),
            BackupMessage m => new BackupResultMessage(await operations.BackUpAsync(m.AllThirdParty, m.PublishedNames, cancel.Token).ConfigureAwait(false)),
            RestoreMessage m => new RestoreResultMessage(await operations.RestoreAsync(m.BackupId, m.PublishedNames, cancel.Token).ConfigureAwait(false)),
            _ => throw new ProtocolException("That request is not allowed."),
        };

        outbox.Complete();
        await pump.ConfigureAwait(false);
        try
        {
            await channel.WriteAsync(result, CancellationToken.None).ConfigureAwait(false);
        }
        catch (IOException)
        {
            // The app closed. The work is done and there is nobody left to tell.
        }

        await stopListening.CancelAsync().ConfigureAwait(false);
        await listener.ConfigureAwait(false);
    }

    private async Task ListenForCancelAsync(CancellationTokenSource cancel, CancellationToken stop)
    {
        try
        {
            // Cancel is the only message allowed now. Anything else also stops the work.
            await channel.ReadAsync(stop).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ProtocolException or OperationCanceledException)
        {
            if (stop.IsCancellationRequested) return;
        }

        await cancel.CancelAsync().ConfigureAwait(false);
    }

    /// <summary>Sends progress in order without ever making an installation wait for the app.</summary>
    private sealed class Outbox(MessageChannel channel) : IInstallProgressSink
    {
        private readonly Channel<HelperMessage> _queue = Channel.CreateUnbounded<HelperMessage>(new() { SingleReader = true });
        private PackageProgress? _last;

        public void Stage(InstallStage stage) => _queue.Writer.TryWrite(new StageMessage(stage));

        public void Package(PackageProgress progress)
        {
            if (progress == _last) return;
            _last = progress;
            _queue.Writer.TryWrite(new ProgressMessage(progress));
        }

        public void Complete() => _queue.Writer.Complete();

        public async Task PumpAsync()
        {
            var connected = true;
            await foreach (var message in _queue.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                if (!connected) continue;
                try { await channel.WriteAsync(message, CancellationToken.None).ConfigureAwait(false); }
                catch (IOException) { connected = false; }
            }
        }
    }
}
