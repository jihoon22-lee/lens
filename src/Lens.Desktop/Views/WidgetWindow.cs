using System.Runtime.InteropServices;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using Win = Lens.Desktop.Platform.Windows;
using static Lens.Desktop.Views.Ui;

namespace Lens.Desktop.Views;

internal sealed class WidgetWindow : Window
{
    readonly Shell shell;
    readonly Guid id;
    readonly Grid layers;
    readonly Border outer;
    readonly Border accentBar;
    readonly Border body;
    readonly List<Thumb> resizeGrips = [];
    readonly Border tools;
    readonly TextBlock note;
    readonly Button pin;
    bool initialized, disposing;
    Position? last;
    WidgetStyle? lastStyle;
    double lastOpacity = -1;
    Snapshot? previous;
    Widget? config;
    bool sizing;
    double aspectRatio = 1.6;
    public Guid WidgetId => id;
    Workspace Space => shell.Space;

    public WidgetWindow(Shell shell, Widget w)
    {
        this.shell = shell;
        id = w.Id;
        Frame(this, "lens · " + w.Name, w.Layout.Width, w.Layout.Height);
        Topmost = w.Layout.Top;
        WindowStartupLocation = WindowStartupLocation.Manual;
        SizeToContent = SizeToContent.Manual;
        AllowsTransparency = true;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        MinWidth = 155;
        MinHeight = 84;

        body = Box(null, "Card", 0, 10, null);
        accentBar = new Border
        {
            Height = 3,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed
        };
        note = Txt("", 11, "Warning", true);
        var warning = Box(Row(StatusDot("Warning", 6).Marg(right: 6), note), "WarnFill", 0, 7, null).Marg(8, 0, 8, 8);
        warning.Padding = new Thickness(8, 4, 8, 4);
        warning.Name = "Banner";
        warning.VerticalAlignment = VerticalAlignment.Bottom;
        warning.HorizontalAlignment = HorizontalAlignment.Left;
        warning.IsHitTestVisible = false;
        pin = Tool("\uE718", "항상 위 전환", () => Change(p => p with { Top = !p.Top }));
        var more = Tool("\uE712", "더 보기", () => { });
        more.Click += (_, _) => OpenMenu(more);
        var strip = Row(Tool("\uE72C", "갱신", () => shell.Refresh(id)),
            Tool("\uE8A7", "원본 위치", () => shell.OpenSource(id)), pin, more);
        foreach (Button button in strip.Children)
        {
            button.MinHeight = 29;
            button.Padding = new Thickness(6, 4, 6, 4);
        }
        tools = Box(strip, "SurfaceElevated", 2, 9).Marg(4, 5, 5, 0);
        tools.Effect = new DropShadowEffect { BlurRadius = 10, ShadowDepth = 2, Direction = 270, Opacity = 0.16, Color = Colors.Black };
        tools.HorizontalAlignment = HorizontalAlignment.Right;
        tools.VerticalAlignment = VerticalAlignment.Top;
        tools.Opacity = 0;
        tools.Visibility = Visibility.Hidden;

        Thumb MakeGrip(HorizontalAlignment ha, VerticalAlignment va, Cursor cursor, double wPx, double hPx, bool left, bool right, bool top, bool bottom)
        {
            var t = new Thumb
            {
                HorizontalAlignment = ha,
                VerticalAlignment = va,
                Cursor = cursor,
                Background = Brushes.Transparent,
                Opacity = 0.01
            };
            if (!double.IsNaN(wPx))
                t.Width = wPx;
            if (!double.IsNaN(hPx))
                t.Height = hPx;
            t.DragStarted += (_, _) =>
            {
                sizing = true;
                aspectRatio = ActualHeight > 1 ? ActualWidth / ActualHeight : 1.6;
            };
            t.DragDelta += (_, e) => ResizeBy(e.HorizontalChange, e.VerticalChange, left, right, top, bottom);
            t.DragCompleted += (_, _) =>
            {
                sizing = false;
                SnapAfterResize(left, right, top, bottom);
                Persist();
            };
            resizeGrips.Add(t);
            return t;
        }
        var edgeL = MakeGrip(HorizontalAlignment.Left, VerticalAlignment.Stretch, Cursors.SizeWE, 6, double.NaN, true, false, false, false);
        var edgeR = MakeGrip(HorizontalAlignment.Right, VerticalAlignment.Stretch, Cursors.SizeWE, 6, double.NaN, false, true, false, false);
        var edgeT = MakeGrip(HorizontalAlignment.Stretch, VerticalAlignment.Top, Cursors.SizeNS, double.NaN, 6, false, false, true, false);
        var edgeB = MakeGrip(HorizontalAlignment.Stretch, VerticalAlignment.Bottom, Cursors.SizeNS, double.NaN, 6, false, false, false, true);
        var cornerTL = MakeGrip(HorizontalAlignment.Left, VerticalAlignment.Top, Cursors.SizeNWSE, 12, 12, true, false, true, false);
        var cornerTR = MakeGrip(HorizontalAlignment.Right, VerticalAlignment.Top, Cursors.SizeNESW, 12, 12, false, true, true, false);
        var cornerBL = MakeGrip(HorizontalAlignment.Left, VerticalAlignment.Bottom, Cursors.SizeNESW, 12, 12, true, false, false, true);
        var cornerBR = MakeGrip(HorizontalAlignment.Right, VerticalAlignment.Bottom, Cursors.SizeNWSE, 16, 16, false, true, false, true);

        var corner = Glyph("\uE784", 12, "Soft").Marg(0, 0, 5, 5);
        corner.IsHitTestVisible = false;
        corner.VerticalAlignment = VerticalAlignment.Bottom;
        corner.HorizontalAlignment = HorizontalAlignment.Right;
        corner.Opacity = 0;
        corner.Visibility = Visibility.Hidden;
        layers = Layers(body, warning, accentBar, edgeL, edgeR, edgeT, edgeB, cornerTL, cornerTR, cornerBL, cornerBR, corner, tools);
        outer = Box(layers, "Card", 2, 12);
        outer.ClipToBounds = true;
        Content = outer;
        static void Fade(UIElement element, bool show)
        {
            if (show)
                element.Visibility = Visibility.Visible;
            var anim = new DoubleAnimation(show ? 1 : 0, TimeSpan.FromMilliseconds(140));
            if (!show)
                anim.Completed += (_, _) => { if (element.Opacity < 0.05) element.Visibility = Visibility.Hidden; };
            element.BeginAnimation(OpacityProperty, anim);
        }
        MouseEnter += (_, _) =>
        {
            Fade(tools, true);
            if (Space.Find(id)?.Layout.Locked == false)
                Fade(corner, true);
        };
        MouseLeave += (_, _) =>
        {
            Fade(tools, false);
            Fade(corner, false);
        };
        MouseRightButtonUp += (_, e) => { OpenMenu(this); e.Handled = true; };
        MouseLeftButtonDown += (_, e) =>
        {
            if (tools.IsMouseOver || sizing || resizeGrips.Any(g => g.IsMouseOver))
                return;
            if (e.ClickCount == 2)
            {
                shell.OpenSource(id);
                return;
            }
            if (Space.Find(id)?.Layout.Locked == false && Mouse.LeftButton == MouseButtonState.Pressed)
            {
                DragMove();
                Persist();
            }
        };
        PreviewMouseWheel += (_, e) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.Control)
                return;
            e.Handled = true;
            Zoom(e.Delta > 0 ? 1.2 : 1 / 1.2);
        };
        SourceInitialized += (_, _) =>
        {
            var handle = Win.Handle(this);
            HwndSource.FromHwnd(handle)?.AddHook(Messages);
            Win.Move(handle, w.Layout, shell.Count - 1, Win.MonitorSignature());
            initialized = true;
        };
        ContentRendered += (_, _) =>
        {
            if (disposing)
                return;
            Apply(true);
            if (Space.Find(id)?.Layout.Placed == false)
                Persist();
        };
        Closing += (_, e) => { if (!disposing) { e.Cancel = true; Change(p => p with { Hidden = true }); } };
    }

    public void Reveal(bool show, bool peek = false)
    {
        if (!show || Space.Find(id) is not { } widget || Space.Hidden(widget) || Space.IsDocked(widget))
        {
            if (IsVisible)
                Hide();
            Space.ReleaseWidgetImage(id);
            return;
        }
        if (!IsVisible)
            Show();
        Apply();
        if (peek)
            Win.Level(Win.Handle(this), Topmost, true);
    }
    public void Destroy()
    {
        disposing = true;
        Close();
    }
    public void Relocate(bool temporary = false)
    {
        if (!initialized || Space.Find(id) is not { } widget)
            return;
        Win.Move(Win.Handle(this), widget.Layout, 0, Win.MonitorSignature());
        if (!temporary)
            Persist();
    }
    void OpenMenu(FrameworkElement owner)
    {
        if (Space.Find(id) is not { } w)
            return;
        var menu = shell.Actions(w);
        menu.PlacementTarget = owner;
        menu.Placement = PlacementMode.MousePoint;
        menu.IsOpen = true;
    }
    public void Apply(bool force = false)
    {
        if (!initialized || disposing || Space.Find(id) is not { } w)
            return;
        var layout = w.Layout;
        var handle = Win.Handle(this);
        if (last?.PassThrough != layout.PassThrough || force)
            Win.PassThrough(handle, layout.PassThrough);
        if (last?.Top != layout.Top || force)
        {
            Topmost = layout.Top;
            Win.Level(handle, layout.Top, shell.IsPeeking);
            pin.Content = Glyph(layout.Top ? "\uE77A" : "\uE718", 15, layout.Top ? "Accent" : "Soft");
        }
        var targetOpacity = w.Style.Card == CardStyle.Glass ? Math.Min(layout.Opacity, 0.9) : layout.Opacity;
        if (force || Math.Abs(lastOpacity - targetOpacity) > 0.0005)
        {
            Opacity = targetOpacity;
            lastOpacity = targetOpacity;
        }
        if (force || config?.Name != w.Name)
            Title = w.Name + " · lens";
        if (force || last?.Locked != layout.Locked)
            foreach (var g in resizeGrips)
                g.IsEnabled = !layout.Locked;
        if (force || lastStyle != w.Style)
        {
            ApplyCardStyle(w.Style);
            lastStyle = w.Style;
        }
        var state = Space.Last(id);
        if (force || previous != state.Last || BodyChanged(config, w))
        {
            var needsFull = !w.Compact || w.Target.Kind == "area";
            if (!needsFull)
                Space.ReleaseWidgetImage(id);
            body.Child = WidgetBody.Build(w, state, fullImage: needsFull ? Space.WidgetImage(id) : null);
            previous = state.Last;
            config = w;
        }
        var active = Space.IsBusy(id);
        note.Text = active ? "갱신 중…" : Space.Paused(w) ? "일시정지" : Space.BatteryPaused ? "배터리 절약 대기" :
            w.ActiveHours is { Enabled: true } hrs && !hrs.IsActive(DateTime.Now) ? "예약 대기" :
            state.Error != "" ?
            state.Last == null ? (state.FailureKind == ErrorKind.AuthRequired ? "로그인 필요" : "확인 필요") :
            (state.FailureKind == ErrorKind.AuthRequired ? "로그인 필요 · " : "이전 내용 · ") + Workspace.Time(state.Last.Time) :
            w.DirectOnly ? "직접 갱신 · " + Workspace.Time(state.Last?.Time) : "";
        layers.Children[1].Visibility = note.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ToolTip = Space.Summary(w);
        last = layout;
    }
    void ApplyCardStyle(WidgetStyle style)
    {
        outer.Padding = style.Card == CardStyle.Minimal ? new Thickness(0) : new Thickness(2);
        outer.BorderThickness = style.Card == CardStyle.Minimal ? new Thickness(0.75) : new Thickness(1);
        outer.CornerRadius = style.Card == CardStyle.Minimal ? new CornerRadius(8) : new CornerRadius(12);
        if (style.Accent.Length > 0)
        {
            accentBar.Background = WidgetBody.AccentBrush(style.Accent);
            accentBar.Visibility = Visibility.Visible;
        }
        else
            accentBar.Visibility = Visibility.Collapsed;
    }
    void ResizeBy(double dx, double dy, bool left, bool right, bool top, bool bottom)
    {
        if (Space.Find(id) is not { } w || w.Layout.Locked)
            return;
        double maxW = Math.Max(MinWidth, SystemParameters.VirtualScreenWidth);
        double maxH = Math.Max(MinHeight, SystemParameters.VirtualScreenHeight);
        double newL = Left, newT = Top, newW = ActualWidth, newH = ActualHeight;
        if (right)
            newW = Math.Clamp(ActualWidth + dx, MinWidth, maxW);
        if (bottom)
            newH = Math.Clamp(ActualHeight + dy, MinHeight, maxH);
        if (left)
        {
            var clampedW = Math.Clamp(ActualWidth - dx, MinWidth, maxW);
            newL = Left + (ActualWidth - clampedW);
            newW = clampedW;
        }
        if (top)
        {
            var clampedH = Math.Clamp(ActualHeight - dy, MinHeight, maxH);
            newT = Top + (ActualHeight - clampedH);
            newH = clampedH;
        }
        if (w.Style.LockAspect && (left || right) && (top || bottom) && aspectRatio > 0.1)
        {
            var targetH = Math.Clamp(newW / aspectRatio, MinHeight, maxH);
            if (top)
                newT = Top + (ActualHeight - targetH);
            newH = targetH;
        }
        Left = newL;
        Top = newT;
        Width = newW;
        Height = newH;
    }
    void SnapAfterResize(bool left, bool right, bool top, bool bottom)
    {
        if (!initialized || disposing || Space.Find(id)?.Layout.Locked != false)
            return;
        var handle = Win.Handle(this);
        var bounds = Win.Rect(handle);
        var before = bounds;
        Win.SnapResize(handle, ref bounds, shell.Neighbors(id), left, right, top, bottom);
        if (bounds.Left != before.Left || bounds.Top != before.Top || bounds.Right != before.Right || bounds.Bottom != before.Bottom)
        {
            var pos = Win.Measure(handle, Space.Find(id)!.Layout) with
            {
                X = bounds.Left,
                Y = bounds.Top,
                Width = bounds.Width,
                Height = bounds.Height
            };
            Win.Move(handle, pos);
        }
    }
    static bool BodyChanged(Widget? a, Widget b) =>
        a == null || a.Name != b.Name || a.Compact != b.Compact || a.Limit != b.Limit ||
        !a.Layout.Zoom.Equals(b.Layout.Zoom) || a.Rule != b.Rule || a.Style != b.Style ||
        !a.Columns.SequenceEqual(b.Columns) || !a.RowKeys.SequenceEqual(b.RowKeys) ||
        a.Target.Kind != b.Target.Kind || !a.Target.Headers.SequenceEqual(b.Target.Headers);
    void Change(Func<Position, Position> action)
    {
        if (Space.Find(id) is { } w)
            shell.Space.Layout(id, action(w.Layout));
    }
    void Zoom(double ratio) => Change(p => p with { Zoom = Math.Clamp(p.Zoom * ratio, 0.25, 4) });
    void Persist()
    {
        if (!initialized || disposing || !IsVisible)
            return;
        Change(p => Win.Measure(Win.Handle(this), p, Win.MonitorSignature()));
        Win.Level(Win.Handle(this), Topmost, shell.IsPeeking);
    }
    nint Messages(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == 0x0216 && Space.Find(id)?.Layout.Locked == false)
        {
            Win.Snap(hwnd, lParam, shell.Neighbors(id));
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
