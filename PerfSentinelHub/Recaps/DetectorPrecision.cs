namespace PerfSentinelHub.Recaps;

/// <summary>
///     What the acks say about one detector. Acked counts every acknowledged finding, typed or
///     not, and Untyped the part of it that carries no kind.
/// </summary>
public sealed record PrecisionCounts(
    string FindingType, long FindingsTotal, long Acked, long Untyped,
    long FalsePositive, long Intentional, long Other);

/// <summary>
///     The shares of a detector's typed acks, with their Wilson intervals. They are null, and Shown
///     false, while too few acks carry a kind to say anything.
/// </summary>
public sealed record DetectorPrecisionRow(
    string FindingType, long FindingsTotal, long Acked, long Untyped,
    long FalsePositive, long Intentional, long Other,
    double? FpRate, double? FpCiLow, double? FpCiHigh,
    double? EffectiveRate, double? EffectiveCiLow, double? EffectiveCiHigh,
    bool Shown);

public static class DetectorPrecision
{
    public const long MinTypedAcks = 5;

    /// <summary>
    ///     The shares are taken over the typed acks only. EffectiveRate counts the intentional ones
    ///     with the false positives: both are a finding the developers chose to leave alone.
    /// </summary>
    public static DetectorPrecisionRow Of(PrecisionCounts counts)
    {
        var typed = counts.FalsePositive + counts.Intentional + counts.Other;
        if (typed < MinTypedAcks)
            return Row(counts, null, null, null, null, null, null, false);

        var effective = counts.FalsePositive + counts.Intentional;
        var fp = Wilson.Interval(counts.FalsePositive, typed);
        var eff = Wilson.Interval(effective, typed);
        return Row(
            counts, (double)counts.FalsePositive / typed, fp.Low, fp.High,
            (double)effective / typed, eff.Low, eff.High, true);
    }

    private static DetectorPrecisionRow Row(
        PrecisionCounts c, double? fpRate, double? fpLow, double? fpHigh,
        double? effectiveRate, double? effectiveLow, double? effectiveHigh, bool shown)
    {
        return new DetectorPrecisionRow(
            c.FindingType, c.FindingsTotal, c.Acked, c.Untyped, c.FalsePositive, c.Intentional, c.Other,
            fpRate, fpLow, fpHigh, effectiveRate, effectiveLow, effectiveHigh, shown);
    }
}
