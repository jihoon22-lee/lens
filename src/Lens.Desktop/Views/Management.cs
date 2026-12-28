using Microsoft.Win32;
using Lens.Desktop.Browser;
using static Lens.Desktop.Views.Ui;
using Win = Lens.Desktop.Platform.Windows;

namespace Lens.Desktop.Views;

internal sealed partial class ManagerWindow
{
    int historyDays;
    bool alertsOnly;
    int historyLimit = 20;
    FrameworkElement HistoryPage()
    {
        var rows = new StackPanel();
        var items = Space.Widgets.OrderBy(w => w.Name).ToArray();
        var target = Choice("기록 위젯", new[] { "모든 위젯" }.Concat(items.Select(w => w.Name)).ToArray(),
            Array.FindIndex(items, w => w.Id == historyId) + 1).WidthOf(195);
        int[] days = [0, 1, 7, 30];
        var period = Choice("기록 기간", ["전체 기간", "최근 24시간", "최근 7일", "최근 30일"], Array.IndexOf(days, historyDays)).WidthOf(135);
        var alerts = Toggle("알림만", alertsOnly).Named("알림만");
        void Filter()
        {
            historyId = target.SelectedIndex > 0 ? items[target.SelectedIndex - 1].Id : null;
            historyDays = days[Math.Max(0, period.SelectedIndex)];
            alertsOnly = alerts.IsChecked == true;
            historyLimit = 20;
            Redraw(true);
        }
        target.SelectionChanged += (_, _) => Filter();
        period.SelectionChanged += (_, _) => Filter();
        alerts.Click += (_, _) => Filter();
        var filters = new WrapPanel();
        filters.Children.Add(target.Marg(right: 8, bottom: 6));
        filters.Children.Add(period.Marg(right: 12, bottom: 6));
        filters.Children.Add(alerts.Marg(top: 3));
        var from = historyDays == 0 ? DateTimeOffset.MinValue : DateTimeOffset.UtcNow.AddDays(-historyDays);
        var history = Space.Store.History(historyId).Where(h => h.Time >= from && (!alertsOnly || h.Alert) && Space.Find(h.WidgetId) != null).ToArray();
        if (history.Length == 0)
            rows.Children.Add(Box(Col(Txt("아직 기록된 변경이 없습니다.", 16, "Ink", true),
            Txt("처음 읽은 값이 기준이 됩니다. 이후에 내용이 달라지면 여기에 기록됩니다.", 13, "Muted", wrap: true).Marg(top: 8)), pad: 22));
        foreach (var entry in history.Take(historyLimit))
        {
            var widget = Space.Find(entry.WidgetId);
            if (widget == null)
                continue;
            var stamp = Txt(entry.Time.LocalDateTime.ToString("yyyy.MM.dd  HH:mm:ss"), 12, "Muted");
            var head = Line(Txt(widget.Name, 15, "Ink", true), left: entry.Alert ? Badge("알림").Marg(right: 10) : null, right: stamp);
            FrameworkElement Side(string label, string text, byte[]? bytes)
            {
                FrameworkElement contents;
                if (bytes == null)
                {
                    var scroll = Scroll(Txt(text.Length == 0 ? "(비어 있음)" : text, 14, "Ink", wrap: true));
                    scroll.MaxHeight = 178;
                    contents = scroll;
                }
                else
                {
                    contents = Png(bytes);
                    contents.MaxHeight = 150;
                }
                return Box(Col(Txt(label, 11, "Muted", true).Marg(bottom: 7), contents), "Page", 12, 8, null);
            }
            var comparer = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2 };
            comparer.Children.Add(Side("이전", entry.Before, entry.BeforePreview).Marg(right: 5));
            comparer.Children.Add(Side("변경 후", entry.After, entry.AfterPreview).Marg(left: 5));
            var view = Btn("원본 위치 열기", () => shell.OpenSource(widget.Id), "Quiet", "\uE8A7");
            view.HorizontalAlignment = HorizontalAlignment.Right;
            var info = Col(head);
            if (entry.Summary.Length > 0)
                info.Children.Add(Txt(entry.Summary, 13, "Accent", true, true).Marg(top: 7));
            if (entry.AlertedAt != null && entry.AlertedAt != entry.Time)
                info.Children.Add(Txt("연속 확인 알림   " + Workspace.Time(entry.AlertedAt), 12, "Soft").Marg(top: 6));
            rows.Children.Add(Box(Col(info, comparer.Marg(top: 12, bottom: 4), view)).Marg(0, 0, 10, 12));
        }
        if (history.Length > historyLimit)
            rows.Children.Add(Btn("기록 더 보기", () => { historyLimit += 20; Redraw(true); }, "Quiet"));
        var actions = Row(Btn("필터 초기화", () => ShowHistory(null), "Quiet"));
        if (history.Length > 0)
            actions.Children.Add(Btn("모든 기록 지우기", () =>
            {
                if (!Ask(this, "사용 중인 모든 위젯의 변경 기록을 삭제할까요? 위젯과 최근 값은 유지됩니다."))
                    return;
                Space.Store.ClearHistory(Space.Widgets.Select(w => w.Id));
                Redraw(true);
            }));
        var title = historyId is { } id ? Space.Find(id)?.Name + " · 변경 기록" : "변경 기록";
        return Line(Scroll(rows), top: Col(Line(Txt(title, 23, "Ink", true), right: actions).Marg(bottom: 14), filters,
            Txt($"최근 {(historyId.HasValue ? 50 : 100)}건에서 {history.Length}건 표시", 12, "Muted").Marg(top: 3, bottom: 12)));
    }

    FrameworkElement SettingsPage()
    {
        var options = Space.Options;
        var theme = Choice("화면 테마", ["시스템 설정", "밝게", "어둡게"], options.Theme switch
        {
            "dark" => 2,
            "light" => 1,
            _ => 0
        });
        var startup = Toggle("Windows 시작 시 트레이에서 실행", Win.Startup);
        var quiet = Toggle("방해 금지 시간 사용", options.Quiet);
        var from = new TextBox { Text = options.QuietFrom.ToString("HH:mm"), MaxLength = 5 }.WidthOf(106).Named("시작 시각");
        var to = new TextBox { Text = options.QuietUntil.ToString("HH:mm"), MaxLength = 5 }.WidthOf(106).Named("종료 시각");
        var status = Txt("", 12, "Accent");
        var save = Btn("설정 저장", () =>
        {
            if (!TimeOnly.TryParseExact(from.Text, "HH:mm", out var start) || !TimeOnly.TryParseExact(to.Text, "HH:mm", out var end))
            {
                Warn(this, "시각을 24시간 형식으로 적으세요. 예를 들어 22:30입니다.");
                return;
            }
            var previousStartup = Win.Startup;
            var changedStartup = startup.IsChecked != previousStartup;
            try
            {
                if (changedStartup)
                    Win.SetStartup(startup.IsChecked == true);
                Space.Configure(options with
                {
                    Theme = new[] { "system", "light", "dark" }[theme.SelectedIndex],
                    Quiet = quiet.IsChecked == true,
                    QuietFrom = start,
                    QuietUntil = end
                });
                status.Text = "설정을 저장했습니다.";
            }
            catch (Exception)
            {
                if (changedStartup && previousStartup != Win.Startup)
                {
                    try
                    { Win.SetStartup(previousStartup); }
                    catch (Exception) { Warn(this, "이전 시작 프로그램 설정을 복구할 수 없습니다. Windows 설정을 확인하세요."); return; }
                }
                Warn(this, "설정을 저장할 수 없습니다. 디스크 여유 공간과 접근 권한을 확인하세요.");
            }
        }, "Primary");
        var general = Col(Txt("화면과 시작", 16, "Ink", true).Marg(bottom: 13), theme, startup.Marg(top: 12),
            Txt(shell.ShortcutRegistered ? "Ctrl + Alt + L   위젯 모아 보기 / 숨기기" : "단축키를 등록할 수 없습니다. 트레이 메뉴에서 위젯을 표시하세요.",
                12, "Muted", wrap: true).Marg(top: 7), quiet.Marg(top: 14),
            Row(from, Txt("부터", 13, "Soft").Marg(8, 0, 14), to, Txt("까지", 13, "Soft").Marg(8)).Marg(top: 6),
            Txt("이 시간에는 변경 기록만 남습니다. 시작과 종료가 같으면 하루 내내 알림을 끕니다.", 12, "Muted", wrap: true).Marg(top: 8),
            Line(status, right: save).Marg(top: 14));
        var export = Btn("백업 저장", Export);
        var import = Btn("백업 복원", Restore);
        var backup = Col(Txt("백업과 배치", 16, "Ink", true), Txt("위젯 설정과 배치를 이 PC의 현재 Windows 계정으로 보호합니다. 로그인, 이미지와 변경 기록은 포함하지 않습니다.",
            13, "Soft", wrap: true).Marg(top: 9, bottom: 14),
            Row(export.Marg(right: 8), import.Marg(right: 8), Btn("창 위치 복구", () =>
            {
                if (Ask(this, "모든 위젯을 주 화면으로 이동하고 클릭 통과와 배치 잠금을 해제할까요?"))
                    shell.ResetPlacement();
            })));
        var chromeKey = @"HKEY_CURRENT_USER\Software\Google\Chrome\NativeMessagingHosts\" + LocalProtection.NativeName;
        var registered = Registry.GetValue(chromeKey, "", null) is string path && File.Exists(path);
        var extensionFolder = Path.Combine(AppContext.BaseDirectory, "extension");
        var ext = Col(Line(Txt("Chrome에서 보내기", 16, "Ink", true), right: Badge(registered ? "앱 연결 준비됨" : "연결 정보 없음", !registered)),
            Txt("선택 기능입니다. 확장을 사용하면 보던 페이지에서 조각을 보내 미리 볼 수 있습니다. 앱의 로그인 정보는 Chrome과 별개입니다.", 13, "Soft", wrap: true).Marg(top: 9),
            Txt("직접 설치하려면 Chrome의 확장 프로그램 관리에서 개발자 모드를 켠 다음 압축해제된 확장 프로그램을 로드합니다.", 12, "Muted", wrap: true).Marg(top: 8));
        if (Directory.Exists(extensionFolder))
            ext.Children.Add(Line(new Border(), left: Btn("확장 폴더 열기", () => System.Diagnostics.Process.Start(
                new System.Diagnostics.ProcessStartInfo(extensionFolder) { UseShellExecute = true }))).Marg(top: 14));
        var close = Btn("lens 종료", shell.Quit, "Quiet");
        var version = typeof(Shell).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().First().InformationalVersion;
        return Line(Scroll(Col(Box(general, pad: 20), Box(backup, pad: 20).Marg(top: 16), Box(ext, pad: 20).Marg(top: 16),
            Line(Txt("lens   " + version, 12, "Muted"), right: close).Marg(top: 14)).Marg(right: 12)), top: Txt("설정", 25, "Ink", true).Marg(bottom: 20));
    }
    void Export()
    {
        var dlg = new SaveFileDialog { Filter = "lens 설정 백업|*.lensbackup", FileName = "lens-" + DateTime.Now.ToString("yyyyMMdd") + ".lensbackup" };
        if (dlg.ShowDialog(this) != true)
            return;
        var temp = dlg.FileName + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, Space.Store.Export());
            File.Move(temp, dlg.FileName, true);
            MessageBox.Show(this, "백업을 저장했습니다.", "lens");
        }
        catch (Exception) { Warn(this, "백업을 저장할 수 없습니다."); }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    void Restore()
    {
        var dlg = new OpenFileDialog { Filter = "lens 설정 백업|*.lensbackup", CheckFileExists = true };
        if (dlg.ShowDialog(this) != true)
            return;
        try
        {
            if (new FileInfo(dlg.FileName).Length > 16 * 1024 * 1024)
                throw new InvalidDataException();
            var plan = Space.Store.PlanRestore(Space.Store.PreviewBackup(File.ReadAllBytes(dlg.FileName)));
            if (!ConfirmRestore(plan))
                return;
            Space.Restore(plan.Backup);
            shell.Relocate();
            Redraw(true);
        }
        catch (InvalidDataException ex) { Warn(this, ex.Message); }
        catch (Exception) { Warn(this, "복원할 수 없습니다. 같은 PC와 Windows 계정에서 만든 백업인지 확인하세요."); }
    }
}
