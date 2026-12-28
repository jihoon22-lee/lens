using System.Globalization;
using System.Text;

namespace Lens.Core;

public readonly record struct MetricPoint(DateTimeOffset Time, decimal Value);

public sealed record MetricSummary(
    int Count,
    decimal Min,
    decimal Max,
    decimal Average,
    decimal First,
    decimal Last,
    decimal Delta,
    decimal? PercentDelta);

internal sealed record MetricEntry(int Sec, decimal Val);

public static class Metrics
{
    public const int RetentionDays = 90;
    public const int MaxEntriesPerDay = 1440;

    public static int DayKey(DateTimeOffset utc)
    {
        var d = utc.UtcDateTime;
        return d.Year * 10000 + d.Month * 100 + d.Day;
    }

    public static int SecOfDay(DateTimeOffset utc)
    {
        var d = utc.UtcDateTime;
        return d.Hour * 3600 + d.Minute * 60 + d.Second;
    }

    public static DateTimeOffset ToTimestamp(int dayKey, int secOfDay)
    {
        int year = dayKey / 10000;
        int month = (dayKey / 100) % 100;
        int day = dayKey % 100;
        var baseDate = new DateTimeOffset(year, month, day, 0, 0, 0, TimeSpan.Zero);
        return baseDate.AddSeconds(Math.Clamp(secOfDay, 0, 86399));
    }

    public static MetricSummary? Summarize(IReadOnlyList<MetricPoint> points)
    {
        if (points.Count == 0)
            return null;
        decimal min = points[0].Value;
        decimal max = points[0].Value;
        double sum = 0;
        for (int i = 0; i < points.Count; i++)
        {
            var v = points[i].Value;
            if (v < min)
                min = v;
            if (v > max)
                max = v;
            sum += (double)v;
        }
        var first = points[0].Value;
        var last = points[^1].Value;
        decimal avg;
        try
        { avg = (decimal)(sum / points.Count); }
        catch (OverflowException) { avg = last; }
        decimal delta;
        try
        { delta = last - first; }
        catch (OverflowException) { delta = 0; }
        decimal? pct = null;
        if (first != 0)
        {
            try
            { pct = (last - first) / Math.Abs(first) * 100m; }
            catch (OverflowException) { pct = null; }
        }
        return new MetricSummary(points.Count, min, max, avg, first, last, delta, pct);
    }

    // Preserve first, last, and local extrema per bucket so spikes/dips remain visible.
    public static IReadOnlyList<MetricPoint> Downsample(IReadOnlyList<MetricPoint> points, int maxPoints)
    {
        if (maxPoints < 4 || points.Count <= maxPoints)
            return points;
        var result = new List<MetricPoint>(maxPoints) { points[0] };
        int inner = points.Count - 2;
        int buckets = Math.Max(1, (maxPoints - 2) / 2);
        double step = (double)inner / buckets;
        for (int b = 0; b < buckets; b++)
        {
            int start = 1 + (int)Math.Floor(b * step);
            int end = Math.Min(points.Count - 1, 1 + (int)Math.Floor((b + 1) * step));
            if (start >= end)
                continue;
            int minIdx = start, maxIdx = start;
            for (int i = start + 1; i < end; i++)
            {
                if (points[i].Value < points[minIdx].Value)
                    minIdx = i;
                if (points[i].Value > points[maxIdx].Value)
                    maxIdx = i;
            }
            if (minIdx == maxIdx)
                result.Add(points[minIdx]);
            else if (minIdx < maxIdx)
            {
                result.Add(points[minIdx]);
                result.Add(points[maxIdx]);
            }
            else
            {
                result.Add(points[maxIdx]);
                result.Add(points[minIdx]);
            }
        }
        result.Add(points[^1]);
        return result;
    }

    public static string ToCsv(string widgetName, IReadOnlyList<MetricPoint> points)
    {
        static string Esc(string s) => "\"" + s.Replace("\"", "\"\"") + "\"";
        var sb = new StringBuilder();
        sb.AppendLine("시각,위젯,값");
        foreach (var p in points)
        {
            sb.AppendLine(string.Join(',',
                Esc(p.Time.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)),
                Esc(widgetName),
                p.Value.ToString(CultureInfo.InvariantCulture)));
        }
        return sb.ToString();
    }
}
