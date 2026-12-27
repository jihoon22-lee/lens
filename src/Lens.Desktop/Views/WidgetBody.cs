using System.Windows.Shapes;
using static Lens.Desktop.Views.Ui;

namespace Lens.Desktop.Views;

internal static class WidgetBody
{
    public static FrameworkElement Build(Widget w, Observation obs, bool miniature = false)
    {
        if (obs.Last is not { } sample)
            return Txt("아직 확인된 내용이 없습니다.", 13, "Muted").Marg(12);
        if (!w.Compact || sample.Reading.Kind == "area")
        {
            var visual = Png(miniature ? sample.Preview : sample.Image);
            var canvas = new Grid { ClipToBounds = true };
            canvas.Children.Add(visual);
            var scale = miniature ? 1 : w.Layout.Zoom;
            if (scale != 1)
            {
                visual.RenderTransformOrigin = new Point(0.5, 0.5);
                visual.RenderTransform = new ScaleTransform(scale, scale);
                canvas.MouseMove += (_, e) =>
                {
                    if (scale <= 1 || canvas.ActualWidth < 1 || canvas.ActualHeight < 1)
                        return;
                    var p = e.GetPosition(canvas);
                    visual.RenderTransformOrigin = new Point(p.X / canvas.ActualWidth, p.Y / canvas.ActualHeight);
                };
            }
            return canvas;
        }
        return sample.Reading.Kind == "list" ? Table(w, obs, miniature) : Value(w, obs, miniature);
    }

    static FrameworkElement Value(Widget w, Observation obs, bool miniature)
    {
        var number = obs.Last!.Reading.Text;
        var value = Txt(number, miniature ? 26 : 34, "Ink", true);
        value.ToolTip = number;
        var trend = obs.Trend;
        double? delta = null;
        if (trend.Length >= 2)
        {
            try
            {
                delta = (double)(trend[^1] - trend[^2]);
            }
            catch (OverflowException) { delta = (double)trend[^1] - (double)trend[^2]; }
        }
        var panel = Col();
        if (!miniature)
            panel.Children.Add(Txt(w.Name, 14, "Soft", true));
        if (number.Length < 30)
        {
            var scale = new Viewbox
            {
                Child = value,
                Stretch = Stretch.Uniform,
                StretchDirection = StretchDirection.DownOnly,
                HorizontalAlignment = HorizontalAlignment.Left,
                Height = miniature ? 37 : 48
            };
            panel.Children.Add(scale);
        }
        else
        {
            var paragraph = Txt(number, miniature ? 13 : 16, "Ink", true, true);
            paragraph.MaxHeight = miniature ? 56 : 86;
            paragraph.ToolTip = number;
            panel.Children.Add(paragraph.Marg(top: 5));
        }
        if (delta is { } d)
        {
            var format = Math.Abs(d) < 0.0001 || Math.Abs(d) > 1e12 ? "+0.###E+0;-0.###E+0" : "+#,0.####;-#,0.####;0";
            var diff = d == 0 ? "변동 없음" : d.ToString(format, System.Globalization.CultureInfo.InvariantCulture);
            panel.Children.Add(Txt(diff + "   ·   직전 확인 대비", 11, d == 0 ? "Muted" : "Accent", true));
        }
        if (trend.Length >= 2)
        {
            var min = (double)trend.Min();
            var max = (double)trend.Max();
            var shape = new Polyline
            {
                StrokeThickness = 2.3,
                StrokeLineJoin = PenLineJoin.Round,
                Stretch = Stretch.Fill,
                Stroke = B("Accent"),
                Height = miniature ? 26 : 30
            };
            for (int i = 0; i < trend.Length; i++)
                shape.Points.Add(new Point(i * 5, max == min ? 15 : 30 - ((double)trend[i] - min) / (max - min) * 30));
            panel.Children.Add(shape.Marg(top: miniature ? 7 : 12));
        }
        panel.VerticalAlignment = VerticalAlignment.Center;
        return panel.Marg(miniature ? 12 : 18, 8, miniature ? 12 : 18, 8);
    }

    static FrameworkElement Table(Widget w, Observation obs, bool miniature)
    {
        var reading = obs.Last!.Reading;
        var rows = Comparison.Rows(w, reading);
        var columns = Comparison.Columns(w, reading);
        var grid = new Grid();
        foreach (var _ in columns)
            grid.ColumnDefinitions.Add(new ColumnDefinition { MinWidth = miniature ? 0 : 68 });
        void AddRow(string[] values, bool header, bool highlight)
        {
            int id = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (int i = 0; i < columns.Length; i++)
            {
                var text = values.ElementAtOrDefault(i) ?? "";
                var field = Txt(text, miniature ? 11 : 13, header ? "Soft" : highlight ? "Accent" : "Ink", header || highlight);
                field.ToolTip = text;
                var cell = Box(field, header ? "Page" : highlight ? "Mint" : "Card", 0, 0, "Line");
                cell.Padding = new Thickness(9, miniature ? 4 : 7, 8, miniature ? 4 : 7);
                cell.BorderThickness = new Thickness(0, 0, 0, 1);
                Grid.SetRow(cell, id);
                Grid.SetColumn(cell, i);
                grid.Children.Add(cell);
            }
        }
        if (reading.Headers.Length > 0)
        {
            var titles = w.Target.Headers.Length > 0 ? w.Target.Headers : reading.Headers;
            AddRow(columns.Select(i => titles.ElementAtOrDefault(i) ?? "").ToArray(), true, false);
        }
        var highlights = Comparison.Highlights(w, obs);
        for (int i = 0; i < Math.Min(rows.Length, miniature ? 3 : 100); i++)
            AddRow(rows[i], false, highlights[i]);
        if (rows.Length == 0)
            return Txt("표에 표시할 행이 없습니다.", 12, "Muted").Marg(12);
        if (miniature)
            return grid;
        return new ScrollViewer
        {
            Content = grid,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
    }
}
