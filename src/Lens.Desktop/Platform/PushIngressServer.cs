using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace Lens.Desktop.Platform;

internal sealed record PushIngestResult(bool Ok, int StatusCode, string Message);

/// Authenticated local push ingress (SID-DACL Named Pipe + optional loopback-only HTTP POST /v1/push).
internal sealed class PushIngressServer : IDisposable
{
    readonly Func<Guid, string?, PushPayload, PushIngestResult> onPush;
    readonly DiagnosticLog diagnostics;
    readonly string pipeName;
    readonly int httpPort;
    readonly CancellationTokenSource cts = new();
    TcpListener? tcp;
    bool disposed;

    public static string PipeNameForCurrentUser()
    {
        var sid = WindowsIdentity.GetCurrent().User?.Value ?? Environment.UserName;
        return $"lens-push-{sid}-{LocalProtection.AppId}";
    }

    public PushIngressServer(int httpPort, DiagnosticLog diagnostics, Func<Guid, string?, PushPayload, PushIngestResult> onPush)
    {
        this.httpPort = httpPort is >= 1024 and <= 65535 ? httpPort : 0;
        this.diagnostics = diagnostics;
        this.onPush = onPush;
        pipeName = PipeNameForCurrentUser();
        _ = PipeLoopAsync(cts.Token);
        if (this.httpPort > 0)
            StartLoopbackHttp(this.httpPort, cts.Token);
    }

    static PipeSecurity BuildCurrentUserAcl()
    {
        var sid = WindowsIdentity.GetCurrent().User ?? throw new InvalidOperationException();
        var sec = new PipeSecurity();
        sec.AddAccessRule(new PipeAccessRule(sid, PipeAccessRights.ReadWrite, AccessControlType.Allow));
        sec.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        return sec;
    }

    async Task PipeLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && !disposed)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = NamedPipeServerStreamAcl.Create(
                    pipeName,
                    PipeDirection.InOut,
                    4,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous,
                    0,
                    0,
                    BuildCurrentUserAcl());
                await pipe.WaitForConnectionAsync(ct);
                var connected = pipe;
                pipe = null;
                _ = HandlePipeClientAsync(connected, ct);
            }
            catch (OperationCanceledException)
            {
                pipe?.Dispose();
                break;
            }
            catch (Exception)
            {
                pipe?.Dispose();
                try
                { await Task.Delay(500, ct); }
                catch (OperationCanceledException) { break; }
            }
        }
    }

    async Task HandlePipeClientAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        try
        {
            await using (pipe)
            {
                using var reader = new StreamReader(pipe, new UTF8Encoding(false), leaveOpen: true);
                using var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true, NewLine = "\n" };
                var line = await reader.ReadLineAsync(ct);
                if (string.IsNullOrWhiteSpace(line) || Encoding.UTF8.GetByteCount(line) > PushPayload.MaxBytes)
                {
                    await writer.WriteLineAsync("{\"ok\":false,\"status\":400,\"message\":\"invalid payload\"}");
                    return;
                }
                var res = DispatchEnvelope(line);
                await writer.WriteLineAsync(JsonSerializer.Serialize(new { ok = res.Ok, status = res.StatusCode, message = res.Message }));
            }
        }
        catch (Exception) { }
    }

    void StartLoopbackHttp(int port, CancellationToken ct)
    {
        try
        {
            tcp = new TcpListener(IPAddress.Loopback, port);
            tcp.Start(8);
            _ = HttpLoopAsync(tcp, ct);
            diagnostics.Record("push", "http_loopback_started");
        }
        catch (Exception)
        {
            diagnostics.Record("push", "http_bind_failed");
        }
    }

    async Task HttpLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && !disposed)
        {
            try
            {
                var client = await listener.AcceptTcpClientAsync(ct);
                _ = HandleHttpClientAsync(client, ct);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception) { }
        }
    }

    async Task HandleHttpClientAsync(TcpClient client, CancellationToken ct)
    {
        try
        {
            using (client)
            {
                client.ReceiveTimeout = 5000;
                client.SendTimeout = 5000;
                await using var stream = client.GetStream();
                var headerText = await ReadHttpHeadersAsync(stream, 8192, ct);
                if (headerText == null)
                    return;
                var lines = headerText.Split("\r\n", StringSplitOptions.None);
                var reqLine = lines[0];
                var parts = reqLine.Split(' ');
                if (parts.Length < 2 || !string.Equals(parts[0], "POST", StringComparison.Ordinal) ||
                    !parts[1].StartsWith("/v1/push", StringComparison.Ordinal))
                {
                    await WriteHttpAsync(stream, 404, "Not Found", "{\"ok\":false}");
                    return;
                }

                string? authToken = null;
                Guid widgetId = Guid.Empty;
                int contentLength = 0;
                for (int i = 1; i < lines.Length; i++)
                {
                    var headerLine = lines[i];
                    if (headerLine.Length == 0)
                        break;
                    var colon = headerLine.IndexOf(':');
                    if (colon <= 0)
                        continue;
                    var key = headerLine[..colon].Trim();
                    var val = headerLine[(colon + 1)..].Trim();
                    if (key.Equals("Authorization", StringComparison.OrdinalIgnoreCase) && val.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                        authToken = val[7..].Trim();
                    else if (key.Equals("X-Lens-Widget", StringComparison.OrdinalIgnoreCase))
                        _ = Guid.TryParse(val, out widgetId);
                    else if (key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                        _ = int.TryParse(val, out contentLength);
                }

                if (contentLength is <= 0 or > PushPayload.MaxBytes)
                {
                    await WriteHttpAsync(stream, 413, "Payload Too Large", "{\"ok\":false,\"message\":\"max 64KB\"}");
                    return;
                }
                var bodyBytes = new byte[contentLength];
                int readTotal = 0;
                while (readTotal < contentLength)
                {
                    var r = await stream.ReadAsync(bodyBytes.AsMemory(readTotal, contentLength - readTotal), ct);
                    if (r == 0)
                        break;
                    readTotal += r;
                }
                var json = Encoding.UTF8.GetString(bodyBytes, 0, readTotal);
                var payload = JsonSerializer.Deserialize<PushPayload>(json, Wire.Json);
                if (payload == null || !payload.Valid() || widgetId == Guid.Empty)
                {
                    await WriteHttpAsync(stream, 400, "Bad Request", "{\"ok\":false,\"message\":\"invalid payload or X-Lens-Widget\"}");
                    return;
                }
                var res = onPush(widgetId, authToken, payload);
                await WriteHttpAsync(stream, res.StatusCode, res.Ok ? "OK" : "Error",
                    JsonSerializer.Serialize(new { ok = res.Ok, message = res.Message }));
            }
        }
        catch (Exception) { }
    }

    static async Task<string?> ReadHttpHeadersAsync(NetworkStream stream, int maxBytes, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        var one = new byte[1];
        int match = 0;
        while (ms.Length < maxBytes)
        {
            var r = await stream.ReadAsync(one.AsMemory(0, 1), ct);
            if (r == 0)
                return null;
            ms.WriteByte(one[0]);
            if ((match == 0 && one[0] == '\r') ||
                (match == 1 && one[0] == '\n') ||
                (match == 2 && one[0] == '\r') ||
                (match == 3 && one[0] == '\n'))
            {
                match++;
                if (match == 4)
                    return Encoding.ASCII.GetString(ms.ToArray());
            }
            else
                match = one[0] == '\r' ? 1 : 0;
        }
        return null;
    }

    PushIngestResult DispatchEnvelope(string line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line, new JsonDocumentOptions { MaxDepth = 8 });
            var root = doc.RootElement;
            if (!root.TryGetProperty("widgetId", out var widEl) || !Guid.TryParse(widEl.GetString(), out var wid))
                return new(false, 400, "missing widgetId");
            var token = root.TryGetProperty("token", out var tokEl) ? tokEl.GetString() : null;
            if (!root.TryGetProperty("payload", out var payEl))
                return new(false, 400, "missing payload");
            var payload = payEl.Deserialize<PushPayload>(Wire.Json);
            if (payload == null || !payload.Valid())
                return new(false, 400, "invalid payload");
            return onPush(wid, token, payload);
        }
        catch (JsonException)
        {
            return new(false, 400, "invalid json");
        }
    }

    static async Task WriteHttpAsync(NetworkStream stream, int code, string reason, string json)
    {
        var bodyBytes = Encoding.UTF8.GetBytes(json);
        var head = $"HTTP/1.1 {code} {reason}\r\nContent-Type: application/json\r\nContent-Length: {bodyBytes.Length}\r\nConnection: close\r\n\r\n";
        var headBytes = Encoding.ASCII.GetBytes(head);
        await stream.WriteAsync(headBytes);
        await stream.WriteAsync(bodyBytes);
        await stream.FlushAsync();
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        cts.Cancel();
        try
        { tcp?.Stop(); }
        catch (Exception) { }
        cts.Dispose();
    }
}
