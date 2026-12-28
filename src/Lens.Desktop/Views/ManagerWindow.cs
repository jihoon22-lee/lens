using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using System.Windows.Shapes;
using Lens.Desktop.Browser;
using Win = Lens.Desktop.Platform.Windows;
using static Lens.Desktop.Views.Ui;

namespace Lens.Desktop.Views;

internal sealed partial class ManagerWindow : Window
{
    readonly Shell shell;
    Workspace Space => shell.Space;
    readonly StackPanel nav = new();
    readonly Grid page = new();
    readonly Border confirmation = new() { Visibility = Visibility.Collapsed };
    readonly DispatcherTimer render = new() { Interval = TimeSpan.FromMilliseconds(140) };
    readonly DispatcherTimer dismiss = new() { Interval = TimeSpan.FromSeconds(10) };
    string section = "all";
    string query = "";
    Guid? historyId;
    long historyRevision;
    bool exiting;
    readonly TextBox search = new() { MinHeight = 34 };
    Button? peek;
    WrapPanel? cards;
    readonly Dictionary<Guid, FrameworkElement> visibleCards = [];
    readonly HashSet<Guid> dirty = [];
    public ManagerWindow(Shell desktop)
    {
        shell = desktop;
        Frame(this, "lens", 1060, 716);
        MinHeight = Math.Min(560, Height);
        MinWidth = Math.Min(780, Width);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var brand = Row(new Image { Source = Ui.Icon(), Width = 32, Height = 32 },
            Txt("lens", 25, "Ink", true).Marg(left: 10)).Marg(12, 12, 0, 28);
        var side = Box(Line(Scroll(nav), top: brand, bottom: Col(
            NavButton("settings", "설정", "\uE713", null),
            Btn("트레이에서 계속 실행", Hide, "Quiet", "\uE74A", "창을 숨겨도 계속 갱신합니다.")).Marg(top: 10)), "Card", 13, 0, "Stroke");
        side.BorderThickness = new Thickness(0, 0, 1, 0);
        side.Width = 194;
        Content = Line(Line(page, top: confirmation.Marg(bottom: 14)).Marg(28, 24, 24, 22), left: side);
        dismiss.Tick += (_, _) => Dismiss();
        search.Named("위젯 검색");
        search.ToolTip = "이름, 그룹, 웹사이트 검색";
        search.TextChanged += (_, _) => { query = search.Text; RefreshCards(); };
        render.Tick += (_, _) => { render.Stop(); Redraw(false); };
        IsVisibleChanged += (_, _) => { if (IsVisible) Redraw(true); };
        SourceInitialized += (_, _) => Win.TitleBar(this);
        Closing += (_, e) => { if (!exiting) { e.Cancel = true; Hide(); } };
        PreviewKeyDown += (_, e) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.Control)
                return;
            if (e.Key == Key.Z && Keyboard.FocusedElement is not TextBoxBase && Space.Trash.FirstOrDefault() is { } lastRemoved)
            {
                e.Handled = true;
                RestoreWidget(lastRemoved.Id);
            }
            if (e.Key == Key.N)
            {
                e.Handled = true;
                shell.Browse("");
            }
            if (e.Key == Key.F)
            {
                e.Handled = true;
                Navigate("all");
                search.Focus();
                search.SelectAll();
            }
        };
    }

    public void Destroy()
    {
        exiting = true;
        render.Stop();
        dismiss.Stop();
        Close();
    }
    void Dismiss()
    {
        dismiss.Stop();
        confirmation.Child = null;
        confirmation.Visibility = Visibility.Collapsed;
    }
    void RestoreWidget(Guid id)
    {
        Space.UndoDelete(id);
        Navigate("all");
    }
    public void ShowUndo(Widget widget)
    {
        Navigate("all");
        confirmation.Child = Box(Line(Txt(widget.Name + " 위젯을 휴지통으로 옮겼습니다.", 13, "Accent", true),
            right: Row(Btn("실행 취소", () => RestoreWidget(widget.Id), "Quiet"), Tool("\uE711", "닫기", Dismiss))), "Mint", 10, 10, null);
        confirmation.Visibility = Visibility.Visible;
        dismiss.Start();
    }
    FrameworkElement TrashPage()
    {
        var panel = Col(Txt("복원하면 위젯과 기록, 배치가 돌아옵니다. 영구 삭제한 항목은 복원할 수 없습니다.", 13, "Soft", wrap: true).Marg(bottom: 16));
        foreach (var w in Space.Trash)
        {
            var actions = Row(Btn("복원", () => RestoreWidget(w.Id), "Quiet"), Btn("영구 삭제", () =>
            {
                if (!Ask(this, $"‘{w.Name}’ 위젯과 기록을 영구 삭제할까요? 되돌릴 수 없습니다."))
                    return;
                Space.Purge(w.Id);
                Redraw(true);
            }));
            panel.Children.Add(Box(Line(Col(Txt(w.Name, 15, "Ink", true), Txt(Workspace.Time(w.RemovedAt) + " 삭제", 12, "Muted")), right: actions)).Marg(bottom: 9));
        }
        return Line(Scroll(panel), top: Txt("휴지통", 25, "Ink", true).Marg(bottom: 20));
    }
    public void ConfirmAdded(Widget w)
    {
        Navigate("all");
        string message = shell.ShortcutRegistered ? "Ctrl + Alt + L로 위젯을 모아 볼 수 있습니다." : "위젯을 모아 보거나 창을 숨기고 배치해 보세요.";
        var label = Col(Txt(w.Name + " 위젯을 바탕화면에 추가했습니다.", 13, "Accent", true),
            Txt(message, 12, "Soft", wrap: true).Marg(top: 3));
        confirmation.Child = Box(Line(label, right: Row(Btn("위젯 보기", () =>
        {
            Dismiss();
            Hide();
            shell.ShowWidgets(true);
        }, "Quiet"), Tool("\uE711", "닫기", Dismiss))), "Mint", 10, 10, null);
        confirmation.Visibility = Visibility.Visible;
        dismiss.Start();
    }
    public void ScheduleRefresh(Guid? id = null)
    {
        if (id.HasValue)
            dirty.Add(id.Value);
        if (!exiting && IsVisible && !render.IsEnabled)
            render.Start();
    }
    public void ShowHistory(Guid? id)
    {
        historyId = id;
        historyDays = 0;
        alertsOnly = false;
        historyLimit = 20;
        Navigate("history");
    }
    void Navigate(string next)
    {
        Dismiss();
        section = next;
        search.Text = "";
        Redraw(true);
    }
    Button NavButton(string key, string label, string glyph, int? count)
    {
        bool selected = section == key;
        var color = selected ? "Accent" : "Soft";
        var b = Btn(label, () =>
        {
            if (key == "history")
                ShowHistory(null);
            else
                Navigate(key);
        }, "Quiet").Marg(bottom: 4);
        b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        b.Height = 40;
        b.SetResourceReference(Button.BackgroundProperty, selected ? "Mint" : "Card");
        b.Content = Line(Txt(label, 13, color, selected), left: Glyph(glyph, 16, color).Marg(2, 0, 12),
            right: count.HasValue ? Txt(count.ToString()!, 12, color).Marg(6) : null);
        return b;
    }
    void Navigation()
    {
        nav.Children.Clear();
        var items = Space.Widgets.ToArray();
        nav.Children.Add(NavButton("all", "모든 위젯", "\uE80A", items.Length));
        nav.Children.Add(NavButton("issues", "확인 필요", "\uE7BA", items.Count(w => Space.Last(w.Id).Error != "")));
        nav.Children.Add(NavButton("paused", "일시정지", "\uE769", items.Count(Space.Paused)));
        nav.Children.Add(NavButton("history", "변경 기록", "\uE81C", null));
        var problems = Space.Store.UnreadableCount + (Space.RecoveryWarning.Length == 0 ? 0 : 1);
        nav.Children.Add(NavButton("diagnostics", problems > 0 ? "진단 · 확인 필요" : "로컬 진단", "\uE9D9", problems > 0 ? problems : null));
        if (Space.Trash.Any())
            nav.Children.Add(NavButton("trash", "휴지통", "\uE74D", Space.Trash.Count()));
        else if (section == "trash")
            section = "all";
        var groups = items.Where(w => w.Group != "").GroupBy(w => w.Group).OrderBy(g => g.Key).ToArray();
        if (groups.Length > 0)
        {
            nav.Children.Add(Txt("그룹", 12, "Muted", true).Marg(10, 24, 0, 8));
            foreach (var group in groups)
                nav.Children.Add(NavButton("g:" + group.Key, group.Key, "\uE8B7", group.Count()));
        }
        if (section.StartsWith("g:") && !groups.Any(g => "g:" + g.Key == section))
            section = "all";
    }
    void Redraw(bool full)
    {
        if (exiting)
            return;
        var before = section;
        Navigation();
        full |= before != section;
        if (peek != null)
            peek.Content = PeekLabel();
        if (!full && (section is "settings" or "diagnostics" || section == "history" && historyRevision == Space.Store.HistoryRevision))
            return;
        if (!full && cards != null && Space.Widgets.Any() && section != "history")
        {
            RefreshCards();
            return;
        }
        cards = null;
        visibleCards.Clear();
        dirty.Clear();
        if (search.Parent is Panel host)
            host.Children.Remove(search);
        page.Children.Clear();
        switch (section)
        {
            case "diagnostics":
                page.Children.Add(DiagnosticsPage());
                return;
            case "trash":
                page.Children.Add(TrashPage());
                return;
            case "settings":
                page.Children.Add(SettingsPage());
                return;
            case "history":
                historyRevision = Space.Store.HistoryRevision;
                page.Children.Add(HistoryPage());
                return;
        }
        if (!Space.Widgets.Any())
        {
            page.Children.Add(Welcome());
            return;
        }
        var title = section switch
        {
            "all" => "내 위젯",
            "issues" => "확인 필요",
            "paused" => "일시정지",
            _ => section[2..]
        };
        var add = Btn("위젯 추가", () => shell.Browse(""), "Primary", "\uE710");
        var head = Line(Txt(title, 25, "Ink", true), right: Row(
            Tool("\uE72C", "모두 갱신", () => _ = Space.RefreshVisible()).Marg(right: 6), add)).Marg(bottom: 19);
        peek = Btn("위젯 모아 보기 / 숨기기", shell.ToggleWidgets, "Quiet");
        peek.Content = PeekLabel();
        peek.ToolTip = shell.ShortcutRegistered ? "Ctrl + Alt + L" : "다른 앱에서 단축키를 사용하고 있습니다.";
        var line = Line(search, left: Row(Glyph("\uE721", 14, "Muted").Marg(right: 7), Txt("검색", 12, "Soft").Marg(right: 12)), right: peek.Marg(12));
        cards = new WrapPanel();
        cards.SizeChanged += (_, e) => { if (e.WidthChanged) SizeCards(); };
        var scroller = Scroll(cards);
        scroller.Padding = new Thickness(0, 0, 1, 0);
        var header = Col(head, line);
        if (section.StartsWith("g:"))
        {
            var group = section[2..];
            var actions = new WrapPanel();
            void ToggleGroup(bool pause)
            {
                Space.ToggleGroup(group, pause);
                Redraw(true);
            }
            actions.Children.Add(Btn(Space.Options.HiddenGroups.Contains(group) ? "그룹 표시" : "그룹 숨기기", () => ToggleGroup(false), "Quiet"));
            actions.Children.Add(Btn(Space.Options.PausedGroups.Contains(group) ? "그룹 재개" : "그룹 일시정지", () => ToggleGroup(true), "Quiet"));
            var refresh = Btn("그룹 갱신", () => _ = Space.RefreshGroup(group), "Quiet");
            refresh.IsEnabled = !Space.Options.PausedGroups.Contains(group);
            actions.Children.Add(refresh);
            header.Children.Add(actions.Marg(top: 8));
        }
        page.Children.Add(Line(scroller, top: header.Marg(bottom: 19)));
        RefreshCards();
    }
    FrameworkElement PeekLabel() => Row(Glyph("\uE7F4", 14).Marg(right: 8),
        Txt(shell.IsHidden ? "위젯 표시" : shell.IsPeeking ? "위젯 숨기기" : "모아 보기", 13, "Soft", true));
    void SizeCards()
    {
        if (cards == null || cards.ActualWidth < 100)
            return;
        var n = Math.Max(1, Math.Floor(cards.ActualWidth / 278));
        cards.ItemWidth = Math.Floor(cards.ActualWidth / n);
    }
    void RefreshCards()
    {
        if (cards == null)
            return;
        var next = new Dictionary<Guid, FrameworkElement>();
        int index = 0;
        foreach (var w in Space.Widgets.Reverse())
        {
            if (section == "issues" && Space.Last(w.Id).Error == "")
                continue;
            if (section == "paused" && !Space.Paused(w))
                continue;
            if (section.StartsWith("g:") && section[2..] != w.Group)
                continue;
            if (!string.IsNullOrWhiteSpace(query) &&
                !(w.Name + " " + w.Group + " " + Host(w.Url)).Contains(query.Trim(), StringComparison.CurrentCultureIgnoreCase))
                continue;
            var item = !dirty.Contains(w.Id) && visibleCards.TryGetValue(w.Id, out var old) ? old : Card(w);
            next.Add(w.Id, item);
            if (index >= cards.Children.Count || cards.Children[index] != item)
            {
                if (index < cards.Children.Count && !cards.Children.Contains(item) && visibleCards.ContainsKey(w.Id))
                    cards.Children.RemoveAt(index);
                if (cards.Children.Contains(item))
                    cards.Children.Remove(item);
                cards.Children.Insert(index, item);
            }
            index++;
        }
        dirty.Clear();
        visibleCards.Clear();
        foreach (var pair in next)
            visibleCards.Add(pair.Key, pair.Value);
        if (cards.Children.Count > index)
            cards.Children.RemoveRange(index, cards.Children.Count - index);
        if (index == 0)
            cards.Children.Add(Txt(section == "issues" ? "확인이 필요한 위젯이 없습니다." : "조건에 맞는 위젯이 없습니다.", 14, "Muted"));
        SizeCards();
    }
    FrameworkElement Card(Widget w)
    {
        var id = w.Id;
        var state = Space.Last(id);
        var body = Box(WidgetBody.Build(w, state, true), "Page", 3, 8, null);
        body.Height = 119;
        body.ClipToBounds = true;
        body.Cursor = Cursors.Hand;
        body.ToolTip = Space.Summary(w);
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
        var head = Line(Col(name, Txt(Host(w.Url) + (w.Group == "" ? "" : "  ·  " + w.Group), 12, "Muted").Marg(top: 3)),
            right: more).Marg(bottom: 12);
        var show = Tool(w.Layout.Hidden ? "\uED1A" : "\uE7B3", w.Layout.Hidden ? "위젯 표시" : "위젯 숨기기", () =>
        {
            var current = Space.Find(id);
            if (current == null)
                return;
            Space.Layout(id, current.Layout with
            {
                Hidden = !current.Layout.Hidden
            });
            if (current.Layout.Hidden)
                shell.ShowWidgets(true);
        });
        show.IsEnabled = !Space.Options.HiddenGroups.Contains(w.Group);
        var activity = Col(Badge(Space.Status(w), state.Error != "" || Space.Paused(w)));
        if (!Space.IsBusy(w.Id) && state.Attempted != null && Space.Next(w) is { } next)
            activity.Children.Add(Txt("다음 갱신  " + next.LocalDateTime.ToString("HH:mm"), 11, "Muted").Marg(left: 5, top: 2));
        var bottom = Line(activity,
            right: Row(show, Tool("\uE72C", "갱신", () => shell.Refresh(id)), Tool("\uE713", "위젯 설정", () => shell.Edit(id)))).Marg(top: 7);
        var panel = Col(head, body, bottom);
        if (Space.Options.HiddenGroups.Contains(w.Group))
            panel.Children.Add(Txt("그룹 숨김", 11, "Muted"));
        if (state.Last != null && (state.Error.Length > 0 || Space.Paused(w) || w.DirectOnly))
            panel.Children.Add(Txt("최근 성공  " + Workspace.Time(state.Last.Time), 11, "Muted").Marg(top: 4));
        if (state.Error != "")
        {
            panel.Children.Add(Txt(state.Error, 12, "Warning", wrap: true).Marg(top: 6));
            var primaryLabel = state.FailureKind == ErrorKind.AuthRequired ? "로그인하고 다시 확인" : "원본 확인";
            panel.Children.Add(Row(Btn(primaryLabel, () => shell.OpenSource(id), "Quiet"),
                Btn("다시 선택", () => shell.Browse(w.Url, w, true), "Quiet")));
        }
        if (!w.Target.CanRefresh && state.Error == "")
            panel.Children.Add(Btn("자동 갱신을 위해 다시 선택", () => shell.Browse(w.Url, w, true), "Quiet"));
        if (w.Layout.PassThrough)
            panel.Children.Add(Btn("클릭 통과 해제", () => Space.Layout(id, w.Layout with { PassThrough = false }), "Quiet"));
        if (state.MissedFrom != null)
            panel.Children.Add(Txt("최근 관측 공백   " + Workspace.Time(state.MissedFrom) + " – " + Workspace.Time(state.MissedUntil), 11, "Muted").Marg(top: 5));
        var c = Box(panel).Marg(0, 0, 12, 12);
        c.VerticalAlignment = VerticalAlignment.Top;
        return c;
    }

    FrameworkElement Welcome()
    {
        var intro = Txt("자주 보는 부분만 골라\n바탕화면에 놓으세요", 30, "Ink", true);
        intro.LineHeight = 43;
        intro.TextAlignment = TextAlignment.Center;
        var desc = Txt("주소 입력  →  영역 선택  →  미리보기에서 바탕화면에 추가", 14, "Soft", wrap: true);
        desc.TextAlignment = TextAlignment.Center;
        var url = new TextBox { FontSize = 14, MinHeight = 44, Padding = new Thickness(14, 8, 14, 8), BorderThickness = new Thickness(0) };
        url.Named("웹 주소");
        var prompt = Txt("웹 주소를 붙여넣으세요", 14, "Muted").Marg(14);
        prompt.IsHitTestVisible = false;
        url.TextChanged += (_, _) => prompt.Visibility = url.Text.Length == 0 ? Visibility.Visible : Visibility.Hidden;
        void Go()
        {
            if (url.Text.Length == 0)
            {
                shell.Browse("");
                return;
            }
            if (!TryUrl(url.Text, out var target))
            {
                Warn(this, "웹 주소를 확인하세요.");
                return;
            }
            shell.Browse(target);
        }
        url.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Go(); } };
        var form = Box(Line(Layers(url, prompt), right: Btn("웹 열기", Go, "Primary", "\uE8A7").Marg(0, 2, 2, 2)), "Card", 5, 13);
        form.MaxWidth = 530;
        var example = Btn("예제 페이지에서 만들어 보기", () => shell.Browse(Wire.Demo), "Quiet", "\uE7C3");
        example.HorizontalAlignment = HorizontalAlignment.Center;
        example.ToolTip = "로그인 없이 숫자, 표, 그래프를 선택해 볼 수 있습니다.";
        var main = Col(Illustration(), intro.Marg(top: 18), desc.Marg(top: 14),
            form.Marg(top: 28), example.Marg(top: 14));
        main.VerticalAlignment = VerticalAlignment.Center;
        main.MaxWidth = 560;
        var foot = Txt("주소와 선택한 조각은 이 PC에 저장됩니다.", 12, "Muted");
        foot.TextAlignment = TextAlignment.Center;
        return Line(Scroll(main), bottom: foot.Marg(top: 21));
    }
    FrameworkElement Illustration()
    {
        var c = new Canvas { Width = 398, Height = 182, HorizontalAlignment = HorizontalAlignment.Center };
        void Put(UIElement e, double x, double y)
        {
            Canvas.SetLeft(e, x);
            Canvas.SetTop(e, y);
            c.Children.Add(e);
        }
        var backdrop = Box(null, "Mint", 0, 78, null);
        backdrop.Width = 348;
        backdrop.Height = 146;
        Put(backdrop, 27, 16);
        var list = Col(Txt("스터디룸 예약", 12, "Ink", true).Marg(bottom: 10));
        foreach (var name in new[] { "소나무", "자작나무", "단풍나무" })
            list.Children.Add(Line(Txt(name, 11, "Soft"), right: Txt(name == "자작나무" ? "가능" : "마감", 11, name == "자작나무" ? "Accent" : "Muted", true)).Marg(bottom: 7));
        Put(Box(list).WidthOf(166), 211, 10);
        var trend = new System.Windows.Shapes.Path
        {
            Stroke = B("Accent"),
            StrokeThickness = 2.5,
            StrokeLineJoin = PenLineJoin.Round,
            Data = Geometry.Parse("M0 36 L18 29 32 31 52 16 72 28 88 27 116 10 131 15 152 4"),
            Fill = Brushes.Transparent
        };
        Put(Box(Col(Txt("오늘의 남은 좌석", 12, "Soft", true), Line(Txt("12석", 25, "Ink", true), right: Badge("+3")).Marg(top: 4),
            trend.Marg(top: 9))).WidthOf(190), 18, 37);
        var icon = Box(new Image { Source = Ui.Icon(), Width = 38, Height = 38 }, "Card", 4, 13, null);
        Put(icon, 252, 123);
        return c;
    }
}
