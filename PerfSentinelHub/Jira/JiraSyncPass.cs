using Microsoft.Extensions.Options;
using PerfSentinelHub.Api;
using PerfSentinelHub.Configuration;
using PerfSentinelHub.Recaps;
using PerfSentinelHub.Storage;

namespace PerfSentinelHub.Jira;

/// <summary>
///     One pass of the Jira sync, which <see cref="JiraSyncWorker" /> runs every <c>PollInterval</c>: it breaks the
///     reservations Jira never answered, attaches to each linked action the twins and lineage successors first
///     seen after its link, reads the tickets, applies what they say to their actions and comments the engine's
///     verdict on the done ones. A failure of the account or of the network stops it before any write from Jira.
/// </summary>
public sealed partial class JiraSyncPass(
    HubDatabase database,
    IJiraClient jira,
    IOptions<HubOptions> options,
    TimeProvider timeProvider,
    JiraHealth health,
    ILogger<JiraSyncPass> logger)
{
    // How long a reservation waits for Jira's answer before its action turns manual again.
    public static readonly TimeSpan PendingTimeout = TimeSpan.FromMinutes(10);

    // The keys of one search, which a refusal sends back key by key.
    private const int BatchSize = 50;

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var nowMs = timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        await BreakStaleReservationsAsync(nowMs, cancellationToken);
        var links = await database.ReadJiraLinksToPollAsync(nowMs, cancellationToken);
        foreach (var link in links)
            await AttachAsync(link.Signature, nowMs, cancellationToken);

        List<string> keys = [.. links.Select(link => link.IssueKey).Distinct(StringComparer.Ordinal)];
        if (keys.Count == 0)
            return;
        if (await ReadAsync(keys, cancellationToken) is not { } answers)
            return;

        await ApplyAsync(links, answers, nowMs, cancellationToken);
        // Only a pass no failure stopped clears one: a comment refused every pass stays one warning.
        if (await CommentAsync(links, nowMs, cancellationToken) && health.Succeeded(nowMs))
            LogJiraBack(logger);
    }

    private async Task BreakStaleReservationsAsync(long nowMs, CancellationToken cancellationToken)
    {
        var olderThanMs = nowMs - (long)PendingTimeout.TotalMilliseconds;
        foreach (var link in await database.ReadStalePendingJiraLinksAsync(olderThanMs, cancellationToken))
            await database.MarkJiraLinkBrokenAsync(link.Signature, link.IssueKey, nowMs, cancellationToken);
    }

    // ------------------------------------------------------------ members

    // Grows the set an action covers until no twin or successor of it is left out, each newcomer a member.
    private async Task AttachAsync(string action, long nowMs, CancellationToken cancellationToken)
    {
        var covered = new HashSet<string>([action, .. await database.ReadActionMembersAsync(action, cancellationToken)],
            StringComparer.Ordinal);
        while (await NewcomersAsync(action, covered, cancellationToken) is { Count: > 0 } newcomers)
            foreach (var (member, reason) in newcomers)
            {
                await database.AttachActionMemberAsync(action, member, reason, JiraSync.Identity, nowMs,
                    cancellationToken);
                covered.Add(member);
            }
    }

    // The twins and lineage successors of the covered set first seen after the link, that fall under no action yet.
    private async Task<IReadOnlyList<(string Signature, string Reason)>> NewcomersAsync(
        string action,
        HashSet<string> covered,
        CancellationToken cancellationToken)
    {
        var candidates = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var twin in await database.ReadFindingTwinsAsync(covered, cancellationToken))
            candidates.TryAdd(twin, "twin");
        foreach (var (predecessor, successor) in await database.ReadLineageForAsync(covered, cancellationToken))
            if (covered.Contains(predecessor) && !covered.Contains(successor))
                candidates.TryAdd(successor, "lineage");
        if (candidates.Count == 0)
            return [];

        var held = await database.ResolveActionSignaturesAsync(candidates.Keys, cancellationToken);
        var since = await database.ReadSeenSinceLinkAsync(action, candidates.Keys, cancellationToken);
        return
        [
            .. candidates.Where(pair => since.Contains(pair.Key) && !held.ContainsKey(pair.Key))
                .Select(pair => (pair.Key, pair.Value))
        ];
    }

    // ------------------------------------------------------------ reads

    /// <summary>
    ///     What Jira answered for each key asked: the issue, under its new key for a moved one, or null for one it
    ///     no longer shows. A key absent is left as it was. Null when a failure stops the pass.
    /// </summary>
    private async Task<Dictionary<string, JiraIssueState?>?> ReadAsync(
        IReadOnlyList<string> keys,
        CancellationToken cancellationToken)
    {
        var answers = new Dictionary<string, JiraIssueState?>(StringComparer.Ordinal);
        foreach (var batch in keys.Chunk(BatchSize))
            if (!await ReadBatchAsync(batch, answers, cancellationToken))
                return null;
        return answers;
    }

    // A refused search names a key Jira no longer shows, and an issue answered under a key not asked for is a
    // moved one: either way each key the search did not answer as asked is read alone, which follows a move.
    // The moved issue stays filed under its new key, which no link asked for, or which is the same issue.
    private async Task<bool> ReadBatchAsync(
        string[] batch,
        Dictionary<string, JiraIssueState?> answers,
        CancellationToken cancellationToken)
    {
        var read = await jira.ReadIssuesAsync(batch, cancellationToken);
        if (Stops(read.Failure))
            return false;

        foreach (var issue in read.Value ?? [])
            answers[issue.Key] = issue;
        foreach (var key in batch)
            if (!answers.ContainsKey(key) && !await ReadAloneAsync(key, answers, cancellationToken))
                return false;
        return true;
    }

    private async Task<bool> ReadAloneAsync(
        string key,
        Dictionary<string, JiraIssueState?> answers,
        CancellationToken cancellationToken)
    {
        var read = await jira.ReadIssueAsync(key, cancellationToken);
        if (Stops(read.Failure))
            return false;
        // A key Jira refuses alone is left as it was rather than called broken.
        if (read.Value is not null || read.Failure == JiraFailure.NotFound)
            answers[key] = read.Value;
        return true;
    }

    // A failure of the account or of the network stops the pass, warned of once until it changes.
    private bool Stops(JiraFailure? failure)
    {
        if (JiraHealth.Code(failure) is not { } code)
            return false;
        if (health.Failed(code))
            LogJiraFailing(logger, code);
        return true;
    }

    private async Task ApplyAsync(
        IReadOnlyList<JiraLinkRow> links,
        Dictionary<string, JiraIssueState?> answers,
        long nowMs,
        CancellationToken cancellationToken)
    {
        foreach (var link in links)
        {
            if (!answers.TryGetValue(link.IssueKey, out var issue))
                continue;
            if (issue is null)
                await database.MarkJiraLinkBrokenAsync(link.Signature, link.IssueKey, nowMs, cancellationToken);
            else
                await database.ApplyJiraReadAsync(link.Signature, link.IssueKey, issue.Key, issue.Category,
                    issue.AssigneeDisplay, JiraRules.ActionStatus(issue.Category),
                    JiraRules.DoneAtMs(issue, link.DoneAtMs, nowMs), nowMs, cancellationToken);
        }
    }

    // ------------------------------------------------------------ comments

    // False when a failure stopped the comments.
    private async Task<bool> CommentAsync(
        IReadOnlyList<JiraLinkRow> polled,
        long nowMs,
        CancellationToken cancellationToken)
    {
        // Read again: the pass has just moved actions to done and links to new keys.
        List<string> signatures = [.. polled.Select(link => link.Signature)];
        var links = await database.ReadJiraLinksAsync(signatures, cancellationToken);
        foreach (var action in await database.ReadActionsAsync(signatures, cancellationToken))
        {
            if (action is not { Status: ActionStatuses.Done, DoneAtMs: { } doneAtMs } ||
                links.GetValueOrDefault(action.Signature) is not { State: JiraLinkStates.Linked } link)
                continue;
            if (!await CommentOneAsync(action.Signature, link.IssueKey, doneAtMs, nowMs, cancellationToken))
                return false;
        }

        return true;
    }

    // Posts a verdict once per ticket; a comment Jira did not take is forgotten, so the next pass retries it.
    // False when the failure stops the pass.
    private async Task<bool> CommentOneAsync(
        string signature,
        string issueKey,
        long doneAtMs,
        long nowMs,
        CancellationToken cancellationToken)
    {
        var settings = options.Value.Jira!;
        var judgement = await ActionVerdict.JudgementAsync(database, signature, doneAtMs, true, settings.GraceDays,
            cancellationToken);
        if (judgement.Verdict is not ("confirmed" or "contradicted" or "came_back"))
            return true;
        // Built before the row is recorded, so only the post itself stands between the record and the comment.
        var body = await CommentBodyAsync(signature, judgement, settings.Language, cancellationToken);
        if (!await database.TryRecordJiraCommentAsync(signature, issueKey, judgement.Verdict, nowMs,
                cancellationToken))
            return true;

        JiraResult<bool>? posted = null;
        try
        {
            posted = await jira.AddCommentAsync(issueKey, body, cancellationToken);
        }
        finally
        {
            // A refusal, an exception or a shutdown: the row goes, so the next pass posts it.
            if (posted is not { Failure: null })
                await database.ForgetJiraCommentAsync(signature, issueKey, judgement.Verdict, CancellationToken.None);
        }

        return !Stops(posted.Failure);
    }

    // The day of the last detection after the reference day, or the first day counted for a confirmation. The
    // count is the ledger's, else the days detected, since an observation alone also contradicts.
    private async Task<JiraText> CommentBodyAsync(
        string signature,
        ActionJudgement judgement,
        string language,
        CancellationToken cancellationToken)
    {
        var detections = await database.CountDetectionsAfterAsync(judgement.Signatures, judgement.ReferenceDay,
            cancellationToken);
        var count = detections > 0 ? (int)Math.Min(detections, int.MaxValue) : judgement.DetectedDays;
        return JiraTicketWriter.VerdictComment(judgement.Verdict,
            judgement.LastDetectedDay ?? judgement.ReferenceDay + 1, count,
            await HubLinkAsync(signature, cancellationToken), language);
    }

    private async Task<Uri?> HubLinkAsync(string signature, CancellationToken cancellationToken)
    {
        if (options.Value.RecapPublicUrl is not { } publicUrl)
            return null;
        var stored = (await database.QueryFindingsAsync(
            new FindingQuery(null, null, null, 1, Signature: signature), cancellationToken)).SingleOrDefault();
        return stored is null ? null : JiraFacts.HubLink(publicUrl, RecapEnvelope.Read(stored).Service);
    }

    [LoggerMessage(2701, LogLevel.Warning,
        "Jira refused or did not answer the sync ({Code}); the actions keep their last known status until it does.")]
    private static partial void LogJiraFailing(ILogger logger, string code);

    [LoggerMessage(2702, LogLevel.Information, "Jira answers the sync again.")]
    private static partial void LogJiraBack(ILogger logger);
}
