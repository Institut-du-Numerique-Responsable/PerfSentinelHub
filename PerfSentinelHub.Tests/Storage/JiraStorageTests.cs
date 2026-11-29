using System.Reflection;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;
using PerfSentinelHub.Configuration;
using PerfSentinelHub.Storage;

namespace PerfSentinelHub.Tests.Storage;

public sealed class JiraStorageTests(HubApplicationFactory factory) : IClassFixture<HubApplicationFactory>
{
    private const long Day = 86_400_000;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private HubDatabase Database => factory.Database;

    [Fact]
    public async Task An_update_guarded_against_ticket_followers_writes_nothing_while_a_ticket_is_live()
    {
        foreach (var signature in new[] { "guard-pending", "guard-linked", "guard-broken" })
            await Database.CreateActionAsync(signature, ActionStatuses.Todo, null, null, "alice", 100, null, Token);
        // As a take does between the PATCH's checks and its write.
        await Database.TryReserveJiraLinkAsync("guard-pending", "bob", 150, Token);
        await Database.LinkExistingActionAsync("guard-linked", "OPS-1", "OPS", "bob", 150, Token);
        await Database.LinkExistingActionAsync("guard-broken", "OPS-2", "OPS", "bob", 150, Token);
        await Database.MarkJiraLinkBrokenAsync("guard-broken", "OPS-2", 150, Token);

        var pending = await Database.UpdateActionAsync("guard-pending", ActionStatuses.Done, null, false, null,
            "alice", 200, null, true, Token);
        var linked = await Database.UpdateActionAsync("guard-linked", ActionStatuses.Done, null, false, null,
            "alice", 200, null, true, Token);
        var broken = await Database.UpdateActionAsync("guard-broken", ActionStatuses.Done, null, false, null,
            "alice", 200, null, true, Token);

        Assert.Equal(ActionWriteOutcome.JiraPending, pending);
        Assert.Equal(ActionWriteOutcome.JiraLinked, linked);
        Assert.Equal(ActionWriteOutcome.Written, broken);
        var actions = await Database.ReadActionsAsync(["guard-pending", "guard-linked"], Token);
        Assert.All(actions, action => Assert.Equal((ActionStatuses.Todo, 1), (action.Status, action.Events.Count)));
    }

    [Fact]
    public async Task A_version_26_database_migrates_to_27_without_loss()
    {
        var path = Path.Combine(Path.GetTempPath(), $"perf-sentinel-hub-{Guid.NewGuid():N}.db");
        try
        {
            var options = Options.Create(new HubOptions { DatabasePath = path });
            var first = new HubDatabase(options, TimeProvider.System);
            await first.InitializeAsync(Token);
            await first.CreateActionAsync("kept", ActionStatuses.Todo, null, null, "alice", 100, null, Token);
            await using (var connection = new SqliteConnection($"Data Source={path};Pooling=False"))
            {
                await connection.OpenAsync(Token);
                await using var downgrade = connection.CreateCommand();
                downgrade.CommandText = LegacySchema.WithoutJira;
                await downgrade.ExecuteNonQueryAsync(Token);
            }

            var restarted = new HubDatabase(options, TimeProvider.System);
            await restarted.InitializeAsync(Token);

            Assert.Single(await restarted.ReadActionsAsync(["kept"], Token));
            await using var check = new SqliteConnection($"Data Source={path};Pooling=False");
            await check.OpenAsync(Token);
            await using var query = check.CreateCommand();
            query.CommandText = """
                                SELECT (SELECT count(*) FROM schema_migrations WHERE version = 27),
                                       (SELECT count(*) FROM sqlite_master WHERE name IN
                                         ('jira_routes', 'jira_links', 'action_members', 'jira_comments',
                                          'ux_action_members_member'));
                                """;
            await using var reader = await query.ExecuteReaderAsync(Token);
            Assert.True(await reader.ReadAsync(Token));
            Assert.Equal(1, reader.GetInt64(0));
            Assert.Equal(5, reader.GetInt64(1));
        }
        finally
        {
            TestPool.ClearFor(path);
            File.Delete(path);
            File.Delete($"{path}-shm");
            File.Delete($"{path}-wal");
        }
    }

    [Fact]
    public async Task A_reservation_succeeds_once_per_signature()
    {
        Assert.True(await Reserve("reserve-twice"));
        Assert.False(await Reserve("reserve-twice"));
    }

    [Fact]
    public async Task A_reservation_files_the_action_like_a_create_and_a_pending_link()
    {
        Assert.True(await Database.TryReserveJiraActionAsync("reserve-shape", ActionStatuses.InProgress,
            "alice@acme.com", "Alice Martin", "alice@acme.com", 100, null, Token));

        var action = Assert.Single(await Database.ReadActionsAsync(["reserve-shape"], Token));
        Assert.Equal(ActionStatuses.InProgress, action.Status);
        Assert.Equal("Alice Martin", action.OwnerDisplay);
        Assert.Equal(
            new StoredActionEvent(null, ActionStatuses.InProgress, "alice@acme.com", "Alice Martin",
                "alice@acme.com", 100),
            Assert.Single(action.Events));
        Assert.Equal(new JiraLinkRow("reserve-shape", "", "", "pending", null, null, null, null),
            await Database.ReadJiraLinkAsync("reserve-shape", Token));
    }

    [Fact]
    public async Task A_reservation_for_an_existing_action_changes_nothing()
    {
        await Database.CreateActionAsync("reserve-exists", ActionStatuses.Todo, null, null, "alice", 100, null, Token);

        Assert.False(await Reserve("reserve-exists"));

        Assert.Null(await Database.ReadJiraLinkAsync("reserve-exists", Token));
    }

    [Fact]
    public async Task Abandoning_a_reservation_leaves_no_action_and_no_event()
    {
        await Reserve("abandoned");

        await Database.AbandonJiraReservationAsync("abandoned", Token);

        Assert.Empty(await Database.ReadActionsAsync(["abandoned"], Token));
        Assert.Null(await Database.ReadJiraLinkAsync("abandoned", Token));
        Assert.Equal(0L, await ScalarAsync("SELECT count(*) FROM finding_action_events WHERE signature = 'abandoned'"));
    }

    [Fact]
    public async Task Abandoning_a_reservation_frees_the_members_attached_to_it()
    {
        await Reserve("abandoned-members");
        await Database.AttachActionMemberAsync("abandoned-members", "its-twin", "twin", "alice", 100, Token);

        await Database.AbandonJiraReservationAsync("abandoned-members", Token);

        Assert.Empty(await Database.ReadActionMembersAsync("abandoned-members", Token));
        Assert.Empty(await Database.ResolveActionSignaturesAsync(["its-twin"], Token));
    }

    [Fact]
    public async Task Abandoning_never_removes_a_completed_link_or_its_action()
    {
        await Reserve("completed");
        await Database.CompleteJiraLinkAsync("completed", "PAY-1", "PAY", "alice", 200, Token);

        await Database.AbandonJiraReservationAsync("completed", Token);

        Assert.Single(await Database.ReadActionsAsync(["completed"], Token));
        Assert.Equal(new JiraLinkRow("completed", "PAY-1", "PAY", "linked", null, null, null, null),
            await Database.ReadJiraLinkAsync("completed", Token));
    }

    [Fact]
    public async Task The_writes_after_a_Jira_call_wait_for_a_held_write_lock_instead_of_giving_up()
    {
        await Reserve("held-complete");
        await Reserve("held-abandon");
        // No public seam holds the write lock, and a request's write gives up after WriteGateWait (5 s).
        var writeGate = (SemaphoreSlim)typeof(HubDatabase)
            .GetField("_writeGate", BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(Database)!;
        await writeGate.WaitAsync(Token);
        Task complete;
        Task abandon;
        try
        {
            complete = Database.CompleteJiraLinkAsync("held-complete", "PAY-7", "PAY", "alice", 200, Token);
            abandon = Database.AbandonJiraReservationAsync("held-abandon", Token);
            await Task.Delay(TimeSpan.FromSeconds(5.5), Token);
            Assert.False(complete.IsCompleted);
            Assert.False(abandon.IsCompleted);
        }
        finally
        {
            writeGate.Release();
        }

        await Task.WhenAll(complete, abandon);
        Assert.Equal("PAY-7", (await Database.ReadJiraLinkAsync("held-complete", Token))!.IssueKey);
        Assert.Null(await Database.ReadJiraLinkAsync("held-abandon", Token));
        Assert.Empty(await Database.ReadActionsAsync(["held-abandon"], Token));
    }

    [Fact]
    public async Task Linking_an_existing_action_stores_a_linked_row()
    {
        await Database.CreateActionAsync("linked-late", ActionStatuses.Todo, null, null, "alice", 100, null, Token);

        await Database.LinkExistingActionAsync("linked-late", "PAY-2", "PAY", "bob", 300, Token);

        Assert.Equal(new JiraLinkRow("linked-late", "PAY-2", "PAY", "linked", null, null, null, null),
            await Database.ReadJiraLinkAsync("linked-late", Token));
    }

    [Fact]
    public async Task The_poll_keeps_a_done_link_for_30_days_and_never_a_broken_one()
    {
        const long now = 100 * Day;
        await LinkDoneAsync("done-29d", now - 29 * Day);
        await LinkDoneAsync("done-31d", now - 31 * Day);
        await LinkOpenAsync("open-ticket");
        await LinkOpenAsync("broken-ticket");
        await Database.MarkJiraLinkBrokenAsync("broken-ticket", "PAY-1", now, Token);

        var polled = (await Database.ReadJiraLinksToPollAsync(now, Token)).Select(link => link.Signature).ToList();

        Assert.Contains("done-29d", polled);
        Assert.DoesNotContain("done-31d", polled);
        Assert.Contains("open-ticket", polled);
        Assert.DoesNotContain("broken-ticket", polled);
    }

    [Fact]
    public async Task A_read_updates_the_link_and_logs_a_status_change_by_the_ticket()
    {
        await Database.CreateActionAsync("read-applied", ActionStatuses.Todo, "alice", null, "alice", 100, null, Token);
        await Database.LinkExistingActionAsync("read-applied", "PAY-3", "PAY", "alice", 150, Token);

        await Database.ApplyJiraReadAsync("read-applied", "PAY-3", "PAY-3", "indeterminate", "Bob Durand",
            ActionStatuses.InProgress, null, 200, Token);
        await Database.ApplyJiraReadAsync("read-applied", "PAY-3", "PAY-3", "indeterminate", "Bob Durand",
            ActionStatuses.InProgress, null, 250, Token);

        Assert.Equal(new JiraLinkRow("read-applied", "PAY-3", "PAY", "linked", "indeterminate", "Bob Durand", null, 250),
            await Database.ReadJiraLinkAsync("read-applied", Token));
        var action = Assert.Single(await Database.ReadActionsAsync(["read-applied"], Token));
        Assert.Equal(ActionStatuses.InProgress, action.Status);
        Assert.Equal(200, action.UpdatedAtMs);
        Assert.Equal(
            new StoredActionEvent(ActionStatuses.Todo, ActionStatuses.InProgress, "alice", null, "jira:PAY-3", 200),
            Assert.Single(action.Events, change => change.By == "jira:PAY-3"));
        Assert.Equal(2, action.Events.Count);
    }

    [Fact]
    public async Task A_read_that_ends_in_done_stamps_the_date_and_a_moved_ticket_keeps_its_new_key()
    {
        await Database.CreateActionAsync("read-done", ActionStatuses.InProgress, null, null, "alice", 100, null, Token);
        await Database.LinkExistingActionAsync("read-done", "PAY-4", "PAY", "alice", 150, Token);

        await Database.ApplyJiraReadAsync("read-done", "PAY-4", "OPS-9", "done", null, ActionStatuses.Done, 180, 200,
            Token);

        var link = await Database.ReadJiraLinkAsync("read-done", Token);
        Assert.Equal("OPS-9", link!.IssueKey);
        Assert.Equal("linked", link.State);
        Assert.Equal(180, link.DoneAtMs);
        var action = Assert.Single(await Database.ReadActionsAsync(["read-done"], Token));
        Assert.Equal(180, action.DoneAtMs);
        Assert.Equal("jira:OPS-9", action.Events[^1].By);
    }

    [Fact]
    public async Task A_verdict_posted_before_a_move_is_not_posted_again_under_the_new_key()
    {
        await Database.CreateActionAsync("read-moved", ActionStatuses.Done, null, null, "alice", 100, null, Token);
        await Database.LinkExistingActionAsync("read-moved", "PAY-8", "PAY", "alice", 150, Token);
        Assert.True(await Database.TryRecordJiraCommentAsync("read-moved", "PAY-8", "confirmed", 160, Token));

        await Database.ApplyJiraReadAsync("read-moved", "PAY-8", "OPS-8", "done", null, ActionStatuses.Done, 120, 200,
            Token);

        Assert.False(await Database.TryRecordJiraCommentAsync("read-moved", "OPS-8", "confirmed", 210, Token));
        Assert.Equal("OPS", (await Database.ReadJiraLinkAsync("read-moved", Token))!.ProjectKey);
    }

    [Fact]
    public async Task A_link_over_a_pending_reservation_or_a_linked_ticket_is_refused()
    {
        await Database.CreateActionAsync("link-race", ActionStatuses.Todo, null, null, "alice", 100, null, Token);
        Assert.True(await Database.TryReserveJiraLinkAsync("link-race", "bob", 110, Token));

        Assert.False(await Database.LinkExistingActionAsync("link-race", "PAY-9", "PAY", "alice", 120, Token));
        await Database.CompleteJiraLinkAsync("link-race", "PAY-10", "PAY", "bob", 130, Token);
        Assert.False(await Database.LinkExistingActionAsync("link-race", "PAY-9", "PAY", "alice", 140, Token));
        Assert.Equal("PAY-10", (await Database.ReadJiraLinkAsync("link-race", Token))!.IssueKey);
    }

    [Fact]
    public async Task A_read_of_a_key_the_link_left_meanwhile_is_dropped()
    {
        await Database.CreateActionAsync("read-relinked", ActionStatuses.Todo, null, null, "alice", 100, null, Token);
        await Database.LinkExistingActionAsync("read-relinked", "PAY-5", "PAY", "alice", 150, Token);
        await Database.RelinkJiraActionAsync("read-relinked", "PAY-6", "PAY", "alice", 160, Token);

        await Database.ApplyJiraReadAsync("read-relinked", "PAY-5", "PAY-5", "done", null, ActionStatuses.Done, 170,
            200, Token);

        Assert.Equal(new JiraLinkRow("read-relinked", "PAY-6", "PAY", "linked", null, null, null, null),
            await Database.ReadJiraLinkAsync("read-relinked", Token));
        Assert.Equal(ActionStatuses.Todo,
            Assert.Single(await Database.ReadActionsAsync(["read-relinked"], Token)).Status);
    }

    [Fact]
    public async Task A_stale_reservation_completed_before_the_mark_stays_linked()
    {
        await Reserve("stale-completed");
        await Database.CompleteJiraLinkAsync("stale-completed", "PAY-8", "PAY", "alice", 200, Token);

        await Database.MarkJiraLinkBrokenAsync("stale-completed", "", 300, Token);

        Assert.Equal("linked", (await Database.ReadJiraLinkAsync("stale-completed", Token))!.State);
    }

    [Fact]
    public async Task A_route_is_set_replaced_and_cleared()
    {
        await Database.SetJiraRouteAsync("route-svc", "PAY", "alice", 100, Token);
        await Database.SetJiraRouteAsync("route-svc", "OPS", "bob", 200, Token);
        await Database.SetJiraRouteAsync("route-other", "PAY", "bob", 200, Token);

        var routes = await Database.ReadJiraRoutesAsync(Token);
        Assert.Equal("OPS", routes["route-svc"]);
        Assert.Equal("PAY", routes["route-other"]);

        await Database.SetJiraRouteAsync("route-svc", null, "bob", 300, Token);

        routes = await Database.ReadJiraRoutesAsync(Token);
        Assert.False(routes.ContainsKey("route-svc"));
        Assert.True(routes.ContainsKey("route-other"));
    }

    [Fact]
    public async Task Only_pending_links_older_than_the_instant_are_stale()
    {
        await Reserve("stale-old", 100);
        await Reserve("stale-fresh", 900);
        await LinkOpenAsync("stale-linked");

        var stale = (await Database.ReadStalePendingJiraLinksAsync(500, Token)).Select(link => link.Signature).ToList();

        Assert.Contains("stale-old", stale);
        Assert.DoesNotContain("stale-fresh", stale);
        Assert.DoesNotContain("stale-linked", stale);
    }

    [Fact]
    public async Task A_verdict_comment_is_recorded_once_per_signature_ticket_and_verdict()
    {
        Assert.True(await Database.TryRecordJiraCommentAsync("comment-sig", "PAY-5", "confirmed", 100, Token));
        Assert.False(await Database.TryRecordJiraCommentAsync("comment-sig", "PAY-5", "confirmed", 200, Token));
        Assert.True(await Database.TryRecordJiraCommentAsync("comment-sig", "PAY-5", "contradicted", 200, Token));
        Assert.True(await Database.TryRecordJiraCommentAsync("comment-sig", "PAY-6", "confirmed", 200, Token));
    }

    [Fact]
    public async Task A_member_belongs_to_one_action_and_a_second_attach_is_ignored()
    {
        await Database.AttachActionMemberAsync("member-a", "member-x", "twin", "alice", 100, Token);
        await Database.AttachActionMemberAsync("member-a", "member-x", "twin", "alice", 150, Token);
        await Database.AttachActionMemberAsync("member-b", "member-x", "lineage", "jira-sync", 200, Token);
        await Database.AttachActionMemberAsync("member-a", "member-y", "lineage", "jira-sync", 200, Token);

        Assert.Equal(["member-x", "member-y"], await Database.ReadActionMembersAsync("member-a", Token));
        Assert.Empty(await Database.ReadActionMembersAsync("member-b", Token));
    }

    [Fact]
    public async Task An_attach_says_whether_it_attached()
    {
        await Database.CreateActionAsync("attach-own", ActionStatuses.Todo, null, null, "alice", 100, null, Token);

        Assert.True(await Database.AttachActionMemberAsync("attach-a", "attach-x", "twin", "alice", 100, Token));
        Assert.False(await Database.AttachActionMemberAsync("attach-a", "attach-x", "twin", "alice", 150, Token));
        Assert.False(await Database.AttachActionMemberAsync("attach-b", "attach-x", "twin", "alice", 150, Token));
        Assert.False(await Database.AttachActionMemberAsync("attach-a", "attach-own", "twin", "alice", 150, Token));
    }

    [Fact]
    public async Task A_signature_resolves_to_its_own_action_or_the_one_it_is_a_member_of()
    {
        await Database.CreateActionAsync("resolve-parent", ActionStatuses.Todo, null, null, "alice", 100, null, Token);
        await Database.AttachActionMemberAsync("resolve-parent", "resolve-member", "twin", "alice", 100, Token);

        var resolved = await Database.ResolveActionSignaturesAsync(
            ["resolve-parent", "resolve-member", "resolve-unknown"], Token);

        Assert.Equal("resolve-parent", resolved["resolve-parent"]);
        Assert.Equal("resolve-parent", resolved["resolve-member"]);
        Assert.False(resolved.ContainsKey("resolve-unknown"));
    }

    [Fact]
    public async Task The_lineage_read_returns_the_pairs_touching_the_given_signatures()
    {
        await using (var connection = await Database.OpenConnectionAsync(Token))
        await using (var seed = connection.CreateCommand())
        {
            seed.CommandText = """
                               INSERT INTO findings(
                                 signature, service, finding_type, severity, endpoint,
                                 template_hash, sample_trace_id, first_seen_ms, last_seen_ms,
                                 max_confidence, max_confidence_rank)
                               VALUES ('lineage-successor', 'order-service', 'n_plus_one_sql', 'warning',
                                 'GET /orders', 'hash-b', 'trace', 500, 900, 'daemon_staging', 2),
                                 ('lineage-other', 'order-service', 'n_plus_one_sql', 'warning',
                                 'GET /other', 'hash-c', 'trace', 500, 900, 'daemon_staging', 2);
                               INSERT INTO finding_lineage(
                                 successor_signature, predecessor_signature, predecessor_first_seen_ms,
                                 origin_first_seen_ms, depth, linked_at_ms, method)
                               VALUES ('lineage-successor', 'lineage-predecessor', 100, 100, 1, 500, 'endpoint_template'),
                                 ('lineage-other', 'lineage-unrelated', 100, 100, 1, 500, 'endpoint_template');
                               """;
            await seed.ExecuteNonQueryAsync(Token);
        }

        Assert.Equal(
            [("lineage-predecessor", "lineage-successor")],
            await Database.ReadLineageForAsync(["lineage-predecessor"], Token));
        Assert.Equal(
            [("lineage-predecessor", "lineage-successor")],
            await Database.ReadLineageForAsync(["lineage-successor"], Token));
        Assert.Empty(await Database.ReadLineageForAsync([], Token));
    }

    [Fact]
    public async Task A_member_of_an_action_is_never_given_one_of_its_own()
    {
        await Database.CreateActionAsync("member-race-action", ActionStatuses.Todo, null, null, "alice", 100, null,
            Token);
        await Database.AttachActionMemberAsync("member-race-action", "member-race-twin", "twin", "alice", 100, Token);

        Assert.False(await Reserve("member-race-twin"));
        Assert.Equal(ActionWriteOutcome.Exists,
            await Database.CreateActionAsync("member-race-twin", ActionStatuses.Todo, null, null, "alice", 100, null,
                Token));
        Assert.Empty(await Database.ReadActionsAsync(["member-race-twin"], Token));
        Assert.Null(await Database.ReadJiraLinkAsync("member-race-twin", Token));
    }

    [Fact]
    public async Task A_finding_with_an_action_of_its_own_is_never_attached_to_another()
    {
        await Database.CreateActionAsync("own-race-action", ActionStatuses.Todo, null, null, "alice", 100, null,
            Token);
        Assert.True(await Reserve("own-race-twin"));

        await Database.AttachActionMemberAsync("own-race-action", "own-race-twin", "twin", "alice", 100, Token);

        Assert.Empty(await Database.ReadActionMembersAsync("own-race-action", Token));
    }

    private Task<bool> Reserve(string signature, long nowMs = 100)
    {
        return Database.TryReserveJiraActionAsync(signature, ActionStatuses.Todo, null, null, "alice", nowMs, null,
            Token);
    }

    private async Task LinkOpenAsync(string signature)
    {
        await Database.CreateActionAsync(signature, ActionStatuses.Todo, null, null, "alice", 100, null, Token);
        await Database.LinkExistingActionAsync(signature, "PAY-1", "PAY", "alice", 100, Token);
    }

    private async Task LinkDoneAsync(string signature, long doneAtMs)
    {
        await LinkOpenAsync(signature);
        await Database.ApplyJiraReadAsync(signature, "PAY-1", "PAY-1", "done", null, ActionStatuses.Done, doneAtMs,
            doneAtMs, Token);
    }

    private async Task<long> ScalarAsync(string sql)
    {
        await using var connection = await Database.OpenConnectionAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return (long)(await command.ExecuteScalarAsync(Token))!;
    }
}
