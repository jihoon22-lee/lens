using Lens.Core;
using static Lens.Test.Suite;

namespace Lens.Test;

internal static class JsonMatcherTests
{
    public static void Register(Suite suite)
    {
        suite.Run("JsonMatcher matches exact text, numeric values and RFC 6901 escaped pointers", () =>
        {
            const string json = """
                {
                  "meta": { "status": "ok" },
                  "data": { "a/b": { "remaining~seats": 12 }, "price": "₩1,250" }
                }
                """;
            var seatTarget = new Reading { Clip = new(0, 0, 120, 40), Kind = "value", Text = "12석" };
            var seatMatch = JsonMatcher.Match("https://api.example.test/v1/seats", json, seatTarget);
            Check(seatMatch != null);
            Equal("/data/a~1b/remaining~0seats", seatMatch!.JsonPointer);
            Equal("exact-number", seatMatch.MatchConfidence);

            var priceTarget = new Reading { Clip = new(0, 0, 120, 40), Kind = "value", Text = "₩1,250" };
            var priceMatch = JsonMatcher.Match("https://api.example.test/v1/price", json, priceTarget);
            Check(priceMatch != null);
            Equal("/data/price", priceMatch!.JsonPointer);
            Equal("exact-text", priceMatch.MatchConfidence);
        });

        suite.Run("JsonMatcher matches table rows to object arrays and ignores area widgets", () =>
        {
            const string json = """
                {
                  "rows": [
                    { "item": "Alpha", "qty": 5, "note": "x" },
                    { "item": "Beta", "qty": 10, "note": "y" },
                    { "item": "Gamma", "qty": 0, "note": "z" }
                  ]
                }
                """;
            var table = new Reading
            {
                Clip = new(0, 0, 320, 160),
                Kind = "list",
                Headers = ["항목", "수량"],
                Rows = [["Alpha", "5"], ["Beta", "10"], ["Gamma", "0"]]
            };
            var match = JsonMatcher.Match("https://api.example.test/inventory", json, table);
            Check(match != null);
            Equal("/rows", match!.JsonPointer);
            Equal("item,qty", match.Fields);
            Equal("table-match", match.MatchConfidence);

            var area = new Reading { Clip = new(0, 0, 200, 100), Kind = "area" };
            Check(JsonMatcher.Match("https://api.example.test/inventory", json, area) == null);
        });

        suite.Run("JsonMatcher enforces depth cap and rejects sensitive headers or query params", () =>
        {
            var deep = "{\"a\":{\"b\":{\"c\":{\"d\":{\"e\":{\"f\":{\"g\":{\"h\":{\"i\":{\"val\":999}}}}}}}}}}";
            var target = new Reading { Clip = new(0, 0, 100, 40), Kind = "value", Text = "999" };
            Check(JsonMatcher.Match("https://api.example.test/deep", deep, target) == null);

            Check(JsonMatcher.IsSensitiveRequest("https://api.example.test/data?token=secret"));
            Check(JsonMatcher.IsSensitiveRequest("https://api.example.test/data?api_key=abc"));
            Check(JsonMatcher.IsSensitiveRequest("https://api.example.test/data?session=123"));
            Check(JsonMatcher.IsSensitiveRequest("https://api.example.test/data",
                [new("Authorization", "Bearer xyz")]));
            Check(JsonMatcher.IsSensitiveRequest("https://api.example.test/data",
                [new("Cookie", "sid=abc")]));
            Check(JsonMatcher.IsSensitiveRequest("https://api.example.test/data",
                [new("X-CSRF-Token", "t")]));
            Check(!JsonMatcher.IsSensitiveRequest("https://api.example.test/public?region=kr",
                [new("Accept", "application/json")]));
        });
    }
}
