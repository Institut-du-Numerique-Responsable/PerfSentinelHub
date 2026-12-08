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
    ///     below 1. It stays awaiting until then, while either side has no sealed day, or when the
    ///     threshold of one of <paramref name="findingTypes" /> differs between the compared days.
    /// </summary>
    public static string Judge(
        int referenceDay, int doneDay, IReadOnlyCollection<int> detectionDays, IReadOnlyList<ConfirmationDay> sealedDays,
        IReadOnlyCollection<string>? findingTypes = null)
    {
        var detected = detectionDays.Where(day => day > referenceDay).Order().Select(day => (int?)day).FirstOrDefault();
        if (detected is { } first)
            return sealedDays.Any(day => day.Day > referenceDay && day.Day < first) ? "came_back" : "contradicted";

        List<ConfirmationDay> pre = [.. sealedDays.Where(day => day.Day >= doneDay - PreDays && day.Day < doneDay)];
        List<ConfirmationDay> post = [.. sealedDays.Where(day => day.Day > referenceDay)];
        if (pre.Count == 0 || post.Count == 0) return "awaiting";
        // A raised threshold silences detections as surely as a fix does.
        var settings = pre.Concat(post).SelectMany(day => day.Thresholds ?? []).ToList();
        if ((findingTypes ?? []).Any(type => RecapTrends.ThresholdsMoved(type, settings))) return "awaiting";
        return Drops(pre, post) ? "confirmed" : "awaiting";
    }

    // The trends' exposure order: the traffic of the finding's service, else the total traffic, when
    // every compared day counts it, the sealed sources otherwise. A side that saw no traffic at all
    // proves no drop, an idle or retired service included.
    private static bool Drops(List<ConfirmationDay> pre, List<ConfirmationDay> post)
    {
        var exposure = Exposure([.. pre, .. post]);
        if (pre.Sum(exposure) == 0 || post.Sum(exposure) == 0)
            return false;
        List<DayCount> before = [.. pre.Select(day => new DayCount(day.Detections, exposure(day)))];
        List<DayCount> after = [.. post.Select(day => new DayCount(0, exposure(day)))];
        var result = RateRatio.Compare(
            before.Sum(day => day.Count), before.Sum(day => day.Exposure), 0, after.Sum(day => day.Exposure),
            dispersion: RateRatio.Dispersion(before, after));
        return result.CiHigh < 1;
    }

    // Unlike a trend's Normalized and Holds, a traffic that is zero on one side is kept, so that side proves
    // nothing, and a day with no traffic is not refused for holding a detection.
    private static Func<ConfirmationDay, double> Exposure(List<ConfirmationDay> days)
    {
        if (days.All(day => day.ServiceTraces is not null)) return day => day.ServiceTraces!.Value;
        if (days.All(day => day.Traces is not null)) return day => day.Traces!.Value;
        return day => day.Sources;
    }
}
