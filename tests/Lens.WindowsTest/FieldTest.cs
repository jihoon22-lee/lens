using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using Lens.Core;
using Lens.Desktop;
using Lens.Desktop.Browser;
using Lens.Desktop.Views;
using Microsoft.Web.WebView2.Core;

internal static class FieldTest
{
    static string Base => AppContext.BaseDirectory;
    static string Profile => Path.Combine(Base, "field-profile");
    public static async Task ProfileCheck(bool set)
    {
        using var page = new RenderSurface();
        await page.Start(await CoreWebView2Environment.CreateAsync(null, Profile));
        await page.Navigate(Wire.Demo, 1200, 800);
        if (set)
            await page.Page.ExecuteScriptAsync("localStorage.setItem('lens-fixture','saved')");
        if (await page.Page.ExecuteScriptAsync("localStorage.getItem('lens-fixture')") != "\"saved\"")
            throw new Exception("profile not restored");
        await using var local = new RecoveryTest.Fixture(set ? RecoveryTest.Page.SetPreference : RecoveryTest.Page.CheckPreference);
        await page.Navigate(local.Address, 1100, 760);
        if (!set && page.Page.DocumentTitle != "mint")
            throw new Exception("synthetic site preference was not restored");
        Console.WriteLine(set ? "Isolated origin saved" : "Isolated origin reused across processes");
    }

    public static async Task Sites()
    {
        const string heading = "[...document.querySelectorAll('h1')].find(h=>h.clientHeight>0)";
        const string table = "[...document.querySelectorAll('table')].find(t=>t.caption && t.clientHeight>0)";
        var fixtures = new[]
        {
            ("https://www.python.org/downloads/", heading),
            ("https://www.iana.org/help/example-domains", heading),
            ("https://www.w3.org/WAI/tutorials/tables/one-header/", table)
        };
        using var pool = new Renderer(Profile);
        var selected = new List<(Widget Widget, Reading Expected)>();
        foreach (var (url, target) in fixtures)
        {
            try
            {
                using (var surf = new RenderSurface())
                {
                    await surf.Start(await pool.EnvironmentAsync());
                    await surf.Navigate(url, 1200, 800);
                    await Task.Delay(500);
                    var control = new PageTools(surf.Page);
                    await control.Attach();
                    if (!(await control.Eval("!!(" + target + ")")).GetBoolean())
                        throw new Exception("no matching public example");
                    await control.Eval(target + ".scrollIntoView({block:'center',behavior:'instant'});true");
                    await control.Eval("LensPick.begin()");
                    var levels = (await control.Eval("""
                        (element => {
                          const r=element.getBoundingClientRect();
                          let hit=document.elementFromPoint(r.left+r.width/2,r.top+r.height/2);
                          for(let n=0;hit && n<12;n++,hit=hit.parentElement) if(hit===element)return n;
                          return -1;
                        })(
                        """ + target + ")")).GetInt32();
                    if (levels < 0)
                        throw new Exception("target covered");
                    await FirstRun.Pick(surf.Page, target, levels);
                    await Task.Delay(700);
                    var selection = await control.Take();
                    if (selection?.Ready != true || !(await control.Locate(selection.Anchor!)).Ready)
                        throw new Exception("selection missing");
                    if (target == table && (selection.Reading!.Rows.Length == 0 || selection.Reading.Headers.Length == 0))
                        throw new Exception("empty public table");
                    selected.Add((new Widget { Name = "field test", Url = url, Target = selection.Anchor! }, selection.Reading!));
                }
            }
            catch (Exception e) { Console.Error.WriteLine($"{new Uri(url).Host}: {e.Message}"); }
        }
        if (selected.Count != fixtures.Length)
            throw new Exception($"Only {selected.Count} sites were confirmed");
        await Task.Delay(1500);
        await Task.WhenAll(selected.Select(async pair =>
        {
            var shot = (await pool.RefreshPage([pair.Widget])).Single();
            if (shot.Sample == null)
                throw new Exception(shot.Error);
            var result = shot.Sample.Reading;
            if (!(pair.Expected with { Clip = result.Clip }).SameContent(result))
                throw new Exception("different selection after closing the source");
            Console.WriteLine($"{new Uri(pair.Widget.Url).Host} matched {result.Kind}, {result.Rows.Length} rows, {result.Headers.Length} columns");
        }));
        if (pool.PeakSurfaces != 2 || pool.Navigations != fixtures.Length)
            throw new Exception("expected grouped concurrency of two");
    }

    public static async Task Visible()
    {
        var root = Directory.CreateTempSubdirectory("lens-visible-");
        Ui.Initialize();
        try
        {
            using var shell = new Shell(root.FullName, false);
            var space = shell.Space;
            var work = System.Windows.Forms.Screen.PrimaryScreen!.WorkingArea;
            for (int i = 0; i < 10; i++)
            {
                var widget = new Widget
                {
                    Name = $"lens QA {i + 1}",
                    Url = Wire.Demo + "?page=" + i % 3,
                    Interval = 1,
                    Compact = true,
                    Target = new Anchor { Tag = "span", Attrs = new() { ["id"] = "free" } },
                    Layout = new Position
                    {
                        Placed = true,
                        PassThrough = true,
                        Locked = true,
                        Width = 212,
                        Height = 130,
                        X = work.Left + i % 5 * work.Width / 5,
                        Y = work.Top + i / 5 * work.Height / 2
                    }
                };
                space.AddOrEdit(widget);
            }
            shell.ShowWidgets(false);
            space.Start();
            var windows = Application.Current.Windows.OfType<WidgetWindow>().ToArray();
            var clock = Stopwatch.StartNew();
            while (space.Widgets.Any(w => space.Last(w.Id).Trend.Length < 2) && clock.Elapsed.TotalSeconds < 140)
            {
                await Task.Delay(500);
                if (windows.Length != 10 || windows.Any(window => !window.IsVisible || !window.IsLoaded || window.Topmost))
                    throw new Exception("Expected ten non-topmost, visible widgets");
                if (space.Widgets.Any(w => space.Last(w.Id).Error != ""))
                    throw new Exception("Visible refresh failed");
            }
            if (space.Widgets.Any(w => space.Last(w.Id).Trend.Length < 2))
                throw new Exception("Timed out waiting for scheduled visible refresh");
            Console.WriteLine($"Visible widgets={windows.Length}, reads={space.Widgets.Sum(w => space.Last(w.Id).Trend.Length)}, captures={space.Renderer.Captures}");
        }
        finally { await UiTest.Cleanup(root.FullName); }
    }

    public static async Task Soak(int minutes, int count = 10)
    {
        if (count is not (10 or 30 or 50))
            throw new ArgumentOutOfRangeException(nameof(count));
        if (minutes < 1 || minutes > 720)
            throw new ArgumentOutOfRangeException(nameof(minutes));
        string root = Directory.CreateDirectory(Path.Combine(Base, "run-" + Guid.NewGuid().ToString("N"))).FullName;
        Ui.Initialize();
        using var shell = new Shell(root, false);
        var workspace = shell.Space;
        using var self = Process.GetCurrentProcess();
        var environment = await workspace.Renderer.EnvironmentAsync();
        var items = Enumerable.Range(0, count).Select(i => new Widget
        {
            Name = "sample " + i,
            Url = Wire.Demo + "?page=" + i % (count == 10 ? 3 : 10),
            Interval = 1,
            Compact = i % 3 != 2,
            Target = (i % 3) switch
            {
                0 => new Anchor { Tag = "span", Attrs = new() { ["id"] = "free" } },
                1 => new Anchor { Tag = "table", Kind = "list", Attrs = new() { ["id"] = "meeting" } },
                _ => new Anchor { Tag = "svg", Kind = "area", Attrs = new() { ["id"] = "graph" } }
            }
        }).ToArray();
        foreach (var w in items)
            workspace.AddOrEdit(w);
        var windows = Application.Current.Windows.OfType<WidgetWindow>().ToDictionary(window => window.WidgetId);
        if (windows.Count != items.Length)
            throw new Exception("Missing desktop windows");
        foreach (var window in windows.Values)
            new WindowInteropHelper(window).EnsureHandle();
        workspace.Changed += id =>
        {
            if (!windows.TryGetValue(id, out var window))
                return;
            window.Apply();
            var body = (FrameworkElement)window.Content;
            body.Measure(new Size(360, 220));
            body.Arrange(new Rect(0, 0, 360, 220));
        };
        var clock = Stopwatch.StartNew();
        var beginning = DateTimeOffset.UtcNow;
        workspace.Start();
        int failed = 0;
        int[] observed = new int[items.Length];
        DateTimeOffset?[] latest = new DateTimeOffset?[items.Length];
        int peakBrowsers = 0, peakRenderers = 0;
        long peakProcessWorkingSets = 0;
        var cpu = new Dictionary<int, TimeSpan> { [self.Id] = self.TotalProcessorTime };
        var last = clock.Elapsed;
        var dispatcher = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        var pulse = clock.Elapsed;
        double worstLag = 0;
        dispatcher.Tick += (_, _) =>
        {
            var now = clock.Elapsed;
            worstLag = Math.Max(worstLag, (now - pulse).TotalMilliseconds - 100);
            pulse = now;
        };
        dispatcher.Start();
        do
        {
            bool active = workspace.Widgets.Any(w => workspace.IsBusy(w.Id));
            await Task.Delay(active ? 250 : 2000);
            for (int i = 0; i < items.Length; i++)
            {
                var current = workspace.Last(items[i].Id);
                if (latest[i] != current.Attempted)
                {
                    if (current.Error.Length > 0)
                        failed++;
                    else
                        observed[i]++;
                    latest[i] = current.Attempted;
                }
            }
            self.Refresh();
            var all = environment.GetProcessInfos();
            int browsers = all.Count(p => p.Kind == CoreWebView2ProcessKind.Browser);
            int renderers = all.Count(p => p.Kind == CoreWebView2ProcessKind.Renderer);
            long sum = self.WorkingSet64;
            double CpuDelta(Process process)
            {
                var total = process.TotalProcessorTime;
                var delta = total - cpu.GetValueOrDefault(process.Id);
                cpu[process.Id] = total;
                return Math.Max(0, delta.TotalMilliseconds);
            }
            double used = CpuDelta(self);
            foreach (var item in all)
            {
                try
                {
                    using var child = Process.GetProcessById((int)item.ProcessId);
                    sum += child.WorkingSet64;
                    used += CpuDelta(child);
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    // A process can exit between listing it and reading the working set.
                }
            }
            peakBrowsers = Math.Max(peakBrowsers, browsers);
            peakRenderers = Math.Max(peakRenderers, renderers);
            peakProcessWorkingSets = Math.Max(peakProcessWorkingSets, sum);
            foreach (var id in cpu.Keys.Where(id => id != self.Id && !all.Any(p => p.ProcessId == id)).ToArray())
                cpu.Remove(id);
            var instant = clock.Elapsed;
            var record = new
            {
                elapsed = Math.Round(instant.TotalSeconds, 2),
                processCpuMs = Math.Round(used, 2),
                cpuPercent = Math.Round(100 * used / Math.Max(1, (instant - last).TotalMilliseconds) / Environment.ProcessorCount, 3),
                dispatcherLagMs = Math.Round(worstLag, 2),
                workspace.Renderer.Captures,
                blobsWritten = workspace.Store.BlobsWritten,
                blobsReused = workspace.Store.BlobsReused,
                dbBytes = workspace.Store.DatabaseBytes(),
                failed,
                observed,
                latest,
                workspace.Renderer.Navigations,
                workspace.Renderer.PeakSurfaces,
                windowCount = windows.Count,
                rss = self.WorkingSet64,
                managed = GC.GetTotalMemory(false),
                active = workspace.Widgets.Any(w => workspace.IsBusy(w.Id)),
                browsers,
                renderers,
                sum,
                peakBrowsers,
                peakRenderers,
                peakProcessWorkingSets,
                baseline = beginning,
                updated = DateTimeOffset.UtcNow
            };
            last = instant;
            worstLag = 0;
            File.AppendAllText(Path.Combine(Base, count == 10 ? "samples.jsonl" : $"load-{count}.jsonl"), JsonSerializer.Serialize(record) + "\n");
        } while (clock.Elapsed.TotalMinutes < minutes);
        dispatcher.Stop();
        Console.WriteLine($"Elapsed={clock.Elapsed.TotalSeconds:F1} successful={observed.Sum()} failures={failed} min per widget={observed.Min()} peak surfaces={workspace.Renderer.PeakSurfaces} peak browsers={peakBrowsers} peak renderers={peakRenderers}");
        if (failed > 0 || observed.Min() < Math.Max(1, minutes * 2 / 3) || workspace.Renderer.PeakSurfaces > 2 || peakBrowsers != 1)
            throw new Exception("Unexpected refresh errors or gaps");
    }
}
