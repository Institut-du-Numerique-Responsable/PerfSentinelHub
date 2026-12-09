namespace PerfSentinelHub.Collection;

/// <summary>
///     One side of a correlated pair, the correlator's own endpoint. The two grouping fields
///     are omitted on the wire when the finding had no grouping, and read as null.
/// </summary>
public sealed record EpisodeSide(
    string FindingType,
    string Service,
    string Template,
    string? GroupingKey,
    string? GroupingValue);

/// <summary>
///     One period during which a pair of findings kept following each other, as its
///     daemon cut it. The daemon is the author: the Hub merges copies and re-derives nothing.
///     The five trailing test figures are null from a daemon older than 0.52.0, and the
///     <c>Last*</c> ones also when the episode's last row had no test output. The lifts are
///     also null when the daemon's expected count was 0, next to a known q-value and an
///     approximate test.
/// </summary>
public sealed record ParsedEpisode(
    string Id,
    string PairKey,
    EpisodeSide Source,
    EpisodeSide Target,
    long StartedAtMs,
    long LastSeenMs,
    long? EndedAtMs,
    long GapMs,
    double PeakConfidence,
    long PeakCoOccurrences,
    double LastConfidence,
    long LastCoOccurrences,
    double? MedianLagMs,
    string? SampleTraceId,
    string? SourceSampleTraceId,
    double? PeakLift,
    double? LastLift,
    double? MinQValue,
    double? LastQValue,
    bool? LastApproximate);

public sealed record ParsedEpisodeImport(
    string ProducerVersion,
    IReadOnlyList<ParsedEpisode> Episodes,
    int RejectedCount);
