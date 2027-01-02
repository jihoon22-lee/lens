namespace Lens.Core;

public static class AttentionRank
{
    public static int Score(
        ErrorKind failureKind,
        bool hasError,
        bool hasHealingProposal,
        DateTimeOffset? lastAlert,
        bool hasAnomaly,
        bool paused,
        bool inactiveHours,
        DateTimeOffset? now = null)
    {
        var stamp = now ?? DateTimeOffset.UtcNow;
        if (failureKind == ErrorKind.AuthRequired)
            return 100;
        if (hasError && hasHealingProposal)
            return 90;
        if (hasError)
            return 80;
        if (lastAlert is { } a && stamp - a < TimeSpan.FromMinutes(30))
            return 70;
        if (hasAnomaly)
            return 60;
        if (paused)
            return 10;
        if (inactiveHours)
            return 5;
        return 30;
    }
}
