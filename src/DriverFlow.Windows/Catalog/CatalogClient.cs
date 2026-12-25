using System.Net;
using System.Security.Cryptography;
using DriverFlow.Core.Catalog;
using DriverFlow.Core.Installation;
using DriverFlow.Windows.Storage;

namespace DriverFlow.Windows.Catalog;

/// <summary>The part of the catalog that only the elevated helper uses.</summary>
public interface ICatalogDownloads : ICatalogClient
{
    Task<IReadOnlyList<CatalogFile>> GetFilesAsync(Guid id, CancellationToken token);

    /// <summary>Writes the file and returns true only when its checksum is the one the catalog gave.</summary>
    Task<bool> DownloadAsync(CatalogFile file, Stream destination, Action<StepProgress> progress, CancellationToken token);
}

/// <summary>
/// Talks to Microsoft's Update Catalog over HTTPS and to nothing else. Requests carry hardware model IDs
/// or package IDs only.
/// </summary>
public sealed class CatalogClient : ICatalogDownloads, IDisposable
{
    private const long MaxDownload = 4L * 1024 * 1024 * 1024;
    private static readonly TimeSpan KeepSearches = TimeSpan.FromHours(12);

    // A package never changes once it is published. A newer one gets an entry of its own.
    private static readonly TimeSpan KeepDetails = TimeSpan.FromDays(30);
    // The site answers about a hundred lookups quickly and then turns most of them away for a few minutes.
    // Going on slowly works as long as it still answers now and then.
    private static readonly TimeSpan FastGap = TimeSpan.FromMilliseconds(150);
    private static readonly TimeSpan SlowGap = TimeSpan.FromMilliseconds(1500);
    private static readonly TimeSpan SlowestGap = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan[] BusyPauses = [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(30)];

    private static readonly TimeSpan[] DownloadPauses = [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10)];
    private static readonly TimeSpan LongestSilence = TimeSpan.FromSeconds(30);

    // Without a single answer for this long the rest is left for the next scan.
    private static readonly TimeSpan GiveUpAfter = TimeSpan.FromSeconds(60);
    private static readonly string[] DownloadHosts = [".windowsupdate.com", ".update.microsoft.com", ".delivery.mp.microsoft.com"];

    private readonly HttpClient _http;
    private readonly ICatalogCache? _cache;
    private readonly Func<TimeSpan, CancellationToken, Task> _wait;
    private readonly TimeProvider _time;
    private readonly Lock _gate = new();
    private DateTime _nextTurn;
    private TimeSpan _gap = FastGap;
    private DateTime? _busySince;

    /// <param name="cache">Left out in the elevated helper, which always asks again.</param>
    public CatalogClient(ICatalogCache? cache = null) : this(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.All,
        MaxConnectionsPerServer = 4,
        UseCookies = false,
        ConnectTimeout = TimeSpan.FromSeconds(15),
        ConnectCallback = (context, token) => FastConnect.OpenAsync(context.DnsEndPoint, token),
    }, cache: cache) { }

    internal CatalogClient(HttpMessageHandler handler, Func<TimeSpan, CancellationToken, Task>? wait = null, ICatalogCache? cache = null, TimeProvider? time = null)
    {
        (_wait, _cache, _time) = (wait ?? Task.Delay, cache, time ?? TimeProvider.System);
        _http = new(handler)
        {
            BaseAddress = new Uri("https://www.catalog.update.microsoft.com/"),
            MaxResponseContentBufferSize = 8 * 1024 * 1024,
            Timeout = TimeSpan.FromSeconds(40),
            DefaultRequestHeaders = { { "User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) DriverFlow" } },
        };
    }

    public async Task<IReadOnlyList<CatalogRow>> SearchAsync(string hardwareId, CancellationToken token) =>
        await PageAsync("Search.aspx?q=" + Uri.EscapeDataString(hardwareId), CatalogPage.ParseSearch, KeepSearches, token).ConfigureAwait(false);

    public async Task<CatalogDetails> GetDetailsAsync(Guid id, CancellationToken token) =>
        await PageAsync($"ScopedViewInline.aspx?updateid={id:D}", page => CatalogPage.ParseDetails(id, page), KeepDetails, token).ConfigureAwait(false);

    public Task<IReadOnlyList<CatalogFile>> GetFilesAsync(Guid id, CancellationToken token) => AskAsync(async () =>
    {
        using var form = new FormUrlEncodedContent([new("updateIDs", $$"""[{"size":0,"languages":"","uidInfo":"{{id:D}}","updateID":"{{id:D}}"}]""")]);
        using var response = await _http.PostAsync(new Uri("DownloadDialog.aspx", UriKind.Relative), form, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var page = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
        return page.Contains("downloadInformation[0]", StringComparison.Ordinal) ? CatalogPage.ParseDownload(page) : throw new CatalogBusyException();
    }, token);

    public async Task<bool> DownloadAsync(CatalogFile file, Stream destination, Action<StepProgress> progress, CancellationToken token)
    {
        if (!IsMicrosoftDownload(file.Url)) return false;
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await DownloadOnceAsync(file, destination, progress, token).ConfigureAwait(false);
            }
            catch (Exception ex) when (!token.IsCancellationRequested && IsConnectionProblem(ex))
            {
                if (attempt == DownloadPauses.Length) throw new HttpRequestException("The download server did not answer.", ex);
                await _wait(DownloadPauses[attempt], token).ConfigureAwait(false);
                destination.SetLength(0);
            }
        }
    }

    private async Task<bool> DownloadOnceAsync(CatalogFile file, Stream destination, Action<StepProgress> progress, CancellationToken token)
    {
        // Large drivers take long, so there is a limit on silence and none on the whole download.
        using var silence = CancellationTokenSource.CreateLinkedTokenSource(token);
        silence.CancelAfter(LongestSilence);
        using var request = new HttpRequestMessage(HttpMethod.Get, file.Url);
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, silence.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var total = response.Content.Headers.ContentLength;
        await using var source = await response.Content.ReadAsStreamAsync(silence.Token).ConfigureAwait(false);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[128 * 1024];
        long done = 0, shown = 0;
        int read;
        void Show() => progress(new(total > 0 ? (int)(done * 100 / total) : null, done, total));
        Show();
        while ((read = await source.ReadAsync(buffer, silence.Token).ConfigureAwait(false)) > 0)
        {
            silence.CancelAfter(LongestSilence);
            if ((done += read) > MaxDownload) return false;
            hash.AppendData(buffer, 0, read);
            await destination.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
            // Often enough to look alive, without a message for every block.
            if (Environment.TickCount64 - shown < 100) continue;
            shown = Environment.TickCount64;
            Show();
        }

        Show();
        await destination.FlushAsync(token).ConfigureAwait(false);
        // A connection that ends early leaves a short file. That is worth another try, unlike a wrong checksum.
        if (total is { } expected && done < expected) throw new HttpIOException(HttpRequestError.ResponseEnded);
        return CryptographicOperations.FixedTimeEquals(hash.GetHashAndReset(), file.Sha256);
    }

    // .NET reports its own time limits as a cancellation. The person cancelled only when the token says so.
    private static bool IsConnectionProblem(Exception ex) => ex is HttpRequestException or HttpIOException or OperationCanceledException or System.Net.Sockets.SocketException;

    internal static bool IsMicrosoftDownload(Uri url) =>
        url is { IsAbsoluteUri: true, Scheme: "https", IsDefaultPort: true, UserInfo: "" }
        && DownloadHosts.Any(h => url.IdnHost.EndsWith(h, StringComparison.OrdinalIgnoreCase));

    private async Task<T> PageAsync<T>(string address, Func<string, T> read, TimeSpan keep, CancellationToken token) where T : class
    {
        if (_cache?.Get<T>(address, keep) is { } kept) return kept;
        var answer = await AskAsync(async () => read(await _http.GetStringAsync(new Uri(address, UriKind.Relative), token).ConfigureAwait(false)), token).ConfigureAwait(false);
        _cache?.Put(address, answer);
        return answer;
    }

    /// <summary>Waits for a turn, asks, and asks again when the site is busy or the connection failed.</summary>
    private async Task<T> AskAsync<T>(Func<Task<T>> ask, CancellationToken token)
    {
        for (var attempt = 0; ; attempt++)
        {
            await TakeTurnAsync(token).ConfigureAwait(false);
            try
            {
                var answer = await ask().ConfigureAwait(false);
                lock (_gate) _busySince = null;
                return answer;
            }
            catch (Exception ex) when (attempt < BusyPauses.Length && IsBusy(ex))
            {
                lock (_gate)
                {
                    var now = Now;
                    if (now - (_busySince ??= now) >= GiveUpAfter) throw new CatalogBusyException();
                    _gap = _gap < SlowGap ? SlowGap : _gap + TimeSpan.FromMilliseconds(500) is var slower && slower < SlowestGap ? slower : SlowestGap;
                    _nextTurn = Later(_nextTurn, Now + BusyPauses[attempt]);
                }
            }
            catch (Exception ex) when (!token.IsCancellationRequested && !IsBusy(ex) && IsConnectionProblem(ex))
            {
                // A lost connection gets one more try. Waiting longer would only hide that the PC is offline.
                if (attempt > 0) throw new HttpRequestException("The catalog did not answer.", ex);
                lock (_gate) _nextTurn = Later(_nextTurn, Now + TimeSpan.FromSeconds(2));
            }
        }
    }

    private static bool IsBusy(Exception ex) =>
        ex is CatalogBusyException or HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable };

    // Requests start one after another with a short gap, and a pause applies to all of them.
    private Task TakeTurnAsync(CancellationToken token)
    {
        TimeSpan wait;
        lock (_gate)
        {
            var now = Now;
            var turn = Later(now, _nextTurn);
            _nextTurn = turn + _gap;
            wait = turn - now;
        }

        return wait > TimeSpan.Zero ? _wait(wait, token) : Task.CompletedTask;
    }

    private DateTime Now => _time.GetUtcNow().UtcDateTime;
    private static DateTime Later(DateTime a, DateTime b) => a > b ? a : b;

    public void Dispose() => _http.Dispose();
}
