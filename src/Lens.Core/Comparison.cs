using System.Globalization;
using System.Text.RegularExpressions;

namespace Lens.Core;

public static partial class Comparison
{
    // Parse one value. Don't invent a number for dates, compound readings or pixels.
    [GeneratedRegex(@"^[^\d.,+\-]*([+\-]?(?:\d{1,3}(?:,\d{3})+|\d+)(?:\.\d+)?)[^\d.,+\-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex Numeric();
    public static decimal? Number(string text)
    {
        var value = text.Trim().Replace('−', '-');
        var m = Numeric().Match(value);
        if (!m.Success || !decimal.TryParse(m.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out var n))
            return null;
        var prefix = value[..m.Groups[1].Index].TrimEnd();
        if (prefix.Equals("v", StringComparison.OrdinalIgnoreCase) || prefix.EndsWith('#') ||
            value.Contains('/') || value.Contains(':'))
            return null;
        return n;
    }

    public static int ColumnIndex(Widget w, Reading r, int original)
    {
        if (w.Target.Headers.Length == 0)
            return original;
        if (original < 0 || original >= w.Target.Headers.Length)
            return -1;
        var name = w.Target.Headers[original];
        int index = Array.IndexOf(r.Headers, name);
        return index == Array.LastIndexOf(r.Headers, name) ? index : -1;
    }
    public static string RowKey(Widget w, Reading r, string[] row) =>
        row.ElementAtOrDefault(ColumnIndex(w, r, 0)) ?? "";
    public static int[] Columns(Widget w, Reading r) => w.Columns.Length != 0 ? w.Columns :
        Enumerable.Range(0, w.Target.Headers.Length > 0 ? w.Target.Headers.Length :
        Math.Max(r.Headers.Length, r.Rows.Length == 0 ? 1 : r.Rows.Max(x => x.Length))).ToArray();

    static IEnumerable<(string Id, string[] Cells)> Project(Widget w, Reading r)
    {
        var columns = Columns(w, r).Select(i => ColumnIndex(w, r, i)).ToArray();
        return r.Rows.Select(row => (Id: RowKey(w, r, row), Cells: row))
            .Where(row => w.RowKeys.Length == 0 || w.RowKeys.Contains(row.Id)).Take(w.Limit)
            .Select(row => (row.Id, columns.Select(i => row.Cells.ElementAtOrDefault(i) ?? "").ToArray()));
    }

    public static string[][] Rows(Widget w, Reading r) => Project(w, r).Select(row => row.Cells).ToArray();
    public static bool RowIdentityKnown(Widget w, Reading r)
    {
        var keys = r.Rows.Select(row => RowKey(w, r, row)).ToArray();
        return keys.All(k => k.Length > 0) && keys.Distinct().Count() == keys.Length;
    }

    public static string? TargetCellText(Widget w, Reading r)
    {
        if (r.Kind != "list" || !w.Rule.HasCellTarget || !RowIdentityKnown(w, r))
            return null;
        int col = Array.IndexOf(r.Headers, w.Rule.TargetColumn);
        if (col < 0 || col != Array.LastIndexOf(r.Headers, w.Rule.TargetColumn))
            return null;
        foreach (var row in r.Rows)
            if (RowKey(w, r, row) == w.Rule.TargetRowKey)
                return row.ElementAtOrDefault(col);
        return null;
    }

    public static decimal? TargetCellNumber(Widget w, Reading r) =>
        TargetCellText(w, r) is { } txt ? Number(txt) : null;

    public static bool Compatible(Widget w, Reading r)
    {
        if (w.Target.Kind != r.Kind)
            return false;
        if (r.Kind != "list")
            return true;
        var indexes = Columns(w, r).Select(i => ColumnIndex(w, r, i)).ToArray();
        if (indexes.Any(i => i < 0) || r.Rows.Any(row => indexes.Any(i => i >= row.Length)))
            return false;
        if (w.Rule.HasCellTarget)
        {
            int col = Array.IndexOf(r.Headers, w.Rule.TargetColumn);
            if (col < 0 || col != Array.LastIndexOf(r.Headers, w.Rule.TargetColumn))
                return false;
            return RowIdentityKnown(w, r);
        }
        return (w.RowKeys.Length == 0 && w.Rule.Mode is not (AlertType.NewRow or AlertType.RowRemoved)) || RowIdentityKnown(w, r);
    }

    public static string Key(string[] row) => string.Join('\u001f', row);
    public static string Describe(Widget w, Reading r) => r.Kind switch
    {
        "list" => string.Join('\n', Rows(w, r).Select(row => string.Join("  ·  ", row))),
        "area" => "영역 이미지",
        _ => r.Text
    };
    public static bool VisualChange(byte[] old, byte[] current, VisualSensitivity sensitivity = VisualSensitivity.Normal)
    {
        if (old.Length != current.Length)
            return true;
        var (deltaThreshold, divisor) = sensitivity switch
        {
            VisualSensitivity.High => (12, 500),
            VisualSensitivity.Low => (24, 50),
            _ => (16, 200)
        };
        var different = 0;
        for (int i = 0; i < old.Length; i++)
            if (Math.Abs(old[i] - current[i]) >= deltaThreshold)
                different++;
        return different > old.Length / divisor;
    }
    static bool MatchesClause(AlertType mode, string term, string before, string after, bool added, bool removed, bool isAnomaly = false) => mode switch
    {
        AlertType.Change => before != after,
        AlertType.Anomaly => isAnomaly,
        AlertType.NewRow => added,
        AlertType.RowRemoved => removed,
        AlertType.Appears => !before.Contains(term, StringComparison.OrdinalIgnoreCase) && after.Contains(term, StringComparison.OrdinalIgnoreCase),
        AlertType.Disappears => before.Contains(term, StringComparison.OrdinalIgnoreCase) && !after.Contains(term, StringComparison.OrdinalIgnoreCase),
        AlertType.AtLeast => Number(before) < Number(term) && Number(after) >= Number(term),
        AlertType.AtMost => Number(before) > Number(term) && Number(after) <= Number(term),
        AlertType.Increase => Number(before) is decimal a && Number(after) is decimal b && b > a,
        AlertType.Decrease => Number(before) is decimal a && Number(after) is decimal b && b < a,
        AlertType.DeltaAtLeast => Number(before) is decimal a && Number(after) is decimal b && Number(term) is decimal t && t > 0 && Math.Abs(b - a) >= t,
        AlertType.PercentChange => Number(before) is decimal a && Number(after) is decimal b && Number(term) is decimal t && t > 0 && a != 0 && Math.Abs((b - a) / a) * 100m >= t,
        _ => false
    };

    static bool Matches(Alert rule, string before, string after, bool added, bool removed, string? cellBefore, string? cellAfter, bool isAnomaly = false)
    {
        if (rule.HasCellTarget && (cellBefore == null || cellAfter == null))
            return false;
        var evalBefore = rule.HasCellTarget ? cellBefore! : before;
        var evalAfter = rule.HasCellTarget ? cellAfter! : after;
        var primary = rule.Mode == AlertType.Change && !rule.HasCellTarget
            ? true
            : MatchesClause(rule.Mode, rule.Term, evalBefore, evalAfter, added, removed, isAnomaly);
        if (rule.Combinator == AlertCombinator.None || rule.Secondary is not { Mode: not AlertType.None } sec)
            return primary;
        var secondary = sec.Mode == AlertType.Change && !rule.HasCellTarget
            ? true
            : MatchesClause(sec.Mode, sec.Term, evalBefore, evalAfter, added, removed, isAnomaly);
        return rule.Combinator == AlertCombinator.And ? primary && secondary : primary || secondary;
    }

    public static Assessment Observe(Widget w, Observation previous, Snapshot sample, Options options, bool reset = false, bool isAnomaly = false)
    {
        var last = reset ? null : previous.Last;
        var newText = Describe(w, sample.Reading);
        var oldText = last != null ? Describe(w, last.Reading) : "";
        bool visual = sample.Reading.Kind == "area";
        var cellAfter = w.Rule.HasCellTarget ? TargetCellText(w, sample.Reading) : null;
        var cellBefore = last != null && w.Rule.HasCellTarget ? TargetCellText(w, last.Reading) : null;
        var changed = last != null && (visual ? VisualChange(last.Fingerprint, sample.Fingerprint, w.Rule.Sensitivity) : newText != oldText || cellBefore != cellAfter);
        decimal? metricValue = sample.Reading.Kind == "value"
            ? Number(sample.Reading.Text)
            : w.Rule.HasCellTarget ? TargetCellNumber(w, sample.Reading) : null;
        var trend = reset ? [] : previous.Trend;
        if (metricValue is decimal n)
            trend = trend.Append(n).TakeLast(40).ToArray();
        else
            trend = [];
        string[] added = changed || reset ? [] : previous.Added;
        string[] removedKeys = [];
        if (last != null && sample.Reading.Kind == "list" &&
            RowIdentityKnown(w, sample.Reading) && RowIdentityKnown(w, last.Reading))
        {
            // A value changing in an existing named row does not create a new row.
            var baseline = last!.Reading;
            var existing = baseline.Rows.Select(row => RowKey(w, baseline, row)).ToHashSet();
            var newKeys = Project(w, sample.Reading).Where(row => !existing.Contains(row.Id)).Select(row => row.Id).ToArray();
            var currentVisible = Project(w, sample.Reading).Select(row => row.Id).ToHashSet();
            removedKeys = Project(w, baseline).Where(row => !currentVisible.Contains(row.Id)).Select(row => row.Id).ToArray();
            if (newKeys.Length > 0 || removedKeys.Length > 0)
            {
                // Two rows can look identical after hiding their identifying column.
                if (!changed)
                {
                    oldText = DescribeWithKey(w, baseline);
                    newText = DescribeWithKey(w, sample.Reading);
                    changed = true;
                }
                if (newKeys.Length > 0)
                    added = newKeys;
            }
        }
        var mutedUntil = reset ? null : (previous.MutedUntil is { } m && sample.Time < m ? m : (DateTimeOffset?)null);
        var now = new Observation
        {
            Last = sample,
            Attempted = sample.Time,
            Added = added,
            Trend = trend,
            MutedUntil = mutedUntil,
            MissedFrom = previous.MissedFrom,
            MissedUntil = previous.MissedUntil
        };
        var rule = w.Rule;
        var lastAlert = reset ? null : previous.LastAlert;
        var blocked = options.IsQuiet(TimeOnly.FromDateTime(sample.Time.LocalDateTime)) ||
            mutedUntil.HasValue ||
            lastAlert.HasValue && sample.Time - lastAlert.Value < TimeSpan.FromMinutes(rule.CooldownMinutes);
        AlertProgress? pending = null;
        if (last != null && !blocked && rule.Mode != AlertType.None)
        {
            if (previous.Error.Length == 0 && previous.Pending is { } active && active.Rule == rule &&
                StillMatches(active, w, sample.Reading, newText, cellAfter, changed, isAnomaly))
                pending = active with
                {
                    Hits = active.Hits + 1,
                    NewKeys = rule.Mode switch
                    {
                        AlertType.NewRow => Project(w, sample.Reading).Select(r => r.Id).Intersect(active.NewKeys).ToArray(),
                        AlertType.RowRemoved => active.NewKeys.Except(Project(w, sample.Reading).Select(r => r.Id)).ToArray(),
                        _ => []
                    }
                };
            else if (changed && Matches(rule, oldText, newText, added.Length > 0, removedKeys.Length > 0, cellBefore, cellAfter, isAnomaly))
                pending = new(rule, 1, sample.Time, rule.Mode switch
                {
                    AlertType.NewRow => added,
                    AlertType.RowRemoved => removedKeys,
                    _ => []
                });
        }
        var notify = pending != null && pending.Hits >= rule.Consecutive;
        now = now with { Pending = notify ? null : pending, LastAlert = notify ? sample.Time : lastAlert };
        if (!changed)
            return new(now, null, notify, notify ? pending!.Since : null, metricValue);
        var change = new History(w.Id, sample.Time, oldText, newText, visual ? last!.Preview : null, visual ? sample.Preview : null, notify)
        {
            Summary = Difference(w, last!.Reading, sample.Reading),
            AlertedAt = notify ? sample.Time : null
        };
        return new(now, change, notify, null, metricValue);
    }

    static bool StillMatchesClause(AlertType mode, string term, AlertProgress active, Widget w, Reading reading, string evalText, bool changed, bool isAnomaly = false) => mode switch
    {
        AlertType.Change or AlertType.Increase or AlertType.Decrease or AlertType.DeltaAtLeast or AlertType.PercentChange => !changed,
        AlertType.Anomaly => isAnomaly,
        AlertType.NewRow => Project(w, reading).Any(row => active.NewKeys.Contains(row.Id)),
        AlertType.RowRemoved => active.NewKeys.Any(key => Project(w, reading).All(row => row.Id != key)),
        AlertType.Appears => evalText.Contains(term, StringComparison.OrdinalIgnoreCase),
        AlertType.Disappears => !evalText.Contains(term, StringComparison.OrdinalIgnoreCase),
        AlertType.AtLeast => Number(evalText) >= Number(term),
        AlertType.AtMost => Number(evalText) <= Number(term),
        _ => false
    };

    static bool StillMatches(AlertProgress active, Widget w, Reading reading, string text, string? cellText, bool changed, bool isAnomaly = false)
    {
        if (w.Rule.HasCellTarget && cellText == null)
            return false;
        var evalText = w.Rule.HasCellTarget ? cellText! : text;
        var primary = StillMatchesClause(w.Rule.Mode, w.Rule.Term, active, w, reading, evalText, changed, isAnomaly);
        if (w.Rule.Combinator == AlertCombinator.None || w.Rule.Secondary is not { Mode: not AlertType.None } sec)
            return primary;
        var secondary = StillMatchesClause(sec.Mode, sec.Term, active, w, reading, evalText, changed, isAnomaly);
        return w.Rule.Combinator == AlertCombinator.And ? primary && secondary : primary || secondary;
    }
    static string Difference(Widget w, Reading before, Reading after)
    {
        if (after.Kind == "list" && RowIdentityKnown(w, before) && RowIdentityKnown(w, after))
        {
            var old = Project(w, before).ToDictionary(x => x.Id, x => x.Cells);
            var current = Project(w, after).ToDictionary(x => x.Id, x => x.Cells);
            var added = current.Keys.Except(old.Keys).Count();
            var removed = old.Keys.Except(current.Keys).Count();
            var edited = current.Count(pair => old.TryGetValue(pair.Key, out var cells) && !cells.SequenceEqual(pair.Value));
            return added + removed + edited == 0 ? "순서 변경" : $"표시 범위  ·  추가 {added}  ·  삭제 {removed}  ·  수정 {edited}";
        }
        if (after.Kind == "value" && Number(before.Text) is decimal a && Number(after.Text) is decimal b)
        {
            try
            { return "증감  " + (b - a).ToString("+#,0.############################;-#,0.############################;0", CultureInfo.InvariantCulture); }
            catch (OverflowException) { return b > a ? "증가" : "감소"; }
        }
        return "";
    }
    static string DescribeWithKey(Widget w, Reading r) => string.Join('\n', Project(w, r).Select(row =>
        row.Id + "  ·  " + string.Join("  ·  ", row.Cells)));

    public static bool[] Highlights(Widget w, Observation current) => current.Last == null ? [] :
        Project(w, current.Last.Reading).Select(row => current.Added.Contains(row.Id)).ToArray();
}

public static class Schedule
{
    public static Observation AfterInterruption(Widget w, Observation obs, DateTimeOffset now, TimeZoneInfo? tz = null) =>
        AfterInterruption(w, obs, now, 1, false, tz);
    public static Observation AfterInterruption(Widget w, Observation obs, DateTimeOffset now, int intervalMultiplier, bool batteryPaused = false, TimeZoneInfo? tz = null)
    {
        if (batteryPaused || obs.Attempted == null || Next(w, obs, intervalMultiplier, now, tz) is not { } due || due >= now)
            return obs;
        return obs with
        {
            Pending = null,
            MissedFrom = due,
            MissedUntil = now
        };
    }
    public static DateTimeOffset? Next(Widget w, Observation obs) => Next(w, obs, 1, null, null);
    public static DateTimeOffset? Next(Widget w, Observation obs, int intervalMultiplier, DateTimeOffset? now = null, TimeZoneInfo? tz = null)
    {
        if (w.Paused || w.DirectOnly || w.Source is SourceKind.Formula or SourceKind.Push)
            return null;
        var scale = Math.Clamp(intervalMultiplier, 1, 4);
        var minutes = Math.Min(1440, w.Interval * scale * (1 << Math.Clamp(obs.NetworkFailures, 0, 3)));
        var due = obs.Attempted is { } attempted ? attempted.AddMinutes(minutes) : DateTimeOffset.MinValue;
        if (w.ActiveHours is { Enabled: true } active)
        {
            var anchor = due == DateTimeOffset.MinValue ? (now ?? DateTimeOffset.UtcNow) : due;
            return active.NextStart(anchor, tz);
        }
        return due;
    }
    public static IEnumerable<IGrouping<(string Url, int Width, int Height), Widget>> Batches(IEnumerable<Widget> due) =>
        due.GroupBy(w => (w.Url, w.Target.Viewport[0], w.Target.Viewport[1]));
}
