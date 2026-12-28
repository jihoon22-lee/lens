using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Drawing;
using Microsoft.Web.WebView2.Core;
using Lens.Desktop.Browser;
using Lens.Core;

internal static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Startup += async (_, _) =>
        {
            try
            {
                switch (args)
                {
                    case ["--profile-write"]:
                        await FieldTest.ProfileCheck(true);
                        break;
                    case ["--profile-read"]:
                        await FieldTest.ProfileCheck(false);
                        break;
                    case ["--sites"]:
                        await FieldTest.Sites();
                        break;
                    case ["--verify-import"]:
                        await ChromeImport.Verify();
                        break;
                    case ["--process-recovery"]:
                        await RecoveryTest.ProcessRecovery();
                        break;
                    case ["--visible"]:
                        await FieldTest.Visible();
                        break;
                    case ["--recovery"]:
                        await TestRecovery();
                        break;
                    case ["--first-run-sweep"]:
                        await UiTest.RepeatFirstRun();
                        break;
                    case ["--load", var widgets, var minutes]:
                        await FieldTest.Soak(int.Parse(minutes), int.Parse(widgets));
                        break;
                    case ["--soak", var count]:
                        await FieldTest.Soak(int.Parse(count));
                        break;
                    case []:
                        await Test();
                        break;
                    default:
                        throw new ArgumentException("Unknown check");
                }
                Console.WriteLine("PASS");
                app.Shutdown(0);
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); app.Shutdown(1); }
        };
        return app.Run();
    }

    static async Task Test()
    {
        var profile = Path.Combine(AppContext.BaseDirectory, "qa-profile");
        var env = await CoreWebView2Environment.CreateAsync(null, profile);
        Console.WriteLine("WebView2 " + env.BrowserVersionString);
        using var surf = new RenderSurface();
        await surf.Start(env);
        var view = surf.Page;
        var loaded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        view.NavigationCompleted += (_, e) => loaded.TrySetResult(e.IsSuccess);
        var fixture = Path.Combine(AppContext.BaseDirectory, "Fixture");
        Directory.CreateDirectory(fixture);
        view.SetVirtualHostNameToFolderMapping("web.lens.test", fixture, CoreWebView2HostResourceAccessKind.DenyCors);
        File.WriteAllText(Path.Combine(fixture, "page.html"), """
        <!doctype html><style>*{margin:0}body{background:white}</style>
        <canvas width="160" height="90"></canvas>
        <svg width="180" height="90"><rect fill="#3051ec" width="180" height="90"/></svg>
        <script>
        function paint(c){let g=document.querySelector('canvas').getContext('2d');g.fillStyle=c;g.fillRect(0,0,160,90)}
        setTimeout(()=>paint('#ee3150'),100)
        </script>
        """);
        view.Navigate("https://web.lens.test/page.html");
        if (!await loaded.Task.WaitAsync(TimeSpan.FromSeconds(10)))
            throw new Exception("navigation failed");
        await Task.Delay(500);
        await Verify(0, 0xee3150);
        await Verify(200, 0x3051ec);
        await view.ExecuteScriptAsync("paint('#11ccbb')");
        await Task.Delay(150);
        await Verify(0, 0x11ccbb);
        const string url = Wire.Demo;
        await surf.Navigate(url, 1200, 800);
        var tools = new PageTools(view);
        await tools.Attach();
        await tools.Eval("LensPick.begin()");
        await FirstRun.Pick(view, "document.getElementById('free')");
        // The picker finishes after two animation frames. Background WebView2
        // can delay them while other windows are rendering.
        var wait = System.Diagnostics.Stopwatch.StartNew();
        PickResult? result = null;
        while (result == null && wait.Elapsed < TimeSpan.FromSeconds(6))
        {
            await Task.Delay(80);
            result = await tools.Take();
        }
        if (result?.Ready != true)
            throw new Exception("pick failed " + result?.Error);
        var widget = new Widget { Name = "좌석", Url = url, Target = result.Anchor! };
        Console.WriteLine("picked " + result.Reading!.Text);
        using var pool = new Renderer(profile);
        var widgets = Enumerable.Range(1, 10).Select(i => widget with { Id = Guid.NewGuid() }).ToArray();
        var shots = await pool.RefreshPage(widgets);
        Console.WriteLine("observations " + shots.Length + " navigations " + pool.Navigations + " surfaces " + pool.PeakSurfaces);
        foreach (var shot in shots)
            if (shot.Sample?.Reading.Text.EndsWith("석") != true)
                throw new Exception(shot.Error);
        if (shots.Length != 10 || pool.Navigations != 1 || pool.Captures != 1 || shots.Any(s => s.Sample != shots[0].Sample))
            throw new Exception("batch failed");
        var pages = Enumerable.Range(1, 3).Select(j => pool.RefreshPage([widget with { Url = url + "?demo=" + j }]));
        var parallel = await Task.WhenAll(pages);
        if (pool.PeakSurfaces != 2 || pool.SurfaceCreations > 2 || parallel.SelectMany(rows => rows).Any(row => row.Sample == null))
            throw new Exception($"concurrency or surface pooling failed (peak={pool.PeakSurfaces}, created={pool.SurfaceCreations})");
        Console.WriteLine($"parallel queue peak {pool.PeakSurfaces}, created {pool.SurfaceCreations}");
        var compact = widget with { Id = Guid.NewGuid(), Compact = true };
        var compactFirst = (await pool.RefreshPage([compact])).Single();
        var capturesBefore = pool.Captures;
        var compactSecond = (await pool.RefreshPage([compact], previousSnapshot: id => id == compact.Id ? compactFirst.Sample : null)).Single();
        if (compactSecond.Sample == null)
            throw new Exception("compact unchanged refresh failed");
        if (compactSecond.Sample.Reading.Text == compactFirst.Sample!.Reading.Text && pool.Captures != capturesBefore)
            throw new Exception("compact unchanged refresh should reuse previous capture");
        if (string.IsNullOrEmpty(compactFirst.Sample.ImageHash) || pool.RefreshDurationsMs().Length == 0)
            throw new Exception("image hash or refresh duration telemetry missing");
        Console.WriteLine($"Compact unchanged capture reuse OK (cdpCalls={pool.CdpCalls})");
        var chart = widget with
        {
            Id = Guid.NewGuid(),
            Name = "시간별 이용 현황",
            Target = new Anchor
            {
                Kind = "area",
                Tag = "svg",
                Attrs = new() { ["id"] = "graph" }
            }
        };
        var diagram = (await pool.RefreshPage([chart])).Single();
        if (diagram.Sample == null)
            throw new Exception(diagram.Error);
        await UiTest.Run(widget, shots[0].Sample!, chart, diagram.Sample);
        await TestRecovery();
        async Task Verify(int x, int expected)
        {
            var bytes = await surf.Capture(new Clip(x, 0, 75, 45));
            using var bmp = new Bitmap(new MemoryStream(bytes));
            var actual = bmp.GetPixel(30, 20).ToArgb() & 0xffffff;
            Console.WriteLine($"hidden {bmp.Width}x{bmp.Height} {actual:x6}");
            if (actual != expected)
                throw new Exception($"Expected {expected:x6}");
        }
    }
    static Task TestRecovery() => RecoveryTest.Run(Path.Combine(AppContext.BaseDirectory, "recovery-" + Guid.NewGuid().ToString("N")));
}
