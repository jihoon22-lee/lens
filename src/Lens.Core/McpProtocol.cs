using System.Text.Json;
using System.Text.Json.Nodes;

namespace Lens.Core;

public sealed record McpWidgetSummary(
    Guid Id,
    string Name,
    string Group,
    string Kind,
    string Source,
    string Host,
    string Status,
    DateTimeOffset? LastUpdated,
    bool HasError);

public sealed record McpWidgetLatest(
    Guid Id,
    string Name,
    string Kind,
    string Text,
    string[] Headers,
    string[][] Rows,
    string Status,
    bool HasError,
    string ErrorKind,
    DateTimeOffset? LastUpdated,
    DateTimeOffset? MissedFrom,
    DateTimeOffset? MissedUntil);

public sealed record McpWidgetTrend(
    Guid Id,
    string Range,
    MetricSummary? Summary,
    MetricPoint[] Points,
    AnomalyResult? LatestAnomaly,
    ForecastResult? ThresholdEta);

public sealed record McpWidgetChangeEntry(
    DateTimeOffset Time,
    bool Alert,
    string Summary,
    string Before,
    string After);

public sealed record McpWidgetChanges(Guid Id, McpWidgetChangeEntry[] Entries);

/// Strictly read-only opt-in projection for MCP. Implementations MUST return only widgets where ExposeToMcp == true.
public interface IMcpReadView
{
    IReadOnlyList<McpWidgetSummary> ExposedWidgets(string? group = null, bool issuesOnly = false);
    McpWidgetLatest? GetLatest(Guid id);
    McpWidgetTrend? GetTrend(Guid id, string range);
    McpWidgetChanges? GetChanges(Guid id, int limit);
}

public sealed class McpProtocolHandler(IMcpReadView view)
{
    public const string ProtocolVersion = "2025-11-25";
    readonly object subGate = new();
    readonly HashSet<string> subscriptions = new(StringComparer.Ordinal);

    public string[] Subscriptions
    {
        get
        {
            lock (subGate)
                return subscriptions.ToArray();
        }
    }

    public bool IsSubscribed(string uri)
    {
        lock (subGate)
            return subscriptions.Contains(uri);
    }

    public static string SafeHost(string url, SourceKind source) => source switch
    {
        SourceKind.Formula => "formula",
        SourceKind.Push => "push",
        _ => Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.IdnHost : ""
    };

    public static string BuildResourceUpdatedNotification(string uri) =>
        JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0",
            method = "notifications/resources/updated",
            @params = new { uri }
        }, Wire.Json);

    public string? HandleMessage(string rawJson)
    {
        if (string.IsNullOrWhiteSpace(rawJson) || rawJson.Length > 65_536)
            return ErrorResponse(null, -32600, "Invalid Request");
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(rawJson);
        }
        catch (JsonException)
        {
            return ErrorResponse(null, -32700, "Parse error");
        }
        if (node is not JsonObject obj)
            return ErrorResponse(null, -32600, "Invalid Request");

        var idNode = obj["id"]?.DeepClone();
        var method = obj["method"]?.GetValue<string>();
        var prm = obj["params"] as JsonObject;
        if (string.IsNullOrEmpty(method))
            return ErrorResponse(idNode, -32600, "Missing method");

        // Notifications have no id and require no reply.
        if (idNode == null && method.StartsWith("notifications/", StringComparison.Ordinal))
            return null;

        try
        {
            return method switch
            {
                "initialize" => ResultResponse(idNode, new
                {
                    protocolVersion = ProtocolVersion,
                    capabilities = new
                    {
                        resources = new { subscribe = true, listChanged = false },
                        tools = new { listChanged = false }
                    },
                    serverInfo = new { name = "lens-mcp", version = "0.4.0" }
                }),
                "ping" => ResultResponse(idNode, new { }),
                "resources/list" => HandleResourcesList(idNode),
                "resources/read" => HandleResourcesRead(idNode, prm),
                "resources/subscribe" => HandleSubscribe(idNode, prm, subscribe: true),
                "resources/unsubscribe" => HandleSubscribe(idNode, prm, subscribe: false),
                "tools/list" => HandleToolsList(idNode),
                "tools/call" => HandleToolsCall(idNode, prm),
                _ => ErrorResponse(idNode, -32601, $"Method not found: {method}")
            };
        }
        catch (Exception)
        {
            return ErrorResponse(idNode, -32603, "Internal error");
        }
    }

    string HandleResourcesList(JsonNode? id)
    {
        var items = new List<object>
        {
            new { uri = "lens://widgets", name = "Exposed Widgets", mimeType = "application/json", description = "Opt-in lens widgets" }
        };
        foreach (var w in view.ExposedWidgets())
        {
            var wid = w.Id.ToString("N");
            items.Add(new { uri = $"lens://widget/{wid}/latest", name = $"{w.Name} (latest)", mimeType = "application/json" });
            items.Add(new { uri = $"lens://widget/{wid}/changes", name = $"{w.Name} (changes)", mimeType = "application/json" });
            if (w.Kind == "value")
                items.Add(new { uri = $"lens://widget/{wid}/trend?range=7d", name = $"{w.Name} (trend)", mimeType = "application/json" });
        }
        return ResultResponse(id, new { resources = items });
    }

    string HandleResourcesRead(JsonNode? id, JsonObject? prm)
    {
        var uri = prm?["uri"]?.GetValue<string>();
        if (string.IsNullOrEmpty(uri))
            return ErrorResponse(id, -32602, "Missing uri");

        if (uri == "lens://widgets")
            return ReadJson(id, uri, view.ExposedWidgets());

        if (!TryParseWidgetUri(uri, out var widgetId, out var section, out var query))
            return ErrorResponse(id, -32602, "Invalid resource URI");

        object? payload = section switch
        {
            "latest" => view.GetLatest(widgetId),
            "trend" => view.GetTrend(widgetId, ParseQueryValue(query, "range") ?? "7d"),
            "changes" => view.GetChanges(widgetId, int.TryParse(ParseQueryValue(query, "limit"), out var lim) ? Math.Clamp(lim, 1, 50) : 20),
            _ => null
        };
        if (payload == null)
            return ErrorResponse(id, -32002, "Resource not found or not exposed");
        return ReadJson(id, uri, payload);
    }

    string HandleSubscribe(JsonNode? id, JsonObject? prm, bool subscribe)
    {
        var uri = prm?["uri"]?.GetValue<string>();
        if (string.IsNullOrEmpty(uri))
            return ErrorResponse(id, -32602, "Missing uri");
        if (uri != "lens://widgets")
        {
            if (!TryParseWidgetUri(uri, out var widgetId, out _, out _) || view.GetLatest(widgetId) == null)
                return ErrorResponse(id, -32002, "Resource not found or not exposed");
        }
        lock (subGate)
        {
            if (subscribe)
                subscriptions.Add(uri);
            else
                subscriptions.Remove(uri);
        }
        return ResultResponse(id, new { });
    }

    static string HandleToolsList(JsonNode? id) => ResultResponse(id, new
    {
        tools = new object[]
        {
            new
            {
                name = "lens_query_widgets",
                description = "List opt-in exposed lens widgets (read-only).",
                annotations = new { readOnlyHint = true, destructiveHint = false, idempotentHint = true },
                inputSchema = new
                {
                    type = "object",
                    additionalProperties = false,
                    properties = new
                    {
                        group = new { type = "string", maxLength = 60 },
                        issues_only = new { type = "boolean" }
                    }
                }
            },
            new
            {
                name = "lens_get_summary",
                description = "Get latest value, 7d summary, and recent changes for one opt-in widget (read-only).",
                annotations = new { readOnlyHint = true, destructiveHint = false, idempotentHint = true },
                inputSchema = new
                {
                    type = "object",
                    required = new[] { "widget_id" },
                    additionalProperties = false,
                    properties = new
                    {
                        widget_id = new { type = "string", minLength = 32, maxLength = 36 }
                    }
                }
            }
        }
    });

    string HandleToolsCall(JsonNode? id, JsonObject? prm)
    {
        var name = prm?["name"]?.GetValue<string>();
        var args = prm?["arguments"] as JsonObject;
        if (name == "lens_query_widgets")
        {
            var group = args?["group"]?.GetValue<string>();
            var issuesOnly = args?["issues_only"]?.GetValue<bool>() == true;
            var json = JsonSerializer.Serialize(view.ExposedWidgets(group, issuesOnly), Wire.Json);
            return ResultResponse(id, new { content = new[] { new { type = "text", text = json } } });
        }
        if (name == "lens_get_summary")
        {
            var rawId = args?["widget_id"]?.GetValue<string>();
            if (!Guid.TryParse(rawId, out var wid))
                return ErrorResponse(id, -32602, "Invalid widget_id");
            var latest = view.GetLatest(wid);
            if (latest == null)
                return ErrorResponse(id, -32002, "Widget not found or not exposed");
            var trend = view.GetTrend(wid, "7d");
            var changes = view.GetChanges(wid, 3);
            var json = JsonSerializer.Serialize(new { latest, trend, changes }, Wire.Json);
            return ResultResponse(id, new { content = new[] { new { type = "text", text = json } } });
        }
        return ErrorResponse(id, -32602, $"Unknown or disallowed tool: {name}");
    }

    static bool TryParseWidgetUri(string uri, out Guid widgetId, out string section, out string query)
    {
        widgetId = Guid.Empty;
        section = "";
        query = "";
        const string prefix = "lens://widget/";
        if (!uri.StartsWith(prefix, StringComparison.Ordinal))
            return false;
        var rest = uri[prefix.Length..];
        var qIdx = rest.IndexOf('?');
        if (qIdx >= 0)
        {
            query = rest[(qIdx + 1)..];
            rest = rest[..qIdx];
        }
        var slash = rest.IndexOf('/');
        if (slash <= 0 || slash >= rest.Length - 1)
            return false;
        if (!Guid.TryParseExact(rest[..slash], "N", out widgetId))
            return false;
        section = rest[(slash + 1)..];
        return section is "latest" or "trend" or "changes";
    }

    static string? ParseQueryValue(string query, string key)
    {
        if (string.IsNullOrEmpty(query))
            return null;
        foreach (var part in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = part.IndexOf('=');
            if (eq > 0 && string.Equals(part[..eq], key, StringComparison.Ordinal))
                return Uri.UnescapeDataString(part[(eq + 1)..]);
        }
        return null;
    }

    static string ReadJson(JsonNode? id, string uri, object payload) =>
        ResultResponse(id, new
        {
            contents = new[]
            {
                new
                {
                    uri,
                    mimeType = "application/json",
                    text = JsonSerializer.Serialize(payload, Wire.Json)
                }
            }
        });

    static string ResultResponse(JsonNode? id, object result)
    {
        var obj = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["result"] = JsonSerializer.SerializeToNode(result, Wire.Json)
        };
        return obj.ToJsonString(Wire.Json);
    }

    static string ErrorResponse(JsonNode? id, int code, string message)
    {
        var obj = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["error"] = new JsonObject
            {
                ["code"] = code,
                ["message"] = message
            }
        };
        return obj.ToJsonString(Wire.Json);
    }
}
