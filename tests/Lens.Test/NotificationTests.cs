using Lens.Core;
using static Lens.Test.Fixtures;
using static Lens.Test.Suite;

namespace Lens.Test;

internal static class NotificationTests
{
    public static void Register(Suite suite)
    {
        suite.Run("AppriseParser resolves ntfy, discord, slack, telegram and gotify URLs safely", () =>
        {
            Check(AppriseParser.TryResolve("ntfy://ntfy.example.org/alerts", out var k1, out var u1, out _, out _));
            Equal(NotificationChannelKind.Ntfy, k1);
            Equal("https://ntfy.example.org/alerts", u1);

            Check(AppriseParser.TryResolve("discord://123456789/abcdefghijklmno", out var k2, out var u2, out _, out _));
            Equal(NotificationChannelKind.WebhookDiscord, k2);
            Equal("https://discord.com/api/webhooks/123456789/abcdefghijklmno", u2);

            Check(AppriseParser.TryResolve("slack://T00/B00/XXXX", out var k3, out var u3, out _, out _));
            Equal(NotificationChannelKind.WebhookSlack, k3);
            Equal("https://hooks.slack.com/services/T00/B00/XXXX", u3);

            Check(AppriseParser.TryResolve("tgram://12345:AAABBB/987654", out var k4, out var u4, out _, out _));
            Equal(NotificationChannelKind.WebhookTelegram, k4);
            Check(u4.StartsWith("https://api.telegram.org/bot", StringComparison.Ordinal));

            Check(AppriseParser.TryResolve("gotify://gotify.example.org/AppTok123", out var k5, out var u5, out var s5, out _));
            Equal(NotificationChannelKind.GenericWebhook, k5);
            Equal("https://gotify.example.org/message", u5);
            Equal("X-Gotify-Key:AppTok123", s5);

            Check(!AppriseParser.TryResolve("ftp://evil.example/x", out _, out _, out _, out _));
            Check(!AppriseParser.TryResolve("discord://notnum/short", out _, out _, out _, out _));
        });

        suite.Run("NotificationChannelConfig defaults to redacting widget values from payloads", () =>
        {
            var cfg = new NotificationChannelConfig
            {
                Name = "Discord",
                Kind = NotificationChannelKind.WebhookDiscord,
                Enabled = true,
                EndpointUrl = "https://discord.com/api/webhooks/1/abcdef"
            };
            Check(cfg.Valid() && !cfg.IncludeValueBody && !cfg.AllowPrivate);

            var msg = new NotificationMessage(DefaultWidget.Id, "비밀 잔액", "bank.example.test", "₩9,999,999", "Change", false, Now);
            var (_, redactedBody) = AppriseParser.FormatPayload(cfg, NotificationChannelKind.WebhookDiscord, msg);
            using var redactedDoc = System.Text.Json.JsonDocument.Parse(redactedBody);
            var redactedContent = redactedDoc.RootElement.GetProperty("content").GetString() ?? "";
            Check(!redactedContent.Contains("9,999,999"));
            Check(redactedContent.Contains("비밀 잔액"));

            var optIn = cfg with { IncludeValueBody = true };
            var (_, fullBody) = AppriseParser.FormatPayload(optIn, NotificationChannelKind.WebhookDiscord, msg);
            using var fullDoc = System.Text.Json.JsonDocument.Parse(fullBody);
            var fullContent = fullDoc.RootElement.GetProperty("content").GetString() ?? "";
            Check(fullContent.Contains("9,999,999"));
        });
    }
}
