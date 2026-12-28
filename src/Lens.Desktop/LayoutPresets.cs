using System.Drawing;

namespace Lens.Desktop;

internal static class LayoutPresets
{
    public static LayoutPreset Capture(string name, IEnumerable<Widget> widgets) =>
        new(name.Trim(), widgets.Select(w => new WidgetPlacement(
            w.Id, w.Layout.X, w.Layout.Y, w.Layout.Width, w.Layout.Height,
            w.Layout.Dpi, w.Layout.Hidden, w.Layout.Top, w.Layout.Opacity)).ToArray());

    public static Dictionary<Guid, Position> ArrangeSidebar(IReadOnlyList<Widget> widgets, Rectangle work, double dpi)
    {
        var result = new Dictionary<Guid, Position>();
        if (widgets.Count == 0)
            return result;
        const int margin = 18;
        const int gap = 12;
        int colWidth = Math.Clamp((int)Math.Round(340 * dpi / 96.0), 220, Math.Max(240, work.Width / 2));
        int x = work.Right - margin - colWidth;
        int y = work.Top + margin;
        foreach (var w in widgets)
        {
            var ratio = dpi / Math.Max(48, w.Layout.Dpi);
            int h = Math.Clamp((int)Math.Round(w.Layout.Height * ratio), 110, Math.Max(160, (work.Height - margin * 2) / 2));
            if (y + h > work.Bottom - margin && y > work.Top + margin)
            {
                x -= colWidth + gap;
                y = work.Top + margin;
                if (x < work.Left + margin)
                    x = work.Left + margin;
            }
            result[w.Id] = w.Layout with
            {
                Placed = true,
                X = Math.Clamp(x, work.Left, Math.Max(work.Left, work.Right - colWidth)),
                Y = Math.Clamp(y, work.Top, Math.Max(work.Top, work.Bottom - h)),
                Width = colWidth,
                Height = h,
                Dpi = dpi,
                Hidden = false,
                Locked = false
            };
            y += h + gap;
        }
        return result;
    }

    public static Dictionary<Guid, Position> ArrangeGrid(IReadOnlyList<Widget> widgets, Rectangle work, double dpi)
    {
        var result = new Dictionary<Guid, Position>();
        if (widgets.Count == 0)
            return result;
        const int margin = 20;
        const int gap = 14;
        int usableW = Math.Max(260, work.Width - margin * 2);
        int usableH = Math.Max(180, work.Height - margin * 2);
        int cols = Math.Clamp((int)Math.Ceiling(Math.Sqrt(widgets.Count)), 1, Math.Max(1, usableW / 240));
        int rows = Math.Max(1, (int)Math.Ceiling((double)widgets.Count / cols));
        int cellW = Math.Clamp((usableW - gap * (cols - 1)) / cols, 200, 480);
        int cellH = Math.Clamp((usableH - gap * (rows - 1)) / rows, 120, 320);
        for (int i = 0; i < widgets.Count; i++)
        {
            int col = i % cols;
            int row = i / cols;
            int x = work.Left + margin + col * (cellW + gap);
            int y = work.Top + margin + row * (cellH + gap);
            result[widgets[i].Id] = widgets[i].Layout with
            {
                Placed = true,
                X = Math.Clamp(x, work.Left, Math.Max(work.Left, work.Right - cellW)),
                Y = Math.Clamp(y, work.Top, Math.Max(work.Top, work.Bottom - cellH)),
                Width = cellW,
                Height = cellH,
                Dpi = dpi,
                Hidden = false,
                Locked = false
            };
        }
        return result;
    }
}
