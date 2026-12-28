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
    readonly Border body;
    readonly Thumb grip;
    readonly Border tools;
    readonly TextBlock note;
    readonly Button pin;
    bool initialized, disposing;
    Position? last;
    Snapshot? previous;
    Widget? config;
    bool sizing;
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
        grip = new Thumb
        {
            Width = 18,
            Height = 18,
            Background = Brushes.Transparent,
            Cursor = Cursors.SizeNWSE,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Opacity = 0.01
        };
        grip.DragStarted += (_, _) => sizing = true;
        grip.DragDelta += (_, e) =>
        {
            if (Space.Find(id)?.Layout.Locked != false)
                return;
            Width = Math.Clamp(ActualWidth + e.HorizontalChange, MinWidth, Math.Max(MinWidth, SystemParameters.VirtualScreenWidth));
            Height = Math.Clamp(ActualHeight + e.VerticalChange, MinHeight, Math.Max(MinHeight, SystemParameters.VirtualScreenHeight));
        };
        grip.DragCompleted += (_, _) => { sizing = false; Persist(); };
        var corner = Glyph("\uE784", 12, "Soft").Marg(0, 0, 5, 5);
        corner.IsHitTestVisible = false;
        corner.VerticalAlignment = VerticalAlignment.Bottom;
        corner.HorizontalAlignment = HorizontalAlignment.Right;
        corner.Opacity = 0;
        corner.Visibility = Visibility.Hidden;
        layers = Layers(body, warning, tools, corner, grip);
        var outer = Box(layers, "Card", 2, 12);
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
            if (grip.IsEnabled)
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
            if (tools.IsMouseOver || sizing || grip.IsMouseOver)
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
        if (!show || Space.Find(id) is not { } widget || Space.Hidden(widget))
        {
            if (IsVisible)
                Hide();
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
        Opacity = layout.Opacity;
        Title = w.Name + " · lens";
        grip.IsEnabled = !layout.Locked;
        var state = Space.Last(id);
        if (force || previous != state.Last || BodyChanged(config, w))
        {
            body.Child = WidgetBody.Build(w, state);
            previous = state.Last;
            config = w;
        }
        var active = Space.IsBusy(id);
        note.Text = active ? "갱신 중…" : Space.Paused(w) ? "일시정지" : state.Error != "" ?
            state.Last == null ? (state.FailureKind == ErrorKind.AuthRequired ? "로그인 필요" : "확인 필요") :
            (state.FailureKind == ErrorKind.AuthRequired ? "로그인 필요 · " : "이전 내용 · ") + Workspace.Time(state.Last.Time) :
            w.DirectOnly ? "직접 갱신 · " + Workspace.Time(state.Last?.Time) : "";
        layers.Children[1].Visibility = note.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ToolTip = Space.Summary(w);
        last = layout;
    }
    static bool BodyChanged(Widget? a, Widget b) =>
        a == null || a.Name != b.Name || a.Compact != b.Compact || a.Limit != b.Limit ||
        !a.Layout.Zoom.Equals(b.Layout.Zoom) || a.Rule != b.Rule ||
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
