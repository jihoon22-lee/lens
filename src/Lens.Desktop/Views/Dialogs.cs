using static Lens.Desktop.Views.Ui;

namespace Lens.Desktop.Views;

internal static class LensDialog
{
    public static void Alert(Window? owner, string message, bool warn = true, string title = "lens")
    {
        if (Application.Current == null || Application.Current.Resources["Page"] == null)
        {
            MessageBox.Show(message, title, MessageBoxButton.OK, warn ? MessageBoxImage.Warning : MessageBoxImage.Information);
            return;
        }
        var dialog = BuildWindow(owner, title, 430);
        var ok = Btn("확인", () => dialog.DialogResult = true, "Primary");
        ok.IsDefault = true;
        ok.IsCancel = true;
        var icon = Box(Glyph(warn ? "\uE7BA" : "\uE946", 18, warn ? "Warning" : "Accent"),
            warn ? "WarnFill" : "Mint", 0, 10, null);
        icon.Width = 36;
        icon.Height = 36;
        icon.VerticalAlignment = VerticalAlignment.Top;
        var text = Txt(message, 13, "Ink", wrap: true);
        text.LineHeight = 20;
        var content = Col(
            Line(text.Marg(left: 14, top: 2), left: icon),
            Line(new Border(), right: ok).Marg(top: 22));
        dialog.Content = content.Marg(22, 20, 22, 20);
        dialog.ShowDialog();
    }

    public static bool Confirm(Window? owner, string message, string title = "lens", bool danger = false, string confirmLabel = "확인")
    {
        if (Application.Current == null || Application.Current.Resources["Page"] == null)
        {
            return MessageBox.Show(message, title, MessageBoxButton.YesNo,
                danger ? MessageBoxImage.Warning : MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
        }
        var dialog = BuildWindow(owner, title, 450);
        var cancel = Btn("취소", () => dialog.DialogResult = false);
        cancel.IsCancel = true;
        var accept = Btn(confirmLabel, () => dialog.DialogResult = true, danger ? "Danger" : "Primary");
        if (!danger)
            accept.IsDefault = true;
        var icon = Box(Glyph(danger ? "\uE74D" : "\uE897", 18, danger ? "Bad" : "Accent"),
            danger ? "DangerSoft" : "Mint", 0, 10, null);
        icon.Width = 36;
        icon.Height = 36;
        icon.VerticalAlignment = VerticalAlignment.Top;
        var text = Txt(message, 13, "Ink", wrap: true);
        text.LineHeight = 20;
        var content = Col(
            Line(text.Marg(left: 14, top: 2), left: icon),
            Line(new Border(), right: Row(cancel.Marg(right: 8), accept)).Marg(top: 22));
        dialog.Content = content.Marg(22, 20, 22, 20);
        dialog.Loaded += (_, _) => (danger ? cancel : accept).Focus();
        return dialog.ShowDialog() == true;
    }

    public static string? Prompt(Window? owner, string title, string message, string initial = "", bool secret = false, string confirmLabel = "확인")
    {
        var dialog = BuildWindow(owner, title, 450);
        UIElement field;
        Func<string> read;
        Action focus;
        if (secret)
        {
            var box = new PasswordBox { MinHeight = 36, Padding = new Thickness(10, 6, 10, 6) };
            box.SetResourceReference(Control.BackgroundProperty, "Card");
            box.SetResourceReference(Control.ForegroundProperty, "Ink");
            box.SetResourceReference(Control.BorderBrushProperty, "Stroke");
            field = box;
            read = () => box.Password;
            focus = () => box.Focus();
        }
        else
        {
            var box = new TextBox { Text = initial };
            field = box;
            read = () => box.Text;
            focus = () => { box.Focus(); box.SelectAll(); };
        }
        var cancel = Btn("취소", () => dialog.DialogResult = false);
        cancel.IsCancel = true;
        var accept = Btn(confirmLabel, () => dialog.DialogResult = true, "Primary");
        accept.IsDefault = true;
        var content = Col(
            Txt(title, 18, "Ink", true),
            Txt(message, 13, "Soft", wrap: true).Marg(top: 8, bottom: 14),
            field,
            Line(new Border(), right: Row(cancel.Marg(right: 8), accept)).Marg(top: 20));
        dialog.Content = content.Marg(22, 20, 22, 20);
        dialog.Loaded += (_, _) => focus();
        return dialog.ShowDialog() == true ? read() : null;
    }

    static Window BuildWindow(Window? owner, string title, double width)
    {
        var dialog = new Window
        {
            ResizeMode = ResizeMode.NoResize,
            SizeToContent = SizeToContent.Height,
            ShowInTaskbar = false
        };
        Frame(dialog, title, width, 240);
        dialog.SizeToContent = SizeToContent.Height;
        dialog.Height = double.NaN;
        if (owner?.IsVisible == true)
        {
            dialog.Owner = owner;
            dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        return dialog;
    }
}
