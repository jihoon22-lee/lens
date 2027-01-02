using Lens.Core;
using static Lens.Test.Fixtures;
using static Lens.Test.Suite;

namespace Lens.Test;

internal static class AttentionRankTests
{
    public static void Register(Suite suite)
    {
        suite.Run("AttentionRank orders widget states from AuthRequired down to InactiveHours", () =>
        {
            var auth = AttentionRank.Score(ErrorKind.AuthRequired, true, false, null, false, false, false, Now);
            var heal = AttentionRank.Score(ErrorKind.TargetMissing, true, true, null, false, false, false, Now);
            var err = AttentionRank.Score(ErrorKind.Network, true, false, null, false, false, false, Now);
            var alert = AttentionRank.Score(ErrorKind.None, false, false, Now.AddMinutes(-5), false, false, false, Now);
            var anom = AttentionRank.Score(ErrorKind.None, false, false, Now.AddHours(-2), true, false, false, Now);
            var normal = AttentionRank.Score(ErrorKind.None, false, false, null, false, false, false, Now);
            var paused = AttentionRank.Score(ErrorKind.None, false, false, null, false, true, false, Now);
            var inactive = AttentionRank.Score(ErrorKind.None, false, false, null, false, false, true, Now);

            Check(auth > heal);
            Check(heal > err);
            Check(err > alert);
            Check(alert > anom);
            Check(anom > normal);
            Check(normal > paused);
            Check(paused > inactive);
        });
    }
}
