using System.Buffers.Binary;
using System.Diagnostics;
using System.Text.Json;
using Lens.Core;
using Lens.Desktop;

if (args is ["--installed-files", var outputFile]) return InstalledFiles.Inventory(outputFile);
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
