using System.Text.RegularExpressions;

namespace Lens.Core;

public sealed record RecipeParam(
    string Key,
    string Label,
    string Pattern,
    bool Required = true,
    string Placeholder = "");

public sealed record RssHubRecipe(
    string Id,
    string Title,
    string Description,
    string RouteTemplate,
    RecipeParam[] Params,
    int DefaultIntervalMinutes = 30);

public static class RssHubTemplate
{
    public const string DefaultPublicHint = "https://rsshub.example.com";

    public static readonly RssHubRecipe[] BuiltIn =
    [
        new(
            "github-releases",
            "GitHub 릴리스",
            "저장소의 최신 릴리스 노트를 RSS 목록으로 구독합니다.",
            "/github/release/{owner}/{repo}",
            [
                new("owner", "소유자 / 조직", @"^[A-Za-z0-9][A-Za-z0-9-]{0,38}$", true, "dotnet"),
                new("repo", "저장소 이름", @"^[A-Za-z0-9._-]{1,64}$", true, "runtime")
            ],
            30),
        new(
            "github-commits",
            "GitHub 커밋",
            "저장소 기본 브랜치의 최근 커밋을 추적합니다.",
            "/github/commits/{owner}/{repo}",
            [
                new("owner", "소유자 / 조직", @"^[A-Za-z0-9][A-Za-z0-9-]{0,38}$", true, "microsoft"),
                new("repo", "저장소 이름", @"^[A-Za-z0-9._-]{1,64}$", true, "vscode")
            ],
            30),
        new(
            "github-issues",
            "GitHub 이슈",
            "저장소의 최근 열린 이슈를 확인합니다.",
            "/github/issue/{owner}/{repo}",
            [
                new("owner", "소유자 / 조직", @"^[A-Za-z0-9][A-Za-z0-9-]{0,38}$", true, "microsoft"),
                new("repo", "저장소 이름", @"^[A-Za-z0-9._-]{1,64}$", true, "TypeScript")
            ],
            30),
        new(
            "hackernews-front",
            "Hacker News 인기글",
            "Hacker News 프런트 페이지 상위 항목을 구독합니다.",
            "/hackernews/{section}",
            [
                new("section", "구분 (best · newest · show)", @"^(best|newest|show|ask|front)$", true, "best")
            ],
            30),
        new(
            "npm-version",
            "npm 패키지 버전",
            "npm 패키지의 배포 버전을 RSS로 확인합니다.",
            "/npm/package/{name}",
            [
                new("name", "패키지 이름 (예: typescript)", @"^[a-z0-9][a-z0-9._-]{0,63}$", true, "typescript")
            ],
            60),
        new(
            "pypi-release",
            "PyPI 패키지 릴리스",
            "Python 패키지의 새 버전 출시를 확인합니다.",
            "/pypi/project/{name}",
            [
                new("name", "패키지 이름 (예: httpx)", @"^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$", true, "httpx")
            ],
            60)
    ];

    public static bool TryBuildUrl(
        string baseUrl,
        RssHubRecipe recipe,
        IReadOnlyDictionary<string, string> values,
        out string url,
        out string error)
    {
        url = "";
        error = "";
        if (!Wire.IsWeb(baseUrl))
        {
            error = "RSSHub 서버 주소는 http 또는 https로 시작하는 올바른 주소여야 합니다.";
            return false;
        }
        var root = baseUrl.Trim().TrimEnd('/');
        if (root.Contains('?') || root.Contains('#'))
        {
            error = "RSSHub 기본 주소에는 쿼리나 해시(#)를 포함할 수 없습니다.";
            return false;
        }
        var route = recipe.RouteTemplate;
        foreach (var p in recipe.Params)
        {
            var raw = values.TryGetValue(p.Key, out var v) ? v.Trim() : "";
            if (raw.Length == 0)
            {
                if (p.Required)
                {
                    error = $"‘{p.Label}’ 값을 입력하세요.";
                    return false;
                }
                route = route.Replace("{" + p.Key + "}", "", StringComparison.Ordinal);
                continue;
            }
            if (raw.Contains("..", StringComparison.Ordinal) ||
                raw.Contains('/') || raw.Contains('\\') ||
                raw.Contains('?') || raw.Contains('#') ||
                raw.Any(char.IsControl))
            {
                error = $"‘{p.Label}’에 허용되지 않는 경로 문자가 포함되어 있습니다.";
                return false;
            }
            try
            {
                if (!Regex.IsMatch(raw, p.Pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200)))
                {
                    error = $"‘{p.Label}’ 형식이 올바르지 않습니다.";
                    return false;
                }
            }
            catch (RegexMatchTimeoutException)
            {
                error = $"‘{p.Label}’ 검증 시간이 초과되었습니다.";
                return false;
            }
            route = route.Replace("{" + p.Key + "}", Uri.EscapeDataString(raw), StringComparison.Ordinal);
        }

        if (!route.StartsWith('/'))
            route = "/" + route;
        var candidate = root + route;
        if (!Wire.IsWeb(candidate))
        {
            error = "완성된 RSSHub 주소를 확인할 수 없습니다.";
            return false;
        }
        url = new Uri(candidate).AbsoluteUri;
        return true;
    }
}
