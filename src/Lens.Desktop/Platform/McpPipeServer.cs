using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace Lens.Desktop.Platform;

/// SID-DACL authenticated Windows Named Pipe server hosting read-only MCP JSON-RPC 2.0.
internal sealed class McpPipeServer : IDisposable
{
    readonly McpProtocolHandler handler;
    readonly DiagnosticLog diagnostics;
    readonly string pipeName;
    readonly byte[] expectedTokenBytes;
    readonly CancellationTokenSource cts = new();
    readonly object clientsGate = new();
    readonly List<StreamWriter> clients = [];
    bool disposed;

    public static string PipeNameForCurrentUser()
    {
        var sid = WindowsIdentity.GetCurrent().User?.Value ?? Environment.UserName;
        return $"lens-mcp-{sid}-{LocalProtection.AppId}";
    }

    public static string TokenPath => Path.Combine(LocalProtection.DataPath, "mcp.token");

    public static string EnsureToken()
    {
        var path = TokenPath;
        var prot = new LocalProtection();
        try
        {
            if (File.Exists(path))
            {
                var existing = Encoding.UTF8.GetString(prot.Open(File.ReadAllBytes(path))).Trim();
                if (existing.Length >= 32)
                    return existing;
            }
        }
        catch (Exception) { }

        Directory.CreateDirectory(LocalProtection.DataPath);
        var token = PushToken.Generate();
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, prot.Seal(Encoding.UTF8.GetBytes(token)));
        File.Move(tmp, path, true);
        return token;
    }

    public McpPipeServer(IMcpReadView view, DiagnosticLog diagnostics)
    {
        handler = new McpProtocolHandler(view);
        this.diagnostics = diagnostics;
        pipeName = PipeNameForCurrentUser();
        expectedTokenBytes = Encoding.UTF8.GetBytes(EnsureToken());
        _ = AcceptLoopAsync(cts.Token);
    }

    static PipeSecurity BuildCurrentUserAcl()
    {
        var sid = WindowsIdentity.GetCurrent().User ?? throw new InvalidOperationException("Cannot resolve current user SID");
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(sid, PipeAccessRights.ReadWrite, AccessControlType.Allow));
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        return security;
    }

    async Task AcceptLoopAsync(CancellationToken ct)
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
                _ = HandleClientAsync(connected, ct);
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

    async Task HandleClientAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        StreamWriter? writer = null;
        try
        {
            await using (pipe)
            {
                using var reader = new StreamReader(pipe, new UTF8Encoding(false), leaveOpen: true);
                writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true, NewLine = "\n" };

                // First line MUST authenticate with DPAPI-sealed bearer token.
                var authLine = await ReadBoundedLineAsync(reader, 2048, ct);
                if (authLine == null || !VerifyAuthLine(authLine))
                {
                    diagnostics.Record("mcp", "auth_rejected");
                    await writer.WriteLineAsync("{\"ok\":false,\"error\":\"unauthorized\"}");
                    return;
                }
                await writer.WriteLineAsync("{\"ok\":true}");
                lock (clientsGate)
                    clients.Add(writer);

                while (!ct.IsCancellationRequested && pipe.IsConnected)
                {
                    var line = await ReadBoundedLineAsync(reader, 65_536, ct);
                    if (line == null)
                        break;
                    var reply = handler.HandleMessage(line);
                    if (reply != null)
                        await writer.WriteLineAsync(reply);
                }
            }
        }
        catch (Exception) { }
        finally
        {
            if (writer != null)
            {
                lock (clientsGate)
                    clients.Remove(writer);
                writer.Dispose();
            }
        }
    }

    bool VerifyAuthLine(string line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line, new JsonDocumentOptions { MaxDepth = 4 });
            if (!doc.RootElement.TryGetProperty("token", out var tokEl) || tokEl.ValueKind != JsonValueKind.String)
                return false;
            var actual = Encoding.UTF8.GetBytes(tokEl.GetString() ?? "");
            return actual.Length == expectedTokenBytes.Length &&
                CryptographicOperations.FixedTimeEquals(actual, expectedTokenBytes);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    public void NotifyResourceUpdated(Guid widgetId)
    {
        if (disposed)
            return;
        var uri = $"lens://widget/{widgetId:N}/latest";
        if (!handler.IsSubscribed(uri) && !handler.IsSubscribed("lens://widgets"))
            return;
        var payload = McpProtocolHandler.BuildResourceUpdatedNotification(uri);
        StreamWriter[] snapshot;
        lock (clientsGate)
            snapshot = clients.ToArray();
        foreach (var w in snapshot)
        {
            _ = Task.Run(async () =>
            {
                try
                { await w.WriteLineAsync(payload); }
                catch (Exception) { }
            });
        }
    }

    static async Task<string?> ReadBoundedLineAsync(StreamReader reader, int maxChars, CancellationToken ct)
    {
        var sb = new StringBuilder();
        var buf = new char[1];
        while (true)
        {
            var read = await reader.ReadAsync(buf.AsMemory(0, 1), ct);
            if (read == 0)
                return sb.Length == 0 ? null : sb.ToString();
            if (buf[0] == '\n')
                return sb.ToString().TrimEnd('\r');
            if (sb.Length >= maxChars)
                return null;
            sb.Append(buf[0]);
        }
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        cts.Cancel();
        lock (clientsGate)
        {
            foreach (var c in clients)
            {
                try
                { c.Dispose(); }
                catch (Exception) { }
            }
            clients.Clear();
        }
        cts.Dispose();
    }
}
