using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;

namespace Lens.Desktop.Browser;

internal sealed class FeedFetcher : IDisposable
{
    const int MaxRedirects = 3;
    const int MaxDurationSamples = 50;
    readonly DiagnosticLog? diagnostics;
    readonly SemaphoreSlim capacity = new(4, 4);
    readonly HttpClient publicClient;
    readonly HttpClient privateClient;
    readonly Queue<int> durationsMs = new();
    readonly object cacheGate = new();
    readonly Dictionary<Guid, (string Url, string? ETag, string? LastModified)> validators = [];
    bool disposed;

    public int Refreshes { get; private set; }
    public int NotModifiedHits { get; private set; }
    public int[] RefreshDurationsMs() => durationsMs.ToArray();

    public void ClearCache(Guid widgetId)
    {
        lock (cacheGate)
            validators.Remove(widgetId);
    }

    public FeedFetcher(DiagnosticLog? diagnostics = null)
    {
        this.diagnostics = diagnostics;
        publicClient = CreateClient(allowPrivate: false);
        privateClient = CreateClient(allowPrivate: true);
    }

    static HttpClient CreateClient(bool allowPrivate)
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            Credentials = null,
            PreAuthenticate = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            ConnectTimeout = TimeSpan.FromSeconds(6),
            ConnectCallback = async (context, token) =>
            {
                var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, token);
                if (addresses.Length == 0)
                    throw new NetworkFailure("호스트 주소를 찾을 수 없습니다.");
                if (!allowPrivate && addresses.Any(FeedParser.IsPrivateOrLocalAddress))
                    throw new LensException("로컬·사설망 주소는 보안상 차단됩니다. 설정에서 ‘로컬 · 사설망 피드 허용’을 켜면 사용할 수 있습니다.");
                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await socket.ConnectAsync(addresses, context.DnsEndPoint.Port, token);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            }
        };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "lens-widgets/0.3");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/json, application/rss+xml, application/atom+xml, application/xml, text/xml;q=0.9");
        return client;
    }

    void RecordDuration(long ms)
    {
        durationsMs.Enqueue((int)Math.Clamp(ms, 0, 600_000));
        while (durationsMs.Count > MaxDurationSamples)
            durationsMs.Dequeue();
    }

    public async Task<FeedParseResult> TestAsync(string url, SourceKind source, FeedSource? feed, int limit, bool allowPrivate, CancellationToken cancellation = default)
    {
        try
        {
            var body = await DownloadAsync(url, allowPrivate, cancellation);
            return source == SourceKind.Json
                ? FeedParser.ParseJson(body, feed?.Pointer ?? "", feed?.Fields ?? "", limit)
                : FeedParser.ParseSyndication(body, limit);
        }
        catch (AuthRequiredException ex) { return new(null, ex.Message, ErrorKind.AuthRequired); }
        catch (NetworkFailure ex) { return new(null, ex.Message, ErrorKind.Network); }
        catch (LensException ex) { return new(null, ex.Message, ErrorKind.TargetMissing); }
        catch (TaskCanceledException) when (!cancellation.IsCancellationRequested) { return new(null, "피드 응답 시간이 초과됐습니다.", ErrorKind.Network); }
        catch (HttpRequestException) { return new(null, "피드 서버에 연결하지 못했습니다.", ErrorKind.Network); }
    }

    public async Task<Refresh> RefreshAsync(Widget widget, bool allowPrivate, CancellationToken cancellation = default)
    {
        if (disposed)
            return new(widget.Id, null, "앱이 종료 중입니다.", FailureKind: ErrorKind.TargetMissing);
        var clock = Stopwatch.StartNew();
        bool acquired = false;
        try
        {
            await capacity.WaitAsync(cancellation);
            acquired = true;
            if (disposed)
                return new(widget.Id, null, "앱이 종료 중입니다.", FailureKind: ErrorKind.TargetMissing);
            Refreshes++;
            (string Url, string? ETag, string? LastModified)? cached;
            lock (cacheGate)
                cached = validators.TryGetValue(widget.Id, out var entry) && entry.Url == widget.Url ? entry : null;
            var (body, notModified, etag, lastMod) = await DownloadConditionalAsync(
                widget.Url, allowPrivate, cached?.ETag, cached?.LastModified, cancellation);
            if (etag != null || lastMod != null)
            {
                lock (cacheGate)
                    validators[widget.Id] = (widget.Url, etag ?? cached?.ETag, lastMod ?? cached?.LastModified);
            }
            if (notModified)
            {
                NotModifiedHits++;
                return new(widget.Id, null, "", NotModified: true);
            }
            var parsed = widget.Source == SourceKind.Json
                ? FeedParser.ParseJson(body, widget.Feed?.Pointer ?? "", widget.Feed?.Fields ?? "", widget.Limit)
                : FeedParser.ParseSyndication(body, widget.Limit);
            if (parsed.Reading == null || !parsed.Reading.Valid())
            {
                diagnostics?.Record("feed", parsed.Kind.ToString());
                return new(widget.Id, null, parsed.Error.Length > 0 ? parsed.Error : "피드 응답을 해석하지 못했습니다.", FailureKind: parsed.Kind);
            }
            if (!Comparison.Compatible(widget, parsed.Reading))
            {
                diagnostics?.Record("feed", nameof(ErrorKind.SchemaChanged));
                return new(widget.Id, null, "피드의 구조나 열 구성이 달라졌습니다.", FailureKind: ErrorKind.SchemaChanged);
            }
            var snap = new Snapshot(parsed.Reading, [], [], [], DateTimeOffset.UtcNow);
            return new(widget.Id, snap, "");
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            return new(widget.Id, null, "", FailureKind: ErrorKind.None);
        }
        catch (Exception ex)
        {
            var transient = ex is NetworkFailure or HttpRequestException or TimeoutException or TaskCanceledException;
            var kind = ex is AuthRequiredException ? ErrorKind.AuthRequired :
                transient ? ErrorKind.Network : ErrorKind.TargetMissing;
            diagnostics?.Record("feed", kind.ToString());
            var msg = ex switch
            {
                LensException or NetworkFailure or AuthRequiredException => ex.Message,
                TaskCanceledException or TimeoutException => "피드 응답 시간이 초과됐습니다. 잠시 후 다시 시도합니다.",
                _ => "피드 서버에 연결하지 못했습니다. 잠시 후 다시 시도합니다."
            };
            return new(widget.Id, null, msg, Transient: transient, FailureKind: kind);
        }
        finally
        {
            RecordDuration(clock.ElapsedMilliseconds);
            if (acquired)
                capacity.Release();
        }
    }

    async Task<string> DownloadAsync(string url, bool allowPrivate, CancellationToken cancellation)
    {
        var (body, _, _, _) = await DownloadConditionalAsync(url, allowPrivate, null, null, cancellation);
        return body;
    }

    async Task<(string Body, bool NotModified, string? ETag, string? LastModified)> DownloadConditionalAsync(
        string url, bool allowPrivate, string? etag, string? lastModified, CancellationToken cancellation)
    {
        var current = url;
        var client = allowPrivate ? privateClient : publicClient;
        for (int hop = 0; hop <= MaxRedirects; hop++)
        {
            if (!Wire.IsWeb(current))
                throw new LensException("http 또는 https 웹 주소를 입력하세요.");
            var uri = new Uri(current);
            if (!allowPrivate && FeedParser.IsLocalHostname(uri.Host))
                throw new LensException("로컬·사설망 주소는 보안상 차단됩니다. 설정에서 ‘로컬 · 사설망 피드 허용’을 켜면 사용할 수 있습니다.");
            using var req = new HttpRequestMessage(HttpMethod.Get, uri);
            if (hop == 0)
            {
                if (!string.IsNullOrEmpty(etag))
                    req.Headers.TryAddWithoutValidation("If-None-Match", etag);
                if (!string.IsNullOrEmpty(lastModified))
                    req.Headers.TryAddWithoutValidation("If-Modified-Since", lastModified);
            }
            using var res = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancellation);
            var code = (int)res.StatusCode;
            if (code == 304)
            {
                var nextEtag = res.Headers.ETag?.Tag;
                var nextLastMod = res.Content.Headers.LastModified?.ToString("R");
                return ("", true, nextEtag, nextLastMod);
            }
            if (code is 301 or 302 or 303 or 307 or 308 && res.Headers.Location is { } loc)
            {
                if (hop == MaxRedirects)
                    throw new LensException("리다이렉트 횟수가 너무 많습니다.");
                var next = loc.IsAbsoluteUri ? loc : new Uri(uri, loc);
                current = next.AbsoluteUri;
                continue;
            }
            if (code is 401 or 403)
                throw new AuthRequiredException("접근 권한 또는 인증이 필요한 피드입니다.");
            if (code is 408 or 429 or >= 500)
                throw new NetworkFailure("피드 서버가 일시적으로 응답하지 않습니다. 잠시 후 다시 시도합니다.");
            if (!res.IsSuccessStatusCode)
                throw new LensException($"피드를 불러오지 못했습니다 (HTTP {code}).");
            if (res.Content.Headers.ContentLength > FeedParser.MaxResponseBytes)
                throw new LensException("피드 응답 크기가 1MB를 초과합니다.");
            await using var stream = await res.Content.ReadAsStreamAsync(cancellation);
            using var buffer = new MemoryStream();
            var chunk = new byte[16384];
            int total = 0;
            while (true)
            {
                int read = await stream.ReadAsync(chunk, cancellation);
                if (read == 0)
                    break;
                total += read;
                if (total > FeedParser.MaxResponseBytes)
                    throw new LensException("피드 응답 크기가 1MB를 초과합니다.");
                buffer.Write(chunk, 0, read);
            }
            var resEtag = res.Headers.ETag?.Tag;
            var resLastMod = res.Content.Headers.LastModified?.ToString("R");
            return (Encoding.UTF8.GetString(buffer.ToArray()), false, resEtag, resLastMod);
        }
        throw new LensException("피드 주소를 확인할 수 없습니다.");
    }

    public void Dispose()
    {
        disposed = true;
        publicClient.Dispose();
        privateClient.Dispose();
        capacity.Dispose();
    }
}
