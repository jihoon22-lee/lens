using System.Text.Json;

namespace Lens.Core;

public sealed record JsonPromotionCandidate(
    string EndpointUrl,
    string JsonPointer,
    string Fields,
    Reading MatchedReading,
    string MatchConfidence);

public static class JsonMatcher
{
    public const int MaxDepth = 8;
    public const int MaxNodes = 4000;
    public const int MaxBodyBytes = 524_288;

    static readonly string[] SensitiveHeaders =
    [
        "authorization",
        "proxy-authorization",
        "cookie",
        "x-api-key",
        "x-auth-token",
        "x-csrf-token",
        "x-xsrf-token"
    ];

    static readonly string[] SensitiveQueryKeys =
    [
        "token",
        "key",
        "api_key",
        "apikey",
        "sig",
        "signature",
        "session",
        "sess",
        "auth",
        "access_token",
        "secret",
        "jwt"
    ];

    public static bool IsSensitiveRequest(string url, IEnumerable<KeyValuePair<string, string>>? requestHeaders = null)
    {
        if (!Wire.IsWeb(url))
            return true;
        var uri = new Uri(url);
        if (!string.IsNullOrEmpty(uri.Query))
        {
            var raw = uri.Query.TrimStart('?');
            foreach (var part in raw.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = part.IndexOf('=');
                var name = (eq >= 0 ? part[..eq] : part).ToLowerInvariant();
                if (SensitiveQueryKeys.Any(k => name == k || name.EndsWith("_" + k, StringComparison.Ordinal)))
                    return true;
            }
        }
        if (requestHeaders != null)
        {
            foreach (var (k, v) in requestHeaders)
            {
                if (string.IsNullOrWhiteSpace(v))
                    continue;
                var lower = k.Trim().ToLowerInvariant();
                if (SensitiveHeaders.Contains(lower))
                    return true;
            }
        }
        return false;
    }

    public static JsonPromotionCandidate? Match(string endpointUrl, string json, Reading target, int maxItems = 15)
    {
        if (!Wire.IsWeb(endpointUrl) || string.IsNullOrWhiteSpace(json) || target == null || !target.Valid())
            return null;
        if (target.Kind == "area")
            return null;
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 32 });
            int visited = 0;
            if (target.Kind == "value")
            {
                var targetText = Normalize(target.Text);
                if (targetText.Length == 0)
                    return null;
                var targetNum = Comparison.Number(target.Text);
                JsonPromotionCandidate? numericMatch = null;
                var textMatch = FindValue(doc.RootElement, "", 0, ref visited, targetText, targetNum, endpointUrl, ref numericMatch);
                return textMatch ?? numericMatch;
            }
            if (target.Kind == "list" && target.Rows.Length > 0)
                return FindList(doc.RootElement, "", 0, ref visited, target, endpointUrl, Math.Clamp(maxItems, 1, 100));
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    static JsonPromotionCandidate? FindValue(
        JsonElement el,
        string pointer,
        int depth,
        ref int visited,
        string targetText,
        decimal? targetNum,
        string endpointUrl,
        ref JsonPromotionCandidate? numericMatch)
    {
        if (depth > MaxDepth || ++visited > MaxNodes)
            return null;

        switch (el.ValueKind)
        {
            case JsonValueKind.String:
                {
                    var s = Normalize(el.GetString());
                    if (s.Length == 0)
                        return null;
                    if (string.Equals(s, targetText, StringComparison.Ordinal))
                    {
                        var r = new Reading
                        {
                            Clip = new Clip(0, 0, 320, 120),
                            Kind = "value",
                            Text = Trunc(s, 250),
                            Caption = PointerLeaf(pointer)
                        };
                        return new JsonPromotionCandidate(endpointUrl, pointer.Length == 0 ? "/" : pointer, "", r, "exact-text");
                    }
                    if (numericMatch == null && targetNum is decimal tn && Comparison.Number(s) is decimal sn && Math.Abs(tn - sn) <= 0.0001m)
                    {
                        var r = new Reading
                        {
                            Clip = new Clip(0, 0, 320, 120),
                            Kind = "value",
                            Text = Trunc(s, 250),
                            Caption = PointerLeaf(pointer)
                        };
                        numericMatch = new JsonPromotionCandidate(endpointUrl, pointer.Length == 0 ? "/" : pointer, "", r, "exact-number");
                    }
                    return null;
                }
            case JsonValueKind.Number:
                {
                    var raw = el.GetRawText();
                    if (string.Equals(raw, targetText, StringComparison.Ordinal))
                    {
                        var r = new Reading
                        {
                            Clip = new Clip(0, 0, 320, 120),
                            Kind = "value",
                            Text = Trunc(raw, 250),
                            Caption = PointerLeaf(pointer)
                        };
                        return new JsonPromotionCandidate(endpointUrl, pointer.Length == 0 ? "/" : pointer, "", r, "exact-number");
                    }
                    if (numericMatch == null && targetNum is decimal tn && el.TryGetDecimal(out var dn) && Math.Abs(tn - dn) <= 0.0001m)
                    {
                        var r = new Reading
                        {
                            Clip = new Clip(0, 0, 320, 120),
                            Kind = "value",
                            Text = Trunc(raw, 250),
                            Caption = PointerLeaf(pointer)
                        };
                        numericMatch = new JsonPromotionCandidate(endpointUrl, pointer.Length == 0 ? "/" : pointer, "", r, "exact-number");
                    }
                    return null;
                }
            case JsonValueKind.Object:
                foreach (var prop in el.EnumerateObject())
                {
                    var childPtr = pointer + "/" + EscapePointer(prop.Name);
                    var found = FindValue(prop.Value, childPtr, depth + 1, ref visited, targetText, targetNum, endpointUrl, ref numericMatch);
                    if (found != null)
                        return found;
                    if (visited > MaxNodes)
                        return null;
                }
                return null;
            case JsonValueKind.Array:
                int idx = 0;
                foreach (var item in el.EnumerateArray())
                {
                    var childPtr = pointer + "/" + idx;
                    var found = FindValue(item, childPtr, depth + 1, ref visited, targetText, targetNum, endpointUrl, ref numericMatch);
                    if (found != null)
                        return found;
                    if (visited > MaxNodes)
                        return null;
                    idx++;
                }
                return null;
            default:
                return null;
        }
    }

    static JsonPromotionCandidate? FindList(
        JsonElement el,
        string pointer,
        int depth,
        ref int visited,
        Reading target,
        string endpointUrl,
        int maxItems)
    {
        if (depth > MaxDepth || ++visited > MaxNodes)
            return null;

        if (el.ValueKind == JsonValueKind.Array)
        {
            var matched = MatchArray(el, pointer.Length == 0 ? "/" : pointer, target, endpointUrl, maxItems);
            if (matched != null)
                return matched;
            int idx = 0;
            foreach (var item in el.EnumerateArray())
            {
                var found = FindList(item, pointer + "/" + idx, depth + 1, ref visited, target, endpointUrl, maxItems);
                if (found != null)
                    return found;
                if (visited > MaxNodes)
                    return null;
                idx++;
            }
            return null;
        }

        if (el.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in el.EnumerateObject())
            {
                var found = FindList(prop.Value, pointer + "/" + EscapePointer(prop.Name), depth + 1, ref visited, target, endpointUrl, maxItems);
                if (found != null)
                    return found;
                if (visited > MaxNodes)
                    return null;
            }
        }
        return null;
    }

    static JsonPromotionCandidate? MatchArray(JsonElement array, string pointer, Reading target, string endpointUrl, int maxItems)
    {
        var items = array.EnumerateArray().Take(Math.Min(maxItems, 50)).ToArray();
        var sampleCount = Math.Min(3, target.Rows.Length);
        if (items.Length < sampleCount || sampleCount == 0)
            return null;
        if (!items.Take(sampleCount).All(x => x.ValueKind == JsonValueKind.Object))
            return null;

        var firstObj = items[0];
        var scalarKeys = firstObj.EnumerateObject()
            .Where(p => p.Value.ValueKind is JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False)
            .Select(p => p.Name)
            .ToArray();
        if (scalarKeys.Length == 0)
            return null;

        var colCount = target.Rows[0].Length;
        if (colCount == 0 || colCount > 12)
            return null;

        var chosenFields = new string[colCount];
        for (int c = 0; c < colCount; c++)
        {
            string? matchKey = null;
            foreach (var key in scalarKeys)
            {
                bool allMatch = true;
                for (int r = 0; r < sampleCount; r++)
                {
                    if (c >= target.Rows[r].Length)
                    {
                        allMatch = false;
                        break;
                    }
                    if (!items[r].TryGetProperty(key, out var prop) || !ScalarMatchesCell(prop, target.Rows[r][c]))
                    {
                        allMatch = false;
                        break;
                    }
                }
                if (allMatch)
                {
                    matchKey = key;
                    break;
                }
            }
            if (matchKey == null)
                return null;
            chosenFields[c] = matchKey;
        }

        var fieldsStr = string.Join(',', chosenFields);
        var parsed = FeedParser.ParseJson(array.GetRawText(), "/", fieldsStr, maxItems);
        if (parsed.Reading == null || !parsed.Reading.Valid())
            return null;
        var finalReading = parsed.Reading with { Caption = PointerLeaf(pointer) };
        return new JsonPromotionCandidate(endpointUrl, pointer, fieldsStr, finalReading, "table-match");
    }

    static bool ScalarMatchesCell(JsonElement prop, string cell)
    {
        var want = Normalize(cell);
        var got = Normalize(prop.ValueKind == JsonValueKind.String ? prop.GetString() : prop.GetRawText());
        if (string.Equals(want, got, StringComparison.Ordinal))
            return true;
        if (Comparison.Number(want) is decimal wn && Comparison.Number(got) is decimal gn && Math.Abs(wn - gn) <= 0.0001m)
            return true;
        return false;
    }

    public static string EscapePointer(string segment) =>
        segment.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal);

    static string PointerLeaf(string pointer)
    {
        if (string.IsNullOrEmpty(pointer) || pointer == "/")
            return "JSON";
        var idx = pointer.LastIndexOf('/');
        var leaf = idx >= 0 ? pointer[(idx + 1)..] : pointer;
        leaf = leaf.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal);
        return Trunc(leaf.Length > 0 ? leaf : "JSON", 120);
    }

    static string Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "";
        return string.Join(' ', raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    static string Trunc(string s, int max) => s.Length <= max ? s : s[..max];
}
