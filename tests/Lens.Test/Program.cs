using System.Text.Json;
using System.Xml.Linq;
using Lens.Core;

var now = new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
var w = new Widget { Name = "예매", Url = "https://example.test/tickets", Target = new Anchor { Tag = "span", Attrs = new() { ["id"] = "seats" } } };
var first = Value("₩1,250");
var start = new Observation { Last = first, Attempted = now };
var cases = new XElement("testsuite", new XAttribute("name", "Lens.Core"));
var failures = 0;
void Run(string name, Action test)
{
    var row = new XElement("testcase", new XAttribute("name", name));
    try
    {
        test();
    }
    catch (Exception ex)
    {
        failures++;
        Console.Error.WriteLine(name + ": " + ex);
        row.Add(new XElement("failure", ex.ToString()));
    }
    cases.Add(row);
}
void Check(bool b) { if (!b) throw new InvalidOperationException("Expected true"); }
Snapshot Value(string text, string kind = "value", string[][]? rows = null, byte p = 1) =>
    new(new Reading { Text = text, Kind = kind, Rows = rows ?? [], Clip = new(0, 0, 130, 55) }, [p], [p, p, p], [p], now);
Assessment Test(AlertType type, string term, string before, string after, Options? settings = null) =>
    Comparison.Observe(w with
    {
        Rule = new(type, term)
    }, new Observation { Last = Value(before) }, Value(after), settings ?? new());
Run("parse a single value", () =>
{
    Check(Comparison.Number("₩12,300") == 12300);
    Check(Comparison.Number("-2.5%") == -2.5m);
    Check(Comparison.Number("12 / 14") == null);
    Check(Comparison.Number("2026-12-20") == null);
    Check(Comparison.Number("3,45") == null);
    Check(Comparison.Number("v2") == null && Comparison.Number("순번 #23") == null);
    Check(Comparison.Number("−3.12") == -3.12m);
});
Run("establish and reset baseline without notification", () =>
{
    var change = w with
    {
        Rule = new(AlertType.Change)
    };
    Check(!Comparison.Observe(change, new(), first, new()).Notify);
    Check(!Comparison.Observe(change, start, Value("1000"), new(), true).Notify);
});
Run("persist comparison after failure and suppress repeated and unchanged alerts", () =>
{
    var act = w with
    {
        Rule = new(AlertType.AtMost, "1000")
    };
    var a = Comparison.Observe(act, start with
    {
        Error = "timeout"
    }, Value("1,000원"), new());
    Check(a.Notify && a.Change?.Before == "₩1,250" && a.Observation.Error == "");
    var b = Comparison.Observe(act, a.Observation, Value("1,000원"), new());
    Check(!b.Notify && b.Change == null);
    var c = Comparison.Observe(act, b.Observation, Value("900원"), new());
    Check(!c.Notify && c.Change != null);
});
Run("phrase appears and disappears", () =>
{
    Check(Test(AlertType.Appears, "open", "Closed", "OPEN!").Notify);
    Check(!Test(AlertType.Appears, "open", "Open", "OPEN!").Notify);
    Check(Test(AlertType.Disappears, "매진", "매진", "예약 가능").Notify);
    Check(Test(AlertType.AtLeast, "2", "1", "2").Notify);
    Check(!Test(AlertType.AtLeast, "2", "n/a", "2").Notify);
});
Run("overnight quiet hours, boundary and no replay", () =>
{
    var opt = new Options { Quiet = true };
    Check(opt.IsQuiet(new TimeOnly(22, 0)) && opt.IsQuiet(new(3, 0)) && !opt.IsQuiet(new(8, 0)));
    var result = Test(AlertType.Change, "", "한글", "Hello", opt with
    {
        QuietFrom = new(2, 0),
        QuietUntil = new(2, 0)
    });
    Check(!result.Notify && result.Change != null);
    Check(!Test(AlertType.Change, "", "Hello", "Hello").Notify);
});
Run("new rows are not existing rows changing their values", () =>
{
    var table = w with
    {
        Rule = new(AlertType.NewRow),
        Limit = 1
    };
    string[][] rows = [["a", "7"], ["b", "2"]];
    var old = new Observation { Last = Value("", "list", rows) };
    Check(!Comparison.Observe(table, old, Value("", "list", [["b", "3"]]), new()).Notify);
    Check(Comparison.Observe(table, old, Value("", "list", [["c", "2"]]), new()).Notify);
});
Run("selected columns follow headings", () =>
{
    var table = w with
    {
        Columns = [1],
        Target = w.Target with
        {
            Headers = ["location", "count"]
        }
    };
    var output = Comparison.Rows(table, new Reading { Headers = ["count", "location"], Rows = [["9", "Seoul"]] });
    Check(output[0][0] == "9");
});
Run("selected rows keep their identity as the first column moves", () =>
{
    var table = w with
    {
        RowKeys = ["C"],
        Rule = new(AlertType.NewRow),
        Target = w.Target with
        {
            Headers = ["name", "qty"]
        }
    };
    var current = Value("", "list") with
    {
        Reading = new Reading { Kind = "list", Headers = ["qty", "name"], Rows = [["5", "A"], ["6", "C"]] }
    };
    Check(Comparison.Rows(table, current.Reading).Single().SequenceEqual(new[] { "C", "6" }));
    var previous = new Observation { Last = Value("", "list") with { Reading = new Reading { Kind = "list", Headers = ["name", "qty"], Rows = [["A", "2"]] } } };
    Check(Comparison.Observe(table, previous, current, new()).Notify);
});
Run("new rows that have the same visible value keep separate identities", () =>
{
    var table = w with
    {
        Columns = [1],
        Rule = new(AlertType.NewRow),
        Target = w.Target with
        {
            Kind = "list"
        }
    };
    var before = Value("", "list", [["x", "4"], ["b", "4"]]);
    var after = Value("", "list", [["a", "4"], ["b", "4"]]);
    var result = Comparison.Observe(table, new Observation { Last = before }, after, new());
    Check(result.Notify && result.Change!.After.Contains('a') && result.Change.Before.Contains('x'));
    Check(Comparison.Highlights(table, result.Observation).SequenceEqual(new[] { true, false }));
    Check(!Comparison.Observe(table, result.Observation, after, new()).Notify);
    Check(!Comparison.Compatible(table, after.Reading with
    {
        Rows = [["b", "4"], ["b", "5"]]
    }));
});
Run("missing and repeated headers never silently map to the wrong data", () =>
{
    var table = w with
    {
        Target = w.Target with
        {
            Kind = "list",
            Headers = ["place", "value"]
        }
    };
    var reading = new Reading { Kind = "list", Headers = ["value", "place"], Rows = [["8", "North"]] };
    Check(Comparison.Compatible(table, reading));
    Check(!Comparison.Compatible(table, reading with
    {
        Headers = []
    }));
    Check(!Comparison.Compatible(table, reading with
    {
        Headers = ["place", "place"]
    }));
    Check(!Comparison.Compatible(table, reading with
    {
        Rows = [["8"]]
    }));
    Check(!reading.SameContent(reading with
    {
        Headers = ["place", "value"]
    }));
    Check(reading.SameContent(reading with
    {
        Rows = [["8", "North"]]
    }));
});
Run("visual changes never invent numbers", () =>
{
    var a = Comparison.Observe(w, new()
    {
        Last = Value("", "area")
    }, Value("", "area", p: 6), new());
    Check(a.Change == null && a.Observation.Trend.Length == 0);
    var b = Comparison.Observe(w, a.Observation, Value("", "area", p: 180), new());
    Check(b.Change!.BeforePreview![0] == 6 && b.Change.AfterPreview![0] == 180);
});
Run("group compatible viewports only, skip manual and paused", () =>
{
    Check(Schedule.Next(w, start) == now.AddMinutes(5));
    Check(Schedule.Next(w with
    {
        Paused = true
    }, start) == null);
    Check(Schedule.Next(w with
    {
        ManualOnly = true
    }, start) == null);
    Check(Schedule.Batches([w, w with { Id = Guid.NewGuid() }, w with { Target = w.Target with { Viewport = [800, 600] } }]).Count() == 2);
});
Run("mark missed scheduled intervals on resume without replaying them", () =>
{
    var later = now.AddHours(9);
    var gap = Schedule.AfterInterruption(w, start, later);
    Check(gap.MissedFrom == now.AddMinutes(5) && gap.MissedUntil == later);
    Check(Schedule.AfterInterruption(w, start, now.AddMinutes(4)) == start);
    Check(Schedule.AfterInterruption(w with
    {
        Paused = true
    }, start, later) == start);
    Check(Schedule.AfterInterruption(w with
    {
        ManualOnly = true
    }, start, later) == start);
    var result = Comparison.Observe(w with
    {
        Rule = new(AlertType.Change)
    }, gap, Value("1300") with
    {
        Time = later
    }, new());
    Check(result.Notify && result.Observation.MissedUntil == later && Schedule.Next(w, result.Observation) == later.AddMinutes(5));
});
Run("seven days of samples tolerate errors and only alert on entry", () =>
{
    var widget = w with
    {
        Rule = new(AlertType.AtLeast, "50")
    };
    Observation state = new();
    int alerts = 0;
    for (int minute = 0; minute < 7 * 24 * 60; minute++)
    {
        if (minute % 60 is 5 or 6)
        {
            state = state with
            {
                Error = "offline"
            };
            continue;
        }
        var item = Value((minute % 60).ToString()) with
        {
            Time = now.AddMinutes(minute)
        };
        var result = Comparison.Observe(widget, state, item, new());
        if (result.Notify)
            alerts++;
        state = result.Observation;
    }
    Check(alerts == 7 * 24 && state.Error == "" && state.Trend.Length == 40);
});
Run("reject non-web sources, userinfo, oversized clips", () =>
{
    foreach (var u in new[] { "file:///a", "javascript:alert(0)", "https://me@example.test", "data:,a", "" })
        Check(!Wire.IsWeb(u));
    Check(!new Clip(-1, 0, 11, 12).Safe());
    Check(!new Clip(0, 0, 4000, 4000).Safe());
    Check(!Wire.SameSite("https://example.test/page", "https://example.test.evil.test/page"));
    Check(!Wire.SamePage(w.Url, "https://example.test/login"));
    Check(!Wire.SamePage(w.Url, w.Url + "?id=987"));
    Check(!Wire.SamePage(w.Url, w.Url + "#other"));
    Check(Wire.SamePage(w.Url, "https://EXAMPLE.test:443/tickets"));
});
Run("SQLite restart, bounded history, merge and rollback on invalid backup", () =>
{
    var folder = Directory.CreateTempSubdirectory("lens-test-");
    try
    {
        var path = Path.Combine(folder.FullName, "app.db");
        byte[] saved;
        using (var store = new Store(path, new TestOnly()))
        {
            for (int j = 0; j < 57; j++)
                store.Save(w, start, new History(w.Id, now, "old", j.ToString(), null, null, false));
            saved = store.Export();
            Check(!System.Text.Encoding.UTF8.GetString(saved).Contains("1,250"));
        }
        using var db = new Store(path, new TestOnly());
        Check(db.Last(w.Id).Last?.Reading.Text == "₩1,250");
        Check(db.History().Count == 50 && db.History()[0].After == "56");
        var second = w with
        {
            Id = Guid.NewGuid(),
            Name = "둘"
        };
        db.Save(second);
        var backup = db.PreviewBackup(saved);
        db.Restore(backup);
        Check(db.Widgets().Count() == 2 && db.History(w.Id).Count == 50);
        try
        {
            db.Restore(backup with
            {
                Widgets = [w with { Name = "changed" }, second with { Interval = 0 }]
            });
            Check(false);
        }
        catch (InvalidDataException) { }
        Check(db.Widgets().First().Name == w.Name);
        db.Delete(w.Id);
        Check(db.History().Count == 0 && db.Widgets().Single().Id == second.Id);
    }
    finally { folder.Delete(true); }
});
Run("cross-language camel case contract", () =>
{
    var anchor = JsonSerializer.Deserialize<Anchor>("""{"tag":"span","kind":"value","v":1,"rowKey":"7","column":"qty","viewport":[1024,768]}""", Wire.Json);
    Check(anchor!.Valid() && anchor.RowKey == "7");
});
Run("legacy and manual picks cannot opt into automatic refresh without identity", () =>
{
    var weak = new Anchor { Tag = "span", ParentId = "prices", Classes = ["amount"] };
    foreach (var target in new[] { weak, weak with { AutoEligible = true }, w.Target with { AutoEligible = false } })
    {
        var restored = JsonSerializer.Deserialize<Widget>(JsonSerializer.Serialize(w with { Target = target }, Wire.Json), Wire.Json)!;
        Check(restored.DirectOnly && Schedule.Next(restored, start) == null);
    }
    var png = new byte[25];
    new byte[] { 137, 80, 78, 71 }.CopyTo(png, 0);
    var legacy = new ImportClip(1, w.Url, w.Target, first.Reading, png);
    Check(legacy.Valid() && !legacy.CheckedTarget.CanRefresh);
    var sent = legacy with { Version = 2, AutoEligible = true, Anchor = w.Target with { AutoEligible = true } };
    Check(sent.Valid() && sent.CheckedTarget.CanRefresh);
    Check(!(sent with { AutoEligible = false }).Valid());
    Check(!(sent with { Anchor = weak with { AutoEligible = true } }).Valid());
    Check((sent with { AutoEligible = false, Anchor = weak with { AutoEligible = false } }).Valid());
});
Run("transient failures back off up to eight intervals, then reset on success", () =>
{
    foreach (var attempts in new[] { 1, 2, 3, 9 })
        Check(Schedule.Next(w, start with { NetworkFailures = attempts }) == now.AddMinutes(w.Interval * (1 << Math.Min(3, attempts))));
    Check(Schedule.Next(w with { Interval = 1440 }, start with { NetworkFailures = 3 }) == now.AddDays(1));
    var result = Comparison.Observe(w, start with { NetworkFailures = 2 }, first, new());
    Check(Schedule.Next(w, result.Observation) == now.AddMinutes(5));
});
Run("delayed preparation cannot resurrect deleted widgets or undo layout", () =>
{
    using var store = new Store(":memory:", new TestOnly());
    var moved = w with { Layout = w.Layout with { X = 250 } };
    store.Save(moved);
    var update = new Assessment(start, null, false);
    var other = Guid.NewGuid();
    var committed = store.SaveReadings(new Dictionary<Guid, Assessment> { [w.Id] = update, [other] = update }, id => id != other)
        .GetAwaiter().GetResult();
    Check(committed.Single() == w.Id && store.Widgets().Single().Layout.X == 250);
    Check(store.Last(other).Last == null && store.Last(w.Id).Last?.Reading.Text == first.Reading.Text);
});
Run("confirm on consecutive samples without inventing a change or replaying a suppressed alert", () =>
{
    var item = w with { Rule = new(AlertType.AtLeast, "5", Consecutive: 2, CooldownMinutes: 10) };
    var baseline = new Observation { Last = Value("1") };
    Assessment Step(Observation previous, int minute, string text, Options? options = null) =>
        Comparison.Observe(item, previous, Value(text) with { Time = now.AddMinutes(minute) }, options ?? new());
    var firstHit = Step(baseline, 1, "5");
    Check(!firstHit.Notify && firstHit.Change!.Summary.Contains("+4"));
    var confirmed = Step(firstHit.Observation, 2, "5");
    Check(confirmed.Notify && confirmed.Change == null && confirmed.ConfirmSince == now.AddMinutes(1));
    using var store = new Store(":memory:", new TestOnly());
    store.Save(item, firstHit.Observation, firstHit.Change);
    store.SaveReadings(new Dictionary<Guid, Assessment> { [item.Id] = confirmed }, _ => true).GetAwaiter().GetResult();
    var history = store.History().Single();
    Check(history.Alert && history.Time == now.AddMinutes(1) && history.AlertedAt == now.AddMinutes(2));
    var exit = Step(confirmed.Observation, 3, "4");
    var tooSoon = Step(exit.Observation, 4, "8");
    Check(!tooSoon.Notify && tooSoon.Change != null && !Step(tooSoon.Observation, 12, "8").Notify);
    var later = Step(Step(tooSoon.Observation, 14, "4").Observation, 15, "5");
    Check(Step(later.Observation, 16, "7").Notify);
    Check(!Step(later.Observation with { Error = "offline" }, 16, "7").Notify);
    var quiet = Step(firstHit.Observation, 2, "5", new Options { Quiet = true, QuietFrom = new(0, 0), QuietUntil = new(0, 0) });
    Check(!quiet.Notify && !Step(quiet.Observation, 3, "5").Notify);
    var missed = Schedule.AfterInterruption(item, firstHit.Observation, now.AddHours(2));
    Check(!Step(missed, 121, "5").Notify);
});
Run("new rows must persist and differences distinguish changed, added and removed rows", () =>
{
    var table = w with { Rule = new(AlertType.NewRow, Consecutive: 2), Target = w.Target with { Kind = "list" } };
    var baseline = new Observation { Last = Value("", "list", [["a", "5"], ["b", "3"]]) };
    var sample = Value("", "list", [["c", "4"], ["a", "7"]]);
    var hit = Comparison.Observe(table, baseline, sample, new());
    Check(!hit.Notify && hit.Change!.Summary == "표시 범위  ·  추가 1  ·  삭제 1  ·  수정 1");
    Check(Comparison.Observe(table, hit.Observation, sample, new()).Notify);
    Check(!Comparison.Observe(table, hit.Observation, Value("", "list", [["a", "7"]]), new()).Notify);
});
Run("legacy rules keep immediate alerts and no cooldown", () =>
{
    var rule = JsonSerializer.Deserialize<Alert>("""{"mode":1,"term":""}""", Wire.Json);
    Check(rule == new Alert(AlertType.Change));
});
Run("one unreadable row does not hide healthy widgets, observations or history", () =>
{
    var folder = Directory.CreateTempSubdirectory("lens-damage-");
    try
    {
        var path = Path.Combine(folder.FullName, "board.sqlite");
        var bad = w with { Id = Guid.NewGuid(), Name = "broken" };
        var missing = w with { Id = Guid.NewGuid(), Name = "missing" };
        using var store = new Store(path, new TestOnly());
        store.Save(new Options());
        foreach (var item in new[] { w, bad, missing })
            store.Save(item, start, new History(item.Id, now, "1", "2", null, null, false));
        using (var sql = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path};Pooling=False"))
        {
            sql.Open();
            using var cmd = sql.CreateCommand();
            cmd.CommandText = """
                UPDATE widgets SET config=x'ff' WHERE id=$bad;
                UPDATE samples SET data=x'7b7d00' WHERE id=$missing;
                UPDATE settings SET data=x'00';
                UPDATE history SET data=x'00' WHERE id=$bad;
                """;
            cmd.Parameters.AddWithValue("$bad", bad.Id.ToString("N"));
            cmd.Parameters.AddWithValue("$missing", missing.Id.ToString("N"));
            cmd.ExecuteNonQuery();
        }
        Check(store.Widgets().Count() == 2 && store.History().Count == 2);
        Check(store.Last(w.Id).Last?.Reading.Text == first.Reading.Text);
        Check(store.Last(missing.Id).Error.Length > 0 && store.SampleDamaged(missing.Id));
        Check(store.Settings().Theme == "system" && store.SettingsDamaged && store.UnreadableCount == 4);
        Check(store.Widgets().Count() == 2 && store.UnreadableCount == 4);
        try
        { store.PlanRestore(new Backup(1, new(), [bad])); Check(false); }
        catch (InvalidDataException) { }
        store.Save(new Options());
        store.Save(missing, start);
        Check(!store.SettingsDamaged && !store.SampleDamaged(missing.Id));
    }
    finally { folder.Delete(true); }
});
Run("preview differentiates conflicts, keeps restricted targets and drops only replaced samples", () =>
{
    using var store = new Store(":memory:", new TestOnly());
    var restricted = w with { Target = w.Target with { AutoEligible = false } };
    store.Save(restricted, start, new History(w.Id, now, "1", "2", null, null, false));
    var other = w with { Id = Guid.NewGuid(), Name = "second" };
    var preview = store.PlanRestore(new Backup(1, new(), [w, other]));
    Check(preview.Added.Single() == "second" && preview.ReplacedTargets.Length == 0);
    store.Restore(preview.Backup);
    Check(store.Widgets().First().DirectOnly && store.Last(w.Id).Last != null);
    var changed = store.PlanRestore(new Backup(1, new(), [w with { Url = "https://example.test/new" }]));
    Check(changed.Changed.Length == 1 && changed.ReplacedTargets.Length == 1);
    store.Restore(changed.Backup);
    Check(store.Last(w.Id).Last == null && store.History(w.Id).Count == 1 && store.Widgets().Count() == 2);
});
Run("a protection failure midway through restore rolls back both settings and widget edits", () =>
{
    var protection = new TestOnly();
    using var store = new Store(":memory:", protection);
    store.Save(w, start);
    store.Save(new Options { Theme = "dark" });
    protection.RemainingWrites = 2;
    try
    {
        store.Restore(new Backup(1, new Options { Theme = "light" },
            [w with { Name = "changed", Url = "https://example.test/different" }, w with { Id = Guid.NewGuid() }]));
        Check(false);
    }
    catch (System.Security.Cryptography.CryptographicException) { }
    Check(store.Settings().Theme == "dark" && store.Widgets().Single().Name == w.Name &&
        store.Last(w.Id).Last?.Reading.Text == first.Reading.Text);
});
Run("monitor topology layouts survive unplug/replug and round-trip cleanly", () =>
{
    var dual = new Position { Placed = true, X = -1200, Y = 80, Width = 420, Height = 240, Dpi = 144 }
        .RememberTopology("dual-ab");
    var single = dual with { X = 40, Y = 40, Width = 360, Height = 200, Dpi = 96 };
    single = single.RememberTopology("single-a");
    var backToDual = single.ForTopology("dual-ab");
    Check(backToDual.X == -1200 && backToDual.Y == 80 && backToDual.Width == 420 && backToDual.Dpi == 144);
    var unknown = single.ForTopology("unknown-c");
    Check(unknown.X == 40 && unknown.Y == 40);
    var json = JsonSerializer.Serialize(w with { Layout = single }, Wire.Json);
    var restored = JsonSerializer.Deserialize<Widget>(json, Wire.Json)!;
    restored.Check();
    Check(restored.Layout == single);
    var many = single;
    for (int i = 0; i < 16; i++)
        many = many.RememberTopology("topo-" + i);
    Check(many.MonitorLayouts!.Count == 12 && many.MonitorLayouts.ContainsKey("topo-15"));
    var badRect = single with { MonitorLayouts = new() { ["bad"] = new(0, 0, 20, 20, 96) } };
    var invalid = false;
    try
    { (w with { Layout = badRect }).Check(); }
    catch (InvalidDataException) { invalid = true; }
    Check(invalid);
});
Run("legacy observation JSON defaults FailureKind and Store.Maintain preserves data", () =>
{
    var legacyObs = JsonSerializer.Deserialize<Observation>("""{"error":"offline","networkFailures":2}""", Wire.Json)!;
    Check(legacyObs.FailureKind == ErrorKind.None && legacyObs.NetworkFailures == 2);
    using var store = new Store(":memory:", new TestOnly());
    store.Save(w, start with { Error = "auth", FailureKind = ErrorKind.AuthRequired });
    store.Maintain();
    var loaded = store.Last(w.Id);
    Check(loaded.FailureKind == ErrorKind.AuthRequired && loaded.Last?.Reading.Text == first.Reading.Text);
});
cases.Add(new XAttribute("tests", cases.Elements().Count()), new XAttribute("failures", failures));
if (args.Length == 1)
{
    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(args[0]))!);
    cases.Save(args[0]);
}
Console.WriteLine($"{cases.Elements().Count()} scenarios, {failures} failures");
return failures;

sealed class TestOnly : IProtection
{
    public int RemainingWrites { get; set; } = int.MaxValue;
    public byte[] Seal(byte[] b) => RemainingWrites-- > 0 ? b : throw new System.Security.Cryptography.CryptographicException();
    public byte[] Open(byte[] b) => b;
}
