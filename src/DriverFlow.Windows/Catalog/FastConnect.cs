using System.Net;
using System.Net.Sockets;

namespace DriverFlow.Windows.Catalog;

/// <summary>
/// Connects the way browsers do. A server often has an IPv6 and an IPv4 address, and on many networks one of
/// them never answers. The next address is therefore tried after a moment, and the first that answers is used.
/// </summary>
internal static class FastConnect
{
    private static readonly TimeSpan HeadStart = TimeSpan.FromMilliseconds(400);

    public static async ValueTask<Stream> OpenAsync(DnsEndPoint target, CancellationToken token)
    {
        var addresses = await Dns.GetHostAddressesAsync(target.Host, token).ConfigureAwait(false);
        return await RaceAsync(Alternate(addresses), async (address, stop) =>
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, target.Port), stop).ConfigureAwait(false);
                return (Stream)new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }, HeadStart, token).ConfigureAwait(false);
    }

    /// <summary>Keeps the system's order but switches between address types, so that the second try is of the other type.</summary>
    internal static IReadOnlyList<IPAddress> Alternate(IReadOnlyList<IPAddress> addresses)
    {
        if (addresses.Count == 0) return [];
        var first = addresses.Where(a => a.AddressFamily == addresses[0].AddressFamily).ToList();
        var other = addresses.Where(a => a.AddressFamily != addresses[0].AddressFamily).ToList();
        return [.. Enumerable.Range(0, Math.Max(first.Count, other.Count)).SelectMany(i => first.Skip(i).Take(1).Concat(other.Skip(i).Take(1)))];
    }

    internal static async Task<T> RaceAsync<T>(IReadOnlyList<IPAddress> addresses, Func<IPAddress, CancellationToken, Task<T>> connect, TimeSpan headStart, CancellationToken token) where T : IDisposable
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var running = new List<Task<T>>();
        Exception? last = null;
        try
        {
            for (var next = 0; next < addresses.Count || running.Count > 0;)
            {
                if (next < addresses.Count) running.Add(connect(addresses[next++], stop.Token));
                // Wait for an answer, but not long while there is another address to try.
                Task pause = next < addresses.Count ? Task.Delay(headStart, stop.Token) : Task.Delay(Timeout.Infinite, stop.Token);
                var done = await Task.WhenAny(running.Cast<Task>().Append(pause)).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (done == pause) continue;
                var attempt = (Task<T>)done;
                running.Remove(attempt);
                if (attempt.IsCompletedSuccessfully) return attempt.Result;
                last = attempt.Exception?.InnerException ?? last;
            }

            throw last ?? new SocketException((int)SocketError.HostNotFound);
        }
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);
            // A slower address may still connect. Nobody needs that connection.
            foreach (var late in running) _ = late.ContinueWith(t => { if (t.IsCompletedSuccessfully) t.Result.Dispose(); else _ = t.Exception; }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }
}
