using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace Lens.Desktop.Browser;

internal sealed record Refresh(Guid Id, Snapshot? Sample, string Error, bool Ambiguous = false,
    bool Transient = false, ErrorKind FailureKind = ErrorKind.None, bool NotModified = false,
    HealingCandidate[]? Candidates = null, string DomDigest = "");

internal sealed class Renderer : IDisposable
{
    const int MaxPooledSurfaces = 2;
    const int MaxDurationSamples = 50;
    static readonly TimeSpan IdleSurfaceTtl = TimeSpan.FromSeconds(20);
    readonly string folder;
    readonly DiagnosticLog? diagnostics;
    readonly SemaphoreSlim capacity = new(2, 2);
    readonly HashSet<RenderSurface> running = [];
    readonly Stack<(RenderSurface Surface, DateTimeOffset LastUsed)> idle = new();
    readonly Queue<int> durationsMs = new();
    readonly DispatcherTimer? idleSweep;
    CoreWebView2Environment? active;
    Task<CoreWebView2Environment>? creating;
    bool disposed;

    public Renderer(string folder, DiagnosticLog? diagnostics = null)
    {
        this.folder = folder;
        this.diagnostics = diagnostics;
        if (Dispatcher.FromThread(Thread.CurrentThread) != null)
        {
            idleSweep = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
            idleSweep.Tick += (_, _) => EvictExpired();
            idleSweep.Start();
        }
    }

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
    void ResetEnvironment()
    {
        DisposeIdlePool();
        if (active == null)
            return;
        active.BrowserProcessExited -= BrowserExited;
        active = null;
    }
    void BrowserExited(object? sender, CoreWebView2BrowserProcessExitedEventArgs e)
    {
        if (active == null || active != sender)
            return;
        diagnostics?.Record("browser", e.BrowserProcessExitKind == CoreWebView2BrowserProcessExitKind.Failed ? "browser_failed" : "browser_exited");
        ResetEnvironment();
    }
    void DisposeIdlePool()
    {
        while (idle.Count > 0)
            idle.Pop().Surface.Dispose();
    }
    void EvictExpired()
    {
        if (disposed || idle.Count == 0)
            return;
        var now = DateTimeOffset.UtcNow;
        var kept = new List<(RenderSurface Surface, DateTimeOffset LastUsed)>();
        while (idle.Count > 0)
        {
            var entry = idle.Pop();
            if (entry.Surface.Failed || now - entry.LastUsed >= IdleSurfaceTtl)
                entry.Surface.Dispose();
            else
                kept.Add(entry);
        }
        for (int i = kept.Count - 1; i >= 0; i--)
            idle.Push(kept[i]);
    }
    async Task<RenderSurface> AcquireSurface(CancellationToken cancellation)
    {
        while (idle.Count > 0)
        {
            var pooled = idle.Pop().Surface;
            if (pooled.Ready)
                return pooled;
            pooled.Dispose();
        }
        var surface = new RenderSurface();
        try
        {
            await StartSurface(surface, cancellation);
            SurfaceCreations++;
            return surface;
        }
        catch
        {
            surface.Dispose();
            throw;
        }
    }
    async Task ReleaseSurface(RenderSurface surface, bool reusable)
    {
        if (!reusable || disposed || surface.Failed || active == null || idle.Count >= MaxPooledSurfaces)
        {
            surface.Dispose();
            return;
        }
        await surface.ResetAsync();
        if (disposed || surface.Failed || active == null || idle.Count >= MaxPooledSurfaces)
        {
            surface.Dispose();
            return;
        }
        idle.Push((surface, DateTimeOffset.UtcNow));
    }
    async Task StartSurface(RenderSurface surface, CancellationToken cancellation)
    {
        try
        {
            await surface.Start(await EnvironmentAsync().WaitAsync(cancellation));
        }
        catch (COMException)
        {
            diagnostics?.Record("browser", "controller_retry");
            ResetEnvironment();
            await surface.Start(await EnvironmentAsync().WaitAsync(cancellation));
        }
    }
    public int PeakSurfaces { get; private set; }
    public int SurfaceCreations { get; private set; }
    public int Navigations { get; private set; }
    public int Captures { get; private set; }
    public int CdpCalls { get; private set; }
    public int[] RefreshDurationsMs() => durationsMs.ToArray();
    void RecordDuration(long elapsedMs)
    {
        durationsMs.Enqueue((int)Math.Clamp(elapsedMs, 0, 600_000));
        while (durationsMs.Count > MaxDurationSamples)
            durationsMs.Dequeue();
    }

    static bool SameLogicalContent(Reading a, Reading b) =>
        a.Kind == b.Kind && a.Text == b.Text && a.Headers.SequenceEqual(b.Headers) &&
        a.Rows.Length == b.Rows.Length &&
        a.Rows.Zip(b.Rows).All(pair => pair.First.SequenceEqual(pair.Second));

    public async Task<Refresh[]> RefreshPage(IReadOnlyList<Widget> batch, Func<Guid, bool>? current = null,
        CancellationToken cancellation = default, Func<Guid, Snapshot?>? previousSnapshot = null,
        Func<Guid, bool>? wantHealingCandidates = null)
    {
        bool Needed(Widget w) => !disposed && !cancellation.IsCancellationRequested && (current?.Invoke(w.Id) ?? true);
        var waiting = batch.Where(w => !w.DirectOnly && Needed(w)).ToDictionary(w => w.Id);
        if (waiting.Count == 0)
            return [];
        var first = waiting.Values.First();
        var results = new List<Refresh>();
        var details = new Dictionary<Guid, (string Error, ErrorKind Kind)>();
        // One document and viewport per batch. Share only exact targets, never a projected row or rule.
        var groups = waiting.Values.GroupBy(w => JsonSerializer.Serialize(w.Target, Wire.Json))
            .Select(g => g.ToArray()).ToArray();
        void Finish(Widget w, Snapshot? sample, string error = "", bool ambiguous = false,
            bool transient = false, ErrorKind kind = ErrorKind.None,
            HealingCandidate[]? candidates = null, string domDigest = "")
        {
            if (waiting.Remove(w.Id) && Needed(w))
                results.Add(new(w.Id, sample, error, ambiguous, transient, kind, false, candidates, domDigest));
        }
        bool acquired = false;
        bool reusable = false;
        RenderSurface? surface = null;
        PageTools? tools = null;
        var totalClock = Stopwatch.StartNew();
        try
        {
            await capacity.WaitAsync(cancellation);
            acquired = true;
            if (!waiting.Values.Any(Needed))
                return [];
            surface = await AcquireSurface(cancellation);
            running.Add(surface);
            PeakSurfaces = Math.Max(PeakSurfaces, running.Count);
            if (!waiting.Values.Any(Needed))
            {
                reusable = true;
                return [];
            }
            Navigations++;
            await surface.Navigate(first.Url, first.Target.Viewport[0], first.Target.Viewport[1], cancellation);
            tools = new PageTools(surface.Page);
            await tools.Attach(surface.ScriptPreloaded);
            var timer = Stopwatch.StartNew();
            int attempt = 0;
            while (!disposed && waiting.Count > 0 && timer.Elapsed < TimeSpan.FromSeconds(12))
            {
                if (surface.Failed)
                    throw new LensException("브라우저가 중단됐습니다. 다시 갱신하세요.");
                if (!Wire.SamePage(first.Url, surface.Page.Source))
                {
                    if (RenderSurface.LooksLikeAuthUrl(first.Url, surface.Page.Source))
                        throw new AuthRequiredException("로그인이 필요합니다. 원본에서 로그인한 뒤 다시 확인하세요.");
                    throw new LensException("페이지 주소가 바뀌었습니다. 원본을 확인하세요.");
                }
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
                        if (pick.Error == "auth")
                            throw new AuthRequiredException("로그인이 필요합니다. 원본에서 확인하세요.");
                        foreach (var item in activeGroup)
                        {
                            if (pick.Error == "ambiguous")
                                Finish(item, null, "같은 조건의 항목이 여러 개입니다. 영역을 다시 선택하세요.",
                                    ambiguous: true, kind: ErrorKind.TargetAmbiguous);
                            else
                                details[item.Id] = (Explain(pick.Error), pick.Error == "schema" ? ErrorKind.SchemaChanged : ErrorKind.TargetMissing);
                        }
                        return false;
                    }
                    var a = await tools.Locate(target, checkAuth: true);
                    if (tools.FallbackInjected)
                        surface.DisablePreload();
                    if (!Ready(a))
                        continue;
                    var eligible = activeGroup.Where(w => Comparison.Compatible(w, a.Reading!)).ToArray();
                    foreach (var w in activeGroup)
                        details[w.Id] = eligible.Contains(w)
                            ? ("선택한 내용이 계속 바뀝니다. 범위를 조정해 보세요.", ErrorKind.TargetMissing)
                            : (Explain("schema"), ErrorKind.SchemaChanged);
                    if (eligible.Length == 0)
                        continue;
                    await Task.Delay(120, cancellation);
                    var b = await tools.Locate(target, checkAuth: true);
                    if (!eligible.Any(Needed) || !Ready(b) || !a.Reading!.SameContent(b.Reading!))
                        continue;
                    // For unchanged compact value/list widgets that already have a captured image,
                    // reuse the previous PNG/preview bytes to avoid redundant GPU capture & encoding.
                    if (previousSnapshot != null && target.Kind != "area" && eligible.All(w => w.Compact))
                    {
                        var reusablePairs = eligible
                            .Select(w => (Widget: w, Prev: previousSnapshot(w.Id)))
                            .ToArray();
                        if (reusablePairs.All(p => p.Prev is { HasImage: true } prev && SameLogicalContent(prev.Reading, b.Reading!)))
                        {
                            if (surface.Failed)
                                throw new LensException("브라우저가 중단됐습니다. 다시 갱신하세요.");
                            var now = DateTimeOffset.UtcNow;
                            foreach (var (w, prev) in reusablePairs)
                                Finish(w, prev! with { Reading = b.Reading!, Time = now });
                            continue;
                        }
                    }
                    var image = await surface.Capture(b.Reading!.Clip);
                    Captures++;
                    var c = await tools.Locate(target, checkAuth: true);
                    if (!Ready(c) || !Wire.SamePage(first.Url, surface.Page.Source) || !b.Reading.SameContent(c.Reading!))
                        continue;
                    var sample = await Task.Run(() => Images.Make(b.Reading, image), cancellation);
                    if (surface.Failed)
                        throw new LensException("브라우저가 중단됐습니다. 다시 갱신하세요.");
                    foreach (var w in eligible)
                        Finish(w, sample);
                }
                if (waiting.Count != 0)
                {
                    var delay = attempt == 0 ? 150 : attempt == 1 ? 250 : 400;
                    attempt++;
                    await Task.Delay(delay, cancellation);
                }
            }
            foreach (var w in waiting.Values.ToArray())
            {
                var detail = details.TryGetValue(w.Id, out var info) ? info : (Explain(null), ErrorKind.TargetMissing);
                diagnostics?.Record("refresh", detail.Item2.ToString());
                HealingCandidate[]? candidates = null;
                string domDigest = "";
                if (!surface.Failed && detail.Item2 is ErrorKind.TargetMissing or ErrorKind.SchemaChanged &&
                    wantHealingCandidates?.Invoke(w.Id) == true && tools != null)
                {
                    (candidates, domDigest) = await tools.ExtractCandidates(w.Target, 12);
                }
                Finish(w, null, detail.Item1, kind: detail.Item2, candidates: candidates, domDigest: domDigest);
            }
            reusable = !surface.Failed;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { return []; }
        catch (Exception ex)
        {
            var failed = surface?.Failed == true;
            var transient = !failed && ex is NetworkFailure or TimeoutException;
            var kind = failed ? ErrorKind.BrowserFailed :
                ex is AuthRequiredException ? ErrorKind.AuthRequired :
                transient ? ErrorKind.Network : ErrorKind.TargetMissing;
            diagnostics?.Record("refresh", kind.ToString());
            foreach (var w in waiting.Values.ToArray())
                Finish(w, null, failed ? "브라우저가 중단됐습니다. 다시 갱신하세요." : Error(ex),
                    transient: transient, kind: kind);
        }
        finally
        {
            if (tools != null)
            {
                CdpCalls += tools.CdpCalls;
                RecordDuration(totalClock.ElapsedMilliseconds);
            }
            try
            {
                if (surface != null && running.Remove(surface))
                    await ReleaseSurface(surface, reusable);
            }
            finally { if (acquired) capacity.Release(); }
        }
        return results.ToArray();
    }

    public async Task<Refresh> RefreshWebMcp(Widget widget, CancellationToken cancellation = default)
    {
        if (disposed || widget.WebMcp == null)
            return new(widget.Id, null, "WebMCP 설정이 없습니다.", FailureKind: ErrorKind.SchemaChanged);
        bool acquired = false;
        bool reusable = false;
        RenderSurface? surface = null;
        var clock = Stopwatch.StartNew();
        try
        {
            await capacity.WaitAsync(cancellation);
            acquired = true;
            surface = await AcquireSurface(cancellation);
            running.Add(surface);
            PeakSurfaces = Math.Max(PeakSurfaces, running.Count);
            Navigations++;
            await surface.Navigate(widget.Url, 1200, 800, cancellation);
            var result = await WebMcpBridge.InvokeReadOnlyAsync(surface.Page, widget.WebMcp, widget.Limit);
            reusable = !surface.Failed;
            if (result.Reading == null || !result.Reading.Valid())
            {
                diagnostics?.Record("webmcp", result.Kind.ToString());
                return new(widget.Id, null, result.Error, FailureKind: result.Kind);
            }
            if (!Comparison.Compatible(widget, result.Reading))
                return new(widget.Id, null, "WebMCP 응답 구조가 변경되었습니다.", FailureKind: ErrorKind.SchemaChanged);
            return new(widget.Id, new Snapshot(result.Reading, [], [], [], DateTimeOffset.UtcNow), "");
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            return new(widget.Id, null, "", FailureKind: ErrorKind.None);
        }
        catch (Exception ex)
        {
            var failed = surface?.Failed == true;
            var kind = failed ? ErrorKind.BrowserFailed : ex is AuthRequiredException ? ErrorKind.AuthRequired : ErrorKind.Network;
            diagnostics?.Record("webmcp", kind.ToString());
            return new(widget.Id, null, Error(ex), Transient: kind == ErrorKind.Network, FailureKind: kind);
        }
        finally
        {
            RecordDuration(clock.ElapsedMilliseconds);
            try
            {
                if (surface != null && running.Remove(surface))
                    await ReleaseSurface(surface, reusable);
            }
            finally { if (acquired) capacity.Release(); }
        }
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
        LensException or NetworkFailure or AuthRequiredException => ex.Message,
        WebView2RuntimeNotFoundException => "Microsoft Edge WebView2 Runtime이 필요합니다.",
        TimeoutException => "갱신 시간이 초과됐습니다. 다시 시도하세요.",
        _ => "페이지를 읽지 못했습니다. 원본을 확인하세요."
    };
    public void Dispose()
    {
        disposed = true;
        idleSweep?.Stop();
        DisposeIdlePool();
        if (active != null)
            active.BrowserProcessExited -= BrowserExited;
        active = null;
        foreach (var item in running)
            item.Dispose();
        running.Clear();
    }
}
