using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Windows.Interop;
using Forms = System.Windows.Forms;
using Microsoft.Win32;
using Win = Lens.Desktop.Platform.Windows;
using Lens.Desktop.Browser;
using Lens.Desktop.Views;
using static Lens.Desktop.Views.Ui;

namespace Lens.Desktop;

internal sealed class Shell : IDisposable
{
    readonly string folder;
    readonly Dictionary<Guid, WidgetWindow> windows = [];
    readonly Dictionary<string, GroupBoardWindow> boards = new(StringComparer.Ordinal);
    readonly Forms.NotifyIcon? tray;
    readonly Platform.ToastNotifier? toast;
    readonly HwndSource? receiver;
    readonly ManagerWindow manager;
    public Workspace Space { get; }
    public int Count => windows.Count;
    public bool ShortcutRegistered { get; private set; }
    uint boundModifiers, boundKey;
    bool hidden, peeking, editingInbox, inboxQueued, disposed;
    Guid? lastAlert;
    public bool IsHidden => hidden;
    public bool IsPeeking => peeking;
    public string ShortcutText => Win.FormatHotkey(Space.Options.HotkeyModifiers, Space.Options.HotkeyKey);

    internal Shell(string directory, bool system = true)
    {
        hidden = !system;
        folder = directory;
        Space = new Workspace(directory);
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
        Space.Start();
        Application.Current.Dispatcher.BeginInvoke(ProcessInbox);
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

    public ContextMenu Actions(Widget w)
    {
        var id = w.Id;
        var menu = new ContextMenu { FontSize = 13 };
        bool compact = w.Compact && w.Target.Kind != "area";
        MenuItem Add(string text, Action action, bool? flag = null, MenuItem? parent = null)
        {
            var item = new MenuItem { Header = text, IsChecked = flag ?? false, IsCheckable = flag != null };
            item.Click += (_, e) => { if (ReferenceEquals(e.Source, item)) action(); };
            if (parent != null)
                parent.Items.Add(item);
            else
                menu.Items.Add(item);
            return item;
        }
        void Layout(Func<Position, Position> change)
        {
            if (Space.Find(id) is { } item)
                Space.Layout(id, change(item.Layout));
        }
        void EditState(Func<Widget, Widget> change)
        {
            if (Space.Find(id) is { } item)
                Space.AddOrEdit(change(item));
        }
        if (w.Source == SourceKind.Web)
            Add("원본 위치 열기", () => OpenSource(id));
        Add("위젯 설정", () => Edit(id));
        if (w.Source == SourceKind.Web && w.Target.Kind != "area")
            Add(compact ? "원본 모양으로 보기" : "간결하게 보기", () => EditState(x => x with { Compact = !compact }));
        Add("변경 기록", () => History(id));
        if (w.Target.Kind == "value" || w.Rule.HasCellTarget)
            Add("추이 분석 (90일)", () => Trend(id));
        Add(w.DirectOnly ? "Chrome에서 갱신" : "지금 갱신", () => Refresh(id));
        if (!w.DirectOnly)
            Add(w.Paused ? "자동 갱신 재개" : "자동 갱신 일시정지", () => EditState(x => x with { Paused = !x.Paused }));
        menu.Items.Add(new Separator());
        Add(w.Layout.Hidden ? "위젯 표시" : "위젯 숨기기", () => Layout(p => p with { Hidden = !p.Hidden }));
        Add("항상 위", () => Layout(p => p with { Top = !p.Top }), w.Layout.Top);
        Add("배치 잠금", () => Layout(p => p with { Locked = !p.Locked }), w.Layout.Locked);
        if (!compact && w.Source == SourceKind.Web)
            Add("제목바 표시", () => EditState(x => x with { Style = x.Style with { ShowHeader = !x.Style.ShowHeader } }), w.Style.ShowHeader);
        if (w.Target.Kind == "area")
            Add("비율 유지", () => EditState(x => x with { Style = x.Style with { LockAspect = !x.Style.LockAspect } }), w.Style.LockAspect);
        Add("마우스 클릭 통과", () =>
        {
            if (!w.Layout.PassThrough)
            {
                Manage();
                if (!Ask(manager, "위젯을 클릭해도 아래 창으로 전달됩니다. 관리 화면의 더 보기에서 해제할 수 있습니다. 켤까요?"))
                    return;
            }
            Layout(p => p with { PassThrough = !p.PassThrough });
        }, w.Layout.PassThrough);
        var opacity = Add("불투명도", () => { });
        foreach (var f in new[] { 1.0, 0.9, 0.75, 0.55, 0.35 })
            Add($"{f:P0}", () => Layout(p => p with { Opacity = f }), Math.Abs(w.Layout.Opacity - f) < 0.001, opacity);
        if (!compact && w.Source == SourceKind.Web)
        {
            var z = Add("확대 · 축소", () => { });
            foreach (var f in new[] { 0.5, 0.75, 1, 1.25, 1.5, 2, 3, 4 })
                Add($"{f:P0}", () => Layout(p => p with { Zoom = f }), Math.Abs(w.Layout.Zoom - f) < 0.001, z);
        }
        menu.Items.Add(new Separator());
        if (w.Source == SourceKind.Web)
            Add("영역 다시 선택", () => Browse(w.Url, w, true));
        Add("위젯 복제", () => { if (Space.Find(id) is { } source) Added(Space.Duplicate(source)); });
        Add("위젯 삭제…", () =>
        {
            Manage();
            if (Ask(manager, "‘" + w.Name + "’ 위젯을 휴지통으로 옮길까요? 갱신이 중단되고 기록과 배치는 보존됩니다.", danger: true, confirmLabel: "휴지통으로 이동"))
            {
                Space.Delete(w.Id);
                manager.ShowUndo(w);
            }
        });
        return menu;
    }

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
        manager.ScheduleRefresh();
    }

    public void ProcessInbox()
    {
        var dir = Path.Combine(folder, "inbox");
        if (disposed || !Directory.Exists(dir))
            return;
        if (editingInbox)
        {
            inboxQueued = true;
            return;
        }
        editingInbox = true;
        try
        {
            foreach (string file in Directory.EnumerateFiles(dir, "*.clip").OrderBy(File.GetCreationTimeUtc))
            {
                try
                {
                    if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "N", out _))
                        continue;
                    if (new FileInfo(file).Length > 12 * 1024 * 1024)
                        throw new InvalidDataException();
                    var json = new LocalProtection().Open(File.ReadAllBytes(file));
                    var clip = JsonSerializer.Deserialize<ImportClip>(json, Wire.Json);
                    if (clip?.Valid() != true)
                        throw new InvalidDataException();
                    var sample = Images.Make(clip.Reading, clip.Image);
                    Manage();
                    var matches = Space.Widgets.Where(w => w.Url == clip.Url && w.DirectOnly && w.Target.Kind == clip.Anchor.Kind).ToList();
                    var editor = matches.Count == 0 ? null : new ImportChoice(matches, clip, sample) { Owner = manager };
                    if (editor == null || editor.ShowDialog() == true)
                    {
                        var edit = editor?.Update;
                        if (EditorWindow.Preview(manager, Space, clip.Url, clip.CheckedTarget, sample, edit, true, edit != null) is { } saved && edit == null)
                            Added(saved);
                    }
                    File.Delete(file);
                }
                catch (Exception)
                {
                    // Quarantine only a recognized inbox file. Never loop an unreadable
                    // item through the editor on every subsequent app start.
                    try
                    {
                        if (File.Exists(file))
                            File.Move(file, file + ".unreadable");
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                    Warn(manager, "전송된 조각을 열 수 없습니다. Chrome에서 다시 선택하세요.");
                }
            }
        }
        finally
        {
            editingInbox = false;
            if (inboxQueued && !disposed)
            {
                inboxQueued = false;
                Application.Current.Dispatcher.BeginInvoke(ProcessInbox);
            }
        }
    }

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
