using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Lens.Core;
using Lens.Desktop;
using Lens.Desktop.Browser;
using Lens.Desktop.Views;

internal static class UiTest
{
    public static async Task RepeatFirstRun()
    {
        Ui.Initialize();
        for (int i = 0; i < 10; i++)
        {
            var root = Directory.CreateTempSubdirectory("lens-onboard-");
            try
            {
                using var shell = new Shell(root.FullName, false);
                await FirstRun.Run(shell);
            }
            finally { await Cleanup(root.FullName); }
        }
    }

    public static async Task Run(Widget w, Snapshot sample, Widget chart, Snapshot graph)
    {
        string dir = Directory.CreateTempSubdirectory("lens-wpf-test-").FullName;
        try
        {
            Ui.Initialize();
            using var shell = new Shell(dir, false);
            var board = new ManagerWindow(shell);
            await Show(board, "welcome");
            var first = w with
            {
                Name = "오늘의 남은 좌석",
                Group = "도서관",
                Compact = true,
                Layout = new Position { Hidden = true }
            };
            var space = shell.Space;
            space.AddOrEdit(chart with
            {
                Group = "도서관",
                Layout = first.Layout
            }, graph, true);
            var status = first with
            {
                Id = Guid.NewGuid(),
                Name = "소나무 예약 상태",
                Group = "예약",
                Rule = new Alert(AlertType.Appears, "가능")
            };
            foreach (var text in new[] { "마감", "예약 가능" })
                space.AddOrEdit(status, sample with
                {
                    Reading = sample.Reading with
                    {
                        Text = text
                    }
                });
            var meeting = first with
            {
                Name = "스터디룸 예약",
                Id = Guid.NewGuid(),
                Target = new Anchor { Tag = "table", Kind = "list", Headers = ["이름", "시간", "상태"] }
            };
            var two = sample with
            {
                Reading = sample.Reading with
                {
                    Kind = "list",
                    Text = "",
                    Headers = meeting.Target.Headers,
                    Rows = [["소나무", "14:00", "가능"], ["자작나무", "16:00", "마감"]]
                }
            };
            space.AddOrEdit(meeting, two);
            space.AddOrEdit(meeting, two with
            {
                Reading = two.Reading with
                {
                    Rows = [.. two.Reading.Rows, ["단풍나무", "17:00", "가능"]]
                }
            });
            foreach (int count in new[] { 7, 9, 8, 11, 10, 13, 17, 15, 16, 19 })
                space.AddOrEdit(first, sample with
                {
                    Reading = sample.Reading with
                    {
                        Text = count + "석"
                    }
                });
            var editor = new EditorWindow(space, meeting);
            await Show(editor, "editor");
            editor.Close();
            board.ScheduleRefresh();
            await Task.Delay(300);
            await Shot(board, "board");
            FirstRun.Click(board, "도서관");
            FirstRun.Click(board, "그룹 일시정지");
            if (!space.Paused(first))
                throw new Exception("Group button did not pause");
            await Shot(board, "group");
            FirstRun.Click(board, "그룹 재개");
            FirstRun.Click(board, "모든 위젯");
            FirstRun.Click(board, "설정");
            await Shot(board, "settings");
            FirstRun.Click(board, "모든 위젯");
            board.ShowHistory(null);
            await Shot(board, "history");
            var pickers = FirstRun.Elements<ComboBox>(board).ToArray();
            if (pickers.Length != 2)
                throw new Exception("missing history filters");
            pickers[1].SelectedIndex = 2;
            FirstRun.Click(board, "필터 초기화");
            space.Configure(new Options { Theme = "dark" });
            board.Hide();
            board.Show();
            await Shot(board, "dark");
            FirstRun.Click(board, "모든 위젯");
            await Shot(board, "board-dark");
            var backup = space.Store.PreviewBackup(space.Store.Export());
            if (backup.Widgets.Length != 4)
                throw new Exception("DPAPI backup");
            await FirstRun.Run(shell);
            FirstRun.Click(board, "로컬 진단");
            await Shot(board, "diagnostics");
            VerifyGroupsAndTrash(shell, first, meeting);
            if (space.Recovery.Count is < 1 or > 5)
                throw new Exception("automatic backup retention");
            foreach (var path in Directory.GetFiles(space.Recovery.DirectoryPath, "*.lensbackup"))
                space.Store.PreviewBackup(File.ReadAllBytes(path));
            board.Destroy();
            Console.WriteLine("WPF library, edit, history, dark theme, DPAPI backup OK");
        }
        finally { await Cleanup(dir); }
    }
    static void VerifyGroupsAndTrash(Shell shell, Widget first, Widget meeting)
    {
        var space = shell.Space;
        space.AddOrEdit(first with { Paused = true });
        space.ToggleGroup(first.Group, true);
        if (space.Next(meeting) != null || !space.Paused(meeting))
            throw new Exception("group pause ignored");
        space.ToggleGroup(first.Group, true);
        if (!space.Paused(space.Find(first.Id)!) || space.Paused(meeting))
            throw new Exception("group resume changed individual pause");
        space.ToggleGroup(first.Group, false);
        space.ToggleGroup(first.Group, false);
        if (!space.Hidden(first) || space.Options.HiddenGroups.Contains(first.Group))
            throw new Exception("group show overwrote individual visibility");
        var count = space.Store.History(first.Id).Count;
        var last = space.Last(first.Id).Last!.Reading.Text;
        if (space.Store.QueryMetrics(first.Id, DateTimeOffset.UtcNow.AddDays(-1)).Count != 10)
            throw new Exception("expected 10 persisted metric points for numeric widget");
        var populatedTrend = new TrendWindow(space, first);
        populatedTrend.Close();
        space.Delete(first.Id);
        if (space.Find(first.Id) != null || !space.Trash.Any(w => w.Id == first.Id) ||
            space.Store.PreviewBackup(space.Store.Export()).Widgets.Any(w => w.Id == first.Id))
            throw new Exception("trashed widget still active");
        space.UndoDelete(first.Id);
        if (space.Find(first.Id)?.Layout != first.Layout || space.Store.History(first.Id).Count != count ||
            space.Last(first.Id).Last?.Reading.Text != last)
            throw new Exception("deleted widget was not restored intact");
        space.Delete(first.Id);
        space.Purge(first.Id);
        if (space.Store.History(first.Id).Count != 0 || space.Trash.Any(w => w.Id == first.Id))
            throw new Exception("permanent removal failed");
        space.RenameGroup(meeting.Group, "열람실");
        if (space.Find(meeting.Id)?.Group != "열람실")
            throw new Exception("group rename failed");
        if (space.WidgetImage(meeting.Id) is not { Length: > 24 })
            throw new Exception("lazy widget image load failed");
        var dupId = space.Duplicate(meeting);
        if (space.WidgetImage(dupId) is not { Length: > 24 })
            throw new Exception("duplicated widget image missing");
        space.Delete(dupId);
        space.Purge(dupId);
        space.UpdateLayoutsBatch([(meeting.Id, meeting.Layout with { X = 123 })]);
        if (space.Find(meeting.Id)?.Layout.X != 123)
            throw new Exception("batch layout update failed");
        space.Mute(meeting.Id, TimeSpan.FromHours(1));
        if (space.Last(meeting.Id).MutedUntil == null)
            throw new Exception("widget mute failed");
        var xml = Lens.Desktop.Platform.ToastNotifier.BuildXml(meeting with { Name = "A & <B> \"C\"" }, "1 -> 2");
        System.Xml.Linq.XDocument.Parse(xml);
        var silentXml = Lens.Desktop.Platform.ToastNotifier.BuildXml(meeting with { Rule = new Alert(AlertType.Change, Priority: AlertPriority.Silent) }, "1 -> 2");
        if (!silentXml.Contains("audio silent=\"true\""))
            throw new Exception("silent toast xml missing silent audio element");
        System.Xml.Linq.XDocument.Parse(silentXml);
        var trendWindow = new TrendWindow(space, first);
        trendWindow.Close();
        var feedWizard = new FeedWizardWindow(space);
        feedWizard.Close();
        space.ToggleGroupDock("열람실");
        if (!space.IsDocked(space.Find(meeting.Id)!))
            throw new Exception("group dock toggle failed");
        var boardWin = new GroupBoardWindow(shell, "열람실");
        boardWin.RefreshItems();
        boardWin.Destroy();
        space.ToggleGroupDock("열람실");
        if (space.IsDocked(space.Find(meeting.Id)!))
            throw new Exception("group undock toggle failed");
        var parsed = Lens.Desktop.Platform.ToastNotifier.ParseAction("mute:" + meeting.Id.ToString("N"));
        if (parsed?.Verb != Lens.Desktop.Platform.ToastVerb.MuteHour || parsed.WidgetId != meeting.Id)
            throw new Exception("toast action parse failed");
        if (Lens.Desktop.Platform.Windows.FormatHotkey(0x0003, 0x4C) != "Ctrl + Alt + L")
            throw new Exception("hotkey format failed");
        var work = new System.Drawing.Rectangle(0, 0, 1920, 1040);
        var sidebar = LayoutPresets.ArrangeSidebar([meeting], work, 96);
        var grid = LayoutPresets.ArrangeGrid([meeting], work, 96);
        if (!sidebar.ContainsKey(meeting.Id) || !grid.ContainsKey(meeting.Id) || sidebar[meeting.Id].X < 1000)
            throw new Exception("smart arrangement failed");
        space.SavePreset("집중");
        if (!space.Options.Presets.Any(p => p.Name == "집중"))
            throw new Exception("preset save failed");
        space.DeletePreset("집중");
        if (space.Options.Presets.Any(p => p.Name == "집중"))
            throw new Exception("preset delete failed");
        var styled = meeting with
        {
            Compact = true,
            Target = new Anchor { Tag = "span", Kind = "value", Attrs = new() { ["id"] = "free" } },
            Rule = new Alert(AlertType.AtLeast, "10"),
            Style = new WidgetStyle { Card = CardStyle.Glass, ShowHeader = true, Accent = "teal" }
        };
        var valueSample = space.Last(meeting.Id).Last! with
        {
            Reading = space.Last(meeting.Id).Last!.Reading with { Kind = "value", Text = "13석" }
        };
        var bodyVisual = WidgetBody.Build(styled, new Observation { Last = valueSample, Trend = [8, 9, 11, 13] });
        var headerVisual = WidgetBody.Build(styled with { Compact = false }, new Observation { Last = valueSample });
        if (bodyVisual == null || headerVisual == null)
            throw new Exception("rich widget body failed");
        Console.WriteLine("Group visibility, pause, rename, mute, toast XML, presets, smart arrange and styled body OK");
    }

    internal static async Task Cleanup(string dir)
    {
        // The WebView2 subprocess releases the temporary profile asynchronously.
        for (int retry = 0; Directory.Exists(dir); retry++)
        {
            await Task.Delay(300);
            try
            {
                Directory.Delete(dir, true);
            }
            catch (IOException) when (retry < 50) { }
            catch (UnauthorizedAccessException) when (retry < 50) { }
        }
    }

    public static async Task Show(Window window, string name)
    {
        window.ShowInTaskbar = false;
        window.ShowActivated = false;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = -16000;
        window.Top = -16000;
        window.Show();
        await Shot(window, name);
    }
    public static async Task Shot(Window window, string name)
    {
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var visual = (FrameworkElement)VisualTreeHelper.GetChild(window, 0);
        visual.UpdateLayout();
        var bmp = new RenderTargetBitmap((int)visual.ActualWidth, (int)visual.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        var background = new DrawingVisual();
        using (var ctx = background.RenderOpen())
            ctx.DrawRectangle(window.Background, null, new Rect(0, 0, visual.ActualWidth, visual.ActualHeight));
        bmp.Render(background);
        bmp.Render(visual);
        File.WriteAllBytes(Path.Combine(AppContext.BaseDirectory, name + ".png"), Images.Png(bmp));
    }
}
