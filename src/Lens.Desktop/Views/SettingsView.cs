using Microsoft.Win32;
using Win = Lens.Desktop.Platform.Windows;
using static Lens.Desktop.Views.Ui;

namespace Lens.Desktop.Views;

internal static class SettingsView
{
    public static FrameworkElement Build(Window owner, Shell shell, Action redraw)
    {
        var space = shell.Space;
        var options = space.Options;
        var theme = Choice("화면 테마", ["시스템 설정", "밝게", "어둡게"], options.Theme switch
        {
            "dark" => 2,
            "light" => 1,
            _ => 0
        });
        var startup = Switch("Windows 시작 시 트레이에서 실행", Win.Startup);
        uint[] modValues = [0x0003, 0x0006, 0x0005, 0x0009];
        string[] modLabels = ["Ctrl + Alt", "Ctrl + Shift", "Alt + Shift", "Win + Alt"];
        var modIndex = Array.IndexOf(modValues, options.HotkeyModifiers);
        var hotkeyMod = Choice("단축키 조합", modLabels, modIndex < 0 ? 0 : modIndex).WidthOf(136);
        var keyLetters = Enumerable.Range('A', 26).Select(c => ((char)c).ToString()).ToArray();
        var keyIndex = Math.Clamp((int)options.HotkeyKey - 'A', 0, 25);
        var hotkeyKey = Choice("단축키 문자", keyLetters, keyIndex).WidthOf(74);
        var quiet = Switch("방해 금지 시간 사용", options.Quiet);
        var from = new TextBox { Text = options.QuietFrom.ToString("HH:mm"), MaxLength = 5 }.WidthOf(106).Named("시작 시각");
        var to = new TextBox { Text = options.QuietUntil.ToString("HH:mm"), MaxLength = 5 }.WidthOf(106).Named("종료 시각");
        var status = Txt("", 12, "Accent", true);
        var save = Btn("설정 저장", () =>
        {
            if (!TimeOnly.TryParseExact(from.Text, "HH:mm", out var start) || !TimeOnly.TryParseExact(to.Text, "HH:mm", out var end))
            {
                Warn(owner, "시각을 24시간 형식으로 적으세요. 예를 들어 22:30입니다.");
                return;
            }
            var previousStartup = Win.Startup;
            var changedStartup = startup.IsChecked != previousStartup;
            try
            {
                if (changedStartup)
                    Win.SetStartup(startup.IsChecked == true);
                space.Configure(options with
                {
                    Theme = new[] { "system", "light", "dark" }[theme.SelectedIndex],
                    HotkeyModifiers = modValues[Math.Max(0, hotkeyMod.SelectedIndex)],
                    HotkeyKey = (uint)('A' + Math.Max(0, hotkeyKey.SelectedIndex)),
                    Quiet = quiet.IsChecked == true,
                    QuietFrom = start,
                    QuietUntil = end
                });
                status.Text = shell.ShortcutRegistered ? "설정을 저장했습니다." : "설정을 저장했지만 선택한 단축키가 다른 앱과 충돌합니다.";
            }
            catch (Exception)
            {
                if (changedStartup && previousStartup != Win.Startup)
                {
                    try
                    { Win.SetStartup(previousStartup); }
                    catch (Exception) { Warn(owner, "이전 시작 프로그램 설정을 복구할 수 없습니다. Windows 설정을 확인하세요."); return; }
                }
                Warn(owner, "설정을 저장할 수 없습니다. 디스크 여유 공간과 접근 권한을 확인하세요.");
            }
        }, "Primary", "\uE74E");

        var general = Col(Txt("화면과 시작", 16, "Ink", true).Marg(bottom: 13), theme, startup.Marg(top: 12),
            Txt("위젯 모아 보기 / 숨기기 단축키", 12, "Soft", true).Marg(top: 14, bottom: 6),
            Row(hotkeyMod, Txt("+", 13, "Muted", true).Marg(8, 0, 8, 0), hotkeyKey),
            Txt(shell.ShortcutRegistered ? $"현재 등록됨: {shell.ShortcutText}" : "단축키를 등록할 수 없습니다. 다른 조합을 선택하거나 트레이 메뉴를 이용하세요.",
                12, shell.ShortcutRegistered ? "Muted" : "Warning", wrap: true).Marg(top: 6), quiet.Marg(top: 14),
            Row(from, Txt("부터", 13, "Soft").Marg(8, 0, 14), to, Txt("까지", 13, "Soft").Marg(8)).Marg(top: 6),
            Txt("이 시간에는 변경 기록만 남습니다. 시작과 종료가 같으면 하루 내내 알림을 끕니다.", 12, "Muted", wrap: true).Marg(top: 8),
            Line(status, right: save).Marg(top: 16));

        var export = Btn("백업 저장", () => Export(owner, space), glyph: "\uE74E");
        var import = Btn("백업 복원", () => Restore(owner, shell, redraw), glyph: "\uE777");
        var backup = Col(Txt("백업과 배치", 16, "Ink", true),
            Txt("위젯 설정과 배치를 이 PC의 현재 Windows 계정으로 보호합니다. 로그인, 이미지와 변경 기록은 포함하지 않습니다.", 13, "Soft", wrap: true).Marg(top: 9, bottom: 14),
            Row(export.Marg(right: 8), import.Marg(right: 8), Btn("창 위치 복구", () =>
            {
                if (Ask(owner, "모든 위젯을 주 화면으로 이동하고 클릭 통과와 배치 잠금을 해제할까요?", confirmLabel: "위치 복구"))
                    shell.ResetPlacement();
            })));

        var chromeKey = @"HKEY_CURRENT_USER\Software\Google\Chrome\NativeMessagingHosts\" + LocalProtection.NativeName;
        var registered = Registry.GetValue(chromeKey, "", null) is string path && File.Exists(path);
        var extensionFolder = Path.Combine(AppContext.BaseDirectory, "extension");
        var ext = Col(Line(Txt("Chrome에서 보내기", 16, "Ink", true), right: Badge(registered ? "앱 연결 준비됨" : "연결 정보 없음", !registered, dot: true)),
            Txt("선택 기능입니다. 확장을 사용하면 보던 페이지에서 조각을 보내 미리 볼 수 있습니다. 앱의 로그인 정보는 Chrome과 별개입니다.", 13, "Soft", wrap: true).Marg(top: 9),
            Txt("직접 설치하려면 Chrome의 확장 프로그램 관리에서 개발자 모드를 켠 다음 압축해제된 확장 프로그램을 로드합니다.", 12, "Muted", wrap: true).Marg(top: 8));
        if (Directory.Exists(extensionFolder))
            ext.Children.Add(Line(new Border(), left: Btn("확장 폴더 열기", () => System.Diagnostics.Process.Start(
                new System.Diagnostics.ProcessStartInfo(extensionFolder) { UseShellExecute = true }), glyph: "\uE8B7")).Marg(top: 14));

        var close = Btn("lens 종료", shell.Quit, "Quiet");
        var version = typeof(Shell).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().First().InformationalVersion;
        return Line(Scroll(Col(Box(general, pad: 20), Box(backup, pad: 20).Marg(top: 16), Box(ext, pad: 20).Marg(top: 16),
            Line(Txt("lens   " + version, 12, "Muted"), right: close).Marg(top: 14)).Marg(right: 12)),
            top: Txt("설정", 25, "Ink", true).Marg(bottom: 20));
    }

    public static void Export(Window owner, Workspace space)
    {
        var dlg = new SaveFileDialog { Filter = "lens 설정 백업|*.lensbackup", FileName = "lens-" + DateTime.Now.ToString("yyyyMMdd") + ".lensbackup" };
        if (dlg.ShowDialog(owner) != true)
            return;
        var temp = dlg.FileName + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, space.Store.Export());
            File.Move(temp, dlg.FileName, true);
            Info(owner, "백업을 저장했습니다.");
        }
        catch (Exception) { Warn(owner, "백업을 저장할 수 없습니다."); }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    public static void Restore(Window owner, Shell shell, Action redraw)
    {
        var dlg = new OpenFileDialog { Filter = "lens 설정 백업|*.lensbackup", CheckFileExists = true };
        if (dlg.ShowDialog(owner) != true)
            return;
        try
        {
            if (new FileInfo(dlg.FileName).Length > 16 * 1024 * 1024)
                throw new InvalidDataException();
            var plan = shell.Space.Store.PlanRestore(shell.Space.Store.PreviewBackup(File.ReadAllBytes(dlg.FileName)));
            if (!DiagnosticsView.ConfirmRestore(owner, plan))
                return;
            shell.Space.Restore(plan.Backup);
            shell.Relocate();
            redraw();
        }
        catch (InvalidDataException ex) { Warn(owner, ex.Message); }
        catch (Exception) { Warn(owner, "복원할 수 없습니다. 같은 PC와 Windows 계정에서 만든 백업인지 확인하세요."); }
    }
}
