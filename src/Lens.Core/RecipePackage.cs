using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Lens.Core;

public sealed record RecipeMeta(
    string Title,
    string Description = "",
    string Author = "",
    string CreatedAt = "",
    string MinLensVersion = "0.4.0");

public sealed record RecipePlaceholder(
    string Key,
    string Label,
    string Pattern = @"^[A-Za-z0-9._-]{1,64}$",
    string DefaultValue = "");

public sealed record RecipeWidgetEntry(
    string RefId,
    string Name,
    string Source,
    string UrlTemplate,
    int Interval,
    bool Compact = true,
    Anchor? Anchor = null,
    FeedSource? Feed = null,
    FormulaSource? Formula = null,
    WebMcpSource? WebMcp = null,
    Alert? Rule = null,
    WidgetStyle? Style = null);

/// Canonical harmonized lens.recipe v1 envelope shared with idk and community.
public sealed record LensRecipeDocument
{
    public string Kind { get; init; } = "lens.recipe";
    public int Version { get; init; } = 1;
    public string SourceApp { get; init; } = "lens";
    public RecipeMeta Meta { get; init; } = new("lens 레시피");
    public RecipePlaceholder[] Placeholders { get; init; } = [];
    public RecipeWidgetEntry[] Widgets { get; init; } = [];
}

public sealed record RecipeExportResult(string Json, string[] Warnings);

public sealed record RecipeImportResult(Widget[] Widgets, string[] Warnings);

public static class RecipePackage
{
    public const int MaxBytes = 262_144;
    public const int MaxWidgets = 32;
    public const int MaxDepth = 12;

    static readonly string[] SensitiveQueryKeys =
    [
        "token", "key", "api_key", "apikey", "auth", "sig", "signature",
        "session", "sess", "email", "user", "account", "order_id", "secret", "jwt", "access_token"
    ];

    static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web)
    {
        MaxDepth = MaxDepth,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    static readonly HashSet<string> AllowedRootProps = new(StringComparer.Ordinal)
    {
        "kind", "version", "sourceApp", "meta", "placeholders", "widgets"
    };

    public static RecipeExportResult Export(
        IEnumerable<Widget> widgets,
        string title,
        string description = "",
        string author = "")
    {
        var warnings = new List<string>();
        var entries = new List<RecipeWidgetEntry>();
        int idx = 1;
        foreach (var w in widgets.Where(x => x.RemovedAt == null))
        {
            if (entries.Count >= MaxWidgets)
            {
                warnings.Add($"최대 {MaxWidgets}개 위젯까지만 레시피에 포함됩니다.");
                break;
            }
            if (w.Source == SourceKind.Push)
            {
                warnings.Add($"‘{w.Name}’ 로컬 Push 위젯은 공유 레시피에서 제외되었습니다.");
                continue;
            }
            var sanitizedUrl = SanitizeUrl(w.Url, w.Name, warnings);
            var safeAnchor = w.Target with { AutoEligible = null, Semantic = null };
            var safeRule = w.Rule with
            {
                ChannelIds = null,
                Semantic = w.Rule.Semantic == null ? null : w.Rule.Semantic with { Enabled = false }
            };
            entries.Add(new RecipeWidgetEntry(
                $"w-{idx++}",
                Trunc(w.Name, 120),
                w.Source.ToString().ToLowerInvariant(),
                sanitizedUrl,
                w.Interval,
                w.Compact,
                w.Source == SourceKind.Web ? safeAnchor : null,
                w.Source is SourceKind.Json or SourceKind.Feed ? w.Feed : null,
                w.Source == SourceKind.Formula ? w.Formula : null,
                w.Source == SourceKind.WebMcp ? w.WebMcp : null,
                safeRule,
                w.Style));
        }

        var doc = new LensRecipeDocument
        {
            Kind = "lens.recipe",
            Version = 1,
            SourceApp = "lens",
            Meta = new RecipeMeta(
                Trunc(string.IsNullOrWhiteSpace(title) ? "lens 레시피" : title.Trim(), 100),
                Trunc(description.Trim(), 500),
                Trunc(author.Trim(), 60),
                DateTimeOffset.UtcNow.ToString("O"),
                "0.4.0"),
            Placeholders = [],
            Widgets = entries.ToArray()
        };
        return new RecipeExportResult(JsonSerializer.Serialize(doc, SerializerOptions), warnings.ToArray());
    }

    public static RecipeImportResult Import(
        string json,
        IReadOnlyDictionary<string, string>? placeholderValues = null,
        bool allowPrivate = false)
    {
        if (string.IsNullOrWhiteSpace(json) || System.Text.Encoding.UTF8.GetByteCount(json) > MaxBytes)
            throw new InvalidDataException("레시피 파일 크기가 256KB를 초과하거나 비어 있습니다.");

        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = MaxDepth });
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("올바른 .lensrecipe.json 형식이 아닙니다.");
        foreach (var prop in doc.RootElement.EnumerateObject())
        {
            if (!AllowedRootProps.Contains(prop.Name))
                throw new InvalidDataException($"허용되지 않는 최상위 필드입니다: {prop.Name}");
        }

        var recipe = doc.RootElement.Deserialize<LensRecipeDocument>(SerializerOptions)
            ?? throw new InvalidDataException("레시피 내용을 해석할 수 없습니다.");
        if (recipe.Kind != "lens.recipe" || recipe.Version != 1)
            throw new InvalidDataException("지원하지 않는 레시피 스키마 버전입니다 (lens.recipe v1 필요).");
        if (recipe.SourceApp is not ("lens" or "idk" or "community"))
            throw new InvalidDataException("알 수 없는 레시피 sourceApp입니다.");
        if (recipe.Meta == null || string.IsNullOrWhiteSpace(recipe.Meta.Title) || recipe.Meta.Title.Length > 100)
            throw new InvalidDataException("레시피 제목을 확인하세요.");
        if (recipe.Widgets == null || recipe.Widgets.Length is 0 or > MaxWidgets)
            throw new InvalidDataException($"레시피 위젯 수는 1~{MaxWidgets}개여야 합니다.");

        var resolvedPlaceholders = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var ph in recipe.Placeholders ?? [])
        {
            if (ph == null || string.IsNullOrWhiteSpace(ph.Key) || ph.Key.Length > 32)
                throw new InvalidDataException("올바르지 않은 플레이스홀더 정의입니다.");
            var val = placeholderValues != null && placeholderValues.TryGetValue(ph.Key, out var supplied)
                ? supplied.Trim()
                : ph.DefaultValue.Trim();
            if (val.Contains("..", StringComparison.Ordinal) || val.Any(char.IsControl))
                throw new InvalidDataException($"플레이스홀더 '{ph.Key}'에 허용되지 않는 문자가 있습니다.");
            if (!string.IsNullOrEmpty(ph.Pattern))
            {
                if (!Regex.IsMatch(val, ph.Pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200)))
                    throw new InvalidDataException($"플레이스홀더 '{ph.Key}' 형식이 일치하지 않습니다.");
            }
            resolvedPlaceholders[ph.Key] = val;
        }

        var warnings = new List<string>();
        var widgets = new List<Widget>(recipe.Widgets.Length);
        foreach (var entry in recipe.Widgets)
        {
            var source = entry.Source?.ToLowerInvariant() switch
            {
                "web" => SourceKind.Web,
                "json" => SourceKind.Json,
                "feed" => SourceKind.Feed,
                "formula" => SourceKind.Formula,
                "webmcp" => SourceKind.WebMcp,
                _ => throw new InvalidDataException($"지원하지 않는 위젯 소스입니다: {entry.Source}")
            };

            var url = ApplyPlaceholders(entry.UrlTemplate, resolvedPlaceholders);
            var name = ApplyPlaceholders(entry.Name, resolvedPlaceholders);
            if (!Wire.IsWeb(url))
                throw new InvalidDataException($"유효하지 않은 위젯 URL입니다: {name}");
            var uri = new Uri(url);
            if (!allowPrivate && source != SourceKind.Formula && FeedParser.IsLocalHostname(uri.Host))
                throw new InvalidDataException($"사설망/로컬 호스트가 포함된 레시피는 차단됩니다: {uri.Host}");

            var anchor = entry.Anchor ?? source switch
            {
                SourceKind.Json => new Anchor { Tag = "json", Kind = "value", AutoEligible = true, Attrs = new() { ["id"] = "json-feed" } },
                SourceKind.Feed => new Anchor { Tag = "feed", Kind = "list", AutoEligible = true, Attrs = new() { ["id"] = "rss-feed" } },
                SourceKind.Formula => new Anchor { Tag = "formula", Kind = "value", AutoEligible = true, Attrs = new() { ["id"] = "formula" } },
                SourceKind.WebMcp => new Anchor { Tag = "webmcp", Kind = "value", AutoEligible = true, Attrs = new() { ["id"] = "webmcp" } },
                _ => throw new InvalidDataException($"웹 위젯 '{name}'에 앵커 정보가 없습니다.")
            };

            // Force safe opt-in defaults on EVERY imported widget.
            var safeRule = (entry.Rule ?? new Alert()) with
            {
                ChannelIds = null,
                Semantic = entry.Rule?.Semantic == null ? null : entry.Rule.Semantic with { Enabled = false }
            };
            var widget = new Widget
            {
                Id = Guid.NewGuid(),
                Name = Trunc(name, 180),
                Url = url,
                Source = source,
                Feed = entry.Feed,
                Formula = entry.Formula,
                WebMcp = entry.WebMcp,
                Target = anchor with { Semantic = null },
                Interval = Math.Clamp(entry.Interval, 1, 1440),
                Compact = entry.Compact,
                ExposeToMcp = false,
                Rule = safeRule,
                Style = entry.Style ?? new WidgetStyle()
            };
            widget.Check();
            widgets.Add(widget);
        }

        return new RecipeImportResult(widgets.ToArray(), warnings.ToArray());
    }

    static string SanitizeUrl(string rawUrl, string widgetName, List<string> warnings)
    {
        if (!Wire.IsWeb(rawUrl))
            return "https://YOUR_HOST/";
        var uri = new Uri(rawUrl);
        if (FeedParser.IsLocalHostname(uri.Host))
        {
            warnings.Add($"‘{widgetName}’의 사설/로컬 호스트({uri.Host})를 플레이스홀더로 치환했습니다.");
            return $"https://YOUR_HOST{uri.AbsolutePath}";
        }
        if (string.IsNullOrEmpty(uri.Query))
            return uri.GetLeftPart(UriPartial.Path);

        var kept = new List<string>();
        var stripped = false;
        foreach (var part in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = part.IndexOf('=');
            var key = (eq >= 0 ? part[..eq] : part).ToLowerInvariant();
            if (SensitiveQueryKeys.Any(s => key == s || key.EndsWith("_" + s, StringComparison.Ordinal)))
            {
                stripped = true;
                continue;
            }
            kept.Add(part);
        }
        if (stripped)
            warnings.Add($"‘{widgetName}’ URL에서 민감 쿼리 파라미터를 제거했습니다.");
        var basePath = uri.GetLeftPart(UriPartial.Path);
        return kept.Count == 0 ? basePath : basePath + "?" + string.Join('&', kept);
    }

    static string ApplyPlaceholders(string template, IReadOnlyDictionary<string, string> values)
    {
        var result = template ?? "";
        foreach (var (k, v) in values)
            result = result.Replace("{{" + k + "}}", v, StringComparison.Ordinal);
        return result;
    }

    static string Trunc(string s, int max) => s.Length <= max ? s : s[..max];
}
