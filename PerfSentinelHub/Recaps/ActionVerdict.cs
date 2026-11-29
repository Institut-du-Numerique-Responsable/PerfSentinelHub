using PerfSentinelHub.Storage;

namespace PerfSentinelHub.Recaps;

/// <summary>What a done action is judged over: its signature and its members', from its reference day.</summary>
public sealed record ActionBasis(IReadOnlySet<string> Signatures, int ReferenceDay);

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
            action => Basis(action.Signature, members[action.Signature],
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
            ActionConfirmation.ReferenceDay(doneAtMs, linked, graceDays));
        List<string> signatures = [.. basis.Signatures];
        var sources = await database.ReadSeenSourcesAsync(signatures, cancellationToken);
        var seen = sources.ToHashSet(StringComparer.Ordinal);
        var (detected, sealedReachable) = await database.ReadActionEvidenceAsync(
            signatures, sources, basis.ReferenceDay, cancellationToken);
        var days = detected.Where(item => seen.Contains(item.SourceId)).Select(item => item.Day).Distinct().ToList();
        return new ActionJudgement(Judge(basis, seen, detected, sealedReachable), signatures, basis.ReferenceDay,
            days.Count == 0 ? null : days.Max(), days.Count);
    }

    /// <summary>
    ///     The verdict at these sources. A clean day is sealed at a reachable one of them and has no
    ///     detection of any of the action's signatures there.
    /// </summary>
    public static string Judge(
        ActionBasis basis,
        IReadOnlySet<string> sources,
        IReadOnlyList<(string Signature, string SourceId, int Day)> detected,
        IReadOnlyList<(string SourceId, int Day)> sealedReachable)
    {
        var detectedDays = detected
            .Where(item => basis.Signatures.Contains(item.Signature) && sources.Contains(item.SourceId))
            .Select(item => item.Day)
            .ToHashSet();
        var cleanDays = sealedReachable
            .Where(item => sources.Contains(item.SourceId) && !detectedDays.Contains(item.Day))
            .Select(item => item.Day);
        return ActionConfirmation.Judge(basis.ReferenceDay, detectedDays, cleanDays);
    }

    private static ActionBasis Basis(string signature, IEnumerable<string> members, int referenceDay)
    {
        return new ActionBasis(new HashSet<string>([signature, .. members], StringComparer.Ordinal), referenceDay);
    }
}
