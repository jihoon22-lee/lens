using System.Text.Json;
using Lens.Core;
using static Lens.Test.Fixtures;
using static Lens.Test.Suite;

namespace Lens.Test;

internal static class McpProtocolTests
{
    sealed class FakeMcpView(Guid exposedId, Guid secretId) : IMcpReadView
    {
        public IReadOnlyList<McpWidgetSummary> ExposedWidgets(string? group = null, bool issuesOnly = false)
        {
            var all = new[]
            {
                new McpWidgetSummary(exposedId, "공개 환율", "finance", "value", "json", "api.example.test", "확인", Now, false)
            };
            return all
                .Where(w => string.IsNullOrEmpty(group) || w.Group == group)
                .Where(w => !issuesOnly || w.HasError)
                .ToArray();
        }

        public McpWidgetLatest? GetLatest(Guid id) =>
            id == exposedId
                ? new McpWidgetLatest(id, "공개 환율", "value", "1350", [], [], "확인", false, "None", Now, null, null)
                : null;

        public McpWidgetTrend? GetTrend(Guid id, string range) =>
            id == exposedId
                ? new McpWidgetTrend(id, range, new MetricSummary(2, 1340, 1350, 1345, 1340, 1350, 10, 0.75m), [], null, null)
                : null;

        public McpWidgetChanges? GetChanges(Guid id, int limit) =>
            id == exposedId
                ? new McpWidgetChanges(id, [new McpWidgetChangeEntry(Now, true, "+10", "1340", "1350")])
                : null;
    }

    public static void Register(Suite suite)
    {
        suite.Run("McpProtocolHandler enforces opt-in default-deny and exposes zero mutating tools", () =>
        {
            var exposedId = Guid.NewGuid();
            var secretId = Guid.NewGuid();
            var handler = new McpProtocolHandler(new FakeMcpView(exposedId, secretId));

            // Initialize handshake.
            var init = handler.HandleMessage("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{}}""")!;
            Check(init.Contains("lens-mcp") && init.Contains(McpProtocolHandler.ProtocolVersion));

            // Notifications return null.
            Check(handler.HandleMessage("""{"jsonrpc":"2.0","method":"notifications/initialized"}""") == null);

            // resources/list contains ONLY exposed widget, NEVER secretId.
            var list = handler.HandleMessage("""{"jsonrpc":"2.0","id":2,"method":"resources/list"}""")!;
            Check(list.Contains(exposedId.ToString("N")));
            Check(!list.Contains(secretId.ToString("N")));
            Check(!list.Contains("secret"));

            // Secret widget read & subscribe are rejected with -32002.
            var secretRead = handler.HandleMessage(
                $$$"""{"jsonrpc":"2.0","id":3,"method":"resources/read","params":{"uri":"lens://widget/{{{secretId:N}}}/latest"}}""")!;
            Check(secretRead.Contains("-32002"));
            var secretSub = handler.HandleMessage(
                $$$"""{"jsonrpc":"2.0","id":4,"method":"resources/subscribe","params":{"uri":"lens://widget/{{{secretId:N}}}/latest"}}""")!;
            Check(secretSub.Contains("-32002"));

            // Exposed widget read, trend, changes, and subscribe succeed.
            var okRead = handler.HandleMessage(
                $$$"""{"jsonrpc":"2.0","id":5,"method":"resources/read","params":{"uri":"lens://widget/{{{exposedId:N}}}/latest"}}""")!;
            Check(okRead.Contains("1350"));
            var okSub = handler.HandleMessage(
                $$$"""{"jsonrpc":"2.0","id":6,"method":"resources/subscribe","params":{"uri":"lens://widget/{{{exposedId:N}}}/latest"}}""")!;
            Check(!okSub.Contains("error"));
            Check(handler.IsSubscribed($"lens://widget/{exposedId:N}/latest"));
            var notif = McpProtocolHandler.BuildResourceUpdatedNotification($"lens://widget/{exposedId:N}/latest");
            Check(notif.Contains("notifications/resources/updated"));

            // Unsubscribe removes subscription.
            handler.HandleMessage(
                $$$"""{"jsonrpc":"2.0","id":7,"method":"resources/unsubscribe","params":{"uri":"lens://widget/{{{exposedId:N}}}/latest"}}""");
            Check(!handler.IsSubscribed($"lens://widget/{exposedId:N}/latest"));

            // tools/list contains ONLY read-only tools.
            var tools = handler.HandleMessage("""{"jsonrpc":"2.0","id":8,"method":"tools/list"}""")!;
            using var doc = JsonDocument.Parse(tools);
            var toolNames = doc.RootElement.GetProperty("result").GetProperty("tools")
                .EnumerateArray().Select(t => t.GetProperty("name").GetString()).ToArray();
            Equal(2, toolNames.Length);
            Check(toolNames.Contains("lens_query_widgets") && toolNames.Contains("lens_get_summary"));

            // Disallowed mutating tool rejected.
            var badTool = handler.HandleMessage("""{"jsonrpc":"2.0","id":9,"method":"tools/call","params":{"name":"lens_delete_widget","arguments":{}}}""")!;
            Check(badTool.Contains("error"));
        });

        suite.Run("McpProtocolHandler SafeHost strips URL paths and query secrets", () =>
        {
            Equal("api.example.test", McpProtocolHandler.SafeHost("https://api.example.test/v1/rates?token=secret123", SourceKind.Json));
            Equal("formula", McpProtocolHandler.SafeHost(Wire.FormulaUrl, SourceKind.Formula));
            Equal("push", McpProtocolHandler.SafeHost(Wire.PushUrl, SourceKind.Push));
            Check(!DefaultWidget.ExposeToMcp);
        });
    }
}
