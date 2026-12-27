using System.Globalization;
using System.Text.RegularExpressions;

namespace Lens.Core;

public static partial class Comparison
{
    // Parse one value. Don't invent a number for dates, compound readings or pixels.
    [GeneratedRegex(@"^[^\d.,+\-]*([+\-]?(?:\d{1,3}(?:,\d{3})+|\d+)(?:\.\d+)?)[^\d.,+\-]*$",RegexOptions.CultureInvariant)]
    private static partial Regex Numeric();
    public static decimal? Number(string text) =>
        Numeric().Match(text.Trim().Replace('−','-')) is {Success:true} m &&
        decimal.TryParse(m.Groups[1].Value,NumberStyles.Number,CultureInfo.InvariantCulture,out var n) ? n : null;

    public static string[][] Rows(Widget w,Reading r)
    {
        var result = r.Rows.Take(w.Limit);
        if (w.Columns.Length == 0) return result.ToArray();
        // Selected columns follow their headings when the source changes its column order.
        int Index(int i) => i < w.Target.Headers.Length && r.Headers.Length>0
            ? Array.IndexOf(r.Headers,w.Target.Headers[i]) : i;
        return result.Select(row => w.Columns.Select(i=>row.ElementAtOrDefault(Index(i))??"").ToArray()).ToArray();
    }

    public static string Key(string[] row) => string.Join('\u001f',row);
    public static string Describe(Widget w,Reading r) => r.Kind switch
    {
        "list" => string.Join('\n',Rows(w,r).Select(row=>string.Join("  ·  ",row))),
        "area" => "영역 이미지",
        _ => r.Text
    };
    public static bool VisualChange(byte[] old,byte[] current)
    {
        if (old.Length!=current.Length) return true;
        var different=0;
        for(int i=0;i<old.Length;i++) if(Math.Abs(old[i]-current[i])>=16) different++;
        return different>old.Length/200;
    }
    static bool Matches(Alert rule, string before, string after, bool added) => rule.Mode switch
    {
        AlertType.Change => true,
        AlertType.NewRow => added,
        AlertType.Appears => !before.Contains(rule.Term,StringComparison.OrdinalIgnoreCase) && after.Contains(rule.Term,StringComparison.OrdinalIgnoreCase),
        AlertType.Disappears => before.Contains(rule.Term,StringComparison.OrdinalIgnoreCase) && !after.Contains(rule.Term,StringComparison.OrdinalIgnoreCase),
        AlertType.AtLeast => Number(before)<Number(rule.Term) && Number(after)>=Number(rule.Term),
        AlertType.AtMost => Number(before)>Number(rule.Term) && Number(after)<=Number(rule.Term),
        _ => false
    };
    public static Assessment Observe(Widget w, Observation previous, Snapshot sample,Options options, bool reset=false)
    {
        var last=reset ? null : previous.Last;
        var newText=Describe(w,sample.Reading);
        var oldText=last!=null? Describe(w,last.Reading) : "";
        bool visual=sample.Reading.Kind=="area";
        var changed=last!=null && (visual ? VisualChange(last.Fingerprint,sample.Fingerprint) : newText!=oldText);
        var trend=reset ? [] : previous.Trend;
        if(sample.Reading.Kind=="value" && Number(sample.Reading.Text) is decimal n)
            trend=trend.Append(n).TakeLast(40).ToArray();
        else trend=[];
        string[] added=[];
        if (changed && sample.Reading.Kind=="list")
        {
            // A value changing in an existing named row does not create a new row.
            var existing=last!.Reading.Rows.Select(row=>row.FirstOrDefault()).ToHashSet();
            added=Rows(w,sample.Reading).Where((_,i)=>!existing.Contains(sample.Reading.Rows[i].FirstOrDefault()))
                .Select(Key).ToArray();
        }
        var now=new Observation { Last=sample,Attempted=sample.Time,Added=added, Trend=trend,
            MissedFrom=previous.MissedFrom,MissedUntil=previous.MissedUntil };
        if(!changed) return new(now,null,false);
        bool notify = Matches(w.Rule,oldText,newText,added.Length>0) && !options.IsQuiet(TimeOnly.FromDateTime(sample.Time.LocalDateTime));
        var change=new History(w.Id,sample.Time,oldText,newText,visual?last!.Preview:null,visual?sample.Preview:null,notify);
        return new(now,change,notify);
    }
}

public static class Schedule
{
    public static DateTimeOffset? Next(Widget w, Observation obs) =>
        w.Paused || w.ManualOnly ? null :
            (obs.Attempted ?? DateTimeOffset.MinValue).AddMinutes(w.Interval);
    public static IEnumerable<IGrouping<(string Url,int Width,int Height),Widget>> Batches(IEnumerable<Widget> due) =>
        due.GroupBy(w=>(w.Url,w.Target.Viewport[0],w.Target.Viewport[1]));
}
