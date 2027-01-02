using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using Win = Lens.Desktop.Platform.Windows;
using static Lens.Desktop.Views.Ui;

namespace Lens.Desktop.Views;

/// Compact Fluent mini-dashboard window grouping all visible widgets of a docked group.
internal sealed class GroupBoardWindow : Window
{
    readonly Shell shell;
    readonly string group;
    readonly TextBlock titleText;
    readonly TextBlock countBadge;
    readonly StackPanel itemsPanel = new();
    readonly ScrollViewer scroller;
    readonly Button collapseBtn;
    readonly Button pinBtn;
    readonly Button attentionBtn;
    bool initialized, disposing, collapsed, menuOpen;
    DateTimeOffset lastReorderUtc = DateTimeOffset.MinValue;
    Widget[]? cachedOrder;
    double expandedHeight = 460;

    public string GroupName => group;
    Workspace Space => shell.Space;

    public GroupBoardWindow(Shell shell, string group)
    {
        this.shell = shell;
        this.group = group;
        Frame(this, group + " · 보드 · lens", 360, 460);
        WindowStartupLocation = WindowStartupLocation.Manual;
        SizeToContent = SizeToContent.Manual;
        AllowsTransparency = true;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        MinWidth = 260;
        MinHeight = 52;

        titleText = Txt(group, 14, "Ink", true);
        countBadge = Txt("0", 11, "Accent", true);
        var countPill = Box(countBadge, "Mint", 0, 7, null).Marg(left: 8);
        countPill.Padding = new Thickness(7, 2, 7, 2);

        collapseBtn = Tool("\uE70E", "접기 / 펼치기", ToggleCollapse);
        pinBtn = Tool("\uE718", "항상 위 전환", TogglePin);
        attentionBtn = Tool("\uE8CB", "주의도 기반 정렬 전환", () =>
        {
            Space.ToggleAttentionSort(group);
            lastReorderUtc = DateTimeOffset.MinValue;
            UpdateAttentionIcon();
            RefreshItems();
        });
        UpdateAttentionIcon();
        var refreshBtn = Tool("\uE72C", "그룹 갱신", () => _ = Space.RefreshGroup(group));
        var undockBtn = Tool("\uE8A7", "개별 위젯으로 분리", () => Space.ToggleGroupDock(group));

        var header = Box(
            Line(Row(Glyph("\uE8B7", 14, "Accent").Marg(right: 8), titleText, countPill),
                right: Row(attentionBtn, refreshBtn, pinBtn, collapseBtn, undockBtn)),
            "SurfaceElevated", 0, 0, "Line");
        header.Padding = new Thickness(12, 7, 8, 7);
        header.BorderThickness = new Thickness(0, 0, 0, 1);
        header.Cursor = Cursors.SizeAll;
        header.MouseLeftButtonDown += (_, e) =>
        {
            if (e.OriginalSource is Button || e.LeftButton != MouseButtonState.Pressed)
                return;
            if (e.ClickCount == 2)
            {
                ToggleCollapse();
                return;
            }
            DragMove();
            PersistBounds();
        };

        scroller = Scroll(itemsPanel.Marg(10, 10, 10, 6));
        var grip = new Thumb
        {
            Width = 14,
            Height = 14,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Cursor = Cursors.SizeNWSE,
            Background = Brushes.Transparent,
            Opacity = 0.01
        };
        grip.DragDelta += (_, e) =>
        {
            if (collapsed)
                return;
            Width = Math.Clamp(ActualWidth + e.HorizontalChange, MinWidth, Math.Max(MinWidth, SystemParameters.VirtualScreenWidth));
            Height = Math.Clamp(ActualHeight + e.VerticalChange, 140, Math.Max(140, SystemParameters.VirtualScreenHeight));
            expandedHeight = Height;
        };
        grip.DragCompleted += (_, _) => PersistBounds();

        var layout = Line(scroller, top: header);
        var outer = Box(Layers(layout, grip), "Card", 0, 12, "Stroke");
        outer.ClipToBounds = true;
        Content = outer;

        SourceInitialized += (_, _) =>
        {
            var handle = Win.Handle(this);
            HwndSource.FromHwnd(handle)?.AddHook(Messages);
            ApplySavedPosition();
            initialized = true;
        };
        ContentRendered += (_, _) =>
        {
            if (!disposing)
                RefreshItems();
        };
        Closing += (_, e) =>
        {
            if (!disposing)
            {
                e.Cancel = true;
                Hide();
            }
        };
    }

    void ApplySavedPosition()
    {
        var handle = Win.Handle(this);
        Position pos;
        if (Space.Options.BoardLayouts != null && Space.Options.BoardLayouts.TryGetValue(group, out var saved) && saved.Valid())
            pos = new Position { Placed = true, X = saved.X, Y = saved.Y, Width = saved.Width, Height = saved.Height, Dpi = saved.Dpi };
        else
            pos = new Position { Placed = false, Width = 360, Height = 460, Dpi = 96 };
        Win.Move(handle, pos, 0);
        expandedHeight = Math.Max(160, pos.Height);
    }

    void UpdateAttentionIcon()
    {
        var active = Space.IsAttentionSorted(group);
        attentionBtn.Content = Glyph("\uE8CB", 14, active ? "Accent" : "Soft");
    }

    void TogglePin()
    {
        Topmost = !Topmost;
        Win.Level(Win.Handle(this), Topmost, shell.IsPeeking);
        pinBtn.Content = Glyph(Topmost ? "\uE77A" : "\uE718", 14, Topmost ? "Accent" : "Soft");
    }

    void ToggleCollapse()
    {
        collapsed = !collapsed;
        if (collapsed)
        {
            expandedHeight = Math.Max(160, ActualHeight);
            scroller.Visibility = Visibility.Collapsed;
            Height = 52;
            collapseBtn.Content = Glyph("\uE70D", 14);
        }
        else
        {
            scroller.Visibility = Visibility.Visible;
            Height = Math.Max(160, expandedHeight);
            collapseBtn.Content = Glyph("\uE70E", 14);
        }
    }

    void PersistBounds()
    {
        if (!initialized || disposing || !IsVisible || collapsed)
            return;
        var pos = Win.Measure(Win.Handle(this), new Position());
        if (pos.Placed)
            Space.SaveBoardLayout(group, new SavedRect(pos.X, pos.Y, pos.Width, pos.Height, pos.Dpi));
    }

    public void Reveal(bool show, bool peek = false)
    {
        if (disposing)
            return;
        var members = GroupMembers();
        if (!show || members.Length == 0 || Space.Options.HiddenGroups.Contains(group))
        {
            if (IsVisible)
                Hide();
            return;
        }
        if (!IsVisible)
            Show();
        RefreshItems(members);
        if (peek)
            Win.Level(Win.Handle(this), Topmost, true);
    }

    Widget[] GroupMembers()
    {
        var raw = Space.Widgets
            .Where(w => w.Group == group && !Space.Hidden(w))
            .ToArray();
        if (!Space.IsAttentionSorted(group))
            return raw;
        var now = DateTimeOffset.UtcNow;
        if (menuOpen || (cachedOrder != null && now - lastReorderUtc < TimeSpan.FromSeconds(10) && cachedOrder.Length == raw.Length))
            return cachedOrder!.Select(c => raw.FirstOrDefault(r => r.Id == c.Id)).OfType<Widget>().ToArray();
        var sorted = raw
            .OrderByDescending(w =>
            {
                var obs = Space.Last(w.Id);
                return AttentionRank.Score(
                    obs.FailureKind,
                    obs.Error.Length > 0,
                    Space.ActiveHealingProposal(w.Id) != null,
                    obs.LastAlert,
                    Space.HasActiveAnomaly(w.Id),
                    Space.Paused(w),
                    w.ActiveHours is { Enabled: true } h && !h.IsActive(DateTime.Now),
                    now);
            })
            .ThenBy(w => w.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
        cachedOrder = sorted;
        lastReorderUtc = now;
        return sorted;
    }

    public void RefreshItems(Widget[]? members = null)
    {
        if (disposing)
            return;
        var list = members ?? GroupMembers();
        countBadge.Text = list.Length.ToString();
        itemsPanel.Children.Clear();
        foreach (var w in list)
        {
            var id = w.Id;
            var state = Space.Last(id);
            var warn = state.Error.Length > 0 || Space.Paused(w);
            var preview = WidgetBody.Build(w, state, miniature: true);
            var head = Line(
                Row(StatusDot(warn ? "Warning" : "Accent", 6).Marg(right: 6), Txt(w.Name, 12, "Ink", true)),
                right: Txt(Space.Status(w), 10, warn ? "Warning" : "Muted"));
            var card = Box(Col(head.Marg(bottom: 4), preview), "SurfaceSubtle", 8, 9, "Line").Marg(bottom: 8);
            card.Cursor = Cursors.Hand;
            card.ToolTip = Space.Summary(w);
            card.MouseRightButtonUp += (_, e) =>
            {
                if (Space.Find(id) is not { } current)
                    return;
                var menu = shell.Actions(current);
                menu.PlacementTarget = card;
                menu.Placement = PlacementMode.MousePoint;
                menu.Opened += (_, _) => menuOpen = true;
                menu.Closed += (_, _) => menuOpen = false;
                menu.IsOpen = true;
                e.Handled = true;
            };
            card.MouseLeftButtonDown += (_, e) =>
            {
                if (e.ClickCount == 2)
                {
                    if (Space.Find(id) is { Source: SourceKind.Web })
                        shell.OpenSource(id);
                    else
                        shell.Edit(id);
                    e.Handled = true;
                }
            };
            itemsPanel.Children.Add(card);
        }
    }

    public void Relocate()
    {
        if (initialized && !disposing)
            ApplySavedPosition();
    }

    public void Destroy()
    {
        disposing = true;
        Close();
    }

    nint Messages(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == 0x0216)
        {
            Win.Snap(hwnd, lParam, shell.Neighbors(Guid.Empty, hwnd));
            handled = true;
            return 1;
        }
        if (msg == 0x02E0)
        {
            Win.ApplyDpiChange(hwnd, lParam);
            handled = true;
            return 0;
        }
        return 0;
    }
}
