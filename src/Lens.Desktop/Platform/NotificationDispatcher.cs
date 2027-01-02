using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;

namespace Lens.Desktop.Platform;

/// Async background notification worker supporting ntfy, Discord/Slack/Telegram webhooks, and Apprise URLs.
/// Never blocks the UI thread and enforces SSRF blocking by default.
internal sealed class NotificationDispatcher : IDisposable
{
    readonly DiagnosticLog diagnostics;
    readonly HttpClient publicClient;
    readonly HttpClient privateClient;
    readonly Channel<(NotificationChannelConfig Config, NotificationMessage Message)> queue =
        Channel.CreateBounded<(NotificationChannelConfig, NotificationMessage)>(new BoundedChannelOptions(128)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true
        });
    readonly CancellationTokenSource cts = new();
    bool disposed;

    public NotificationDispatcher(DiagnosticLog diagnostics)
    {
        this.diagnostics = diagnostics;
        publicClient = CreateClient(allowPrivate: false);
        privateClient = CreateClient(allowPrivate: true);
        _ = RunLoopAsync(cts.Token);
    }

    static HttpClient CreateClient(bool allowPrivate)
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            Credentials = null,
            PreAuthenticate = false,
            ConnectTimeout = TimeSpan.FromSeconds(5),
            ConnectCallback = async (context, token) =>
            {
                var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, token);
                if (addresses.Length == 0)
                    throw new HttpRequestException("Host not found");
                if (!allowPrivate && addresses.Any(FeedParser.IsPrivateOrLocalAddress))
                    throw new InvalidOperationException("SSRF blocked");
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
        return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(8) };
    }

    public void Enqueue(NotificationChannelConfig config, NotificationMessage message)
    {
        if (disposed || !config.Enabled || !config.Valid() || config.Kind == NotificationChannelKind.WindowsToast)
            return;
        _ = queue.Writer.TryWrite((config, message));
    }

    async Task RunLoopAsync(CancellationToken ct)
    {
        try
        {
            await foreach (var (cfg, msg) in queue.Reader.ReadAllAsync(ct))
                await SendWithRetryAsync(cfg, msg, ct);
        }
        catch (OperationCanceledException) { }
    }

    async Task SendWithRetryAsync(NotificationChannelConfig cfg, NotificationMessage msg, CancellationToken ct)
    {
        var effectiveKind = cfg.Kind;
        var endpoint = cfg.EndpointUrl;
        var secretHeader = cfg.SecretHeader;
        if (cfg.Kind == NotificationChannelKind.Apprise)
        {
            if (!AppriseParser.TryResolve(cfg.EndpointUrl, out effectiveKind, out endpoint, out var appriseSecret, out _))
            {
                diagnostics.Record("notify", "invalid_apprise");
                return;
            }
            if (string.IsNullOrEmpty(secretHeader))
                secretHeader = appriseSecret;
        }
        if (!Wire.IsWeb(endpoint))
            return;
        var uri = new Uri(endpoint);
        if (!cfg.AllowPrivate && FeedParser.IsLocalHostname(uri.Host))
        {
            diagnostics.Record("notify", "ssrf_blocked");
            return;
        }

        var (contentType, body) = AppriseParser.FormatPayload(cfg, effectiveKind, msg);
        var client = cfg.AllowPrivate ? privateClient : publicClient;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, uri)
                {
                    Content = new StringContent(body, Encoding.UTF8, contentType)
                };
                if (!string.IsNullOrWhiteSpace(secretHeader))
                {
                    var colon = secretHeader.IndexOf(':');
                    if (colon > 0 && colon < secretHeader.Length - 1 && !secretHeader[..colon].Contains(' '))
                        req.Headers.TryAddWithoutValidation(secretHeader[..colon].Trim(), secretHeader[(colon + 1)..].Trim());
                    else
                        req.Headers.TryAddWithoutValidation("Authorization", secretHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) || secretHeader.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase)
                            ? secretHeader
                            : "Bearer " + secretHeader);
                }
                if (effectiveKind == NotificationChannelKind.Ntfy)
                {
                    req.Headers.TryAddWithoutValidation("Title", msg.WidgetName);
                    req.Headers.TryAddWithoutValidation("Priority", msg.Silent ? "2" : "3");
                }
                using var res = await client.SendAsync(req, ct);
                diagnostics.Record("notify", res.IsSuccessStatusCode ? "sent" : $"http_{(int)res.StatusCode}");
                if (res.IsSuccessStatusCode || (int)res.StatusCode is >= 400 and < 500)
                    return;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception)
            {
                diagnostics.Record("notify", "send_failed");
            }
            try
            { await Task.Delay(1500 * (attempt + 1), ct); }
            catch (OperationCanceledException) { return; }
        }
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        cts.Cancel();
        queue.Writer.TryComplete();
        publicClient.Dispose();
        privateClient.Dispose();
        cts.Dispose();
    }
}
