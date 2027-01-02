using System.Diagnostics;

namespace Lens.Desktop.Platform;

/// Launches ici.exe with the canonical ICI2 CLI contract for pixel diff & annotation.
internal static class IciLauncher
{
    static readonly TimeSpan TempTtl = TimeSpan.FromMinutes(10);

    public static string? FindExecutable(string? configuredPath = null)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath) && File.Exists(configuredPath))
            return configuredPath;

        var localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var candidate = Path.Combine(localApp, "Programs", "ici", "ici.exe");
        if (File.Exists(candidate))
            return candidate;

        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                var p = Path.Combine(dir, "ici.exe");
                if (File.Exists(p))
                    return p;
            }
            catch (ArgumentException) { }
        }
        return null;
    }

    public static bool LaunchCompare(byte[] prevPng, byte[] currPng, string? configuredPath, out string error)
    {
        error = "";
        var exe = FindExecutable(configuredPath);
        if (exe == null)
        {
            error = "ici가 설치되어 있지 않습니다. 설정에서 ici.exe 경로를 지정하거나 ici를 설치하세요.";
            return false;
        }
        try
        {
            CleanupStaleTemp();
            var dir = Path.Combine(Path.GetTempPath(), "lens-ici-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var prevPath = Path.Combine(dir, "prev.png");
            var currPath = Path.Combine(dir, "curr.png");
            File.WriteAllBytes(prevPath, prevPng);
            File.WriteAllBytes(currPath, currPng);

            var psi = new ProcessStartInfo(exe) { UseShellExecute = false };
            foreach (var arg in IciCompare.BuildArguments(prevPath, currPath))
                psi.ArgumentList.Add(arg);
            using var proc = Process.Start(psi);
            return proc != null;
        }
        catch (Exception)
        {
            error = "ici를 실행할 수 없습니다.";
            return false;
        }
    }

    public static void CleanupStaleTemp()
    {
        try
        {
            var root = Path.GetTempPath();
            foreach (var dir in Directory.EnumerateDirectories(root, "lens-ici-*"))
            {
                try
                {
                    if (DateTime.UtcNow - Directory.GetCreationTimeUtc(dir) > TempTtl)
                        Directory.Delete(dir, true);
                }
                catch (Exception) { }
            }
        }
        catch (Exception) { }
    }
}
