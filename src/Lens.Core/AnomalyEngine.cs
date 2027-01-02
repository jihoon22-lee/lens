using System.Globalization;

namespace Lens.Core;

public enum AnomalyKind
{
    None,
    EwmaSpike,
    EwmaDrop,
    SeasonalOutlier
}

public sealed record AnomalyResult(
    AnomalyKind Kind,
    double Score,
    decimal ExpectedValue,
    decimal LowerBound,
    decimal UpperBound,
    string Explanation);

public sealed record ForecastResult(
    decimal SlopePerDay,
    double RSquared,
    decimal TargetThreshold,
    DateTimeOffset EstimatedHitUtc,
    string WindowLabel);

public sealed record TrendAnalytics(
    MetricPoint[] EwmaBandLower,
    MetricPoint[] EwmaBandUpper,
    MetricPoint[] Anomalies,
    AnomalyResult? LatestAnomaly,
    ForecastResult? ThresholdEta)
{
    public static readonly TrendAnalytics Empty = new([], [], [], null, null);
}

public static class AnomalyEngine
{
    public const int MinSamples = 12;
    public const int MinSeasonalSlotSamples = 4;
    const double TauSeconds = 6.0 * 3600.0;
    const double SeasonalZThreshold = 3.5;
    const double MinForecastRSquared = 0.65;
    const double MaxForecastDays = 90.0;

    static double SigmaMultiplier(VisualSensitivity sensitivity) => sensitivity switch
    {
        VisualSensitivity.High => 2.2,
        VisualSensitivity.Low => 4.0,
        _ => 3.0
    };

    public static TrendAnalytics Analyze(
        IReadOnlyList<MetricPoint> points,
        Alert? rule = null,
        VisualSensitivity sensitivity = VisualSensitivity.Normal)
    {
        if (points == null || points.Count < MinSamples)
            return TrendAnalytics.Empty;

        var ordered = points.OrderBy(p => p.Time).ToArray();
        var k = SigmaMultiplier(sensitivity);
        var lower = new List<MetricPoint>(ordered.Length);
        var upper = new List<MetricPoint>(ordered.Length);
        var anomalies = new List<MetricPoint>();

        double mean = (double)ordered[0].Value;
        double variance = 0;
        var prevTime = ordered[0].Time;
        AnomalyResult? latestEwma = null;

        for (int i = 0; i < ordered.Length; i++)
        {
            var pt = ordered[i];
            var v = (double)pt.Value;
            var dt = Math.Max(0, (pt.Time - prevTime).TotalSeconds);
            var alpha = i == 0 ? 1.0 : 1.0 - Math.Exp(-dt / TauSeconds);
            if (i > 0)
                alpha = Math.Clamp(alpha, 0.02, 0.95);

            var std = Math.Sqrt(Math.Max(0, variance));
            var lo = ToSafeDecimal(mean - k * std);
            var hi = ToSafeDecimal(mean + k * std);
            if (i >= MinSamples - 1)
            {
                lower.Add(new MetricPoint(pt.Time, lo));
                upper.Add(new MetricPoint(pt.Time, hi));
                if (std > 1e-9)
                {
                    var z = (v - mean) / std;
                    if (Math.Abs(z) >= k)
                    {
                        anomalies.Add(pt);
                        if (i == ordered.Length - 1)
                        {
                            var kind = z > 0 ? AnomalyKind.EwmaSpike : AnomalyKind.EwmaDrop;
                            var dir = z > 0 ? "급등" : "급락";
                            latestEwma = new AnomalyResult(
                                kind,
                                Math.Round(z, 2),
                                ToSafeDecimal(mean),
                                lo,
                                hi,
                                $"이동평균({Fmt(ToSafeDecimal(mean))}) 대비 {z:+0.0;-0.0}σ {dir}");
                        }
                    }
                }
            }

            if (i == 0)
            {
                mean = v;
                variance = 0;
            }
            else
            {
                var diff = v - mean;
                mean += alpha * diff;
                variance = (1.0 - alpha) * (variance + alpha * diff * diff);
            }
            prevTime = pt.Time;
        }

        var seasonal = CheckSeasonal(ordered[..^1], ordered[^1]);
        var latestAnomaly = seasonal ?? latestEwma;
        if (seasonal != null && (anomalies.Count == 0 || anomalies[^1].Time != ordered[^1].Time))
            anomalies.Add(ordered[^1]);

        var eta = ComputeForecast(ordered, rule);
        return new TrendAnalytics(lower.ToArray(), upper.ToArray(), anomalies.ToArray(), latestAnomaly, eta);
    }

    public static AnomalyResult EvaluateLatest(
        IReadOnlyList<MetricPoint> history,
        decimal latestValue,
        DateTimeOffset latestTime,
        VisualSensitivity sensitivity = VisualSensitivity.Normal)
    {
        if (history == null || history.Count < MinSamples - 1)
            return new AnomalyResult(AnomalyKind.None, 0, latestValue, latestValue, latestValue, "");
        var combined = history.Append(new MetricPoint(latestTime, latestValue)).ToArray();
        var analysis = Analyze(combined, null, sensitivity);
        return analysis.LatestAnomaly ?? new AnomalyResult(AnomalyKind.None, 0, latestValue, latestValue, latestValue, "");
    }

    static AnomalyResult? CheckSeasonal(IReadOnlyList<MetricPoint> prior, MetricPoint current)
    {
        if (prior.Count < MinSeasonalSlotSamples)
            return null;

        var local = current.Time.LocalDateTime;
        var hourBucket = local.Hour / 2;
        var slot = prior
            .Where(p => p.Time.LocalDateTime.DayOfWeek == local.DayOfWeek && p.Time.LocalDateTime.Hour / 2 == hourBucket)
            .Select(p => (double)p.Value)
            .ToArray();
        var slotLabel = $"{DayName(local.DayOfWeek)} {hourBucket * 2:00}시";

        if (slot.Length < MinSeasonalSlotSamples)
        {
            slot = prior
                .Where(p => p.Time.LocalDateTime.Hour / 2 == hourBucket)
                .Select(p => (double)p.Value)
                .ToArray();
            slotLabel = $"{hourBucket * 2:00}시대";
        }
        if (slot.Length < MinSeasonalSlotSamples)
        {
            slot = prior.Select(p => (double)p.Value).ToArray();
            slotLabel = "전체 기간";
        }

        var median = Median(slot);
        var absDevs = slot.Select(x => Math.Abs(x - median)).ToArray();
        var mad = Median(absDevs);
        if (mad <= 1e-9)
            return null;

        var cur = (double)current.Value;
        var z = 0.6745 * (cur - median) / mad;
        if (Math.Abs(z) < SeasonalZThreshold)
            return null;

        var halfBand = SeasonalZThreshold * mad / 0.6745;
        var dir = z > 0 ? "상승" : "하락";
        return new AnomalyResult(
            AnomalyKind.SeasonalOutlier,
            Math.Round(z, 2),
            ToSafeDecimal(median),
            ToSafeDecimal(median - halfBand),
            ToSafeDecimal(median + halfBand),
            $"{slotLabel} 중앙값({Fmt(ToSafeDecimal(median))}) 대비 {z:+0.0;-0.0}σ 이례적 {dir}");
    }

    static ForecastResult? ComputeForecast(IReadOnlyList<MetricPoint> ordered, Alert? rule)
    {
        if (rule == null || rule.Mode is not (AlertType.AtLeast or AlertType.AtMost))
            return null;
        if (Comparison.Number(rule.Term) is not decimal target)
            return null;

        var now = ordered[^1].Time;
        var cur = (double)ordered[^1].Value;
        var tgt = (double)target;
        if (rule.Mode == AlertType.AtLeast && cur >= tgt)
            return null;
        if (rule.Mode == AlertType.AtMost && cur <= tgt)
            return null;

        var windows = new (TimeSpan Span, string Label)[]
        {
            (TimeSpan.FromHours(24), "최근 24시간 기준"),
            (TimeSpan.FromDays(7), "최근 7일 기준"),
            (TimeSpan.FromDays(30), "최근 30일 기준")
        };

        foreach (var (span, label) in windows)
        {
            var slice = ordered.Where(p => now - p.Time <= span).ToArray();
            if (slice.Length < 6)
                continue;
            var totalHours = (slice[^1].Time - slice[0].Time).TotalHours;
            if (totalHours < 2.0)
                continue;

            var t0 = slice[0].Time;
            var xs = slice.Select(p => (p.Time - t0).TotalDays).ToArray();
            var ys = slice.Select(p => (double)p.Value).ToArray();
            var xMean = xs.Average();
            var yMean = ys.Average();
            double sxx = 0, sxy = 0, syy = 0;
            for (int i = 0; i < xs.Length; i++)
            {
                var dx = xs[i] - xMean;
                var dy = ys[i] - yMean;
                sxx += dx * dx;
                sxy += dx * dy;
                syy += dy * dy;
            }
            if (sxx <= 1e-12 || syy <= 1e-12)
                continue;
            var slope = sxy / sxx;
            var intercept = yMean - slope * xMean;
            double ssRes = 0;
            for (int i = 0; i < xs.Length; i++)
            {
                var err = ys[i] - (slope * xs[i] + intercept);
                ssRes += err * err;
            }
            var r2 = Math.Max(0, 1.0 - ssRes / syy);
            if (r2 < MinForecastRSquared)
                continue;

            if (rule.Mode == AlertType.AtLeast && slope <= 1e-9)
                continue;
            if (rule.Mode == AlertType.AtMost && slope >= -1e-9)
                continue;

            var daysRemaining = (tgt - cur) / slope;
            if (!double.IsFinite(daysRemaining) || daysRemaining <= 0 || daysRemaining > MaxForecastDays)
                continue;

            return new ForecastResult(
                ToSafeDecimal(slope),
                Math.Round(r2, 2),
                target,
                now.AddDays(daysRemaining),
                label);
        }
        return null;
    }

    static double Median(double[] values)
    {
        var copy = (double[])values.Clone();
        Array.Sort(copy);
        var mid = copy.Length / 2;
        return copy.Length % 2 == 1 ? copy[mid] : (copy[mid - 1] + copy[mid]) / 2.0;
    }

    static decimal ToSafeDecimal(double value)
    {
        if (!double.IsFinite(value))
            return 0m;
        if (value > (double)decimal.MaxValue / 2)
            return decimal.MaxValue / 2;
        if (value < (double)decimal.MinValue / 2)
            return decimal.MinValue / 2;
        return Math.Round((decimal)value, 4);
    }

    static string DayName(DayOfWeek dow) => dow switch
    {
        DayOfWeek.Sunday => "일요일",
        DayOfWeek.Monday => "월요일",
        DayOfWeek.Tuesday => "화요일",
        DayOfWeek.Wednesday => "수요일",
        DayOfWeek.Thursday => "목요일",
        DayOfWeek.Friday => "금요일",
        _ => "토요일"
    };

    static string Fmt(decimal v) => v.ToString("#,0.####", CultureInfo.InvariantCulture);
}
