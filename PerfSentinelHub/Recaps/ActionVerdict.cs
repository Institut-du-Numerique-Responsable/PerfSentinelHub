using PerfSentinelHub.Storage;

namespace PerfSentinelHub.Recaps;

/// <summary>
///     What a done action is judged over: its signature and its members', the day it was done and the
///     day it counts from.
/// </summary>
public sealed record ActionBasis(IReadOnlySet<string> Signatures, int DoneDay, int ReferenceDay);

/// <summary>A verdict with the facts a Jira comment on it gives.</summary>
public sealed record ActionJudgement(
    string Verdict,
    IReadOnlyList<string> Signatures,
    int ReferenceDay,
    int? LastDetectedDay,
    int DetectedDays);

/// <summary>
///     The verdict of a done action over every signature it covers, shared by the recap, the cards and
///     the Jira sync. Linked actions count from the done day plus the grace.
/// </summary>
public static class ActionVerdict
{
    /// <summary>The first day the evidence of these bases is read from: the week before the earliest done day.</summary>
    public static int FromDay(IEnumerable<ActionBasis> bases)
    {
        return bases.Min(basis => basis.DoneDay) - ActionConfirmation.PreDays;
    }

    /// <summary>The basis of each done action, by its signature, in two reads whatever their number.</summary>
    public static async Task<Dictionary<string, ActionBasis>> BasesAsync(
        HubDatabase database,
        IReadOnlyCollection<(string Signature, long DoneAtMs)> done,
        int graceDays,
        CancellationToken cancellationToken)
    {
        List<string> signatures = [.. done.Select(action => action.Signature)];
        var members = await database.ReadActionMembersAsync(signatures, cancellationToken);
        var linked = await database.ReadLinkedActionsAsync(signatures, cancellationToken);
        return done.ToDictionary(
            action => action.Signature,
            action => Basis(action.Signature, members[action.Signature], action.DoneAtMs,
                ActionConfirmation.ReferenceDay(action.DoneAtMs, linked.Contains(action.Signature), graceDays)),
            StringComparer.Ordinal);
    }

    /// <summary>The verdict of one action at every source its signatures were seen at, no filter applied.</summary>
    public static async Task<string> JudgeAsync(
        HubDatabase database,
        string actionSignature,
        long doneAtMs,
        bool linked,
        int graceDays,
        CancellationToken cancellationToken)
    {
        return (await JudgementAsync(database, actionSignature, doneAtMs, linked, graceDays, cancellationToken))
            .Verdict;
    }

    /// <summary>
    ///     <see cref="JudgeAsync" /> with what a comment on it says: the signatures judged, the reference day
    ///     the last day one of them was detected after it, null for none, and how many days they were.
    /// </summary>
    public static async Task<ActionJudgement> JudgementAsync(
        HubDatabase database,
        string actionSignature,
        long doneAtMs,
        bool linked,
        int graceDays,
        CancellationToken cancellationToken)
    {
        var basis = Basis(actionSignature, await database.ReadActionMembersAsync(actionSignature, cancellationToken),
            doneAtMs, ActionConfirmation.ReferenceDay(doneAtMs, linked, graceDays));
        List<string> signatures = [.. basis.Signatures];
        var sources = await database.ReadSeenSourcesAsync(signatures, cancellationToken);
        var seen = sources.ToHashSet(StringComparer.Ordinal);
        var evidence = await database.ReadActionEvidenceAsync(
            signatures, sources, basis.ReferenceDay, FromDay([basis]), cancellationToken);
        var days = evidence.Detected.Where(item => seen.Contains(item.SourceId)).Select(item => item.Day).Distinct()
            .ToList();
        return new ActionJudgement(Judge(basis, seen, evidence), signatures, basis.ReferenceDay,
            days.Count == 0 ? null : days.Max(), days.Count);
    }

    /// <summary>
    ///     The verdict at these sources. Each sealed day sums the action's signatures' detections, the
    ///     traffic, the traffic of their service and the sealed sources over those of them that sealed
    ///     it, and keeps each sealed ledger's thresholds.
    /// </summary>
    public static string Judge(ActionBasis basis, IReadOnlySet<string> sources, ActionEvidence evidence)
    {
        var detectedDays = evidence.Detected
            .Where(item => basis.Signatures.Contains(item.Signature) && sources.Contains(item.SourceId))
            .Select(item => item.Day)
            .ToHashSet();
        var sealedAt = evidence.SealedReachable.Where(item => sources.Contains(item.SourceId)).ToList();
        var sealedPairs = sealedAt.Select(item => (item.SourceId, item.Day)).ToHashSet();
        var detections = evidence.Counts
            .Where(item => basis.Signatures.Contains(item.Signature) && sealedPairs.Contains((item.SourceId, item.Day)))
            .GroupBy(item => item.Day)
            .ToDictionary(group => group.Key, group => group.Sum(item => item.Detections));
        var service = ServiceOf(basis, evidence);
        var index = TrendIndex.Of(new TrendDays(sealedAt, evidence.Services, []));
        List<ConfirmationDay> days =
        [
            .. sealedAt.GroupBy(item => item.Day).Select(group => new ConfirmationDay(
                group.Key, detections.GetValueOrDefault(group.Key), SumKnown(group, item => item.TracesAnalyzed),
                group.Select(item => item.SourceId).Distinct(StringComparer.Ordinal).Count(),
                service is null ? null : SumKnown(group, item => index.ServiceTraffic(item, service)),
                [.. group.Select(item => item.Thresholds)]))
        ];
        return ActionConfirmation.Judge(basis.ReferenceDay, basis.DoneDay, detectedDays, days, TypesOf(basis));
    }

    // The one service the action's signatures the Hub still holds name, null for none or several.
    private static string? ServiceOf(ActionBasis basis, ActionEvidence evidence)
    {
        var services = basis.Signatures.Select(evidence.ServiceOf.GetValueOrDefault).OfType<string>()
            .Distinct(StringComparer.Ordinal).ToList();
        return services.Count == 1 ? services[0] : null;
    }

    // A signature starts with its finding type, so a purged finding still says it.
    private static List<string> TypesOf(ActionBasis basis)
    {
        return
        [
            .. basis.Signatures.Select(signature => signature.IndexOf(':', StringComparison.Ordinal) is var colon and > 0
                ? signature[..colon]
                : null).OfType<string>().Distinct(StringComparer.Ordinal)
        ];
    }

    // The sum over the day's sealed ledgers, null when one of them does not know it.
    private static long? SumKnown(IEnumerable<TrendLedgerDay> days, Func<TrendLedgerDay, long?> value)
    {
        var values = days.Select(value).ToList();
        return values.All(item => item is not null) ? values.Sum() : null;
    }

    private static ActionBasis Basis(string signature, IEnumerable<string> members, long doneAtMs, int referenceDay)
    {
        // The done day is the reference day of an action no ticket tracks.
        return new ActionBasis(new HashSet<string>([signature, .. members], StringComparer.Ordinal),
            ActionConfirmation.ReferenceDay(doneAtMs, false, 0), referenceDay);
    }
}
