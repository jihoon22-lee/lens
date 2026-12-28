using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Lens.Desktop.Browser;

namespace Lens.Desktop.Views;

internal static class Ui
{
    static readonly Dictionary<string, (string light, string dark)> Colors = new()
    {
        ["Page"] = ("#F4F6F9", "#10171E"),
        ["Card"] = ("#FFFFFF", "#18222C"),
        ["SurfaceSubtle"] = ("#ECEFF4", "#141D26"),
        ["SurfaceElevated"] = ("#FFFFFF", "#1F2B37"),
        ["CardHover"] = ("#FAFCFF", "#1D2935"),
        ["ImageMatte"] = ("#FFFFFF", "#E6ECF2"),
        ["Ink"] = ("#162636", "#F0F5FA"),
        ["Soft"] = ("#4D6075", "#B0C0D2"),
        ["Muted"] = ("#617286", "#96A8BA"),
        ["Stroke"] = ("#DDE4EC", "#2E3B49"),
        ["Mint"] = ("#E2F5EF", "#173D3A"),
        ["Accent"] = ("#006E60", "#71E0C3"),
        ["PrimaryFill"] = ("#037769", "#05826F"),
        ["Success"] = ("#0F7B5A", "#68E3B9"),
        ["SuccessFill"] = ("#E2F6EE", "#143A32"),
        ["Hover"] = ("#10055854", "#16FFFFFF"),
        ["Focus"] = ("#139888", "#4CE2C8"),
        ["Warning"] = ("#A34E12", "#FFBF7A"),
        ["WarnFill"] = ("#FFF1DE", "#432C1E"),
        ["Bad"] = ("#BC3945", "#FF9A9A"),
        ["DangerFill"] = ("#BC3945", "#C9444F"),
        ["DangerSoft"] = ("#FDECEC", "#3D1F24"),
        ["Line"] = ("#E7ECF2", "#283441")
    };
    public static void Initialize()
    {
        Application.Current.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/Lens;component/Theme.xaml", UriKind.Relative)
        });
        Theme("system");
    }
    public static void Theme(string theme)
    {
        var dark = theme == "dark" || (theme == "system" &&
            Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0);
        foreach (var (key, v) in Colors)
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(dark ? v.dark : v.light));
            b.Freeze();
            Application.Current.Resources[key] = b;
        }
    }
    public static Brush B(string key) => (Brush)Application.Current.FindResource(key);
    public static void Frame(Window w, string title, double width, double height)
    {
        w.Title = title;
        w.FontFamily = new FontFamily("Segoe UI Variable Text, Malgun Gothic");
        w.FontSize = 13;
        w.UseLayoutRounding = true;
        w.SnapsToDevicePixels = true;
        w.SetResourceReference(Window.BackgroundProperty, "Page");
        w.SetResourceReference(Control.ForegroundProperty, "Ink");
        w.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var work = SystemParameters.WorkArea;
        w.Width = Math.Min(width, Math.Max(360, work.Width - 24));
        w.Height = Math.Min(height, Math.Max(300, work.Height - 24));
        w.Icon = Icon();
        w.SourceInitialized += (_, _) => Platform.Windows.TitleBar(w);
    }
    public static BitmapImage Icon() => new(new Uri("pack://application:,,,/Lens;component/mark.png"));
    public static TextBlock Txt(string s, double size = 13, string color = "Ink", bool strong = false, bool wrap = false)
    {
        var t = new TextBlock
        {
            Text = s,
            FontSize = size,
            FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap
        };
        t.SetResourceReference(TextBlock.ForegroundProperty, color);
        return t;
    }
    public static TextBlock Glyph(string icon, double size = 16, string? color = null)
    {
        var t = new TextBlock { Text = icon, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = size };
        if (color != null)
            t.SetResourceReference(TextBlock.ForegroundProperty, color);
        return t;
    }
    public static Border StatusDot(string color = "Accent", double size = 7)
    {
        var dot = new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size / 2),
            VerticalAlignment = VerticalAlignment.Center
        };
        dot.SetResourceReference(Border.BackgroundProperty, color);
        return dot;
    }
    public static T Marg<T>(this T e, double left = 0, double top = 0, double right = 0, double bottom = 0) where T : FrameworkElement
    {
        e.Margin = new Thickness(left, top, right, bottom);
        return e;
    }
    public static T WidthOf<T>(this T e, double width) where T : FrameworkElement
    {
        e.Width = width;
        return e;
    }
    public static T Named<T>(this T e, string label) where T : FrameworkElement
    {
        AutomationProperties.SetName(e, label);
        return e;
    }
    public static StackPanel Row(params UIElement[] nodes) => Stack(Orientation.Horizontal, nodes);
    public static StackPanel Col(params UIElement[] nodes) => Stack(Orientation.Vertical, nodes);
    static StackPanel Stack(Orientation orientation, UIElement[] nodes)
    {
        var s = new StackPanel { Orientation = orientation };
        foreach (var n in nodes)
            s.Children.Add(n);
        return s;
    }
    public static DockPanel Line(UIElement fill, UIElement? left = null, UIElement? right = null,
        UIElement? top = null, UIElement? bottom = null)
    {
        var p = new DockPanel { LastChildFill = true };
        void Part(UIElement? n, Dock d)
        {
            if (n == null)
                return;
            DockPanel.SetDock(n, d);
            p.Children.Add(n);
        }
        Part(top, Dock.Top);
        Part(bottom, Dock.Bottom);
        Part(left, Dock.Left);
        Part(right, Dock.Right);
        p.Children.Add(fill);
        return p;
    }
    public static Grid Layers(params UIElement[] children)
    {
        var g = new Grid();
        foreach (var e in children)
            g.Children.Add(e);
        return g;
    }
    public static Border Box(UIElement? child = null, string fill = "Card", double pad = 14, double radius = 12, string? border = "Stroke")
    {
        var b = new Border
        {
            Child = child,
            Padding = new Thickness(pad),
            CornerRadius = new CornerRadius(radius),
            BorderThickness = new Thickness(border == null ? 0 : 1)
        };
        b.SetResourceReference(Border.BackgroundProperty, fill);
        if (border != null)
            b.SetResourceReference(Border.BorderBrushProperty, border);
        return b;
    }
    public static Border Badge(string s, bool warn = false, bool dot = false)
    {
        UIElement content = dot
            ? Row(StatusDot(warn ? "Warning" : "Accent", 6).Marg(right: 6), Txt(s, 11, warn ? "Warning" : "Accent", true))
            : Txt(s, 11, warn ? "Warning" : "Accent", true);
        var b = Box(content, warn ? "WarnFill" : "Mint", 0, 7, null);
        b.Padding = new Thickness(8, 4, 8, 4);
        b.VerticalAlignment = VerticalAlignment.Center;
        b.HorizontalAlignment = HorizontalAlignment.Left;
        return b;
    }
    public static Button Btn(string label, Action action, string style = "", string? glyph = null, string? hint = null)
    {
        var btn = new Button().Named(hint ?? label);
        if (!string.IsNullOrEmpty(style))
            btn.SetResourceReference(FrameworkElement.StyleProperty, style);
        btn.Content = glyph == null ? label : label == "" ? Glyph(glyph) : Row(Glyph(glyph, 14).Marg(right: 8), new TextBlock { Text = label });
        if (hint != null)
            btn.ToolTip = hint;
        btn.Click += (_, _) => action();
        return btn;
    }
    public static Button Tool(string glyph, string label, Action action) => Btn("", action, "Quiet", glyph, label);
    public static ScrollViewer Scroll(UIElement child) => new()
    {
        Content = child,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto
    };
    public static ComboBox Choice(string label, string[] names, int selected)
    {
        var box = new ComboBox().Named(label);
        foreach (var name in names)
            box.Items.Add(name);
        box.SelectedIndex = Math.Clamp(selected, 0, names.Length - 1);
        return box;
    }
    public static CheckBox Toggle(string label, bool value) => new() { Content = label, IsChecked = value };
    public static CheckBox Switch(string label, bool value)
    {
        var box = new CheckBox { Content = label, IsChecked = value };
        box.SetResourceReference(FrameworkElement.StyleProperty, "ToggleSwitch");
        return box;
    }
    public static Border Section(string title, params UIElement[] content)
    {
        var body = Col(Txt(title, 14, "Ink", true).Marg(bottom: 12));
        foreach (var item in content)
            body.Children.Add(item);
        return Box(body, "Card", 16, 12);
    }
    public static StackPanel Field(string label, UIElement control) => Col(Txt(label, 12, "Soft", true).Marg(bottom: 6), control).Marg(bottom: 12);
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<byte[], BitmapSource> decoded = new();
    public static FrameworkElement Png(byte[]? bytes, Stretch stretch = Stretch.Uniform)
    {
        if (bytes == null || bytes.Length == 0)
            return Txt("확인한 이미지가 없습니다.", 12, "Muted");
        try
        {
            var image = new Image { Source = decoded.GetValue(bytes, data => Images.Bitmap(data)), Stretch = stretch, HorizontalAlignment = HorizontalAlignment.Center };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            return image;
        }
        catch (Exception) { return Txt("이미지를 표시할 수 없습니다.", 12, "Warning"); }
    }
    public static void Warn(Window? owner, string message) => LensDialog.Alert(owner, message, warn: true);
    public static void Info(Window? owner, string message) => LensDialog.Alert(owner, message, warn: false);
    public static bool Ask(Window owner, string message, string title = "lens", bool danger = false, string confirmLabel = "확인") =>
        LensDialog.Confirm(owner, message, title, danger, confirmLabel);
    public static string TypeName(string kind) => kind switch { "value" => "수치 · 상태", "list" => "표 · 목록", _ => "원본 영역" };
    public static string Host(string url) => url.StartsWith("https://demo.lens.test/", StringComparison.Ordinal) ? "체험 페이지" : new Uri(url).IdnHost;
    public static bool TryUrl(string text, out string url)
    {
        text = text.Trim();
        if (!text.Contains("://", StringComparison.Ordinal))
            text = "https://" + text;
        if (Wire.IsWeb(text))
        {
            url = new Uri(text).AbsoluteUri;
            return true;
        }
        url = "";
        return false;
    }
    public static void RunAsync(Window? owner, Func<Task> action)
    {
        async Task Go()
        {
            try
            {
                await action();
            }
            catch (Exception ex) { if (owner == null || owner.IsVisible) Warn(owner, Renderer.Error(ex)); }
        }
        _ = Go();
    }
}
