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
    System.Windows.Threading.DispatcherTimer? playbackTimer;
    int selectedHours = 24 * 7;
    int frameIndex;
    int playbackSpeed = 1;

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
        Closed += (_, _) => playbackTimer?.Stop();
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
        playbackTimer?.Stop();
        if (widget.Target.Kind == "area")
        {
            RenderTimelapse();
            return;
        }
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

    void RenderTimelapse()
    {
        var since = DateTimeOffset.UtcNow.AddHours(-selectedHours);
        var frames = space.Store.QueryTimelapseFrames(widget.Id, since);
        if (frames.Count == 0)
        {
            body.Children.Add(Box(Col(
                Txt("선택한 기간에 저장된 시각 변화 프레임이 없습니다.", 15, "Ink", true),
                Txt("영역 위젯의 시각 변화가 감지될 때 최소 1시간 간격으로 최대 90일간(180장 · 25MB 상한) 암호화 보관됩니다.", 13, "Muted", wrap: true).Marg(top: 8)), pad: 24));
            return;
        }

        frameIndex = Math.Clamp(frameIndex, 0, frames.Count - 1);
        var imageHost = Box(null, "ImageMatte", 8, 10, "Line");
        imageHost.MinHeight = 220;
        var stampText = Txt("", 12, "Soft", true);
        var slider = new Slider
        {
            Minimum = 0,
            Maximum = Math.Max(0, frames.Count - 1),
            Value = frameIndex,
            TickFrequency = 1,
            IsSnapToTickEnabled = true
        };
        var playBtn = Btn("재생", () => { }, "Quiet", "\uE768");
        var speedBtn = Btn($"{playbackSpeed}x", () => { }, "Quiet");
        var compareIciBtn = Btn("이전 프레임과 ici로 비교", () => { }, "Quiet", "\uE8B8");

        void ShowFrame(int idx)
        {
            frameIndex = Math.Clamp(idx, 0, frames.Count - 1);
            var frame = frames[frameIndex];
            var img = Png(frame.Data);
            img.MaxHeight = 280;
            imageHost.Child = img;
            stampText.Text = $"{frameIndex + 1} / {frames.Count}  ·  {frame.Time.LocalDateTime:yyyy.MM.dd HH:mm}";
            if ((int)slider.Value != frameIndex)
                slider.Value = frameIndex;
            compareIciBtn.IsEnabled = frameIndex > 0 && Platform.IciLauncher.FindExecutable(space.Options.IciExecutablePath) != null;
        }

        slider.ValueChanged += (_, e) => ShowFrame((int)Math.Round(e.NewValue));
        var prevBtn = Tool("\uE76B", "이전 프레임", () => ShowFrame(frameIndex - 1));
        var nextBtn = Tool("\uE76C", "다음 프레임", () => ShowFrame(frameIndex + 1));
        compareIciBtn.Click += (_, _) =>
        {
            if (frameIndex <= 0)
                return;
            if (!Platform.IciLauncher.LaunchCompare(frames[frameIndex - 1].Data, frames[frameIndex].Data, space.Options.IciExecutablePath, out var err))
                Warn(this, err);
        };

        playbackTimer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(1000.0 / playbackSpeed)
        };
        playbackTimer.Tick += (_, _) =>
        {
            if (frameIndex + 1 >= frames.Count)
                ShowFrame(0);
            else
                ShowFrame(frameIndex + 1);
        };
        playBtn.Click += (_, _) =>
        {
            if (playbackTimer.IsEnabled)
            {
                playbackTimer.Stop();
                playBtn.Content = Row(Glyph("\uE768", 14).Marg(right: 6), new TextBlock { Text = "재생" });
            }
            else
            {
                playbackTimer.Start();
                playBtn.Content = Row(Glyph("\uE769", 14).Marg(right: 6), new TextBlock { Text = "일시정지" });
            }
        };
        speedBtn.Click += (_, _) =>
        {
            playbackSpeed = playbackSpeed switch { 1 => 2, 2 => 4, _ => 1 };
            speedBtn.Content = $"{playbackSpeed}x";
            playbackTimer.Interval = TimeSpan.FromMilliseconds(1000.0 / playbackSpeed);
        };

        var controls = Line(
            Row(prevBtn, playBtn.Marg(4, 0, 4, 0), nextBtn, speedBtn.Marg(left: 8)),
            right: compareIciBtn);
        var card = Box(Col(
            Line(Txt("90일 시각 타임랩스", 13, "Ink", true), right: stampText).Marg(bottom: 10),
            imageHost,
            slider.Marg(top: 12, bottom: 8),
            controls), "Card", 16, 12);
        body.Children.Add(card);
        ShowFrame(frameIndex);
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
