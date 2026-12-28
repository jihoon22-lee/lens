using static Lens.Desktop.Views.Ui;

namespace Lens.Desktop.Views;

internal sealed partial class ManagerWindow
{
    FrameworkElement DiagnosticsPage()
    {
        // Counts only. Never include widget names, page URLs, messages or profile paths.
        var widgets = Space.Widgets.ToArray();
        var renderer = Space.Renderer;
        var storage = Space.Store;
        var live = Col(Txt("위젯과 갱신", 16, "Ink", true));
        void Item(string label, int value)
        {
            live.Children.Add(Line(Txt(label, 13, "Soft"), right: Txt(value.ToString("N0"), 14, "Ink", true)).Marg(top: 10));
        }
        Item("사용 중인 위젯", widgets.Length);
        Item("직접 갱신 전용", widgets.Count(w => w.DirectOnly));
        Item("일시정지", widgets.Count(Space.Paused));
        Item("최근 갱신 실패", widgets.Count(w => Space.Last(w.Id).Error.Length > 0));
        Item("네트워크 재시도 대기", widgets.Count(w => Space.Last(w.Id).NetworkFailures > 0 && Space.Next(w).HasValue));
        Item("이번 실행에서 연 페이지", renderer.Navigations);
        Item("이번 실행에서 캡처한 영역", renderer.Captures);
        Item("동시 갱신 창 최댓값", renderer.PeakSurfaces);
        var data = Col(Txt("저장소와 복구", 16, "Ink", true));
        if (storage.UnreadableCount > 0)
            data.Children.Add(Txt($"저장된 자료 {storage.UnreadableCount}건을 읽지 못했습니다. 읽을 수 없는 위젯은 제외했습니다. 정상 위젯은 그대로 사용할 수 있습니다.",
                13, "Warning", wrap: true).Marg(top: 10));
        if (storage.SettingsDamaged)
            data.Children.Add(Txt("공통 설정을 읽을 수 없어 자동 갱신을 중단했습니다. 설정을 저장하거나 백업을 복원하세요.", 13, "Warning", wrap: true).Marg(top: 8));
        if (Space.RecoveryWarning.Length > 0)
            data.Children.Add(Txt(Space.RecoveryWarning, 13, "Warning", wrap: true).Marg(top: 8));
        data.Children.Add(Txt("설정 변경과 복원 전에 현재 Windows 계정으로 보호된 설정 백업을 만듭니다. 최근 5개를 보관합니다. 웹 이미지, 변경 기록과 로그인 정보는 제외합니다.", 13, "Soft", wrap: true).Marg(top: 10));
        var open = Btn("복구 폴더 열기", () =>
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Space.Recovery.DirectoryPath) { UseShellExecute = true });
            }
            catch (Exception) { Warn(this, "복구 폴더에 접근할 수 없습니다."); }
        });
        open.IsEnabled = Directory.Exists(Space.Recovery.DirectoryPath);
        data.Children.Add(Row(open.Marg(right: 8), Btn("백업 복원", Restore)).Marg(top: 12));
        var events = Col(Txt("최근 시스템 이벤트", 16, "Ink", true),
            Txt("오류 범주와 시각만 보관합니다. 주소·위젯 이름·웹 내용은 기록하지 않습니다.", 12, "Muted", wrap: true).Marg(top: 6));
        var recent = Space.Diagnostics.Snapshot().Take(20).ToArray();
        if (recent.Length == 0)
            events.Children.Add(Txt("기록된 시스템 이벤트가 없습니다.", 13, "Soft").Marg(top: 10));
        else
            foreach (var ev in recent)
                events.Children.Add(Line(Txt(ev.Category + "  ·  " + ev.Code, 13, "Soft"),
                    right: Txt(ev.Time.LocalDateTime.ToString("MM.dd HH:mm:ss"), 12, "Muted")).Marg(top: 8));
        var head = Line(Txt("로컬 진단", 25, "Ink", true), right: Btn("새로고침", () => Redraw(true), "Quiet", "\uE72C"));
        return Line(Scroll(Col(Box(live, pad: 18), Box(data, pad: 18).Marg(top: 14), Box(events, pad: 18).Marg(top: 14)).Marg(right: 10)),
            top: Col(head, Txt("이 PC에서만 확인하며 외부로 전송하지 않습니다.", 13, "Muted", wrap: true).Marg(top: 6, bottom: 15)));
    }

    bool ConfirmRestore(RestorePreview plan)
    {
        var dialog = new Window { Owner = this };
        Frame(dialog, "백업 복원 미리보기", 570, 530);
        dialog.MinWidth = Math.Min(dialog.Width, 380);
        dialog.MinHeight = Math.Min(dialog.Height, 290);
        var list = Col();
        void Section(string title, string[] names, bool warning = false)
        {
            list.Children.Add(Txt($"{title}  {names.Length}개", 14, warning ? "Warning" : "Ink", true).Marg(top: 12));
            foreach (var name in names)
                list.Children.Add(Txt(name, 13, "Soft", wrap: true).Marg(top: 5));
        }
        Section("추가", plan.Added);
        Section("기존 설정 변경", plan.Changed);
        Section("변경 중 대상 교체", plan.ReplacedTargets, true);
        list.Children.Add(Txt($"동일한 설정  {plan.Unchanged}개", 14, "Ink", true).Marg(top: 12));
        var cancel = Btn("취소", dialog.Close);
        cancel.IsCancel = true;
        var accept = Btn("복원", () => dialog.DialogResult = true, "Primary");
        dialog.Content = Line(Scroll(list), top: Col(Txt("복원할 설정", 22, "Ink", true),
            Txt("현재 설정을 먼저 백업합니다. 같은 ID의 위젯과 공통 설정을 덮어쓰며 다른 위젯은 유지합니다. 대상이 바뀌면 이전 기록은 남기고 최근 값을 초기화합니다.", 13, "Soft", wrap: true).Marg(top: 10, bottom: 8)),
            bottom: Line(new Border(), right: Row(cancel.Marg(right: 8), accept)).Marg(top: 14)).Marg(22, 18, 22, 18);
        return dialog.ShowDialog() == true;
    }
}
