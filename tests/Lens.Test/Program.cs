using System.Text.Json;
using System.Xml.Linq;
using Lens.Core;

var now=new DateTimeOffset(2026,12,20,12,0,0,TimeSpan.Zero);
var w=new Widget { Name="예매",Url="https://example.test/tickets",Target=new Anchor{Tag="span"} };
var first=Value("₩1,250");
var start=new Observation { Last=first,Attempted=now };
var cases=new XElement("testsuite",new XAttribute("name","Lens.Core"));
var failures=0;
void Run(string name, Action test)
{
    var row=new XElement("testcase",new XAttribute("name",name));
    try { test(); }
    catch (Exception ex)
    {
        failures++;
        Console.Error.WriteLine(name+": "+ex);
        row.Add(new XElement("failure",ex.ToString()));
    }
    cases.Add(row);
}
void Check(bool b){if(!b) throw new InvalidOperationException("Expected true");}
Snapshot Value(string text,string kind="value",string[][]? rows=null,byte p=1) =>
    new(new Reading{Text=text,Kind=kind,Rows=rows??[],Clip=new(0,0,130,55)},[p],[p,p,p],[p],now);
Assessment Test(AlertType type,string term,string before,string after,Options? settings=null)=>
    Comparison.Observe(w with{Rule=new(type,term)},new Observation{Last=Value(before)},Value(after),settings??new());
Run("parse a single value",()=>{
    Check(Comparison.Number("₩12,300")==12300);
    Check(Comparison.Number("-2.5%")==-2.5m);
    Check(Comparison.Number("12 / 14")==null);
    Check(Comparison.Number("2026-12-20")==null);
    Check(Comparison.Number("3,45")==null);
});
Run("establish and reset baseline without notification",()=>{
    var change=w with{Rule=new(AlertType.Change)};
    Check(!Comparison.Observe(change,new(),first,new()).Notify);
    Check(!Comparison.Observe(change,start,Value("1000"),new(),true).Notify);
});
Run("persist comparison after failure and suppress repeated and unchanged alerts",()=>{
    var act=w with{Rule=new(AlertType.AtMost,"1000")};
    var a=Comparison.Observe(act,start with{Error="timeout"},Value("1,000원"),new());
    Check(a.Notify && a.Change?.Before=="₩1,250" && a.Observation.Error=="");
    var b=Comparison.Observe(act,a.Observation,Value("1,000원"),new());
    Check(!b.Notify && b.Change==null);
    var c=Comparison.Observe(act,b.Observation,Value("900원"),new());
    Check(!c.Notify && c.Change!=null);
});
Run("phrase appears and disappears",()=>{
    Check(Test(AlertType.Appears,"open","Closed","OPEN!").Notify);
    Check(!Test(AlertType.Appears,"open","Open","OPEN!").Notify);
    Check(Test(AlertType.Disappears,"매진","매진","예약 가능").Notify);
    Check(Test(AlertType.AtLeast,"2","1","2").Notify);
    Check(!Test(AlertType.AtLeast,"2","n/a","2").Notify);
});
Run("overnight quiet hours, boundary and no replay",()=>{
    var opt=new Options{Quiet=true};
    Check(opt.IsQuiet(new TimeOnly(22,0))&&opt.IsQuiet(new(3,0))&&!opt.IsQuiet(new(8,0)));
    var result=Test(AlertType.Change,"","한글","Hello",opt with{QuietFrom=new(2,0),QuietUntil=new(2,0)});
    Check(!result.Notify && result.Change!=null);
    Check(!Test(AlertType.Change,"","Hello","Hello").Notify);
});
Run("new rows are not existing rows changing their values",()=>{
    var table=w with{Rule=new(AlertType.NewRow),Limit=1};
    string[][] rows=[["a","7"],["b","2"]];
    var old=new Observation{Last=Value("","list",rows)};
    Check(!Comparison.Observe(table,old,Value("","list",[["b","3"]]),new()).Notify);
    Check(Comparison.Observe(table,old,Value("","list",[["c","2"]]),new()).Notify);
});
Run("selected columns follow headings",()=>{
    var table=w with{Columns=[1],Target=w.Target with{Headers=["location","count"]}};
    var output=Comparison.Rows(table,new Reading{Headers=["count","location"],Rows=[["9","Seoul"]]});
    Check(output[0][0]=="9");
});
Run("selected rows keep their identity as the first column moves",()=>{
    var table=w with {RowKeys=["C"],Rule=new(AlertType.NewRow),Target=w.Target with{Headers=["name","qty"]}};
    var current=Value("","list") with {Reading= new Reading{Kind="list",Headers=["qty","name"],Rows=[["5","A"],["6","C"]]}};
    Check(Comparison.Rows(table,current.Reading).Single().SequenceEqual(new[]{"C","6"}));
    var previous=new Observation {Last=Value("","list",[["A","2"]])};
    Check(Comparison.Observe(table,previous,current,new()).Notify);
});
Run("visual changes never invent numbers",()=>{
    var a=Comparison.Observe(w,new(){Last=Value("","area")},Value("","area",p:6),new());
    Check(a.Change==null && a.Observation.Trend.Length==0);
    var b=Comparison.Observe(w,a.Observation,Value("","area",p:180),new());
    Check(b.Change!.BeforePreview![0]==6&&b.Change.AfterPreview![0]==180);
});
Run("group compatible viewports only, skip manual and paused",()=>{
    Check(Schedule.Next(w,start)==now.AddMinutes(5));
    Check(Schedule.Next(w with{Paused=true},start)==null);
    Check(Schedule.Next(w with{ManualOnly=true},start)==null);
    Check(Schedule.Batches([w,w with{Id=Guid.NewGuid()},w with{Target=w.Target with{Viewport=[800,600]}}]).Count()==2);
});
Run("reject non-web sources, userinfo, oversized clips",()=>{
    foreach(var u in new[]{"file:///a","javascript:alert(0)","https://me@example.test","data:,a",""})Check(!Wire.IsWeb(u));
    Check(!new Clip(-1,0,11,12).Safe());
    Check(!new Clip(0,0,4000,4000).Safe());
    Check(!Wire.SameSite("https://example.test/page","https://example.test.evil.test/page"));
});
Run("SQLite restart, bounded history, merge and rollback on invalid backup",()=>{
    var folder=Directory.CreateTempSubdirectory("lens-test-");
    try{
        var path=Path.Combine(folder.FullName,"app.db");
        byte[] saved;
        using(var store=new Store(path,new TestOnly()))
        {
            for(int j=0;j<57;j++)store.Save(w,start,new History(w.Id,now,"old",j.ToString(),null,null,false));
            saved=store.Export();
            Check(!System.Text.Encoding.UTF8.GetString(saved).Contains("1,250"));
        }
        using var db=new Store(path,new TestOnly());
        Check(db.Last(w.Id).Last?.Reading.Text=="₩1,250");
        Check(db.History().Count==50 && db.History()[0].After=="56");
        var second=w with{Id=Guid.NewGuid(),Name="둘"};
        db.Save(second);
        var backup=db.PreviewBackup(saved);
        db.Restore(backup);
        Check(db.Widgets().Count()==2&&db.History(w.Id).Count==50);
        try{db.Restore(backup with{Widgets=[w with{Name="changed"},second with{Interval=0}]});Check(false);}
        catch(InvalidDataException){}
        Check(db.Widgets().First().Name==w.Name);
        db.Delete(w.Id);
        Check(db.History().Count==0&&db.Widgets().Single().Id==second.Id);
    }
    finally{folder.Delete(true);}
});
Run("cross-language camel case contract",()=>{
    var anchor=JsonSerializer.Deserialize<Anchor>("""{"tag":"span","kind":"value","v":1,"rowKey":"7","column":"qty","viewport":[1024,768]}""",Wire.Json);
    Check(anchor!.Valid() && anchor.RowKey=="7");
});
cases.Add(new XAttribute("tests",cases.Elements().Count()),new XAttribute("failures",failures));
if(args.Length==1)cases.Save(args[0]);
Console.WriteLine($"{cases.Elements().Count()} scenarios, {failures} failures");
return failures;

sealed class TestOnly:IProtection
{
    public byte[] Seal(byte[] b) => b;
    public byte[] Open(byte[] b) => b;
}
