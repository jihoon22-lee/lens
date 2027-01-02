namespace Lens.Core;

public static class IciCompare
{
    public static string[] BuildArguments(string prevPngPath, string currPngPath, int tolerance = 8) =>
    [
        prevPngPath,
        currPngPath,
        "--inspect",
        "--intent=compare",
        "--diff",
        "--auto-align",
        $"--tol={Math.Clamp(tolerance, 0, 64)}"
    ];
}
