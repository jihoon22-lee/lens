using Lens.Core;
using static Lens.Test.Fixtures;
using static Lens.Test.Suite;

namespace Lens.Test;

internal static class StoreTests
{
    public static void Register(Suite suite)
    {
        var w = DefaultWidget;
        suite.Run("SQLite restart, bounded history, merge and rollback on invalid backup", () =>
        {
            var folder = Directory.CreateTempSubdirectory("lens-test-");
            try
            {
                var path = Path.Combine(folder.FullName, "app.db");
                byte[] saved;
                using (var store = new Store(path, new TestProtection()))
                {
                    for (int j = 0; j < 57; j++)
                        store.Save(w, Start, new History(w.Id, Now, "old", j.ToString(), null, null, false));
                    saved = store.Export();
                    Check(!System.Text.Encoding.UTF8.GetString(saved).Contains("1,250"));
                }
                using var db = new Store(path, new TestProtection());
                Equal("₩1,250", db.Last(w.Id).Last?.Reading.Text);
                Check(db.History().Count == 50 && db.History()[0].After == "56");
                var second = w with { Id = Guid.NewGuid(), Name = "둘" };
                db.Save(second);
                var backup = db.PreviewBackup(saved);
                db.Restore(backup);
                Check(db.Widgets().Count() == 2 && db.History(w.Id).Count == 50);
                Throws<InvalidDataException>(() => db.Restore(backup with
                {
                    Widgets = [w with { Name = "changed" }, second with { Interval = 0 }]
                }));
                Equal(w.Name, db.Widgets().First().Name);
                db.Delete(w.Id);
                Check(db.History().Count == 0 && db.Widgets().Single().Id == second.Id);
            }
            finally { folder.Delete(true); }
        });
        suite.Run("delayed preparation cannot resurrect deleted widgets or undo layout", () =>
        {
            using var store = new Store(":memory:", new TestProtection());
            var moved = w with { Layout = w.Layout with { X = 250 } };
            store.Save(moved);
            var update = new Assessment(Start, null, false);
            var other = Guid.NewGuid();
            var committed = store.SaveReadings(new Dictionary<Guid, Assessment> { [w.Id] = update, [other] = update }, id => id != other)
                .GetAwaiter().GetResult();
            Check(committed.Single() == w.Id && store.Widgets().Single().Layout.X == 250);
            Check(store.Last(other).Last == null && store.Last(w.Id).Last?.Reading.Text == First.Reading.Text);
        });
        suite.Run("one unreadable row does not hide healthy widgets, observations or history", () =>
        {
            var folder = Directory.CreateTempSubdirectory("lens-damage-");
            try
            {
                var path = Path.Combine(folder.FullName, "board.sqlite");
                var bad = w with { Id = Guid.NewGuid(), Name = "broken" };
                var missing = w with { Id = Guid.NewGuid(), Name = "missing" };
                using var store = new Store(path, new TestProtection());
                store.Save(new Options());
                foreach (var item in new[] { w, bad, missing })
                    store.Save(item, Start, new History(item.Id, Now, "1", "2", null, null, false));
                using (var sql = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path};Pooling=False"))
                {
                    sql.Open();
                    using var cmd = sql.CreateCommand();
                    cmd.CommandText = """
                        UPDATE widgets SET config=x'ff' WHERE id=$bad;
                        UPDATE samples SET data=x'7b7d00' WHERE id=$missing;
                        UPDATE settings SET data=x'00';
                        UPDATE history SET data=x'00' WHERE id=$bad;
                        """;
                    cmd.Parameters.AddWithValue("$bad", bad.Id.ToString("N"));
                    cmd.Parameters.AddWithValue("$missing", missing.Id.ToString("N"));
                    cmd.ExecuteNonQuery();
                }
                Check(store.Widgets().Count() == 2 && store.History().Count == 2);
                Check(store.Last(w.Id).Last?.Reading.Text == First.Reading.Text);
                Check(store.Last(missing.Id).Error.Length > 0 && store.SampleDamaged(missing.Id));
                Check(store.Settings().Theme == "system" && store.SettingsDamaged && store.UnreadableCount == 4);
                Check(store.Widgets().Count() == 2 && store.UnreadableCount == 4);
                Throws<InvalidDataException>(() => store.PlanRestore(new Backup(1, new(), [bad])));
                store.Save(new Options());
                store.Save(missing, Start);
                Check(!store.SettingsDamaged && !store.SampleDamaged(missing.Id));
            }
            finally { folder.Delete(true); }
        });
        suite.Run("preview differentiates conflicts, keeps restricted targets and drops only replaced samples", () =>
        {
            using var store = new Store(":memory:", new TestProtection());
            var restricted = w with { Target = w.Target with { AutoEligible = false } };
            store.Save(restricted, Start, new History(w.Id, Now, "1", "2", null, null, false));
            var other = w with { Id = Guid.NewGuid(), Name = "second" };
            var preview = store.PlanRestore(new Backup(1, new(), [w, other]));
            Check(preview.Added.Single() == "second" && preview.ReplacedTargets.Length == 0);
            store.Restore(preview.Backup);
            Check(store.Widgets().First().DirectOnly && store.Last(w.Id).Last != null);
            var changed = store.PlanRestore(new Backup(1, new(), [w with { Url = "https://example.test/new" }]));
            Check(changed.Changed.Length == 1 && changed.ReplacedTargets.Length == 1);
            store.Restore(changed.Backup);
            Check(store.Last(w.Id).Last == null && store.History(w.Id).Count == 1 && store.Widgets().Count() == 2);
        });
        suite.Run("a protection failure midway through restore rolls back both settings and widget edits", () =>
        {
            var protection = new TestProtection();
            using var store = new Store(":memory:", protection);
            store.Save(w, Start);
            store.Save(new Options { Theme = "dark" });
            protection.RemainingWrites = 2;
            Throws<System.Security.Cryptography.CryptographicException>(() => store.Restore(new Backup(1, new Options { Theme = "light" },
                [w with { Name = "changed", Url = "https://example.test/different" }, w with { Id = Guid.NewGuid() }])));
            Check(store.Settings().Theme == "dark" && store.Widgets().Single().Name == w.Name &&
                store.Last(w.Id).Last?.Reading.Text == First.Reading.Text);
        });
        suite.Run("history cache reuses decoded rows and invalidates on updates or clears", () =>
        {
            using var store = new Store(":memory:", new TestProtection());
            store.Save(w, Start, new History(w.Id, Now, "1", "2", null, null, false));
            var firstRead = store.History(w.Id);
            var secondRead = store.History(w.Id);
            Check(ReferenceEquals(firstRead, secondRead));
            store.Save(w, Start, new History(w.Id, Now.AddMinutes(1), "2", "3", null, null, false));
            var thirdRead = store.History(w.Id);
            Check(!ReferenceEquals(firstRead, thirdRead) && thirdRead.Count == 2 && thirdRead[0].After == "3");
            store.ClearHistory([w.Id]);
            Equal(0, store.History(w.Id).Count);
        });
        suite.Run("portable backup encrypts with passphrase and rejects wrong password or tampering", () =>
        {
            using var store = new Store(":memory:", new TestProtection());
            store.Save(w with { Style = new WidgetStyle { Card = CardStyle.Glass, ShowHeader = true, Accent = "blue" } }, Start);
            Throws<InvalidDataException>(() => store.ExportPortable("short"));
            var bytes = store.ExportPortable("correct-horse-battery");
            Check(PortableBackup.IsPortable(bytes));
            Check(!System.Text.Encoding.UTF8.GetString(bytes).Contains(w.Name));
            var restored = store.PreviewPortableBackup(bytes, "correct-horse-battery");
            Equal(1, restored.Widgets.Length);
            Equal("blue", restored.Widgets[0].Style.Accent);
            Throws<InvalidDataException>(() => store.PreviewPortableBackup(bytes, "wrong-passphrase"));
            var tampered = (byte[])bytes.Clone();
            tampered[^1] ^= 0xFF;
            Throws<InvalidDataException>(() => store.PreviewPortableBackup(tampered, "correct-horse-battery"));
        });
        suite.Run("v0.1.0 SQLite database and backup v1 open cleanly with v0.2.0 defaults", () =>
        {
            var folder = Directory.CreateTempSubdirectory("lens-v010-");
            try
            {
                var path = Path.Combine(folder.FullName, "board.sqlite");
                var id = Guid.NewGuid();
                var idHex = id.ToString("N");
                using (var sql = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path};Pooling=False"))
                {
                    sql.Open();
                    using var cmd = sql.CreateCommand();
                    cmd.CommandText = """
                        PRAGMA user_version=1;
                        CREATE TABLE widgets (id TEXT PRIMARY KEY, config BLOB NOT NULL);
                        CREATE TABLE samples (id TEXT PRIMARY KEY REFERENCES widgets(id) ON DELETE CASCADE, data BLOB NOT NULL);
                        CREATE TABLE history (seq INTEGER PRIMARY KEY,id TEXT REFERENCES widgets(id) ON DELETE CASCADE,data BLOB NOT NULL);
                        CREATE INDEX widget_history ON history(id,seq DESC);
                        CREATE TABLE settings (id INTEGER PRIMARY KEY CHECK(id=1), data BLOB NOT NULL);
                        """;
                    cmd.ExecuteNonQuery();
                    void Put(string q, string? k, string json)
                    {
                        using var ins = sql.CreateCommand();
                        ins.CommandText = q;
                        if (k != null)
                            ins.Parameters.AddWithValue("$id", k);
                        ins.Parameters.AddWithValue("$data", System.Text.Encoding.UTF8.GetBytes(json));
                        ins.ExecuteNonQuery();
                    }
                    Put("INSERT INTO settings VALUES(1,$data)", null, """{"theme":"dark","pausedGroups":[],"hiddenGroups":[],"quiet":false,"quietFrom":"22:00:00","quietUntil":"08:00:00"}""");
                    Put("INSERT INTO widgets VALUES($id,$data)", idHex,
                        $$$"""{"id":"{{{id}}}","name":"v0.1.0 좌석","group":"도서관","url":"https://example.test/seats","target":{"v":1,"autoEligible":true,"tag":"span","path":"span#free","attrs":{"id":"free"},"label":"","title":"","rowKey":"","keyColumn":"","column":"","headers":[],"parentId":"","scope":"","classes":[],"numeric":true,"kind":"value","region":null,"offset":null,"viewport":[1200,800]},"interval":5,"manualOnly":false,"paused":false,"removedAt":null,"compact":true,"columns":[],"rowKeys":[],"limit":8,"rule":{"mode":5,"term":"3","consecutive":1,"cooldownMinutes":0},"layout":{"x":40,"y":60,"width":360,"height":220,"dpi":96,"placed":true,"top":false,"locked":false,"passThrough":false,"hidden":false,"opacity":1,"zoom":1}}""");
                    Put("INSERT INTO samples VALUES($id,$data)", idHex,
                        """{"last":null,"attempted":"2026-12-28T00:00:00Z","error":"","networkFailures":0,"missedFrom":null,"missedUntil":null,"added":[],"pending":null,"lastAlert":null,"trend":[10,12]}""");
                    Put("INSERT INTO history(id,data) VALUES($id,$data)", idHex,
                        $$"""{"widgetId":"{{id}}","time":"2026-12-28T00:00:00Z","before":"10","after":"12","beforePreview":null,"afterPreview":null,"alert":false,"summary":"증감  +2","alertedAt":null}""");
                }
                using var store = new Store(path, new TestProtection());
                Check(!store.NeedsUpgrade && store.UnreadableCount == 0);
                var opts = store.Settings();
                Equal("dark", opts.Theme);
                Equal((uint)0x0003, opts.HotkeyModifiers);
                Equal((uint)0x4C, opts.HotkeyKey);
                Equal(BatteryPolicy.Normal, opts.Battery);
                Equal(0, opts.Presets.Length);
                var loaded = store.Widgets().Single();
                Equal("v0.1.0 좌석", loaded.Name);
                Equal(CardStyle.Default, loaded.Style.Card);
                Equal(VisualSensitivity.Normal, loaded.Rule.Sensitivity);
                Check(loaded.ActiveHours == null && loaded.Layout.MonitorLayouts == null);
                var obs = store.Last(id);
                Equal(ErrorKind.None, obs.FailureKind);
                Equal(2, obs.Trend.Length);
                Equal(1, store.History(id).Count);
            }
            finally { folder.Delete(true); }
        });
        suite.Run("sample_blobs deduplicates unchanged images, lazy loads on demand and survives reopen", () =>
        {
            var folder = Directory.CreateTempSubdirectory("lens-blobs-");
            try
            {
                var path = Path.Combine(folder.FullName, "board.sqlite");
                var imgA = Enumerable.Range(0, 4096).Select(i => (byte)(i % 251)).ToArray();
                var imgB = Enumerable.Range(0, 4096).Select(i => (byte)((i + 17) % 251)).ToArray();
                var snapA = First with { Image = imgA, ImageHash = Snapshot.ComputeHash(imgA) };
                var snapB = First with { Image = imgB, ImageHash = Snapshot.ComputeHash(imgB) };
                using (var store = new Store(path, new TestProtection()))
                {
                    store.Save(w, Start with { Last = snapA });
                    Equal(1, store.BlobsWritten);
                    Equal(0, store.BlobsReused);
                    for (int i = 0; i < 10; i++)
                        store.Save(w, Start with { Last = snapA });
                    for (int i = 0; i < 9; i++)
                    {
                        var obsStripped = Start with { Last = snapA.WithoutImage() };
                        store.SaveReadings(new Dictionary<Guid, Assessment> { [w.Id] = new(obsStripped, null, false) }, _ => true)
                            .GetAwaiter().GetResult();
                    }
                    Equal(1, store.BlobsWritten);
                    Equal(19, store.BlobsReused);
                    var light = store.Last(w.Id, includeImage: false);
                    Check(light.Last!.Image.Length == 0 && light.Last.ImageHash == snapA.ImageHash);
                    Check(store.LoadImage(w.Id)!.SequenceEqual(imgA));
                    Check(store.Last(w.Id).Last!.Image.SequenceEqual(imgA));
                    store.Save(w, Start with { Last = snapB });
                    Equal(2, store.BlobsWritten);
                    Check(store.LoadImage(w.Id)!.SequenceEqual(imgB));
                    Check(store.DatabaseBytes() > 0);
                }
                using (var reopened = new Store(path, new TestProtection()))
                {
                    Check(reopened.Last(w.Id).Last!.Image.SequenceEqual(imgB));
                    reopened.Save(w, Start with { Last = snapB });
                    Equal(0, reopened.BlobsWritten);
                    Equal(1, reopened.BlobsReused);
                    reopened.Delete(w.Id);
                    Check(reopened.LoadImage(w.Id) == null);
                }
            }
            finally { folder.Delete(true); }
        });
        suite.Run("SaveBatch commits widgets and options atomically and rolls back on error", () =>
        {
            var protection = new TestProtection();
            using var store = new Store(":memory:", protection);
            var batch = Enumerable.Range(0, 8).Select(i => w with { Id = Guid.NewGuid(), Name = "W" + i }).ToArray();
            store.SaveBatch(batch, new Options { Theme = "dark" });
            Equal(8, store.Widgets().Count());
            Equal("dark", store.Settings().Theme);
            Throws<InvalidDataException>(() => store.SaveBatch([batch[0] with { Name = "changed" }, batch[1] with { Interval = 0 }], new Options { Theme = "light" }));
            Equal("W0", store.Widgets().First(x => x.Id == batch[0].Id).Name);
            Equal("dark", store.Settings().Theme);
            protection.RemainingWrites = 2;
            Throws<System.Security.Cryptography.CryptographicException>(() =>
                store.SaveBatch([batch[0] with { Name = "a" }, batch[1] with { Name = "b" }, batch[2] with { Name = "c" }]));
            Equal("W0", store.Widgets().First(x => x.Id == batch[0].Id).Name);
        });
        suite.Run("v0.2.0 inline image migrates lazily to sample_blobs without data loss", () =>
        {
            var folder = Directory.CreateTempSubdirectory("lens-v020-inline-");
            try
            {
                var path = Path.Combine(folder.FullName, "board.sqlite");
                var id = Guid.NewGuid();
                var idHex = id.ToString("N");
                var inlineImg = new byte[] { 137, 80, 78, 71, 13, 10, 26, 10, 1, 2, 3, 4 };
                using (var sql = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path};Pooling=False"))
                {
                    sql.Open();
                    using var cmd = sql.CreateCommand();
                    cmd.CommandText = """
                        PRAGMA user_version=1;
                        CREATE TABLE widgets (id TEXT PRIMARY KEY, config BLOB NOT NULL);
                        CREATE TABLE samples (id TEXT PRIMARY KEY REFERENCES widgets(id) ON DELETE CASCADE, data BLOB NOT NULL);
                        CREATE TABLE history (seq INTEGER PRIMARY KEY,id TEXT REFERENCES widgets(id) ON DELETE CASCADE,data BLOB NOT NULL);
                        CREATE INDEX widget_history ON history(id,seq DESC);
                        CREATE TABLE settings (id INTEGER PRIMARY KEY CHECK(id=1), data BLOB NOT NULL);
                        """;
                    cmd.ExecuteNonQuery();
                    var widgetJson = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(w with { Id = id }, Wire.Json);
                    var obsJson = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(
                        Start with { Last = First with { Image = inlineImg, ImageHash = "" } }, Wire.Json);
                    using (var insW = sql.CreateCommand())
                    {
                        insW.CommandText = "INSERT INTO widgets VALUES($id,$data)";
                        insW.Parameters.AddWithValue("$id", idHex);
                        insW.Parameters.AddWithValue("$data", widgetJson);
                        insW.ExecuteNonQuery();
                    }
                    using (var insS = sql.CreateCommand())
                    {
                        insS.CommandText = "INSERT INTO samples VALUES($id,$data)";
                        insS.Parameters.AddWithValue("$id", idHex);
                        insS.Parameters.AddWithValue("$data", obsJson);
                        insS.ExecuteNonQuery();
                    }
                }
                using var store = new Store(path, new TestProtection());
                var light = store.Last(id, includeImage: false);
                Check(light.Last!.Image.Length == 0 && light.Last.ImageHash == Snapshot.ComputeHash(inlineImg));
                Check(store.LoadImage(id)!.SequenceEqual(inlineImg));
                // Saving stripped observation (e.g. Mute before refresh) must preserve and promote legacy inline blob.
                store.Save(w with { Id = id }, light with { MutedUntil = Now.AddHours(1) });
                Equal(1, store.BlobsWritten);
                Check(store.LoadImage(id)!.SequenceEqual(inlineImg));
            }
            finally { folder.Delete(true); }
        });
    }
}
