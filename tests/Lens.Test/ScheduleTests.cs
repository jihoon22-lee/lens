using Lens.Core;
using static Lens.Test.Fixtures;
using static Lens.Test.Suite;

namespace Lens.Test;

internal static class ScheduleTests
{
    public static void Register(Suite suite)
    {
        var w = DefaultWidget;
        suite.Run("group compatible viewports only, skip manual and paused", () =>
        {
            Check(Schedule.Next(w, Start) == Now.AddMinutes(5));
            Check(Schedule.Next(w with { Paused = true }, Start) == null);
            Check(Schedule.Next(w with { ManualOnly = true }, Start) == null);
            Equal(2, Schedule.Batches([w, w with { Id = Guid.NewGuid() }, w with { Target = w.Target with { Viewport = [800, 600] } }]).Count());
        });
        suite.Run("mark missed scheduled intervals on resume without replaying them", () =>
        {
            var later = Now.AddHours(9);
            var gap = Schedule.AfterInterruption(w, Start, later);
            Check(gap.MissedFrom == Now.AddMinutes(5) && gap.MissedUntil == later);
            Check(Schedule.AfterInterruption(w, Start, Now.AddMinutes(4)) == Start);
            Check(Schedule.AfterInterruption(w with { Paused = true }, Start, later) == Start);
            Check(Schedule.AfterInterruption(w with { ManualOnly = true }, Start, later) == Start);
            var result = Comparison.Observe(w with { Rule = new(AlertType.Change) }, gap, Value("1300") with { Time = later }, new());
            Check(result.Notify && result.Observation.MissedUntil == later && Schedule.Next(w, result.Observation) == later.AddMinutes(5));
        });
        suite.Run("transient failures back off up to eight intervals, then reset on success", () =>
        {
            foreach (var attempts in new[] { 1, 2, 3, 9 })
                Check(Schedule.Next(w, Start with { NetworkFailures = attempts }) == Now.AddMinutes(w.Interval * (1 << Math.Min(3, attempts))));
            Check(Schedule.Next(w with { Interval = 1440 }, Start with { NetworkFailures = 3 }) == Now.AddDays(1));
            var result = Comparison.Observe(w, Start with { NetworkFailures = 2 }, First, new());
            Check(Schedule.Next(w, result.Observation) == Now.AddMinutes(5));
        });
    }
}
