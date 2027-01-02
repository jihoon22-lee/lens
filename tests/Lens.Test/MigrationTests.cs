using Lens.Core;
using Microsoft.Data.Sqlite;
using static Lens.Test.Fixtures;
using static Lens.Test.Suite;

namespace Lens.Test;

internal static class MigrationTests
{
    public static void Register(Suite suite)
    {
        suite.Run("SQLite v2 database migrates losslessly to v3 with healing_proposals", () =>
        {
            var folder = Directory.CreateTempSubdirectory("lens-v2-v3-");
            try
            {
                var path = Path.Combine(folder.FullName, "board.sqlite");
                var id = DefaultWidget.Id;
                using (var sql = new SqliteConnection($"Data Source={path};Pooling=False"))
                {
                    sql.Open();
                    using var cmd = sql.CreateCommand();
                    cmd.CommandText = """
                        PRAGMA user_version=2;
                        CREATE TABLE widgets (id TEXT PRIMARY KEY, config BLOB NOT NULL);
                        CREATE TABLE samples (id TEXT PRIMARY KEY REFERENCES widgets(id) ON DELETE CASCADE, data BLOB NOT NULL);
                        CREATE TABLE sample_blobs (id TEXT PRIMARY KEY REFERENCES widgets(id) ON DELETE CASCADE, hash TEXT NOT NULL, data BLOB NOT NULL);
                        CREATE TABLE history (seq INTEGER PRIMARY KEY,id TEXT REFERENCES widgets(id) ON DELETE CASCADE,data BLOB NOT NULL);
                        CREATE INDEX widget_history ON history(id,seq DESC);
                        CREATE TABLE metric_buckets (id TEXT NOT NULL REFERENCES widgets(id) ON DELETE CASCADE, day INTEGER NOT NULL, data BLOB NOT NULL, PRIMARY KEY(id, day));
                        CREATE TABLE settings (id INTEGER PRIMARY KEY CHECK(id=1), data BLOB NOT NULL);
                        """;
                    cmd.ExecuteNonQuery();
                    var wJson = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(DefaultWidget, Wire.Json);
                    using var ins = sql.CreateCommand();
                    ins.CommandText = "INSERT INTO widgets VALUES($id,$data)";
                    ins.Parameters.AddWithValue("$id", id.ToString("N"));
                    ins.Parameters.AddWithValue("$data", wJson);
                    ins.ExecuteNonQuery();
                }

                using (var store = new Store(path, new TestProtection()))
                {
                    Equal(id, store.Widgets().Single().Id);
                    var candAnchor = new Anchor { Tag = "span", Label = "남은 좌석" };
                    var reading = new Reading { Clip = new(0, 0, 100, 40), Kind = "value", Text = "9석" };
                    var proposal = new HealingProposal(
                        id,
                        Now,
                        DefaultWidget.Url,
                        "deadbeef01234567",
                        [new HealingCandidate(0, candAnchor, reading, 0.85, "라벨 일치", "heuristic")],
                        null,
                        null,
                        "missing");
                    store.SaveHealingProposal(proposal);
                    Check(store.LoadHealingProposal(id) != null);
                    Equal(1, store.LoadHealingProposals().Count);

                    store.MarkHealingRejected(id, "deadbeef01234567");
                    Check(store.IsHealingRejected(id, "deadbeef01234567"));
                    Check(!store.IsHealingRejected(id, "otherdigest00000"));
                    Check(store.LoadHealingProposal(id) == null);
                    Equal(0, store.LoadHealingProposals().Count);

                    // Save again then verify ON DELETE CASCADE cleans up healing_proposals.
                    store.SaveHealingProposal(proposal);
                    store.Delete(id);
                    Equal(0, store.LoadHealingProposals().Count);
                    Check(!store.IsHealingRejected(id, "deadbeef01234567"));
                }

                using (var check = new SqliteConnection($"Data Source={path};Pooling=False"))
                {
                    check.Open();
                    using var ver = check.CreateCommand();
                    ver.CommandText = "PRAGMA user_version";
                    Equal(5L, Convert.ToInt64(ver.ExecuteScalar()));
                }
            }
            finally { folder.Delete(true); }
        });

        suite.Run("SQLite v3 migrates to v4 with widget_deps and push_tokens cascade cleanup", () =>
        {
            var folder = Directory.CreateTempSubdirectory("lens-v3-v4-");
            try
            {
                var path = Path.Combine(folder.FullName, "board.sqlite");
                var src = DefaultWidget with { Id = Guid.NewGuid(), Name = "Source" };
                var derived = DefaultWidget with
                {
                    Id = Guid.NewGuid(),
                    Name = "Derived",
                    Url = Wire.FormulaUrl,
                    Source = SourceKind.Formula,
                    Formula = new FormulaSource { Expression = "w('s') * 10", Bindings = new() { ["s"] = src.Id } }
                };
                using (var sql = new SqliteConnection($"Data Source={path};Pooling=False"))
                {
                    sql.Open();
                    using var cmd = sql.CreateCommand();
                    cmd.CommandText = """
                        PRAGMA user_version=3;
                        CREATE TABLE widgets (id TEXT PRIMARY KEY, config BLOB NOT NULL);
                        CREATE TABLE samples (id TEXT PRIMARY KEY REFERENCES widgets(id) ON DELETE CASCADE, data BLOB NOT NULL);
                        CREATE TABLE sample_blobs (id TEXT PRIMARY KEY REFERENCES widgets(id) ON DELETE CASCADE, hash TEXT NOT NULL, data BLOB NOT NULL);
                        CREATE TABLE history (seq INTEGER PRIMARY KEY,id TEXT REFERENCES widgets(id) ON DELETE CASCADE,data BLOB NOT NULL);
                        CREATE INDEX widget_history ON history(id,seq DESC);
                        CREATE TABLE metric_buckets (id TEXT NOT NULL REFERENCES widgets(id) ON DELETE CASCADE, day INTEGER NOT NULL, data BLOB NOT NULL, PRIMARY KEY(id, day));
                        CREATE TABLE healing_proposals (id TEXT PRIMARY KEY REFERENCES widgets(id) ON DELETE CASCADE, dom_digest TEXT NOT NULL, status INTEGER NOT NULL, data BLOB NOT NULL, updated_at INTEGER NOT NULL);
                        CREATE TABLE settings (id INTEGER PRIMARY KEY CHECK(id=1), data BLOB NOT NULL);
                        """;
                    cmd.ExecuteNonQuery();
                }

                using (var store = new Store(path, new TestProtection()))
                {
                    store.SaveBatch([derived, src]);
                    var deps = store.LoadWidgetDeps();
                    Check(deps.TryGetValue(derived.Id, out var list) && list.SequenceEqual([src.Id]));
                    store.Delete(src.Id);
                    Equal(0, store.LoadWidgetDeps().Count);
                }

                using (var sql = new SqliteConnection($"Data Source={path};Pooling=False"))
                {
                    sql.Open();
                    using var cmd = sql.CreateCommand();
                    cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='push_tokens'";
                    Equal(1L, Convert.ToInt64(cmd.ExecuteScalar()));
                }
            }
            finally { folder.Delete(true); }
        });

        suite.Run("SQLite v4 migrates to v5 with timelapse_frames dedup, 180-frame uniform thinning and cascade delete", () =>
        {
            var folder = Directory.CreateTempSubdirectory("lens-v4-v5-");
            try
            {
                var path = Path.Combine(folder.FullName, "board.sqlite");
                var w = DefaultWidget with { Id = Guid.NewGuid(), Target = new Anchor { Tag = "canvas", Kind = "area", Attrs = new() { ["id"] = "chart" } } };
                using (var sql = new SqliteConnection($"Data Source={path};Pooling=False"))
                {
                    sql.Open();
                    using var cmd = sql.CreateCommand();
                    cmd.CommandText = """
                        PRAGMA user_version=4;
                        CREATE TABLE widgets (id TEXT PRIMARY KEY, config BLOB NOT NULL);
                        CREATE TABLE samples (id TEXT PRIMARY KEY REFERENCES widgets(id) ON DELETE CASCADE, data BLOB NOT NULL);
                        CREATE TABLE sample_blobs (id TEXT PRIMARY KEY REFERENCES widgets(id) ON DELETE CASCADE, hash TEXT NOT NULL, data BLOB NOT NULL);
                        CREATE TABLE history (seq INTEGER PRIMARY KEY,id TEXT REFERENCES widgets(id) ON DELETE CASCADE,data BLOB NOT NULL);
                        CREATE INDEX widget_history ON history(id,seq DESC);
                        CREATE TABLE metric_buckets (id TEXT NOT NULL REFERENCES widgets(id) ON DELETE CASCADE, day INTEGER NOT NULL, data BLOB NOT NULL, PRIMARY KEY(id, day));
                        CREATE TABLE healing_proposals (id TEXT PRIMARY KEY REFERENCES widgets(id) ON DELETE CASCADE, dom_digest TEXT NOT NULL, status INTEGER NOT NULL, data BLOB NOT NULL, updated_at INTEGER NOT NULL);
                        CREATE TABLE widget_deps (derived_id TEXT NOT NULL REFERENCES widgets(id) ON DELETE CASCADE, source_id TEXT NOT NULL REFERENCES widgets(id) ON DELETE CASCADE, PRIMARY KEY(derived_id, source_id));
                        CREATE INDEX idx_widget_deps_source ON widget_deps(source_id);
                        CREATE TABLE push_tokens (widget_id TEXT PRIMARY KEY REFERENCES widgets(id) ON DELETE CASCADE, token_hash BLOB NOT NULL, meta BLOB NOT NULL, last_seen INTEGER);
                        CREATE TABLE settings (id INTEGER PRIMARY KEY CHECK(id=1), data BLOB NOT NULL);
                        """;
                    cmd.ExecuteNonQuery();
                }

                using (var store = new Store(path, new TestProtection()))
                {
                    store.Save(w);
                    var baseTime = Now;
                    Check(store.SaveTimelapseFrame(w.Id, baseTime, "h0", "image/png", [1, 2, 3], minIntervalSeconds: 0));
                    // Duplicate hash is skipped.
                    Check(!store.SaveTimelapseFrame(w.Id, baseTime.AddHours(1), "h0", "image/png", [1, 2, 3], minIntervalSeconds: 0));
                    // Insert 195 unique frames across ~8 days -> thinned down to 180 while keeping endpoints.
                    for (int i = 1; i <= 195; i++)
                        Check(store.SaveTimelapseFrame(w.Id, baseTime.AddHours(i), $"h{i}", "image/png", [(byte)(i & 0xFF), 2, 3], minIntervalSeconds: 0));
                    var frames = store.QueryTimelapseFrames(w.Id, baseTime.AddDays(-1));
                    Equal(Store.MaxTimelapseFramesPerWidget, frames.Count);
                    Equal("h0", frames[0].Hash);
                    Equal("h195", frames[^1].Hash);

                    // Cascade delete removes all frames.
                    store.Delete(w.Id);
                    Equal(0, store.QueryTimelapseFrames(w.Id, baseTime.AddDays(-1)).Count);
                }
            }
            finally { folder.Delete(true); }
        });

        suite.Run("Store rejects remote LocalAi endpoint and invalid RssHubBaseUrl", () =>
        {
            using var store = new Store(":memory:", new TestProtection());
            Throws<InvalidDataException>(() => store.Save(new Options
            {
                LocalAi = new LocalAiOptions { Endpoint = "https://remote.example.com" }
            }));
            Throws<InvalidDataException>(() => store.Save(new Options
            {
                RssHubBaseUrl = "javascript:alert(1)"
            }));
            store.Save(new Options
            {
                RssHubBaseUrl = "https://rsshub.example.org",
                LocalAi = new LocalAiOptions { Enabled = true, Endpoint = "http://127.0.0.1:11434", Model = "qwen2.5:3b" }
            });
            Equal("https://rsshub.example.org", store.Settings().RssHubBaseUrl);
            Check(store.Settings().LocalAi.Enabled);
        });
    }
}
