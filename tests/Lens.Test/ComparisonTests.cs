using Lens.Core;
using static Lens.Test.Fixtures;
using static Lens.Test.Suite;

namespace Lens.Test;

internal static class ComparisonTests
{
    public static void Register(Suite suite)
    {
        var w = DefaultWidget;
        suite.Run("parse a single value", () =>
        {
            Check(Comparison.Number("₩12,300") == 12300);
            Check(Comparison.Number("-2.5%") == -2.5m);
            Check(Comparison.Number("12 / 14") == null);
            Check(Comparison.Number("2026-12-20") == null);
            Check(Comparison.Number("3,45") == null);
            Check(Comparison.Number("v2") == null && Comparison.Number("순번 #23") == null);
            Check(Comparison.Number("−3.12") == -3.12m);
        });
        suite.Run("establish and reset baseline without notification", () =>
        {
            var change = w with { Rule = new(AlertType.Change) };
            Check(!Comparison.Observe(change, new(), First, new()).Notify);
            Check(!Comparison.Observe(change, Start, Value("1000"), new(), true).Notify);
        });
        suite.Run("persist comparison after failure and suppress repeated and unchanged alerts", () =>
        {
            var act = w with { Rule = new(AlertType.AtMost, "1000") };
            var a = Comparison.Observe(act, Start with { Error = "timeout" }, Value("1,000원"), new());
            Check(a.Notify && a.Change?.Before == "₩1,250" && a.Observation.Error == "");
            var b = Comparison.Observe(act, a.Observation, Value("1,000원"), new());
            Check(!b.Notify && b.Change == null);
            var c = Comparison.Observe(act, b.Observation, Value("900원"), new());
            Check(!c.Notify && c.Change != null);
        });
        suite.Run("phrase appears and disappears", () =>
        {
            Check(Observe(AlertType.Appears, "open", "Closed", "OPEN!").Notify);
            Check(!Observe(AlertType.Appears, "open", "Open", "OPEN!").Notify);
            Check(Observe(AlertType.Disappears, "매진", "매진", "예약 가능").Notify);
            Check(Observe(AlertType.AtLeast, "2", "1", "2").Notify);
            Check(!Observe(AlertType.AtLeast, "2", "n/a", "2").Notify);
        });
        suite.Run("overnight quiet hours, boundary and no replay", () =>
        {
            var opt = new Options { Quiet = true };
            Check(opt.IsQuiet(new TimeOnly(22, 0)) && opt.IsQuiet(new(3, 0)) && !opt.IsQuiet(new(8, 0)));
            var result = Observe(AlertType.Change, "", "한글", "Hello", opt with
            {
                QuietFrom = new(2, 0),
                QuietUntil = new(2, 0)
            });
            Check(!result.Notify && result.Change != null);
            Check(!Observe(AlertType.Change, "", "Hello", "Hello").Notify);
        });
        suite.Run("new rows are not existing rows changing their values", () =>
        {
            var table = w with { Rule = new(AlertType.NewRow), Limit = 1 };
            string[][] rows = [["a", "7"], ["b", "2"]];
            var old = new Observation { Last = Value("", "list", rows) };
            Check(!Comparison.Observe(table, old, Value("", "list", [["b", "3"]]), new()).Notify);
            Check(Comparison.Observe(table, old, Value("", "list", [["c", "2"]]), new()).Notify);
        });
        suite.Run("selected columns follow headings", () =>
        {
            var table = w with { Columns = [1], Target = w.Target with { Headers = ["location", "count"] } };
            var output = Comparison.Rows(table, new Reading { Headers = ["count", "location"], Rows = [["9", "Seoul"]] });
            Equal("9", output[0][0]);
        });
        suite.Run("selected rows keep their identity as the first column moves", () =>
        {
            var table = w with { RowKeys = ["C"], Rule = new(AlertType.NewRow), Target = w.Target with { Headers = ["name", "qty"] } };
            var current = Value("", "list") with
            {
                Reading = new Reading { Kind = "list", Headers = ["qty", "name"], Rows = [["5", "A"], ["6", "C"]] }
            };
            Check(Comparison.Rows(table, current.Reading).Single().SequenceEqual(new[] { "C", "6" }));
            var previous = new Observation { Last = Value("", "list") with { Reading = new Reading { Kind = "list", Headers = ["name", "qty"], Rows = [["A", "2"]] } } };
            Check(Comparison.Observe(table, previous, current, new()).Notify);
        });
        suite.Run("new rows that have the same visible value keep separate identities", () =>
        {
            var table = w with { Columns = [1], Rule = new(AlertType.NewRow), Target = w.Target with { Kind = "list" } };
            var before = Value("", "list", [["x", "4"], ["b", "4"]]);
            var after = Value("", "list", [["a", "4"], ["b", "4"]]);
            var result = Comparison.Observe(table, new Observation { Last = before }, after, new());
            Check(result.Notify && result.Change!.After.Contains('a') && result.Change.Before.Contains('x'));
            Check(Comparison.Highlights(table, result.Observation).SequenceEqual(new[] { true, false }));
            Check(!Comparison.Observe(table, result.Observation, after, new()).Notify);
            Check(!Comparison.Compatible(table, after.Reading with { Rows = [["b", "4"], ["b", "5"]] }));
        });
        suite.Run("missing and repeated headers never silently map to the wrong data", () =>
        {
            var table = w with { Target = w.Target with { Kind = "list", Headers = ["place", "value"] } };
            var reading = new Reading { Kind = "list", Headers = ["value", "place"], Rows = [["8", "North"]] };
            Check(Comparison.Compatible(table, reading));
            Check(!Comparison.Compatible(table, reading with { Headers = [] }));
            Check(!Comparison.Compatible(table, reading with { Headers = ["place", "place"] }));
            Check(!Comparison.Compatible(table, reading with { Rows = [["8"]] }));
            Check(!reading.SameContent(reading with { Headers = ["place", "value"] }));
            Check(reading.SameContent(reading with { Rows = [["8", "North"]] }));
        });
        suite.Run("visual changes never invent numbers", () =>
        {
            var a = Comparison.Observe(w, new() { Last = Value("", "area") }, Value("", "area", p: 6), new());
            Check(a.Change == null && a.Observation.Trend.Length == 0);
            var b = Comparison.Observe(w, a.Observation, Value("", "area", p: 180), new());
            Check(b.Change!.BeforePreview![0] == 6 && b.Change.AfterPreview![0] == 180);
        });
        suite.Run("seven days of samples tolerate errors and only alert on entry", () =>
        {
            var widget = w with { Rule = new(AlertType.AtLeast, "50") };
            Observation state = new();
            int alerts = 0;
            for (int minute = 0; minute < 7 * 24 * 60; minute++)
            {
                if (minute % 60 is 5 or 6)
                {
                    state = state with { Error = "offline" };
                    continue;
                }
                var item = Value((minute % 60).ToString()) with { Time = Now.AddMinutes(minute) };
                var result = Comparison.Observe(widget, state, item, new());
                if (result.Notify)
                    alerts++;
                state = result.Observation;
            }
            Equal(7 * 24, alerts);
            Check(state.Error == "" && state.Trend.Length == 40);
        });
        suite.Run("confirm on consecutive samples without inventing a change or replaying a suppressed alert", () =>
        {
            var item = w with { Rule = new(AlertType.AtLeast, "5", Consecutive: 2, CooldownMinutes: 10) };
            var baseline = new Observation { Last = Value("1") };
            Assessment Step(Observation previous, int minute, string text, Options? options = null) =>
                Comparison.Observe(item, previous, Value(text) with { Time = Now.AddMinutes(minute) }, options ?? new());
            var firstHit = Step(baseline, 1, "5");
            Check(!firstHit.Notify && firstHit.Change!.Summary.Contains("+4"));
            var confirmed = Step(firstHit.Observation, 2, "5");
            Check(confirmed.Notify && confirmed.Change == null && confirmed.ConfirmSince == Now.AddMinutes(1));
            using var store = new Store(":memory:", new TestProtection());
            store.Save(item, firstHit.Observation, firstHit.Change);
            store.SaveReadings(new Dictionary<Guid, Assessment> { [item.Id] = confirmed }, _ => true).GetAwaiter().GetResult();
            var history = store.History().Single();
            Check(history.Alert && history.Time == Now.AddMinutes(1) && history.AlertedAt == Now.AddMinutes(2));
            var exit = Step(confirmed.Observation, 3, "4");
            var tooSoon = Step(exit.Observation, 4, "8");
            Check(!tooSoon.Notify && tooSoon.Change != null && !Step(tooSoon.Observation, 12, "8").Notify);
            var later = Step(Step(tooSoon.Observation, 14, "4").Observation, 15, "5");
            Check(Step(later.Observation, 16, "7").Notify);
            Check(!Step(later.Observation with { Error = "offline" }, 16, "7").Notify);
            var quiet = Step(firstHit.Observation, 2, "5", new Options { Quiet = true, QuietFrom = new(0, 0), QuietUntil = new(0, 0) });
            Check(!quiet.Notify && !Step(quiet.Observation, 3, "5").Notify);
            var missed = Schedule.AfterInterruption(item, firstHit.Observation, Now.AddHours(2));
            Check(!Step(missed, 121, "5").Notify);
        });
        suite.Run("new rows must persist and differences distinguish changed, added and removed rows", () =>
        {
            var table = w with { Rule = new(AlertType.NewRow, Consecutive: 2), Target = w.Target with { Kind = "list" } };
            var baseline = new Observation { Last = Value("", "list", [["a", "5"], ["b", "3"]]) };
            var sample = Value("", "list", [["c", "4"], ["a", "7"]]);
            var hit = Comparison.Observe(table, baseline, sample, new());
            Check(!hit.Notify && hit.Change!.Summary == "표시 범위  ·  추가 1  ·  삭제 1  ·  수정 1");
            Check(Comparison.Observe(table, hit.Observation, sample, new()).Notify);
            Check(!Comparison.Observe(table, hit.Observation, Value("", "list", [["a", "7"]]), new()).Notify);
        });
        suite.Run("increase, decrease, delta, percent change and row removal alerts", () =>
        {
            Check(Observe(AlertType.Increase, "", "10", "12").Notify);
            Check(!Observe(AlertType.Increase, "", "10", "10").Notify);
            Check(!Observe(AlertType.Increase, "", "10", "8").Notify);
            Check(Observe(AlertType.Decrease, "", "10", "7").Notify);
            Check(!Observe(AlertType.Decrease, "", "10", "11").Notify);
            Check(Observe(AlertType.DeltaAtLeast, "5", "100", "105").Notify);
            Check(Observe(AlertType.DeltaAtLeast, "5", "100", "94").Notify);
            Check(!Observe(AlertType.DeltaAtLeast, "5", "100", "104").Notify);
            Check(Observe(AlertType.PercentChange, "10", "200", "220").Notify);
            Check(Observe(AlertType.PercentChange, "10", "200", "178").Notify);
            Check(!Observe(AlertType.PercentChange, "10", "200", "210").Notify);
            Check(!Observe(AlertType.PercentChange, "10", "0", "10").Notify);
            var table = w with { Rule = new(AlertType.RowRemoved, Consecutive: 2), Target = w.Target with { Kind = "list" } };
            var baseline = new Observation { Last = Value("", "list", [["a", "5"], ["b", "3"]]) };
            var removed = Value("", "list", [["a", "5"]]);
            var firstHit = Comparison.Observe(table, baseline, removed, new());
            Check(!firstHit.Notify && firstHit.Change != null);
            Check(Comparison.Observe(table, firstHit.Observation, removed, new()).Notify);
            Check(!Comparison.Observe(table, firstHit.Observation, Value("", "list", [["a", "5"], ["b", "3"]]), new()).Notify);
        });
        suite.Run("visual sensitivity presets and temporary mute suppressions", () =>
        {
            var baseFp = new byte[1000];
            var subtle = (byte[])baseFp.Clone();
            for (int i = 0; i < 4; i++)
                subtle[i] = 14;
            Check(Comparison.VisualChange(baseFp, subtle, VisualSensitivity.High));
            Check(!Comparison.VisualChange(baseFp, subtle, VisualSensitivity.Normal));
            var moderate = (byte[])baseFp.Clone();
            for (int i = 0; i < 12; i++)
                moderate[i] = 20;
            Check(Comparison.VisualChange(baseFp, moderate, VisualSensitivity.Normal));
            Check(!Comparison.VisualChange(baseFp, moderate, VisualSensitivity.Low));
            var mutedObs = Start with { MutedUntil = Now.AddHours(1) };
            var duringMute = Comparison.Observe(w with { Rule = new(AlertType.Change) }, mutedObs, Value("₩1,400") with { Time = Now.AddMinutes(30) }, new());
            Check(!duringMute.Notify && duringMute.Change != null && duringMute.Observation.MutedUntil == Now.AddHours(1));
            var afterMute = Comparison.Observe(w with { Rule = new(AlertType.Change) }, duringMute.Observation, Value("₩1,500") with { Time = Now.AddHours(2) }, new());
            Check(afterMute.Notify && afterMute.Observation.MutedUntil == null);
        });
        suite.Run("table target cell numeric rules track exact row and column without mis-mapping", () =>
        {
            var table = w with
            {
                Target = new Anchor { Tag = "table", Kind = "list", Headers = ["방", "잔여", "상태"] },
                Rule = new Alert(AlertType.AtMost, "2", TargetRowKey: "자작나무", TargetColumn: "잔여")
            };
            var r1 = new Reading { Kind = "list", Headers = ["방", "잔여", "상태"], Rows = [["소나무", "1", "가능"], ["자작나무", "5", "가능"]] };
            var r2 = new Reading { Kind = "list", Headers = ["상태", "잔여", "방"], Rows = [["가능", "2", "자작나무"], ["가능", "1", "소나무"]] };
            Check(Comparison.Compatible(table, r1));
            Check(Comparison.Compatible(table, r2));
            Equal(5m, Comparison.TargetCellNumber(table, r1));
            Equal(2m, Comparison.TargetCellNumber(table, r2));
            var o1 = Comparison.Observe(table, new(), First with { Reading = r1 }, new());
            Equal(5m, o1.MetricValue);
            Check(!o1.Notify && o1.Observation.Trend.SequenceEqual([5m]));
            var o2 = Comparison.Observe(table, o1.Observation, First with { Reading = r2 }, new());
            Equal(2m, o2.MetricValue);
            Check(o2.Notify && o2.Observation.Trend.SequenceEqual([5m, 2m]));
            // Missing column header must fail Compatible (SchemaChanged).
            Check(!Comparison.Compatible(table, r2 with { Headers = ["상태", "기타", "방"] }));
            // Missing target row must NOT fire an alert or substitute another row.
            var rMissingRow = new Reading { Kind = "list", Headers = ["방", "잔여", "상태"], Rows = [["소나무", "1", "가능"]] };
            var o3 = Comparison.Observe(table, o1.Observation, First with { Reading = rMissingRow }, new());
            Check(!o3.Notify && o3.MetricValue == null);
        });
        suite.Run("composite AND and OR rules evaluate both immediate and consecutive triggers", () =>
        {
            var andWidget = w with
            {
                Rule = new Alert(AlertType.AtLeast, "100", Combinator: AlertCombinator.And, Secondary: new AlertClause(AlertType.PercentChange, "10"))
            };
            // 95 -> 101 crosses 100 (+6.3%), fails 10% secondary -> no alert
            Check(!Comparison.Observe(andWidget, new() { Last = Value("95") }, Value("101"), new()).Notify);
            // 90 -> 105 crosses 100 AND +16.6% >= 10% -> alert!
            Check(Comparison.Observe(andWidget, new() { Last = Value("90") }, Value("105"), new()).Notify);

            var orWidget = w with
            {
                Rule = new Alert(AlertType.AtMost, "5", Consecutive: 2, Combinator: AlertCombinator.Or, Secondary: new AlertClause(AlertType.Appears, "마감"))
            };
            var h1 = Comparison.Observe(orWidget, new() { Last = Value("10") }, Value("마감") with { Time = Now.AddMinutes(1) }, new());
            Check(!h1.Notify && h1.Observation.Pending?.Hits == 1);
            var h2 = Comparison.Observe(orWidget, h1.Observation, Value("마감") with { Time = Now.AddMinutes(2) }, new());
            Check(h2.Notify);
        });
    }
}
