using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Lens.Desktop;

// NSIS calls this before switching directories. Read only the installed app's
// manifest. The helper never removes a file and never reads the widget database.
internal static class InstalledFiles
{
    public static int Inventory(string output)
    {
        try
        {
            string parent = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs", LocalProtection.AppId);
            string root = Path.Combine(parent, "app");
            if (!Path.GetFileName(output).Equals("lens-files.lst", StringComparison.OrdinalIgnoreCase)
                || !Path.GetFullPath(output).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetTempPath()) + Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase))
                return 2;
            static bool Linked(string path) => File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);
            string manifest = Path.Combine(root, "BUILD.json");
            string marker = Path.Combine(root, ".lens-install");
            if (Linked(parent) || Linked(root) || Linked(manifest) || Linked(marker) ||
                new FileInfo(manifest).Length > 2_000_000 || new FileInfo(marker).Length > 128)
                return 2;
            var source = File.ReadAllText(marker).Trim();
            using var document = JsonDocument.Parse(File.ReadAllBytes(manifest));
            var build = document.RootElement;
            if (source.Length != 40 || !source.All(char.IsAsciiHexDigit) ||
                build.GetProperty("source").GetString() != source || build.GetProperty("platform").GetString() != "win-x64")
                return 2;
            var paths = new List<string>();
            var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var files = build.GetProperty("files");
            if (!files.TryGetProperty("Lens.exe", out _) || !files.TryGetProperty("Lens.Native.exe", out _))
                return 2;
            foreach (var entry in files.EnumerateObject())
            {
                var parts = entry.Name.Split('/');
                if (entry.Name.Length > 500 || parts.Any(part => part.Length == 0 || part.EndsWith('.') || part.EndsWith(' ') ||
                    part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
                    return 2;
                var full = root;
                foreach (var part in parts)
                {
                    full = Path.Combine(full, part);
                    if (!Path.Exists(full))
                        break;
                    if (Linked(full))
                        return 2;
                    if (Directory.Exists(full))
                        folders.Add(Path.GetRelativePath(root, full));
                }
                if (!File.Exists(full))
                    continue;
                using var file = File.Open(full, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (Convert.ToHexString(SHA256.HashData(file)).Equals(entry.Value.GetString(), StringComparison.OrdinalIgnoreCase))
                    paths.Add(Path.GetRelativePath(root, full));
            }
            using var stream = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            using var writer = new StreamWriter(stream, new UnicodeEncoding(false, false)) { NewLine = "\r\n" };
            foreach (var path in paths)
                writer.WriteLine("F" + path);
            writer.WriteLine("FBUILD.json");
            writer.WriteLine("F.lens-install");
            foreach (var path in folders.OrderByDescending(path => path.Length))
                writer.WriteLine("D" + path);
            return 0;
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return 1; }
    }
}
