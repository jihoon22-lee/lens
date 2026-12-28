using System.Diagnostics;

namespace Lens.Desktop.Browser;

internal sealed record Refresh(Guid Id, Snapshot? Sample, string Error, bool Ambiguous = false, bool Transient = false);

internal sealed class Renderer(string folder) : IDisposable
{
    CoreWebView2Environment? active;
    Task<CoreWebView2Environment>? creating;
    public async Task<CoreWebView2Environment> EnvironmentAsync()
    {
        if (active != null)
            return active;
        if (disposed)
            throw new ObjectDisposedException(nameof(Renderer));
        var pending = creating ??= CreateEnvironment();
        try
        {
            return await pending;
        }
        finally { if (creating == pending) creating = null; }
    }
    async Task<CoreWebView2Environment> CreateEnvironment()
    {
        var environment = await CoreWebView2Environment.CreateAsync(null, folder).WaitAsync(TimeSpan.FromSeconds(25));
        if (disposed)
            throw new ObjectDisposedException(nameof(Renderer));
        environment.BrowserProcessExited += BrowserExited;
        active = environment;
        return environment;
    }
    void BrowserExited(object? sender, CoreWebView2BrowserProcessExitedEventArgs e)
    {
        if (e.BrowserProcessExitKind != CoreWebView2BrowserProcessExitKind.Failed || active == null || active != sender)
            return;
        active.BrowserProcessExited -= BrowserExited;
        active = null;
    }
    readonly SemaphoreSlim capacity = new(2, 2);
    readonly HashSet<RenderSurface> running = [];
    bool disposed;
    public int PeakSurfaces { get; private set; }
    public int Navigations { get; private set; }
    public int Captures { get; private set; }

    public async Task<Refresh[]> RefreshPage(IReadOnlyList<Widget> batch, Func<Guid, bool>? current = null,
        CancellationToken cancellation = default)
    {
        bool Needed(Widget w) => !disposed && !cancellation.IsCancellationRequested && (current?.Invoke(w.Id) ?? true);
        var waiting = batch.Where(w => !w.DirectOnly && Needed(w)).ToDictionary(w => w.Id);
        if (waiting.Count == 0)
            return [];
        var first = waiting.Values.First();
        var results = new List<Refresh>();
        var details = new Dictionary<Guid, string>();
        // One document and viewport per batch. Share only exact targets, never a projected row or rule.
        var groups = waiting.Values.GroupBy(w => JsonSerializer.Serialize(w.Target, Wire.Json))
            .Select(g => g.ToArray()).ToArray();
        void Finish(Widget w, Snapshot? sample, string error = "", bool ambiguous = false, bool transient = false)
        {
            if (waiting.Remove(w.Id) && Needed(w))
                results.Add(new(w.Id, sample, error, ambiguous, transient));
        }
        bool acquired = false;
        RenderSurface? surface = null;
        try
        {
            await capacity.WaitAsync(cancellation);
            acquired = true;
            if (!waiting.Values.Any(Needed))
                return [];
            surface = new RenderSurface();
            running.Add(surface);
            PeakSurfaces = Math.Max(PeakSurfaces, running.Count);
            await surface.Start(await EnvironmentAsync().WaitAsync(cancellation));
            if (!waiting.Values.Any(Needed))
                return [];
            Navigations++;
            await surface.Navigate(first.Url, first.Target.Viewport[0], first.Target.Viewport[1], cancellation);
            await Task.Delay(400, cancellation);
            var tools = new PageTools(surface.Page);
            await tools.Attach();
            var timer = Stopwatch.StartNew();
            while (!disposed && waiting.Count > 0 && timer.Elapsed < TimeSpan.FromSeconds(12))
            {
                if (surface.Failed)
                    throw new LensException("브라우저가 중단됐습니다. 다시 갱신하세요.");
                if (!Wire.SamePage(first.Url, surface.Page.Source))
                    throw new LensException("페이지 주소가 바뀌었습니다. 원본을 확인하세요.");
                if ((await tools.Eval("Array.from(document.querySelectorAll('input[type=password]')).some(x=>x.getClientRects().length>0)")).GetBoolean())
                    throw new LensException("로그인이 필요합니다. 원본에서 확인하세요.");
                foreach (var group in groups)
                {
                    cancellation.ThrowIfCancellationRequested();
                    foreach (var stale in group.Where(w => !Needed(w)))
                        waiting.Remove(stale.Id);
                    var activeGroup = group.Where(w => waiting.ContainsKey(w.Id)).ToArray();
                    if (activeGroup.Length == 0)
                        continue;
                    var target = group[0].Target;
                    bool Ready(PickResult pick)
                    {
                        if (pick.Ready)
                            return true;
                        foreach (var item in activeGroup)
                        {
                            if (pick.Error == "ambiguous")
                                Finish(item, null, "같은 조건의 항목이 여러 개입니다. 영역을 다시 선택하세요.", ambiguous: true);
                            else
                                details[item.Id] = Explain(pick.Error);
                        }
                        return false;
                    }
                    var a = await tools.Locate(target);
                    if (!Ready(a))
                        continue;
                    var eligible = activeGroup.Where(w => Comparison.Compatible(w, a.Reading!)).ToArray();
                    foreach (var w in activeGroup)
                        details[w.Id] = eligible.Contains(w) ? "선택한 내용이 계속 바뀝니다. 범위를 조정해 보세요." : Explain("schema");
                    if (eligible.Length == 0)
                        continue;
                    await Task.Delay(120, cancellation);
                    var b = await tools.Locate(target);
                    if (!eligible.Any(Needed) || !Ready(b) || !a.Reading!.SameContent(b.Reading!))
                        continue;
                    var image = await surface.Capture(b.Reading!.Clip);
                    Captures++;
                    var c = await tools.Locate(target);
                    if (!Ready(c) || !Wire.SamePage(first.Url, surface.Page.Source) || !b.Reading.SameContent(c.Reading!))
                        continue;
                    var sample = await Task.Run(() => Images.Make(b.Reading, image), cancellation);
                    if (surface.Failed)
                        throw new LensException("브라우저가 중단됐습니다. 다시 갱신하세요.");
                    foreach (var w in eligible)
                        Finish(w, sample);
                }
                if (waiting.Count != 0)
                    await Task.Delay(400, cancellation);
            }
            foreach (var w in waiting.Values.ToArray())
                Finish(w, null, details.GetValueOrDefault(w.Id) ?? Explain(null));
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { return []; }
        catch (Exception ex)
        {
            foreach (var w in waiting.Values.ToArray())
                Finish(w, null, surface?.Failed == true ? "브라우저가 중단됐습니다. 다시 갱신하세요." : Error(ex),
                    transient: surface?.Failed != true && ex is NetworkFailure or TimeoutException);
        }
        finally
        {
            try
            {
                if (surface != null && running.Remove(surface))
                    surface.Dispose();
            }
            finally { if (acquired) capacity.Release(); }
        }
        return results.ToArray();
    }

    static string Explain(string? error) => error switch
    {
        "loading" => "내용이 아직 로딩 중입니다. 잠시 후 다시 확인하세요.",
        "schema" => "표의 구조나 열 제목이 달라졌습니다. 원본을 확인하세요.",
        "covered" => "다른 창이나 안내가 영역을 가리고 있습니다. 원본을 확인하세요.",
        "private" => "입력란이나 외부 프레임이 겹칩니다. 다시 선택하세요.",
        "size" => "영역이 너무 큽니다. 범위를 줄여 주세요.",
        _ => "같은 영역을 확인할 수 없습니다. 원본을 확인하거나 다시 선택하세요."
    };

    public static string Error(Exception ex) => ex switch
    {
        LensException or NetworkFailure => ex.Message,
        WebView2RuntimeNotFoundException => "Microsoft Edge WebView2 Runtime이 필요합니다.",
        TimeoutException => "갱신 시간이 초과됐습니다. 다시 시도하세요.",
        _ => "페이지를 읽지 못했습니다. 원본을 확인하세요."
    };
    public void Dispose()
    {
        disposed = true;
        if (active != null)
            active.BrowserProcessExited -= BrowserExited;
        active = null;
        foreach (var item in running)
            item.Dispose();
        running.Clear();
    }
}
