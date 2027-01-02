using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Lens.Core;

public enum NotificationChannelKind
{
    WindowsToast,
    Ntfy,
    WebhookDiscord,
    WebhookSlack,
    WebhookTelegram,
    GenericWebhook,
    Apprise
}

public sealed record NotificationChannelConfig
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N")[..12];
    public string Name { get; init; } = "";
    public NotificationChannelKind Kind { get; init; } = NotificationChannelKind.Ntfy;
    public bool Enabled { get; init; }
    public string EndpointUrl { get; init; } = "";
    public string SecretHeader { get; init; } = "";
    public bool IncludeValueBody { get; init; }
    public bool AllowPrivate { get; init; }

    public bool Valid()
    {
        if (string.IsNullOrWhiteSpace(Id) || Id.Length > 32 || Id.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-' && c != '_'))
            return false;
        if (Name is not { Length: <= 60 } || Name.Any(char.IsControl))
            return false;
        if (!Enum.IsDefined(Kind))
            return false;
        if (SecretHeader is not { Length: <= 512 } || SecretHeader.Any(char.IsControl))
            return false;
        if (Kind == NotificationChannelKind.WindowsToast)
            return true;
        if (string.IsNullOrWhiteSpace(EndpointUrl) || EndpointUrl.Length > 1024 || EndpointUrl.Any(char.IsControl))
            return false;
        if (Kind == NotificationChannelKind.Apprise)
            return AppriseParser.TryResolve(EndpointUrl, out _, out _, out _, out _);
        return Wire.IsWeb(EndpointUrl);
    }
}

public sealed record NotificationMessage(
    Guid WidgetId,
    string WidgetName,
    string Host,
    string Summary,
    string RuleLabel,
    bool Silent,
    DateTimeOffset Time);

public static class AppriseParser
{
    public static bool TryResolve(
        string appriseUrl,
        out NotificationChannelKind resolvedKind,
        out string httpsEndpoint,
        out string secretHeader,
        out string error)
    {
        resolvedKind = NotificationChannelKind.GenericWebhook;
        httpsEndpoint = "";
        secretHeader = "";
        error = "";

        if (string.IsNullOrWhiteSpace(appriseUrl) || appriseUrl.Length > 1024 || appriseUrl.Any(char.IsControl))
        {
            error = "유효한 Apprise URL을 입력하세요.";
            return false;
        }
        var sep = appriseUrl.IndexOf("://", StringComparison.Ordinal);
        if (sep <= 0)
        {
            error = "Apprise URL 스킴(ntfy://, discord://, slack://, tgram://, gotify://)이 필요합니다.";
            return false;
        }
        var scheme = appriseUrl[..sep].ToLowerInvariant();
        var rest = appriseUrl[(sep + 3)..];
        if (rest.Length == 0)
        {
            error = "Apprise URL 대상 정보가 비어 있습니다.";
            return false;
        }

        switch (scheme)
        {
            case "ntfy":
            case "ntfys":
                {
                    if (!Uri.TryCreate("https://" + rest, UriKind.Absolute, out var u) || u.Host.Length == 0 || u.AbsolutePath.Trim('/').Length == 0)
                    {
                        error = "ntfy://host/topic 형식을 사용하세요.";
                        return false;
                    }
                    if (!string.IsNullOrEmpty(u.UserInfo))
                        secretHeader = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(u.UserInfo));
                    var builder = new UriBuilder(u) { Scheme = "https", UserName = "", Password = "" };
                    httpsEndpoint = builder.Uri.AbsoluteUri;
                    resolvedKind = NotificationChannelKind.Ntfy;
                    return Wire.IsWeb(httpsEndpoint);
                }
            case "discord":
                {
                    var parts = rest.Trim('/').Split('/');
                    if (parts.Length < 2 || !parts[0].All(char.IsAsciiDigit) || parts[1].Length < 10)
                    {
                        error = "discord://webhook_id/webhook_token 형식을 사용하세요.";
                        return false;
                    }
                    httpsEndpoint = $"https://discord.com/api/webhooks/{Uri.EscapeDataString(parts[0])}/{Uri.EscapeDataString(parts[1])}";
                    resolvedKind = NotificationChannelKind.WebhookDiscord;
                    return true;
                }
            case "slack":
                {
                    var parts = rest.Trim('/').Split('/');
                    if (parts.Length < 3 || parts.Take(3).Any(string.IsNullOrWhiteSpace))
                    {
                        error = "slack://tokenA/tokenB/tokenC 형식을 사용하세요.";
                        return false;
                    }
                    httpsEndpoint = $"https://hooks.slack.com/services/{Uri.EscapeDataString(parts[0])}/{Uri.EscapeDataString(parts[1])}/{Uri.EscapeDataString(parts[2])}";
                    resolvedKind = NotificationChannelKind.WebhookSlack;
                    return true;
                }
            case "tgram":
                {
                    var parts = rest.Trim('/').Split('/');
                    if (parts.Length < 2 || !parts[0].Contains(':') || string.IsNullOrWhiteSpace(parts[1]))
                    {
                        error = "tgram://bot_token/chat_id 형식을 사용하세요.";
                        return false;
                    }
                    httpsEndpoint = $"https://api.telegram.org/bot{Uri.EscapeDataString(parts[0])}/sendMessage?chat_id={Uri.EscapeDataString(parts[1])}";
                    resolvedKind = NotificationChannelKind.WebhookTelegram;
                    return true;
                }
            case "gotify":
                {
                    var slash = rest.LastIndexOf('/');
                    if (slash <= 0 || slash >= rest.Length - 1)
                    {
                        error = "gotify://host/token 형식을 사용하세요.";
                        return false;
                    }
                    var hostPart = rest[..slash];
                    var token = rest[(slash + 1)..].Trim();
                    if (!Uri.TryCreate("https://" + hostPart, UriKind.Absolute, out var u) || u.Host.Length == 0 || token.Length < 4)
                    {
                        error = "gotify://host/token 형식을 확인하세요.";
                        return false;
                    }
                    httpsEndpoint = new UriBuilder(u) { Scheme = "https", Path = "/message", Query = "" }.Uri.AbsoluteUri;
                    secretHeader = "X-Gotify-Key:" + token;
                    resolvedKind = NotificationChannelKind.GenericWebhook;
                    return Wire.IsWeb(httpsEndpoint);
                }
            default:
                error = $"지원하지 않는 Apprise 스킴입니다: {scheme}";
                return false;
        }
    }

    public static (string ContentType, string Body) FormatPayload(
        NotificationChannelConfig config,
        NotificationChannelKind effectiveKind,
        NotificationMessage msg)
    {
        var title = $"lens 알림: {msg.WidgetName}";
        // Privacy by default: never send raw widget values unless explicitly opted in.
        var body = config.IncludeValueBody && !string.IsNullOrWhiteSpace(msg.Summary)
            ? $"{title}\n{Trunc(msg.Summary, 240)}"
            : $"{title} (조건 충족)";

        return effectiveKind switch
        {
            NotificationChannelKind.Ntfy => ("text/plain", body),
            NotificationChannelKind.WebhookDiscord => (
                "application/json",
                JsonSerializer.Serialize(new { content = body })),
            NotificationChannelKind.WebhookSlack => (
                "application/json",
                JsonSerializer.Serialize(new { text = body })),
            NotificationChannelKind.WebhookTelegram => (
                "application/json",
                JsonSerializer.Serialize(new { text = body, disable_notification = msg.Silent })),
            _ => (
                "application/json",
                JsonSerializer.Serialize(new
                {
                    @event = "lens.alert",
                    widgetId = msg.WidgetId.ToString("N"),
                    widgetName = msg.WidgetName,
                    host = msg.Host,
                    summary = config.IncludeValueBody ? Trunc(msg.Summary, 240) : "",
                    rule = msg.RuleLabel,
                    silent = msg.Silent,
                    time = msg.Time.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)
                }))
        };
    }

    static string Trunc(string s, int max) => s.Length <= max ? s : s[..max];
}
