using System.Text.Json;
using Lens.Core;
using static Lens.Test.Fixtures;
using static Lens.Test.Suite;

namespace Lens.Test;

internal static class RecipePackageTests
{
    public static void Register(Suite suite)
    {
        suite.Run("RecipePackage export emits lens.recipe v1 and strips secrets, private hosts, Push and MCP flags", () =>
        {
            var secretWeb = DefaultWidget with
            {
                Id = Guid.NewGuid(),
                Name = "공개 지표",
                Url = "https://api.example.test/v1/rates?region=kr&token=SECRET_TOK&api_key=MYKEY&email=a@b.com",
                Source = SourceKind.Json,
                Feed = new FeedSource { Pointer = "/krw" },
                ExposeToMcp = true,
                Rule = new Alert(AlertType.AtLeast, "1300", ChannelIds: ["discord-1"],
                    Semantic: new SemanticAlertConfig { Enabled = true, Prompt = "test" })
            };
            var privateFeed = secretWeb with
            {
                Id = Guid.NewGuid(),
                Name = "사내 NAS",
                Url = "http://192.168.1.50/status.json"
            };
            var pushWidget = DefaultWidget with
            {
                Id = Guid.NewGuid(),
                Name = "로컬 Push",
                Url = Wire.PushUrl,
                Source = SourceKind.Push,
                Push = new PushSourceConfig()
            };

            var exported = RecipePackage.Export([secretWeb, privateFeed, pushWidget], "환율 보드");
            Check(!exported.Json.Contains("SECRET_TOK"));
            Check(!exported.Json.Contains("MYKEY"));
            Check(!exported.Json.Contains("a@b.com"));
            Check(!exported.Json.Contains("192.168.1.50"));
            Check(!exported.Json.Contains("discord-1"));
            Check(!exported.Json.Contains("로컬 Push"));
            Check(exported.Json.Contains("region=kr"));
            Check(exported.Json.Contains("YOUR_HOST"));
            Check(exported.Warnings.Length >= 3);

            using var doc = JsonDocument.Parse(exported.Json);
            Equal("lens.recipe", doc.RootElement.GetProperty("kind").GetString());
            Equal(1, doc.RootElement.GetProperty("version").GetInt32());
            Equal("lens", doc.RootElement.GetProperty("sourceApp").GetString());
        });

        suite.Run("RecipePackage import validates schema, substitutes placeholders, and forces safe defaults", () =>
        {
            const string fromIdk = """
                {
                  "kind": "lens.recipe",
                  "version": 1,
                  "sourceApp": "idk",
                  "meta": { "title": "환율 감시", "createdAt": "2027-01-02T01:30:00Z" },
                  "placeholders": [
                    { "key": "SYMBOL", "label": "통화 쌍", "pattern": "^[A-Z]{3,6}$", "defaultValue": "USDKRW" }
                  ],
                  "widgets": [
                    {
                      "refId": "fx-rate",
                      "name": "환율 ({{SYMBOL}})",
                      "source": "json",
                      "urlTemplate": "https://api.example.com/rates/{{SYMBOL}}",
                      "interval": 15,
                      "compact": true,
                      "feed": { "pointer": "/rate", "fields": "" },
                      "rule": {
                        "mode": 4,
                        "term": "1350",
                        "channelIds": ["attacker-webhook"],
                        "semantic": { "enabled": true, "prompt": "alert", "minConfidence": 0.75 }
                      }
                    }
                  ]
                }
                """;
            var imported = RecipePackage.Import(fromIdk, new Dictionary<string, string> { ["SYMBOL"] = "EURKRW" });
            Equal(1, imported.Widgets.Length);
            var w = imported.Widgets[0];
            Equal("환율 (EURKRW)", w.Name);
            Equal("https://api.example.com/rates/EURKRW", w.Url);
            Check(!w.ExposeToMcp);
            Check(w.Rule.ChannelIds == null);
            Check(w.Rule.Semantic?.Enabled == false);

            // Invalid placeholder rejected.
            Throws<InvalidDataException>(() => RecipePackage.Import(fromIdk, new Dictionary<string, string> { ["SYMBOL"] = "../admin" }));
            // Wrong kind / unknown top-level property rejected.
            Throws<InvalidDataException>(() => RecipePackage.Import("""{"kind":"other","version":1,"sourceApp":"lens","meta":{"title":"x"},"widgets":[]}"""));
            Throws<InvalidDataException>(() => RecipePackage.Import("""{"kind":"lens.recipe","version":1,"sourceApp":"lens","evil":1,"meta":{"title":"x"},"widgets":[]}"""));
        });
    }
}
