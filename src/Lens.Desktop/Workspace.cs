using System.Net.NetworkInformation;
using System.Windows.Threading;
using Lens.Desktop.Ai;
using Lens.Desktop.Browser;

namespace Lens.Desktop;

// UI-thread ownership keeps state, database updates and notifications ordered.
internal sealed class Workspace : IDisposable
{
    public readonly Store Store;
    public readonly Renderer Renderer;
    public readonly FeedFetcher Feeds;
    public readonly RecoveryFiles Recovery;
    public readonly DiagnosticLog Diagnostics = new();
    readonly LocalLlmClient localLlm = new();
    internal readonly RecoveryCoordinator RecoveryQueue;
    internal Func<bool>? BatteryProbe { get; set; }
    CancellationTokenSource? wakeWait;
    string upgradeRecoveryWarning = "";
    public string RecoveryWarning => upgradeRecoveryWarning.Length > 0 ? upgradeRecoveryWarning : RecoveryQueue.Warning;
    bool lastBatteryPaused;
    int lastIntervalScale = 1;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(10) };
    const int MaxCachedImages = 16;
    readonly Dictionary<Guid, Widget> widgets = [];
    readonly Dictionary<Guid, Widget> trash = [];
    readonly Dictionary<Guid, Observation> observations = [];
    readonly Dictionary<Guid, (string Hash, byte[] Bytes)> imageCache = [];
    readonly LinkedList<Guid> imageLru = [];
    readonly Dictionary<Guid, long> versions = [];
    readonly HashSet<Guid> busy = [];
    readonly Dictionary<Guid, CancellationTokenSource> pending = [];
    readonly HashSet<Guid> retryAfterResume = [];
    readonly Dictionary<Guid, int> targetFailureStreak = [];
    readonly Dictionary<Guid, HealingProposal> healingProposals = [];
    readonly Dictionary<Guid, byte[]> pushTokenHashes = [];
    readonly HashSet<Guid> activeAnomalies = [];
    readonly PushRateLimiter pushLimiter = new();
    DateTimeOffset lastTick = DateTimeOffset.MinValue;
    public Options Options { get; private set; }
    public event Action<Guid>? Changed;
    public event Action<Widget, string>? Notify;
    public event Action? SettingsChanged;
    bool closed;
    public Workspace(string folder)
    {
        Directory.CreateDirectory(folder);
        Recovery = new RecoveryFiles(folder);
        Store = new Store(Path.Combine(folder, "board.sqlite"), new LocalProtection());
        RecoveryQueue = new RecoveryCoordinator((o, w) => Store.Export(o, w), Recovery.Save, Diagnostics);
        Renderer = new Renderer(Path.Combine(folder, "Browser"), Diagnostics);
        Feeds = new FeedFetcher(Diagnostics);
        Options = Store.Settings();
        lastBatteryPaused = BatteryPaused;
        lastIntervalScale = IntervalScale;
        foreach (var widget in Store.Widgets())
        {
            widget.Check();
            if (widget.RemovedAt != null)
            {
                trash.Add(widget.Id, widget);
                continue;
            }
            widgets.Add(widget.Id, widget);
            var loaded = Store.Last(widget.Id, includeImage: false);
            observations.Add(widget.Id, Paused(widget) ? loaded with { Pending = null } : loaded);
        }
        foreach (var (pid, proposal) in Store.LoadHealingProposals())
        {
            if (widgets.ContainsKey(pid))
                healingProposals[pid] = proposal;
        }
        foreach (var (wid, hash) in Store.LoadAllPushTokenHashes())
        {
            if (widgets.ContainsKey(wid))
                pushTokenHashes[wid] = hash;
        }
        if (Store.NeedsUpgrade)
        {
            try
            {
                if (widgets.Count > 0)
                    SaveRecovery();
                if (Store.UnreadableCount == 0)
                    Store.MarkUpgraded();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException or Microsoft.Data.Sqlite.SqliteException or InvalidDataException)
            {
                upgradeRecoveryWarning = "복구용 백업을 만들 수 없어 데이터 형식 전환을 보류했습니다.";
            }
        }
        timer.Tick += (_, _) => Tick();
    }
    void SaveRecovery(bool nonFatal = false)
    {
        RecoveryQueue.SaveNow(Options, Widgets.ToArray(), nonFatal);
        if (RecoveryQueue.Warning.Length == 0)
            upgradeRecoveryWarning = "";
    }
    void SaveRecoveryAsync() => RecoveryQueue.Schedule(Options, Widgets.ToArray());
    public void Start()
    {
        timer.Start();
        Tick();
    }
    public IEnumerable<Widget> Widgets => widgets.Values;
    public Widget? Find(Guid id) => widgets.GetValueOrDefault(id);
    public Observation Last(Guid id) => observations.GetValueOrDefault(id) ?? new();
    public byte[]? WidgetImage(Guid id)
    {
        var hash = Last(id).Last?.ImageHash ?? "";
        if (hash.Length == 0)
            return null;
        if (imageCache.TryGetValue(id, out var cached) && cached.Hash == hash)
        {
            TouchImageLru(id);
            return cached.Bytes;
        }
        var loaded = Store.LoadImage(id);
        if (loaded == null || loaded.Length == 0)
        {
            ReleaseWidgetImage(id);
            return null;
        }
        imageCache[id] = (hash, loaded);
        TouchImageLru(id);
        while (imageLru.Count > MaxCachedImages && imageLru.Last is { } oldest)
        {
            imageLru.RemoveLast();
            imageCache.Remove(oldest.Value);
        }
        return loaded;
    }
    public void ReleaseWidgetImage(Guid id)
    {
        if (imageCache.Remove(id))
            imageLru.Remove(id);
    }
    void TouchImageLru(Guid id)
    {
        imageLru.Remove(id);
        imageLru.AddFirst(id);
    }
    static Observation StripImage(Observation obs) =>
        obs.Last is { Image.Length: > 0 } snap ? obs with { Last = snap.WithoutImage() } : obs;
    public bool IsBusy(Guid id) => busy.Contains(id);
    public HealingProposal? ActiveHealingProposal(Guid id) => healingProposals.GetValueOrDefault(id);
    public void AcceptHealingProposal(Guid id, int candidateIndex = 0)
    {
        if (Find(id) is not { } w || !healingProposals.TryGetValue(id, out var proposal))
            return;
        var candidate = proposal.Candidates.FirstOrDefault(c => c.CandidateIndex == candidateIndex) ?? proposal.Candidates[0];
        if (!candidate.ProposedAnchor.Valid() || !candidate.ProposedAnchor.CanRefresh)
            return;
        var updated = w with { Target = candidate.ProposedAnchor, ManualOnly = false };
        var prev = Last(id);
        var beforeText = prev.Last != null ? Comparison.Describe(w, prev.Last.Reading) : "";
        var afterText = Comparison.Describe(updated, candidate.PreviewReading);
        var history = new History(id, DateTimeOffset.UtcNow, beforeText, afterText, null, null, false)
        {
            Summary = $"앵커 자체 치유 적용 ({candidate.Source})  ·  {candidate.Reason}"
        };
        var clearedObs = prev with
        {
            Error = "",
            FailureKind = ErrorKind.None,
            NetworkFailures = 0,
            Pending = null
        };
        healingProposals.Remove(id);
        targetFailureStreak.Remove(id);
        Store.DeleteHealingProposal(id);
        Set(updated, clearedObs, history);
        Diagnostics.Record("healing", "accepted");
    }
    public void RejectHealingProposal(Guid id)
    {
        if (!healingProposals.Remove(id, out var proposal))
            return;
        Store.MarkHealingRejected(id, proposal.DomDigest);
        Diagnostics.Record("healing", "rejected");
        Changed?.Invoke(id);
    }
    public bool Paused(Widget w) => w.Paused || Options.PausedGroups.Contains(w.Group);
    public bool Hidden(Widget w) => w.Layout.Hidden || Options.HiddenGroups.Contains(w.Group);
    public bool IsDocked(Widget w) => w.Group.Length > 0 && Options.DockedGroups.Contains(w.Group);
    public bool IsAttentionSorted(string group) => group.Length > 0 && (Options.AttentionSortGroups?.Contains(group) == true);
    public bool HasActiveAnomaly(Guid id) => activeAnomalies.Contains(id);
    public void ToggleAttentionSort(string group)
    {
        if (group.Length == 0)
            return;
        var current = Options.AttentionSortGroups ?? [];
        var updated = current.Contains(group)
            ? current.Where(x => x != group).ToArray()
            : current.Append(group).ToArray();
        Configure(Options with { AttentionSortGroups = updated });
        foreach (var w in widgets.Values.Where(w => w.Group == group).ToArray())
            Changed?.Invoke(w.Id);
    }
    public void ToggleGroupDock(string group)
    {
        if (group.Length == 0)
            return;
        var docked = Options.DockedGroups.Contains(group);
        var updated = docked
            ? Options.DockedGroups.Where(x => x != group).ToArray()
            : Options.DockedGroups.Append(group).ToArray();
        Configure(Options with { DockedGroups = updated });
        foreach (var w in widgets.Values.Where(w => w.Group == group).ToArray())
            Changed?.Invoke(w.Id);
    }
    public void SaveBoardLayout(string group, SavedRect rect)
    {
        if (group.Length == 0 || !rect.Valid())
            return;
        var map = Options.BoardLayouts == null
            ? new Dictionary<string, SavedRect>(StringComparer.Ordinal)
            : new Dictionary<string, SavedRect>(Options.BoardLayouts, StringComparer.Ordinal);
        if (map.TryGetValue(group, out var current) && current == rect)
            return;
        map[group] = rect;
        var next = Options with { BoardLayouts = map };
        Store.Save(next);
        Options = next;
        SaveRecoveryAsync();
    }
    bool IsOnBattery()
    {
        if (BatteryProbe != null)
            return BatteryProbe();
        try
        {
            return System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Offline;
        }
        catch (Exception) { return false; }
    }
    public bool BatteryPaused => Options.Battery == BatteryPolicy.PauseOnBattery && IsOnBattery();
    int IntervalScale => Options.Battery == BatteryPolicy.SlowOnBattery && IsOnBattery() ? 2 : 1;
    bool CanSchedule(Widget w) => !Paused(w) && !BatteryPaused && !w.DirectOnly && w.Source is not (SourceKind.Formula or SourceKind.Push) && !Store.SettingsDamaged && !Store.SampleDamaged(w.Id);
    public void OnPowerStatusChanged()
    {
        if (closed)
            return;
        var pausedNow = BatteryPaused;
        var scaleNow = IntervalScale;
        var wasPaused = lastBatteryPaused;
        var changed = pausedNow != lastBatteryPaused || scaleNow != lastIntervalScale;
        lastBatteryPaused = pausedNow;
        lastIntervalScale = scaleNow;
        if (!changed)
            return;
        Diagnostics.Record("power", pausedNow ? "battery_paused" : scaleNow > 1 ? "battery_slow" : "ac_power");
        var now = DateTimeOffset.UtcNow;
        if (wasPaused && !pausedNow)
            lastTick = now;
        foreach (var id in widgets.Keys.ToArray())
            Changed?.Invoke(id);
        if (!pausedNow)
            _ = Refresh(widgets.Values.Where(w => Next(w) <= now));
        PlanNextTick();
    }
    public DateTimeOffset? Next(Widget w) => CanSchedule(w) ? Schedule.Next(w, Last(w.Id), IntervalScale) : null;
    public Task RefreshGroup(string group) => Refresh(widgets.Values.Where(w => w.Group == group && CanSchedule(w)));
    public void ToggleGroup(string group, bool pause)
    {
        if (group.Length == 0)
            return;
        var options = Options;
        var groups = pause ? options.PausedGroups : options.HiddenGroups;
        var selected = groups.Contains(group);
        var updated = selected ? groups.Where(x => x != group).ToArray() : groups.Append(group).ToArray();
        var next = pause ? options with { PausedGroups = updated } : options with { HiddenGroups = updated };
        SaveRecovery();
        Store.Save(next);
        Options = next;
        foreach (var w in widgets.Values.Where(w => w.Group == group).ToArray())
        {
            if (pause)
            {
                Invalidate(w.Id);
                observations[w.Id] = Last(w.Id) with { Pending = null };
            }
            Changed?.Invoke(w.Id);
        }
        PlanNextTick();
    }
    public void Configure(Options next)
    {
        SaveRecovery();
        Store.Save(next);
        Options = next;
        lastBatteryPaused = BatteryPaused;
        lastIntervalScale = IntervalScale;
        SettingsChanged?.Invoke();
        PlanNextTick();
    }
    public void Mute(Guid id, TimeSpan duration)
    {
        if (Find(id) is not { } w)
            return;
        var muted = Last(id) with { MutedUntil = DateTimeOffset.UtcNow.Add(duration), Pending = null };
        Store.Save(w, muted);
        observations[id] = muted;
        Changed?.Invoke(id);
    }
    public void RenameGroup(string oldGroup, string newGroup)
    {
        newGroup = newGroup.Trim();
        if (oldGroup.Length == 0 || newGroup.Length == 0 || newGroup.Length > 60 || oldGroup == newGroup)
            return;
        var changed = widgets.Values.Where(w => w.Group == oldGroup).Select(w => w with { Group = newGroup }).ToArray();
        var paused = Options.PausedGroups.Select(g => g == oldGroup ? newGroup : g).Distinct().ToArray();
        var hidden = Options.HiddenGroups.Select(g => g == oldGroup ? newGroup : g).Distinct().ToArray();
        var docked = Options.DockedGroups.Select(g => g == oldGroup ? newGroup : g).Distinct().ToArray();
        Dictionary<string, SavedRect>? boards = Options.BoardLayouts;
        bool boardRenamed = false;
        if (boards != null && boards.TryGetValue(oldGroup, out var savedBoard))
        {
            boards = new Dictionary<string, SavedRect>(boards, StringComparer.Ordinal);
            boards.Remove(oldGroup);
            boards[newGroup] = savedBoard;
            boardRenamed = true;
        }
        Options? nextOptions = !paused.SequenceEqual(Options.PausedGroups) || !hidden.SequenceEqual(Options.HiddenGroups) ||
            !docked.SequenceEqual(Options.DockedGroups) || boardRenamed
            ? Options with { PausedGroups = paused, HiddenGroups = hidden, DockedGroups = docked, BoardLayouts = boards }
            : null;
        if (changed.Length == 0 && nextOptions == null)
            return;
        SaveRecovery();
        Store.SaveBatch(changed, nextOptions);
        foreach (var updated in changed)
            widgets[updated.Id] = updated;
        if (nextOptions != null)
        {
            Options = nextOptions;
            SettingsChanged?.Invoke();
        }
        foreach (var updated in changed)
            Changed?.Invoke(updated.Id);
    }
    public void SavePreset(string name)
    {
        name = name.Trim();
        if (name.Length is 0 or > 40)
            throw new InvalidDataException("프리셋 이름은 1~40자로 입력하세요.");
        var captured = LayoutPresets.Capture(name, Widgets);
        var updated = Options.Presets.Where(p => !p.Name.Equals(name, StringComparison.Ordinal)).Append(captured).TakeLast(12).ToArray();
        Configure(Options with { Presets = updated });
    }
    public void DeletePreset(string name)
    {
        var updated = Options.Presets.Where(p => !p.Name.Equals(name, StringComparison.Ordinal)).ToArray();
        if (updated.Length != Options.Presets.Length)
            Configure(Options with { Presets = updated });
    }
    public void RememberUrl(string url)
    {
        if (!Wire.IsWeb(url) || url.StartsWith("https://demo.lens.test/", StringComparison.Ordinal))
            return;
        var updated = new[] { url }.Concat(Options.RecentUrls.Where(u => !u.Equals(url, StringComparison.OrdinalIgnoreCase))).Take(12).ToArray();
        if (updated.SequenceEqual(Options.RecentUrls))
            return;
        var next = Options with { RecentUrls = updated };
        try
        {
            Store.Save(next);
            Options = next;
        }
        catch (Exception) { }
    }
    void Invalidate(Guid id)
    {
        versions[id] = versions.GetValueOrDefault(id) + 1;
        if (pending.Remove(id, out var source) && !pending.ContainsValue(source))
            source.Cancel();
    }
    void Set(Widget w, Observation? observation = null, History? history = null, bool invalidate = true, DateTimeOffset? confirmSince = null, decimal? metricValue = null)
    {
        bool configChanged = widgets.TryGetValue(w.Id, out var previous) && previous != w;
        if (configChanged && invalidate)
            SaveRecovery();
        Store.Save(w, observation, history, confirmSince, metricValue);
        if (invalidate)
            Invalidate(w.Id);
        widgets[w.Id] = w;
        if (observation != null)
        {
            var stripped = StripImage(observation);
            observations[w.Id] = stripped;
            if (imageCache.TryGetValue(w.Id, out var cached) && cached.Hash != (stripped.Last?.ImageHash ?? ""))
                ReleaseWidgetImage(w.Id);
        }
        if (configChanged && !invalidate)
            SaveRecoveryAsync();
        if (invalidate)
            PlanNextTick();
        Changed?.Invoke(w.Id);
    }
    public void AddOrEdit(Widget w, Snapshot? initial = null, bool reset = false)
    {
        if (trash.ContainsKey(w.Id))
            throw new InvalidDataException("휴지통에서 위젯을 먼저 복원하세요.");
        if (w.Source == SourceKind.Formula && !Formula.CheckCycles(widgets.Values, w, out var cycleError))
            throw new InvalidDataException(cycleError);
        var old = Last(w.Id);
        // A user editing a rule never receives an alert just for saving.
        if (initial == null)
        {
            if (Find(w.Id) is { } saved && !saved.Target.CanRefresh)
                w = w with { Target = saved.Target, ManualOnly = true };
            var changedRule = Find(w.Id)?.Rule != w.Rule;
            Set(w, old.Last != null && (changedRule || Paused(w)) ? old with { Pending = null, LastAlert = changedRule ? null : old.LastAlert } : null);
            if (w.Source == SourceKind.Formula)
                _ = EvaluateFormulaDependents([w.Id], includeSelf: true);
            return;
        }
        var result = Comparison.Observe(w, old, initial, Options, reset);
        if (reset)
        {
            healingProposals.Remove(w.Id);
            targetFailureStreak.Remove(w.Id);
            Store.DeleteHealingProposal(w.Id);
            Feeds.ClearCache(w.Id);
        }
        Set(w, result.Observation, result.Change, confirmSince: result.ConfirmSince, metricValue: result.MetricValue);
        if (result.Notify)
            Notify?.Invoke(w, Comparison.Describe(w, initial.Reading));
        _ = EvaluateFormulaDependents([w.Id]);
    }
    public void Layout(Guid id, Position position)
    {
        if (Find(id) is { } w && position != w.Layout)
            Set(w with
            {
                Layout = position
            }, invalidate: false);
    }
    public void UpdateLayoutsBatch(IEnumerable<(Guid Id, Position Position)> changes)
    {
        var updated = new List<Widget>();
        foreach (var (id, position) in changes)
            if (Find(id) is { } w && position != w.Layout)
                updated.Add(w with { Layout = position });
        if (updated.Count == 0)
            return;
        Store.SaveBatch(updated);
        foreach (var w in updated)
            widgets[w.Id] = w;
        SaveRecoveryAsync();
        foreach (var w in updated)
            Changed?.Invoke(w.Id);
    }
    public IEnumerable<Widget> Trash => trash.Values.OrderByDescending(w => w.RemovedAt);
    public void Delete(Guid id)
    {
        if (Find(id) is not { } original)
            return;
        var removed = original with { RemovedAt = DateTimeOffset.UtcNow };
        Store.Save(removed);
        trash.Add(id, removed);
        widgets.Remove(id);
        observations.Remove(id);
        healingProposals.Remove(id);
        targetFailureStreak.Remove(id);
        pushTokenHashes.Remove(id);
        Feeds.ClearCache(id);
        ReleaseWidgetImage(id);
        Invalidate(id);
        Changed?.Invoke(id);
    }
    public void UndoDelete(Guid id)
    {
        if (!trash.TryGetValue(id, out var removed))
            return;
        var restored = removed with { RemovedAt = null };
        var previous = Store.Last(id, includeImage: false) with { Pending = null };
        Store.Save(restored, Store.SampleDamaged(id) ? null : previous);
        trash.Remove(id);
        widgets.Add(id, restored);
        observations[id] = previous;
        Invalidate(id);
        PlanNextTick();
        Changed?.Invoke(id);
    }
    public void Purge(Guid id)
    {
        if (!trash.ContainsKey(id))
            return;
        Store.Delete(id);
        trash.Remove(id);
        ReleaseWidgetImage(id);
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
        var sourceObs = Last(w.Id) with { Pending = null, LastAlert = null };
        if (sourceObs.Last is { Image.Length: 0 } snap && Store.LoadImage(w.Id) is { Length: > 0 } image)
            sourceObs = sourceObs with { Last = snap with { Image = image } };
        Set(copy, sourceObs);
        return copy.Id;
    }
    public void Restore(Backup backup)
    {
        SaveRecovery();
        backup = Store.Restore(backup);
        Options = backup.Options;
        foreach (var other in widgets.Values.Where(w => !backup.Widgets.Any(next => next.Id == w.Id)).ToArray())
        {
            Invalidate(other.Id);
            Changed?.Invoke(other.Id);
        }
        foreach (var w in backup.Widgets)
        {
            Invalidate(w.Id);
            trash.Remove(w.Id);
            widgets[w.Id] = w;
            ReleaseWidgetImage(w.Id);
            observations[w.Id] = Store.Last(w.Id, includeImage: false);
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
            .Select(w => Next(w)).Min();
        var delay = next == null ? 10000 : Math.Clamp(Math.Ceiling((next.Value - now).TotalMilliseconds), 200, 10000);
        timer.Interval = TimeSpan.FromMilliseconds(delay);
    }
    public string RotatePushToken(Widget w)
    {
        var token = PushToken.Generate();
        var hash = PushToken.Hash(token);
        var cfg = w.Push ?? new PushSourceConfig();
        Store.SavePushToken(w.Id, hash, cfg);
        pushTokenHashes[w.Id] = hash;
        Diagnostics.Record("push", "token_rotated");
        return token;
    }

    public Platform.PushIngestResult IngestPush(Guid widgetId, string? token, PushPayload payload)
    {
        if (closed || Find(widgetId) is not { Source: SourceKind.Push } w || w.Push == null)
            return new(false, 404, "unknown push widget");
        if (!pushTokenHashes.TryGetValue(widgetId, out var expectedHash) || !PushToken.Verify(token, expectedHash))
        {
            Diagnostics.Record("push", "auth_failed");
            return new(false, 401, "invalid token");
        }
        if (!pushLimiter.Allow(widgetId, w.Push.RateLimitPerMinute))
        {
            Diagnostics.Record("push", "rate_limited");
            return new(false, 429, "rate limit exceeded");
        }
        if (!payload.Valid())
            return new(false, 400, "invalid payload");

        var now = payload.Timestamp?.ToUniversalTime() ?? DateTimeOffset.UtcNow;
        var reading = payload.ToReading(w.Name, w.Push.Unit);
        var snap = new Snapshot(reading, [], [], [], now);
        var prev = Last(widgetId);
        var isAnomaly = CheckAnomaly(w, snap);
        var assessment = Comparison.Observe(w, prev, snap, Options, isAnomaly: isAnomaly);
        assessment = assessment with
        {
            Observation = assessment.Observation with
            {
                Attempted = now,
                Error = "",
                FailureKind = ErrorKind.None,
                MissedFrom = null,
                MissedUntil = null
            }
        };
        Set(w, assessment.Observation, assessment.Change, invalidate: false, confirmSince: assessment.ConfirmSince, metricValue: assessment.MetricValue);
        Store.TouchPushSeen(widgetId, now);
        if (assessment.Notify)
            Notify?.Invoke(w, Comparison.Describe(w, reading));
        if (assessment.Change is { } ch)
            _ = EvaluateSemanticAlertAsync(w, ch, versions.GetValueOrDefault(w.Id));
        _ = EvaluateFormulaDependents([widgetId]);
        return new(true, 200, "ok");
    }

    public McpWidgetSummary[] ExposedMcpWidgets(string? group = null, bool issuesOnly = false) =>
        widgets.Values
            .Where(w => w.ExposeToMcp)
            .Where(w => string.IsNullOrEmpty(group) || string.Equals(w.Group, group, StringComparison.Ordinal))
            .Where(w => !issuesOnly || Last(w.Id).Error.Length > 0)
            .Select(w =>
            {
                var obs = Last(w.Id);
                return new McpWidgetSummary(
                    w.Id,
                    w.Name,
                    w.Group,
                    w.Target.Kind,
                    w.Source.ToString().ToLowerInvariant(),
                    McpProtocolHandler.SafeHost(w.Url, w.Source),
                    Status(w),
                    obs.Last?.Time,
                    obs.Error.Length > 0);
            })
            .ToArray();

    public McpWidgetLatest? GetMcpLatest(Guid id)
    {
        if (Find(id) is not { ExposeToMcp: true } w)
            return null;
        var obs = Last(id);
        var reading = obs.Last?.Reading;
        return new McpWidgetLatest(
            w.Id,
            w.Name,
            w.Target.Kind,
            reading?.Kind == "value" ? reading.Text : "",
            reading?.Kind == "list" ? reading.Headers : [],
            reading?.Kind == "list" ? reading.Rows.Take(30).ToArray() : [],
            Status(w),
            obs.Error.Length > 0,
            obs.FailureKind.ToString(),
            obs.Last?.Time,
            obs.MissedFrom,
            obs.MissedUntil);
    }

    public McpWidgetTrend? GetMcpTrend(Guid id, string range)
    {
        if (Find(id) is not { ExposeToMcp: true } w)
            return null;
        var hours = range switch { "24h" => 24, "30d" => 24 * 30, "90d" => 24 * 90, _ => 24 * 7 };
        var now = DateTimeOffset.UtcNow;
        var points = Store.QueryMetrics(id, now.AddHours(-hours), now.AddMinutes(1));
        var summary = Metrics.Summarize(points);
        var analytics = AnomalyEngine.Analyze(points, w.Rule, w.Rule.Sensitivity);
        return new McpWidgetTrend(id, range, summary, Metrics.Downsample(points, 180).ToArray(), analytics.LatestAnomaly, analytics.ThresholdEta);
    }

    public McpWidgetChanges? GetMcpChanges(Guid id, int limit)
    {
        if (Find(id) is not { ExposeToMcp: true })
            return null;
        var entries = Store.History(id)
            .Take(Math.Clamp(limit, 1, 50))
            .Select(h => new McpWidgetChangeEntry(h.Time, h.Alert, h.Summary, h.Before, h.After))
            .ToArray();
        return new McpWidgetChanges(id, entries);
    }

    void CheckPushStaleness(DateTimeOffset now)
    {
        foreach (var w in widgets.Values.Where(x => x.Source == SourceKind.Push && !Paused(x) && x.Push != null).ToArray())
        {
            var obs = Last(w.Id);
            if (obs.Attempted is not { } lastSeen)
                continue;
            if (now - lastSeen <= TimeSpan.FromMinutes(w.Push!.ExpectedEveryMinutes))
                continue;
            if (obs.Error.Length > 0 && obs.MissedFrom != null)
                continue;
            var staleObs = obs with
            {
                Error = $"신호 대기 초과 (마지막 수신 {Time(lastSeen)})",
                FailureKind = ErrorKind.Network,
                MissedFrom = lastSeen.AddMinutes(w.Push.ExpectedEveryMinutes),
                MissedUntil = now
            };
            observations[w.Id] = staleObs;
            Changed?.Invoke(w.Id);
        }
    }

    void Tick()
    {
        if (closed)
            return;
        var now = DateTimeOffset.UtcNow;
        CheckPushStaleness(now);
        if (now - lastTick > TimeSpan.FromSeconds(35))
        {
            var scale = IntervalScale;
            var batteryPaused = BatteryPaused;
            foreach (var w in widgets.Values.ToArray())
            {
                var state = Last(w.Id);
                var recovered = Paused(w) ? state : Schedule.AfterInterruption(w, state, now, scale, batteryPaused);
                if (recovered != state)
                {
                    observations[w.Id] = recovered;
                    Changed?.Invoke(w.Id);
                }
            }
        }
        lastTick = now;
        _ = Refresh(widgets.Values.Where(w => Next(w) <= now));
        PlanNextTick();
    }
    public void Resume()
    {
        if (closed)
            return;
        var available = MarkResumed();
        _ = Refresh(available);
        PlanNextTick();
    }
    Widget[] MarkResumed()
    {
        var available = widgets.Values.Where(CanSchedule).ToArray();
        var now = DateTimeOffset.UtcNow;
        lastTick = now;
        var scale = IntervalScale;
        var batteryPaused = BatteryPaused;
        foreach (var w in available)
        {
            observations[w.Id] = Schedule.AfterInterruption(w, Last(w.Id), now, scale, batteryPaused);
            if (!busy.Contains(w.Id))
                continue;
            Invalidate(w.Id);
            retryAfterResume.Add(w.Id);
        }
        return available;
    }
    // Wait briefly after OS wake so Wi-Fi/DHCP can reassociate instead of
    // forcing every widget into transient failure backoff at t=0ms.
    public async Task ResumeAfterWake(Func<bool>? networkReady = null, int maxWaitMs = 5000, int settleMs = 1200)
    {
        if (closed)
            return;
        Diagnostics.Record("power", "wake_resume");
        wakeWait?.Cancel();
        wakeWait?.Dispose();
        var wait = wakeWait = new CancellationTokenSource();
        MarkResumed();
        PlanNextTick();
        var check = networkReady ?? NetworkInterface.GetIsNetworkAvailable;
        var deadline = DateTimeOffset.UtcNow.AddMilliseconds(Math.Max(0, maxWaitMs));
        try
        {
            while (!closed && !check() && DateTimeOffset.UtcNow < deadline)
                await Task.Delay(250, wait.Token);
            if (!closed && settleMs > 0)
                await Task.Delay(settleMs, wait.Token);
        }
        catch (OperationCanceledException) { return; }
        if (closed || wait.IsCancellationRequested)
            return;
        var ready = widgets.Values.Where(CanSchedule).ToArray();
        _ = Refresh(ready);
        PlanNextTick();
    }
    public void OnNetworkAvailable()
    {
        if (closed)
            return;
        var stalled = widgets.Values.Where(w => CanSchedule(w) && Last(w.Id).NetworkFailures > 0).ToArray();
        if (stalled.Length == 0)
            return;
        Diagnostics.Record("network", "network_restored");
        foreach (var w in stalled)
            observations[w.Id] = Last(w.Id) with { NetworkFailures = 0 };
        _ = Refresh(stalled);
        PlanNextTick();
    }
    public Task RefreshSiteAuthFailures(string url)
    {
        if (closed || !Wire.IsWeb(url))
            return Task.CompletedTask;
        var targets = widgets.Values
            .Where(w => CanSchedule(w) && Wire.SameSite(w.Url, url) && Last(w.Id).FailureKind == ErrorKind.AuthRequired)
            .ToArray();
        if (targets.Length == 0)
            return Task.CompletedTask;
        Diagnostics.Record("refresh", "auth_recheck");
        return Refresh(targets);
    }
    public Task RefreshOne(Widget w) => Find(w.Id) is { } latest ? Refresh([latest]) : Task.CompletedTask;
    public Task RefreshVisible() => Refresh(widgets.Values.Where(CanSchedule));
    Task Refresh(IEnumerable<Widget> items)
    {
        var due = items.Where(w => !w.DirectOnly && w.Source is not (SourceKind.Formula or SourceKind.Push) && !busy.Contains(w.Id) && widgets.ContainsKey(w.Id)).ToArray();
        var webDue = due.Where(w => w.Source == SourceKind.Web);
        var mcpDue = due.Where(w => w.Source == SourceKind.WebMcp);
        var feedDue = due.Where(w => w.Source is SourceKind.Json or SourceKind.Feed);
        return Task.WhenAll(
            Schedule.Batches(webDue).Select(batch => RefreshBatch(batch.ToArray()))
                .Concat(mcpDue.Select(RefreshWebMcp))
                .Concat(feedDue.Select(RefreshFeed)));
    }
    async Task RefreshWebMcp(Widget w)
    {
        using var source = new CancellationTokenSource();
        var expected = versions.GetValueOrDefault(w.Id);
        busy.Add(w.Id);
        pending[w.Id] = source;
        Changed?.Invoke(w.Id);
        try
        {
            bool Current(Guid id) => !closed && widgets.ContainsKey(id) && expected == versions.GetValueOrDefault(id);
            var result = await Renderer.RefreshWebMcp(w, source.Token);
            if (closed || !Current(w.Id) || source.IsCancellationRequested || Find(w.Id) is not { } latest)
                return;
            var completed = DateTimeOffset.UtcNow;
            var state = Last(w.Id);
            Assessment assessment;
            if (result.Sample is { } good)
            {
                var isAnomaly = CheckAnomaly(latest, good);
                var observed = Comparison.Observe(latest, state, good, Options, isAnomaly: isAnomaly);
                assessment = observed with { Observation = observed.Observation with { Attempted = completed } };
            }
            else
            {
                assessment = new(state with
                {
                    Attempted = completed,
                    Pending = null,
                    Error = result.Error,
                    FailureKind = result.FailureKind,
                    NetworkFailures = result.Transient ? Math.Min(3, state.NetworkFailures + 1) : 0
                }, null, false);
            }
            var updates = new Dictionary<Guid, Assessment> { [w.Id] = assessment };
            var saved = await Store.SaveReadings(updates, Current);
            foreach (var id in saved)
                observations[id] = StripImage(updates[id].Observation);
            if (saved.Length > 0 && assessment.Notify && Current(w.Id) && Last(w.Id).Last is { } notified)
                Notify?.Invoke(widgets[w.Id], Comparison.Describe(widgets[w.Id], notified.Reading));
            if (saved.Length > 0 && assessment.Change != null && Current(w.Id))
                _ = EvaluateSemanticAlertAsync(widgets[w.Id], assessment.Change, expected);
            if (saved.Length > 0 && result.Sample != null)
                await EvaluateFormulaDependents(saved);
        }
        catch (Exception) { }
        finally
        {
            pending.Remove(w.Id);
            busy.Remove(w.Id);
            if (!closed)
                Changed?.Invoke(w.Id);
            PlanNextTick();
        }
    }
    async Task RefreshFeed(Widget w)
    {
        using var source = new CancellationTokenSource();
        var expected = versions.GetValueOrDefault(w.Id);
        busy.Add(w.Id);
        pending[w.Id] = source;
        Changed?.Invoke(w.Id);
        try
        {
            bool Current(Guid id) => !closed && widgets.ContainsKey(id) && expected == versions.GetValueOrDefault(id);
            var result = await Feeds.RefreshAsync(w, Options.AllowPrivateFeeds, source.Token);
            if (closed || !Current(w.Id) || source.IsCancellationRequested || Find(w.Id) is not { } latest)
                return;
            var completed = DateTimeOffset.UtcNow;
            var state = Last(w.Id);
            Assessment assessment;
            if (result.NotModified)
            {
                assessment = new(state with
                {
                    Attempted = completed,
                    Error = "",
                    FailureKind = ErrorKind.None,
                    NetworkFailures = 0
                }, null, false);
            }
            else if (result.Sample is { } good)
            {
                var isAnomaly = CheckAnomaly(latest, good);
                var observed = Comparison.Observe(latest, state, good, Options, isAnomaly: isAnomaly);
                assessment = observed with { Observation = observed.Observation with { Attempted = completed } };
            }
            else
            {
                assessment = new(state with
                {
                    Attempted = completed,
                    Pending = null,
                    Error = result.Error,
                    FailureKind = result.FailureKind,
                    NetworkFailures = result.Transient ? Math.Min(3, state.NetworkFailures + 1) : 0
                }, null, false);
            }
            var updates = new Dictionary<Guid, Assessment> { [w.Id] = assessment };
            var saved = await Store.SaveReadings(updates, Current);
            foreach (var id in saved)
                observations[id] = StripImage(updates[id].Observation);
            if (saved.Length > 0 && assessment.Notify && Current(w.Id) && Last(w.Id).Last is { } notified)
                Notify?.Invoke(widgets[w.Id], Comparison.Describe(widgets[w.Id], notified.Reading));
            if (saved.Length > 0 && assessment.Change != null && Current(w.Id))
                _ = EvaluateSemanticAlertAsync(widgets[w.Id], assessment.Change, expected);
            if (saved.Length > 0 && result.Sample != null)
                await EvaluateFormulaDependents(saved);
        }
        catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            Diagnostics.Record("storage", ex.GetType().Name);
            if (!closed && widgets.ContainsKey(w.Id) && versions.GetValueOrDefault(w.Id) == expected)
                observations[w.Id] = Last(w.Id) with
                {
                    Attempted = DateTimeOffset.UtcNow,
                    Error = "마지막 결과를 저장하지 못했습니다.",
                    FailureKind = ErrorKind.Storage
                };
        }
        finally
        {
            pending.Remove(w.Id);
            busy.Remove(w.Id);
            if (!closed)
                Changed?.Invoke(w.Id);
            if (!closed && retryAfterResume.Remove(w.Id) && Find(w.Id) is { } next && CanSchedule(next))
                _ = Refresh([next]);
            PlanNextTick();
        }
    }
    async Task RefreshBatch(Widget[] batch)
    {
        using var source = new CancellationTokenSource();
        var expected = batch.ToDictionary(w => w.Id, w => versions.GetValueOrDefault(w.Id));
        foreach (var w in batch)
        {
            busy.Add(w.Id);
            pending[w.Id] = source;
            Changed?.Invoke(w.Id);
        }
        try
        {
            bool Current(Guid id) => !closed && widgets.ContainsKey(id) && expected[id] == versions.GetValueOrDefault(id);
            var results = await Renderer.RefreshPage(
                batch,
                Current,
                source.Token,
                id => Last(id).Last,
                id => !healingProposals.ContainsKey(id) && targetFailureStreak.GetValueOrDefault(id) >= 1);
            if (closed)
                return;
            var completed = DateTimeOffset.UtcNow;
            var updates = new Dictionary<Guid, Assessment>();
            var healingTriggers = new List<(Widget Widget, Refresh Result, long Version)>();
            foreach (var result in results)
            {
                var id = result.Id;
                if (!Current(id) || Find(id) is not { } w)
                    continue;
                var state = Last(id);
                if (result.Sample is { } good)
                {
                    targetFailureStreak.Remove(id);
                    if (healingProposals.Remove(id))
                        Store.DeleteHealingProposal(id);
                    var isAnomaly = CheckAnomaly(w, good);
                    var update = Comparison.Observe(w, state, good, Options, isAnomaly: isAnomaly);
                    updates[id] = update with { Observation = update.Observation with { Attempted = completed } };
                }
                else
                {
                    if (Store.SampleDamaged(id))
                        continue;
                    if (result.Ambiguous)
                    {
                        var locked = w with { Target = w.Target with { AutoEligible = false }, ManualOnly = true };
                        widgets[id] = locked;
                        Store.Save(locked);
                        targetFailureStreak.Remove(id);
                    }
                    else if (result.FailureKind is ErrorKind.TargetMissing or ErrorKind.SchemaChanged)
                    {
                        var streak = targetFailureStreak.GetValueOrDefault(id) + 1;
                        targetFailureStreak[id] = streak;
                        if (streak >= 2 && w.Source == SourceKind.Web && !w.DirectOnly &&
                            result.Candidates is { Length: > 0 } && !Store.IsHealingRejected(id, result.DomDigest))
                            healingTriggers.Add((w, result, expected[id]));
                    }
                    else
                    {
                        targetFailureStreak.Remove(id);
                    }
                    updates[id] = new(state with
                    {
                        Attempted = completed,
                        Pending = null,
                        Error = result.Error,
                        FailureKind = result.FailureKind,
                        NetworkFailures = result.Transient ? Math.Min(3, state.NetworkFailures + 1) : 0
                    }, null, false);
                }
            }
            var saved = await Store.SaveReadings(updates, Current);
            foreach (var id in saved)
            {
                var stripped = StripImage(updates[id].Observation);
                observations[id] = stripped;
                if (imageCache.TryGetValue(id, out var cached) && cached.Hash != (stripped.Last?.ImageHash ?? ""))
                    ReleaseWidgetImage(id);
            }
            foreach (var id in saved)
                if (updates[id].Notify && Current(id) && Last(id).Last is { } good)
                    Notify?.Invoke(widgets[id], Comparison.Describe(widgets[id], good.Reading));
            foreach (var id in saved)
                if (updates[id].Change is { } ch && Current(id))
                {
                    if (widgets[id].Target.Kind == "area" && updates[id].Observation.Last is { Preview.Length: > 0 } snap)
                        Store.SaveTimelapseFrame(id, completed, Snapshot.ComputeHash(snap.Preview), "image/png", snap.Preview);
                    _ = EvaluateSemanticAlertAsync(widgets[id], ch, expected[id]);
                }
            foreach (var (hw, hres, hversion) in healingTriggers)
                _ = BuildHealingProposalAsync(hw, hres, hversion);
            if (saved.Length > 0)
                await EvaluateFormulaDependents(saved.Where(id => updates[id].Observation.Error.Length == 0).ToArray());
        }
        catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            Diagnostics.Record("storage", ex.GetType().Name);
            foreach (var w in batch)
                if (!closed && widgets.ContainsKey(w.Id) && versions.GetValueOrDefault(w.Id) == expected[w.Id])
                    observations[w.Id] = Last(w.Id) with
                    {
                        Attempted = DateTimeOffset.UtcNow,
                        Error = "마지막 결과를 저장하지 못했습니다.",
                        FailureKind = ErrorKind.Storage
                    };
        }
        finally
        {
            foreach (var w in batch)
            {
                pending.Remove(w.Id);
                busy.Remove(w.Id);
                if (!closed)
                    Changed?.Invoke(w.Id);
            }
            if (!closed && retryAfterResume.Count > 0)
                _ = Refresh(batch.Where(w => retryAfterResume.Remove(w.Id))
                    .Select(w => Find(w.Id)).OfType<Widget>().Where(CanSchedule));
            PlanNextTick();
        }
    }
    bool CheckAnomaly(Widget w, Snapshot sample)
    {
        if (w.Rule.Mode != AlertType.Anomaly && w.Rule.Secondary?.Mode != AlertType.Anomaly)
            return false;
        decimal? val = sample.Reading.Kind == "value"
            ? Comparison.Number(sample.Reading.Text)
            : w.Rule.HasCellTarget ? Comparison.TargetCellNumber(w, sample.Reading) : null;
        if (val is not decimal mv)
            return false;
        var prior = Store.QueryMetrics(w.Id, sample.Time.AddDays(-Metrics.RetentionDays), sample.Time);
        var detected = AnomalyEngine.EvaluateLatest(prior, mv, sample.Time, w.Rule.Sensitivity).Kind != AnomalyKind.None;
        if (detected)
            activeAnomalies.Add(w.Id);
        else
            activeAnomalies.Remove(w.Id);
        return detected;
    }

    async Task EvaluateSemanticAlertAsync(Widget w, History change, long expectedVersion)
    {
        var sem = w.Rule.Semantic;
        if (closed || sem is not { Enabled: true } || !Options.LocalAi.Enabled || !Options.LocalAi.EnableSemanticAlerts)
            return;
        if (string.IsNullOrWhiteSpace(Options.LocalAi.Model) || string.IsNullOrWhiteSpace(sem.Prompt))
            return;
        if (change.Before == change.After)
            return;
        try
        {
            var eval = await localLlm.EvaluateSemanticChangeAsync(Options.LocalAi, sem, change.Before, change.After);
            if (eval == null || closed || !widgets.ContainsKey(w.Id) || versions.GetValueOrDefault(w.Id) != expectedVersion)
                return;
            var obs = Last(w.Id);
            var blocked = Options.IsQuiet(TimeOnly.FromDateTime(DateTime.Now)) ||
                (obs.MutedUntil is { } m && DateTimeOffset.UtcNow < m) ||
                (obs.LastAlert is { } la && DateTimeOffset.UtcNow - la < TimeSpan.FromMinutes(w.Rule.CooldownMinutes));
            var shouldNotify = eval.Matched && !blocked && !change.Alert;
            DateTimeOffset? alertedAt = shouldNotify ? DateTimeOffset.UtcNow : null;
            if (eval.Summary.Length > 0 || shouldNotify)
                Store.UpdateLatestHistorySummary(w.Id, change.Time, eval.Summary, shouldNotify, alertedAt);
            if (shouldNotify)
            {
                var updatedObs = obs with { LastAlert = alertedAt };
                Store.Save(w, updatedObs);
                observations[w.Id] = StripImage(updatedObs);
                Notify?.Invoke(w, eval.Summary.Length > 0 ? eval.Summary : change.After);
                Diagnostics.Record("semantic", "alert_matched");
            }
            Changed?.Invoke(w.Id);
        }
        catch (Exception) { }
    }

    async Task EvaluateFormulaDependents(IReadOnlyCollection<Guid> changedIds, bool includeSelf = false)
    {
        if (closed || changedIds.Count == 0)
            return;
        var ordered = Formula.TopologicalDependents(widgets.Values, changedIds).ToList();
        if (includeSelf)
        {
            foreach (var id in changedIds)
                if (Find(id) is { Source: SourceKind.Formula } self && ordered.All(x => x.Id != id))
                    ordered.Insert(0, self);
        }
        if (ordered.Count == 0)
            return;

        foreach (var fw in ordered)
        {
            if (closed || !widgets.ContainsKey(fw.Id) || fw.Formula == null || Paused(fw))
                continue;
            var bindingVals = new Dictionary<string, FormulaBindingValue>(StringComparer.Ordinal);
            bool anyUnavailable = false;
            foreach (var (alias, srcId) in fw.Formula.Bindings)
            {
                if (Find(srcId) is not { } srcWidget)
                {
                    anyUnavailable = true;
                    break;
                }
                var srcObs = Last(srcId);
                if (srcObs.Last == null || srcObs.Error.Length > 0)
                {
                    anyUnavailable = true;
                    break;
                }
                decimal? num = srcWidget.Target.Kind == "value"
                    ? Comparison.Number(srcObs.Last.Reading.Text)
                    : srcWidget.Rule.HasCellTarget ? Comparison.TargetCellNumber(srcWidget, srcObs.Last.Reading) : null;
                if (num is not decimal v)
                {
                    anyUnavailable = true;
                    break;
                }
                var delta = srcObs.Trend.Length >= 2 ? srcObs.Trend[^1] - srcObs.Trend[^2] : 0m;
                bindingVals[alias] = new FormulaBindingValue(v, delta, true);
            }

            var prev = Last(fw.Id);
            var now = DateTimeOffset.UtcNow;
            if (anyUnavailable)
            {
                var errObs = prev with
                {
                    Attempted = now,
                    Pending = null,
                    Error = "참조 위젯 확인 필요",
                    FailureKind = ErrorKind.TargetMissing
                };
                Store.Save(fw, errObs);
                observations[fw.Id] = StripImage(errObs);
                Changed?.Invoke(fw.Id);
                continue;
            }

            var eval = Formula.Evaluate(fw.Formula.Expression, bindingVals);
            if (eval.Value is not decimal result)
            {
                var errObs = prev with
                {
                    Attempted = now,
                    Pending = null,
                    Error = eval.Error,
                    FailureKind = eval.Kind
                };
                Store.Save(fw, errObs);
                observations[fw.Id] = StripImage(errObs);
                Changed?.Invoke(fw.Id);
                continue;
            }

            var formatted = result.ToString("#,0.####", System.Globalization.CultureInfo.InvariantCulture) +
                (fw.Formula.Unit.Length > 0 ? fw.Formula.Unit : "");
            var reading = new Reading
            {
                Clip = new Clip(0, 0, 300, 120),
                Kind = "value",
                Text = formatted.Length <= 250 ? formatted : formatted[..250],
                Caption = fw.Name.Length <= 120 ? fw.Name : fw.Name[..120]
            };
            var snap = new Snapshot(reading, [], [], [], now);
            var isAnomaly = CheckAnomaly(fw, snap);
            var assessment = Comparison.Observe(fw, prev, snap, Options, isAnomaly: isAnomaly);
            var updates = new Dictionary<Guid, Assessment> { [fw.Id] = assessment };
            var saved = await Store.SaveReadings(updates, id => !closed && widgets.ContainsKey(id));
            if (saved.Length > 0)
            {
                observations[fw.Id] = StripImage(assessment.Observation);
                Changed?.Invoke(fw.Id);
                if (assessment.Notify)
                    Notify?.Invoke(fw, Comparison.Describe(fw, reading));
                if (assessment.Change is { } ch)
                    _ = EvaluateSemanticAlertAsync(fw, ch, versions.GetValueOrDefault(fw.Id));
            }
        }
    }

    async Task BuildHealingProposalAsync(Widget w, Refresh result, long expectedVersion)
    {
        var raw = result.Candidates;
        if (raw == null || raw.Length == 0 || closed)
            return;
        var localAi = Options.LocalAi;
        var beforePreview = Last(w.Id).Last?.Preview;
        try
        {
            var ranked = raw
                .Where(c => c.Valid() && c.Confidence >= 0.25)
                .OrderByDescending(c => c.Confidence)
                .ToList();
            if (ranked.Count == 0)
                return;

            if (localAi.Enabled && localAi.EnableAnchorHealing && !string.IsNullOrWhiteSpace(localAi.Model))
            {
                var pick = await localLlm.PickHealingCandidateAsync(localAi, w.Target, ranked);
                if (pick != null && pick.BestCandidateIndex >= 0 && pick.BestCandidateIndex < ranked.Count)
                {
                    var chosen = ranked[pick.BestCandidateIndex] with
                    {
                        Confidence = pick.Confidence,
                        Reason = string.IsNullOrWhiteSpace(pick.Reason) ? ranked[pick.BestCandidateIndex].Reason : pick.Reason,
                        Source = "local-slm"
                    };
                    ranked.RemoveAt(pick.BestCandidateIndex);
                    ranked.Insert(0, chosen);
                }
            }

            var top = ranked.Where(c => c.Confidence >= 0.65).Take(3).ToArray();
            if (top.Length == 0 || closed || versions.GetValueOrDefault(w.Id) != expectedVersion || !widgets.ContainsKey(w.Id))
                return;
            if (Store.IsHealingRejected(w.Id, result.DomDigest))
                return;

            var proposal = new HealingProposal(
                w.Id,
                DateTimeOffset.UtcNow,
                w.Url,
                result.DomDigest,
                top,
                beforePreview,
                null,
                result.Error,
                HealingStatus.ProposalReady);
            if (!proposal.Valid())
                return;
            Store.SaveHealingProposal(proposal);
            healingProposals[w.Id] = proposal;
            Diagnostics.Record("healing", "proposal_ready");
            Changed?.Invoke(w.Id);
        }
        catch (Exception) { }
    }

    public static string Time(DateTimeOffset? moment) => moment?.LocalDateTime.ToString("MM.dd HH:mm") ?? "기록 없음";
    public string Status(Widget w)
    {
        var state = Last(w.Id);
        if (IsBusy(w.Id))
            return "갱신 중…";
        if (!w.Target.CanRefresh)
            return "직접 갱신 전용";
        if (Paused(w))
            return w.Paused ? "일시정지" : "그룹 일시정지";
        if (BatteryPaused)
            return "배터리 절약 대기";
        if (w.ActiveHours is { Enabled: true } hours && !hours.IsActive(DateTime.Now))
            return "예약 대기";
        if (state.Error.Length > 0)
            return state.FailureKind == ErrorKind.AuthRequired ? "로그인 필요" : "확인 필요";
        if (w.DirectOnly)
            return "Chrome에서 직접 갱신";
        return state.Last == null ? "첫 확인 대기" : Time(state.Last.Time) + " 확인";
    }
    public string Summary(Widget w)
    {
        var state = Last(w.Id);
        var next = Next(w);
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
        wakeWait?.Cancel();
        wakeWait?.Dispose();
        foreach (var source in pending.Values.Distinct().ToArray())
            source.Cancel();
        RecoveryQueue.Dispose();
        localLlm.Dispose();
        Feeds.Dispose();
        Renderer.Dispose();
        Store.Dispose();
    }
}
