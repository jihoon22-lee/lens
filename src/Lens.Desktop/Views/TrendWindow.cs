using System.Globalization;
using System.Text;
using Microsoft.Win32;
using Shapes = System.Windows.Shapes;
using static Lens.Desktop.Views.Ui;

namespace Lens.Desktop.Views;

internal sealed class TrendWindow : Window
{
    readonly Workspace space;
    readonly Widget widget;
    readonly Grid body = new();
    readonly List<(int Hours, Button Button)> rangeButtons = [];
    int selectedHours = 24 * 7;

    public TrendWindow(Workspace space, Widget widget)
    {
        this.space = space;
        this.widget = widget;
        Frame(this, widget.Name + " · 추이 분석 · lens", 760, 540);
        MinWidth = 600;
        MinHeight = 440;

        var ranges = new (int Hours, string Label)[]
        {
            (24, "24시간"),
            (24 * 7, "7일"),
            (24 * 30, "30일"),
            (24 * 90, "90일")
        };
        var rangeRow = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (hours, label) in ranges)
        {
            var h = hours;
            var btn = Btn(label, () => { selectedHours = h; Render(); }, "Quiet");
            btn.MinHeight = 30;
            btn.Padding = new Thickness(12, 4, 12, 4);
            rangeButtons.Add((h, btn));
            rangeRow.Children.Add(btn.Marg(right: 6));
        }

        var export = Btn("CSV 내보내기", ExportCsv, "Quiet", "\uEDE1");
        var close = Btn("닫기", Close, "Primary");
        close.IsCancel = true;

        var header = Line(
            Col(Txt(widget.Name, 20, "Ink", true),
                Txt(Host(widget.Url) + (widget.Rule.HasCellTarget ? $"  ·  {widget.Rule.TargetRowKey} / {widget.Rule.TargetColumn}" : ""), 12, "Muted").Marg(top: 3)),
            right: rangeRow);
        var footer = Line(Txt("로컬 저장소에 최대 90일간 암호화 보관됩니다.", 12, "Muted"), right: Row(export.Marg(right: 8), close));

        Content = Line(body, top: header.Marg(bottom: 16), bottom: footer.Marg(top: 16)).Marg(22, 20, 22, 18);
        Render();
    }

    IReadOnlyList<MetricPoint> LoadRange()
    {
        var now = DateTimeOffset.UtcNow;
        return space.Store.QueryMetrics(widget.Id, now.AddHours(-selectedHours), now.AddMinutes(1));
    }

    void Render()
    {
        foreach (var (hours, btn) in rangeButtons)
        {
            var active = hours == selectedHours;
            btn.SetResourceReference(BackgroundProperty, active ? "Mint" : "Card");
            btn.SetResourceReference(ForegroundProperty, active ? "Accent" : "Soft");
        }
        body.Children.Clear();
        var points = LoadRange();
        var summary = Metrics.Summarize(points);
        if (summary == null)
        {
            body.Children.Add(Box(Col(
                Txt("선택한 기간에 기록된 수치 데이터가 없습니다.", 15, "Ink", true),
                Txt("숫자형 위젯이나 표의 특정 셀 숫자 규칙이 갱신되면 자동으로 시계열이 축적됩니다.", 13, "Muted", wrap: true).Marg(top: 8)), pad: 24));
            return;
        }

        static string Fmt(decimal v) => v.ToString("#,0.####", CultureInfo.InvariantCulture);
        var deltaText = summary.Delta == 0 ? "0" : summary.Delta.ToString("+#,0.####;-#,0.####;0", CultureInfo.InvariantCulture);
        if (summary.PercentDelta is decimal pct)
            deltaText += $" ({pct:+#,0.##;-#,0.##;0}%)";

        var tiles = new System.Windows.Controls.Primitives.UniformGrid { Columns = 4 };
        void Tile(string label, string value, string tone = "Ink") =>
            tiles.Children.Add(Box(Col(Txt(label, 11, "Soft"), Txt(value, 17, tone, true).Marg(top: 5)), "SurfaceSubtle", 12, 10, null).Marg(0, 0, 8, 0));
        Tile("최소", Fmt(summary.Min));
        Tile("최대", Fmt(summary.Max));
        Tile("평균", Fmt(summary.Average));
        Tile($"기간 변화 ({summary.Count}회)", deltaText, summary.Delta == 0 ? "Muted" : "Accent");

        var threshold = widget.Rule.Mode is AlertType.AtLeast or AlertType.AtMost ? Comparison.Number(widget.Rule.Term) : null;
        var analytics = AnomalyEngine.Analyze(points, widget.Rule, widget.Rule.Sensitivity);
        var chart = BuildChart(Metrics.Downsample(points, 180), WidgetBody.AccentBrush(widget.Style.Accent), threshold, analytics);

        var startLabel = points[0].Time.LocalDateTime.ToString("MM.dd HH:mm");
        var midLabel = points[points.Count / 2].Time.LocalDateTime.ToString("MM.dd HH:mm");
        var endLabel = points[^1].Time.LocalDateTime.ToString("MM.dd HH:mm");
        var axis = new Grid();
        axis.ColumnDefinitions.Add(new ColumnDefinition());
        axis.ColumnDefinitions.Add(new ColumnDefinition());
        axis.ColumnDefinitions.Add(new ColumnDefinition());
        var t0 = Txt(startLabel, 11, "Muted");
        var t1 = Txt(midLabel, 11, "Muted");
        t1.HorizontalAlignment = HorizontalAlignment.Center;
        var t2 = Txt(endLabel, 11, "Muted");
        t2.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(t0, 0);
        Grid.SetColumn(t1, 1);
        Grid.SetColumn(t2, 2);
        axis.Children.Add(t0);
        axis.Children.Add(t1);
        axis.Children.Add(t2);

        var insights = Col();
        if (analytics.LatestAnomaly is { Kind: not AnomalyKind.None } anom)
        {
            insights.Children.Add(Box(
                Row(Badge("이상 징후", warn: true, dot: true).Marg(right: 8), Txt(anom.Explanation, 12, "Ink", true, wrap: true)),
                "WarnFill", 10, 8, null).Marg(top: 10));
        }
        if (analytics.ThresholdEta is { } eta)
        {
            var etaMsg = $"추세 예측 ({eta.WindowLabel}): {eta.EstimatedHitUtc.LocalDateTime:MM.dd HH:mm}경 기준({Fmt(eta.TargetThreshold)}) 도달 예상 · R²={eta.RSquared:0.00}";
            insights.Children.Add(Box(
                Row(Badge("도달 예측", dot: true).Marg(right: 8), Txt(etaMsg, 12, "Ink", wrap: true)),
                "Mint", 10, 8, null).Marg(top: 8));
        }

        var chartStack = Col(chart, axis.Marg(top: 8));
        if (insights.Children.Count > 0)
            chartStack.Children.Add(insights);
        var chartCard = Box(chartStack, "Card", 16, 12);
        body.Children.Add(Line(chartCard, top: tiles.Marg(bottom: 14)));
    }

    static FrameworkElement BuildChart(IReadOnlyList<MetricPoint> points, Brush accent, decimal? threshold, TrendAnalytics? analytics = null)
    {
        const double chartW = 640;
        const double chartH = 220;
        var minVal = points.Min(p => p.Value);
        var maxVal = points.Max(p => p.Value);
        var plotMin = (double)(threshold.HasValue ? Math.Min(minVal, threshold.Value) : minVal);
        var plotMax = (double)(threshold.HasValue ? Math.Max(maxVal, threshold.Value) : maxVal);
        if (analytics != null && analytics.EwmaBandLower.Length > 0)
        {
            plotMin = Math.Min(plotMin, (double)analytics.EwmaBandLower.Min(p => p.Value));
            plotMax = Math.Max(plotMax, (double)analytics.EwmaBandUpper.Max(p => p.Value));
        }
        double MapY(double v) => plotMax == plotMin ? chartH / 2 : chartH - 12 - (v - plotMin) / (plotMax - plotMin) * (chartH - 24);

        var canvas = new Canvas { Width = chartW, Height = chartH, ClipToBounds = true };
        for (int g = 0; g <= 3; g++)
        {
            double gy = 12 + (chartH - 24) * g / 3.0;
            canvas.Children.Add(new Shapes.Line
            {
                X1 = 0,
                X2 = chartW,
                Y1 = gy,
                Y2 = gy,
                Stroke = B("Line"),
                StrokeThickness = 1
            });
        }

        var line = new Shapes.Polyline
        {
            StrokeThickness = 2.4,
            StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Stroke = accent
        };
        var area = new Shapes.Polygon { StrokeThickness = 0 };
        var accentColor = accent is SolidColorBrush sb ? sb.Color : ((SolidColorBrush)B("Accent")).Color;
        var fill = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        fill.GradientStops.Add(new GradientStop(Color.FromArgb(64, accentColor.R, accentColor.G, accentColor.B), 0));
        fill.GradientStops.Add(new GradientStop(Color.FromArgb(4, accentColor.R, accentColor.G, accentColor.B), 1));
        fill.Freeze();
        area.Fill = fill;

        var startTick = points[0].Time.ToUnixTimeSeconds();
        var rawSpan = points[^1].Time.ToUnixTimeSeconds() - startTick;
        double MapX(DateTimeOffset time, int fallbackIdx) =>
            points.Count == 1 ? chartW / 2 :
            rawSpan > 0 ? Math.Clamp((time.ToUnixTimeSeconds() - startTick) / (double)rawSpan * chartW, 0, chartW) :
            fallbackIdx / (double)(points.Count - 1) * chartW;

        if (analytics != null && analytics.EwmaBandUpper.Length >= 2 && analytics.EwmaBandLower.Length == analytics.EwmaBandUpper.Length)
        {
            var band = new Shapes.Polygon
            {
                StrokeThickness = 0,
                Fill = new SolidColorBrush(Color.FromArgb(24, accentColor.R, accentColor.G, accentColor.B))
            };
            for (int i = 0; i < analytics.EwmaBandUpper.Length; i++)
                band.Points.Add(new Point(MapX(analytics.EwmaBandUpper[i].Time, i), MapY((double)analytics.EwmaBandUpper[i].Value)));
            for (int i = analytics.EwmaBandLower.Length - 1; i >= 0; i--)
                band.Points.Add(new Point(MapX(analytics.EwmaBandLower[i].Time, i), MapY((double)analytics.EwmaBandLower[i].Value)));
            canvas.Children.Add(band);
        }

        area.Points.Add(new Point(0, chartH));
        Point lastPt = new(0, chartH / 2);
        for (int i = 0; i < points.Count; i++)
        {
            double x = MapX(points[i].Time, i);
            var pt = new Point(x, MapY((double)points[i].Value));
            line.Points.Add(pt);
            area.Points.Add(pt);
            lastPt = pt;
        }
        area.Points.Add(new Point(lastPt.X, chartH));
        canvas.Children.Add(area);

        if (threshold.HasValue)
        {
            var ty = MapY((double)threshold.Value);
            canvas.Children.Add(new Shapes.Line
            {
                X1 = 0,
                X2 = chartW,
                Y1 = ty,
                Y2 = ty,
                Stroke = B("Warning"),
                StrokeThickness = 1.4,
                StrokeDashArray = new DoubleCollection([4, 4]),
                Opacity = 0.85
            });
        }

        canvas.Children.Add(line);
        if (analytics != null && analytics.Anomalies.Length > 0)
        {
            foreach (var anom in analytics.Anomalies.TakeLast(12))
            {
                var ax = MapX(anom.Time, 0);
                var ay = MapY((double)anom.Value);
                var marker = new Shapes.Ellipse
                {
                    Width = 8,
                    Height = 8,
                    Fill = B("Warning"),
                    Stroke = B("Card"),
                    StrokeThickness = 1.5
                };
                Canvas.SetLeft(marker, Math.Clamp(ax - 4, 0, chartW - 8));
                Canvas.SetTop(marker, Math.Clamp(ay - 4, 0, chartH - 8));
                canvas.Children.Add(marker);
            }
        }
        var dot = new Shapes.Ellipse { Width = 8, Height = 8, Fill = accent };
        Canvas.SetLeft(dot, Math.Clamp(lastPt.X - 4, 0, chartW - 8));
        Canvas.SetTop(dot, Math.Clamp(lastPt.Y - 4, 0, chartH - 8));
        canvas.Children.Add(dot);

        return new Viewbox { Child = canvas, Stretch = Stretch.Fill, Height = chartH };
    }

    void ExportCsv()
    {
        var points = LoadRange();
        if (points.Count == 0)
        {
            Info(this, "내보낼 시계열 데이터가 없습니다.");
            return;
        }
        var dlg = new SaveFileDialog
        {
            Filter = "CSV 파일|*.csv",
            FileName = "lens-trend-" + DateTime.Now.ToString("yyyyMMdd") + ".csv"
        };
        if (dlg.ShowDialog(this) != true)
            return;
        try
        {
            File.WriteAllText(dlg.FileName, Metrics.ToCsv(widget.Name, points), new UTF8Encoding(true));
            Info(this, "시계열 데이터를 CSV로 내보냈습니다.");
        }
        catch (Exception) { Warn(this, "CSV 파일을 저장할 수 없습니다."); }
    }
}
