using System.Text;

namespace Lens.Desktop.Browser;

internal sealed record ObservedJsonEntry(string Url, string Body, DateTimeOffset ObservedAt);

/// Passive GET JSON response ring buffer attached ONLY to interactive BrowserWindow.
/// Never attached to background Renderer. Drops any request carrying auth/cookie/CSRF headers or secret query params.
internal sealed class JsonTrafficObserver : IDisposable
{
    const int MaxEntries = 20;
    const int MaxTotalBytes = 4 * 1024 * 1024;
    static readonly TimeSpan EntryTtl = TimeSpan.FromSeconds(60);

    readonly object gate = new();
    readonly List<ObservedJsonEntry> entries = [];
    CoreWebView2? attached;
    int totalBytes;
    bool disposed;

    public void Attach(CoreWebView2 web)
    {
        Detach();
        attached = web;
        web.WebResourceResponseReceived += OnResponseReceived;
    }

    public void Detach()
    {
        if (attached == null)
            return;
        try
        {
            attached.WebResourceResponseReceived -= OnResponseReceived;
        }
        catch (Exception) { }
        attached = null;
    }

    public void Clear()
    {
        lock (gate)
        {
            entries.Clear();
            totalBytes = 0;
        }
    }

    public ObservedJsonEntry[] Snapshot()
    {
        lock (gate)
        {
            PruneLocked(DateTimeOffset.UtcNow);
            return entries.AsEnumerable().Reverse().ToArray();
        }
    }

    void OnResponseReceived(object? sender, CoreWebView2WebResourceResponseReceivedEventArgs e)
    {
        if (disposed)
            return;
        try
        {
            var req = e.Request;
            var res = e.Response;
            if (req == null || res == null)
                return;
            if (!string.Equals(req.Method, "GET", StringComparison.OrdinalIgnoreCase))
                return;
            if (res.StatusCode is < 200 or >= 300)
                return;
            var url = req.Uri;
            if (!Wire.IsWeb(url))
                return;
            var contentType = res.Headers.Contains("Content-Type") ? res.Headers.GetHeader("Content-Type") : "";
            if (!contentType.Contains("json", StringComparison.OrdinalIgnoreCase))
                return;
            if (res.Headers.Contains("Content-Length") &&
                long.TryParse(res.Headers.GetHeader("Content-Length"), out var cl) &&
                cl > JsonMatcher.MaxBodyBytes)
                return;

            var reqHeaders = req.Headers.Select(h => new KeyValuePair<string, string>(h.Key, h.Value)).ToArray();
            if (JsonMatcher.IsSensitiveRequest(url, reqHeaders))
                return;

            _ = CaptureBodyAsync(url, res);
        }
        catch (Exception) { }
    }

    async Task CaptureBodyAsync(string url, CoreWebView2WebResourceResponseView res)
    {
        try
        {
            await using var stream = await res.GetContentAsync();
            if (stream == null || disposed)
                return;
            using var ms = new MemoryStream();
            var buf = new byte[16384];
            int total = 0;
            while (true)
            {
                int read = await stream.ReadAsync(buf);
                if (read == 0)
                    break;
                total += read;
                if (total > JsonMatcher.MaxBodyBytes)
                    return;
                ms.Write(buf, 0, read);
            }
            var body = Encoding.UTF8.GetString(ms.ToArray());
            if (string.IsNullOrWhiteSpace(body))
                return;
            lock (gate)
            {
                var now = DateTimeOffset.UtcNow;
                PruneLocked(now);
                entries.RemoveAll(x => string.Equals(x.Url, url, StringComparison.Ordinal));
                var bytes = Encoding.UTF8.GetByteCount(body);
                entries.Add(new ObservedJsonEntry(url, body, now));
                totalBytes += bytes;
                while ((entries.Count > MaxEntries || totalBytes > MaxTotalBytes) && entries.Count > 0)
                {
                    totalBytes -= Encoding.UTF8.GetByteCount(entries[0].Body);
                    entries.RemoveAt(0);
                }
            }
        }
        catch (Exception) { }
    }

    void PruneLocked(DateTimeOffset now)
    {
        for (int i = entries.Count - 1; i >= 0; i--)
        {
            if (now - entries[i].ObservedAt > EntryTtl)
            {
                totalBytes -= Encoding.UTF8.GetByteCount(entries[i].Body);
                entries.RemoveAt(i);
            }
        }
        if (totalBytes < 0)
            totalBytes = 0;
    }

    public void Dispose()
    {
        disposed = true;
        Detach();
        Clear();
    }
}
