using PerfSentinelHub.Cards;
using PerfSentinelHub.Storage;

namespace PerfSentinelHub.Recaps;

/// <summary>The trend days of one recap, indexed once by source, by service and by signature.</summary>
public sealed class TrendIndex
{
    private readonly Dictionary<(string Signature, string Source, string Ledger, int Day), long> counts = [];
    private readonly Dictionary<string, List<TrendLedgerDay>> daysBySource = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Source, string Ledger, int Day, string Service), long> services = [];

    private TrendIndex()
    {
    }

    // A day that overflowed is left out with its traffic and counts: a signature first seen after the table
    // filled reads 0 that day against full traffic, and nothing says which one it was.
    public static TrendIndex Of(TrendDays days)
    {
        var index = new TrendIndex();
        var overflowed = days.Days.Where(day => day.OverflowDetections > 0)
            .Select(day => (day.SourceId, day.LedgerId, day.Day)).ToHashSet();
        foreach (var day in days.Days.Where(day => day.OverflowDetections == 0))
        {
            if (!index.daysBySource.TryGetValue(day.SourceId, out var list))
                index.daysBySource[day.SourceId] = list = [];
            list.Add(day);
        }

        foreach (var row in days.Services.Where(row => !overflowed.Contains((row.SourceId, row.LedgerId, row.Day))))
        {
            var key = (row.SourceId, row.LedgerId, row.Day, row.Service);
            index.services[key] = index.services.GetValueOrDefault(key) + row.Traces;
        }

        foreach (var row in days.Counts.Where(row => !overflowed.Contains((row.SourceId, row.LedgerId, row.Day))))
        {
            var key = (row.Signature, row.SourceId, row.LedgerId, row.Day);
            index.counts[key] = index.counts.GetValueOrDefault(key) + row.Detections;
        }

        return index;
    }

    internal List<TrendLedgerDay> DaysOf(IEnumerable<string> sources, VolumeWindow window)
    {
        return
        [
            .. sources.SelectMany(source => daysBySource.GetValueOrDefault(source) ?? [])
                .Where(day => day.Day >= window.FromDay && day.Day <= window.ToDay)
        ];
    }

    internal long CountOf(string signature, TrendLedgerDay day)
    {
        return counts.GetValueOrDefault((signature, day.SourceId, day.LedgerId, day.Day));
    }

    // Unknown without a traffic figure, or when the service may sit in the overflow bucket that day.
    internal long? ServiceTraffic(TrendLedgerDay day, string service)
    {
        if (day.TracesAnalyzed is null) return null;
        if (services.TryGetValue((day.SourceId, day.LedgerId, day.Day, service), out var traces)) return traces;
        return services.ContainsKey((day.SourceId, day.LedgerId, day.Day, RecapTrends.OtherServices)) ? null : 0;
    }
}

/// <summary>
///     A finding's trend: its detections over its sources, as a rate over the traces its service
///     appeared in, else over all traces, else over the sources covered on closed days, compared
///     between the two periods by RateRatio.
/// </summary>
public static class RecapTrends
{
    public const string OtherServices = "_other";

    public static RecapTrend Of(
        RecapFinding current, RecapFinding? previous, bool seenOnClosedDays, TrendWindows windows, TrendIndex index)
    {
        if (previous is null) return new RecapTrend("new");

        var sources = current.SourceIds.Union(previous.SourceIds, StringComparer.Ordinal).ToList();
        var basis = Normalized(current, sources, windows, index) ?? Covered(sources, seenOnClosedDays, windows, index);
        if (basis is null) return new RecapTrend("unknown");
        return ThresholdsMoved(current.FindingType, basis.Previous.Concat(basis.Current).Select(day => day.Thresholds))
            ? new RecapTrend("not_comparable")
            : Test(basis, current.Signature, index);
    }

    // The service's traffic, else the total, on every ledger day of both windows.
    private static Basis? Normalized(
        RecapFinding finding, List<string> sources, TrendWindows windows, TrendIndex index)
    {
        var previous = index.DaysOf(sources, windows.Previous);
        var current = index.DaysOf(sources, windows.Current);
        Func<TrendLedgerDay, long?> service = day => index.ServiceTraffic(day, finding.Service);
        Func<TrendLedgerDay, long?> total = day => day.TracesAnalyzed;
        if (Holds(previous, current, service, finding.Signature, index))
            return new Basis("service", previous, current, days => days.Sum(day => (double)service(day)!.Value));
        if (Holds(previous, current, total, finding.Signature, index))
            return new Basis("total", previous, current, days => days.Sum(day => (double)total(day)!.Value));
        return null;
    }

    // An exposure holds when known on every day, positive on each side, and never zero under a detection.
    private static bool Holds(
        List<TrendLedgerDay> previous, List<TrendLedgerDay> current, Func<TrendLedgerDay, long?> traffic,
        string signature, TrendIndex index)
    {
        return Positive(previous) && Positive(current) && previous.Concat(current).All(day =>
            traffic(day) is { } traces && (traces > 0 || index.CountOf(signature, day) == 0));

        bool Positive(List<TrendLedgerDay> days)
        {
            return days.Count > 0 && days.Sum(day => (double)(traffic(day) ?? 0)) > 0;
        }
    }

    // Without traffic, the sources covered each closed day, for a finding the closed days saw.
    private static Basis? Covered(
        List<string> sources, bool seenOnClosedDays, TrendWindows windows, TrendIndex index)
    {
        if (!seenOnClosedDays || windows.ClosedPrevious is not { } closedPrevious ||
            windows.ClosedCurrent is not { } closedCurrent)
            return null;
        var previous = index.DaysOf(sources, closedPrevious);
        var current = index.DaysOf(sources, closedCurrent);
        return previous.Count > 0 && current.Count > 0
            ? new Basis("days", previous, current,
                days => days.Select(day => day.SourceId).Distinct(StringComparer.Ordinal).Count())
            : null;
    }

    // Detections counted under two settings of the finding's own detector are not one series. A day that
    // did not say its setting moves nothing. Action confirmation applies the same rule.
    internal static bool ThresholdsMoved(string findingType, IEnumerable<DetectionThresholds> days)
    {
        Func<DetectionThresholds, long?>[] fields = findingType.StartsWith("n_plus_one_", StringComparison.Ordinal)
            ? [thresholds => thresholds.NPlusOneThreshold, thresholds => thresholds.NPlusOneWindowMs]
            : [thresholds => CardTypes.ThresholdOf(thresholds, findingType)];
        var settings = days.ToList();
        return fields.Any(field => settings.Select(field).OfType<long>().Distinct().Skip(1).Any());
    }

    private static RecapTrend Test(Basis basis, string signature, TrendIndex index)
    {
        var previous = Series(basis.Previous, basis, signature, index);
        var current = Series(basis.Current, basis, signature, index);
        var (kPrev, tPrev) = Totals(previous);
        var (kCur, tCur) = Totals(current);
        if (kPrev + kCur == 0) return new RecapTrend("unknown");

        var result = RateRatio.Compare(
            kPrev, tPrev, kCur, tCur, dispersion: RateRatio.Dispersion(previous, current));
        return new RecapTrend(
            Decision(result), result.Ratio - 1, result.Ratio, result.CiLow, result.CiHigh, result.PValue,
            basis.Exposure != "days", basis.Exposure);
    }

    // Up or down only when the whole interval sits on one side of 1.
    private static string Decision(RateRatioResult result)
    {
        if (!result.EnoughData) return "not_enough_data";
        if (result.CiLow > 1) return "up";
        return result.CiHigh < 1 ? "down" : "flat";
    }

    // One point per calendar day: every ledger of the scope that day, summed.
    private static List<DayCount> Series(
        List<TrendLedgerDay> days, Basis basis, string signature, TrendIndex index)
    {
        return
        [
            .. days.GroupBy(day => day.Day).OrderBy(group => group.Key).Select(group =>
                new DayCount(group.Sum(day => index.CountOf(signature, day)), basis.ExposureOf(group)))
        ];
    }

    private static (long Count, double Exposure) Totals(List<DayCount> days)
    {
        return (days.Sum(day => day.Count), days.Sum(day => day.Exposure));
    }

    private sealed record Basis(
        string Exposure,
        List<TrendLedgerDay> Previous,
        List<TrendLedgerDay> Current,
        Func<IEnumerable<TrendLedgerDay>, double> ExposureOf);
}
