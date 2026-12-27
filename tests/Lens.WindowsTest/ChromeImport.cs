using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Automation;
using Lens.Core;
using Lens.Desktop;

internal static class ChromeImport
{
    static readonly string Local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    static readonly string Install = Path.Combine(Local, "Programs", "LensWidgets-QA", "app", "Lens.exe");
    static readonly string Data = Path.Combine(Local, "LensWidgets-QA");

    // Find only the app that was launched by this isolated QA native host.
    static Process? InstalledApp() => Process.GetProcessesByName("Lens").SingleOrDefault(p =>
    {
        try
        {
            return string.Equals(p.MainModule?.FileName, Install, StringComparison.OrdinalIgnoreCase);
        }
        catch (InvalidOperationException) { return false; }
        catch (System.ComponentModel.Win32Exception) { return false; }
    });

    static async Task WaitFor(Func<bool> ready, string stage, int timeout = 25, int poll = 120)
    {
        var sw = Stopwatch.StartNew();
        while (!ready())
        {
            if (sw.Elapsed.TotalSeconds > timeout)
                throw new Exception("Chrome import timeout at " + stage);
            await Task.Delay(poll);
        }
    }

    static async Task Invoke(int pid, string window, string button, bool setInterval = false, bool expectManual = false)
    {
        await WaitFor(() =>
        {
            var filter = new PropertyCondition(AutomationElement.ProcessIdProperty, pid);
            var owned = new AndCondition(filter, new PropertyCondition(AutomationElement.NameProperty, window),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Window));
            foreach (AutomationElement root in AutomationElement.RootElement.FindAll(TreeScope.Children, filter))
            {
                // UI Automation presents an owned WPF dialog under the manager.
                var dialog = root.FindFirst(TreeScope.Subtree, owned);
                var item = dialog?.FindFirst(TreeScope.Descendants, new AndCondition(
                    new PropertyCondition(AutomationElement.NameProperty, button),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button)));
                if (item == null || !item.Current.IsEnabled)
                    continue;
                if (expectManual)
                {
                    var mode = dialog!.FindFirst(TreeScope.Descendants, new AndCondition(
                        new PropertyCondition(AutomationElement.NameProperty, "Chrome에서 직접 보낼 때만 갱신"),
                        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.CheckBox)));
                    if (mode == null || mode.Current.IsEnabled ||
                        ((TogglePattern)mode.GetCurrentPattern(TogglePattern.Pattern)).Current.ToggleState != ToggleState.On)
                        return false;
                }
                if (setInterval)
                {
                    var minutes = dialog!.FindFirst(TreeScope.Descendants, new AndCondition(
                        new PropertyCondition(AutomationElement.NameProperty, "갱신 주기"),
                        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit)));
                    if (minutes == null || !minutes.Current.IsEnabled)
                        return false;
                    ((ValuePattern)minutes.GetCurrentPattern(ValuePattern.Pattern)).SetValue("1");
                }
                ((InvokePattern)item.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
                return true;
            }
            return false;
        }, button);
    }

    public static async Task Verify()
    {
        await WaitFor(() => InstalledApp() != null, "native host launch");
        using var app = InstalledApp()!;
        try
        {
            await SaveAndVerify(app);
        }
        finally
        {
            // The installer test created a fresh QA profile. Never leave a modal
            // QA window holding the browser open when an assertion fails.
            if (!app.HasExited && InstalledApp()?.Id == app.Id)
                app.Kill();
        }
    }
    static async Task SaveAndVerify(Process app)
    {
        var db = Path.Combine(Data, "board.sqlite");
        await Invoke(app.Id, "위젯 추가 · lens", "바탕화면에 추가", setInterval: true);
        await WaitFor(() =>
        {
            if (!File.Exists(db))
                return false;
            using var store = new Store(db, new LocalProtection());
            return store.Widgets().Count() == 1;
        }, "first widget");
        await Invoke(app.Id, "위젯 추가 · lens", "바탕화면에 추가", setInterval: true);
        await Invoke(app.Id, "위젯 추가 · lens", "바탕화면에 추가", expectManual: true);
        await WaitFor(() => File.Exists(db) && !Directory.EnumerateFiles(Path.Combine(Data, "inbox"), "*.clip").Any(), "save");
        using (var store = new Store(db, new LocalProtection()))
        {
            var widgets = store.Widgets().ToDictionary(w => new Uri(w.Url).AbsolutePath);
            if (widgets.Count != 3)
                throw new Exception("Incorrect number of imported widgets");
            var restricted = widgets["/manual"];
            if (!restricted.ManualOnly || restricted.Target.CanRefresh || store.Last(restricted.Id).Last?.Reading.Text != "12석")
                throw new Exception("Ambiguous Chrome selection should be direct only");
            foreach (var (path, expected) in new[] { ("/", "12석"), ("/second", "14석") })
            {
                var widget = widgets[path];
                var sample = store.Last(widget.Id).Last!;
                if (widget.Interval != 1 || widget.ManualOnly || new Uri(widget.Url).Host != "127.0.0.1" || widget.Target.Attrs["id"] != "seats" ||
                    sample.Reading.Text != expected || sample.Reading.Clip.Width != 180 || sample.Reading.Clip.Height != 60)
                    throw new Exception("Unexpected Windows import");
                var bitmap = Lens.Desktop.Browser.Images.Bitmap(sample.Image);
                if (bitmap.PixelWidth != 3 * bitmap.PixelHeight)
                    throw new Exception("Uncropped image");
            }
        }
        // Exercise the production timer and WebView2 with the Chrome tabs closed.
        // No refresh button, network interception or clock substitution here.
        await WaitFor(() =>
        {
            using var store = new Store(db, new LocalProtection());
            var widgets = store.Widgets().ToDictionary(w => new Uri(w.Url).AbsolutePath);
            var manual = widgets["/manual"];
            if (store.Last(manual.Id).Last?.Reading.Text != "12석" || store.History(manual.Id).Count != 0)
                throw new Exception("Unrelated replacement was observed");
            foreach (var (path, oldValue, updated) in new[] { ("/", "12석", "13석"), ("/second", "14석", "15석") })
            {
                var id = widgets[path].Id;
                var current = store.Last(id);
                if (current.Error != "")
                    throw new Exception("Refresh after closing Chrome tab: " + current.Error);
                if (current.Last?.Reading.Text != updated)
                    return false;
                var change = store.History(id).Single();
                if (change.Before != oldValue || change.After != updated)
                    throw new Exception("Incorrect change after automatic refresh");
            }
            return true;
        }, "automatic refresh with both Chrome tabs closed", timeout: 105, poll: 1000);
        Console.WriteLine("Both Chrome selections refreshed automatically and produced exactly one change per widget");
        await Invoke(app.Id, "lens", "설정");
        await Invoke(app.Id, "lens", "lens 종료");
        await app.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        if (app.ExitCode != 0)
            throw new Exception("QA app shutdown");
        Console.WriteLine("Windows Chrome extension, native host, app preview, DPAPI observation and clean exit OK");
    }
}
