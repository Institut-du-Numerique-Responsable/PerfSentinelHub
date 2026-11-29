using Microsoft.Data.Sqlite;
using PerfSentinelHub.Jira;

namespace PerfSentinelHub.Storage;

// The Jira link of the actions (version 27): the project a service's tickets go to, one ticket per action,
// the findings an action covers besides its own, and the verdicts already posted to a ticket. Like an
// action, none of it is tied to a finding or purged with it.
public sealed partial class HubDatabase
{
    private const string JiraLinkSelect =
        "SELECT signature, issue_key, project_key, state, category, assignee_display, done_at_ms, read_at_ms FROM jira_links\n";

    private const string SignaturesParameter = "$signatures";
    private const string IssueKeyParameter = "$issue_key";
    private const string ProjectKeyParameter = "$project_key";
    private const string ByParameter = "$by";
    private const string AtMsParameter = "$at_ms";

    // A link has a key once Jira answered, so one with none is a reservation, still pending or marked broken.
    private const string LinkReserved = "signature = $signature AND issue_key = ''";

    private const string LinkInsert = """
                                      INSERT OR REPLACE INTO jira_links(
                                        signature, issue_key, project_key, state, linked_by, linked_at_ms)
                                      VALUES ($signature, $issue_key, $project_key, 'linked', $by, $at_ms);
                                      """;

    /// <summary>The project each service's tickets are opened in, by service.</summary>
    public async Task<IReadOnlyDictionary<string, string>> ReadJiraRoutesAsync(CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT service, project_key FROM jira_routes;";
        var routes = new Dictionary<string, string>(StringComparer.Ordinal);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            routes[reader.GetString(0)] = reader.GetString(1);
        return routes;
    }

    /// <summary>Sets or replaces the project of one service, or clears it when <paramref name="projectKey" /> is null.</summary>
    public Task SetJiraRouteAsync(
        string service,
        string? projectKey,
        string by,
        long nowMs,
        CancellationToken cancellationToken)
    {
        return WriteAsync(true, command =>
        {
            command.CommandText = projectKey is null
                ? "DELETE FROM jira_routes WHERE service = $service;"
                : """
                  INSERT INTO jira_routes(service, project_key, set_by, set_at_ms)
                  VALUES ($service, $project_key, $by, $at_ms)
                  ON CONFLICT(service) DO UPDATE SET
                    project_key = excluded.project_key, set_by = excluded.set_by, set_at_ms = excluded.set_at_ms;
                  """;
            command.Parameters.AddWithValue(ServiceParameter, service);
            if (projectKey is not null)
            {
                command.Parameters.AddWithValue(ProjectKeyParameter, projectKey);
                command.Parameters.AddWithValue(ByParameter, by);
                command.Parameters.AddWithValue(AtMsParameter, nowMs);
            }

            return command.ExecuteNonQueryAsync(cancellationToken);
        }, cancellationToken);
    }

    public async Task<JiraLinkRow?> ReadJiraLinkAsync(string signature, CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = JiraLinkSelect + "WHERE signature = $signature;";
        command.Parameters.AddWithValue(SignatureParameter, signature);
        return (await ReadJiraLinksAsync(command, cancellationToken)).SingleOrDefault();
    }

    /// <summary>
    ///     The links the sync reads: those linked whose ticket is not done, and those done for less than
    ///     <see cref="JiraSync.ReopenWindow" />, since a ticket reopened in Jira reopens its action.
    /// </summary>
    public async Task<IReadOnlyList<JiraLinkRow>> ReadJiraLinksToPollAsync(
        long nowMs,
        CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = JiraLinkSelect + """
                                               WHERE state = 'linked' AND (category IS NOT 'done' OR done_at_ms > $since)
                                               ORDER BY signature;
                                               """;
        command.Parameters.AddWithValue("$since", nowMs - (long)JiraSync.ReopenWindow.TotalMilliseconds);
        return await ReadJiraLinksAsync(command, cancellationToken);
    }

    /// <summary>The reservations made before <paramref name="olderThanMs" /> that Jira never answered.</summary>
    public async Task<IReadOnlyList<JiraLinkRow>> ReadStalePendingJiraLinksAsync(
        long olderThanMs,
        CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = JiraLinkSelect + """
                                               WHERE state = 'pending' AND linked_at_ms < $older_than
                                               ORDER BY signature;
                                               """;
        command.Parameters.AddWithValue("$older_than", olderThanMs);
        return await ReadJiraLinksAsync(command, cancellationToken);
    }

    private static async Task<IReadOnlyList<JiraLinkRow>> ReadJiraLinksAsync(
        SqliteCommand command,
        CancellationToken cancellationToken)
    {
        var links = new List<JiraLinkRow>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            links.Add(new JiraLinkRow(
                reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                NullableString(reader, 4), NullableString(reader, 5),
                reader.IsDBNull(6) ? null : reader.GetInt64(6), reader.IsDBNull(7) ? null : reader.GetInt64(7)));
        return links;
    }

    /// <summary>
    ///     Files the action as <see cref="CreateActionAsync" /> does and a pending link with it, in one
    ///     transaction, before Jira is called: of two simultaneous requests only the first gets true.
    /// </summary>
    // The action's fields, the caller and the clock, each its own column or check.
#pragma warning disable S107
    public async Task<bool> TryReserveJiraActionAsync(
        string signature,
        string status,
        string? owner,
        string? ownerDisplay,
        string identity,
        long nowMs,
        IReadOnlyList<string>? freezeFrom,
        CancellationToken cancellationToken)
#pragma warning restore S107
    {
        TouchRecapInputs();
        var reserved = await WriteTransactionAsync(true, async (connection, transaction) =>
        {
            var action = new StoredAction(signature, status, owner, ownerDisplay, identity, nowMs, nowMs,
                status == ActionStatuses.Done ? nowMs : null, []);
            if (!await InsertActionAsync(connection, transaction, action, freezeFrom, cancellationToken))
                return false;

            await RunAsync(connection, transaction, """
                                                    INSERT OR REPLACE INTO jira_links(
                                                      signature, issue_key, project_key, state, linked_by, linked_at_ms)
                                                    VALUES ($signature, '', '', 'pending', $by, $at_ms);
                                                    """, cancellationToken,
                (SignatureParameter, signature), (ByParameter, identity), (AtMsParameter, nowMs));
            return true;
        }, cancellationToken);
        TouchRecapInputs();
        return reserved;
    }

    /// <summary>Records the ticket Jira created for a reservation; the link is linked from now on.</summary>
    public async Task CompleteJiraLinkAsync(
        string signature,
        string issueKey,
        string projectKey,
        string identity,
        long nowMs,
        CancellationToken cancellationToken)
    {
        // Whatever the state: a stale sweep may have marked the reservation broken while Jira was answering.
        // Jira has created the ticket by now, so the write waits its turn: giving up would lose the key.
        TouchRecapInputs();
        await WriteAsync(false, command =>
        {
            command.CommandText = """
                                  UPDATE jira_links
                                  SET issue_key = $issue_key, project_key = $project_key, state = 'linked',
                                      linked_by = $by, linked_at_ms = $at_ms
                                  WHERE signature = $signature;
                                  """;
            BindLink(command, signature, issueKey, projectKey, identity, nowMs);
            return command.ExecuteNonQueryAsync(cancellationToken);
        }, cancellationToken);
        TouchRecapInputs();
    }

    /// <summary>
    ///     Removes the action and the link a reservation made when Jira refused the ticket, with the first
    ///     event and any member attached meanwhile: nothing of the attempt stays. A link that has its key is left alone. Jira has answered
    ///     by now, so the write waits its turn: giving up would leave the reservation blocking a retry.
    /// </summary>
    public async Task AbandonJiraReservationAsync(string signature, CancellationToken cancellationToken)
    {
        TouchRecapInputs();
        await WriteTransactionAsync(false, async (connection, transaction) =>
        {
            const string deleteLink = "DELETE FROM jira_links WHERE " + LinkReserved + ";";
            if (await RunAsync(connection, transaction, deleteLink, cancellationToken,
                    (SignatureParameter, signature)) == 0)
                return false;

            await RunAsync(connection, transaction, """
                                                    DELETE FROM finding_action_events WHERE signature = $signature;
                                                    DELETE FROM finding_actions WHERE signature = $signature;
                                                    DELETE FROM action_members WHERE action_signature = $signature;
                                                    """, cancellationToken, (SignatureParameter, signature));
            return true;
        }, cancellationToken);
        TouchRecapInputs();
    }

    /// <summary>
    ///     Reserves a ticket for an action that exists: a pending link, written only while the action is not done
    ///     and has no link or a broken one. One statement, so of two simultaneous requests only the first gets true.
    /// </summary>
    public async Task<bool> TryReserveJiraLinkAsync(
        string signature,
        string identity,
        long nowMs,
        CancellationToken cancellationToken)
    {
        TouchRecapInputs();
        var reserved = await WriteAsync(true, async command =>
        {
            command.CommandText = """
                                  INSERT INTO jira_links(signature, issue_key, project_key, state, linked_by, linked_at_ms)
                                  SELECT $signature, '', '', 'pending', $by, $at_ms
                                  WHERE EXISTS (SELECT 1 FROM finding_actions WHERE signature = $signature AND status <> 'done')
                                  ON CONFLICT(signature) DO UPDATE SET
                                    issue_key = '', project_key = '', state = 'pending', category = NULL,
                                    assignee_display = NULL, done_at_ms = NULL, read_at_ms = NULL,
                                    linked_by = excluded.linked_by, linked_at_ms = excluded.linked_at_ms
                                  WHERE jira_links.state = 'broken';
                                  """;
            command.Parameters.AddWithValue(SignatureParameter, signature);
            command.Parameters.AddWithValue(ByParameter, identity);
            command.Parameters.AddWithValue(AtMsParameter, nowMs);
            return await command.ExecuteNonQueryAsync(cancellationToken) > 0;
        }, cancellationToken);
        TouchRecapInputs();
        return reserved;
    }

    /// <summary>
    ///     Gives an action that exists back the link it had before a reservation Jira refused: none, or the broken
    ///     one. The action itself stays. Jira has answered by now, so the write waits its turn.
    /// </summary>
    public async Task RestoreJiraReservationAsync(
        string signature,
        JiraLinkRow? previous,
        CancellationToken cancellationToken)
    {
        TouchRecapInputs();
        await WriteAsync(false, command =>
        {
            command.CommandText = previous is null
                ? "DELETE FROM jira_links WHERE " + LinkReserved + ";"
                : "UPDATE jira_links SET issue_key = $issue_key, project_key = $project_key, state = 'broken' WHERE " +
                  LinkReserved + ";";
            command.Parameters.AddWithValue(SignatureParameter, signature);
            command.Parameters.AddWithValue(IssueKeyParameter, previous?.IssueKey ?? "");
            command.Parameters.AddWithValue(ProjectKeyParameter, previous?.ProjectKey ?? "");
            return command.ExecuteNonQueryAsync(cancellationToken);
        }, cancellationToken);
        TouchRecapInputs();
    }

    /// <summary>
    ///     Links an action that exists to a ticket that exists, replacing a broken link. One statement, so a
    ///     reservation or a link another request made while Jira was read wins: false then.
    /// </summary>
    public async Task<bool> LinkExistingActionAsync(
        string signature,
        string issueKey,
        string projectKey,
        string identity,
        long nowMs,
        CancellationToken cancellationToken)
    {
        TouchRecapInputs();
        var linked = await WriteAsync(true, async command =>
        {
            command.CommandText = """
                                  INSERT INTO jira_links(signature, issue_key, project_key, state, linked_by, linked_at_ms)
                                  VALUES ($signature, $issue_key, $project_key, 'linked', $by, $at_ms)
                                  ON CONFLICT(signature) DO UPDATE SET
                                    issue_key = excluded.issue_key, project_key = excluded.project_key, state = 'linked',
                                    category = NULL, assignee_display = NULL, done_at_ms = NULL, read_at_ms = NULL,
                                    linked_by = excluded.linked_by, linked_at_ms = excluded.linked_at_ms
                                  WHERE jira_links.state = 'broken';
                                  """;
            BindLink(command, signature, issueKey, projectKey, identity, nowMs);
            return await command.ExecuteNonQueryAsync(cancellationToken) > 0;
        }, cancellationToken);
        TouchRecapInputs();
        return linked;
    }

    /// <summary>
    ///     Points an action at the ticket Jira just created in place of its earlier one, which the earlier
    ///     reading goes with. Jira has created the ticket by now, so the write waits its turn.
    /// </summary>
    public Task RelinkJiraActionAsync(
        string signature,
        string issueKey,
        string projectKey,
        string identity,
        long nowMs,
        CancellationToken cancellationToken)
    {
        return WriteLinkAsync(false, signature, issueKey, projectKey, identity, nowMs, cancellationToken);
    }

    // The request's own write gives up past the wait, a write after a Jira call does not.
    private async Task WriteLinkAsync(
        bool request,
        string signature,
        string issueKey,
        string projectKey,
        string identity,
        long nowMs,
        CancellationToken cancellationToken)
    {
        TouchRecapInputs();
        await WriteAsync(request, command =>
        {
            command.CommandText = LinkInsert;
            BindLink(command, signature, issueKey, projectKey, identity, nowMs);
            return command.ExecuteNonQueryAsync(cancellationToken);
        }, cancellationToken);
        TouchRecapInputs();
    }

    private static void BindLink(
        SqliteCommand command,
        string signature,
        string issueKey,
        string projectKey,
        string identity,
        long nowMs)
    {
        command.Parameters.AddWithValue(SignatureParameter, signature);
        command.Parameters.AddWithValue(IssueKeyParameter, issueKey);
        command.Parameters.AddWithValue(ProjectKeyParameter, projectKey);
        command.Parameters.AddWithValue(ByParameter, identity);
        command.Parameters.AddWithValue(AtMsParameter, nowMs);
    }

    /// <summary>
    ///     Stores what one read of the ticket found, under the key Jira answered with, which is a new one
    ///     when the ticket moved. When <paramref name="actionStatus" /> differs from the action's, the action
    ///     takes it with an event by <c>jira:</c> and the key, entering done as
    ///     <see cref="UpdateActionAsync(string, string, string, bool, string, string, long, IReadOnlyList{string}, CancellationToken)" />
    ///     does, at <paramref name="doneAtMs" /> when Jira dated it. The read was asked under
    ///     <paramref name="expectedIssueKey" />: a link that has left that key or is no longer linked since,
    ///     relinked or resumed, drops it whole.
    /// </summary>
    // The ticket's reading, the status it maps to and the clock, each its own column or check.
#pragma warning disable S107
    public async Task ApplyJiraReadAsync(
        string signature,
        string expectedIssueKey,
        string issueKey,
        string category,
        string? assigneeDisplay,
        string actionStatus,
        long? doneAtMs,
        long nowMs,
        CancellationToken cancellationToken)
#pragma warning restore S107
    {
        var changed = await WriteTransactionAsync(false, async (connection, transaction) =>
        {
            // A one-row no-op that tells whether the link still reads from the key the read was asked under.
            if (await RunAsync(connection, transaction, """
                                                        UPDATE jira_links SET state = state
                                                        WHERE signature = $signature AND issue_key = $expected
                                                          AND state = 'linked';
                                                        """, cancellationToken,
                    (SignatureParameter, signature), ("$expected", expectedIssueKey)) == 0)
                return false;

            // The recap shows the key, the category and the assignee, so only a change of one of those moves its
            // version; a read that found the ticket as it was only dates the link.
            var shown = await RunAsync(connection, transaction, """
                                                                UPDATE jira_links
                                                                SET issue_key = $issue_key, category = $category,
                                                                    assignee_display = $assignee, done_at_ms = $done_at_ms
                                                                WHERE signature = $signature AND (issue_key IS NOT $issue_key
                                                                  OR category IS NOT $category OR assignee_display IS NOT $assignee
                                                                  OR done_at_ms IS NOT $done_at_ms);
                                                                """, cancellationToken,
                (SignatureParameter, signature), (IssueKeyParameter, issueKey), ("$category", category),
                ("$assignee", assigneeDisplay), ("$done_at_ms", doneAtMs)) > 0;
            await RunAsync(connection, transaction,
                "UPDATE jira_links SET read_at_ms = $at_ms WHERE signature = $signature;", cancellationToken,
                (SignatureParameter, signature), (AtMsParameter, nowMs));
            // A moved ticket is the same ticket in another project: its project and the verdicts already posted on
            // it follow it to its new key.
            if (issueKey != expectedIssueKey)
                await RunAsync(connection, transaction, """
                                                        UPDATE jira_links SET project_key = substr($issue_key, 1, instr($issue_key, '-') - 1)
                                                        WHERE signature = $signature AND instr($issue_key, '-') > 1;
                                                        UPDATE OR IGNORE jira_comments SET issue_key = $issue_key
                                                        WHERE signature = $signature AND issue_key = $expected;
                                                        """, cancellationToken,
                    (SignatureParameter, signature), (IssueKeyParameter, issueKey), ("$expected", expectedIssueKey));
            if (shown)
                TouchRecapInputs();
            return await ApplyJiraStatusAsync(connection, transaction, signature,
                new JiraStatusMove(issueKey, actionStatus, doneAtMs ?? nowMs), nowMs, cancellationToken) || shown;
        }, cancellationToken);
        if (changed)
            TouchRecapInputs();
    }

    // The action moves to the status the ticket maps to, false when it has none or is there already.
    private async Task<bool> ApplyJiraStatusAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string signature,
        JiraStatusMove move,
        long nowMs,
        CancellationToken cancellationToken)
    {
        var (issueKey, status, doneAtMs) = move;
        string currentStatus;
        string? owner;
        string? ownerDisplay;
        await using (var read = connection.CreateCommand())
        {
            read.Transaction = transaction;
            read.CommandText =
                "SELECT status, owner, owner_display FROM finding_actions WHERE signature = $signature;";
            read.Parameters.AddWithValue(SignatureParameter, signature);
            await using var reader = await read.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
                return false;
            currentStatus = reader.GetString(0);
            owner = NullableString(reader, 1);
            ownerDisplay = NullableString(reader, 2);
        }

        if (currentStatus == status)
            return false;

        TouchRecapInputs();
        await RunAsync(connection, transaction, """
                                                UPDATE finding_actions
                                                SET status = $status, updated_at_ms = $at_ms, done_at_ms = $done_at_ms,
                                                    frozen_finding_json = CASE WHEN $status = 'done' THEN frozen_finding_json END
                                                WHERE signature = $signature;
                                                """, cancellationToken,
            (SignatureParameter, signature), ("$status", status), (AtMsParameter, nowMs),
            ("$done_at_ms", status == ActionStatuses.Done ? doneAtMs : null));
        if (status == ActionStatuses.Done)
            await FreezeAsync(connection, transaction, signature, null, cancellationToken);
        await InsertActionEventAsync(connection, transaction, signature,
            new StoredActionEvent(currentStatus, status, owner, ownerDisplay, "jira:" + issueKey, nowMs),
            cancellationToken);
        return true;
    }

    /// <summary>
    ///     Marks a link whose ticket cannot be read, or whose reservation never got one, broken, while it
    ///     still holds <paramref name="expectedIssueKey" />, empty for a reservation: a link relinked or
    ///     completed since it was read wins.
    /// </summary>
    public async Task MarkJiraLinkBrokenAsync(
        string signature,
        string expectedIssueKey,
        long nowMs,
        CancellationToken cancellationToken)
    {
        TouchRecapInputs();
        await WriteAsync(false, command =>
        {
            command.CommandText = """
                                  UPDATE jira_links SET state = 'broken', read_at_ms = $at_ms
                                  WHERE signature = $signature AND issue_key = $expected AND state <> 'broken';
                                  """;
            command.Parameters.AddWithValue(SignatureParameter, signature);
            command.Parameters.AddWithValue("$expected", expectedIssueKey);
            command.Parameters.AddWithValue(AtMsParameter, nowMs);
            return command.ExecuteNonQueryAsync(cancellationToken);
        }, cancellationToken);
        TouchRecapInputs();
    }

    /// <summary>Records that a verdict was posted to a ticket; false when it already was.</summary>
    public Task<bool> TryRecordJiraCommentAsync(
        string signature,
        string issueKey,
        string verdict,
        long nowMs,
        CancellationToken cancellationToken)
    {
        return WriteAsync(false, async command =>
        {
            command.CommandText = """
                                  INSERT OR IGNORE INTO jira_comments(signature, issue_key, verdict, posted_at_ms)
                                  VALUES ($signature, $issue_key, $verdict, $at_ms);
                                  """;
            command.Parameters.AddWithValue(SignatureParameter, signature);
            command.Parameters.AddWithValue(IssueKeyParameter, issueKey);
            command.Parameters.AddWithValue("$verdict", verdict);
            command.Parameters.AddWithValue(AtMsParameter, nowMs);
            return await command.ExecuteNonQueryAsync(cancellationToken) > 0;
        }, cancellationToken);
    }

    /// <summary>Forgets a verdict whose comment Jira did not take, so the next pass posts it again.</summary>
    public Task ForgetJiraCommentAsync(
        string signature,
        string issueKey,
        string verdict,
        CancellationToken cancellationToken)
    {
        return WriteAsync(false, command =>
        {
            command.CommandText = """
                                  DELETE FROM jira_comments
                                  WHERE signature = $signature AND issue_key = $issue_key AND verdict = $verdict;
                                  """;
            command.Parameters.AddWithValue(SignatureParameter, signature);
            command.Parameters.AddWithValue(IssueKeyParameter, issueKey);
            command.Parameters.AddWithValue("$verdict", verdict);
            return command.ExecuteNonQueryAsync(cancellationToken);
        }, cancellationToken);
    }

    /// <summary>
    ///     The findings the Hub knows that are twins of one of these signatures, by <see cref="JiraRules.TwinKey" />,
    ///     these signatures left out.
    /// </summary>
    public async Task<IReadOnlyList<string>> ReadFindingTwinsAsync(
        IReadOnlyCollection<string> signatures,
        CancellationToken cancellationToken)
    {
        List<string> keys = [.. signatures.Select(JiraRules.TwinKey).OfType<string>().Distinct(StringComparer.Ordinal)];
        if (keys.Count == 0)
            return [];

        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
                              SELECT signature FROM findings
                              WHERE instr(signature, ':') > 0
                                AND substr(signature, instr(signature, ':') + 1) IN (SELECT value FROM json_each($keys))
                                AND signature NOT IN (SELECT value FROM json_each($signatures))
                              ORDER BY signature;
                              """;
        command.Parameters.AddWithValue("$keys", JsonArray(keys));
        command.Parameters.AddWithValue(SignaturesParameter, JsonArray([.. signatures]));
        var twins = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            twins.Add(reader.GetString(0));
        return twins;
    }

    /// <summary>
    ///     Makes a finding a member of an action. A finding belongs to one action at most, so it is a
    ///     no-op for one that already does, this action included, and for one with an action of its own:
    ///     false then. The worker waits for the write lock, a request gives up and answers 503.
    /// </summary>
    public async Task<bool> AttachActionMemberAsync(
        string actionSignature,
        string memberSignature,
        string reason,
        string by,
        long nowMs,
        CancellationToken cancellationToken)
    {
        // A member shows its action in the recap.
        TouchRecapInputs();
        var attached = await WriteAsync(by != JiraSync.Identity, async command =>
        {
            command.CommandText = """
                                  INSERT OR IGNORE INTO action_members(
                                    action_signature, member_signature, reason, attached_by, attached_at_ms)
                                  SELECT $action, $member, $reason, $by, $at_ms
                                  WHERE NOT EXISTS (SELECT 1 FROM finding_actions WHERE signature = $member);
                                  """;
            command.Parameters.AddWithValue("$action", actionSignature);
            command.Parameters.AddWithValue("$member", memberSignature);
            command.Parameters.AddWithValue("$reason", reason);
            command.Parameters.AddWithValue(ByParameter, by);
            command.Parameters.AddWithValue(AtMsParameter, nowMs);
            return await command.ExecuteNonQueryAsync(cancellationToken) > 0;
        }, cancellationToken);
        TouchRecapInputs();
        return attached;
    }

    /// <summary>
    ///     Which of these signatures the Hub first saw after the action's link was made: the newcomers the
    ///     sync may attach to it. One seen before was there to be offered at the take, and keeps that offer.
    /// </summary>
    public async Task<IReadOnlySet<string>> ReadSeenSinceLinkAsync(
        string actionSignature,
        IReadOnlyCollection<string> signatures,
        CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
                              SELECT signature FROM findings
                              WHERE signature IN (SELECT value FROM json_each($signatures))
                                AND first_seen_ms > (SELECT linked_at_ms FROM jira_links WHERE signature = $action);
                              """;
        command.Parameters.AddWithValue(SignaturesParameter, JsonArray([.. signatures]));
        command.Parameters.AddWithValue("$action", actionSignature);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            seen.Add(reader.GetString(0));
        return seen;
    }

    /// <summary>
    ///     The action each signature falls under: its own when it has one, else the one it is a member of.
    ///     A signature with neither is absent.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, string>> ResolveActionSignaturesAsync(
        IReadOnlyCollection<string> signatures,
        CancellationToken cancellationToken)
    {
        var resolved = new Dictionary<string, string>(StringComparer.Ordinal);
        if (signatures.Count == 0)
            return resolved;

        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
                              SELECT s.value, COALESCE(
                                (SELECT a.signature FROM finding_actions AS a WHERE a.signature = s.value),
                                (SELECT m.action_signature FROM action_members AS m WHERE m.member_signature = s.value))
                              FROM json_each($signatures) AS s;
                              """;
        command.Parameters.AddWithValue(SignaturesParameter, JsonArray([.. signatures]));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            if (!reader.IsDBNull(1))
                resolved[reader.GetString(0)] = reader.GetString(1);
        return resolved;
    }

    /// <summary>Why each of these signatures is a member of an action: <c>twin</c> or <c>lineage</c>. A signature that is none is absent.</summary>
    public async Task<IReadOnlyDictionary<string, string>> ReadMemberReasonsAsync(
        IReadOnlyCollection<string> members,
        CancellationToken cancellationToken)
    {
        var reasons = new Dictionary<string, string>(StringComparer.Ordinal);
        if (members.Count == 0)
            return reasons;

        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
                              SELECT member_signature, reason FROM action_members
                              WHERE member_signature IN (SELECT value FROM json_each($members));
                              """;
        command.Parameters.AddWithValue("$members", JsonArray([.. members]));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            reasons[reader.GetString(0)] = reader.GetString(1);
        return reasons;
    }

    public async Task<IReadOnlyList<string>> ReadActionMembersAsync(
        string actionSignature,
        CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT member_signature FROM action_members WHERE action_signature = $action ORDER BY member_signature;";
        command.Parameters.AddWithValue("$action", actionSignature);
        var members = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            members.Add(reader.GetString(0));
        return members;
    }

    /// <summary>The members of each of these actions; an action with none has an empty entry.</summary>
    public async Task<ILookup<string, string>> ReadActionMembersAsync(
        IReadOnlyList<string> actionSignatures,
        CancellationToken cancellationToken)
    {
        var pairs = new List<(string Action, string Member)>();
        if (actionSignatures.Count > 0)
        {
            await using var connection = await OpenConnectionAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                                  SELECT action_signature, member_signature FROM action_members
                                  WHERE action_signature IN (SELECT value FROM json_each($signatures));
                                  """;
            command.Parameters.AddWithValue(SignaturesParameter, JsonArray(actionSignatures));
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                pairs.Add((reader.GetString(0), reader.GetString(1)));
        }

        return pairs.ToLookup(pair => pair.Action, pair => pair.Member, StringComparer.Ordinal);
    }

    /// <summary>Which of these actions have a link in state linked.</summary>
    public async Task<IReadOnlySet<string>> ReadLinkedActionsAsync(
        IReadOnlyList<string> signatures,
        CancellationToken cancellationToken)
    {
        var linked = new HashSet<string>(StringComparer.Ordinal);
        if (signatures.Count == 0)
            return linked;

        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
                              SELECT signature FROM jira_links
                              WHERE state = 'linked' AND signature IN (SELECT value FROM json_each($signatures));
                              """;
        command.Parameters.AddWithValue(SignaturesParameter, JsonArray(signatures));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            linked.Add(reader.GetString(0));
        return linked;
    }

    /// <summary>Every source one of these signatures was ever detected or observed at.</summary>
    public async Task<IReadOnlyList<string>> ReadSeenSourcesAsync(
        IReadOnlyList<string> signatures,
        CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
                              SELECT source_id FROM detection_counts
                              WHERE signature IN (SELECT value FROM json_each($signatures)) AND detections > 0
                              UNION
                              SELECT source_id FROM finding_observations
                              WHERE signature IN (SELECT value FROM json_each($signatures));
                              """;
        command.Parameters.AddWithValue(SignaturesParameter, JsonArray(signatures));
        var sources = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            sources.Add(reader.GetString(0));
        return sources;
    }

    /// <summary>Every lineage link with one of these signatures at either end, as (predecessor, successor).</summary>
    public async Task<IReadOnlyList<(string Predecessor, string Successor)>> ReadLineageForAsync(
        IReadOnlyCollection<string> signatures,
        CancellationToken cancellationToken)
    {
        var pairs = new List<(string Predecessor, string Successor)>();
        if (signatures.Count == 0)
            return pairs;

        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
                              SELECT predecessor_signature, successor_signature FROM finding_lineage
                              WHERE successor_signature IN (SELECT value FROM json_each($signatures))
                                 OR predecessor_signature IN (SELECT value FROM json_each($signatures))
                              ORDER BY successor_signature, predecessor_signature;
                              """;
        command.Parameters.AddWithValue(SignaturesParameter, JsonArray([.. signatures]));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            pairs.Add((reader.GetString(0), reader.GetString(1)));
        return pairs;
    }

    /// <summary>The links of these actions, by signature; an action with none is absent.</summary>
    public async Task<IReadOnlyDictionary<string, JiraLinkRow>> ReadJiraLinksAsync(
        IReadOnlyList<string> signatures,
        CancellationToken cancellationToken)
    {
        if (signatures.Count == 0)
            return new Dictionary<string, JiraLinkRow>(StringComparer.Ordinal);

        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = JiraLinkSelect + "WHERE signature IN (SELECT value FROM json_each($signatures));";
        command.Parameters.AddWithValue(SignaturesParameter, JsonArray(signatures));
        return (await ReadJiraLinksAsync(command, cancellationToken))
            .ToDictionary(link => link.Signature, StringComparer.Ordinal);
    }

    /// <summary>
    ///     The link each of these signatures follows, its own action's or, for a member, the action it is a member
    ///     of, in one read. A signature that follows none is absent.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, JiraLinkRow>> ReadFollowedJiraLinksAsync(
        IReadOnlyList<string> signatures,
        CancellationToken cancellationToken)
    {
        var followed = new Dictionary<string, JiraLinkRow>(StringComparer.Ordinal);
        if (signatures.Count == 0)
            return followed;

        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
                              SELECT s.value, l.signature, l.issue_key, l.project_key, l.state, l.category,
                                     l.assignee_display, l.done_at_ms, l.read_at_ms
                              FROM json_each($signatures) AS s
                              JOIN jira_links AS l ON l.signature = COALESCE(
                                (SELECT a.signature FROM finding_actions AS a WHERE a.signature = s.value),
                                (SELECT m.action_signature FROM action_members AS m WHERE m.member_signature = s.value));
                              """;
        command.Parameters.AddWithValue(SignaturesParameter, JsonArray(signatures));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            followed[reader.GetString(0)] = new JiraLinkRow(
                reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4),
                NullableString(reader, 5), NullableString(reader, 6),
                reader.IsDBNull(7) ? null : reader.GetInt64(7), reader.IsDBNull(8) ? null : reader.GetInt64(8));
        return followed;
    }

    /// <summary>
    ///     The linked actions of other signatures with the same <see cref="JiraRules.TwinKey" />, the oldest link
    ///     first: the tickets a take on <paramref name="signature" /> is offered to join.
    /// </summary>
    public async Task<IReadOnlyList<JiraLinkRow>> ReadLinkedTwinsAsync(
        string signature,
        CancellationToken cancellationToken)
    {
        if (JiraRules.TwinKey(signature) is not { } key)
            return [];

        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = JiraLinkSelect + """
                                               WHERE state = 'linked' AND signature <> $signature
                                                 AND instr(signature, ':') > 0
                                                 AND substr(signature, instr(signature, ':') + 1) = $key
                                               ORDER BY linked_at_ms, signature;
                                               """;
        command.Parameters.AddWithValue(SignatureParameter, signature);
        command.Parameters.AddWithValue("$key", key);
        return await ReadJiraLinksAsync(command, cancellationToken);
    }

    /// <summary>The detections of these signatures after <paramref name="afterDay" />, every source and ledger.</summary>
    public async Task<long> CountDetectionsAfterAsync(
        IReadOnlyList<string> signatures,
        int afterDay,
        CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
                              SELECT COALESCE(sum(detections), 0) FROM detection_counts
                              WHERE signature IN (SELECT value FROM json_each($signatures)) AND day > $after_day;
                              """;
        command.Parameters.AddWithValue(SignaturesParameter, JsonArray(signatures));
        command.Parameters.AddWithValue("$after_day", afterDay);
        return (long)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    // One statement in the caller's transaction; a null value binds as NULL.
    private static async Task<int> RunAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string sql,
        CancellationToken cancellationToken,
        params (string Name, object? Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
