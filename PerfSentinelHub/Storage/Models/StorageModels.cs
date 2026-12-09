using System.Diagnostics.CodeAnalysis;
using PerfSentinelHub.Access;
using PerfSentinelHub.Api;
using PerfSentinelHub.Collection;
using PerfSentinelHub.Links.Models;

namespace PerfSentinelHub.Storage;

public sealed record SourceSnapshot(
    string SourceId,
    string SourceName,
    string Environment,
    string ProducerVersion);

public sealed record StoredFinding(
    [property: SuppressMessage(
        "ReSharper",
        "NotAccessedPositionalProperty.Global",
        Justification = "Queried by storage contract tests; the HTTP writer preserves the original envelope.")]
    string Signature,
    string EnvelopeJson,
    long FirstSeenMs,
    long LastSeenMs,
    string MaxConfidence,
    string Status,
    List<FindingSourceObservation> Sources)
{
    /// <summary>
    ///     Chain back to the finding this one mutated from, attached after the
    ///     main query when a lineage link exists. Null for a finding with no
    ///     recorded predecessor.
    /// </summary>
    public LineageInfo? Lineage { get; set; }

    /// <summary>
    ///     The UTC days a windowed read counted detections over, and the finding's total
    ///     across its sources. Both null on a read without from or to.
    /// </summary>
    public VolumeWindow? Window { get; set; }

    public DetectionVolume? Volume { get; set; }
}

/// <summary>
///     A windowed read's detection volume, for a finding or one of its sources. Detections
///     is null when no day of the window is known, Complete null with it.
/// </summary>
public sealed record DetectionVolume(
    long? Detections,
    bool? Complete,
    long? AvoidableIoOps,
    IReadOnlyList<string> Gaps,
    double? SamplingRate);

/// <summary>Whole UTC epoch days, both ends included; empty when FromDay is after ToDay.</summary>
public sealed record VolumeWindow(int FromDay, int ToDay);

/// <summary>
///     What a done action is judged on: the days its signatures were detected or observed after the
///     reference day, the sealed ledger days of the reachable sources with their traffic and thresholds,
///     the detections per signature, source and sealed day, the traffic of the signatures' services and
///     <c>_other</c> on those ledger days, and each signature's service when the Hub still holds it.
/// </summary>
public sealed record ActionEvidence(
    IReadOnlyList<(string Signature, string SourceId, int Day)> Detected,
    IReadOnlyList<TrendLedgerDay> SealedReachable,
    IReadOnlyList<(string Signature, string SourceId, int Day, long Detections)> Counts,
    IReadOnlyList<TrendServiceDay> Services,
    IReadOnlyDictionary<string, string> ServiceOf);

/// <summary>
///     Flattened view of a finding's mutation chain: the earliest predecessor
///     birth (surviving the predecessors' retention purge, since it is copied
///     at link time) and how many hops the chain holds.
/// </summary>
public sealed record LineageInfo(long OriginalFirstSeenMs, int Predecessors);

public sealed record FindingSourceObservation(
    string SourceId,
    string SourceName,
    string Environment,
    // Both null for a source that only counted the finding and holds no copy of it.
    string? ProducerVersion,
    long? LastSeenMs,
    long? UnreachableSinceMs,
    // The active ack this source's daemon holds on the finding, as last mirrored.
    MirroredAck? Ack = null)
{
    public DetectionVolume? Volume { get; set; }
}

/// <summary>
///     One row of source_acks as a read serves it. `Origin` is `daemon` or
///     `toml`, and the two dates are the daemon's text, relayed as they came.
/// </summary>
public sealed record MirroredAck(string Origin, string By, string? Reason, string At, string? ExpiresAt);

/// <summary>
///     Last known collection state for one configured source. Every field is
///     nullable because a source that has never been polled, and a push-only
///     source before its first import, both have no row at all.
/// </summary>
public sealed record SourceState(
    long? LastAttemptMs,
    long? LastSuccessMs,
    long? UnreachableSinceMs,
    string? ProducerVersion,
    string? LastErrorCode);

/// <summary>
///     One daemon's capture of an incident as the Hub keeps it: the daemon's
///     document without its findings, the Hub's own clock for when the copy was
///     first and last refreshed, and the findings when the read asked for them.
///     The id, the service, the kind, the start and the window's end are columns
///     of the table, which the listing filters and orders by, and properties of
///     the document, which is relayed whole, so the row carries them once rather
///     than twice.
/// </summary>
public sealed record StoredIncident(
    string SourceId,
    long? EndedAtMs,
    long WindowFromMs,
    long? OldestFindingMs,
    int FindingCount,
    string IncidentJson,
    long FirstSeenMs,
    long LastSeenMs,
    // Null on the listing, which never reads the column.
    string? FindingsJson);

/// <summary>
///     One daemon's copy of a correlation episode as a read serves it. EndedAtMs is the
///     served end: the daemon's, or the last co-occurrence of an episode silent past its
///     gap plus 15 minutes, which is the only case EndedBy is set, to `stale`. SourceName
///     is the configured name, filled by the route, since storage holds ids only. The five
///     trailing test figures are null on a row an engine before 0.52.0 pushed, and the lifts
///     also when the daemon's expected count was 0.
/// </summary>
public sealed record StoredEpisode(
    string Id,
    string SourceId,
    string PairKey,
    EpisodeSide Source,
    EpisodeSide Target,
    long StartedAtMs,
    long LastSeenMs,
    long? EndedAtMs,
    string? EndedBy,
    long GapMs,
    double PeakConfidence,
    long PeakCoOccurrences,
    double LastConfidence,
    long LastCoOccurrences,
    double? MedianLagMs,
    string? SampleTraceId,
    string? SourceSampleTraceId,
    long FirstSeenMs,
    long LastSeenHubMs,
    double? PeakLift,
    double? LastLift,
    double? MinQValue,
    double? LastQValue,
    bool? LastApproximate)
{
    public string? SourceName { get; init; }
}

/// <summary>
///     The outcome of the last read of one source, as its ledger filed it:
///     incident_reads or ack_reads, which share a shape.
/// </summary>
public sealed record SourceRead(long LastReadMs, string State, string? LastErrorCode);

public static class IncidentReadStates
{
    public const string Ok = "ok";
    public const string Absent = "absent";
    public const string Unauthorized = "unauthorized";
    public const string Error = "error";
}

public static class AckReadStates
{
    public const string Ok = "ok";

    /// <summary>
    ///     The daemon's listing was full, so its tail is missing. The rows
    ///     read are mirrored, but the mirror cannot say a finding is not acked.
    /// </summary>
    public const string Truncated = "truncated";

    /// <summary>A daemon with no ack store, or too old to list its baseline.</summary>
    public const string Absent = "absent";

    public const string Unauthorized = "unauthorized";
    public const string Error = "error";
}

public static class AnalysisStatuses
{
    public const string Pending = "pending";
    public const string Running = "running";
    public const string Succeeded = "succeeded";
    public const string Failed = "failed";
    public const string Interrupted = "interrupted";
    public const string Expired = "expired";

    /// <summary>
    ///     Every status, so a reader can emit a series for each one. A gauge that
    ///     vanishes when it reaches zero reads as a scrape failure rather than as
    ///     "nothing is in that state".
    /// </summary>
    public static readonly string[] All =
        [Pending, Running, Succeeded, Failed, Interrupted, Expired];
}

/// <summary>Distinct signatures of one scope sharing a type, a severity and a status.</summary>
public sealed record FindingCount(string FindingType, string Severity, string Status, int Count);

/// <summary>
///     The closed vocabularies a finding's type and severity fold into before
///     they become Prometheus label values. Both columns are free text a daemon
///     sends, and a label fed from that is how /metrics dies of cardinality.
///     The types are the engine's own. The severities are listed most severe
///     first, and <see cref="Collection.FindingParser.SeverityRank" /> ranks a
///     severity by its place here, so the order is stored and must not change.
/// </summary>
public static class FindingLabels
{
    public const string Other = "other";

    public static readonly string[] Types =
    [
        "n_plus_one_sql", "n_plus_one_http", "n_plus_one_messaging", "redundant_sql", "redundant_http",
        "slow_sql", "slow_http", "slow_messaging", "excessive_fanout", "chatty_service", "pool_saturation",
        "serialized_calls"
    ];

    public static readonly string[] Severities = ["critical", "warning", "info"];

    public static string Fold(string[] allowed, string value)
    {
        return Array.IndexOf(allowed, value) >= 0 ? value : Other;
    }
}

/// <summary>
///     One analysis run. The source's name, environment and kind are copied at
///     submission because a run outlives the configuration entry it came from.
///     `RequestJson` and `ResultJson` stay opaque here: their shape is the
///     launcher's contract and varies with the source kind.
/// </summary>
public sealed record AnalysisRun(
    string Id,
    string Status,
    string SourceId,
    string SourceName,
    string Environment,
    string Kind,
    string RequestJson,
    string RequestedBy,
    long CreatedAtMs,
    long? StartedAtMs,
    long? FinishedAtMs,
    long? ExpiresAtMs,
    string? ProducerVersion,
    string? ErrorCode,
    string? ResultJson);

// What no project covers: services and pairs already cut and ordered, and every
// source's count of unmatched copies, which the page joins to the configured sources.
public sealed record UnmatchedCopies(
    IReadOnlyList<UnmatchedService> Services,
    IReadOnlyList<UnmatchedAttribute> Attributes,
    IReadOnlyDictionary<string, int> CountsBySource);

/// <summary>
///     A terminal token's row: never the token, only its SHA-256. Subject owns it, Identity is
///     shown; ProviderGroups and RequiredGroup are the approving session's, frozen at approval.
/// </summary>
public sealed record TerminalToken(
    string Id,
    byte[] TokenHash,
    string Subject,
    string Identity,
    IReadOnlyList<string> ProviderGroups,
    string? RequiredGroup,
    string? ClientAddress,
    long CreatedAtMs,
    long ExpiresAtMs,
    long? LastUsedAtMs);

public enum DisclosureFile
{
    Report,
    Attestation,
    Bundle,
    Pdf
}

/// <summary>The three files a scheduled job publishes, each exactly as received.</summary>
public sealed record DisclosureFiles(byte[] Report, byte[]? Attestation, byte[]? Bundle);

public sealed record DisclosureRecord(
    string Id,
    string ReportUuid,
    string Organisation,
    string PeriodType,
    string PeriodFrom,
    string PeriodTo,
    string Intent,
    string Confidentiality,
    string ContentHash,
    string? IntegrityLevel,
    string? FiguresJson,
    DisclosureFiles Files,
    byte[]? Pdf,
    string? RenderReason,
    string? EngineVersion,
    bool? HashChecked,
    bool? BindingChecked,
    long PublishedAtMs);

/// <summary>A disclosure without its files: what every listing and every check reads.</summary>
public sealed record DisclosureSummary(
    string Id,
    string ReportUuid,
    string Organisation,
    string PeriodType,
    string PeriodFrom,
    string PeriodTo,
    string Intent,
    string Confidentiality,
    string ContentHash,
    string? IntegrityLevel,
    string? FiguresJson,
    bool HasAttestation,
    bool HasBundle,
    bool HasPdf,
    string? RenderReason,
    string? EngineVersion,
    bool? HashChecked,
    bool? BindingChecked,
    long PublishedAtMs,
    long? SignatureAddedAtMs,
    long? WithdrawnAtMs,
    string? WithdrawnReason,
    string? WithdrawnBy)
{
    public bool Withdrawn => WithdrawnAtMs is not null;
}

public sealed record ShareLinkRecord(
    string Id,
    string DisclosureId,
    byte[] TokenHash,
    string CreatedBy,
    long CreatedAtMs,
    long ExpiresAtMs);

public sealed record ShareLinkSummary(
    string Id,
    string CreatedBy,
    long CreatedAtMs,
    long ExpiresAtMs,
    long? RevokedAtMs,
    string? RevokedBy,
    long Downloads,
    long? LastUsedAtMs,
    string? LastClient);

/// <summary>Downloads counted in memory since the last flush, with the last one's time and client.</summary>
public sealed record ShareDownloads(long Count, long LastUsedAtMs, string? LastClient);

public sealed record DeliveryRecord(
    string Id,
    string DisclosureId,
    string Webhook,
    string Event,
    string State,
    int Attempts,
    long? LastAttemptMs,
    long? NextAttemptMs,
    int? LastStatus);

public static class DeliveryStates
{
    public const string Pending = "pending";
    public const string Delivered = "delivered";
    public const string Failed = "failed";
}

public static class RecapChannels
{
    public const string Webhook = "webhook";
    public const string Email = "email";
}

public sealed record RecapReportSummary(
    string Id,
    string? Subscription,
    string PeriodKind,
    string PeriodFrom,
    string PeriodTo,
    IReadOnlyList<string> Views,
    bool Complete,
    bool NothingMoved,
    string? CreatedBy,
    long GeneratedAtMs,
    // The language its pages render in: en for a report frozen before the column existed.
    string Language = "en");

/// <summary>A report with the snapshot exactly as it was generated, the one thing a listing never reads.</summary>
// CreatorSubject is the immutable account id of an on-demand report's creator, the only key
// ownership is decided on; Summary.CreatedBy is the name shown.
public sealed record RecapReportRecord(RecapReportSummary Summary, string SnapshotJson, string? CreatorSubject = null);

public sealed record RecapDeliveryRecord(
    string Id,
    string ReportId,
    string Channel,
    string Target,
    string State,
    int Attempts,
    long? LastAttemptMs,
    long? NextAttemptMs,
    int? LastStatus);

/// <summary>An ack's target at one source: the held copy, if any, and whether the mirror lists an ack of it.</summary>
public sealed record AckTarget(bool Held, string? Service, bool Mirrored, IReadOnlyList<AccessAttribute> Rows);

/// <summary>A mirrored daemon ack as the listing reads it, with its held copy at that source, if any.</summary>
public sealed record ListedAck(
    string Signature,
    string By,
    string? Reason,
    string At,
    string? ExpiresAt,
    string? Kind,
    bool Held,
    string? Service,
    IReadOnlyList<AccessAttribute> Rows);

/// <summary>
///     One page of a daemon's detection ledger, as the poll reads it and the push sends it. Split when
///     the daemon answered "split": "grouping", each count row then holding one grouping of a signature.
/// </summary>
public sealed record DetectionLedgerPage(
    string LedgerId,
    long StartedMs,
    int CurrentDay,
    int OldestDay,
    int? SealedThrough,
    IReadOnlyList<DetectionCountRow> Counts,
    IReadOnlyList<DetectionDayRow> Days,
    string? NextAfter,
    bool Split = false,
    string? NextAfterGrouping = null);

/// <summary>
///     How the next poll pass reads a ledger: split by grouping, or per signature for a ledger stored so, and,
///     for a walk an earlier pass left at the page cap, the row to go on after and its first page's sealed_through.
/// </summary>
public sealed record DetectionWalk(bool Split, string? After, string? AfterGrouping, int? SealedThrough);

/// <summary>
///     How a ledger page merged: not at all while the write lock stayed taken. Foreign when the page came in
///     the other form than its ledger is stored in, split by grouping or not: its day rows merged unsealed
///     and its count rows, SkippedCounts, were left out for the poll to read in the ledger's form.
///     LedgerSplit is that form after the page, null while no page has set it.
/// </summary>
public readonly record struct DetectionMergeResult(
    bool Merged,
    int SkippedCounts,
    bool Foreign = false,
    bool? LedgerSplit = null);

/// <summary>
///     How many times one signature was detected on one UTC epoch day, null I/O when green was off.
///     BelowThresholdPasses counts the passes under the threshold of a watched signature (C1), null
///     on an engine that does not send it; such a row may carry zero detections. Grouping is empty on an
///     unsplit page, and on a split one for findings without a grouping, where the passes land too.
/// </summary>
public sealed record DetectionCountRow(
    int Day,
    string Signature,
    long Detections,
    long? ExtraIoOps,
    long? BelowThresholdPasses = null,
    string Grouping = "");

/// <summary>
///     What one UTC epoch day of a ledger covers: sealed or open, and every reason its counts fall short.
///     The four after the sampling rate are the day's carbon inputs, null on an engine that does not
///     send them, and Thresholds the detection thresholds the daemon applied (C1). The last four are
///     the carbon upper bound, the sorted distinct energy-model labels, the traces scored and the traces
///     each service appears in (engine 0.51.0), null on an older engine or when the day has none.
/// </summary>
public sealed record DetectionDayRow(
    int Day,
    bool Sealed,
    bool Gap,
    long OverflowDetections,
    long? OverflowExtraIoOps,
    long ShedTraces,
    long IngestRejected,
    double SamplingRate,
    double? AvoidableGco2 = null,
    long? AvoidableIoOps = null,
    double? AvoidableGco2Low = null,
    long? TotalIoOps = null,
    DetectionThresholds? Thresholds = null,
    double? AvoidableGco2High = null,
    IReadOnlyList<string>? EnergyModels = null,
    long? TracesAnalyzed = null,
    IReadOnlyDictionary<string, long>? TracesByService = null);

/// <summary>The thresholds the daemon applied that day (C1), each null when the engine did not send it.</summary>
public sealed record DetectionThresholds(
    long? SlowQueryThresholdMs,
    long? SlowHttpThresholdMs,
    long? MaxFanout,
    long? ChattyThreshold,
    long? PoolSaturationThreshold,
    long? SerializedMinCalls,
    long? NPlusOneThreshold = null,
    long? NPlusOneWindowMs = null);

/// <summary>One source's day of the scope's activity, as a share card's curve sums it.</summary>
public sealed record DayTotals(
    string SourceId,
    int Day,
    long? AvoidableIoOps,
    long? TotalIoOps,
    double? AvoidableGco2Low,
    double? AvoidableGco2High);

/// <summary>
///     A sealed day a fixed signature was not detected at one source while the daemon still saw it pass below its
///     threshold (C1).
/// </summary>
public sealed record SignalDay(string Signature, string SourceId, int Day, DetectionThresholds Thresholds);

/// <summary>
///     One day a ledger covers: the traces it analyzed and the thresholds it applied, each null when unknown, and
///     the detections it sent to the overflow once its signature table was full.
/// </summary>
public sealed record TrendLedgerDay(
    string SourceId, string LedgerId, int Day, long? TracesAnalyzed, DetectionThresholds Thresholds,
    long OverflowDetections = 0);

/// <summary>The traces a service appeared in on one ledger day, <c>_other</c> being the engine's overflow bucket.</summary>
public sealed record TrendServiceDay(string SourceId, string LedgerId, int Day, string Service, long Traces);

/// <summary>A signature's detections on one ledger day, every grouping summed.</summary>
public sealed record TrendCount(string Signature, string SourceId, string LedgerId, int Day, long Detections);

/// <summary>What a trend reads: the days the ledgers cover, the traffic per service, and the counts on those days.</summary>
public sealed record TrendDays(
    IReadOnlyList<TrendLedgerDay> Days, IReadOnlyList<TrendServiceDay> Services, IReadOnlyList<TrendCount> Counts);

/// <summary>A done action with the finding as it stood when it moved to done, as a share card reads it.</summary>
public sealed record DoneAction(string Signature, long DoneAtMs, string FrozenFindingJson);

public static class ActionStatuses
{
    public const string Todo = "todo";
    public const string InProgress = "in_progress";
    public const string Done = "done";
    public static readonly string[] All = [Todo, InProgress, Done];
}

/// <summary>What a team declared about one finding, with every change it went through, oldest first.</summary>
public sealed record StoredAction(
    string Signature,
    string Status,
    string? Owner,
    string? OwnerDisplay,
    string CreatedBy,
    long CreatedAtMs,
    long UpdatedAtMs,
    long? DoneAtMs,
    IReadOnlyList<StoredActionEvent> Events);

public sealed record StoredActionEvent(
    string? FromStatus,
    string ToStatus,
    string? Owner,
    string? OwnerDisplay,
    string By,
    long AtMs);

/// <summary>
///     One action's Jira ticket: <c>pending</c> from the reservation until Jira answers (empty key and
///     project), then <c>linked</c>, or <c>broken</c> once the ticket cannot be read. Category is Jira's
///     status category key.
/// </summary>
public sealed record JiraLinkRow(
    string Signature,
    string IssueKey,
    string ProjectKey,
    string State,
    string? Category,
    string? AssigneeDisplay,
    long? DoneAtMs,
    long? ReadAtMs);

/// <summary>The status a read of a ticket moves its action to, entering done at <c>DoneAtMs</c>.</summary>
public sealed record JiraStatusMove(string IssueKey, string Status, long DoneAtMs);

/// <summary>The states of <see cref="JiraLinkRow.State" /> the code reads; <c>broken</c> is only ever written in SQL.</summary>
public static class JiraLinkStates
{
    public const string Pending = "pending";
    public const string Linked = "linked";
}

public enum ActionWriteOutcome
{
    Written,
    Exists,
    Missing,
    Busy,

    /// <summary>A guarded update of an action whose Jira ticket is being created.</summary>
    JiraPending,

    /// <summary>A guarded update of an action that follows its Jira ticket.</summary>
    JiraLinked
}

/// <summary>One share card signing key's public half and dates; its private file lives beside the database.</summary>
public sealed record StoredCardKey(
    string Fingerprint,
    string PublicKey,
    long CreatedAtMs,
    long? RetiredAtMs,
    string? RevokedOn);

public sealed record IncidentKey(string Id, string SourceId);

/// <summary>
///     The frozen rows of one signature, summed: empty signatures are dropped before this.
///     <c>KnownSeenCount</c> sums the rows whose history has a usual share, the part its share is compared on.
///     <c>SeenCount</c> and <c>KnownSeenCount</c> are null and 0 when a row has no usable <c>seen_count</c>:
///     the signature then weighs in no total and its intensity reads unknown.
/// </summary>
public sealed record FrozenSignature(
    string Signature, string FindingType, long? SeenCount, long FirstSeenMs, long KnownSeenCount);

public sealed record LinkContext(
    string Service,
    string Kind,
    long AtMs,
    long WindowFromMs,
    long WindowToMs,
    double? Saturation,
    IReadOnlyList<FrozenSignature> Signatures,
    IReadOnlyDictionary<string, Baseline> Baselines,
    IReadOnlyDictionary<string, Recurrence> Recurrences,
    IReadOnlySet<string> SeenInBaselineDays,
    // The findings the context was read from, so the write can tell an upsert replaced them since.
    string FindingsJson);

public sealed record StoredLink(string Signature, LinkLevel Level, IReadOnlyList<LinkReason> Reasons, int RulesVersion);

/// <summary>One incident copy of a recap read, with one of its links when it has any (Signature null otherwise).</summary>
public sealed record RecapIncidentRow(
    string Id, string SourceId, string Kind, string Service, long AtMs, string? Signature, int LevelRank);
