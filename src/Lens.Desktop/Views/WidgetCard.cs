using System.Windows.Controls.Primitives;
using System.Windows.Input;
using static Lens.Desktop.Views.Ui;

namespace Lens.Desktop.Views;

internal static class WidgetCard
{
    public static FrameworkElement Build(Shell shell, Widget w)
    {
        var space = shell.Space;
        var id = w.Id;
        var state = space.Last(id);
        var isVisual = (!w.Compact || state.Last?.Reading.Kind == "area") && state.Last != null;
        var previewContent = WidgetBody.Build(w, state, true);
        if (isVisual)
        {
            var matte = Box(previewContent, "ImageMatte", 4, 7, "Line");
            matte.HorizontalAlignment = HorizontalAlignment.Stretch;
            matte.VerticalAlignment = VerticalAlignment.Stretch;
            previewContent = matte;
        }
        var body = Box(previewContent, "SurfaceSubtle", isVisual ? 6 : 3, 9, null);
        body.Height = 122;
        body.ClipToBounds = true;
        body.Cursor = Cursors.Hand;
        body.ToolTip = space.Summary(w);
        body.Focusable = true;
        body.Named(w.Name + " 설정 열기");
        body.KeyDown += (_, e) => { if (e.Key is Key.Enter or Key.Space) { e.Handled = true; shell.Edit(id); } };
        body.MouseLeftButtonUp += (_, _) => shell.Edit(id);

        var more = Tool("\uE712", "더 보기", () => { });
        more.Click += (_, _) =>
        {
            var menu = shell.Actions(w);
            menu.PlacementTarget = more;
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
        };
        var name = Txt(w.Name, 15, "Ink", true);
        name.ToolTip = w.Name;
        var meta = Host(w.Url) + (w.Group == "" ? "" : "  ·  " + w.Group);
        var head = Line(Col(name, Txt(meta, 12, "Muted").Marg(top: 3)), right: more).Marg(bottom: 11);

        var show = Tool(w.Layout.Hidden ? "\uED1A" : "\uE7B3", w.Layout.Hidden ? "위젯 표시" : "위젯 숨기기", () =>
        {
            var current = space.Find(id);
            if (current == null)
                return;
            space.Layout(id, current.Layout with { Hidden = !current.Layout.Hidden });
            if (current.Layout.Hidden)
                shell.ShowWidgets(true);
        });
        show.IsEnabled = !space.Options.HiddenGroups.Contains(w.Group);

        var warn = state.Error != "" || space.Paused(w);
        var activity = Col(Badge(space.Status(w), warn, dot: true));
        if (!space.IsBusy(w.Id) && state.Attempted != null && space.Next(w) is { } next)
            activity.Children.Add(Txt("다음 갱신  " + next.LocalDateTime.ToString("HH:mm"), 11, "Muted").Marg(left: 4, top: 4));

        var bottom = Line(activity,
            right: Row(show, Tool("\uE72C", "갱신", () => shell.Refresh(id)), Tool("\uE713", "위젯 설정", () => shell.Edit(id)))).Marg(top: 9);

        var panel = Col(head, body, bottom);
        if (space.Options.HiddenGroups.Contains(w.Group))
            panel.Children.Add(Txt("그룹 숨김", 11, "Muted").Marg(top: 4));
        if (state.Last != null && (state.Error.Length > 0 || space.Paused(w) || w.DirectOnly))
            panel.Children.Add(Txt("최근 성공  " + Workspace.Time(state.Last.Time), 11, "Muted").Marg(top: 4));
        if (space.ActiveHealingProposal(id) is { Candidates.Length: > 0 } proposal)
        {
            var cand = proposal.Candidates[0];
            panel.Children.Add(Row(
                Badge($"치유 제안 ({Math.Round(cand.Confidence * 100)}%)", dot: true).Marg(right: 6),
                Btn("확인", () => shell.Edit(id), "Quiet"),
                Btn("무시", () => space.RejectHealingProposal(id), "Quiet")).Marg(top: 6));
        }
        if (state.Error != "")
        {
            panel.Children.Add(Txt(state.Error, 12, "Warning", wrap: true).Marg(top: 6));
            var primaryLabel = state.FailureKind == ErrorKind.AuthRequired ? "로그인하고 다시 확인" : "원본 확인";
            panel.Children.Add(Row(Btn(primaryLabel, () => shell.OpenSource(id), "Quiet"),
                Btn("다시 선택", () => shell.Browse(w.Url, w, true), "Quiet")).Marg(top: 2));
        }
        if (!w.Target.CanRefresh && state.Error == "")
            panel.Children.Add(Btn("자동 갱신을 위해 다시 선택", () => shell.Browse(w.Url, w, true), "Quiet").Marg(top: 2));
        if (w.Layout.PassThrough)
            panel.Children.Add(Btn("클릭 통과 해제", () => space.Layout(id, w.Layout with { PassThrough = false }), "Quiet").Marg(top: 2));
        if (state.MissedFrom != null)
            panel.Children.Add(Txt("최근 관측 공백   " + Workspace.Time(state.MissedFrom) + " – " + Workspace.Time(state.MissedUntil), 11, "Muted").Marg(top: 5));

        var card = Box(panel, "Card", 15, 13).Marg(0, 0, 14, 14);
        card.VerticalAlignment = VerticalAlignment.Top;
        card.MouseEnter += (_, _) =>
        {
            card.SetResourceReference(Border.BackgroundProperty, "CardHover");
            card.SetResourceReference(Border.BorderBrushProperty, "Muted");
        };
        card.MouseLeave += (_, _) =>
        {
            card.SetResourceReference(Border.BackgroundProperty, "Card");
            card.SetResourceReference(Border.BorderBrushProperty, "Stroke");
        };
        return card;
    }

    public static FrameworkElement BuildRow(Shell shell, Widget w)
    {
        var space = shell.Space;
        var id = w.Id;
        var state = space.Last(id);
        var warn = state.Error != "" || space.Paused(w);
        var current = state.Last == null ? "—" : w.Target.Kind == "area" ? "영역 이미지" :
            Comparison.Describe(w, state.Last.Reading).Replace('\n', ' ');
        var more = Tool("\uE712", "더 보기", () => { });
        more.Click += (_, _) =>
        {
            var menu = shell.Actions(w);
            menu.PlacementTarget = more;
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
        };
        var left = Col(
            Row(StatusDot(warn ? "Warning" : "Accent", 7).Marg(right: 8), Txt(w.Name, 14, "Ink", true)),
            Txt(Host(w.Url) + (w.Group == "" ? "" : "  ·  " + w.Group) + "  ·  " + TypeName(w.Target.Kind), 11, "Muted").Marg(left: 15, top: 2));
        var valueText = Txt(current, 13, "Soft", true).WidthOf(200).Marg(right: 12);
        valueText.ToolTip = current;
        var actions = Row(
            valueText,
            Badge(space.Status(w), warn).Marg(right: 8),
            Tool("\uE72C", "갱신", () => shell.Refresh(id)),
            Tool("\uE713", "위젯 설정", () => shell.Edit(id)),
            more);
        var row = Box(Line(left, right: actions), "Card", 12, 10).Marg(0, 0, 10, 8);
        row.Cursor = Cursors.Hand;
        row.ToolTip = space.Summary(w);
        row.MouseLeftButtonUp += (_, e) => { if (e.OriginalSource is not Button) shell.Edit(id); };
        row.MouseEnter += (_, _) =>
        {
            row.SetResourceReference(Border.BackgroundProperty, "CardHover");
            row.SetResourceReference(Border.BorderBrushProperty, "Muted");
        };
        row.MouseLeave += (_, _) =>
        {
            row.SetResourceReference(Border.BackgroundProperty, "Card");
            row.SetResourceReference(Border.BorderBrushProperty, "Stroke");
        };
        return row;
    }
}
