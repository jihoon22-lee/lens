using System.Windows.Threading;
using Lens.Desktop.Browser;

namespace Lens.Desktop;

// UI-thread ownership keeps state, database updates and notifications ordered.
internal sealed class Workspace : IDisposable
{
    public readonly Store Store;
    public readonly Renderer Renderer;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(10) };
    readonly Dictionary<Guid, Widget> widgets = [];
    readonly Dictionary<Guid, Observation> observations = [];
    readonly Dictionary<Guid, long> versions = [];
    readonly HashSet<Guid> busy = [];
    readonly HashSet<Guid> retryAfterResume = [];
    DateTimeOffset lastTick = DateTimeOffset.MinValue;
    public Options Options { get; private set; }
    public event Action<Guid>? Changed;
    public event Action<Widget, History>? Notify;
    public event Action? SettingsChanged;
    bool closed;
    public Workspace(string folder)
    {
        Directory.CreateDirectory(folder);
        Store = new Store(Path.Combine(folder, "board.sqlite"), new LocalProtection());
        Renderer = new Renderer(Path.Combine(folder, "Browser"));
        Options = Store.Settings();
        foreach (var widget in Store.Widgets())
        {
            widget.Check();
            widgets.Add(widget.Id, widget);
            observations.Add(widget.Id, Store.Last(widget.Id));
        }
        timer.Tick += (_, _) => Tick();
    }
    public void Start()
    {
        timer.Start();
        Tick();
    }
    public IEnumerable<Widget> Widgets => widgets.Values;
    public Widget? Find(Guid id) => widgets.GetValueOrDefault(id);
    public Observation Last(Guid id) => observations.GetValueOrDefault(id) ?? new();
    public bool IsBusy(Guid id) => busy.Contains(id);
    public void Configure(Options next)
    {
        Store.Save(next);
        Options = next;
        SettingsChanged?.Invoke();
    }
    void Set(Widget w, Observation? observation = null, History? history = null, bool invalidate = true)
    {
        Store.Save(w, observation, history);
        if (invalidate)
            versions[w.Id] = versions.GetValueOrDefault(w.Id) + 1;
        widgets[w.Id] = w;
        if (observation != null)
            observations[w.Id] = observation;
        if (invalidate)
            PlanNextTick();
        Changed?.Invoke(w.Id);
    }
    public void AddOrEdit(Widget w, Snapshot? initial = null, bool reset = false)
    {
        var old = Last(w.Id);
        // A user editing a rule never receives an alert just for saving.
        if (initial == null)
        {
            if (Find(w.Id) is { } saved && !saved.Target.CanRefresh)
                w = w with { Target = saved.Target, ManualOnly = true };
            Set(w);
            return;
        }
        var result = Comparison.Observe(w, old, initial, Options, reset);
        Set(w, result.Observation, result.Change);
        if (result.Notify && result.Change != null)
            Notify?.Invoke(w, result.Change);
    }
    public void Layout(Guid id, Position position)
    {
        if (Find(id) is { } w && position != w.Layout)
            Set(w with
            {
                Layout = position
            }, invalidate: false);
    }
    public void Delete(Guid id)
    {
        Store.Delete(id);
        widgets.Remove(id);
        observations.Remove(id);
        versions[id] = versions.GetValueOrDefault(id) + 1;
        Changed?.Invoke(id);
    }
    public Guid Duplicate(Widget w)
    {
        var copy = w with
        {
            Id = Guid.NewGuid(),
            Name = w.Name[..Math.Min(170, w.Name.Length)] + " · 복사",
            Layout = w.Layout with
            {
                Placed = false,
                Hidden = false,
                Locked = false,
                PassThrough = false
            }
        };
        Set(copy, Last(w.Id));
        return copy.Id;
    }
    public void Restore(Backup backup)
    {
        Store.Restore(backup);
        Options = backup.Options;
        foreach (var w in backup.Widgets)
        {
            versions[w.Id] = versions.GetValueOrDefault(w.Id) + 1;
            widgets[w.Id] = w;
            observations[w.Id] = Store.Last(w.Id);
            Changed?.Invoke(w.Id);
        }
        SettingsChanged?.Invoke();
        Tick();
    }
    void PlanNextTick()
    {
        if (closed || !timer.IsEnabled)
            return;
        // A constant ten-second tick can add almost ten seconds to every one-minute
        // cycle. Wake near the first due time and keep widgets on a page together.
        var now = DateTimeOffset.UtcNow;
        var next = widgets.Values.Where(w => !busy.Contains(w.Id))
            .Select(w => Schedule.Next(w, Last(w.Id))).Min();
        var delay = next == null ? 10000 : Math.Clamp(Math.Ceiling((next.Value - now).TotalMilliseconds), 200, 10000);
        timer.Interval = TimeSpan.FromMilliseconds(delay);
    }
    void Tick()
    {
        if (closed)
            return;
        var now = DateTimeOffset.UtcNow;
        if (now - lastTick > TimeSpan.FromSeconds(35))
        {
            foreach (var w in widgets.Values.ToArray())
            {
                var state = Last(w.Id);
                var recovered = Schedule.AfterInterruption(w, state, now);
                if (recovered != state)
                {
                    observations[w.Id] = recovered;
                    Changed?.Invoke(w.Id);
                }
            }
        }
        lastTick = now;
        _ = Refresh(widgets.Values.Where(w => Schedule.Next(w, Last(w.Id)) <= now));
        PlanNextTick();
    }
    public void Resume()
    {
        if (closed)
            return;
        var available = widgets.Values.Where(w => !w.DirectOnly && !w.Paused).ToArray();
        var now = DateTimeOffset.UtcNow;
        lastTick = now;
        foreach (var w in available)
        {
            observations[w.Id] = Schedule.AfterInterruption(w, Last(w.Id), now);
            if (!busy.Contains(w.Id))
                continue;
            versions[w.Id] = versions.GetValueOrDefault(w.Id) + 1;
            retryAfterResume.Add(w.Id);
        }
        _ = Refresh(available);
        PlanNextTick();
    }
    public Task RefreshOne(Widget w) => Find(w.Id) is { } latest ? Refresh([latest]) : Task.CompletedTask;
    public Task RefreshVisible() => Refresh(widgets.Values.Where(w => !w.Paused));
    Task Refresh(IEnumerable<Widget> items)
    {
        var due = items.Where(w => !w.DirectOnly && !busy.Contains(w.Id) && widgets.ContainsKey(w.Id)).ToArray();
        return Task.WhenAll(Schedule.Batches(due).Select(batch => RefreshBatch(batch.ToArray())));
    }
    async Task RefreshBatch(Widget[] batch)
    {
        var expected = batch.ToDictionary(w => w.Id, w => versions.GetValueOrDefault(w.Id));
        foreach (var w in batch)
        {
            busy.Add(w.Id);
            Changed?.Invoke(w.Id);
        }
        try
        {
            bool Current(Guid id) => !closed && widgets.ContainsKey(id) && expected[id] == versions.GetValueOrDefault(id);
            var results = await Renderer.RefreshPage(batch, Current);
            if (closed)
                return;
            var completed = DateTimeOffset.UtcNow;
            foreach (var result in results)
            {
                var id = result.Id;
                if (!Current(id) || Find(id) is not { } w)
                    continue;
                var state = Last(id);
                try
                {
                    if (result.Sample is { } good)
                    {
                        var update = Comparison.Observe(w, state, good, Options);
                        Set(w, update.Observation with
                        {
                            Attempted = completed
                        }, update.Change, false);
                        if (update.Notify && update.Change != null)
                            Notify?.Invoke(w, update.Change);
                    }
                    else
                        Set(result.Ambiguous ? w with { Target = w.Target with { AutoEligible = false }, ManualOnly = true } : w, state with
                        {
                            Attempted = completed,
                            Error = result.Error
                        }, invalidate: false);
                }
                catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or IOException or System.Security.Cryptography.CryptographicException)
                {
                    observations[id] = state with
                    {
                        Attempted = DateTimeOffset.UtcNow,
                        Error = "마지막 결과를 저장하지 못했습니다."
                    };
                }
            }
        }
        finally
        {
            foreach (var w in batch)
            {
                busy.Remove(w.Id);
                if (!closed)
                    Changed?.Invoke(w.Id);
            }
            if (!closed && retryAfterResume.Count > 0)
                _ = Refresh(batch.Where(w => retryAfterResume.Remove(w.Id))
                    .Select(w => Find(w.Id)).OfType<Widget>().Where(w => !w.Paused));
            PlanNextTick();
        }
    }
    public static string Time(DateTimeOffset? moment) => moment?.LocalDateTime.ToString("MM.dd HH:mm") ?? "기록 없음";
    public string Status(Widget w)
    {
        var state = Last(w.Id);
        if (IsBusy(w.Id))
            return "갱신 중…";
        if (!w.Target.CanRefresh)
            return "직접 갱신 전용";
        if (w.Paused)
            return "일시정지";
        if (state.Error.Length > 0)
            return "확인 필요";
        if (w.DirectOnly)
            return "Chrome에서 직접 갱신";
        return state.Last == null ? "첫 확인 대기" : Time(state.Last.Time) + " 확인";
    }
    public string Summary(Widget w)
    {
        var state = Last(w.Id);
        var next = Schedule.Next(w, state);
        List<string> rows = [w.Name, new Uri(w.Url).Host, "최근 성공   " + Time(state.Last?.Time)];
        if (next != null)
            rows.Add("다음 갱신   " + (state.Attempted != null ? Time(next) : "곧"));
        if (state.MissedFrom != null)
            rows.Add("관측 공백   " + Time(state.MissedFrom) + " ~ " + Time(state.MissedUntil));
        if (!w.Target.CanRefresh)
            rows.Add("대상을 구분하기 어렵습니다. 자동 갱신하려면 영역을 다시 선택하세요.");
        if (state.Error.Length > 0)
            rows.Add(state.Error);
        return string.Join(Environment.NewLine, rows);
    }
    public void Dispose()
    {
        closed = true;
        timer.Stop();
        Renderer.Dispose();
        Store.Dispose();
    }
}
