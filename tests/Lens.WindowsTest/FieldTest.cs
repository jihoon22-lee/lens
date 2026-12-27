using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Lens.Core;
using Lens.Desktop;
using Lens.Desktop.Browser;
using Microsoft.Web.WebView2.Core;

internal static class FieldTest
{
    static string Base=>AppContext.BaseDirectory;
    static string Profile=>Path.Combine(Base,"field-profile");
    public static async Task ProfileCheck(bool set)
    {
        using var page=new RenderSurface();
        await page.Start(await CoreWebView2Environment.CreateAsync(null,Profile));
        await page.Navigate(Wire.Demo,1200,800);
        if(set) await page.Page.ExecuteScriptAsync("localStorage.setItem('lens-fixture','saved')");
        if(await page.Page.ExecuteScriptAsync("localStorage.getItem('lens-fixture')")!="\"saved\"")
            throw new Exception("profile not restored");
        Console.WriteLine(set?"Isolated origin saved":"Isolated origin reused across processes");
    }

    public static async Task Sites()
    {
        int passed=0;
        string[] urls=["https://www.python.org/downloads/", "https://www.iana.org/help/example-domains"];
        foreach(string url in urls)
        {
            try
            {
                using var pool=new Renderer(Profile);
                Widget widget;
                using(var surf=new RenderSurface())
                {
                    await surf.Start(await pool.EnvironmentAsync());
                    await surf.Navigate(url,1200,800);
                    await Task.Delay(500);
                    var control=new PageTools(surf.Page);
                    await control.Attach();
                    Console.WriteLine(new Uri(url).Host+" "+await control.Eval("""
                        ({title:document.title.slice(0,80), headings:[...document.querySelectorAll('h1')].map(h=>[h.clientWidth,h.clientHeight]),
                        status:performance.getEntriesByType('navigation')[0]?.responseStatus})
                        """));
                    if(!(await control.Eval("[...document.querySelectorAll('h1')].some(h=>h.clientHeight>0)")).GetBoolean())
                        throw new Exception("page has no visible heading");
                    await control.Eval("LensPick.begin()");
                    await control.Eval("""
                    (()=>{
                      const heading=[...document.querySelectorAll('h1')].find(h=>h.clientHeight>0);
                      heading.scrollIntoView({block:'center',behavior:'instant'});
                      const r=heading.getBoundingClientRect();
                      for (const type of ['pointerdown','pointerup'])
                        document.dispatchEvent(new PointerEvent(type,{clientX:r.left+4,clientY:r.top+4}));
                      document.dispatchEvent(new KeyboardEvent('keydown',{key:'Enter'}));
                      return true;
                    })()
                    """);
                    await Task.Delay(700);
                    var selection=await control.Take();
                    if(selection?.Ready!=true)throw new Exception("selection missing");
                    Console.WriteLine($"Target {selection.Anchor!.Tag} of kind {selection.Anchor.Kind}, matched before closing: {(await control.Locate(selection.Anchor)).Ready}");
                    widget=new Widget{Name="heading",Url=url,Target=selection.Anchor!};
                }
                await Task.Delay(1500);
                var shot=(await pool.RefreshPage([widget])).Single();
                if(shot.Sample==null)throw new Exception(shot.Error);
                Console.WriteLine($"{new Uri(url).Host} reopened and rendered {shot.Sample.Reading.Kind}");
                passed++;
            }
            catch(Exception e){Console.Error.WriteLine($"{new Uri(url).Host}: {e.Message}");}
        }
        if(passed!=urls.Length)throw new Exception($"Only {passed} sites were confirmed");
    }

    public static async Task Soak(int minutes)
    {
        if(minutes<1||minutes>720)throw new ArgumentOutOfRangeException(nameof(minutes));
        string root=Directory.CreateDirectory(Path.Combine(Base,"run-"+Guid.NewGuid().ToString("N"))).FullName;
        using var workspace=new Workspace(root);
        var items=Enumerable.Range(0,10).Select(i=>new Widget{
            Name="sample "+i,Url=Wire.Demo+"?page="+i%3,Interval=1,
            Target=(i%3) switch{
                0=>new Anchor{Tag="span",Attrs=new(){["id"]="free"}},
                1=>new Anchor{Tag="table",Kind="list",Attrs=new(){["id"]="meeting"}},
                _=>new Anchor{Tag="svg",Kind="area",Attrs=new(){["id"]="graph"}}
            }
        }).ToArray();
        foreach(var w in items)workspace.AddOrEdit(w);
        var clock=Stopwatch.StartNew();
        var beginning=DateTimeOffset.UtcNow;
        workspace.Start();
        int failed=0;
        int[] observed=new int[items.Length];
        DateTimeOffset?[] latest=new DateTimeOffset?[items.Length];
        do
        {
            await Task.Delay(2000);
            for(int i=0;i<items.Length;i++)
            {
                var current=workspace.Last(items[i].Id);
                if(latest[i]!=current.Attempted)
                {
                    if(current.Error.Length>0)failed++;
                    else observed[i]++;
                    latest[i]=current.Attempted;
                }
            }
            if(!workspace.Widgets.Any(w=>workspace.IsBusy(w.Id)))
            {
                var record=new{elapsed=(int)clock.Elapsed.TotalSeconds,failed,observed,workspace.Renderer.Navigations,
                    workspace.Renderer.PeakSurfaces,rss=Process.GetCurrentProcess().WorkingSet64,managed=GC.GetTotalMemory(false),
                    baseline=beginning,updated=DateTimeOffset.UtcNow};
                File.AppendAllText(Path.Combine(Base,"samples.jsonl"),JsonSerializer.Serialize(record)+"\n");
            }
        }while(clock.Elapsed.TotalMinutes<minutes);
        Console.WriteLine($"Elapsed={clock.Elapsed.TotalSeconds:F1} successful={observed.Sum()} failures={failed} min per widget={observed.Min()} peak surfaces={workspace.Renderer.PeakSurfaces}");
        if(failed>0 || observed.Min()<Math.Max(1,minutes*2/3) || workspace.Renderer.PeakSurfaces>2)
            throw new Exception("Unexpected refresh errors or gaps");
    }
}
