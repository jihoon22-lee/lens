using System.Security.Cryptography;
using System.Text;

namespace Lens.Core;

public sealed record PushSourceConfig
{
    public int ExpectedEveryMinutes { get; init; } = 60;
    public int RateLimitPerMinute { get; init; } = 6;
    public string Unit { get; init; } = "";

    public bool Valid() =>
        ExpectedEveryMinutes is >= 1 and <= 10_080 &&
        RateLimitPerMinute is >= 1 and <= 6 &&
        Unit is { Length: <= 16 } && !Unit.Any(char.IsControl);
}

public sealed record PushPayload(
    int SchemaVersion,
    string Kind,
    string Text,
    decimal? NumericValue,
    string Caption,
    DateTimeOffset? Timestamp)
{
    public const int MaxBytes = 65_536;

    public bool Valid() =>
        SchemaVersion == 1 &&
        Kind is "value" or "list" &&
        Text is { Length: <= 250 } &&
        Caption is { Length: <= 120 } &&
        (Text.Length > 0 || NumericValue.HasValue);

    public Reading ToReading(string fallbackCaption, string unit = "")
    {
        var display = Text.Length > 0
            ? Text
            : NumericValue!.Value.ToString("#,0.####", System.Globalization.CultureInfo.InvariantCulture) + unit;
        return new Reading
        {
            Clip = new Clip(0, 0, 300, 120),
            Kind = "value",
            Text = display.Length <= 250 ? display : display[..250],
            Caption = Caption.Length > 0 ? Caption : fallbackCaption[..Math.Min(120, fallbackCaption.Length)]
        };
    }
}

public static class PushToken
{
    public static string Generate()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        return Convert.ToBase64String(bytes).Replace('+', '-').Replace('/', '_').TrimEnd('=');
    }

    public static byte[] Hash(string token) =>
        SHA256.HashData(Encoding.UTF8.GetBytes(token ?? ""));

    public static bool Verify(string? token, byte[]? expectedHash)
    {
        if (string.IsNullOrEmpty(token) || expectedHash is not { Length: 32 })
            return false;
        var actual = Hash(token);
        return CryptographicOperations.FixedTimeEquals(actual, expectedHash);
    }
}

public sealed class PushRateLimiter
{
    readonly object gate = new();
    readonly Dictionary<Guid, Queue<DateTimeOffset>> hits = [];
    static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    public bool Allow(Guid widgetId, int maxPerMinute, DateTimeOffset? now = null)
    {
        var stamp = now ?? DateTimeOffset.UtcNow;
        var limit = Math.Clamp(maxPerMinute, 1, 6);
        lock (gate)
        {
            if (!hits.TryGetValue(widgetId, out var q))
                hits[widgetId] = q = new Queue<DateTimeOffset>();
            while (q.Count > 0 && stamp - q.Peek() >= Window)
                q.Dequeue();
            if (q.Count >= limit)
                return false;
            q.Enqueue(stamp);
            return true;
        }
    }
}
