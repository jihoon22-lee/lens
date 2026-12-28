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
        suite.Run("active schedule skips off-hours without false gaps and respects battery multiplier", () =>
        {
            // 2026-12-21 is Monday (UTC)
            var mondayMorning = new DateTimeOffset(2026, 12, 21, 8, 30, 0, TimeSpan.Zero);
            var weekdays = new ActiveSchedule { Enabled = true, DaysMask = 0x3E, From = new(9, 0), Until = new(18, 0) };
            var scheduled = w with { ActiveHours = weekdays };
            Check(!weekdays.IsActive(mondayMorning.UtcDateTime));
            Check(weekdays.IsActive(new DateTime(2026, 12, 21, 9, 0, 0)));
            Check(!weekdays.IsActive(new DateTime(2026, 12, 21, 18, 0, 0)));
            var next = Schedule.Next(scheduled, new Observation { Attempted = mondayMorning }, 1, mondayMorning, TimeZoneInfo.Utc);
            Equal(new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero), next);
            // Sleeping from Friday 17:58 to Monday 08:50 should NOT mark an observation gap outside active hours.
            var fridayEnd = new DateTimeOffset(2026, 12, 18, 17, 58, 0, TimeSpan.Zero);
            var mondayBeforeOpen = new DateTimeOffset(2026, 12, 21, 8, 50, 0, TimeSpan.Zero);
            var noGap = Schedule.AfterInterruption(scheduled, new Observation { Attempted = fridayEnd }, mondayBeforeOpen, TimeZoneInfo.Utc);
            Check(noGap.MissedFrom == null);
            // Overnight schedule (22:00 ~ 06:00)
            var night = new ActiveSchedule { Enabled = true, DaysMask = 0x7F, From = new(22, 0), Until = new(6, 0) };
            Check(night.IsActive(new DateTime(2026, 12, 21, 23, 0, 0)));
            Check(night.IsActive(new DateTime(2026, 12, 22, 2, 0, 0)));
            Check(!night.IsActive(new DateTime(2026, 12, 22, 12, 0, 0)));
            // Battery 2x slowdown multiplier
            Equal(Now.AddMinutes(10), Schedule.Next(w, Start, intervalMultiplier: 2));
            // SlowOnBattery at 8 minutes (due at 10) must NOT mark a false observation gap.
            Check(Schedule.AfterInterruption(w, Start, Now.AddMinutes(8), intervalMultiplier: 2).MissedFrom == null);
            Check(Schedule.AfterInterruption(w, Start, Now.AddMinutes(12), intervalMultiplier: 2).MissedFrom == Now.AddMinutes(10));
            // PauseOnBattery must NEVER mark an observation gap while intentionally suspended.
            Check(Schedule.AfterInterruption(w, Start, Now.AddHours(3), intervalMultiplier: 1, batteryPaused: true).MissedFrom == null);
        });
    }
}
