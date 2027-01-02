using static Lens.Desktop.Views.Ui;

namespace Lens.Desktop.Views;

/// Builds the Fluent context menu for a widget across desktop windows, library cards and group boards.
internal static class WidgetMenuBuilder
{
    public static ContextMenu Build(Shell shell, Widget w)
    {
        var space = shell.Space;
        var id = w.Id;
        var menu = new ContextMenu { FontSize = 13 };
        bool compact = w.Compact && w.Target.Kind != "area";
        MenuItem Add(string text, Action action, bool? flag = null, MenuItem? parent = null)
        {
            var item = new MenuItem { Header = text, IsChecked = flag ?? false, IsCheckable = flag != null };
            item.Click += (_, e) => { if (ReferenceEquals(e.Source, item)) action(); };
            if (parent != null)
                parent.Items.Add(item);
            else
                menu.Items.Add(item);
            return item;
        }
        void Layout(Func<Position, Position> change)
        {
            if (space.Find(id) is { } item)
                space.Layout(id, change(item.Layout));
        }
        void EditState(Func<Widget, Widget> change)
        {
            if (space.Find(id) is { } item)
                space.AddOrEdit(change(item));
        }
        if (w.Source == SourceKind.Web)
            Add("원본 위치 열기", () => shell.OpenSource(id));
        Add("위젯 설정", () => shell.Edit(id));
        if (w.Source == SourceKind.Web && w.Target.Kind != "area")
            Add(compact ? "원본 모양으로 보기" : "간결하게 보기", () => EditState(x => x with { Compact = !compact }));
        Add("변경 기록", () => shell.History(id));
        if (w.Target.Kind == "value" || w.Rule.HasCellTarget)
            Add("추이 분석 (90일)", () => shell.Trend(id));
        else if (w.Target.Kind == "area")
            Add("시각 타임랩스 (90일)", () => shell.Trend(id));
        Add(w.DirectOnly ? "Chrome에서 갱신" : "지금 갱신", () => shell.Refresh(id));
        if (!w.DirectOnly)
            Add(w.Paused ? "자동 갱신 재개" : "자동 갱신 일시정지", () => EditState(x => x with { Paused = !x.Paused }));
        menu.Items.Add(new Separator());
        Add(w.Layout.Hidden ? "위젯 표시" : "위젯 숨기기", () => Layout(p => p with { Hidden = !p.Hidden }));
        Add("항상 위", () => Layout(p => p with { Top = !p.Top }), w.Layout.Top);
        Add("배치 잠금", () => Layout(p => p with { Locked = !p.Locked }), w.Layout.Locked);
        if (!compact && w.Source == SourceKind.Web)
            Add("제목바 표시", () => EditState(x => x with { Style = x.Style with { ShowHeader = !x.Style.ShowHeader } }), w.Style.ShowHeader);
        if (w.Target.Kind == "area")
            Add("비율 유지", () => EditState(x => x with { Style = x.Style with { LockAspect = !x.Style.LockAspect } }), w.Style.LockAspect);
        Add("마우스 클릭 통과", () =>
        {
            if (!w.Layout.PassThrough)
            {
                shell.Manage();
                if (!Ask(shell.Manager, "위젯을 클릭해도 아래 창으로 전달됩니다. 관리 화면의 더 보기에서 해제할 수 있습니다. 켤까요?"))
                    return;
            }
            Layout(p => p with { PassThrough = !p.PassThrough });
        }, w.Layout.PassThrough);
        var opacity = Add("불투명도", () => { });
        foreach (var f in new[] { 1.0, 0.9, 0.75, 0.55, 0.35 })
            Add($"{f:P0}", () => Layout(p => p with { Opacity = f }), Math.Abs(w.Layout.Opacity - f) < 0.001, opacity);
        if (!compact && w.Source == SourceKind.Web)
        {
            var z = Add("확대 · 축소", () => { });
            foreach (var f in new[] { 0.5, 0.75, 1, 1.25, 1.5, 2, 3, 4 })
                Add($"{f:P0}", () => Layout(p => p with { Zoom = f }), Math.Abs(w.Layout.Zoom - f) < 0.001, z);
        }
        menu.Items.Add(new Separator());
        if (w.Source == SourceKind.Web)
            Add("영역 다시 선택", () => shell.Browse(w.Url, w, true));
        Add("위젯 복제", () => { if (space.Find(id) is { } source) shell.ConfirmAdded(space.Duplicate(source)); });
        Add("위젯 삭제…", () =>
        {
            shell.Manage();
            if (Ask(shell.Manager, "‘" + w.Name + "’ 위젯을 휴지통으로 옮길까요? 갱신이 중단되고 기록과 배치는 보존됩니다.", danger: true, confirmLabel: "휴지통으로 이동"))
            {
                space.Delete(w.Id);
                shell.Manager.ShowUndo(w);
            }
        });
        return menu;
    }
}
