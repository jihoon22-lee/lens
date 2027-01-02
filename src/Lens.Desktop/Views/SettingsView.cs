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
        var battery = Choice("배터리 사용 시 동작", ["평소와 같이 갱신", "갱신 주기 2배로 감속", "자동 갱신 일시정지"], (int)options.Battery);
        var allowPrivateFeeds = Switch("로컬 · 사설망 JSON/RSS 피드 허용 (사내 서버 · NAS)", options.AllowPrivateFeeds);
        var rssHubBase = new TextBox { Text = options.RssHubBaseUrl }.Named("RSSHub 기본 주소");
        var aiEnabled = Switch("로컬 AI 자체 치유 보조 사용 (옵트인 · 루프백 전용)", options.LocalAi.Enabled);
        var aiSemanticAlerts = Switch("로컬 AI 시맨틱 알림 · 1줄 변경 요약 허용", options.LocalAi.EnableSemanticAlerts);
        var aiProvider = Choice("로컬 AI 공급자", ["Ollama (127.0.0.1:11434)", "Foundry Local (OpenAI 호환)"], options.LocalAi.Provider == "foundry-local" ? 1 : 0);
        var aiEndpoint = new TextBox { Text = options.LocalAi.Endpoint }.Named("로컬 AI 엔드포인트");
        var aiModel = new TextBox { Text = options.LocalAi.Model }.Named("로컬 AI 모델");
        var aiTimeout = new TextBox { Text = options.LocalAi.TimeoutSeconds.ToString(), MaxLength = 2 }.WidthOf(84).Named("로컬 AI 제한 시간");
        var mcpEnabled = Switch("로컬 MCP 서버 활성화 (읽기 전용 · Named Pipe · 기본 꺼짐)", options.McpEnabled);
        var pushEnabled = Switch("로컬 Push 센서 API 활성화 (기본 꺼짐)", options.PushEnabled);
        var pushPort = new TextBox { Text = options.PushHttpPort.ToString(), MaxLength = 5 }.WidthOf(96).Named("Push 루프백 포트");
        var iciPath = new TextBox { Text = options.IciExecutablePath }.Named("ici 실행 파일 경로");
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
            var trimmedHub = rssHubBase.Text.Trim();
            if (trimmedHub.Length > 0 && !Wire.IsWeb(trimmedHub))
            {
                Warn(owner, "RSSHub 기본 주소는 http 또는 https 웹 주소여야 합니다.");
                return;
            }
            if (!int.TryParse(aiTimeout.Text, out var timeoutSec) || timeoutSec is < 5 or > 45)
            {
                Warn(owner, "로컬 AI 제한 시간은 5~45초 사이 숫자로 입력하세요.");
                return;
            }
            var localAiNext = options.LocalAi with
            {
                Enabled = aiEnabled.IsChecked == true,
                EnableSemanticAlerts = aiSemanticAlerts.IsChecked == true,
                Provider = aiProvider.SelectedIndex == 1 ? "foundry-local" : "ollama",
                Endpoint = aiEndpoint.Text.Trim(),
                Model = aiModel.Text.Trim(),
                TimeoutSeconds = timeoutSec
            };
            if (!localAiNext.Valid())
            {
                Warn(owner, "로컬 AI 주소는 보안상 루프백(127.0.0.1 / ::1 / localhost)만 허용됩니다.");
                return;
            }
            if (!int.TryParse(pushPort.Text, out var parsedPushPort) || (parsedPushPort != 0 && parsedPushPort is < 1024 or > 65535))
            {
                Warn(owner, "Push HTTP 루프백 포트는 0(사용 안 함) 또는 1024~65535 사이로 입력하세요.");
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
                    Battery = (BatteryPolicy)Math.Clamp(battery.SelectedIndex, 0, 2),
                    AllowPrivateFeeds = allowPrivateFeeds.IsChecked == true,
                    RssHubBaseUrl = trimmedHub,
                    LocalAi = localAiNext,
                    McpEnabled = mcpEnabled.IsChecked == true,
                    PushEnabled = pushEnabled.IsChecked == true,
                    PushHttpPort = parsedPushPort,
                    IciExecutablePath = iciPath.Text.Trim(),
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
                12, shell.ShortcutRegistered ? "Muted" : "Warning", wrap: true).Marg(top: 6),
            Field("배터리 사용 시 동작", battery).Marg(top: 14, bottom: 0),
            allowPrivateFeeds.Marg(top: 14),
            Txt("기본값은 꺼짐입니다. 로컬호스트나 사내 IP(10.x, 192.168.x 등) 피드를 감시할 때만 켜세요.", 12, "Muted", wrap: true).Marg(top: 4),
            Field("RSSHub 기본 주소 (선택)", rssHubBase).Marg(top: 12, bottom: 0),
            new Expander
            {
                Header = "로컬 AI (자체 치유 보조 · 옵트인)",
                IsExpanded = options.LocalAi.Enabled,
                Content = Col(
                    aiEnabled,
                    aiSemanticAlerts.Marg(top: 6),
                    Field("공급자", aiProvider).Marg(top: 8, bottom: 8),
                    Field("루프백 주소 (127.0.0.1 / ::1 / localhost 전용)", aiEndpoint).Marg(bottom: 8),
                    Line(Field("모델 이름", aiModel).Marg(right: 10, bottom: 0), right: Field("제한 시간 (초)", aiTimeout).Marg(bottom: 0)),
                    Txt("기본값은 꺼짐입니다. 외부 클라우드나 원격 LAN 주소는 차단되며, 치유 제안은 반드시 사용자 1클릭 승인 후 적용됩니다.", 11, "Muted", wrap: true).Marg(top: 6)).Marg(top: 6)
            }.Marg(top: 12),
            quiet.Marg(top: 14),
            Row(from, Txt("부터", 13, "Soft").Marg(8, 0, 14), to, Txt("까지", 13, "Soft").Marg(8)).Marg(top: 6),
            Txt("이 시간에는 변경 기록만 남습니다. 시작과 종료가 같으면 하루 내내 알림을 끕니다.", 12, "Muted", wrap: true).Marg(top: 8),
            Line(status, right: save).Marg(top: 16));

        var export = Btn("백업 저장", () => Export(owner, space), glyph: "\uE74E");
        var exportPortable = Btn("이동식 백업 (암호)", () => ExportPortable(owner, space), glyph: "\uE72E");
        var import = Btn("백업 복원", () => Restore(owner, shell, redraw), glyph: "\uE777");
        var backupActions = new WrapPanel();
        backupActions.Children.Add(export.Marg(right: 8, bottom: 6));
        backupActions.Children.Add(exportPortable.Marg(right: 8, bottom: 6));
        backupActions.Children.Add(import.Marg(right: 8, bottom: 6));
        backupActions.Children.Add(Btn("창 위치 복구", () =>
        {
            if (Ask(owner, "모든 위젯을 주 화면으로 이동하고 클릭 통과와 배치 잠금을 해제할까요?", confirmLabel: "위치 복구"))
                shell.ResetPlacement();
        }).Marg(bottom: 6));
        var backup = Col(Txt("백업과 배치", 16, "Ink", true),
            Txt("일반 백업은 이 PC의 Windows 계정으로 보호하며, 이동식 백업은 암호(AES-256-GCM)로 보호해 다른 PC에서도 복원할 수 있습니다. 로그인·이미지·기록은 포함하지 않습니다.", 13, "Soft", wrap: true).Marg(top: 9, bottom: 14),
            backupActions);

        var chromeKey = @"HKEY_CURRENT_USER\Software\Google\Chrome\NativeMessagingHosts\" + LocalProtection.NativeName;
        var edgeKey = @"HKEY_CURRENT_USER\Software\Microsoft\Edge\NativeMessagingHosts\" + LocalProtection.NativeName;
        var chromeReady = Registry.GetValue(chromeKey, "", null) is string cPath && File.Exists(cPath);
        var edgeReady = Registry.GetValue(edgeKey, "", null) is string ePath && File.Exists(ePath);
        var extensionFolder = Path.Combine(AppContext.BaseDirectory, "extension");
        var ext = Col(Line(Txt("Chrome · Edge에서 보내기", 16, "Ink", true),
                right: Row(Badge(chromeReady ? "Chrome 준비됨" : "Chrome 미연결", !chromeReady, dot: true).Marg(right: 6),
                    Badge(edgeReady ? "Edge 준비됨" : "Edge 미연결", !edgeReady, dot: true))),
            Txt("선택 기능입니다. Chrome 또는 Microsoft Edge에서 확장을 로드하면 보던 페이지의 조각을 바로 보낼 수 있습니다. 앱의 로그인 정보는 브라우저와 별개입니다.", 13, "Soft", wrap: true).Marg(top: 9),
            Txt("직접 설치하려면 브라우저 확장 관리에서 개발자 모드를 켠 다음 압축해제된 확장 프로그램을 로드합니다.", 12, "Muted", wrap: true).Marg(top: 8));
        if (Directory.Exists(extensionFolder))
            ext.Children.Add(Line(new Border(), left: Btn("확장 폴더 열기", () => System.Diagnostics.Process.Start(
                new System.Diagnostics.ProcessStartInfo(extensionFolder) { UseShellExecute = true }), glyph: "\uE8B7")).Marg(top: 14));

        var channelList = Col(
            Txt("외부 알림 채널 (옵트인)", 16, "Ink", true),
            Txt("ntfy, Discord/Slack/Telegram Webhook, Apprise URL(ntfy://, discord://, slack://, tgram://, gotify://)을 등록합니다. 기본값은 위젯 내용 본문 미포함입니다.", 12, "Soft", wrap: true).Marg(top: 6, bottom: 10));
        foreach (var ch in options.NotificationChannels)
        {
            var cid = ch.Id;
            var label = string.IsNullOrWhiteSpace(ch.Name) ? ch.Kind.ToString() : ch.Name;
            channelList.Children.Add(Line(
                Row(Badge(ch.Kind.ToString()).Marg(right: 8), Txt(label, 13, "Ink", true)),
                right: Btn("삭제", () =>
                {
                    space.Configure(space.Options with { NotificationChannels = space.Options.NotificationChannels.Where(x => x.Id != cid).ToArray() });
                    redraw();
                }, "Quiet")).Marg(bottom: 6));
        }
        channelList.Children.Add(Btn("채널 추가 (URL / Apprise)", () =>
        {
            var url = LensDialog.Prompt(owner, "외부 알림 채널 추가", "Webhook HTTPS URL 또는 Apprise URL을 입력하세요.");
            if (string.IsNullOrWhiteSpace(url))
                return;
            var name = LensDialog.Prompt(owner, "채널 이름", "알림 채널의 표시 이름을 입력하세요.", "내 알림");
            if (name == null)
                return;
            var kind = url.Contains("://", StringComparison.Ordinal) && !url.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                ? NotificationChannelKind.Apprise
                : url.Contains("discord.com/api/webhooks", StringComparison.OrdinalIgnoreCase) ? NotificationChannelKind.WebhookDiscord
                : url.Contains("hooks.slack.com", StringComparison.OrdinalIgnoreCase) ? NotificationChannelKind.WebhookSlack
                : NotificationChannelKind.Ntfy;
            var cfg = new NotificationChannelConfig
            {
                Name = name.Trim(),
                Kind = kind,
                Enabled = true,
                EndpointUrl = url.Trim(),
                IncludeValueBody = false,
                AllowPrivate = false
            };
            if (!cfg.Valid())
            {
                Warn(owner, "올바른 Webhook 또는 Apprise URL 형식이 아닙니다.");
                return;
            }
            space.Configure(space.Options with { NotificationChannels = space.Options.NotificationChannels.Append(cfg).Take(12).ToArray() });
            redraw();
        }, glyph: "\uE710").Marg(top: 6));

        var hubSection = Col(
            Txt("Ambient Context Hub · 외부 연동", 16, "Ink", true).Marg(bottom: 10),
            mcpEnabled,
            Txt("위젯 설정에서 ‘MCP 노출’을 켠 위젯만 Lens.Native.exe --mcp로 읽기 전용 조회됩니다.", 11, "Muted", wrap: true).Marg(top: 4),
            pushEnabled.Marg(top: 10),
            Row(Txt("선택적 HTTP 루프백 포트 (0 = Named Pipe만)", 12, "Soft").Marg(right: 8), pushPort).Marg(top: 6),
            Field("ici 실행 파일 경로 (선택, 비우면 자동 탐색)", iciPath).Marg(top: 12, bottom: 0));

        var close = Btn("lens 종료", shell.Quit, "Quiet");
        var version = typeof(Shell).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().First().InformationalVersion;
        return Line(Scroll(Col(Box(general, pad: 20), Box(hubSection, pad: 20).Marg(top: 16), Box(channelList, pad: 20).Marg(top: 16), Box(backup, pad: 20).Marg(top: 16), Box(ext, pad: 20).Marg(top: 16),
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

    public static void ExportPortable(Window owner, Workspace space)
    {
        var pass = LensDialog.Prompt(owner, "이동식 백업 암호", "다른 PC에서도 복원할 수 있는 암호(8자 이상)를 입력하세요.", secret: true, confirmLabel: "다음");
        if (pass == null)
            return;
        if (pass.Length < 8)
        {
            Warn(owner, "백업 암호는 8자 이상으로 입력하세요.");
            return;
        }
        var confirm = LensDialog.Prompt(owner, "이동식 백업 암호 확인", "같은 암호를 한 번 더 입력하세요.", secret: true, confirmLabel: "저장 위치 선택");
        if (confirm == null)
            return;
        if (confirm != pass)
        {
            Warn(owner, "입력한 암호가 서로 다릅니다.");
            return;
        }
        var dlg = new SaveFileDialog { Filter = "lens 설정 백업|*.lensbackup", FileName = "lens-portable-" + DateTime.Now.ToString("yyyyMMdd") + ".lensbackup" };
        if (dlg.ShowDialog(owner) != true)
            return;
        var temp = dlg.FileName + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, space.Store.ExportPortable(pass));
            File.Move(temp, dlg.FileName, true);
            Info(owner, "암호로 보호된 이동식 백업을 저장했습니다.");
        }
        catch (InvalidDataException ex) { Warn(owner, ex.Message); }
        catch (Exception) { Warn(owner, "이동식 백업을 저장할 수 없습니다."); }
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
            var bytes = File.ReadAllBytes(dlg.FileName);
            Backup previewed;
            if (PortableBackup.IsPortable(bytes))
            {
                var pass = LensDialog.Prompt(owner, "이동식 백업 암호 입력", "이 백업 파일의 암호를 입력하세요.", secret: true, confirmLabel: "열기");
                if (pass == null)
                    return;
                previewed = shell.Space.Store.PreviewPortableBackup(bytes, pass);
            }
            else
                previewed = shell.Space.Store.PreviewBackup(bytes);
            var plan = shell.Space.Store.PlanRestore(previewed);
            if (!DiagnosticsView.ConfirmRestore(owner, plan))
                return;
            shell.Space.Restore(plan.Backup);
            shell.Relocate();
            redraw();
        }
        catch (InvalidDataException ex) { Warn(owner, ex.Message); }
        catch (Exception) { Warn(owner, "복원할 수 없습니다. 같은 PC·계정이거나 올바른 백업 암호인지 확인하세요."); }
    }
}
