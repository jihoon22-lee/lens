using Lens.Core;
using static Lens.Test.Fixtures;
using static Lens.Test.Suite;

namespace Lens.Test;

internal static class PushSensorTests
{
    public static void Register(Suite suite)
    {
        suite.Run("PushToken generates unique 256-bit tokens and rejects wrong or cross-widget hashes", () =>
        {
            var t1 = PushToken.Generate();
            var t2 = PushToken.Generate();
            Check(t1.Length >= 40 && t1 != t2);
            var h1 = PushToken.Hash(t1);
            var h2 = PushToken.Hash(t2);
            Check(PushToken.Verify(t1, h1));
            Check(!PushToken.Verify(t2, h1));
            Check(!PushToken.Verify(t1, h2));
            Check(!PushToken.Verify("", h1));
            Check(!PushToken.Verify(t1, [1, 2, 3]));
        });

        suite.Run("PushRateLimiter enforces max 6 requests per minute per widget independently", () =>
        {
            var limiter = new PushRateLimiter();
            var w1 = Guid.NewGuid();
            var w2 = Guid.NewGuid();
            for (int i = 0; i < 6; i++)
                Check(limiter.Allow(w1, 6, Now.AddSeconds(i * 5)));
            Check(!limiter.Allow(w1, 6, Now.AddSeconds(35)));
            // Separate widget is unaffected.
            Check(limiter.Allow(w2, 6, Now.AddSeconds(35)));
            // Window rolls forward after 60 seconds.
            Check(limiter.Allow(w1, 6, Now.AddSeconds(61)));
        });

        suite.Run("PushPayload validates schema and Store persists push_tokens with cascade delete", () =>
        {
            var payload = new PushPayload(1, "value", "42.7%", 42.7m, "CI CPU", Now);
            Check(payload.Valid());
            Equal("42.7%", payload.ToReading("fallback").Text);
            Check(!(payload with { SchemaVersion = 2 }).Valid());
            Check(!(payload with { Text = "", NumericValue = null }).Valid());

            using var store = new Store(":memory:", new TestProtection());
            var pw = DefaultWidget with
            {
                Id = Guid.NewGuid(),
                Name = "Runner",
                Url = Wire.PushUrl,
                Source = SourceKind.Push,
                Push = new PushSourceConfig { ExpectedEveryMinutes = 30, Unit = "%" }
            };
            pw.Check();
            var tok = PushToken.Generate();
            var hash = PushToken.Hash(tok);
            store.Save(pw);
            store.SavePushToken(pw.Id, hash, pw.Push);
            Check(PushToken.Verify(tok, store.LoadPushTokenHash(pw.Id)));
            store.TouchPushSeen(pw.Id, Now);
            Equal(1, store.LoadAllPushTokenHashes().Count);
            store.Delete(pw.Id);
            Check(store.LoadPushTokenHash(pw.Id) == null);
            Equal(0, store.LoadAllPushTokenHashes().Count);
        });
    }
}
