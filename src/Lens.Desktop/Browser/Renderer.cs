using System.Diagnostics;

namespace Lens.Desktop.Browser;

internal sealed record Refresh(Guid Id, Snapshot? Sample, string Error);

internal sealed class Renderer(string folder) : IDisposable
{
    CoreWebView2Environment? active;
    Task<CoreWebView2Environment>? creating;
    public async Task<CoreWebView2Environment> EnvironmentAsync()
    {
        if(active!=null)return active;
        if(disposed)throw new ObjectDisposedException(nameof(Renderer));
        var pending=creating??=CreateEnvironment();
        try {return await pending;}
        finally {if(creating==pending)creating=null;}
    }
    async Task<CoreWebView2Environment> CreateEnvironment()
    {
        var environment=await CoreWebView2Environment.CreateAsync(null,folder).WaitAsync(TimeSpan.FromSeconds(25));
        if(disposed)throw new ObjectDisposedException(nameof(Renderer));
        environment.BrowserProcessExited+=BrowserExited;
        active=environment;
        return environment;
    }
    void BrowserExited(object? sender,CoreWebView2BrowserProcessExitedEventArgs e)
    {
        if(e.BrowserProcessExitKind!=CoreWebView2BrowserProcessExitKind.Failed || active==null || active!=sender)return;
        active.BrowserProcessExited-=BrowserExited;
        active=null;
    }
    readonly SemaphoreSlim capacity=new(2,2);
    readonly HashSet<RenderSurface> running=[];
    bool disposed;
    public int PeakSurfaces {get;private set;}
    public int Navigations {get;private set;}

    public async Task<Refresh[]> RefreshPage(IReadOnlyList<Widget> batch)
    {
        if(batch.Count==0)return [];
        var first=batch[0];
        var results=new Dictionary<Guid,Refresh>();
        var waiting=batch.ToDictionary(w=>w.Id);
        await capacity.WaitAsync();
        RenderSurface? surface=null;
        try
        {
            if(disposed)return [];
            surface=new RenderSurface();
            running.Add(surface);
            PeakSurfaces=Math.Max(PeakSurfaces,running.Count);
            await surface.Start(await EnvironmentAsync());
            Navigations++;
            await surface.Navigate(first.Url,first.Target.Viewport[0],first.Target.Viewport[1]);
            await Task.Delay(400);
            var tools=new PageTools(surface.Page);
            await tools.Attach();
            var timer=Stopwatch.StartNew();
            while(!disposed && waiting.Count>0 && timer.Elapsed<TimeSpan.FromSeconds(12))
            {
                if(!Wire.SamePage(first.Url,surface.Page.Source))throw new LensException("페이지 주소가 바뀌었습니다. 원본을 확인하세요.");
                if((await tools.Eval("Array.from(document.querySelectorAll('input[type=password]')).some(x=>x.getClientRects().length>0)")).GetBoolean())
                    throw new LensException("로그인이 필요합니다. 원본에서 확인하세요.");
                foreach(var w in waiting.Values.ToArray())
                {
                    var a=await tools.Locate(w.Target);
                    if(!a.Ready || !Comparison.Compatible(w,a.Reading!)) continue;
                    await Task.Delay(120);
                    var b=await tools.Locate(w.Target);
                    if(!b.Ready || !a.Reading!.SameContent(b.Reading!))continue;
                    var image=await surface.Capture(b.Reading!.Clip);
                    var c=await tools.Locate(w.Target);
                    if(!c.Ready || !Wire.SamePage(first.Url,surface.Page.Source) || !b.Reading.SameContent(c.Reading!))continue;
                    results[w.Id]=new(w.Id,Images.Make(b.Reading,image),"");
                    waiting.Remove(w.Id);
                }
                if(waiting.Count!=0) await Task.Delay(400);
            }
            Fail("같은 영역을 확인할 수 없습니다. 원본을 확인하거나 다시 선택하세요.");
        }
        catch(Exception ex) { Fail(Error(ex)); }
        finally
        {
            if(surface!=null&&running.Remove(surface))surface.Dispose();
            capacity.Release();
        }
        return results.Values.ToArray();
        void Fail(string message)
        {
            foreach(var w in waiting.Values)results[w.Id]=new(w.Id,null,message);
        }
    }

    public static string Error(Exception ex) => ex switch {
        LensException => ex.Message,
        WebView2RuntimeNotFoundException => "Microsoft Edge WebView2 Runtime이 필요합니다.",
        TimeoutException => "갱신 시간이 초과됐습니다. 다시 시도하세요.",
        _ => "페이지를 읽지 못했습니다. 원본을 확인하세요."
    };
    public void Dispose()
    {
        disposed=true;
        if(active!=null)active.BrowserProcessExited-=BrowserExited;
        active=null;
        foreach(var item in running)item.Dispose();
        running.Clear();
    }
}
