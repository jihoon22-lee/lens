using Lens.Core;
using static Lens.Test.Fixtures;
using static Lens.Test.Suite;

namespace Lens.Test;

internal static class MetricsTests
{
    public static void Register(Suite suite)
    {
        var w = DefaultWidget;
        suite.Run("metric_buckets persists 90-day DPAPI series, prunes expired days and supports range queries", () =>
        {
            var folder = Directory.CreateTempSubdirectory("lens-metrics-");
            try
            {
                var path = Path.Combine(folder.FullName, "board.sqlite");
                var baseTime = new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);
                using (var store = new Store(path, new TestProtection()))
                {
                    var points = new (int DaysAgo, decimal Value)[]
                    {
                        (95, 10m),
                        (45, 25m),
                        (10, 50m),
                        (2, 75m),
                        (0, 100m)
                    };
                    foreach (var (daysAgo, val) in points)
                    {
                        var ts = baseTime.AddDays(-daysAgo);
                        var snap = Value(val.ToString()) with { Time = ts };
                        store.Save(w, new Observation { Last = snap, Attempted = ts }, metricValue: val);
                    }
                    // Day -95 should have been pruned when day 0 was written.
                    var all = store.QueryMetrics(w.Id, baseTime.AddDays(-100), baseTime.AddMinutes(1));
                    Equal(4, all.Count);
                    Equal(25m, all[0].Value);
                    Equal(100m, all[^1].Value);

                    var last7 = store.QueryMetrics(w.Id, baseTime.AddDays(-7), baseTime.AddMinutes(1));
                    Equal(2, last7.Count);
                    Equal(75m, last7[0].Value);

                    var last30 = store.QueryMetrics(w.Id, baseTime.AddDays(-30), baseTime.AddMinutes(1));
                    Equal(3, last30.Count);
                }
                using (var reopened = new Store(path, new TestProtection()))
                {
                    var reloaded = reopened.QueryMetrics(w.Id, baseTime.AddDays(-60), baseTime.AddMinutes(1));
                    Equal(4, reloaded.Count);
                    reopened.Delete(w.Id);
                    Equal(0, reopened.QueryMetrics(w.Id, baseTime.AddDays(-60), baseTime.AddMinutes(1)).Count);
                }
            }
            finally { folder.Delete(true); }
        });

        suite.Run("Metrics.Summarize, Downsample and ToCsv preserve extrema and format safely", () =>
        {
            Check(Metrics.Summarize([]) == null);
            var pts = new List<MetricPoint>();
            for (int i = 0; i < 600; i++)
            {
                decimal v = i == 250 ? 999m : i == 400 ? -50m : 100m + (i % 10);
                pts.Add(new MetricPoint(Now.AddMinutes(i), v));
            }
            var summary = Metrics.Summarize(pts)!;
            Equal(600, summary.Count);
            Equal(-50m, summary.Min);
            Equal(999m, summary.Max);
            Equal(100m, summary.First);
            Equal(109m, summary.Last);
            Equal(9m, summary.Delta);
            Equal(9m, summary.PercentDelta);

            var sampled = Metrics.Downsample(pts, 100);
            Check(sampled.Count <= 102 && sampled[0] == pts[0] && sampled[^1] == pts[^1]);
            Check(sampled.Any(p => p.Value == 999m) && sampled.Any(p => p.Value == -50m));

            var zeroStart = Metrics.Summarize([new MetricPoint(Now, 0m), new MetricPoint(Now.AddMinutes(1), 5m)])!;
            Check(zeroStart.PercentDelta == null && zeroStart.Delta == 5m);

            var csv = Metrics.ToCsv("좌석 \"A\"", [new MetricPoint(Now, 12.5m)]);
            Check(csv.Contains("시각,위젯,값") && csv.Contains("\"좌석 \"\"A\"\"\"") && csv.Contains("12.5"));
        });

        suite.Run("SaveReadings records metric_buckets and Restore clears them on target change", () =>
        {
            using var store = new Store(":memory:", new TestProtection());
            store.Save(w, Start);
            var a1 = Comparison.Observe(w, Start, Value("1500") with { Time = Now.AddMinutes(1) }, new());
            Equal(1500m, a1.MetricValue);
            store.SaveReadings(new Dictionary<Guid, Assessment> { [w.Id] = a1 }, _ => true).GetAwaiter().GetResult();
            var pts = store.QueryMetrics(w.Id, Now.AddMinutes(-5), Now.AddMinutes(5));
            Equal(1, pts.Count);
            Equal(1500m, pts[0].Value);
            store.Restore(new Backup(1, new(), [w with { Url = "https://example.test/changed" }]));
            Equal(0, store.QueryMetrics(w.Id, Now.AddMinutes(-5), Now.AddMinutes(5)).Count);
        });
    }
}
