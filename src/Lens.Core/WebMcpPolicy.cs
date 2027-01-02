using System.Text.Json;

namespace Lens.Core;

public sealed record WebMcpToolDescriptor(
    string Name,
    string Description,
    bool ReadOnlyHint,
    bool DestructiveHint,
    string[] RequiredArgs);

public sealed record WebMcpPolicyResult(bool Allowed, string Reason);

/// Fail-closed read-only policy for W3C WebMCP (navigator.modelContext) tools.
public static class WebMcpPolicy
{
    public const int MaxResponseBytes = 524_288;

    static readonly string[] MutatingVerbs =
    [
        "buy", "pay", "book", "reserve", "submit", "delete", "remove", "post",
        "send", "update", "cancel", "order", "purchase", "checkout", "create",
        "write", "edit", "modify", "transfer", "approve",
        "결제", "구매", "예약", "주문", "삭제", "전송", "제출", "취소", "수정", "등록"
    ];

    public static bool ContainsMutatingVerb(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return false;
        var lower = text.ToLowerInvariant();
        foreach (var verb in MutatingVerbs)
        {
            if (verb.Any(ch => ch > 127))
            {
                if (lower.Contains(verb, StringComparison.Ordinal))
                    return true;
            }
            else
            {
                var tokens = lower.Split(['_', '-', '.', ':', '/', ' ', '\t', '\n'], StringSplitOptions.RemoveEmptyEntries);
                if (tokens.Contains(verb))
                    return true;
            }
        }
        return false;
    }

    public static WebMcpPolicyResult Evaluate(WebMcpToolDescriptor? tool, string? argumentsJson = "{}")
    {
        if (tool == null || string.IsNullOrWhiteSpace(tool.Name))
            return new(false, "도구 정보가 비어 있습니다.");
        if (!tool.ReadOnlyHint)
            return new(false, "annotations.readOnlyHint=true가 명시되지 않은 도구는 허용되지 않습니다.");
        if (tool.DestructiveHint)
            return new(false, "destructiveHint=true 도구는 허용되지 않습니다.");
        if (ContainsMutatingVerb(tool.Name) || ContainsMutatingVerb(tool.Description))
            return new(false, "변경/결제/전송 가능성이 있는 도구는 차단됩니다.");

        var rawArgs = string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson;
        if (rawArgs.Length > 1024)
            return new(false, "도구 인자 크기는 1KB 이하여야 합니다.");
        try
        {
            using var doc = JsonDocument.Parse(rawArgs, new JsonDocumentOptions { MaxDepth = 6 });
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return new(false, "도구 인자는 JSON 객체여야 합니다.");
            foreach (var req in tool.RequiredArgs ?? [])
            {
                if (!doc.RootElement.TryGetProperty(req, out _))
                    return new(false, $"필수 인자 '{req}'가 고정되지 않았습니다.");
            }
        }
        catch (JsonException)
        {
            return new(false, "올바른 JSON 인자 형식이 아닙니다.");
        }
        return new(true, "읽기 전용 검증 통과");
    }
}
