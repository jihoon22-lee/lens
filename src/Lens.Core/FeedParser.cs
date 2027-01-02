using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace Lens.Core;

public sealed record FeedParseResult(Reading? Reading, string Error, ErrorKind Kind);

public static class FeedParser
{
    public const int MaxResponseBytes = 1_048_576;

    public static bool IsLocalHostname(string host)
    {
        if (string.IsNullOrWhiteSpace(host))
            return true;
        var h = host.Trim().TrimEnd('.').ToLowerInvariant();
        if (h == "localhost" || h.EndsWith(".localhost", StringComparison.Ordinal) ||
            h.EndsWith(".local", StringComparison.Ordinal) || h.EndsWith(".internal", StringComparison.Ordinal))
            return true;
        return IPAddress.TryParse(h, out var ip) && IsPrivateOrLocalAddress(ip);
    }

    public static bool IsPrivateOrLocalAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = address.GetAddressBytes();
            return b[0] == 0 ||
                b[0] == 10 ||
                (b[0] == 100 && b[1] is >= 64 and <= 127) ||
                b[0] == 127 ||
                (b[0] == 169 && b[1] == 254) ||
                (b[0] == 172 && b[1] is >= 16 and <= 31) ||
                (b[0] == 192 && b[1] == 168) ||
                (b[0] == 198 && b[1] is 18 or 19) ||
                b[0] >= 224;
        }
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (address.Equals(IPAddress.IPv6Any) || address.Equals(IPAddress.IPv6Loopback) || address.IsIPv6LinkLocal ||
                address.IsIPv6SiteLocal || address.IsIPv6Multicast)
                return true;
            var b = address.GetAddressBytes();
            // fc00::/7 Unique Local Addresses
            return (b[0] & 0xFE) == 0xFC;
        }
        return true;
    }

    public static FeedParseResult ParseJson(string json, string pointer, string fields = "", int maxItems = 15)
    {
        if (string.IsNullOrWhiteSpace(pointer) || !pointer.StartsWith('/'))
            return new(null, "JSON 경로는 /로 시작해야 합니다. 예: /rates/KRW", ErrorKind.SchemaChanged);
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 32 });
            var current = doc.RootElement;
            var segments = pointer == "/" ? [] : pointer[1..].Split('/');
            string lastName = "JSON";
            foreach (var raw in segments)
            {
                var segment = raw.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal);
                lastName = segment.Length > 0 ? segment : lastName;
                if (current.ValueKind == JsonValueKind.Object)
                {
                    if (!current.TryGetProperty(segment, out current))
                        return new(null, $"JSON 경로 '{pointer}'를 찾을 수 없습니다.", ErrorKind.TargetMissing);
                }
                else if (current.ValueKind == JsonValueKind.Array)
                {
                    if (!int.TryParse(segment, NumberStyles.None, CultureInfo.InvariantCulture, out int idx) || idx < 0 || idx >= current.GetArrayLength())
                        return new(null, $"JSON 배열 경로 '{pointer}'를 찾을 수 없습니다.", ErrorKind.TargetMissing);
                    current = current[idx];
                }
                else
                    return new(null, $"JSON 경로 '{pointer}'의 상위 요소가 객체나 배열이 아닙니다.", ErrorKind.SchemaChanged);
            }

            if (current.ValueKind is JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False)
            {
                var text = FormatScalar(current);
                if (text.Length == 0)
                    return new(null, "지정한 JSON 값이 비어 있습니다.", ErrorKind.TargetMissing);
                return new(new Reading
                {
                    Clip = new Clip(0, 0, 320, 120),
                    Kind = "value",
                    Text = Trunc(text, 250),
                    Caption = Trunc(lastName, 120)
                }, "", ErrorKind.None);
            }

            if (current.ValueKind == JsonValueKind.Array)
            {
                var limit = Math.Clamp(maxItems, 1, 100);
                var fieldList = fields.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Where(f => f.Length > 0).Take(30).ToArray();
                var rows = new List<string[]>();
                string[] headers;

                if (fieldList.Length > 0)
                {
                    headers = fieldList;
                    foreach (var elem in current.EnumerateArray())
                    {
                        if (rows.Count >= limit)
                            break;
                        if (elem.ValueKind != JsonValueKind.Object)
                            return new(null, "배열 항목이 객체 형식이 아닙니다.", ErrorKind.SchemaChanged);
                        var cells = new string[fieldList.Length];
                        for (int i = 0; i < fieldList.Length; i++)
                            cells[i] = elem.TryGetProperty(fieldList[i], out var prop) ? Trunc(FormatScalar(prop), 250) : "";
                        rows.Add(cells);
                    }
                }
                else
                {
                    var items = current.EnumerateArray().Take(limit).ToArray();
                    if (items.Length > 0 && items[0].ValueKind == JsonValueKind.Object)
                    {
                        headers = items[0].EnumerateObject()
                            .Where(p => p.Value.ValueKind is JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False)
                            .Select(p => Trunc(p.Name, 120))
                            .Take(4)
                            .ToArray();
                        if (headers.Length == 0)
                            return new(null, "표시할 스칼라 속성을 찾을 수 없습니다. 필드 이름을 지정하세요.", ErrorKind.SchemaChanged);
                        foreach (var elem in items)
                        {
                            if (elem.ValueKind != JsonValueKind.Object)
                                continue;
                            rows.Add(headers.Select(h => elem.TryGetProperty(h, out var prop) ? Trunc(FormatScalar(prop), 250) : "").ToArray());
                        }
                    }
                    else
                    {
                        headers = ["값"];
                        foreach (var elem in items)
                            rows.Add([Trunc(FormatScalar(elem), 250)]);
                    }
                }

                return new(new Reading
                {
                    Clip = new Clip(0, 0, 380, 220),
                    Kind = "list",
                    Headers = headers,
                    Rows = rows.ToArray(),
                    Caption = Trunc(lastName, 120)
                }, "", ErrorKind.None);
            }

            return new(null, "지정한 JSON 경로는 숫자·문자 또는 배열이어야 합니다.", ErrorKind.SchemaChanged);
        }
        catch (JsonException)
        {
            return new(null, "올바른 JSON 응답이 아닙니다.", ErrorKind.SchemaChanged);
        }
    }

    public static FeedParseResult ParseSyndication(string xml, int maxItems = 15)
    {
        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersFromEntities = 1024,
                MaxCharactersInDocument = 1_500_000,
                IgnoreComments = true,
                IgnoreProcessingInstructions = true
            };
            using var reader = XmlReader.Create(new StringReader(xml), settings);
            var doc = XDocument.Load(reader, LoadOptions.None);
            var root = doc.Root;
            if (root == null)
                return new(null, "피드 내용이 비어 있습니다.", ErrorKind.SchemaChanged);

            var limit = Math.Clamp(maxItems, 1, 100);
            var rootName = root.Name.LocalName.ToLowerInvariant();
            string caption;
            var rows = new List<string[]>();

            if (rootName is "rss" or "rdf")
            {
                var channel = root.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("channel", StringComparison.OrdinalIgnoreCase)) ?? root;
                caption = CleanText(channel.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("title", StringComparison.OrdinalIgnoreCase))?.Value);
                var items = channel.Elements().Where(e => e.Name.LocalName.Equals("item", StringComparison.OrdinalIgnoreCase));
                if (!items.Any())
                    items = root.Elements().Where(e => e.Name.LocalName.Equals("item", StringComparison.OrdinalIgnoreCase));
                foreach (var item in items)
                {
                    if (rows.Count >= limit)
                        break;
                    var title = CleanText(item.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("title", StringComparison.OrdinalIgnoreCase))?.Value);
                    var date = CleanText(item.Elements().FirstOrDefault(e =>
                        e.Name.LocalName.Equals("pubDate", StringComparison.OrdinalIgnoreCase) ||
                        e.Name.LocalName.Equals("date", StringComparison.OrdinalIgnoreCase))?.Value);
                    if (title.Length == 0)
                        continue;
                    rows.Add([Trunc(title, 250), FormatFeedDate(date)]);
                }
            }
            else if (rootName == "feed")
            {
                caption = CleanText(root.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("title", StringComparison.OrdinalIgnoreCase))?.Value);
                var entries = root.Elements().Where(e => e.Name.LocalName.Equals("entry", StringComparison.OrdinalIgnoreCase));
                foreach (var entry in entries)
                {
                    if (rows.Count >= limit)
                        break;
                    var title = CleanText(entry.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("title", StringComparison.OrdinalIgnoreCase))?.Value);
                    var date = CleanText(entry.Elements().FirstOrDefault(e =>
                        e.Name.LocalName.Equals("updated", StringComparison.OrdinalIgnoreCase) ||
                        e.Name.LocalName.Equals("published", StringComparison.OrdinalIgnoreCase))?.Value);
                    if (title.Length == 0)
                        continue;
                    rows.Add([Trunc(title, 250), FormatFeedDate(date)]);
                }
            }
            else
                return new(null, "RSS 2.0 또는 Atom 1.0 피드가 아닙니다.", ErrorKind.SchemaChanged);

            return new(new Reading
            {
                Clip = new Clip(0, 0, 380, 220),
                Kind = "list",
                Headers = ["제목", "시각"],
                Rows = rows.ToArray(),
                Caption = Trunc(caption.Length > 0 ? caption : "피드", 120)
            }, "", ErrorKind.None);
        }
        catch (XmlException)
        {
            return new(null, "올바른 RSS/Atom XML 형식이 아닙니다.", ErrorKind.SchemaChanged);
        }
    }

    public static Anchor MakeAnchor(SourceKind source, Reading reading) => new()
    {
        Tag = source == SourceKind.Json ? "json" : "feed",
        Kind = reading.Kind,
        AutoEligible = true,
        Headers = reading.Headers,
        Attrs = new() { ["id"] = source == SourceKind.Json ? "json-feed" : "rss-feed" }
    };

    static string FormatScalar(JsonElement el) => el.ValueKind switch
    {
        JsonValueKind.String => CleanText(el.GetString()),
        JsonValueKind.Number => el.GetRawText(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => ""
    };

    static string FormatFeedDate(string raw)
    {
        if (raw.Length == 0)
            return "";
        if (DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dt))
            return dt.ToLocalTime().ToString("MM.dd HH:mm", CultureInfo.InvariantCulture);
        return Trunc(raw, 40);
    }

    static string CleanText(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "";
        return string.Join(' ', raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    static string Trunc(string s, int max) => s.Length <= max ? s : s[..max];
}
