using System.Text.Json;
using Lens.Core;
using static Lens.Test.Fixtures;
using static Lens.Test.Suite;

namespace Lens.Test;

internal static class ContractTests
{
    public static void Register(Suite suite)
    {
        var w = DefaultWidget;
        suite.Run("reject non-web sources, userinfo, oversized clips", () =>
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
            Check(Wire.SamePage(w.Url, "https://example.test/tickets/"));
            Check(Wire.SamePage(w.Url, "https://example.test/tickets#"));
            Check(!Wire.SamePage("https://example.test/tickets", "https://example.test/tickets/details"));
        });
        suite.Run("cross-language camel case contract", () =>
        {
            var anchor = JsonSerializer.Deserialize<Anchor>("""{"tag":"span","kind":"value","v":1,"rowKey":"7","column":"qty","viewport":[1024,768]}""", Wire.Json);
            Check(anchor!.Valid() && anchor.RowKey == "7");
        });
        suite.Run("legacy and manual picks cannot opt into automatic refresh without identity", () =>
        {
            var weak = new Anchor { Tag = "span", ParentId = "prices", Classes = ["amount"] };
            foreach (var target in new[] { weak, weak with { AutoEligible = true }, w.Target with { AutoEligible = false } })
            {
                var restored = JsonSerializer.Deserialize<Widget>(JsonSerializer.Serialize(w with { Target = target }, Wire.Json), Wire.Json)!;
                Check(restored.DirectOnly && Schedule.Next(restored, Start) == null);
            }
            var png = new byte[25];
            new byte[] { 137, 80, 78, 71 }.CopyTo(png, 0);
            var legacy = new ImportClip(1, w.Url, w.Target, First.Reading, png);
            Check(legacy.Valid() && !legacy.CheckedTarget.CanRefresh);
            var sent = legacy with { Version = 2, AutoEligible = true, Anchor = w.Target with { AutoEligible = true } };
            Check(sent.Valid() && sent.CheckedTarget.CanRefresh);
            Check(!(sent with { AutoEligible = false }).Valid());
            Check(!(sent with { Anchor = weak with { AutoEligible = true } }).Valid());
            Check((sent with { AutoEligible = false, Anchor = weak with { AutoEligible = false } }).Valid());
        });
        suite.Run("legacy rules keep immediate alerts and no cooldown", () =>
        {
            var rule = JsonSerializer.Deserialize<Alert>("""{"mode":1,"term":""}""", Wire.Json);
            Check(rule == new Alert(AlertType.Change));
        });
        suite.Run("monitor topology layouts survive unplug/replug and round-trip cleanly", () =>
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
            Throws<InvalidDataException>(() => (w with { Layout = badRect }).Check());
        });
        suite.Run("legacy observation JSON defaults FailureKind and Store.Maintain preserves data", () =>
        {
            var legacyObs = JsonSerializer.Deserialize<Observation>("""{"error":"offline","networkFailures":2}""", Wire.Json)!;
            Check(legacyObs.FailureKind == ErrorKind.None && legacyObs.NetworkFailures == 2);
            using var store = new Store(":memory:", new TestProtection());
            store.Save(w, Start with { Error = "auth", FailureKind = ErrorKind.AuthRequired });
            store.Maintain();
            var loaded = store.Last(w.Id);
            Check(loaded.FailureKind == ErrorKind.AuthRequired && loaded.Last?.Reading.Text == First.Reading.Text);
        });
        suite.Run("legacy options keep default hotkey and reject invalid alert thresholds", () =>
        {
            var legacyOpt = JsonSerializer.Deserialize<Options>("""{"theme":"dark"}""", Wire.Json)!;
            Equal((uint)0x0003, legacyOpt.HotkeyModifiers);
            Equal((uint)0x4C, legacyOpt.HotkeyKey);
            Equal(0, legacyOpt.RecentUrls.Length);
            Throws<InvalidDataException>(() => (w with { Rule = new(AlertType.DeltaAtLeast, "0") }).Check());
            Throws<InvalidDataException>(() => (w with { Rule = new(AlertType.PercentChange, "-5") }).Check());
            (w with { Rule = new(AlertType.PercentChange, "2.5") }).Check();
            Throws<InvalidDataException>(() => (w with { Style = new WidgetStyle { Accent = "neon" } }).Check());
            Throws<InvalidDataException>(() => (w with { ActiveHours = new ActiveSchedule { Enabled = true, DaysMask = 0 } }).Check());
            var preset = new LayoutPreset("업무", [new WidgetPlacement(w.Id, 10, 20, 300, 180, 96, false, true, 0.9)]);
            Check(preset.Valid());
            // Cell target and composite alert validation
            var listWidget = w with { Target = new Anchor { Tag = "table", Kind = "list", Headers = ["A", "B"] } };
            (listWidget with { Rule = new Alert(AlertType.AtMost, "3", TargetRowKey: "R1", TargetColumn: "B", Priority: AlertPriority.Silent) }).Check();
            Throws<InvalidDataException>(() => (w with { Rule = new Alert(AlertType.AtMost, "3", TargetRowKey: "R1", TargetColumn: "B") }).Check());
            Throws<InvalidDataException>(() => (listWidget with { Rule = new Alert(AlertType.AtMost, "3", TargetRowKey: "R1") }).Check());
            Throws<InvalidDataException>(() => (listWidget with { Rule = new Alert(AlertType.NewRow, "", TargetRowKey: "R1", TargetColumn: "B") }).Check());
            Throws<InvalidDataException>(() => (w with { Rule = new Alert(AlertType.AtLeast, "5", Combinator: AlertCombinator.And, Secondary: null) }).Check());
            Throws<InvalidDataException>(() => (w with { Rule = new Alert(AlertType.AtLeast, "5", Combinator: AlertCombinator.Or, Secondary: new AlertClause(AlertType.PercentChange, "0")) }).Check());
            (w with { Rule = new Alert(AlertType.AtLeast, "5", Combinator: AlertCombinator.And, Secondary: new AlertClause(AlertType.PercentChange, "10")) }).Check();
        });
    }
}
