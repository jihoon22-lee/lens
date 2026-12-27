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

    public static int ColumnIndex(Widget w,Reading r,int original) =>
        original<w.Target.Headers.Length && r.Headers.Length>0
            ? Array.IndexOf(r.Headers,w.Target.Headers[original]) : original;
    public static string RowKey(Widget w,Reading r,string[] row) =>
        row.ElementAtOrDefault(ColumnIndex(w,r,0))??"";
    public static int[] Columns(Widget w, Reading r) => w.Columns.Length!=0?w.Columns:
        Enumerable.Range(0,w.Target.Headers.Length>0?w.Target.Headers.Length:
        Math.Max(r.Headers.Length,r.Rows.Length==0?1:r.Rows.Max(x=>x.Length))).ToArray();

    static IEnumerable<(string Id,string[] Cells)> Project(Widget w,Reading r)
    {
        var columns=Columns(w,r).Select(i=>ColumnIndex(w,r,i)).ToArray();
        return r.Rows.Select(row=>(Id:RowKey(w,r,row),Cells:row))
            .Where(row=>w.RowKeys.Length==0||w.RowKeys.Contains(row.Id)).Take(w.Limit)
            .Select(row=>(row.Id,columns.Select(i=>row.Cells.ElementAtOrDefault(i)??"").ToArray()));
    }

    public static string[][] Rows(Widget w,Reading r)=>Project(w,r).Select(row=>row.Cells).ToArray();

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
        string[] added=changed || reset ? [] : previous.Added;
        if (changed && sample.Reading.Kind=="list")
        {
            // A value changing in an existing named row does not create a new row.
            var baseline=last!.Reading;
            var existing=baseline.Rows.Select(row=>RowKey(w,baseline,row)).ToHashSet();
            added=Project(w,sample.Reading).Where(row=>!existing.Contains(row.Id)).Select(row=>Key(row.Cells)).ToArray();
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
