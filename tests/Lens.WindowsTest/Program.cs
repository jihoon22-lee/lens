using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Drawing;
using Microsoft.Web.WebView2.Core;
using Lens.Desktop.Browser;
using Lens.Core;

internal static class Program
{
    [STAThread]
    static int Main()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Startup += async (_, _) =>
        {
            try { await Test(); Console.WriteLine("PASS"); app.Shutdown(0); }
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
        view.NavigateToString("""
        <!doctype html><style>*{margin:0}body{background:white}</style>
        <canvas width="160" height="90"></canvas>
        <svg width="180" height="90"><rect fill="#3051ec" width="180" height="90"/></svg>
        <script>
        function paint(c){let g=document.querySelector('canvas').getContext('2d');g.fillStyle=c;g.fillRect(0,0,160,90)}
        setTimeout(()=>paint('#ee3150'),100)
        </script>
        """);
        if (!await loaded.Task.WaitAsync(TimeSpan.FromSeconds(10))) throw new Exception("navigation failed");
        await Task.Delay(500);
        await Verify(0, 0xee3150);
        await Verify(200, 0x3051ec);
        await view.ExecuteScriptAsync("paint('#11ccbb')");
        await Task.Delay(150);
        await Verify(0, 0x11ccbb);
        async Task Verify(int x, int expected)
        {
            var bytes = await surf.Capture(new Clip(x, 0, 75, 45));
            using var bmp = new Bitmap(new MemoryStream(bytes));
            var actual = bmp.GetPixel(30, 20).ToArgb() & 0xffffff;
            Console.WriteLine($"hidden {bmp.Width}x{bmp.Height} {actual:x6}");
            if (actual != expected) throw new Exception($"Expected {expected:x6}");
        }
    }
}
