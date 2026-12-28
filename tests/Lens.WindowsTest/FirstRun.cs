using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Lens.Core;
using Lens.Desktop;
using Lens.Desktop.Views;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Web.WebView2.Core;
using System.Text.Json;
using System.Runtime.InteropServices;
using Win = Lens.Desktop.Platform.Windows;
using Forms = System.Windows.Forms;

internal static class FirstRun
{
    [DllImport("user32.dll")] static extern nint GetWindowLongPtrW(nint window, int index);
    static void CheckPlacement(nint hwnd)
    {
        var second = new System.Drawing.Rectangle(-2560, -220, 2560, 1380);
        var primary = new System.Drawing.Rectangle(0, 0, 1920, 1040);
        var last = new Position { Placed = true, Width = 400, Height = 200, Dpi = 96, X = -2000, Y = -40 };
        var onSecond = Win.Placement(last, second, 144, 0);
        if (onSecond.X != -2000 || onSecond.Y != -40 || onSecond.Width != 600 || onSecond.Height != 300)
            throw new Exception("mixed scale monitor placement");
        var recovered = Win.Placement(last, primary, 120, 0);
        if (!primary.Contains(recovered) || recovered.Width != 500)
            throw new Exception("removed monitor");
        var sigA = Win.MonitorSignature([(primary, primary), (second, second)]);
        var sigB = Win.MonitorSignature([(second, second), (primary, primary)]);
        var sigSingle = Win.MonitorSignature([(primary, primary)]);
        if (sigA != sigB || sigA == sigSingle || sigA.Length != 16)
            throw new Exception("monitor topology signature");
        var work = Forms.Screen.FromHandle(hwnd).WorkingArea;
        var bounds = new Win.Bounds { Left = work.Left + 5, Top = work.Top + 7, Right = work.Left + 205, Bottom = work.Top + 127 };
        var ptr = Marshal.AllocHGlobal(Marshal.SizeOf<Win.Bounds>());
        try
        {
            Marshal.StructureToPtr(bounds, ptr, false);
            Win.Snap(hwnd, ptr, []);
            var snapped = Marshal.PtrToStructure<Win.Bounds>(ptr);
            if (snapped.Left != work.Left || snapped.Top != work.Top || snapped.Width != 200 || snapped.Height != 120)
                throw new Exception("screen edge snap");
            var neighbor = Win.Rect(hwnd);
            bounds = new Win.Bounds { Left = neighbor.Right + 4, Top = neighbor.Top, Right = neighbor.Right + 204, Bottom = neighbor.Top + 80 };
            Marshal.StructureToPtr(bounds, ptr, false);
            Win.Snap(hwnd, ptr, [hwnd]);
            if (Marshal.PtrToStructure<Win.Bounds>(ptr).Left != neighbor.Right)
                throw new Exception("widget edge snap");
        }
        finally { Marshal.FreeHGlobal(ptr); }
        Win.PassThrough(hwnd, true);
        if ((GetWindowLongPtrW(hwnd, -20) & 0x20) == 0)
            throw new Exception("click-through not enabled");
        Win.PassThrough(hwnd, false);
        if ((GetWindowLongPtrW(hwnd, -20) & 0x20) != 0)
            throw new Exception("click-through not cleared");
        Win.Level(hwnd, true);
        if ((GetWindowLongPtrW(hwnd, -20) & 8) == 0)
            throw new Exception("always-on-top not enabled");
        Win.Level(hwnd, false);
        if ((GetWindowLongPtrW(hwnd, -20) & 8) != 0)
            throw new Exception("always-on-top not cleared");
        Console.WriteLine("Widget and screen snap, mixed DPI geometry, click-through and pinning OK");
    }

    internal static async Task Pick(CoreWebView2 page, string target, int parents = 0)
    {
        var json = await page.ExecuteScriptAsync("(()=>{const r=(" + target + ").getBoundingClientRect();return [r.left+r.width/2,r.top+r.height/2]})()");
        var coords = JsonSerializer.Deserialize<double[]>(json)!;
        await page.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",
            JsonSerializer.Serialize(new
            {
                type = "mouseMoved",
                x = coords[0],
                y = coords[1]
            }));
        foreach (string type in new[] { "mousePressed", "mouseReleased" })
            await page.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",
                JsonSerializer.Serialize(new
                {
                    type,
                    x = coords[0],
                    y = coords[1],
                    button = "left",
                    buttons = type == "mousePressed" ? 1 : 0,
                    clickCount = 1
                }));
        for (var step = 0; step < parents; step++)
            await page.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent",
                JsonSerializer.Serialize(new { type = "keyDown", key = "=", code = "Equal", windowsVirtualKeyCode = 187 }));
        foreach (string type in new[] { "keyDown", "keyUp" })
            await page.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent",
                JsonSerializer.Serialize(new
                {
                    type,
                    key = "Enter",
                    code = "Enter",
                    windowsVirtualKeyCode = 13
                }));
    }
    internal static IEnumerable<T> Elements<T>(DependencyObject parent)
    {
        if (parent is T instance)
            yield return instance;
        for (int n = 0; n < VisualTreeHelper.GetChildrenCount(parent); n++)
            foreach (var child in Elements<T>(VisualTreeHelper.GetChild(parent, n)))
                yield return child;
    }
    static Button Button(Window view, string label) =>
        Elements<Button>(view).First(x => AutomationProperties.GetName(x) == label);
    public static void Click(Window view, string label) => Button(view, label).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
    static async Task Wait(Func<bool> condition, string label)
    {
        var sw = Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.Elapsed.TotalSeconds > 25)
                throw new Exception("UI timeout: " + label);
            await Task.Delay(80);
        }
    }
    internal static async Task Run(Shell shell)
    {
        var sw = Stopwatch.StartNew();
        var browser = new BrowserWindow(shell.Space, Wire.Demo);
        try
        {
            browser.ShowInTaskbar = false;
            browser.ShowActivated = false;
            browser.WindowStartupLocation = WindowStartupLocation.Manual;
            browser.Left = -16000;
            browser.Top = -16000;
            browser.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            await Wait(() => Button(browser, "영역 선택").IsEnabled, "select");
            var page = Elements<WebView2>(browser).Single().CoreWebView2;
            await page.ExecuteScriptAsync("""
            window.testInput=[];
            for(const type of ['pointerdown','pointerup','keydown'])
              window.addEventListener(type,e=>window.testInput.push([type,e.isTrusted,e.target.id,e.key]),true)
            """);
            Click(browser, "영역 선택");
            for (int i = 0; i <= 100; i++)
            {
                if (await page.ExecuteScriptAsync("document.hasFocus() && !!document.querySelector('[data-lens-menu]')") == "true")
                    break;
                if (i == 100)
                    throw new Exception("picker did not start");
                await Task.Delay(70);
            }
            await Task.Delay(120);
            await Pick(page, "document.getElementById('free')");
            try
            {
                await Wait(() => Application.Current.Windows.OfType<EditorWindow>().Any(e => e.IsVisible), "editor");
            }
            catch
            {
                Console.Error.WriteLine("Picker state: " + await page.ExecuteScriptAsync("""
                    ({menu:!!document.querySelector('[data-lens-menu]'),geometry:document.querySelector('#free').getBoundingClientRect().toJSON(),
                      viewport:[innerWidth,innerHeight],focus:document.hasFocus(),events:window.testInput})
                    """));
                Console.Error.WriteLine("Browser controls: " + string.Join(" / ", Elements<TextBlock>(browser).Select(b => b.Text)));
                throw;
            }
            var modal = Application.Current.Windows.OfType<EditorWindow>().Single(e => e.IsVisible);
            await UiTest.Shot(modal, "preview");
            var count = shell.Space.Widgets.Count();
            Click(modal, "바탕화면에 추가");
            await Wait(() => shell.Space.Widgets.Count() == count + 1, "save");
            var widget = shell.Space.Widgets.Last();
            if (sw.Elapsed.TotalMinutes >= 1 || shell.Space.Last(widget.Id).Last == null)
                throw new Exception("first widget missing or too slow");
            Console.WriteLine($"First-widget scripted input: {sw.Elapsed.TotalSeconds:F1}s");
            var tile = Application.Current.Windows.OfType<WidgetWindow>().Single(v => v.WidgetId == widget.Id);
            var hwnd = new WindowInteropHelper(tile).EnsureHandle();
            foreach (var monitor in Forms.Screen.AllScreens)
            {
                var origin = monitor.WorkingArea;
                Win.Move(hwnd, new Position { X = origin.X + 8, Y = origin.Y + 8, Placed = true, Width = 260, Height = 140 });
                var rect = Win.Rect(hwnd);
                if (!origin.Contains(rect.Left + 120, rect.Top + 55))
                    throw new Exception("monitor layout");
            }
            Win.Move(hwnd, new Position { Placed = true, X = 160000, Y = 160000 });
            var restored = Win.Rect(hwnd);
            if (!Forms.Screen.AllScreens.Any(s => s.WorkingArea.Contains(restored.Left + 48, restored.Top + 26)))
                throw new Exception("offscreen recovery");
            Console.WriteLine("Monitor bounds and recovery: " + Forms.Screen.AllScreens.Length);
            foreach (var scale in new[] { 96, 120, 144, 192 })
            {
                Win.Move(hwnd, new Position { Placed = true, X = 12, Y = 15, Dpi = scale, Width = 480, Height = 220 });
                var physical = Win.Measure(hwnd, new Position());
                if (Math.Abs(physical.Width - 480 * physical.Dpi / scale) > 3)
                    throw new Exception("DPI layout");
            }
            CheckPlacement(hwnd);
            var before = shell.Space.Last(widget.Id).Last!.Time;
            var task = shell.Space.RefreshOne(widget);
            shell.Space.AddOrEdit(widget with
            {
                Paused = true
            });
            await task;
            if (before != shell.Space.Last(widget.Id).Last!.Time)
                throw new Exception("stale update was accepted");
            Console.WriteLine("Paused in-flight result discarded");
            shell.Space.Delete(widget.Id);
        }
        finally
        {
            if (browser.IsVisible)
                browser.Close();
        }
    }
}
