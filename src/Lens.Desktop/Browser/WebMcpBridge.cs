using System.Text;

namespace Lens.Desktop.Browser;

internal sealed record WebMcpInvokeResult(Reading? Reading, string Error, ErrorKind Kind);

/// One-shot host-object-free CDP bridge for W3C WebMCP (navigator.modelContext) read-only tools.
/// Background RenderSurface HTTP 405 non-GET wall remains active throughout every invocation.
internal static class WebMcpBridge
{
    const string ProbeScript = """
        (async () => {
          try {
            const mc = navigator.modelContext;
            if (!mc || typeof mc.listTools !== 'function') return { available: false, tools: [] };
            const raw = await mc.listTools();
            const arr = Array.isArray(raw) ? raw : [];
            return {
              available: true,
              tools: arr.slice(0, 32).map(t => ({
                name: String(t?.name || '').slice(0, 128),
                description: String(t?.description || '').slice(0, 240),
                readOnlyHint: t?.annotations?.readOnlyHint === true,
                destructiveHint: t?.annotations?.destructiveHint === true,
                requiredArgs: Array.isArray(t?.inputSchema?.required)
                  ? t.inputSchema.required.filter(x => typeof x === 'string').slice(0, 16)
                  : []
              }))
            };
          } catch {
            return { available: false, tools: [] };
          }
        })()
        """;

    public static async Task<WebMcpToolDescriptor[]> ListToolsAsync(CoreWebView2 page)
    {
        try
        {
            var req = JsonSerializer.Serialize(new
            {
                expression = ProbeScript,
                returnByValue = true,
                awaitPromise = true
            });
            var text = await page.CallDevToolsProtocolMethodAsync("Runtime.evaluate", req)
                .WaitAsync(TimeSpan.FromSeconds(6));
            using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 32 });
            if (doc.RootElement.TryGetProperty("exceptionDetails", out _))
                return [];
            if (!doc.RootElement.GetProperty("result").TryGetProperty("value", out var value) ||
                value.ValueKind != JsonValueKind.Object)
                return [];
            if (!value.TryGetProperty("tools", out var tools) || tools.ValueKind != JsonValueKind.Array)
                return [];
            return tools.Deserialize<WebMcpToolDescriptor[]>(Wire.Json) ?? [];
        }
        catch (Exception)
        {
            return [];
        }
    }

    public static async Task<WebMcpInvokeResult> InvokeReadOnlyAsync(CoreWebView2 page, WebMcpSource source, int maxItems = 15)
    {
        if (!source.Valid())
            return new(null, "유효하지 않은 WebMCP 설정입니다.", ErrorKind.SchemaChanged);

        var tools = await ListToolsAsync(page);
        var match = tools.FirstOrDefault(t => string.Equals(t.Name, source.ToolName, StringComparison.Ordinal));
        if (match == null)
            return new(null, $"WebMCP 도구 '{source.ToolName}'를 찾을 수 없습니다.", ErrorKind.TargetMissing);

        var check = WebMcpPolicy.Evaluate(match, source.ArgumentsJson);
        if (!check.Allowed)
            return new(null, check.Reason, ErrorKind.SchemaChanged);

        var toolNameJson = JsonSerializer.Serialize(source.ToolName);
        var argsJson = string.IsNullOrWhiteSpace(source.ArgumentsJson) ? "{}" : source.ArgumentsJson;
        var invokeScript = $$"""
            (async () => {
              try {
                const mc = navigator.modelContext;
                if (!mc || typeof mc.callTool !== 'function') return { ok: false, error: 'unavailable' };
                const res = await mc.callTool({{toolNameJson}}, {{argsJson}});
                const text = typeof res === 'string' ? res : JSON.stringify(res);
                if (!text || text.length > {{WebMcpPolicy.MaxResponseBytes}}) return { ok: false, error: 'size' };
                return { ok: true, json: text };
              } catch {
                return { ok: false, error: 'invoke_failed' };
              }
            })()
            """;

        try
        {
            var req = JsonSerializer.Serialize(new
            {
                expression = invokeScript,
                returnByValue = true,
                awaitPromise = true
            });
            var text = await page.CallDevToolsProtocolMethodAsync("Runtime.evaluate", req)
                .WaitAsync(TimeSpan.FromSeconds(10));
            using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 32 });
            if (doc.RootElement.TryGetProperty("exceptionDetails", out _))
                return new(null, "WebMCP 도구 호출 중 오류가 발생했습니다.", ErrorKind.TargetMissing);
            var value = doc.RootElement.GetProperty("result").GetProperty("value");
            if (!value.TryGetProperty("ok", out var okEl) || !okEl.GetBoolean())
                return new(null, "WebMCP 읽기 전용 도구를 호출하지 못했습니다.", ErrorKind.TargetMissing);
            var json = value.GetProperty("json").GetString() ?? "";
            if (Encoding.UTF8.GetByteCount(json) > WebMcpPolicy.MaxResponseBytes)
                return new(null, "WebMCP 응답 크기가 512KB를 초과합니다.", ErrorKind.SchemaChanged);
            var parsed = FeedParser.ParseJson(json, string.IsNullOrEmpty(source.Pointer) ? "/" : source.Pointer, source.Fields, maxItems);
            return new(parsed.Reading, parsed.Error, parsed.Kind);
        }
        catch (Exception)
        {
            return new(null, "WebMCP 응답을 읽지 못했습니다.", ErrorKind.Network);
        }
    }
}
