namespace Lens.Desktop;

// Only settings and layout, in the same DPAPI format as a manual export.
// Never rotate unrelated files, even when they share the backup extension.
internal sealed class RecoveryFiles(string root)
{
    public string DirectoryPath { get; } = Path.Combine(root, "Recovery");
    const string Prefix = "lens-auto-";
    public int Count => Owned().Count();
    public string? Latest() => Owned().FirstOrDefault()?.FullName;
    IEnumerable<FileInfo> Owned()
    {
        if (!Directory.Exists(DirectoryPath))
            return [];
        return new DirectoryInfo(DirectoryPath).EnumerateFiles(Prefix + "*.lensbackup")
            .Where(file => Guid.TryParseExact(Path.GetFileNameWithoutExtension(file.Name)[Prefix.Length..], "N", out _)
                && !file.Attributes.HasFlag(FileAttributes.ReparsePoint))
            .OrderByDescending(file => file.LastWriteTimeUtc);
    }
    public void Save(byte[] contents)
    {
        Directory.CreateDirectory(DirectoryPath);
        var path = Path.Combine(DirectoryPath, Prefix + Guid.NewGuid().ToString("N") + ".lensbackup");
        var temp = path + ".part";
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                output.Write(contents);
                output.Flush(true);
            }
            File.Move(temp, path);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        foreach (var file in Owned().Where(f => f.FullName != path).Skip(4))
        {
            try
            { file.Delete(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
