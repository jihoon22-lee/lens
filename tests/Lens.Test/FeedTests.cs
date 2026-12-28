using System.Net;
using Lens.Core;
using static Lens.Test.Suite;

namespace Lens.Test;

internal static class FeedTests
{
    public static void Register(Suite suite)
    {
        suite.Run("FeedParser extracts JSON Pointer scalars, arrays and custom fields strictly", () =>
        {
            const string json = """
                {
                  "rates": { "KRW": 1345.5, "a/b": 42, "tilde~key": "ok" },
                  "items": [
                    { "name": "Alpha", "price": 100, "extra": true },
                    { "name": "Beta", "price": 250, "extra": false }
                  ],
                  "tags": ["fast", "local"]
                }
                """;
            var scalar = FeedParser.ParseJson(json, "/rates/KRW");
            Check(scalar.Kind == ErrorKind.None && scalar.Reading?.Kind == "value" && scalar.Reading.Text == "1345.5");
            var escapedSlash = FeedParser.ParseJson(json, "/rates/a~1b");
            Equal("42", escapedSlash.Reading?.Text);
            var escapedTilde = FeedParser.ParseJson(json, "/rates/tilde~0key");
            Equal("ok", escapedTilde.Reading?.Text);
            var indexed = FeedParser.ParseJson(json, "/items/1/price");
            Equal("250", indexed.Reading?.Text);

            var table = FeedParser.ParseJson(json, "/items", "name,price", 10);
            Check(table.Kind == ErrorKind.None && table.Reading?.Kind == "list");
            Check(table.Reading!.Headers.SequenceEqual(["name", "price"]));
            Equal(2, table.Reading.Rows.Length);
            Equal("Beta", table.Reading.Rows[1][0]);

            var autoTable = FeedParser.ParseJson(json, "/items", "", 1);
            Equal(1, autoTable.Reading!.Rows.Length);
            Equal(3, autoTable.Reading.Headers.Length);

            var primArray = FeedParser.ParseJson(json, "/tags");
            Check(primArray.Reading?.Kind == "list" && primArray.Reading.Rows.Length == 2 && primArray.Reading.Rows[0][0] == "fast");

            // Missing path or non-scalar object never substitutes another field.
            Equal(ErrorKind.TargetMissing, FeedParser.ParseJson(json, "/rates/JPY").Kind);
            Equal(ErrorKind.TargetMissing, FeedParser.ParseJson(json, "/items/9/price").Kind);
            Equal(ErrorKind.SchemaChanged, FeedParser.ParseJson(json, "/rates").Kind);
            Equal(ErrorKind.SchemaChanged, FeedParser.ParseJson("{bad", "/rates/KRW").Kind);
            Equal(ErrorKind.SchemaChanged, FeedParser.ParseJson(json, "rates/KRW").Kind);
        });

        suite.Run("FeedParser parses RSS 2.0 and Atom 1.0 and blocks XXE DTD payloads", () =>
        {
            const string rss = """
                <?xml version="1.0" encoding="utf-8"?>
                <rss version="2.0">
                  <channel>
                    <title>Release Notes</title>
                    <item><title>v0.3.0 released</title><pubDate>Mon, 28 Dec 2026 10:00:00 GMT</pubDate></item>
                    <item><title>v0.2.0 released</title><pubDate>Sun, 27 Dec 2026 09:00:00 GMT</pubDate></item>
                  </channel>
                </rss>
                """;
            var r = FeedParser.ParseSyndication(rss, 5);
            Check(r.Kind == ErrorKind.None && r.Reading?.Kind == "list");
            Equal("Release Notes", r.Reading!.Caption);
            Equal(2, r.Reading.Rows.Length);
            Equal("v0.3.0 released", r.Reading.Rows[0][0]);

            const string atom = """
                <?xml version="1.0" encoding="utf-8"?>
                <feed xmlns="http://www.w3.org/2005/Atom">
                  <title>Status Feed</title>
                  <entry><title>All systems operational</title><updated>2026-12-28T12:00:00Z</updated></entry>
                </feed>
                """;
            var a = FeedParser.ParseSyndication(atom, 5);
            Check(a.Kind == ErrorKind.None && a.Reading?.Rows.Length == 1 && a.Reading.Rows[0][0] == "All systems operational");

            const string xxe = """
                <?xml version="1.0"?>
                <!DOCTYPE rss [ <!ENTITY secret SYSTEM "file:///etc/passwd"> ]>
                <rss><channel><item><title>&secret;</title></item></channel></rss>
                """;
            Equal(ErrorKind.SchemaChanged, FeedParser.ParseSyndication(xxe).Kind);
            Equal(ErrorKind.SchemaChanged, FeedParser.ParseSyndication("<html><body>nope</body></html>").Kind);
        });

        suite.Run("FeedParser SSRF guard blocks loopback, private, link-local and metadata addresses", () =>
        {
            foreach (var blocked in new[]
            {
                "127.0.0.1", "10.0.0.5", "172.16.0.1", "172.31.255.254", "192.168.1.10",
                "169.254.169.254", "100.64.0.1", "0.0.0.0", "224.0.0.1",
                "::1", "::", "fc00::1", "fd12:3456::1", "fe80::1", "::ffff:127.0.0.1", "::ffff:192.168.0.1"
            })
                Check(FeedParser.IsPrivateOrLocalAddress(IPAddress.Parse(blocked)), "Expected private/blocked: " + blocked);

            foreach (var pub in new[] { "8.8.8.8", "1.1.1.1", "93.184.216.34", "172.32.0.1", "2606:4700:4700::1111" })
                Check(!FeedParser.IsPrivateOrLocalAddress(IPAddress.Parse(pub)), "Expected public: " + pub);

            Check(FeedParser.IsLocalHostname("localhost"));
            Check(FeedParser.IsLocalHostname("app.localhost"));
            Check(FeedParser.IsLocalHostname("nas.local"));
            Check(FeedParser.IsLocalHostname("127.0.0.1"));
            Check(!FeedParser.IsLocalHostname("api.github.com"));
        });

        suite.Run("ShadowHosts identity, Feed widget validation and DockedGroups options round-trip", () =>
        {
            var shadowBare = new Anchor { Tag = "span", ShadowHosts = ["my-card"] };
            Check(shadowBare.Valid() && !shadowBare.CanRefresh);
            var shadowId = new Anchor { Tag = "span", ShadowHosts = ["my-card[id=stock]"] };
            Check(shadowId.Valid() && shadowId.CanRefresh);
            var tooDeep = new Anchor { Tag = "span", ShadowHosts = ["a", "b", "c", "d", "e", "f", "g"] };
            Check(!tooDeep.Valid());

            var jsonReading = FeedParser.ParseJson("""{"v":10}""", "/v").Reading!;
            var jsonWidget = new Widget
            {
                Name = "API",
                Url = "https://example.test/api.json",
                Source = SourceKind.Json,
                Feed = new FeedSource { Pointer = "/v" },
                Target = FeedParser.MakeAnchor(SourceKind.Json, jsonReading),
                Compact = true
            };
            jsonWidget.Check();
            Check(!jsonWidget.DirectOnly);
            Throws<InvalidDataException>(() => (jsonWidget with { Feed = new FeedSource { Pointer = "no-slash" } }).Check());
            Throws<InvalidDataException>(() => (jsonWidget with { Feed = null }).Check());

            using var store = new Store(":memory:", new TestProtection());
            var opts = new Options
            {
                AllowPrivateFeeds = true,
                DockedGroups = ["업무"],
                BoardLayouts = new() { ["업무"] = new SavedRect(100, 100, 360, 480, 96) }
            };
            store.Save(opts);
            var loaded = store.Settings();
            Check(loaded.AllowPrivateFeeds && loaded.DockedGroups.SequenceEqual(["업무"]));
            Equal(480, loaded.BoardLayouts!["업무"].Height);
        });
    }
}
