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
    string kindFilter = "all";
    int sortMode;
    bool listView;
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
        string message = shell.ShortcutRegistered ? shell.ShortcutText + "로 위젯을 모아 볼 수 있습니다." : "위젯을 모아 보거나 창을 숨기고 배치해 보세요.";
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
        var addFeed = Tool("\uF093", "JSON · RSS 피드 추가", shell.AddFeed);
        var layoutBtn = Tool("\uF0E2", "배치 · 프리셋", () => { });
        layoutBtn.Click += (_, _) => OpenLayoutMenu(layoutBtn, section.StartsWith("g:") ? section[2..] : null);
        var head = Line(Txt(title, 25, "Ink", true), right: Row(
            layoutBtn.Marg(right: 4),
            Tool("\uE72C", "모두 갱신", () => _ = Space.RefreshVisible()).Marg(right: 4),
            addFeed.Marg(right: 6), add)).Marg(bottom: 18);
        peek = Btn("위젯 모아 보기 / 숨기기", shell.ToggleWidgets, "Quiet");
        peek.Content = PeekLabel();
        peek.ToolTip = shell.ShortcutRegistered ? shell.ShortcutText : "다른 앱에서 단축키를 사용하고 있습니다.";
        var sort = Choice("정렬", ["최신 추가순", "이름순", "최근 확인순", "다음 갱신순", "오류 우선"], sortMode).WidthOf(132);
        sort.SelectionChanged += (_, _) => { sortMode = Math.Max(0, sort.SelectedIndex); RefreshCards(resetOrder: true); };
        var toggleView = Tool(listView ? "\uF0E2" : "\uE8FD", listView ? "카드 보기" : "리스트 보기", () =>
        {
            listView = !listView;
            Redraw(true);
        });
        var line = Line(searchBar, right: Row(sort.Marg(left: 10), toggleView.Marg(left: 4), peek.Marg(left: 8)));
        var chips = new WrapPanel();
        foreach (var (key, label) in new[] { ("all", "전체"), ("value", "수치 · 상태"), ("list", "표 · 목록"), ("area", "원본 영역"), ("direct", "직접 갱신") })
        {
            var selected = kindFilter == key;
            var filterKey = key;
            var chip = Btn(label, () => { kindFilter = filterKey; Redraw(true); }, "Quiet");
            chip.MinHeight = 28;
            chip.Padding = new Thickness(10, 4, 10, 4);
            chip.FontSize = 12;
            if (selected)
            {
                chip.SetResourceReference(Button.BackgroundProperty, "Mint");
                chip.SetResourceReference(Control.ForegroundProperty, "Accent");
            }
            chips.Children.Add(chip.Marg(right: 4, top: 8));
        }
        cards = new WrapPanel();
        cards.SizeChanged += (_, e) => { if (e.WidthChanged) SizeCards(); };
        var scroller = Scroll(cards);
        scroller.Padding = new Thickness(0, 0, 2, 0);
        var header = Col(head, line, chips);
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
            actions.Children.Add(Btn(Space.Options.DockedGroups.Contains(group) ? "개별 위젯으로 분리" : "보드 창으로 모아 보기", () =>
            {
                Space.ToggleGroupDock(group);
                Redraw(true);
            }, "Quiet"));
            actions.Children.Add(Btn("그룹 이름 변경", () =>
            {
                var renamed = LensDialog.Prompt(this, "그룹 이름 변경", "새 그룹 이름을 입력하세요.", group, confirmLabel: "변경");
                if (string.IsNullOrWhiteSpace(renamed) || renamed.Trim() == group)
                    return;
                Space.RenameGroup(group, renamed);
                section = "g:" + renamed.Trim();
                Redraw(true);
            }, "Quiet"));
            header.Children.Add(actions.Marg(top: 8));
        }
        page.Children.Add(Line(scroller, top: header.Marg(bottom: 16)));
        RefreshCards();
    }
    FrameworkElement PeekLabel() => Row(Glyph("\uE7F4", 14).Marg(right: 8),
        Txt(shell.IsHidden ? "위젯 표시" : shell.IsPeeking ? "위젯 숨기기" : "모아 보기", 13, "Soft", true));
    void SizeCards()
    {
        if (cards == null || cards.ActualWidth < 100)
            return;
        if (listView)
        {
            cards.ItemWidth = Math.Max(300, Math.Floor(cards.ActualWidth));
            return;
        }
        var n = Math.Max(1, Math.Floor(cards.ActualWidth / 282));
        cards.ItemWidth = Math.Floor(cards.ActualWidth / n);
    }
    IEnumerable<Widget> OrderedWidgets()
    {
        var baseList = Space.Widgets.Reverse();
        return sortMode switch
        {
            1 => baseList.OrderBy(w => w.Name, StringComparer.CurrentCultureIgnoreCase),
            2 => baseList.OrderByDescending(w => Space.Last(w.Id).Last?.Time ?? DateTimeOffset.MinValue),
            3 => baseList.OrderBy(w => Space.Next(w) ?? DateTimeOffset.MaxValue),
            4 => baseList.OrderByDescending(w => Space.Last(w.Id).Error.Length > 0 ? 1 : 0).ThenBy(w => w.Name, StringComparer.CurrentCultureIgnoreCase),
            _ => baseList
        };
    }
    void RefreshCards(bool resetOrder = false)
    {
        if (cards == null)
            return;
        if (resetOrder)
        {
            cards.Children.Clear();
            visibleCards.Clear();
        }
        var next = new Dictionary<Guid, FrameworkElement>();
        int index = 0;
        foreach (var w in OrderedWidgets())
        {
            if (section == "issues" && Space.Last(w.Id).Error == "")
                continue;
            if (section == "paused" && !Space.Paused(w))
                continue;
            if (section.StartsWith("g:") && section[2..] != w.Group)
                continue;
            if (kindFilter == "direct" && !w.DirectOnly)
                continue;
            if (kindFilter is "value" or "list" or "area" && w.Target.Kind != kindFilter)
                continue;
            if (!string.IsNullOrWhiteSpace(query) &&
                !(w.Name + " " + w.Group + " " + Host(w.Url)).Contains(query.Trim(), StringComparison.CurrentCultureIgnoreCase))
                continue;
            var item = !dirty.Contains(w.Id) && visibleCards.TryGetValue(w.Id, out var old)
                ? old
                : listView ? WidgetCard.BuildRow(shell, w) : WidgetCard.Build(shell, w);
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
    void OpenLayoutMenu(FrameworkElement anchor, string? activeGroup)
    {
        var menu = new ContextMenu();
        void Add(string label, Action action)
        {
            var item = new MenuItem { Header = label };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        Add("오른쪽 사이드바 자동 정렬", () => shell.ArrangeWidgets(grid: false));
        Add("격자 자동 정렬", () => shell.ArrangeWidgets(grid: true));
        if (activeGroup != null)
            Add($"‘{activeGroup}’ 그룹만 격자 정렬", () => shell.ArrangeWidgets(grid: true, groupOnly: activeGroup));
        menu.Items.Add(new Separator());
        Add("레시피 내보내기 (.lensrecipe.json)…", () => ExportRecipe(activeGroup));
        Add("레시피 가져오기 (.lensrecipe.json)…", ImportRecipe);
        menu.Items.Add(new Separator());
        Add("현재 배치를 프리셋으로 저장…", () =>
        {
            var name = LensDialog.Prompt(this, "레이아웃 프리셋 저장", "현재 위젯의 위치·크기·표시 상태를 프리셋으로 저장합니다.", confirmLabel: "저장");
            if (string.IsNullOrWhiteSpace(name))
                return;
            try
            {
                Space.SavePreset(name);
                Info(this, $"‘{name.Trim()}’ 프리셋을 저장했습니다.");
            }
            catch (InvalidDataException ex) { Warn(this, ex.Message); }
        });
        var presets = Space.Options.Presets;
        if (presets.Length > 0)
        {
            menu.Items.Add(new Separator());
            foreach (var preset in presets)
            {
                var pName = preset.Name;
                Add("프리셋 적용  ·  " + pName, () => shell.ApplyPreset(pName));
            }
            var delMenu = new MenuItem { Header = "프리셋 삭제" };
            foreach (var preset in presets)
            {
                var pName = preset.Name;
                var delItem = new MenuItem { Header = pName };
                delItem.Click += (_, _) => Space.DeletePreset(pName);
                delMenu.Items.Add(delItem);
            }
            menu.Items.Add(delMenu);
        }
        menu.PlacementTarget = anchor;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    void ExportRecipe(string? activeGroup)
    {
        var targets = Space.Widgets
            .Where(w => activeGroup == null || w.Group == activeGroup)
            .ToArray();
        if (targets.Length == 0)
        {
            Info(this, "내보낼 위젯이 없습니다.");
            return;
        }
        var title = activeGroup != null ? $"{activeGroup} 레시피" : "내 lens 위젯 레시피";
        var exported = RecipePackage.Export(targets, title);
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "lens 레시피|*.lensrecipe.json|JSON 파일|*.json",
            FileName = "lens-widgets.lensrecipe.json"
        };
        if (dlg.ShowDialog(this) != true)
            return;
        try
        {
            File.WriteAllText(dlg.FileName, exported.Json, new System.Text.UTF8Encoding(false));
            var msg = exported.Warnings.Length == 0
                ? "인증 정보와 개인 설정이 제거된 .lensrecipe.json을 저장했습니다."
                : "레시피를 저장했습니다.\n\n" + string.Join('\n', exported.Warnings.Take(5));
            Info(this, msg);
        }
        catch (Exception) { Warn(this, "레시피 파일을 저장할 수 없습니다."); }
    }

    void ImportRecipe()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "lens 레시피|*.lensrecipe.json;*.json",
            CheckFileExists = true
        };
        if (dlg.ShowDialog(this) != true)
            return;
        try
        {
            var info = new FileInfo(dlg.FileName);
            if (info.Length > RecipePackage.MaxBytes)
                throw new InvalidDataException("레시피 파일 크기가 256KB를 초과합니다.");
            var json = File.ReadAllText(dlg.FileName, System.Text.Encoding.UTF8);
            var imported = RecipePackage.Import(json, null, Space.Options.AllowPrivateFeeds);
            var names = string.Join(", ", imported.Widgets.Take(5).Select(w => w.Name));
            if (!Ask(this, $"레시피에서 위젯 {imported.Widgets.Length}개를 추가할까요?\n({names})\n\n보안상 MCP 노출·외부 알림·로컬 AI 옵션은 모두 꺼진 상태로 가져옵니다.", confirmLabel: "가져오기"))
                return;
            foreach (var w in imported.Widgets)
                Space.AddOrEdit(w);
            Redraw(true);
            Info(this, $"위젯 {imported.Widgets.Length}개를 가져왔습니다.");
        }
        catch (InvalidDataException ex) { Warn(this, ex.Message); }
        catch (Exception) { Warn(this, "레시피 파일을 읽을 수 없습니다."); }
    }
}
