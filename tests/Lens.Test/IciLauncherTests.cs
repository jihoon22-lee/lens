using Lens.Core;
using static Lens.Test.Suite;

namespace Lens.Test;

internal static class IciLauncherTests
{
    public static void Register(Suite suite)
    {
        suite.Run("IciCompare builds canonical ICI2 CLI arguments", () =>
        {
            var args = IciCompare.BuildArguments(@"C:\tmp\prev.png", @"C:\tmp\curr.png");
            Check(args.SequenceEqual([
                @"C:\tmp\prev.png",
                @"C:\tmp\curr.png",
                "--inspect",
                "--intent=compare",
                "--diff",
                "--auto-align",
                "--tol=8"
            ]));

            var clamped = IciCompare.BuildArguments("a.png", "b.png", 999);
            Equal("--tol=64", clamped[^1]);
        });
    }
}
