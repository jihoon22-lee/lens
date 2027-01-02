using System.Text.Json;
using System.Text.RegularExpressions;

namespace Lens.Core;

public sealed record SemanticEvalResult(bool Matched, string Summary, double Confidence);

public static partial class SemanticAlertParser
{
    public const int MaxSummaryLength = 140;

    [GeneratedRegex(@"\[([^\]]{1,80})\]\(\s*https?://[^\s\)]{1,300}\s*\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MarkdownLink();

    [GeneratedRegex(@"https?://\S+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RawUrl();

    public static string SanitizeSummary(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "";
        var cleaned = new string(raw.Where(ch => !char.IsControl(ch)).ToArray());
        cleaned = MarkdownLink().Replace(cleaned, "$1");
        cleaned = RawUrl().Replace(cleaned, "");
        cleaned = string.Join(' ', cleaned.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Trim();
        return cleaned.Length <= MaxSummaryLength ? cleaned : cleaned[..MaxSummaryLength];
    }

    public static SemanticEvalResult? ParseResponse(string provider, string rawJson, double minConfidence = 0.75)
    {
        try
        {
            using var outer = JsonDocument.Parse(rawJson, new JsonDocumentOptions { MaxDepth = 16 });
            string? content = provider == "foundry-local"
                ? outer.RootElement.TryGetProperty("choices", out var choices) && choices.GetArrayLength() > 0 &&
                  choices[0].TryGetProperty("message", out var msg) && msg.TryGetProperty("content", out var c)
                    ? c.GetString()
                    : null
                : outer.RootElement.TryGetProperty("message", out var omsg) && omsg.TryGetProperty("content", out var oc)
                    ? oc.GetString()
                    : null;
            if (string.IsNullOrWhiteSpace(content))
                return null;

            using var parsed = JsonDocument.Parse(content, new JsonDocumentOptions { MaxDepth = 8 });
            var root = parsed.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return null;
            if (!root.TryGetProperty("matched", out var matchedEl) ||
                matchedEl.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                return null;
            if (!root.TryGetProperty("summary", out var summaryEl) || summaryEl.ValueKind != JsonValueKind.String)
                return null;
            if (!root.TryGetProperty("confidence", out var confEl) || !confEl.TryGetDouble(out var conf))
                return null;
            if (!double.IsFinite(conf) || conf is < 0 or > 1)
                return null;

            var summary = SanitizeSummary(summaryEl.GetString());
            var matched = matchedEl.GetBoolean() && conf >= Math.Clamp(minConfidence, 0.5, 1.0);
            return new SemanticEvalResult(matched, summary, conf);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
