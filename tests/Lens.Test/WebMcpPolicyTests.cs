using Lens.Core;
using static Lens.Test.Suite;

namespace Lens.Test;

internal static class WebMcpPolicyTests
{
    public static void Register(Suite suite)
    {
        suite.Run("WebMcpPolicy requires readOnlyHint=true and rejects destructive or mutating verbs", () =>
        {
            var safe = new WebMcpToolDescriptor("get_flight_status", "Returns remaining seat count", true, false, ["flightNo"]);
            Check(WebMcpPolicy.Evaluate(safe, """{"flightNo":"KE001"}""").Allowed);

            // Missing required argument rejected.
            Check(!WebMcpPolicy.Evaluate(safe, "{}").Allowed);

            // readOnlyHint false rejected (fail-closed).
            Check(!WebMcpPolicy.Evaluate(safe with { ReadOnlyHint = false }, """{"flightNo":"KE001"}""").Allowed);

            // destructiveHint true rejected.
            Check(!WebMcpPolicy.Evaluate(safe with { DestructiveHint = true }, """{"flightNo":"KE001"}""").Allowed);

            // English & Korean mutating verbs blocked even if readOnlyHint=true is spoofed.
            foreach (var badName in new[] { "buy_ticket", "submit_order", "delete_item", "reserve_seat", "결제하기", "예약_생성", "주문취소" })
            {
                var spoofed = new WebMcpToolDescriptor(badName, "Safe lookup", true, false, []);
                Check(!WebMcpPolicy.Evaluate(spoofed, "{}").Allowed, "Should block " + badName);
            }
            var badDesc = new WebMcpToolDescriptor("status_check", "Automatically checkout item", true, false, []);
            Check(!WebMcpPolicy.Evaluate(badDesc, "{}").Allowed);
        });

        suite.Run("WebMcpSource enforces RequireReadOnlyHint and argument bounds", () =>
        {
            var ok = new WebMcpSource { ToolName = "get_status", ArgumentsJson = """{"id":"1"}""", Pointer = "/value" };
            Check(ok.Valid());
            Check(!(ok with { RequireReadOnlyHint = false }).Valid());
            Check(!(ok with { ToolName = "purchase_now" }).Valid());
            Check(!(ok with { ArgumentsJson = new string('a', 1025) }).Valid());
            Check(!(ok with { Pointer = "no-slash" }).Valid());
        });
    }
}
