using Lens.Core;
using static Lens.Test.Fixtures;
using static Lens.Test.Suite;

namespace Lens.Test;

internal static class AnomalyTests
{
    public static void Register(Suite suite)
    {
        suite.Run("AnomalyEngine suppresses detection when fewer than 12 samples exist", () =>
        {
            var points = Enumerable.Range(0, 8)
                .Select(i => new MetricPoint(Now.AddHours(i), 100m))
                .ToArray();
            var res = AnomalyEngine.Analyze(points);
            Equal(0, res.EwmaBandLower.Length);
            Check(res.LatestAnomaly == null);
            Check(res.ThresholdEta == null);
        });

        suite.Run("AnomalyEngine detects EWMA spikes and drops with configurable sensitivity", () =>
        {
            var basePoints = Enumerable.Range(0, 20)
                .Select(i => new MetricPoint(Now.AddHours(i), 100m + (i % 2 == 0 ? 1m : -1m)))
                .ToList();
            basePoints.Add(new MetricPoint(Now.AddHours(21), 160m));
            var spike = AnomalyEngine.Analyze(basePoints, null, VisualSensitivity.Normal);
            Check(spike.LatestAnomaly != null && spike.LatestAnomaly.Kind != AnomalyKind.None);
            Check(spike.Anomalies.Length >= 1);

            var dropPoints = Enumerable.Range(0, 20)
                .Select(i => new MetricPoint(Now.AddHours(i), 100m + (i % 2 == 0 ? 1m : -1m)))
                .ToList();
            dropPoints.Add(new MetricPoint(Now.AddHours(21), 40m));
            var drop = AnomalyEngine.Analyze(dropPoints, null, VisualSensitivity.Normal);
            Check(drop.LatestAnomaly != null && drop.LatestAnomaly.Kind != AnomalyKind.None);
        });

        suite.Run("AnomalyEngine detects seasonal MAD Z-score outliers", () =>
        {
            // Repeat 6 weekly observations at the exact same DayOfWeek/Hour slot.
            var points = new List<MetricPoint>();
            var start = new DateTimeOffset(2026, 9, 1, 14, 0, 0, TimeSpan.Zero);
            for (int week = 0; week < 6; week++)
            {
                var baseTs = start.AddDays(week * 7);
                points.Add(new MetricPoint(baseTs.AddHours(-2), 50m + (week % 2)));
                points.Add(new MetricPoint(baseTs, 100m + (week % 2 == 0 ? 2m : -2m)));
            }
            var outlierTs = start.AddDays(6 * 7);
            var eval = AnomalyEngine.EvaluateLatest(points, 180m, outlierTs);
            Equal(AnomalyKind.SeasonalOutlier, eval.Kind);
            Check(eval.Score > 3.5);
        });

        suite.Run("AnomalyEngine forecasts linear OLS threshold ETA when R^2 >= 0.65", () =>
        {
            var points = Enumerable.Range(0, 12)
                .Select(i => new MetricPoint(Now.AddHours(i * 2), 10m + i * 2m))
                .ToArray();
            var rule = new Alert(AlertType.AtLeast, "50");
            var res = AnomalyEngine.Analyze(points, rule);
            Check(res.ThresholdEta != null);
            Check(res.ThresholdEta!.RSquared >= 0.99);
            Equal(50m, res.ThresholdEta.TargetThreshold);
            Check(res.ThresholdEta.EstimatedHitUtc > points[^1].Time);
            Check(res.ThresholdEta.EstimatedHitUtc < points[^1].Time.AddDays(2));

            // Moving away from threshold produces no ETA.
            var downRule = new Alert(AlertType.AtMost, "0");
            Check(AnomalyEngine.Analyze(points, downRule).ThresholdEta == null);
        });

        suite.Run("AlertType.Anomaly triggers only when isAnomaly is true", () =>
        {
            var w = DefaultWidget with { Rule = new Alert(AlertType.Anomaly) };
            var normal = Comparison.Observe(w, new Observation { Last = Value("100") }, Value("101"), new(), isAnomaly: false);
            Check(!normal.Notify);
            var spiked = Comparison.Observe(w, new Observation { Last = Value("100") }, Value("250"), new(), isAnomaly: true);
            Check(spiked.Notify);
        });
    }
}
