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
            FirstRun.Click(board, "설정");
            await Shot(board, "settings");
            FirstRun.Click(board, "모든 위젯");
            board.ShowHistory(null);
            await Shot(board, "history");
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
            board.Destroy();
            Console.WriteLine("WPF library, edit, history, dark theme, DPAPI backup OK");
        }
        finally { await Cleanup(dir); }
    }
    static async Task Cleanup(string dir)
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
