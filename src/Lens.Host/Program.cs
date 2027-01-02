using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Lens.Core;
using Lens.Desktop;

if (args is ["--installed-files", var outputFile]) return InstalledFiles.Inventory(outputFile);
if (args is ["--mcp"]) return RunMcpBridge();
const string origin = "chrome-extension://odggmmhghicmojjnipffbdgleonhkinc/";
if (args.Length == 0 || args[0] != origin) return 2;
using var input = Console.OpenStandardInput();
using var output = Console.OpenStandardOutput();
Span<byte> header = stackalloc byte[4];
bool ok = false;
try
{
    input.ReadExactly(header);
    int length = BinaryPrimitives.ReadInt32LittleEndian(header);
    if (length is <= 0 or > 10_485_760)
        throw new InvalidDataException();
    var bytes = new byte[length];
    input.ReadExactly(bytes);
    var clip = JsonSerializer.Deserialize<ImportClip>(bytes, Wire.Json);
    if (clip?.Valid() != true || new Uri(clip.Url).Host == "demo.lens.test")
        throw new InvalidDataException();
    var app = Path.Combine(AppContext.BaseDirectory, "Lens.exe");
    if (!File.Exists(app))
        throw new FileNotFoundException();
    var directory = Directory.CreateDirectory(Path.Combine(LocalProtection.DataPath, "inbox")).FullName;
    if (Directory.EnumerateFiles(directory, "*.clip").Take(20).Count() >= 20)
        throw new IOException();
    string path = Path.Combine(directory, Guid.NewGuid().ToString("N"));
    try
    {
        File.WriteAllBytes(path + ".part", new LocalProtection().Seal(JsonSerializer.SerializeToUtf8Bytes(clip, Wire.Json)));
        File.Move(path + ".part", path + ".clip");
        // Have the shell open the installed GUI. It must not inherit the native
        // messaging pipe, which is owned by this one-shot host.
        using var process = Process.Start(new ProcessStartInfo(app, "--inbox")
        {
            UseShellExecute = true,
            WorkingDirectory = AppContext.BaseDirectory
        });
        ok = process != null;
    }
    finally
    {
        if (!ok)
        {
            File.Delete(path + ".part");
            File.Delete(path + ".clip");
        }
    }
}
catch (Exception ex) when (ex is not OutOfMemoryException) { ok = false; }
var response = JsonSerializer.SerializeToUtf8Bytes(new { ok });
BinaryPrimitives.WriteInt32LittleEndian(header, response.Length);
output.Write(header);
output.Write(response);
output.Flush();
return ok ? 0 : 1;

static int RunMcpBridge()
{
    try
    {
        var tokenPath = Path.Combine(LocalProtection.DataPath, "mcp.token");
        if (!File.Exists(tokenPath))
        {
            Console.Error.WriteLine("lens MCP is disabled or token file is missing. Enable MCP in lens Settings.");
            return 2;
        }
        var token = Encoding.UTF8.GetString(new LocalProtection().Open(File.ReadAllBytes(tokenPath))).Trim();
        var sid = WindowsIdentity.GetCurrent().User?.Value ?? Environment.UserName;
        var pipeName = $"lens-mcp-{sid}-{LocalProtection.AppId}";

        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        pipe.Connect(5000);
        using var pipeReader = new StreamReader(pipe, new UTF8Encoding(false), leaveOpen: true);
        using var pipeWriter = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true, NewLine = "\n" };

        pipeWriter.WriteLine(JsonSerializer.Serialize(new { type = "auth", token }));
        var authAck = pipeReader.ReadLine();
        if (string.IsNullOrEmpty(authAck) || !authAck.Contains("\"ok\":true", StringComparison.Ordinal))
        {
            Console.Error.WriteLine("lens MCP authentication failed.");
            return 3;
        }

        using var cts = new CancellationTokenSource();
        var stdoutGate = new object();
        var fromPipe = Task.Run(async () =>
        {
            try
            {
                while (!cts.IsCancellationRequested && pipe.IsConnected)
                {
                    var reply = await pipeReader.ReadLineAsync(cts.Token);
                    if (reply == null)
                        break;
                    lock (stdoutGate)
                    {
                        Console.Out.WriteLine(reply);
                        Console.Out.Flush();
                    }
                }
            }
            catch (Exception) { }
            finally { cts.Cancel(); }
        });

        using var stdinReader = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
        while (!cts.IsCancellationRequested)
        {
            var line = stdinReader.ReadLine();
            if (line == null)
                break;
            if (line.Length > 65_536 || string.IsNullOrWhiteSpace(line))
                continue;
            pipeWriter.WriteLine(line);
        }
        cts.Cancel();
        try
        { fromPipe.Wait(1000); }
        catch (Exception) { }
        return 0;
    }
    catch (Exception)
    {
        Console.Error.WriteLine("Failed to connect to lens MCP pipe. Ensure lens is running with MCP enabled.");
        return 1;
    }
}
