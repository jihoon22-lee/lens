using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Win = Lens.Desktop.Platform.Windows;
using static Lens.Desktop.Views.Ui;

namespace Lens.Desktop.Views;

internal sealed class ManagerWindow : Window
{
    readonly Shell shell;
    Workspace Space => shell.Space;
    readonly StackPanel nav = new();
    readonly Grid page = new();
    readonly Border confirmation = new() { Visibility = Visibility.Collapsed };
    readonly DispatcherTimer render = new() { Interval = TimeSpan.FromMilliseconds(140) };
    readonly DispatcherTimer dismiss = new() { Interval = TimeSpan.FromSeconds(10) };
    readonly HistoryView historyView = new();
    string section = "all";
    string query = "";
    long historyRevision;
    bool exiting;
    readonly TextBox search = new() { MinHeight = 34, BorderThickness = new Thickness(0), Background = Brushes.Transparent };
    readonly TextBlock searchHint = Txt("이름, 그룹, 사이트 검색 (Ctrl+F)", 13, "Muted");
    readonly Button clearSearch;
    readonly Border searchBar;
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
            Txt("lens", 24, "Ink", true).Marg(left: 10)).Marg(10, 10, 0, 26);
        var side = Box(Line(Scroll(nav), top: brand, bottom: Col(
            NavButton("settings", "설정", "\uE713", null),
            Btn("트레이에서 계속 실행", Hide, "Quiet", "\uE74A", "창을 숨겨도 계속 갱신합니다.")).Marg(top: 10)), "Card", 13, 0, "Stroke");
        side.BorderThickness = new Thickness(0, 0, 1, 0);
        side.Width = 204;
        Content = Line(Line(page, top: confirmation.Marg(bottom: 14)).Marg(28, 24, 24, 22), left: side);

        dismiss.Tick += (_, _) => Dismiss();
        search.SetResourceReference(FrameworkElement.StyleProperty, "PlainTextBox");
        search.Named("위젯 검색");
        search.ToolTip = "이름, 그룹, 웹사이트 검색";
        searchHint.IsHitTestVisible = false;
        searchHint.Margin = new Thickness(10, 0, 0, 0);
        clearSearch = Tool("\uE711", "검색 지우기", () => { search.Text = ""; search.Focus(); });
        clearSearch.MinHeight = 28;
        clearSearch.Padding = new Thickness(6, 2, 6, 2);
        clearSearch.Visibility = Visibility.Collapsed;
        searchBar = Box(Line(Layers(search, searchHint),
            left: Glyph("\uE721", 14, "Muted").Marg(10, 0, 2, 0),
            right: clearSearch), "Card", 2, 10);
        search.GotKeyboardFocus += (_, _) => searchBar.SetResourceReference(Border.BorderBrushProperty, "Focus");
        search.LostKeyboardFocus += (_, _) => searchBar.SetResourceReference(Border.BorderBrushProperty, "Stroke");
        search.TextChanged += (_, _) =>
        {
            query = search.Text;
            var empty = string.IsNullOrEmpty(query);
            searchHint.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            clearSearch.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
            RefreshCards();
        };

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
        historyView.Reset(id);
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
            right: count.HasValue ? Txt(count.ToString()!, 12, color, selected).Marg(6) : null);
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
        if (searchBar.Parent is Panel host)
            host.Children.Remove(searchBar);
        page.Children.Clear();
        switch (section)
        {
            case "diagnostics":
                page.Children.Add(DiagnosticsView.Build(this, shell, () => Redraw(true)));
                return;
            case "trash":
                page.Children.Add(TrashView.Build(this, Space, RestoreWidget, () => Redraw(true)));
                return;
            case "settings":
                page.Children.Add(SettingsView.Build(this, shell, () => Redraw(true)));
                return;
            case "history":
                historyRevision = Space.Store.HistoryRevision;
                page.Children.Add(historyView.Build(this, shell, () => Redraw(true)));
                return;
        }
        if (!Space.Widgets.Any())
        {
            page.Children.Add(WelcomeView.Build(this, shell));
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
            Tool("\uE72C", "모두 갱신", () => _ = Space.RefreshVisible()).Marg(right: 6), add)).Marg(bottom: 18);
        peek = Btn("위젯 모아 보기 / 숨기기", shell.ToggleWidgets, "Quiet");
        peek.Content = PeekLabel();
        peek.ToolTip = shell.ShortcutRegistered ? "Ctrl + Alt + L" : "다른 앱에서 단축키를 사용하고 있습니다.";
        var line = Line(searchBar, right: peek.Marg(left: 12));
        cards = new WrapPanel();
        cards.SizeChanged += (_, e) => { if (e.WidthChanged) SizeCards(); };
        var scroller = Scroll(cards);
        scroller.Padding = new Thickness(0, 0, 2, 0);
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
        page.Children.Add(Line(scroller, top: header.Marg(bottom: 18)));
        RefreshCards();
    }
    FrameworkElement PeekLabel() => Row(Glyph("\uE7F4", 14).Marg(right: 8),
        Txt(shell.IsHidden ? "위젯 표시" : shell.IsPeeking ? "위젯 숨기기" : "모아 보기", 13, "Soft", true));
    void SizeCards()
    {
        if (cards == null || cards.ActualWidth < 100)
            return;
        var n = Math.Max(1, Math.Floor(cards.ActualWidth / 282));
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
            var item = !dirty.Contains(w.Id) && visibleCards.TryGetValue(w.Id, out var old) ? old : WidgetCard.Build(shell, w);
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
            cards.Children.Add(Txt(section == "issues" ? "확인이 필요한 위젯이 없습니다." : "조건에 맞는 위젯이 없습니다.", 14, "Muted").Marg(top: 12));
        SizeCards();
    }
}
