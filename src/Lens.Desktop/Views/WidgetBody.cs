using System.Globalization;
using Shapes = System.Windows.Shapes;
using static Lens.Desktop.Views.Ui;

namespace Lens.Desktop.Views;

internal static class WidgetBody
{
    public static Brush AccentBrush(string accent) => accent switch
    {
        "teal" => Frozen("#059684"),
        "blue" => Frozen("#2563EB"),
        "amber" => Frozen("#D97706"),
        "rose" => Frozen("#E11D48"),
        "violet" => Frozen("#7C3AED"),
        "slate" => Frozen("#475569"),
        _ => B("Accent")
    };

    static SolidColorBrush Frozen(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }

    public static FrameworkElement Build(Widget w, Observation obs, bool miniature = false, byte[]? fullImage = null)
    {
        if (obs.Last is not { } sample)
            return Txt("아직 확인된 내용이 없습니다.", 13, "Muted").Marg(12);
        if (!w.Compact || sample.Reading.Kind == "area")
        {
            var source = miniature ? sample.Preview : (fullImage ?? (sample.Image.Length > 0 ? sample.Image : sample.Preview));
            var visual = Png(source);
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
            if (!miniature && w.Style.ShowHeader)
            {
                var dot = new Border
                {
                    Width = 7,
                    Height = 7,
                    CornerRadius = new CornerRadius(3.5),
                    Background = AccentBrush(w.Style.Accent),
                    VerticalAlignment = VerticalAlignment.Center
                };
                var header = Box(Line(
                    Row(dot.Marg(right: 6), Txt(w.Name, 11, "Ink", true)),
                    right: Txt(Workspace.Time(sample.Time), 10, "Muted")), "SurfaceSubtle", 0, 0, "Line");
                header.Padding = new Thickness(9, 4, 9, 4);
                header.BorderThickness = new Thickness(0, 0, 0, 1);
                return Line(canvas, top: header);
            }
            return canvas;
        }
        return sample.Reading.Kind == "list" ? Table(w, obs, miniature) : Value(w, obs, miniature);
    }

    static FrameworkElement Value(Widget w, Observation obs, bool miniature)
    {
        var number = obs.Last!.Reading.Text;
        var accent = AccentBrush(w.Style.Accent);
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
        var currentNum = Comparison.Number(number);
        var thresholdNum = w.Rule.Mode is AlertType.AtLeast or AlertType.AtMost ? Comparison.Number(w.Rule.Term) : null;
        var met = currentNum.HasValue && thresholdNum.HasValue && (w.Rule.Mode == AlertType.AtLeast
            ? currentNum.Value >= thresholdNum.Value
            : currentNum.Value <= thresholdNum.Value);

        var panel = Col();
        if (!miniature)
        {
            var title = Txt(w.Name, 13, "Soft", true);
            panel.Children.Add(met ? Line(title, right: Badge("조건 충족", dot: true)) : title);
        }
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
            var diff = d == 0 ? "변동 없음" : d.ToString(format, CultureInfo.InvariantCulture);
            var diffText = Txt(diff + "   ·   직전 확인 대비", 11, d == 0 ? "Muted" : "Accent", true);
            if (d != 0)
                diffText.Foreground = accent;
            panel.Children.Add(diffText);
        }
        if (trend.Length >= 2)
        {
            panel.Children.Add(Sparkline(trend, accent, thresholdNum, miniature).Marg(top: miniature ? 7 : 10));
        }
        panel.VerticalAlignment = VerticalAlignment.Center;
        return panel.Marg(miniature ? 12 : 18, 8, miniature ? 12 : 18, 8);
    }

    static FrameworkElement Sparkline(decimal[] trend, Brush accent, decimal? threshold, bool miniature)
    {
        var minVal = trend.Min();
        var maxVal = trend.Max();
        var plotMin = (double)(threshold.HasValue ? Math.Min(minVal, threshold.Value) : minVal);
        var plotMax = (double)(threshold.HasValue ? Math.Max(maxVal, threshold.Value) : maxVal);
        const double chartW = 200;
        double chartH = miniature ? 28 : 40;
        double MapY(double v) => plotMax == plotMin ? chartH / 2 : chartH - 3 - (v - plotMin) / (plotMax - plotMin) * (chartH - 6);

        var line = new Shapes.Polyline
        {
            StrokeThickness = 2.2,
            StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Stroke = accent
        };
        var area = new Shapes.Polygon { StrokeThickness = 0 };
        var accentColor = accent is SolidColorBrush sb ? sb.Color : ((SolidColorBrush)B("Accent")).Color;
        var fill = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0, 1)
        };
        fill.GradientStops.Add(new GradientStop(Color.FromArgb(72, accentColor.R, accentColor.G, accentColor.B), 0));
        fill.GradientStops.Add(new GradientStop(Color.FromArgb(4, accentColor.R, accentColor.G, accentColor.B), 1));
        fill.Freeze();
        area.Fill = fill;

        var step = chartW / Math.Max(1, trend.Length - 1);
        area.Points.Add(new Point(0, chartH));
        Point lastPt = new(0, chartH / 2);
        for (int i = 0; i < trend.Length; i++)
        {
            var pt = new Point(i * step, MapY((double)trend[i]));
            line.Points.Add(pt);
            area.Points.Add(pt);
            lastPt = pt;
        }
        area.Points.Add(new Point(chartW, chartH));

        var canvas = new Canvas { Width = chartW, Height = chartH, ClipToBounds = true };
        canvas.Children.Add(area);
        if (threshold.HasValue)
        {
            var ty = MapY((double)threshold.Value);
            var guide = new Shapes.Line
            {
                X1 = 0,
                X2 = chartW,
                Y1 = ty,
                Y2 = ty,
                Stroke = B("Warning"),
                StrokeThickness = 1.1,
                StrokeDashArray = new DoubleCollection([3, 3]),
                Opacity = 0.75
            };
            canvas.Children.Add(guide);
        }
        canvas.Children.Add(line);
        var endDot = new Shapes.Ellipse { Width = 6, Height = 6, Fill = accent };
        Canvas.SetLeft(endDot, Math.Clamp(lastPt.X - 3, 0, chartW - 6));
        Canvas.SetTop(endDot, Math.Clamp(lastPt.Y - 3, 0, chartH - 6));
        canvas.Children.Add(endDot);

        var scaled = new Viewbox { Child = canvas, Stretch = Stretch.Fill, Height = chartH };
        if (miniature)
            return scaled;
        static string Fmt(decimal v) => v.ToString("#,0.####", CultureInfo.InvariantCulture);
        var caption = Line(
            Txt("최소 " + Fmt(minVal), 10, "Muted"),
            right: Txt("최대 " + Fmt(maxVal), 10, "Muted")).Marg(top: 3);
        return Col(scaled, caption);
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
                var cell = Box(field, header ? "SurfaceSubtle" : highlight ? "Mint" : "Card", 0, 0, "Line");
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
