using Lens.Core;
using static Lens.Test.Suite;

namespace Lens.Test;

internal static class RssHubTests
{
    public static void Register(Suite suite)
    {
        suite.Run("RssHubTemplate builds safe URLs for built-in recipes", () =>
        {
            var recipe = RssHubTemplate.BuiltIn.Single(r => r.Id == "github-releases");
            var ok = RssHubTemplate.TryBuildUrl(
                "https://rsshub.example.org/",
                recipe,
                new Dictionary<string, string> { ["owner"] = "dotnet", ["repo"] = "runtime" },
                out var url,
                out var err);
            Check(ok, err);
            Equal("https://rsshub.example.org/github/release/dotnet/runtime", url);
        });

        suite.Run("RssHubTemplate blocks path traversal, query injection, invalid base and bad regex", () =>
        {
            var recipe = RssHubTemplate.BuiltIn.Single(r => r.Id == "github-releases");
            Check(!RssHubTemplate.TryBuildUrl("ftp://rsshub.example.org", recipe,
                new Dictionary<string, string> { ["owner"] = "dotnet", ["repo"] = "runtime" }, out _, out _));
            Check(!RssHubTemplate.TryBuildUrl("https://rsshub.example.org/?foo=bar", recipe,
                new Dictionary<string, string> { ["owner"] = "dotnet", ["repo"] = "runtime" }, out _, out _));
            Check(!RssHubTemplate.TryBuildUrl("https://rsshub.example.org", recipe,
                new Dictionary<string, string> { ["owner"] = "..", ["repo"] = "runtime" }, out _, out _));
            Check(!RssHubTemplate.TryBuildUrl("https://rsshub.example.org", recipe,
                new Dictionary<string, string> { ["owner"] = "dotnet", ["repo"] = "runtime/evil" }, out _, out _));
            Check(!RssHubTemplate.TryBuildUrl("https://rsshub.example.org", recipe,
                new Dictionary<string, string> { ["owner"] = "dotnet", ["repo"] = "runtime?token=1" }, out _, out _));
            Check(!RssHubTemplate.TryBuildUrl("https://rsshub.example.org", recipe,
                new Dictionary<string, string> { ["owner"] = "", ["repo"] = "runtime" }, out _, out _));

            var hn = RssHubTemplate.BuiltIn.Single(r => r.Id == "hackernews-front");
            Check(RssHubTemplate.TryBuildUrl("https://rsshub.example.org", hn,
                new Dictionary<string, string> { ["section"] = "best" }, out var hnUrl, out _));
            Equal("https://rsshub.example.org/hackernews/best", hnUrl);
            Check(!RssHubTemplate.TryBuildUrl("https://rsshub.example.org", hn,
                new Dictionary<string, string> { ["section"] = "admin" }, out _, out _));
        });
    }
}
