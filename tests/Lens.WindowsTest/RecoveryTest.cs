using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Lens.Core;
using Lens.Desktop;
using Lens.Desktop.Browser;

internal static class RecoveryTest
{
    internal enum Page
    {
        Late, Duplicate, SignIn, HiddenSignIn, Redirect, Unavailable, Offline, Ready, SetPreference, CheckPreference, JsonFeed, RssFeed
    }

    // Only a temporary local page. No connection to the user's site or browser profile.
    internal sealed class Fixture : IAsyncDisposable
    {
        readonly TcpListener listener = new(IPAddress.Loopback, 0);
        readonly CancellationTokenSource closed = new();
        readonly Task server;
        public volatile Page Mode;
        public int Writes;
        public string Address { get; }
        public Fixture(Page initial)
        {
            Mode = initial;
            listener.Start();
            Address = "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port + "/widget";
            server = Task.Run(Listen);
        }
        async Task Listen()
        {
            try
            {
                while (!closed.IsCancellationRequested)
                {
                    var client = await listener.AcceptTcpClientAsync(closed.Token);
                    _ = Serve(client);
                }
            }
            catch (OperationCanceledException) when (closed.IsCancellationRequested) { }
        }
        async Task Serve(TcpClient client)
        {
            using (client)
            using (var limit = CancellationTokenSource.CreateLinkedTokenSource(closed.Token))
                try
                {
                    limit.CancelAfter(5000);
                    var stream = client.GetStream();
                    using var reader = new StreamReader(stream, Encoding.ASCII);
                    string? request = await reader.ReadLineAsync(limit.Token);
                    if (request == null)
                        return;
                    bool preference = false;
                    while (await reader.ReadLineAsync(limit.Token) is { Length: > 0 } line)
                        if (line.StartsWith("Cookie:", StringComparison.OrdinalIgnoreCase))
                            preference = line.Contains("lens-test-theme=mint", StringComparison.Ordinal);
                    if (!request.StartsWith("GET ", StringComparison.Ordinal))
                        Interlocked.Increment(ref Writes);
                    var mode = Mode;
                    if (mode == Page.Offline)
                        return;
                    string status = "200 OK", headers = "";
                    string contentType = "text/html; charset=utf-8";
                    string payload = "";
                    string html = "<span id='seats'>99</span>";
                    if (request.Contains(" /favicon.ico "))
                        html = "";
                    else
                        switch (mode)
                        {
                            case Page.Redirect when !request.Contains(" /signin "):
                                status = "302 Found";
                                headers = "Location: /signin\r\n";
                                break;
                            case Page.Duplicate:
                                html = "<span id='seats'>12</span><span id='seats'>23</span>";
                                break;
                            case Page.SignIn:
                                html = "<input type=password>" + html;
                                break;
                            case Page.HiddenSignIn:
                                html = "<div style='opacity:0'><input type=password></div><input type=password style='position:fixed;left:-2000px;top:10px'><span id='seats'>42</span>";
                                break;
                            case Page.Unavailable:
                                status = "503 Service Unavailable";
                                break;
                            case Page.Late:
                                html = """
                            <main><span id="seats">loading</span></main>
                            <script>
                            setTimeout(()=>document.querySelector('#seats').textContent='12',1300);
                            fetch('/feedback', {method:'POST',body:'test'}).catch(()=>{});
                            </script>
                            """;
                                break;
                            case Page.SetPreference:
                                headers = "Set-Cookie: lens-test-theme=mint; Path=/; Max-Age=7200; SameSite=Strict; HttpOnly\r\n";
                                html = "<title>saved</title>";
                                break;
                            case Page.CheckPreference:
                                html = preference ? "<title>mint</title>" : "<title>no preference</title>";
                                break;
                            case Page.Ready:
                                html = "<span id='seats'>17</span>";
                                break;
                            case Page.JsonFeed:
                                contentType = "application/json; charset=utf-8";
                                payload = """{"metrics":{"seats":27}}""";
                                break;
                            case Page.RssFeed:
                                contentType = "application/rss+xml; charset=utf-8";
                                payload = """<?xml version="1.0" encoding="utf-8"?><rss version="2.0"><channel><title>Local News</title><item><title>Notice 1</title><pubDate>Mon, 28 Dec 2026 12:00:00 GMT</pubDate></item></channel></rss>""";
                                break;
                        }
                    byte[] body = Encoding.UTF8.GetBytes(payload.Length > 0 ? payload : "<!doctype html>" + html);
                    var head = Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\n{headers}Content-Type: {contentType}\r\nContent-Length: {body.Length}\r\nConnection: close\r\nCache-Control: no-store\r\n\r\n");
                    await stream.WriteAsync(head, limit.Token);
                    await stream.WriteAsync(body, limit.Token);
                }
                catch (Exception e) when (e is IOException or SocketException or OperationCanceledException) { }
        }
        public async ValueTask DisposeAsync()
        {
            closed.Cancel();
            await server;
            listener.Stop();
            closed.Dispose();
        }
    }

    internal static async Task ProcessRecovery()
    {
        // Use an entirely new WebView2 profile. Never touch a shared or interactive browser.
        var root = Directory.CreateTempSubdirectory("lens-process-");
        try
        { await CheckProcessRecovery(root); }
        finally { await UiTest.Cleanup(root.FullName); }
    }

    static async Task CheckProcessRecovery(DirectoryInfo root)
    {
        await using var site = new Fixture(Page.Ready);
        using var space = new Workspace(root.FullName);
        var widget = new Widget
        {
            Name = "recovery",
            Url = site.Address,
            Target = new Anchor { Tag = "span", Numeric = true, Attrs = new() { ["id"] = "seats" } }
        };
        space.AddOrEdit(widget);
        await space.RefreshOne(widget);
        var previous = space.Last(widget.Id).Last;
        if (previous?.Reading.Text != "17")
            throw new Exception("Missing recovery baseline");
        var environment = await space.Renderer.EnvironmentAsync();
        if (!Path.GetFullPath(environment.UserDataFolder).Equals(Path.Combine(root.FullName, "Browser"), StringComparison.OrdinalIgnoreCase))
            throw new Exception("Not a private test environment");
        using (var surface = new RenderSurface())
        {
            await surface.Start(environment);
            var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            environment.BrowserProcessExited += (_, _) => exited.TrySetResult();
            using var browser = Process.GetProcessById(checked((int)surface.Page.BrowserProcessId));
            site.Mode = Page.Late;
            var refreshing = space.RefreshOne(widget);
            await Task.Delay(350);
            if (browser.HasExited || browser.ProcessName != "msedgewebview2" || !space.IsBusy(widget.Id))
                throw new Exception("Expected active test browser");
            browser.Kill();
            await exited.Task.WaitAsync(TimeSpan.FromSeconds(20));
            await refreshing.WaitAsync(TimeSpan.FromSeconds(30));
            if (space.Last(widget.Id).Last != previous || space.Last(widget.Id).Error.Length == 0 || space.Store.History().Count != 0)
                throw new Exception("Lost a reading during browser termination");
        }
        await space.RefreshOne(widget);
        if (space.Last(widget.Id).Last?.Reading.Text != "12" || space.Store.History().Count != 1)
            throw new Exception("Browser did not recover");
        Console.WriteLine("Private WebView2 process loss preserved the previous value and recovered on the next read");
    }

    internal static async Task Run(string folder)
    {
        await using var site = new Fixture(Page.Late);
        var widget = new Widget
        {
            Name = "fixture",
            Url = site.Address,
            Rule = new(AlertType.Change),
            Target = new Anchor { Tag = "span", Numeric = true, Attrs = new() { ["id"] = "seats" } }
        };
        int alerts = 0;
        using (var space = new Workspace(folder))
        {
            space.AddOrEdit(widget);
            space.Notify += (_, _) => alerts++;
            await space.RefreshOne(widget);
            var initial = space.Last(widget.Id);
            if (initial.Last?.Reading.Text != "12")
                throw new Exception("dynamic content was not ready: " + initial.Error);
            if (site.Writes != 0)
                throw new Exception("unexpected POST from the background controller");
            foreach (var mode in new[] { Page.Unavailable, Page.Offline, Page.Redirect, Page.SignIn })
            {
                site.Mode = mode;
                await space.RefreshOne(widget);
                var state = space.Last(widget.Id);
                var failures = mode switch { Page.Unavailable => 1, Page.Offline => 2, _ => 0 };
                var expectedKind = mode switch
                {
                    Page.Unavailable or Page.Offline => ErrorKind.Network,
                    Page.Redirect or Page.SignIn => ErrorKind.AuthRequired,
                    _ => ErrorKind.None
                };
                if (state.NetworkFailures != failures || state.FailureKind != expectedKind)
                    throw new Exception($"Incorrect failure classification for {mode}: {state.NetworkFailures} / {state.FailureKind} / {state.Error}");
                if (state.Last != initial.Last || state.Error.Length == 0 || state.Attempted <= initial.Attempted || alerts != 0)
                    throw new Exception($"Lost last known good sample after {mode}");
            }
            // Seed a past refresh to simulate restarting after a gap.
            space.Store.Save(widget, space.Last(widget.Id) with
            {
                Attempted = DateTimeOffset.UtcNow.AddHours(-8)
            });
        }
        site.Mode = Page.Ready;
        using (var resumed = new Workspace(folder))
        {
            resumed.Notify += (_, _) => alerts++;
            resumed.Start();
            var clock = Stopwatch.StartNew();
            while (resumed.IsBusy(widget.Id))
            {
                if (clock.Elapsed.TotalSeconds > 45)
                    throw new Exception("recovery took too long");
                await Task.Delay(100);
            }
            var state = resumed.Last(widget.Id);
            if (state.Last?.Reading.Text != "17" || alerts != 1 || state.Error != "" || state.MissedFrom == null || state.MissedUntil == null)
                throw new Exception("failed to recover after a gap: " + state.Error);
            await resumed.RefreshOne(widget);
            if (alerts != 1 || resumed.Store.History(widget.Id).Count != 1)
                throw new Exception("replayed alert");
            var entry = resumed.Store.History(widget.Id)[0];
            if (entry.Before != "12" || entry.After != "17")
                throw new Exception("bad change history");
            var paused = widget with { Id = Guid.NewGuid(), Paused = true };
            var manual = widget with { Id = Guid.NewGuid(), ManualOnly = true };
            resumed.AddOrEdit(paused);
            resumed.AddOrEdit(manual);
            var previous = resumed.Last(widget.Id).Attempted;
            var interrupted = resumed.RefreshOne(widget);
            resumed.Resume();
            await interrupted;
            clock.Restart();
            while (resumed.IsBusy(widget.Id))
            {
                if (clock.Elapsed.TotalSeconds > 45)
                    throw new Exception("resume did not finish");
                await Task.Delay(100);
            }
            if (resumed.Last(widget.Id).Attempted <= previous || resumed.Last(widget.Id).Error != "" ||
                resumed.Last(paused.Id).Attempted != null || resumed.Last(manual.Id).Attempted != null || alerts != 1)
                throw new Exception("resume refreshed the wrong widgets");
            var count = resumed.Renderer.Navigations;
            var cancelled = await resumed.Renderer.RefreshPage([widget], _ => false);
            if (cancelled.Length != 0 || resumed.Renderer.Navigations != count)
                throw new Exception("cancelled batch started a navigation");
            var twin = widget with { Id = Guid.NewGuid() };
            resumed.AddOrEdit(twin);
            var captures = resumed.Renderer.Captures;
            var shared = resumed.RefreshVisible();
            resumed.AddOrEdit(twin with { Paused = true });
            await shared;
            if (resumed.Renderer.Captures != captures + 1 || resumed.Last(twin.Id).Attempted != null)
                throw new Exception("Individual cancellation dropped a shared read or overwrote a paused widget");
            site.Mode = Page.Duplicate;
            await resumed.RefreshOne(widget);
            if (resumed.Find(widget.Id)!.Target.CanRefresh || resumed.Last(widget.Id).Last?.Reading.Text != "17")
                throw new Exception("ambiguous result replaced the original");
            count = resumed.Renderer.Navigations;
            site.Mode = Page.Ready;
            resumed.AddOrEdit(widget with { Name = "stale editor" });
            await resumed.RefreshOne(widget);
            if (resumed.Renderer.Navigations != count || resumed.Store.History(widget.Id).Count != 1 || alerts != 1)
                throw new Exception("ambiguity was cleared without reselection");
            var direct = resumed.Find(widget.Id)!;
            var manualReading = state.Last! with
            {
                Time = DateTimeOffset.UtcNow,
                Reading = state.Last!.Reading with { Text = "18" }
            };
            resumed.AddOrEdit(direct, manualReading);
            if (resumed.Last(widget.Id).Last?.Reading.Text != "18" || !resumed.Find(widget.Id)!.DirectOnly ||
                resumed.Store.History(widget.Id).Count != 2 || alerts != 2)
                throw new Exception("explicit direct update was not preserved");
            resumed.AddOrEdit(widget, state.Last, reset: true);
            if (resumed.Find(widget.Id)!.DirectOnly || alerts != 2)
                throw new Exception("explicit reselection did not reset the baseline");
            site.Mode = Page.SignIn;
            await resumed.RefreshOne(widget);
            if (resumed.Last(widget.Id).FailureKind != ErrorKind.AuthRequired)
                throw new Exception("auth failure kind not recorded");
            site.Mode = Page.Ready;
            await resumed.RefreshSiteAuthFailures(site.Address);
            if (resumed.Last(widget.Id).Error != "" || resumed.Last(widget.Id).FailureKind != ErrorKind.None)
                throw new Exception("site auth recovery did not refresh widget");
            site.Mode = Page.Unavailable;
            await resumed.RefreshOne(widget);
            if (resumed.Last(widget.Id).NetworkFailures != 1)
                throw new Exception("expected transient failure backoff");
            site.Mode = Page.Ready;
            resumed.OnNetworkAvailable();
            clock.Restart();
            while (resumed.IsBusy(widget.Id))
            {
                if (clock.Elapsed.TotalSeconds > 30)
                    throw new Exception("network restore refresh timed out");
                await Task.Delay(100);
            }
            if (resumed.Last(widget.Id).Error != "" || resumed.Last(widget.Id).NetworkFailures != 0)
                throw new Exception("network restore did not clear backoff");
            bool netUp = false;
            var wakeTask = resumed.ResumeAfterWake(() => netUp, maxWaitMs: 900, settleMs: 60);
            await Task.Delay(150);
            netUp = true;
            await wakeTask;
            clock.Restart();
            while (resumed.IsBusy(widget.Id))
            {
                if (clock.Elapsed.TotalSeconds > 30)
                    throw new Exception("wake refresh timed out");
                await Task.Delay(100);
            }
            if (resumed.Last(widget.Id).Error != "" || !resumed.Diagnostics.Snapshot().Any(e => e.Category == "power" && e.Code == "wake_resume"))
                throw new Exception("wake recovery or diagnostic event missing");
            site.Mode = Page.HiddenSignIn;
            await resumed.RefreshOne(widget);
            if (resumed.Last(widget.Id).Error != "" || resumed.Last(widget.Id).Last?.Reading.Text != "42")
                throw new Exception("offscreen or transparent password input caused false auth failure: " + resumed.Last(widget.Id).Error);
            bool onBattery = false;
            resumed.BatteryProbe = () => onBattery;
            resumed.Configure(resumed.Options with { Battery = BatteryPolicy.PauseOnBattery });
            onBattery = true;
            resumed.OnPowerStatusChanged();
            if (!resumed.BatteryPaused || resumed.Next(widget) != null ||
                !resumed.Diagnostics.Snapshot().Any(e => e.Category == "power" && e.Code == "battery_paused"))
                throw new Exception("power status change to battery pause did not take effect");
            onBattery = false;
            resumed.OnPowerStatusChanged();
            if (resumed.BatteryPaused || !resumed.Diagnostics.Snapshot().Any(e => e.Category == "power" && e.Code == "ac_power"))
                throw new Exception("power status change back to AC did not restore scheduling");
            // Lightweight read-only JSON & RSS feed widgets: blocked on private IP by default, zero WebView2 when enabled.
            site.Mode = Page.JsonFeed;
            var navsBeforeFeed = resumed.Renderer.Navigations;
            var jsonWidget = new Widget
            {
                Name = "Local JSON",
                Url = site.Address,
                Source = SourceKind.Json,
                Feed = new FeedSource { Pointer = "/metrics/seats" },
                Target = new Anchor { Tag = "json", Kind = "value", AutoEligible = true, Attrs = new() { ["id"] = "json-feed" } },
                Compact = true
            };
            resumed.AddOrEdit(jsonWidget);
            await resumed.RefreshOne(jsonWidget);
            if (!resumed.Last(jsonWidget.Id).Error.Contains("차단") || resumed.Renderer.Navigations != navsBeforeFeed)
                throw new Exception("private JSON feed should be blocked by default without starting WebView2");
            resumed.Configure(resumed.Options with { AllowPrivateFeeds = true });
            await resumed.RefreshOne(jsonWidget);
            if (resumed.Last(jsonWidget.Id).Error != "" || resumed.Last(jsonWidget.Id).Last?.Reading.Text != "27" ||
                resumed.Renderer.Navigations != navsBeforeFeed ||
                resumed.Store.QueryMetrics(jsonWidget.Id, DateTimeOffset.UtcNow.AddMinutes(-5)).Count != 1)
                throw new Exception("opt-in private JSON feed refresh or metric recording failed: " + resumed.Last(jsonWidget.Id).Error);
            site.Mode = Page.RssFeed;
            var rssWidget = new Widget
            {
                Name = "Local RSS",
                Url = site.Address,
                Source = SourceKind.Feed,
                Target = new Anchor { Tag = "feed", Kind = "list", AutoEligible = true, Headers = ["제목", "시각"], Attrs = new() { ["id"] = "rss-feed" } },
                Compact = true
            };
            resumed.AddOrEdit(rssWidget);
            await resumed.RefreshOne(rssWidget);
            if (resumed.Last(rssWidget.Id).Error != "" || resumed.Last(rssWidget.Id).Last?.Reading.Rows.FirstOrDefault()?[0] != "Notice 1" ||
                resumed.Renderer.Navigations != navsBeforeFeed || resumed.Feeds.Refreshes < 3)
                throw new Exception("RSS feed refresh failed: " + resumed.Last(rssWidget.Id).Error);
            resumed.Delete(jsonWidget.Id);
            resumed.Purge(jsonWidget.Id);
            resumed.Delete(rssWidget.Id);
            resumed.Purge(rssWidget.Id);
            // Rapid layout edits coalesce through RecoveryCoordinator and flush on Dispose.
            for (int step = 0; step < 5; step++)
                resumed.Layout(widget.Id, resumed.Find(widget.Id)!.Layout with { X = 100 + step * 10 });
        }
        using (var afterDispose = new Workspace(folder))
        {
            if (afterDispose.Find(widget.Id)?.Layout.X != 140)
                throw new Exception("final layout was not persisted");
            var backups = Directory.GetFiles(afterDispose.Recovery.DirectoryPath, "*.lensbackup")
                .Select(path => afterDispose.Store.PreviewBackup(File.ReadAllBytes(path)))
                .ToArray();
            if (!backups.Any(b => b.Widgets.FirstOrDefault(w => w.Id == widget.Id)?.Layout.X == 140))
                throw new Exception("coalesced recovery backup did not flush latest layout on dispose");
        }
        Console.WriteLine("Late content, background request policy, HTTP and network failures, redirects, sign-in, gap and alert recovery OK");
    }
}
