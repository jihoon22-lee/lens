using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Lens.Core;

public interface IProtection
{
    byte[] Seal(byte[] bytes);
    byte[] Open(byte[] bytes);
}

public sealed record Backup(int Version, Options Options, Widget[] Widgets);
public sealed class Store : IDisposable
{
    readonly SqliteConnection db;
    readonly IProtection protect;

    public Store(string path, IProtection protection)
    {
        protect = protection;
        db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        db.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            PRAGMA foreign_keys=ON;
            PRAGMA busy_timeout=3000;
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS widgets (id TEXT PRIMARY KEY, config BLOB NOT NULL);
            CREATE TABLE IF NOT EXISTS samples (id TEXT PRIMARY KEY REFERENCES widgets(id) ON DELETE CASCADE, data BLOB NOT NULL);
            CREATE TABLE IF NOT EXISTS history (seq INTEGER PRIMARY KEY,id TEXT REFERENCES widgets(id) ON DELETE CASCADE,data BLOB NOT NULL);
            CREATE INDEX IF NOT EXISTS widget_history ON history(id,seq DESC);
            CREATE TABLE IF NOT EXISTS settings (id INTEGER PRIMARY KEY CHECK(id=1), data BLOB NOT NULL);
            """;
        cmd.ExecuteNonQuery();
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
    List<T> Read<T>(string sql, Guid? id = null)
    {
        using var cmd = Command(sql, null, id, null);
        using var rows = cmd.ExecuteReader();
        var result = new List<T>();
        while (rows.Read())
            result.Add(Decode<T>((byte[])rows[0]));
        return result;
    }

    public IEnumerable<Widget> Widgets() => Read<Widget>("SELECT config FROM widgets ORDER BY rowid");
    public Observation Last(Guid id) => Read<Observation>("SELECT data FROM samples WHERE id=$id", id).SingleOrDefault() ?? new();
    public Options Settings() => Read<Options>("SELECT data FROM settings").SingleOrDefault() ?? new();
    public long HistoryRevision { get; private set; }
    public IReadOnlyList<History> History(Guid? id = null) =>
        Read<History>(id.HasValue ? "SELECT data FROM history WHERE id=$id ORDER BY seq DESC LIMIT 50" :
            "SELECT data FROM history ORDER BY seq DESC LIMIT 100", id);

    public void Save(Options options) => WriteOptions(options, null);

    void WriteOptions(Options options, SqliteTransaction? tx)
    {
        if (options.Theme is not ("light" or "dark" or "system") || options.PausedGroups == null || options.HiddenGroups == null ||
            options.HiddenGroups.Concat(options.PausedGroups).Any(group => group is not { Length: > 0 and <= 60 }))
            throw new InvalidDataException("테마를 확인하세요.");
        Write("INSERT OR REPLACE INTO settings VALUES(1,$data)", tx, null, Encode(options));
    }

    void SaveConfig(Widget w, SqliteTransaction tx)
    {
        w.Check();
        Write("INSERT INTO widgets VALUES($id,$data) ON CONFLICT(id) DO UPDATE SET config=excluded.config", tx, w.Id, Encode(w));
    }
    public void Save(Widget widget, Observation? sample = null, History? change = null, DateTimeOffset? confirmSince = null)
    {
        using var tx = db.BeginTransaction();
        SaveConfig(widget, tx);
        if (sample != null)
            Write("INSERT OR REPLACE INTO samples VALUES($id,$data)", tx, widget.Id, Encode(sample));
        if (change != null)
        {
            if (change.WidgetId != widget.Id)
                throw new InvalidDataException();
            Append(tx, widget.Id, Encode(change));
        }
        if (confirmSince.HasValue && sample?.LastAlert is { } stamp)
            Confirm(tx, widget.Id, confirmSince.Value, stamp);
        tx.Commit();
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
        var latest = Decode<History>(data);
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
        var encoded = await Task.Run(() => updates.Select(pair =>
        {
            var (id, update) = pair;
            if (update.Change != null && update.Change.WidgetId != id)
                throw new InvalidDataException();
            return (id, sample: Encode(update.Observation), change: update.Change == null ? null : Encode(update.Change));
        }).ToArray());
        var valid = encoded.Where(item => current(item.id)).ToArray();
        if (valid.Length == 0)
            return [];
        using var tx = db.BeginTransaction();
        foreach (var item in valid)
        {
            Write("INSERT OR REPLACE INTO samples VALUES($id,$data)", tx, item.id, item.sample);
            if (item.change != null)
                Append(tx, item.id, item.change);
            else if (updates[item.id] is { ConfirmSince: { } since, Observation.LastAlert: { } stamp })
                Confirm(tx, item.id, since, stamp);
        }
        tx.Commit();
        if (valid.Any(x => x.change != null || updates[x.id].ConfirmSince != null))
            HistoryRevision++;
        return valid.Select(item => item.id).ToArray();
    }

    public void Delete(Guid id) { Write("DELETE FROM widgets WHERE id=$id", null, id); HistoryRevision++; }
    public void ClearHistory(IEnumerable<Guid> ids)
    {
        using var tx = db.BeginTransaction();
        foreach (var id in ids)
            Write("DELETE FROM history WHERE id=$id", tx, id);
        tx.Commit();
        HistoryRevision++;
    }
    public byte[] Export() => Encode(new Backup(1, Settings(), Widgets().Where(w => w.RemovedAt == null).ToArray()));
    public Backup PreviewBackup(byte[] bytes)
    {
        if (bytes.Length > 16 * 1024 * 1024)
            throw new InvalidDataException("백업이 너무 큽니다.");
        var backup = Decode<Backup>(bytes);
        if (backup.Version != 1 || backup.Widgets == null || backup.Options == null ||
           backup.Widgets.Select(w => w.Id).Distinct().Count() != backup.Widgets.Length)
            throw new InvalidDataException("호환되지 않는 백업입니다.");
        foreach (var w in backup.Widgets)
            w.Check();
        return backup;
    }

    // Merge by id. Keep unrelated widgets and the local change history.
    public void Restore(Backup data)
    {
        var current = Widgets().ToDictionary(x => x.Id);
        using var tx = db.BeginTransaction();
        WriteOptions(data.Options, tx);
        foreach (var w in data.Widgets)
        {
            if (current.TryGetValue(w.Id, out var old) && (old.Url != w.Url ||
               JsonSerializer.Serialize(old.Target, Wire.Json) != JsonSerializer.Serialize(w.Target, Wire.Json)))
                Write("DELETE FROM samples WHERE id=$id", tx, w.Id);
            SaveConfig(w, tx);
        }
        tx.Commit();
    }
    public void Dispose() => db.Dispose();
}
