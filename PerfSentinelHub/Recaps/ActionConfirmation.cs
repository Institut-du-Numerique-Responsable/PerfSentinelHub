namespace PerfSentinelHub.Recaps;

public static class ActionConfirmation
{
    private const long DayMs = 86_400_000;

    /// <summary>The days before the done day a confirmation compares the days after it with.</summary>
    public const int PreDays = 7;

    /// <summary>
    ///     The day a verdict counts from: the done day, plus the grace when Jira tracks the action, since a
    ///     ticket goes done before its fix reaches every source.
    /// </summary>
    public static int ReferenceDay(long doneAtMs, bool linked, int graceDays)
    {
        return (int)(doneAtMs / DayMs) + (linked ? graceDays : 0);
    }

    /// <summary>
    ///     Whether a fix marked done held. Only days after the reference day count, since the fix
    ///     may have shipped late that day: a detection after a clean sealed day means it came back,
    ///     a detection before one contradicts it. With no detection, the sealed days after the
    ///     reference day are compared with the sealed days of the <see cref="PreDays" /> before the
    ///     done day, and the action is confirmed once the upper end of the rate ratio's interval is
    ///     below 1. It stays awaiting until then, or while either side has no sealed day.
    /// </summary>
    public static string Judge(
        int referenceDay, int doneDay, IReadOnlyCollection<int> detectionDays, IReadOnlyList<ConfirmationDay> sealedDays)
    {
        var detected = detectionDays.Where(day => day > referenceDay).Order().Select(day => (int?)day).FirstOrDefault();
        if (detected is { } first)
            return sealedDays.Any(day => day.Day > referenceDay && day.Day < first) ? "came_back" : "contradicted";

        List<ConfirmationDay> pre = [.. sealedDays.Where(day => day.Day >= doneDay - PreDays && day.Day < doneDay)];
        List<ConfirmationDay> post = [.. sealedDays.Where(day => day.Day > referenceDay)];
        return pre.Count > 0 && post.Count > 0 && Drops(pre, post) ? "confirmed" : "awaiting";
    }

    // Traffic is the exposure when every compared day counts it, sealed sources otherwise. A side that
    // counted no trace at all saw no traffic, and an idle service proves no drop.
    private static bool Drops(List<ConfirmationDay> pre, List<ConfirmationDay> post)
    {
        var traffic = pre.Concat(post).All(day => day.Traces is not null);
        if (traffic && (pre.Sum(day => day.Traces) == 0 || post.Sum(day => day.Traces) == 0))
            return false;
        List<DayCount> before = [.. pre.Select(day => Count(day, traffic))];
        List<DayCount> after = [.. post.Select(day => new DayCount(0, Count(day, traffic).Exposure))];
        var result = RateRatio.Compare(
            before.Sum(day => day.Count), before.Sum(day => day.Exposure), 0, after.Sum(day => day.Exposure),
            dispersion: RateRatio.Dispersion(before, after));
        return result.CiHigh < 1;
    }

    private static DayCount Count(ConfirmationDay day, bool traffic)
    {
        return new DayCount(day.Detections, traffic ? day.Traces!.Value : day.Sources);
    }
}
