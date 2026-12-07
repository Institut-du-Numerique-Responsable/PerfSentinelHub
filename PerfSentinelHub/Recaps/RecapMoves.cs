namespace PerfSentinelHub.Recaps;

public static class RecapMoves
{
    private const int NothingMovedRanks = 10;

    /// <summary>
    ///     How a finding moved between two equal-length windows. The I/O volume is the metric
    ///     when either side has it, the detections otherwise. A side the data cannot compare
    ///     reads "unknown", never a drop.
    /// </summary>
    public static (string Trend, double? Change) Trend(RecapFinding current, RecapFinding? previous, double threshold)
    {
        if (previous is null) return ("new", null);

        var io = current.AvoidableIoOps > 0 || previous.AvoidableIoOps > 0;
        var now = io ? current.AvoidableIoOps : current.Detections;
        var before = io ? previous.AvoidableIoOps : previous.Detections;

        if (now is null && before is null) return ("unknown", null);
        if (now > 0 && before is 0) return ("up", null);
        return now is { } cur && before is { } prev ? Compare(cur, prev, threshold) : ("unknown", null);
    }

    /// <summary>
    ///     The relative change from <paramref name="before" /> to <paramref name="now" /> against the movement
    ///     threshold. From zero, any amount is up with no percentage; zero to zero is flat.
    /// </summary>
    public static (string Trend, double? Change) Compare(double now, double before, double threshold)
    {
        if (before == 0) return now > 0 ? ("up", null) : ("flat", 0);

        var change = (now - before) / before;
        if (change >= threshold) return ("up", change);
        return (change <= -threshold ? "down" : "flat", change);
    }

    /// <summary>
    ///     True when no finding appeared, left, came back or was done-but-detected, and none of
    ///     the top ten went up or down. A gone finding whose fix was confirmed is in Gone already.
    /// </summary>
    public static bool NothingMoved(RecapMovements moves, IReadOnlyList<RecapPriority> ranked)
    {
        return moves.New.Count == 0 &&
               moves.Gone.Count == 0 &&
               moves.CameBack.Count == 0 &&
               moves.DoneStillDetected.Count == 0 &&
               !ranked.Take(NothingMovedRanks).Any(priority => priority.Trend is "up" or "down");
    }
}
