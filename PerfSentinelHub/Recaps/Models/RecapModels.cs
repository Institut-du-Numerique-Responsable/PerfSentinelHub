using System.Text.Json.Serialization;
using PerfSentinelHub.Jira;

namespace PerfSentinelHub.Recaps;

// The recap snapshot GET /api/recap serves, snake_case through HubJsonContext. In the pilotage
// view the technical keys (signature, template, suggestion, suggested_fix, code_location,
// confidence, events) are absent, not null, and so is endpoint, kept only on a priority or a move
// with no label. RecapViews.Frozen, the view a frozen report and its webhook carry, drops it there
// too. label is always there, null while nobody has named the endpoint, and so is service_label for
// the service, which no view drops: a receiver can still group by the technical service.

public sealed record RecapSnapshot(
    int SchemaVersion,
    string View,
    long GeneratedAtMs,
    RecapPeriodInfo Period,
    RecapPeriodInfo Previous,
    RecapFilters Filters,
    bool ComparisonExact,
    RecapTiles Tiles,
    IReadOnlyList<RecapPriority> Priorities,
    int MorePriorities,
    RecapMovements Movements,
    bool NothingMoved,
    IReadOnlyList<string> SourcesWithoutVolume,
    bool Truncated,
    // The sources that recorded nothing until after the period, left out of it; null on a report
    // frozen before the field existed.
    IReadOnlyList<string>? LateSources = null,
    // The period's incidents and the signatures that keep recurring in them; null on a report
    // frozen before the field existed.
    RecapIncidents? Incidents = null,
    // "rate" when the trends are the rate-ratio test, absent from a report frozen before it, whose help
    // and hint then read as they did.
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? TrendRule = null)
{
    public const string RateTrendRule = "rate";
}

/// <summary>
///     Incidents of the period, once per id across sources, against the previous period cut to the same
///     length. Suspects are the signatures linked strongly or moderately to them, the most often first.
/// </summary>
public sealed record RecapIncidents(
    int Count,
    int PreviousCount,
    IReadOnlyDictionary<string, int> ByKind,
    IReadOnlyList<RecapSuspect> Suspects,
    int MoreSuspects);

public sealed record RecapSuspect(
    int Rank,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? Signature,
    string FindingType,
    string Service,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? Endpoint,
    int Strong,
    int Medium,
    IReadOnlyDictionary<string, int> StrongByKind,
    string LatestIncidentId,
    string LatestSourceId);

public sealed record RecapPeriodInfo(
    string Kind,
    string From,
    string To,
    bool InProgress,
    IReadOnlyList<string> Incomplete,
    IReadOnlyList<string> Notes,
    double? SamplingRate,
    int? TruncatedToDays);

// service_label is the business name of the service filter, so a Management scope line reads by it.
// Service and Grouping hold the value when exactly one is chosen, Services and Groupings the list
// when several are. The lists are absent from the JSON otherwise, so a recap of one value, and a
// report stored before the lists, read and write as they always did.
public sealed record RecapFilters(
    string? Environment,
    string? SourceId,
    string? Service,
    string? Grouping,
    string? ServiceLabel = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<string>? Services = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<string>? Groupings = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<string>? ExcludedServices = null)
{
    /// <summary>The filters of a request that chose these lists: a lone value goes to the string, else the list.</summary>
    public static RecapFilters Of(
        string? environment,
        string? sourceId,
        IReadOnlyList<string>? services,
        IReadOnlyList<string>? groupings)
    {
        return new RecapFilters(
            environment, sourceId, LoneOf(services), LoneOf(groupings), null, ManyOf(services), ManyOf(groupings));
    }

    private static string? LoneOf(IReadOnlyList<string>? values)
    {
        return values is [var one] ? one : null;
    }

    private static IReadOnlyList<string>? ManyOf(IReadOnlyList<string>? values)
    {
        return values is { Count: > 1 } ? values : null;
    }
}

public sealed record RecapTiles(
    long? AvoidableIoOps,
    long? PreviousAvoidableIoOps,
    double? Co2Grams,
    double? PreviousCo2Grams,
    int Co2SourcesWithoutCoefficient,
    string? Co2MissingReason,
    int ActiveFindings,
    int PreviousActiveFindings,
    int AckedFindings,
    RecapActionCounts Actions,
    int Co2DaysWithoutCoefficient = 0,
    double? Co2LowGrams = null,
    double? Co2HighGrams = null,
    double? PreviousCo2LowGrams = null,
    double? PreviousCo2HighGrams = null,
    string? Co2Basis = null,
    string? Co2Trend = null,
    double? Co2Change = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    long? ClosedAvoidableIoOps = null);

public sealed record RecapActionCounts(
    int Todo,
    int InProgress,
    int Done,
    int Confirmed,
    int Contradicted,
    int CameBack);

/// <summary>
///     The rate test behind a row's trend, shared by priorities and movements. Written after the row's own
///     fields, as each record declared them before, and left out when null.
/// </summary>
public abstract record RecapTrendStats(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull), JsonPropertyOrder(1)]
    double? RateRatio,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull), JsonPropertyOrder(2)]
    double? CiLow,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull), JsonPropertyOrder(3)]
    double? CiHigh,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull), JsonPropertyOrder(4)]
    double? PValue,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull), JsonPropertyOrder(5)]
    bool? Normalized,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull), JsonPropertyOrder(6)]
    string? Exposure);

public sealed record RecapPriority(
    int Rank,
    string FindingType,
    string Severity,
    string Service,
    string Plain,
    long? Detections,
    long? AvoidableIoOps,
    double? Co2Grams,
    bool Co2Partial,
    bool VolumeKnown,
    string Trend,
    double? Change,
    string? Label,
    string? ServiceLabel,
    RecapAction? Action,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? Signature,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? Endpoint,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? Template,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? Suggestion,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    RecapFix? SuggestedFix,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    RecapCodeLocation? CodeLocation,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? Confidence,
    double? RateRatio = null,
    double? CiLow = null,
    double? CiHigh = null,
    double? PValue = null,
    bool? Normalized = null,
    string? Exposure = null)
    : RecapTrendStats(RateRatio, CiLow, CiHigh, PValue, Normalized, Exposure);

public sealed record RecapFix(string Recommendation, string? Framework, string? ReferenceUrl);

public sealed record RecapCodeLocation(string? Function, string? Filepath, int? Lineno, string? Namespace);

public sealed record RecapAction(
    string Status,
    string? Owner,
    string? OwnerDisplay,
    long UpdatedAtMs,
    long? DoneAtMs,
    string? Confirmation,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<RecapActionEvent>? Events,
    // The ticket the action follows, with Hub:Jira only.
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    JiraLinkView? Jira = null,
    // True on the row of a finding that follows another's action, its twin's or its predecessor's: the row
    // shows that action and offers no control of it.
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    bool? Member = null,
    // What a member row follows, with Hub:Jira and in the tech views only: the type of the action it shows
    // and why it is a member. Never the signature of that action, which the caller may not read.
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    RecapMemberOf? MemberOf = null,
    // True when Confirmation comes from the rate test against the week before the action. Absent from a
    // report frozen before it, whose confirmed meant one clean sealed day.
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    bool? RateTested = null);

/// <summary>The type of the finding whose action a member follows, and why: <c>twin</c> or <c>lineage</c>.</summary>
public sealed record RecapMemberOf(string FindingType, string Reason);

public sealed record RecapActionEvent(
    string? From,
    string To,
    string? Owner,
    string? OwnerDisplay,
    string By,
    long AtMs);

public sealed record RecapMovements(
    IReadOnlyList<RecapMove> New,
    IReadOnlyList<RecapMove> Gone,
    int GoneWithConfirmedAction,
    IReadOnlyList<RecapMove> Up,
    IReadOnlyList<RecapMove> Down,
    IReadOnlyList<RecapMove> CameBack,
    IReadOnlyList<RecapMove> DoneStillDetected,
    // Each list's whole length once a list was cut: by GET /api/recap for the screen, or by the Hub, which
    // keeps the RecapService.MaxFindings first of each. Absent when every list is whole.
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    RecapMoveCounts? Counts = null);

public sealed record RecapMoveCounts(int New, int Gone, int Up, int Down, int CameBack, int DoneStillDetected);

public sealed record RecapMove(
    string FindingType,
    string Service,
    string Plain,
    string Trend,
    double? Change,
    string? Label,
    string? ServiceLabel,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? Signature,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? Endpoint,
    double? RateRatio = null,
    double? CiLow = null,
    double? CiHigh = null,
    double? PValue = null,
    bool? Normalized = null,
    string? Exposure = null)
    : RecapTrendStats(RateRatio, CiLow, CiHigh, PValue, Normalized, Exposure);
