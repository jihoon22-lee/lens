using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Windows.Interop;
using Forms = System.Windows.Forms;
using Microsoft.Win32;
using Win = Lens.Desktop.Platform.Windows;
using Lens.Desktop.Views;
using static Lens.Desktop.Views.Ui;

namespace Lens.Desktop;

internal sealed class Shell : IDisposable
{
    readonly Dictionary<Guid, WidgetWindow> windows = [];
    readonly Dictionary<string, GroupBoardWindow> boards = new(StringComparer.Ordinal);
    readonly Forms.NotifyIcon? tray;
    readonly Platform.ToastNotifier? toast;
    readonly Platform.NotificationDispatcher notifier;
    Platform.McpPipeServer? mcpServer;
    Platform.PushIngressServer? pushServer;
    readonly HwndSource? receiver;
    readonly ManagerWindow manager;
    readonly InboxImporter inbox;
    public Workspace Space { get; }
    internal ManagerWindow Manager => manager;
    internal bool IsDisposed => disposed;
    public int Count => windows.Count;
    public bool ShortcutRegistered { get; private set; }
    uint boundModifiers, boundKey;
    bool hidden, peeking, disposed;
    Guid? lastAlert;
    public bool IsHidden => hidden;
    public bool IsPeeking => peeking;
    public string ShortcutText => Win.FormatHotkey(Space.Options.HotkeyModifiers, Space.Options.HotkeyKey);

    internal Shell(string directory, bool system = true)
    {
        hidden = !system;
        Space = new Workspace(directory);
        notifier = new Platform.NotificationDispatcher(Space.Diagnostics);
        inbox = new InboxImporter(this, directory);
        Theme(Space.Options.Theme);
        if (system)
        {
            receiver = new HwndSource(new HwndSourceParameters("lens · hotkey") { WindowStyle = 0, ParentWindow = -3 });
            boundModifiers = Space.Options.HotkeyModifiers;
            boundKey = Space.Options.HotkeyKey;
            ShortcutRegistered = Win.Register(receiver.Handle, boundModifiers, boundKey);
            receiver.AddHook(Messages);
            toast = new Platform.ToastNotifier(action => Application.Current?.Dispatcher.BeginInvoke(() => HandleToastAction(action)));
            toast.EnsureRegistered();
            tray = new Forms.NotifyIcon
            {
                Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!),
                Text = "lens · 내 웹 위젯",
                Visible = true,
                ContextMenuStrip = new Forms.ContextMenuStrip()
            };
            tray.ContextMenuStrip.Items.Add("위젯 관리", null, (_, _) => Manage());
            tray.ContextMenuStrip.Items.Add("위젯 추가", null, (_, _) => Browse(""));
            tray.ContextMenuStrip.Items.Add("모두 갱신", null, (_, _) => _ = Space.RefreshVisible());
            tray.ContextMenuStrip.Items.Add("위젯 모아 보기 / 숨기기", null, (_, _) => ToggleWidgets());
            tray.ContextMenuStrip.Items.Add("오른쪽 사이드바 정렬", null, (_, _) => ArrangeWidgets(grid: false));
            tray.ContextMenuStrip.Items.Add("격자 자동 정렬", null, (_, _) => ArrangeWidgets(grid: true));
            tray.ContextMenuStrip.Items.Add(new Forms.ToolStripSeparator());
            tray.ContextMenuStrip.Items.Add("lens 종료", null, (_, _) => Quit());
            tray.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) Manage(); };
            tray.BalloonTipClicked += (_, _) => History(lastAlert);
            SystemEvents.DisplaySettingsChanged += DisplayChanged;
            SystemEvents.UserPreferenceChanged += PreferenceChanged;
            SystemEvents.PowerModeChanged += PowerChanged;
            NetworkChange.NetworkAvailabilityChanged += NetworkChanged;
        }
        manager = new ManagerWindow(this);
        Space.Notify += AlertUser;
        Space.Changed += Update;
        Space.SettingsChanged += ApplySettings;
    }

    public void Launch(bool trayOnly)
    {
        foreach (var w in Space.Widgets.ToArray())
            Update(w.Id);
        SyncBoards();
        if (!trayOnly || Count == 0)
            Manage();
        SyncBackgroundServers();
        Space.Start();
        Application.Current.Dispatcher.BeginInvoke(ProcessInbox);
    }

    sealed class WorkspaceMcpView(Workspace space) : IMcpReadView
    {
        public IReadOnlyList<McpWidgetSummary> ExposedWidgets(string? group = null, bool issuesOnly = false) =>
            space.ExposedMcpWidgets(group, issuesOnly);
        public McpWidgetLatest? GetLatest(Guid id) => space.GetMcpLatest(id);
        public McpWidgetTrend? GetTrend(Guid id, string range) => space.GetMcpTrend(id, range);
        public McpWidgetChanges? GetChanges(Guid id, int limit) => space.GetMcpChanges(id, limit);
    }

    void SyncBackgroundServers()
    {
        if (disposed)
            return;
        if (Space.Options.McpEnabled && mcpServer == null)
            mcpServer = new Platform.McpPipeServer(new WorkspaceMcpView(Space), Space.Diagnostics);
        else if (!Space.Options.McpEnabled && mcpServer != null)
        {
            mcpServer.Dispose();
            mcpServer = null;
        }

        if (Space.Options.PushEnabled && pushServer == null)
        {
            pushServer = new Platform.PushIngressServer(Space.Options.PushHttpPort, Space.Diagnostics, (wid, token, payload) =>
            {
                var dispatcher = Application.Current?.Dispatcher;
                if (dispatcher == null)
                    return new(false, 503, "shutting down");
                return dispatcher.Invoke(() => Space.IngestPush(wid, token, payload));
            });
        }
        else if (!Space.Options.PushEnabled && pushServer != null)
        {
            pushServer.Dispose();
            pushServer = null;
        }
    }

    public IEnumerable<nint> Neighbors(Guid except, nint exceptHandle = 0) =>
        windows.Values.Where(w => w.WidgetId != except && w.IsVisible).Select(Win.Handle)
            .Concat(boards.Values.Where(b => b.IsVisible).Select(Win.Handle))
            .Where(h => h != 0 && h != exceptHandle);
    public void Manage()
    {
        if (disposed)
            return;
        if (!manager.IsVisible)
            manager.Show();
        if (manager.WindowState == WindowState.Minimized)
            manager.WindowState = WindowState.Normal;
        manager.Activate();
    }
    public void Browse(string url, Widget? w = null, bool reselect = false)
    {
        Manage();
        var browser = new BrowserWindow(Space, url, w, w != null, reselect, created => Added(created)) { Owner = manager };
        browser.ShowDialog();
        if (browser.SavedId is { } saved && w == null && !browser.NotifiedAdded)
            Added(saved);
        else if (w != null && !reselect)
            _ = Space.RefreshSiteAuthFailures(browser.VisitedUrl ?? w.Url);
    }
    internal void ConfirmAdded(Guid id) => Added(id);
    void Added(Guid id)
    {
        if (Space.Find(id) is not { } created)
            return;
        if (hidden)
            ShowWidgets(true);
        manager.ConfirmAdded(created);
    }
    public void AddFeed()
    {
        Manage();
        var wizard = new FeedWizardWindow(Space) { Owner = manager };
        if (wizard.ShowDialog() == true && wizard.SavedId is { } saved)
            Added(saved);
    }
    public void Edit(Guid id)
    {
        if (Space.Find(id) is not { } w)
            return;
        Manage();
        new EditorWindow(Space, w) { Owner = manager }.ShowDialog();
    }
    public void OpenSource(Guid id)
    {
        if (Space.Find(id) is not { } w)
            return;
        if (w.Source != SourceKind.Web)
        {
            Edit(id);
            return;
        }
        Browse(w.Url, w);
    }
    public void History(Guid? id = null)
    {
        Manage();
        manager.ShowHistory(id);
    }
    public void Trend(Guid id)
    {
        if (Space.Find(id) is not { } w)
            return;
        Manage();
        new TrendWindow(Space, w) { Owner = manager }.ShowDialog();
    }
    public void Refresh(Guid id)
    {
        if (Space.Find(id) is not { } w)
            return;
        if (w.DirectOnly)
        {
            Manage();
            if (Ask(manager, "Chrome에서 확장 버튼으로 같은 영역을 다시 보내세요. 지금 기본 브라우저에서 원본을 열까요?"))
                Process.Start(new ProcessStartInfo(w.Url) { UseShellExecute = true });
        }
        else
            _ = Space.RefreshOne(w);
    }

    void Update(Guid id)
    {
        if (disposed)
            return;
        if (Space.Find(id) is not { } w)
        {
            if (windows.Remove(id, out var removed))
                removed.Destroy();
        }
        else
        {
            if (!windows.TryGetValue(id, out var view))
                windows[id] = view = new WidgetWindow(this, w);
            view.Reveal(!hidden && !Space.IsDocked(w));
        }
        SyncBoards();
        manager.ScheduleRefresh(id);
    }

    void SyncBoards(bool peek = false)
    {
        if (disposed)
            return;
        var activeDocked = Space.Options.DockedGroups
            .Where(g => Space.Widgets.Any(w => w.Group == g))
            .ToHashSet(StringComparer.Ordinal);
        foreach (var stale in boards.Keys.Where(g => !activeDocked.Contains(g)).ToArray())
        {
            if (boards.Remove(stale, out var board))
                board.Destroy();
        }
        foreach (var group in activeDocked)
        {
            if (!boards.TryGetValue(group, out var board))
                boards[group] = board = new GroupBoardWindow(this, group);
            board.Reveal(!hidden, peek);
        }
    }

    public void ShowWidgets(bool peek)
    {
        hidden = false;
        peeking = peek;
        foreach (var win in windows.Values)
            win.Reveal(true, peek);
        SyncBoards(peek);
        manager.ScheduleRefresh();
    }
    public void ToggleWidgets()
    {
        if (hidden || !peeking)
            ShowWidgets(true);
        else
        {
            hidden = true;
            peeking = false;
            foreach (var win in windows.Values)
                win.Reveal(false);
            foreach (var board in boards.Values)
                board.Reveal(false);
            manager.ScheduleRefresh();
        }
    }
    public void ResetPlacement()
    {
        hidden = false;
        peeking = false;
        var batch = new List<(Guid Id, Position Position)>();
        int i = 0;
        foreach (var w in Space.Widgets.ToArray())
        {
            var p = w.Layout with
            {
                X = 34 + (i % 6) * 36,
                Y = 40 + (i % 7) * 46,
                Dpi = 96,
                Width = 350,
                Height = 210,
                Placed = true,
                Hidden = false,
                PassThrough = false,
                Locked = false,
                Opacity = 1,
                Zoom = 1,
                Top = false,
                MonitorLayouts = null
            };
            batch.Add((w.Id, p));
            i++;
        }
        Space.UpdateLayoutsBatch(batch);
        foreach (var (id, _) in batch)
            if (windows.TryGetValue(id, out var win))
                win.Relocate(temporary: false);
    }

    public void ArrangeWidgets(bool grid, string? groupOnly = null)
    {
        hidden = false;
        peeking = false;
        var targets = Space.Widgets
            .Where(w => groupOnly == null ? !Space.Hidden(w) : w.Group == groupOnly)
            .ToArray();
        if (targets.Length == 0)
            return;
        var screen = Forms.Screen.PrimaryScreen ?? Forms.Screen.AllScreens[0];
        var dpi = windows.TryGetValue(targets[0].Id, out var sampleWin) ? Math.Max(96, Win.Measure(Win.Handle(sampleWin), targets[0].Layout).Dpi) : 96;
        var plan = grid
            ? LayoutPresets.ArrangeGrid(targets, screen.WorkingArea, dpi)
            : LayoutPresets.ArrangeSidebar(targets, screen.WorkingArea, dpi);
        var topology = Win.MonitorSignature();
        var batch = plan.Select(pair => (pair.Key, pair.Value.RememberTopology(topology))).ToArray();
        Space.UpdateLayoutsBatch(batch);
        foreach (var (id, _) in batch)
        {
            if (windows.TryGetValue(id, out var win))
            {
                win.Reveal(true, true);
                win.Relocate(temporary: true);
            }
        }
        manager.ScheduleRefresh();
    }

    public void ApplyPreset(string name)
    {
        var preset = Space.Options.Presets.FirstOrDefault(p => p.Name.Equals(name, StringComparison.Ordinal));
        if (preset == null)
            return;
        hidden = false;
        peeking = false;
        var map = preset.Items.ToDictionary(i => i.WidgetId);
        var topology = Win.MonitorSignature();
        var batch = new List<(Guid Id, Position Position)>();
        foreach (var w in Space.Widgets.ToArray())
        {
            if (!map.TryGetValue(w.Id, out var p))
                continue;
            var next = (w.Layout with
            {
                Placed = true,
                X = p.X,
                Y = p.Y,
                Width = p.Width,
                Height = p.Height,
                Dpi = p.Dpi,
                Hidden = p.Hidden,
                Top = p.Top,
                Opacity = p.Opacity
            }).RememberTopology(topology);
            batch.Add((w.Id, next));
        }
        Space.UpdateLayoutsBatch(batch);
        foreach (var (id, next) in batch)
        {
            if (windows.TryGetValue(id, out var win))
            {
                win.Reveal(!next.Hidden, !next.Hidden);
                if (!next.Hidden)
                    win.Relocate(temporary: true);
            }
        }
        manager.ScheduleRefresh();
    }

    public ContextMenu Actions(Widget w) => WidgetMenuBuilder.Build(this, w);

    nint Messages(nint h, int msg, nint w, nint l, ref bool handled)
    {
        if (msg == 0x312 && w == Win.Shortcut)
        {
            ToggleWidgets();
            handled = true;
        }
        return 0;
    }
    void HandleToastAction(Platform.ToastAction action)
    {
        if (disposed)
            return;
        switch (action.Verb)
        {
            case Platform.ToastVerb.History:
                History(action.WidgetId);
                break;
            case Platform.ToastVerb.Source:
                OpenSource(action.WidgetId);
                break;
            case Platform.ToastVerb.MuteHour:
                Space.Mute(action.WidgetId, TimeSpan.FromHours(1));
                break;
        }
    }
    void AlertUser(Widget widget, string after)
    {
        lastAlert = widget.Id;
        mcpServer?.NotifyResourceUpdated(widget.Id);
        if (widget.Rule.ChannelIds is { Length: > 0 } channelIds && Space.Options.NotificationChannels.Length > 0)
        {
            var host = McpProtocolHandler.SafeHost(widget.Url, widget.Source);
            var msg = new NotificationMessage(
                widget.Id,
                widget.Name,
                host,
                after,
                widget.Rule.Mode.ToString(),
                widget.Rule.Priority == AlertPriority.Silent,
                DateTimeOffset.UtcNow);
            foreach (var ch in Space.Options.NotificationChannels)
            {
                if (ch.Enabled && channelIds.Contains(ch.Id))
                    notifier.Enqueue(ch, msg);
            }
        }
        if (toast != null && toast.Show(widget, after))
            return;
        if (tray == null)
            return;
        tray.BalloonTipTitle = "lens · " + widget.Name[..Math.Min(54, widget.Name.Length)];
        tray.BalloonTipText = widget.Target.Kind == "area" ? "관심 영역이 달라졌습니다." : after.Length == 0 ?
            "표시 내용이 바뀌었습니다." : after[..Math.Min(after.Length, 158)];
        tray.ShowBalloonTip(4500);
    }
    void DisplayChanged(object? sender, EventArgs e) => Application.Current?.Dispatcher.BeginInvoke(() => Relocate(temporary: true));
    void PowerChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume)
            Application.Current?.Dispatcher.BeginInvoke(() => _ = Space.ResumeAfterWake());
        else if (e.Mode == PowerModes.StatusChange)
            Application.Current?.Dispatcher.BeginInvoke(Space.OnPowerStatusChanged);
    }
    void NetworkChanged(object? sender, NetworkAvailabilityEventArgs e)
    {
        if (e.IsAvailable)
            Application.Current?.Dispatcher.BeginInvoke(Space.OnNetworkAvailable);
    }
    public void Relocate(bool temporary = false)
    {
        foreach (var win in windows.Values)
            win.Relocate(temporary);
        foreach (var board in boards.Values)
            board.Relocate();
    }
    void PreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (Space.Options.Theme == "system")
            Application.Current?.Dispatcher.BeginInvoke(ApplySettings);
    }
    void ApplySettings()
    {
        if (disposed)
            return;
        Theme(Space.Options.Theme);
        Win.TitleBar(manager);
        if (receiver != null && (boundModifiers != Space.Options.HotkeyModifiers || boundKey != Space.Options.HotkeyKey))
        {
            if (ShortcutRegistered)
                Win.Unregister(receiver.Handle);
            boundModifiers = Space.Options.HotkeyModifiers;
            boundKey = Space.Options.HotkeyKey;
            ShortcutRegistered = Win.Register(receiver.Handle, boundModifiers, boundKey);
        }
        foreach (var win in windows.Values)
            win.Apply(true);
        SyncBoards();
        SyncBackgroundServers();
        manager.ScheduleRefresh();
    }

    public void ProcessInbox() => inbox.Process();

    public void Quit()
    {
        Dispose();
        Application.Current.Shutdown();
    }
    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        if (receiver != null)
        {
            SystemEvents.DisplaySettingsChanged -= DisplayChanged;
            SystemEvents.UserPreferenceChanged -= PreferenceChanged;
            SystemEvents.PowerModeChanged -= PowerChanged;
            NetworkChange.NetworkAvailabilityChanged -= NetworkChanged;
            if (ShortcutRegistered)
                Win.Unregister(receiver.Handle);
            receiver.Dispose();
        }
        toast?.Dispose();
        mcpServer?.Dispose();
        pushServer?.Dispose();
        notifier.Dispose();
        if (tray != null)
        {
            tray.Visible = false;
            tray.ContextMenuStrip?.Dispose();
            tray.Icon?.Dispose();
            tray.Dispose();
        }
        foreach (var board in boards.Values)
            board.Destroy();
        boards.Clear();
        foreach (var widget in windows.Values)
            widget.Destroy();
        windows.Clear();
        manager.Destroy();
        Space.Dispose();
    }
}
