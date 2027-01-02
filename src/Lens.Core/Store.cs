using System.Text.Json;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace Lens.Core;

public interface IProtection
{
    byte[] Seal(byte[] bytes);
    byte[] Open(byte[] bytes);
}

public sealed record TimelapseFrame(Guid WidgetId, DateTimeOffset Time, string Hash, string Mime, byte[] Data);

public sealed record Backup(int Version, Options Options, Widget[] Widgets);
public sealed record RestorePreview(Backup Backup, string[] Added, string[] Changed, string[] ReplacedTargets, int Unchanged);
public sealed class Store : IDisposable
{
    readonly string? dbPath;
    readonly SqliteConnection db;
    readonly IProtection protect;
    readonly HashSet<(Type Kind, string Key)> unreadable = [];
    readonly Dictionary<Guid, string> blobHashes = [];
    (long Revision, Guid? Id, IReadOnlyList<History> Items)? historyCache;
    int writeCount;
    public int BlobsWritten { get; private set; }
    public int BlobsReused { get; private set; }
    public int UnreadableCount => unreadable.Count;
    public bool SettingsDamaged => unreadable.Contains((typeof(Options), "1"));
    public bool SampleDamaged(Guid id) => unreadable.Contains((typeof(Observation), id.ToString("N")));

    public Store(string path, IProtection protection)
    {
        dbPath = path == ":memory:" ? null : path;
        protect = protection;
        db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false, DefaultTimeout = 2 }.ToString());
        db.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "PRAGMA user_version";
        var version = Convert.ToInt32(cmd.ExecuteScalar());
        if (version > 5)
        {
            db.Dispose();
            throw new InvalidDataException("새 버전의 lens에서 만든 데이터입니다.");
        }
        NeedsUpgrade = version == 0;
        cmd.CommandText = """
            PRAGMA auto_vacuum=INCREMENTAL;
            PRAGMA foreign_keys=ON;
            PRAGMA busy_timeout=3000;
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS widgets (id TEXT PRIMARY KEY, config BLOB NOT NULL);
            CREATE TABLE IF NOT EXISTS samples (id TEXT PRIMARY KEY REFERENCES widgets(id) ON DELETE CASCADE, data BLOB NOT NULL);
            CREATE TABLE IF NOT EXISTS sample_blobs (id TEXT PRIMARY KEY REFERENCES widgets(id) ON DELETE CASCADE, hash TEXT NOT NULL, data BLOB NOT NULL);
            CREATE TABLE IF NOT EXISTS history (seq INTEGER PRIMARY KEY,id TEXT REFERENCES widgets(id) ON DELETE CASCADE,data BLOB NOT NULL);
            CREATE INDEX IF NOT EXISTS widget_history ON history(id,seq DESC);
            CREATE TABLE IF NOT EXISTS metric_buckets (id TEXT NOT NULL REFERENCES widgets(id) ON DELETE CASCADE, day INTEGER NOT NULL, data BLOB NOT NULL, PRIMARY KEY(id, day));
            CREATE TABLE IF NOT EXISTS healing_proposals (id TEXT PRIMARY KEY REFERENCES widgets(id) ON DELETE CASCADE, dom_digest TEXT NOT NULL, status INTEGER NOT NULL, data BLOB NOT NULL, updated_at INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS widget_deps (derived_id TEXT NOT NULL REFERENCES widgets(id) ON DELETE CASCADE, source_id TEXT NOT NULL REFERENCES widgets(id) ON DELETE CASCADE, PRIMARY KEY(derived_id, source_id));
            CREATE INDEX IF NOT EXISTS idx_widget_deps_source ON widget_deps(source_id);
            CREATE TABLE IF NOT EXISTS push_tokens (widget_id TEXT PRIMARY KEY REFERENCES widgets(id) ON DELETE CASCADE, token_hash BLOB NOT NULL, meta BLOB NOT NULL, last_seen INTEGER);
            CREATE TABLE IF NOT EXISTS timelapse_frames (id TEXT NOT NULL REFERENCES widgets(id) ON DELETE CASCADE, ts INTEGER NOT NULL, hash TEXT NOT NULL, mime TEXT NOT NULL, byte_len INTEGER NOT NULL, data BLOB NOT NULL, PRIMARY KEY(id, ts));
            CREATE INDEX IF NOT EXISTS idx_timelapse_id_ts ON timelapse_frames(id, ts DESC);
            CREATE TABLE IF NOT EXISTS settings (id INTEGER PRIMARY KEY CHECK(id=1), data BLOB NOT NULL);
            """;
        cmd.ExecuteNonQuery();
        if (version is 1 or 2 or 3 or 4)
            Write("PRAGMA user_version=5", null);
        using var blobs = db.CreateCommand();
        blobs.CommandText = "SELECT id, hash FROM sample_blobs";
        using var reader = blobs.ExecuteReader();
        while (reader.Read())
            if (Guid.TryParseExact(reader.GetString(0), "N", out var bid))
                blobHashes[bid] = reader.GetString(1);
    }

    public bool NeedsUpgrade { get; private set; }
    public void MarkUpgraded()
    {
        Write("PRAGMA user_version=5", null);
        NeedsUpgrade = false;
    }

    public long DatabaseBytes()
    {
        if (string.IsNullOrEmpty(dbPath))
            return 0;
        long total = 0;
        foreach (var file in new[] { dbPath, dbPath + "-wal", dbPath + "-shm" })
        {
            try
            {
                if (File.Exists(file))
                    total += new FileInfo(file).Length;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return total;
    }

    byte[] Encode<T>(T value) => protect.Seal(JsonSerializer.SerializeToUtf8Bytes(value, Wire.Json));
    T Decode<T>(byte[] bytes) => JsonSerializer.Deserialize<T>(protect.Open(bytes), Wire.Json) ??
        throw new InvalidDataException("저장된 내용을 읽을 수 없습니다.");

    SqliteCommand Command(string sql, SqliteTransaction? transaction, Guid? id, byte[]? payload)
    {
        var cmd = db.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = sql;
        if (id != null)
            cmd.Parameters.AddWithValue("$id", id.Value.ToString("N"));
        if (payload != null)
            cmd.Parameters.AddWithValue("$data", payload);
        return cmd;
    }
    void Write(string sql, SqliteTransaction? tx, Guid? id = null, byte[]? data = null)
    {
        using var cmd = Command(sql, tx, id, data);
        cmd.ExecuteNonQuery();
    }
    static bool BadData(Exception ex) => ex is JsonException or CryptographicException or InvalidDataException
        or FormatException or InvalidCastException or ArgumentException or OverflowException;

    static void CheckOptions(Options options)
    {
        if (options.Theme is not ("light" or "dark" or "system") || options.PausedGroups == null || options.HiddenGroups == null ||
            options.DockedGroups == null || options.RecentUrls == null || options.RecentUrls.Length > 12 || options.RecentUrls.Any(url => !Wire.IsWeb(url)) ||
            options.HotkeyModifiers is 0 or > 0x000F || options.HotkeyKey is < 0x30 or > 0x5A ||
            !Enum.IsDefined(options.Battery) || options.Presets == null || options.Presets.Length > 12 ||
            options.Presets.Any(p => p?.Valid() != true) ||
            options.Presets.Select(p => p.Name).Distinct(StringComparer.Ordinal).Count() != options.Presets.Length ||
            options.HiddenGroups.Concat(options.PausedGroups).Concat(options.DockedGroups).Concat(options.AttentionSortGroups ?? []).Any(group => group is not { Length: > 0 and <= 60 }) ||
            options.RssHubBaseUrl == null ||
            (options.RssHubBaseUrl.Length > 0 && !Wire.IsWeb(options.RssHubBaseUrl)) ||
            options.LocalAi == null || !options.LocalAi.Valid() ||
            options.PushHttpPort is < 0 or > 65535 ||
            options.IciExecutablePath == null || options.IciExecutablePath.Length > 512 ||
            options.NotificationChannels == null || options.NotificationChannels.Length > 12 ||
            options.NotificationChannels.Any(c => c?.Valid() != true) ||
            options.NotificationChannels.Select(c => c.Id).Distinct(StringComparer.Ordinal).Count() != options.NotificationChannels.Length ||
            (options.BoardLayouts != null && (options.BoardLayouts.Count > 24 ||
                options.BoardLayouts.Any(pair => pair.Key is not { Length: > 0 and <= 60 } || pair.Value?.Valid() != true))))
            throw new InvalidDataException("화면과 그룹 설정을 확인하세요.");
    }
    static void CheckRow<T>(T value, string key)
    {
        switch (value)
        {
            case Widget w:
                w.Check();
                if (key != w.Id.ToString("N"))
                    throw new InvalidDataException();
                break;
            case Options options:
                CheckOptions(options);
                break;
            case Observation o:
                if (o.Error == null || !Enum.IsDefined(o.FailureKind) || o.Added == null || o.Added.Any(k => k == null) || o.Trend is not { Length: <= 40 } ||
                    o.NetworkFailures is < 0 or > 3 || o.Attempted > DateTimeOffset.MaxValue.AddDays(-1) ||
                    o.Pending is { } progress && (progress.Rule == null || progress.NewKeys == null || progress.Hits is < 1 or > 10) ||
                    o.Last is { } sample && (sample.Reading?.Valid() != true || sample.Image == null || sample.ImageHash == null || sample.Fingerprint == null || sample.Preview == null))
                    throw new InvalidDataException();
                break;
            case History h:
                if (h.WidgetId == Guid.Empty || h.Before == null || h.After == null || h.Summary == null)
                    throw new InvalidDataException();
                break;
        }
    }
    // Isolate only bad records. A connection, schema or I/O failure must still be reported.
    List<T> Read<T>(string sql, Guid? id = null)
    {
        using var cmd = Command(sql, null, id, null);
        using var rows = cmd.ExecuteReader();
        var result = new List<T>();
        while (rows.Read())
        {
            var key = rows.GetString(1);
            try
            {
                var item = Decode<T>((byte[])rows[0]);
                CheckRow(item, key);
                if (item is History h && (rows.IsDBNull(2) || rows.GetString(2) != h.WidgetId.ToString("N")))
                    throw new InvalidDataException();
                unreadable.Remove((typeof(T), key));
                result.Add(item);
            }
            catch (Exception ex) when (BadData(ex))
            {
                unreadable.Add((typeof(T), key));
            }
        }
        return result;
    }

    public IEnumerable<Widget> Widgets() => Read<Widget>("SELECT config,id FROM widgets ORDER BY rowid");
    public Observation Last(Guid id) => Last(id, includeImage: true);
    public Observation Last(Guid id, bool includeImage)
    {
        var state = Read<Observation>("SELECT data,id FROM samples WHERE id=$id", id).SingleOrDefault();
        if (state == null)
            return SampleDamaged(id)
                ? new() { Error = "저장한 값을 읽을 수 없습니다. 원본을 확인하고 다시 갱신하세요.", FailureKind = ErrorKind.Storage }
                : new();
        if (state.Last is not { } snap)
            return state;
        if (includeImage)
        {
            if (snap.Image.Length == 0 && !string.IsNullOrEmpty(snap.ImageHash) && LoadImage(id) is { Length: > 0 } loaded)
                return state with { Last = snap with { Image = loaded } };
            return state;
        }
        return snap.Image.Length > 0 ? state with { Last = snap.WithoutImage() } : state;
    }
    public byte[]? LoadImage(Guid id)
    {
        using (var cmd = Command("SELECT data FROM sample_blobs WHERE id=$id", null, id, null))
        {
            if (cmd.ExecuteScalar() is byte[] raw)
            {
                try
                {
                    var opened = protect.Open(raw);
                    unreadable.Remove((typeof(Snapshot), id.ToString("N")));
                    return opened;
                }
                catch (Exception ex) when (BadData(ex))
                {
                    unreadable.Add((typeof(Snapshot), id.ToString("N")));
                    return null;
                }
            }
        }
        return LoadLegacyInlineImage(id);
    }
    byte[]? LoadLegacyInlineImage(Guid id)
    {
        var legacy = Read<Observation>("SELECT data,id FROM samples WHERE id=$id", id).SingleOrDefault()?.Last?.Image;
        return legacy is { Length: > 0 } ? legacy : null;
    }
    public Options Settings() => Read<Options>("SELECT data,CAST(id AS TEXT) FROM settings").SingleOrDefault() ?? new();
    public long HistoryRevision { get; private set; }
    public IReadOnlyList<History> History(Guid? id = null)
    {
        if (historyCache is { } cached && cached.Revision == HistoryRevision && cached.Id == id)
            return cached.Items;
        var items = Read<History>(id.HasValue ? "SELECT data,CAST(seq AS TEXT),id FROM history WHERE id=$id ORDER BY seq DESC LIMIT 50" :
            "SELECT data,CAST(seq AS TEXT),id FROM history ORDER BY seq DESC LIMIT 100", id);
        historyCache = (HistoryRevision, id, items);
        return items;
    }

    public void Save(Options options)
    {
        WriteOptions(options, null);
        unreadable.Remove((typeof(Options), "1"));
    }

    void WriteOptions(Options options, SqliteTransaction? tx)
    {
        CheckOptions(options);
        Write("INSERT OR REPLACE INTO settings VALUES(1,$data)", tx, null, Encode(options));
    }

    void SaveConfig(Widget w, SqliteTransaction tx)
    {
        w.Check();
        Write("INSERT INTO widgets VALUES($id,$data) ON CONFLICT(id) DO UPDATE SET config=excluded.config", tx, w.Id, Encode(w));
    }
    void SyncWidgetDeps(Widget w, SqliteTransaction tx)
    {
        Write("DELETE FROM widget_deps WHERE derived_id=$id", tx, w.Id);
        if (w.Source != SourceKind.Formula || w.Formula == null)
            return;
        foreach (var src in w.Formula.Bindings.Values.Distinct())
        {
            if (src == w.Id)
                continue;
            using var exists = Command("SELECT 1 FROM widgets WHERE id=$id", tx, src, null);
            if (exists.ExecuteScalar() == null)
                continue;
            using var ins = db.CreateCommand();
            ins.Transaction = tx;
            ins.CommandText = "INSERT OR IGNORE INTO widget_deps VALUES($derived,$source)";
            ins.Parameters.AddWithValue("$derived", w.Id.ToString("N"));
            ins.Parameters.AddWithValue("$source", src.ToString("N"));
            ins.ExecuteNonQuery();
        }
    }
    public Dictionary<Guid, Guid[]> LoadWidgetDeps()
    {
        var map = new Dictionary<Guid, List<Guid>>();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT derived_id, source_id FROM widget_deps";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            if (!Guid.TryParseExact(reader.GetString(0), "N", out var d) ||
                !Guid.TryParseExact(reader.GetString(1), "N", out var s))
                continue;
            if (!map.TryGetValue(d, out var list))
                map[d] = list = [];
            list.Add(s);
        }
        return map.ToDictionary(p => p.Key, p => p.Value.ToArray());
    }
    public void UpdateLatestHistorySummary(Guid id, DateTimeOffset changeTime, string summary, bool alerted, DateTimeOffset? alertedAt)
    {
        using var tx = db.BeginTransaction();
        using var cmd = Command("SELECT seq, data FROM history WHERE id=$id ORDER BY seq DESC LIMIT 1", tx, id, null);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read())
            return;
        var seq = reader.GetInt64(0);
        var raw = (byte[])reader[1];
        reader.Close();
        History latest;
        try
        { latest = Decode<History>(raw); }
        catch (Exception ex) when (BadData(ex)) { return; }
        if (latest.Time != changeTime)
            return;
        var updated = latest with
        {
            Summary = string.IsNullOrEmpty(summary) ? latest.Summary : summary,
            Alert = latest.Alert || alerted,
            AlertedAt = latest.AlertedAt ?? alertedAt
        };
        using var upd = db.CreateCommand();
        upd.Transaction = tx;
        upd.CommandText = "UPDATE history SET data=$data WHERE seq=$seq";
        upd.Parameters.AddWithValue("$data", Encode(updated));
        upd.Parameters.AddWithValue("$seq", seq);
        upd.ExecuteNonQuery();
        tx.Commit();
        HistoryRevision++;
    }
    void WriteBlob(SqliteTransaction tx, Guid id, string hash, byte[] data)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "INSERT OR REPLACE INTO sample_blobs VALUES($id,$hash,$data)";
        cmd.Parameters.AddWithValue("$id", id.ToString("N"));
        cmd.Parameters.AddWithValue("$hash", hash);
        cmd.Parameters.AddWithValue("$data", data);
        cmd.ExecuteNonQuery();
    }

    (byte[] Sample, byte[]? SealedBlob, string? BlobHash, bool ClearBlob) PrepareObservation(Observation obs, string? existingHash, byte[]? fallbackImage = null)
    {
        byte[]? sealedBlob = null;
        string? blobHash = null;
        bool clearBlob = false;
        if (obs.Last is { } snap)
        {
            var image = snap.Image.Length > 0 ? snap.Image : (string.IsNullOrEmpty(existingHash) ? fallbackImage : null);
            var hash = image is { Length: > 0 } ? (string.IsNullOrEmpty(snap.ImageHash) ? Snapshot.ComputeHash(image) : snap.ImageHash) : snap.EffectiveHash();
            if (image is { Length: > 0 })
            {
                if (hash.Length > 0 && hash == existingHash)
                    blobHash = hash;
                else
                {
                    sealedBlob = protect.Seal(image);
                    blobHash = hash;
                }
                obs = obs with { Last = snap with { Image = [], ImageHash = hash } };
            }
            else if (hash.Length > 0)
            {
                blobHash = hash;
            }
        }
        else
            clearBlob = true;
        return (Encode(obs), sealedBlob, blobHash, clearBlob);
    }

    void ApplyBlobState(Guid id, byte[]? sealedBlob, string? blobHash, bool clearBlob)
    {
        if (clearBlob)
            blobHashes.Remove(id);
        else if (sealedBlob != null && blobHash != null)
        {
            blobHashes[id] = blobHash;
            BlobsWritten++;
        }
        else if (blobHash != null)
            BlobsReused++;
    }

    public void SaveBatch(IEnumerable<Widget> widgets, Options? options = null)
    {
        var list = widgets.ToArray();
        if (list.Length == 0 && options == null)
            return;
        using var tx = db.BeginTransaction();
        foreach (var w in list)
            SaveConfig(w, tx);
        foreach (var w in list)
            SyncWidgetDeps(w, tx);
        if (options != null)
            WriteOptions(options, tx);
        tx.Commit();
        if (options != null)
            unreadable.Remove((typeof(Options), "1"));
    }

    List<MetricEntry> LoadMetricBucket(Guid id, int day)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT data FROM metric_buckets WHERE id=$id AND day=$day";
        cmd.Parameters.AddWithValue("$id", id.ToString("N"));
        cmd.Parameters.AddWithValue("$day", day);
        if (cmd.ExecuteScalar() is not byte[] raw)
            return [];
        try
        {
            return Decode<List<MetricEntry>>(raw);
        }
        catch (Exception ex) when (BadData(ex))
        {
            return [];
        }
    }

    static List<MetricEntry> AppendMetricEntry(List<MetricEntry> entries, DateTimeOffset time, decimal value)
    {
        var sec = Metrics.SecOfDay(time);
        var next = new List<MetricEntry>(entries.Count + 1);
        next.AddRange(entries);
        next.Add(new MetricEntry(sec, value));
        if (next.Count > Metrics.MaxEntriesPerDay)
            next.RemoveRange(0, next.Count - Metrics.MaxEntriesPerDay);
        return next;
    }

    void WriteMetricBucket(SqliteTransaction tx, Guid id, int day, byte[] data, int cutoffDay)
    {
        using (var cmd = db.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT OR REPLACE INTO metric_buckets VALUES($id,$day,$data)";
            cmd.Parameters.AddWithValue("$id", id.ToString("N"));
            cmd.Parameters.AddWithValue("$day", day);
            cmd.Parameters.AddWithValue("$data", data);
            cmd.ExecuteNonQuery();
        }
        using var prune = db.CreateCommand();
        prune.Transaction = tx;
        prune.CommandText = "DELETE FROM metric_buckets WHERE id=$id AND day < $cutoff";
        prune.Parameters.AddWithValue("$id", id.ToString("N"));
        prune.Parameters.AddWithValue("$cutoff", cutoffDay);
        prune.ExecuteNonQuery();
    }

    public IReadOnlyList<MetricPoint> QueryMetrics(Guid id, DateTimeOffset fromUtc, DateTimeOffset? toUtc = null)
    {
        var end = toUtc ?? DateTimeOffset.UtcNow.AddMinutes(1);
        int fromDay = Metrics.DayKey(fromUtc);
        int toDay = Metrics.DayKey(end);
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT day, data FROM metric_buckets WHERE id=$id AND day >= $from AND day <= $to ORDER BY day ASC";
        cmd.Parameters.AddWithValue("$id", id.ToString("N"));
        cmd.Parameters.AddWithValue("$from", fromDay);
        cmd.Parameters.AddWithValue("$to", toDay);
        using var reader = cmd.ExecuteReader();
        var points = new List<MetricPoint>();
        while (reader.Read())
        {
            int day = reader.GetInt32(0);
            try
            {
                var list = Decode<List<MetricEntry>>((byte[])reader[1]);
                foreach (var entry in list)
                {
                    var ts = Metrics.ToTimestamp(day, entry.Sec);
                    if (ts >= fromUtc && ts <= end)
                        points.Add(new MetricPoint(ts, entry.Val));
                }
            }
            catch (Exception ex) when (BadData(ex)) { }
        }
        points.Sort((a, b) => a.Time.CompareTo(b.Time));
        return points;
    }

    public void Save(Widget widget, Observation? sample = null, History? change = null, DateTimeOffset? confirmSince = null, decimal? metricValue = null)
    {
        (byte[] Sample, byte[]? SealedBlob, string? BlobHash, bool ClearBlob)? prepared = null;
        (int Day, int CutoffDay, byte[] Data)? metricWrite = null;
        if (sample != null)
        {
            var existingHash = blobHashes.GetValueOrDefault(widget.Id);
            byte[]? fallback = sample.Last is { Image.Length: 0 } s && !string.IsNullOrEmpty(s.ImageHash) && string.IsNullOrEmpty(existingHash)
                ? LoadLegacyInlineImage(widget.Id)
                : null;
            prepared = PrepareObservation(sample, existingHash, fallback);
            if (metricValue is decimal mv && sample.Last is { } snap)
            {
                int day = Metrics.DayKey(snap.Time);
                int cutoff = Metrics.DayKey(snap.Time.AddDays(-Metrics.RetentionDays));
                var updated = AppendMetricEntry(LoadMetricBucket(widget.Id, day), snap.Time, mv);
                metricWrite = (day, cutoff, Encode(updated));
            }
        }
        using var tx = db.BeginTransaction();
        SaveConfig(widget, tx);
        SyncWidgetDeps(widget, tx);
        if (prepared is { } p)
        {
            Write("INSERT OR REPLACE INTO samples VALUES($id,$data)", tx, widget.Id, p.Sample);
            if (p.ClearBlob)
                Write("DELETE FROM sample_blobs WHERE id=$id", tx, widget.Id);
            else if (p.SealedBlob != null && p.BlobHash != null)
                WriteBlob(tx, widget.Id, p.BlobHash, p.SealedBlob);
        }
        if (metricWrite is { } mw)
            WriteMetricBucket(tx, widget.Id, mw.Day, mw.Data, mw.CutoffDay);
        if (change != null)
        {
            if (change.WidgetId != widget.Id)
                throw new InvalidDataException();
            Append(tx, widget.Id, Encode(change));
        }
        if (confirmSince.HasValue && sample?.LastAlert is { } stamp)
            Confirm(tx, widget.Id, confirmSince.Value, stamp);
        tx.Commit();
        if (prepared is { } done)
        {
            unreadable.Remove((typeof(Observation), widget.Id.ToString("N")));
            ApplyBlobState(widget.Id, done.SealedBlob, done.BlobHash, done.ClearBlob);
        }
        if (change != null || confirmSince.HasValue)
            HistoryRevision++;
    }
    // A delayed confirmation belongs to a real change. Never insert a second
    // history row for an unchanged value, or recreate history the user cleared.
    void Confirm(SqliteTransaction tx, Guid id, DateTimeOffset since, DateTimeOffset stamp)
    {
        using var cmd = Command("SELECT data FROM history WHERE id=$id ORDER BY seq DESC LIMIT 1", tx, id, null);
        if (cmd.ExecuteScalar() is not byte[] data)
            return;
        History latest;
        try
        { latest = Decode<History>(data); }
        catch (Exception ex) when (BadData(ex)) { return; }
        if (latest.Time < since || latest.Alert)
            return;
        Write("UPDATE history SET data=$data WHERE seq=(SELECT MAX(seq) FROM history WHERE id=$id)", tx, id,
            Encode(latest with { Alert = true, AlertedAt = stamp }));
    }
    void Append(SqliteTransaction tx, Guid id, byte[] change)
    {
        Write("INSERT INTO history(id,data) VALUES($id,$data)", tx, id, change);
        Write("DELETE FROM history WHERE id=$id AND seq NOT IN (SELECT seq FROM history WHERE id=$id ORDER BY seq DESC LIMIT 50)", tx, id);
    }

    // Only immutable snapshots and DPAPI go off-thread. Resume on the owner thread
    // to discard stale reads and commit a page without racing edits or re-saving layout.
    public async Task<Guid[]> SaveReadings(IReadOnlyDictionary<Guid, Assessment> updates, Func<Guid, bool> current)
    {
        if (updates.Count == 0)
            return [];
        var knownHashes = updates.Keys.ToDictionary(id => id, id => blobHashes.GetValueOrDefault(id));
        var legacyImages = new Dictionary<Guid, byte[]>();
        var metricInputs = new Dictionary<Guid, (int Day, int CutoffDay, List<MetricEntry> Entries)>();
        foreach (var (id, update) in updates)
        {
            if (update.Observation.Last is { Image.Length: 0 } s && !string.IsNullOrEmpty(s.ImageHash) &&
                string.IsNullOrEmpty(knownHashes[id]) && LoadLegacyInlineImage(id) is { Length: > 0 } legacy)
                legacyImages[id] = legacy;
            if (update.MetricValue is decimal mv && update.Observation.Last is { } snap)
            {
                int day = Metrics.DayKey(snap.Time);
                int cutoff = Metrics.DayKey(snap.Time.AddDays(-Metrics.RetentionDays));
                metricInputs[id] = (day, cutoff, AppendMetricEntry(LoadMetricBucket(id, day), snap.Time, mv));
            }
        }
        var encoded = await Task.Run(() => updates.Select(pair =>
        {
            var (id, update) = pair;
            if (update.Change != null && update.Change.WidgetId != id)
                throw new InvalidDataException();
            var prepared = PrepareObservation(update.Observation, knownHashes.GetValueOrDefault(id), legacyImages.GetValueOrDefault(id));
            (int Day, int CutoffDay, byte[] Data)? metric = metricInputs.TryGetValue(id, out var mi)
                ? (mi.Day, mi.CutoffDay, Encode(mi.Entries))
                : null;
            return (id, prepared.Sample, prepared.SealedBlob, prepared.BlobHash, prepared.ClearBlob,
                metric, change: update.Change == null ? null : Encode(update.Change));
        }).ToArray());
        var valid = encoded.Where(item => current(item.id)).ToArray();
        if (valid.Length == 0)
            return [];
        using var tx = db.BeginTransaction();
        foreach (var item in valid)
        {
            Write("INSERT OR REPLACE INTO samples VALUES($id,$data)", tx, item.id, item.Sample);
            if (item.ClearBlob)
                Write("DELETE FROM sample_blobs WHERE id=$id", tx, item.id);
            else if (item.SealedBlob != null && item.BlobHash != null)
                WriteBlob(tx, item.id, item.BlobHash, item.SealedBlob);
            if (item.metric is { } mw)
                WriteMetricBucket(tx, item.id, mw.Day, mw.Data, mw.CutoffDay);
            if (item.change != null)
                Append(tx, item.id, item.change);
            else if (updates[item.id] is { ConfirmSince: { } since, Observation.LastAlert: { } stamp })
                Confirm(tx, item.id, since, stamp);
        }
        tx.Commit();
        foreach (var item in valid)
        {
            unreadable.Remove((typeof(Observation), item.id.ToString("N")));
            ApplyBlobState(item.id, item.SealedBlob, item.BlobHash, item.ClearBlob);
        }
        if (valid.Any(x => x.change != null || updates[x.id].ConfirmSince != null))
            HistoryRevision++;
        MaybeMaintain(valid.Length);
        return valid.Select(item => item.id).ToArray();
    }

    public void SaveHealingProposal(HealingProposal proposal)
    {
        if (proposal == null || !proposal.Valid())
            throw new InvalidDataException("유효하지 않은 치유 제안입니다.");
        using var cmd = db.CreateCommand();
        cmd.CommandText = "INSERT OR REPLACE INTO healing_proposals VALUES($id,$digest,$status,$data,$updated)";
        cmd.Parameters.AddWithValue("$id", proposal.WidgetId.ToString("N"));
        cmd.Parameters.AddWithValue("$digest", proposal.DomDigest);
        cmd.Parameters.AddWithValue("$status", (int)proposal.Status);
        cmd.Parameters.AddWithValue("$data", Encode(proposal));
        cmd.Parameters.AddWithValue("$updated", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        cmd.ExecuteNonQuery();
    }

    public void MarkHealingRejected(Guid widgetId, string domDigest)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = "INSERT OR REPLACE INTO healing_proposals VALUES($id,$digest,$status,$data,$updated)";
        cmd.Parameters.AddWithValue("$id", widgetId.ToString("N"));
        cmd.Parameters.AddWithValue("$digest", domDigest ?? "");
        cmd.Parameters.AddWithValue("$status", (int)HealingStatus.Rejected);
        cmd.Parameters.AddWithValue("$data", protect.Seal("{}"u8.ToArray()));
        cmd.Parameters.AddWithValue("$updated", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        cmd.ExecuteNonQuery();
    }

    public bool IsHealingRejected(Guid widgetId, string domDigest)
    {
        if (string.IsNullOrEmpty(domDigest))
            return false;
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT status, dom_digest FROM healing_proposals WHERE id=$id";
        cmd.Parameters.AddWithValue("$id", widgetId.ToString("N"));
        using var reader = cmd.ExecuteReader();
        if (!reader.Read())
            return false;
        return reader.GetInt32(0) == (int)HealingStatus.Rejected &&
            string.Equals(reader.GetString(1), domDigest, StringComparison.Ordinal);
    }

    public HealingProposal? LoadHealingProposal(Guid widgetId)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT status, data FROM healing_proposals WHERE id=$id";
        cmd.Parameters.AddWithValue("$id", widgetId.ToString("N"));
        using var reader = cmd.ExecuteReader();
        if (!reader.Read() || reader.GetInt32(0) != (int)HealingStatus.ProposalReady)
            return null;
        try
        {
            var proposal = Decode<HealingProposal>((byte[])reader[1]);
            return proposal.Valid() && proposal.WidgetId == widgetId ? proposal : null;
        }
        catch (Exception ex) when (BadData(ex))
        {
            return null;
        }
    }

    public Dictionary<Guid, HealingProposal> LoadHealingProposals()
    {
        var result = new Dictionary<Guid, HealingProposal>();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT id, status, data FROM healing_proposals WHERE status=$ready";
        cmd.Parameters.AddWithValue("$ready", (int)HealingStatus.ProposalReady);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            if (!Guid.TryParseExact(reader.GetString(0), "N", out var id))
                continue;
            try
            {
                var proposal = Decode<HealingProposal>((byte[])reader[2]);
                if (proposal.Valid() && proposal.WidgetId == id)
                    result[id] = proposal;
            }
            catch (Exception ex) when (BadData(ex)) { }
        }
        return result;
    }

    public void SavePushToken(Guid widgetId, byte[] tokenHash, PushSourceConfig meta)
    {
        if (widgetId == Guid.Empty || tokenHash is not { Length: 32 } || meta == null || !meta.Valid())
            throw new InvalidDataException("유효하지 않은 Push 토큰 정보입니다.");
        using var cmd = db.CreateCommand();
        cmd.CommandText = "INSERT OR REPLACE INTO push_tokens VALUES($id,$hash,$meta,$seen)";
        cmd.Parameters.AddWithValue("$id", widgetId.ToString("N"));
        cmd.Parameters.AddWithValue("$hash", tokenHash);
        cmd.Parameters.AddWithValue("$meta", Encode(meta));
        cmd.Parameters.AddWithValue("$seen", DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    public byte[]? LoadPushTokenHash(Guid widgetId)
    {
        using var cmd = Command("SELECT token_hash FROM push_tokens WHERE widget_id=$id", null, widgetId, null);
        return cmd.ExecuteScalar() as byte[];
    }

    public Dictionary<Guid, byte[]> LoadAllPushTokenHashes()
    {
        var map = new Dictionary<Guid, byte[]>();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT widget_id, token_hash FROM push_tokens";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            if (Guid.TryParseExact(reader.GetString(0), "N", out var id) && reader[1] is byte[] hash && hash.Length == 32)
                map[id] = hash;
        }
        return map;
    }

    public void TouchPushSeen(Guid widgetId, DateTimeOffset seenUtc)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = "UPDATE push_tokens SET last_seen=$seen WHERE widget_id=$id";
        cmd.Parameters.AddWithValue("$seen", seenUtc.ToUnixTimeSeconds());
        cmd.Parameters.AddWithValue("$id", widgetId.ToString("N"));
        cmd.ExecuteNonQuery();
    }

    public const int MaxTimelapseFramesPerWidget = 180;
    public const long MaxTimelapseBytesPerWidget = 25_000_000;

    public bool SaveTimelapseFrame(Guid widgetId, DateTimeOffset timeUtc, string hash, string mime, byte[] rawBytes, int minIntervalSeconds = 3600)
    {
        if (widgetId == Guid.Empty || rawBytes == null || rawBytes.Length == 0 || string.IsNullOrEmpty(hash))
            return false;
        var ts = timeUtc.ToUnixTimeSeconds();
        var cutoffTs = timeUtc.AddDays(-Metrics.RetentionDays).ToUnixTimeSeconds();

        using (var latest = db.CreateCommand())
        {
            latest.CommandText = "SELECT ts, hash FROM timelapse_frames WHERE id=$id ORDER BY ts DESC LIMIT 1";
            latest.Parameters.AddWithValue("$id", widgetId.ToString("N"));
            using var reader = latest.ExecuteReader();
            if (reader.Read())
            {
                var prevTs = reader.GetInt64(0);
                var prevHash = reader.GetString(1);
                if (string.Equals(prevHash, hash, StringComparison.Ordinal))
                    return false;
                if (minIntervalSeconds > 0 && ts - prevTs < minIntervalSeconds)
                    return false;
            }
        }

        using var tx = db.BeginTransaction();
        using (var ins = db.CreateCommand())
        {
            ins.Transaction = tx;
            ins.CommandText = "INSERT OR REPLACE INTO timelapse_frames VALUES($id,$ts,$hash,$mime,$len,$data)";
            ins.Parameters.AddWithValue("$id", widgetId.ToString("N"));
            ins.Parameters.AddWithValue("$ts", ts);
            ins.Parameters.AddWithValue("$hash", hash);
            ins.Parameters.AddWithValue("$mime", mime);
            ins.Parameters.AddWithValue("$len", rawBytes.Length);
            ins.Parameters.AddWithValue("$data", protect.Seal(rawBytes));
            ins.ExecuteNonQuery();
        }
        using (var prune = db.CreateCommand())
        {
            prune.Transaction = tx;
            prune.CommandText = "DELETE FROM timelapse_frames WHERE id=$id AND ts < $cutoff";
            prune.Parameters.AddWithValue("$id", widgetId.ToString("N"));
            prune.Parameters.AddWithValue("$cutoff", cutoffTs);
            prune.ExecuteNonQuery();
        }

        // Uniform thinning across the 90-day span when exceeding count or byte cap.
        var meta = new List<(long Ts, int Len)>();
        long totalLen = 0;
        using (var list = db.CreateCommand())
        {
            list.Transaction = tx;
            list.CommandText = "SELECT ts, byte_len FROM timelapse_frames WHERE id=$id ORDER BY ts ASC";
            list.Parameters.AddWithValue("$id", widgetId.ToString("N"));
            using var r = list.ExecuteReader();
            while (r.Read())
            {
                var rowTs = r.GetInt64(0);
                var rowLen = r.GetInt32(1);
                meta.Add((rowTs, rowLen));
                totalLen += rowLen;
            }
        }
        while (meta.Count > MaxTimelapseFramesPerWidget || (totalLen > MaxTimelapseBytesPerWidget && meta.Count > 2))
        {
            // Drop the interior frame whose neighbors are closest in time (uniform coverage thinning).
            int dropIdx = 1;
            long smallestGap = long.MaxValue;
            for (int i = 1; i < meta.Count - 1; i++)
            {
                var gap = meta[i + 1].Ts - meta[i - 1].Ts;
                if (gap < smallestGap)
                {
                    smallestGap = gap;
                    dropIdx = i;
                }
            }
            var dropTs = meta[dropIdx].Ts;
            totalLen -= meta[dropIdx].Len;
            meta.RemoveAt(dropIdx);
            using var del = db.CreateCommand();
            del.Transaction = tx;
            del.CommandText = "DELETE FROM timelapse_frames WHERE id=$id AND ts=$ts";
            del.Parameters.AddWithValue("$id", widgetId.ToString("N"));
            del.Parameters.AddWithValue("$ts", dropTs);
            del.ExecuteNonQuery();
        }

        tx.Commit();
        return true;
    }

    public IReadOnlyList<TimelapseFrame> QueryTimelapseFrames(Guid widgetId, DateTimeOffset? sinceUtc = null)
    {
        var cutoff = (sinceUtc ?? DateTimeOffset.UtcNow.AddDays(-Metrics.RetentionDays)).ToUnixTimeSeconds();
        var list = new List<TimelapseFrame>();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT ts, hash, mime, data FROM timelapse_frames WHERE id=$id AND ts >= $cutoff ORDER BY ts ASC";
        cmd.Parameters.AddWithValue("$id", widgetId.ToString("N"));
        cmd.Parameters.AddWithValue("$cutoff", cutoff);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var ts = DateTimeOffset.FromUnixTimeSeconds(reader.GetInt64(0));
            var hash = reader.GetString(1);
            var mime = reader.GetString(2);
            try
            {
                var bytes = protect.Open((byte[])reader[3]);
                list.Add(new TimelapseFrame(widgetId, ts, hash, mime, bytes));
            }
            catch (Exception ex) when (BadData(ex)) { }
        }
        return list;
    }

    public void DeletePushToken(Guid widgetId)
    {
        Write("DELETE FROM push_tokens WHERE widget_id=$id", null, widgetId);
    }

    public void DeleteHealingProposal(Guid widgetId)
    {
        Write("DELETE FROM healing_proposals WHERE id=$id", null, widgetId);
    }

    public void Delete(Guid id)
    {
        Write("DELETE FROM widgets WHERE id=$id", null, id);
        blobHashes.Remove(id);
        HistoryRevision++;
        MaybeMaintain(10);
    }
    public void ClearHistory(IEnumerable<Guid> ids)
    {
        using var tx = db.BeginTransaction();
        foreach (var id in ids)
            Write("DELETE FROM history WHERE id=$id", tx, id);
        tx.Commit();
        HistoryRevision++;
        MaybeMaintain(20);
    }

    void MaybeMaintain(int weight)
    {
        writeCount += weight;
        if (writeCount < 40)
            return;
        writeCount = 0;
        Maintain();
    }

    public void Maintain()
    {
        try
        {
            Write("PRAGMA wal_checkpoint(PASSIVE)", null);
            Write("PRAGMA incremental_vacuum(64)", null);
        }
        catch (SqliteException) { }
    }
    public byte[] Export() => Export(Settings(), Widgets());
    public byte[] Export(Options options, IEnumerable<Widget> widgets)
    {
        var data = Encode(new Backup(1, options, widgets.Where(w => w.RemovedAt == null).ToArray()));
        if (data.Length > 16 * 1024 * 1024)
            throw new InvalidDataException("백업이 너무 큽니다.");
        return data;
    }
    public byte[] ExportPortable(string passphrase) => ExportPortable(Settings(), Widgets(), passphrase);
    public byte[] ExportPortable(Options options, IEnumerable<Widget> widgets, string passphrase)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(new Backup(1, options, widgets.Where(w => w.RemovedAt == null).ToArray()), Wire.Json);
        var data = PortableBackup.Seal(json, passphrase);
        if (data.Length > 16 * 1024 * 1024)
            throw new InvalidDataException("백업이 너무 큽니다.");
        return data;
    }
    public Backup PreviewPortableBackup(byte[] bytes, string passphrase)
    {
        if (bytes.Length > 16 * 1024 * 1024)
            throw new InvalidDataException("백업이 너무 큽니다.");
        var json = PortableBackup.Open(bytes, passphrase);
        var backup = JsonSerializer.Deserialize<Backup>(json, Wire.Json) ??
            throw new InvalidDataException("저장된 내용을 읽을 수 없습니다.");
        return Validate(backup);
    }
    public Backup PreviewBackup(byte[] bytes)
    {
        if (bytes.Length > 16 * 1024 * 1024)
            throw new InvalidDataException("백업이 너무 큽니다.");
        return Validate(Decode<Backup>(bytes));
    }
    static Backup Validate(Backup backup)
    {
        if (backup.Version != 1 || backup.Widgets == null || backup.Options == null ||
            backup.Widgets.Any(w => w == null || w.RemovedAt != null) ||
            backup.Widgets.Select(w => w.Id).Distinct().Count() != backup.Widgets.Length)
            throw new InvalidDataException("호환되지 않는 백업입니다.");
        CheckOptions(backup.Options);
        foreach (var w in backup.Widgets)
            w.Check();
        return backup;
    }
    static bool SameTarget(Widget old, Widget next) => old.Url == next.Url &&
        JsonSerializer.Serialize(old.Target with { AutoEligible = null, Semantic = null }, Wire.Json) ==
        JsonSerializer.Serialize(next.Target with { AutoEligible = null, Semantic = null }, Wire.Json);

    public RestorePreview PlanRestore(Backup data)
    {
        Validate(data);
        var current = Widgets().ToDictionary(w => w.Id);
        var added = new List<string>();
        var changed = new List<string>();
        var conflicts = new List<string>();
        var items = data.Widgets.Select(w =>
        {
            if (unreadable.Contains((typeof(Widget), w.Id.ToString("N"))))
                throw new InvalidDataException("읽을 수 없는 기존 위젯과 충돌합니다. 원본 자료를 보존했습니다.");
            if (!current.TryGetValue(w.Id, out var old))
                added.Add(w.Name);
            else
            {
                if (!SameTarget(old, w))
                    conflicts.Add(w.Name);
                else if (!old.Target.CanRefresh)
                    w = w with { Target = w.Target with { AutoEligible = false }, ManualOnly = true };
                if (JsonSerializer.Serialize(old, Wire.Json) != JsonSerializer.Serialize(w, Wire.Json))
                    changed.Add(w.Name);
            }
            return w;
        }).ToArray();
        return new(data with { Widgets = items }, added.ToArray(), changed.ToArray(), conflicts.ToArray(),
            items.Length - added.Count - changed.Count);
    }

    // The preview is advisory. Validate again before committing and return the
    // effective settings so the UI cannot accidentally re-enable a restricted target.
    public Backup Restore(Backup data)
    {
        var safe = PlanRestore(data).Backup;
        var current = Widgets().ToDictionary(x => x.Id);
        using var tx = db.BeginTransaction();
        WriteOptions(safe.Options, tx);
        var reset = new List<Guid>();
        foreach (var w in safe.Widgets)
        {
            if (current.TryGetValue(w.Id, out var old) && !SameTarget(old, w))
            {
                Write("DELETE FROM samples WHERE id=$id", tx, w.Id);
                Write("DELETE FROM sample_blobs WHERE id=$id", tx, w.Id);
                Write("DELETE FROM metric_buckets WHERE id=$id", tx, w.Id);
                reset.Add(w.Id);
            }
            SaveConfig(w, tx);
        }
        foreach (var w in safe.Widgets)
            SyncWidgetDeps(w, tx);
        tx.Commit();
        historyCache = null;
        unreadable.Remove((typeof(Options), "1"));
        foreach (var id in reset)
        {
            unreadable.Remove((typeof(Observation), id.ToString("N")));
            blobHashes.Remove(id);
        }
        return safe;
    }
    public void Dispose() => db.Dispose();
}
