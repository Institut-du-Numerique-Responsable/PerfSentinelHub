using PerfSentinelHub.Storage;

namespace PerfSentinelHub.Recaps;

// One day of a period: how many detections it recorded and the exposure (traces analyzed, or any
// denominator) they were counted against.
public readonly record struct DayCount(long Count, double Exposure);

// One sealed day an action is judged on, summed over its sources: the detections of the action's
// signatures, the traces analyzed (null when one sealed ledger did not say) and the sealed sources.
public sealed record ConfirmationDay(int Day, long Detections, long? Traces, int Sources);

/// <summary>
///     A finding's move between two periods. Trend is new, up, down, flat, not_enough_data,
///     not_comparable or unknown; the figures are set for up, down, flat and not_enough_data only.
///     Change is RateRatio - 1. Exposure is service, total or days, and Normalized is true for the
///     first two, which divide by traffic.
/// </summary>
public sealed record RecapTrend(
    string Trend, double? Change = null, double? RateRatio = null, double? CiLow = null, double? CiHigh = null,
    double? PValue = null, bool? Normalized = null, string? Exposure = null);

/// <summary>
///     The days a trend compares: Current and Previous for a rate over traffic, ClosedCurrent and
///     ClosedPrevious (null when there is no closed day) for a rate over covered days.
/// </summary>
public sealed record TrendWindows(
    VolumeWindow Current, VolumeWindow Previous, VolumeWindow? ClosedCurrent, VolumeWindow? ClosedPrevious);
