using Lens.Desktop.Browser;
using Lens.Desktop.Views;
using static Lens.Desktop.Views.Ui;

namespace Lens.Desktop;

/// Serializes incoming Chrome/Edge native-messaging clip files and quarantines unreadable payloads.
internal sealed class InboxImporter(Shell shell, string folder)
{
    bool active, queued;

    public void Process()
    {
        var dir = Path.Combine(folder, "inbox");
        if (shell.IsDisposed || !Directory.Exists(dir))
            return;
        if (active)
        {
            queued = true;
            return;
        }
        active = true;
        try
        {
            var space = shell.Space;
            foreach (string file in Directory.EnumerateFiles(dir, "*.clip").OrderBy(File.GetCreationTimeUtc))
            {
                try
                {
                    if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "N", out _))
                        continue;
                    if (new FileInfo(file).Length > 12 * 1024 * 1024)
                        throw new InvalidDataException();
                    var json = new LocalProtection().Open(File.ReadAllBytes(file));
                    var clip = JsonSerializer.Deserialize<ImportClip>(json, Wire.Json);
                    if (clip?.Valid() != true)
                        throw new InvalidDataException();
                    var sample = Images.Make(clip.Reading, clip.Image);
                    shell.Manage();
                    var matches = space.Widgets.Where(w => w.Url == clip.Url && w.DirectOnly && w.Target.Kind == clip.Anchor.Kind).ToList();
                    var editor = matches.Count == 0 ? null : new ImportChoice(matches, clip, sample) { Owner = shell.Manager };
                    if (editor == null || editor.ShowDialog() == true)
                    {
                        var edit = editor?.Update;
                        if (EditorWindow.Preview(shell.Manager, space, clip.Url, clip.CheckedTarget, sample, edit, true, edit != null) is { } saved && edit == null)
                            shell.ConfirmAdded(saved);
                    }
                    File.Delete(file);
                }
                catch (Exception)
                {
                    // Quarantine only a recognized inbox file. Never loop an unreadable
                    // item through the editor on every subsequent app start.
                    try
                    {
                        if (File.Exists(file))
                            File.Move(file, file + ".unreadable");
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                    Warn(shell.Manager, "전송된 조각을 열 수 없습니다. Chrome에서 다시 선택하세요.");
                }
            }
        }
        finally
        {
            active = false;
            if (queued && !shell.IsDisposed)
            {
                queued = false;
                Application.Current.Dispatcher.BeginInvoke(Process);
            }
        }
    }
}
