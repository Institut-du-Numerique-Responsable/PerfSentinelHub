using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using PerfSentinelHub.Collection;
using PerfSentinelHub.Configuration;
using PerfSentinelHub.Jira;
using PerfSentinelHub.Storage;

namespace PerfSentinelHub.Tests.Jira;

/// <summary>One pass of the sync against a Jira behind the client contract, on a database of its own.</summary>
public sealed class JiraSyncPassTests : IAsyncLifetime
{
    private const long DayMs = 86_400_000;

    // Noon on day 100: a ticket done on day 90 counts from day 92 with the grace of two days.
    private const long NowMs = 100 * DayMs + DayMs / 2;

    private readonly FakeTimeProvider _clock = new(DateTimeOffset.FromUnixTimeMilliseconds(NowMs));
    private readonly JiraHealth _health = new();
    private readonly FakeJiraClient _jira = new();
    private readonly ListLogger<JiraSyncPass> _logger = new();

    private readonly HubOptions _options;

    private readonly string _path =
        Path.Combine(Path.GetTempPath(), $"perf-sentinel-hub-jira-sync-{Guid.NewGuid():N}.db");

    private HubDatabase _database = null!;

    public JiraSyncPassTests()
    {
        _options = new HubOptions
        {
            DatabasePath = _path,
            Jira = new JiraOptions
            {
                Flavor = JiraFlavor.Cloud,
                BaseUrl = new Uri("https://example.atlassian.net"),
                User = "bot@example.com",
                Token = "token"
            }
        };
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _database = new HubDatabase(Options.Create(_options), _clock);
        await _database.InitializeAsync(Token);
    }

    public ValueTask DisposeAsync()
    {
        TestPool.ClearFor(_path);
        File.Delete(_path);
        File.Delete($"{_path}-shm");
        File.Delete($"{_path}-wal");
        return ValueTask.CompletedTask;
    }

    // ------------------------------------------------------------ categories

    [Fact]
    public async Task An_indeterminate_ticket_moves_its_action_in_progress_by_the_ticket()
    {
        await LinkAsync("n_plus_one_sql:order-svc:a", "OPS-1");
        _jira.Issues["OPS-1"] = new JiraIssueState("OPS-1", "indeterminate", "Bob Durand", null, null);

        await PassAsync();

        var action = await ActionAsync("n_plus_one_sql:order-svc:a");
        Assert.Equal(ActionStatuses.InProgress, action.Status);
        Assert.Equal("jira:OPS-1", action.Events[^1].By);
        Assert.Equal("Bob Durand", (await _database.ReadJiraLinkAsync("n_plus_one_sql:order-svc:a", Token))!
            .AssigneeDisplay);
    }

    [Fact]
    public async Task A_done_ticket_dates_its_action_at_the_category_change()
    {
        await LinkAsync("n_plus_one_sql:order-svc:a", "OPS-1");
        _jira.Issues["OPS-1"] = new JiraIssueState("OPS-1", "done", null, 97 * DayMs, 96 * DayMs);

        await PassAsync();

        var action = await ActionAsync("n_plus_one_sql:order-svc:a");
        Assert.Equal(ActionStatuses.Done, action.Status);
        Assert.Equal(97 * DayMs, action.DoneAtMs);
    }

    // ------------------------------------------------------------ moved and missing tickets

    [Fact]
    public async Task A_ticket_the_batch_answers_under_a_new_key_keeps_its_link_under_that_key()
    {
        await LinkAsync("n_plus_one_sql:order-svc:a", "OPS-1");
        _jira.Issues["OPS-1"] = new JiraIssueState("NEW-7", "indeterminate", null, null, null);

        await PassAsync();

        var link = await _database.ReadJiraLinkAsync("n_plus_one_sql:order-svc:a", Token);
        Assert.Equal("NEW-7", link!.IssueKey);
        Assert.Equal("linked", link.State);
        Assert.Equal("jira:NEW-7", (await ActionAsync("n_plus_one_sql:order-svc:a")).Events[^1].By);
    }

    [Fact]
    public async Task A_ticket_Jira_no_longer_knows_breaks_its_link_and_leaves_the_status()
    {
        await LinkAsync("n_plus_one_sql:order-svc:a", "OPS-404");

        await PassAsync();

        // A PATCH is refused on a linked action only, so a broken one is edited by hand again.
        Assert.Equal("broken", (await _database.ReadJiraLinkAsync("n_plus_one_sql:order-svc:a", Token))!.State);
        Assert.Equal(ActionStatuses.Todo, (await ActionAsync("n_plus_one_sql:order-svc:a")).Status);
    }

    [Fact]
    public async Task A_batch_refused_over_a_deleted_key_falls_back_to_one_read_per_key()
    {
        _jira.RejectUnknownKeys = true;
        await LinkAsync("n_plus_one_sql:order-svc:a", "OPS-1");
        await LinkAsync("n_plus_one_sql:order-svc:b", "OPS-404");
        _jira.Issues["OPS-1"] = new JiraIssueState("OPS-1", "indeterminate", null, null, null);

        await PassAsync();

        Assert.Equal(ActionStatuses.InProgress, (await ActionAsync("n_plus_one_sql:order-svc:a")).Status);
        Assert.Equal("linked", (await _database.ReadJiraLinkAsync("n_plus_one_sql:order-svc:a", Token))!.State);
        Assert.Equal("broken", (await _database.ReadJiraLinkAsync("n_plus_one_sql:order-svc:b", Token))!.State);
    }

    [Fact]
    public async Task A_reservation_Jira_never_answered_breaks_after_ten_minutes()
    {
        await _database.TryReserveJiraActionAsync("n_plus_one_sql:order-svc:old", ActionStatuses.Todo, null, null,
            "alice", NowMs - TimeSpan.FromMinutes(11).Ticks / TimeSpan.TicksPerMillisecond, null, Token);
        await _database.TryReserveJiraActionAsync("n_plus_one_sql:order-svc:fresh", ActionStatuses.Todo, null, null,
            "alice", NowMs - TimeSpan.FromMinutes(5).Ticks / TimeSpan.TicksPerMillisecond, null, Token);

        await PassAsync();

        Assert.Equal("broken", (await _database.ReadJiraLinkAsync("n_plus_one_sql:order-svc:old", Token))!.State);
        Assert.Equal("pending", (await _database.ReadJiraLinkAsync("n_plus_one_sql:order-svc:fresh", Token))!.State);
    }

    // ------------------------------------------------------------ health

    [Fact]
    public async Task An_expired_token_changes_nothing_and_warns_once_until_Jira_answers_again()
    {
        await LinkAsync("n_plus_one_sql:order-svc:a", "OPS-1");
        _jira.Issues["OPS-1"] = new JiraIssueState("OPS-1", "done", null, 97 * DayMs, null);
        _jira.ReadFailure = JiraFailure.Unauthorized;

        await PassAsync();
        await PassAsync();

        var action = await ActionAsync("n_plus_one_sql:order-svc:a");
        Assert.Equal(ActionStatuses.Todo, action.Status);
        Assert.Null((await _database.ReadJiraLinkAsync("n_plus_one_sql:order-svc:a", Token))!.ReadAtMs);
        Assert.Equal("jira_unauthorized", _health.LastError);
        Assert.Null(_health.LastSuccessAtMs);
        Assert.Single(_logger.Warnings);

        _jira.ReadFailure = null;
        await PassAsync();

        Assert.Null(_health.LastError);
        Assert.Equal(NowMs, _health.LastSuccessAtMs);
        Assert.Single(_logger.Warnings);
        Assert.Equal(ActionStatuses.Done, (await ActionAsync("n_plus_one_sql:order-svc:a")).Status);
    }

    [Fact]
    public async Task A_rate_limited_read_changes_nothing_and_warns_once()
    {
        await LinkAsync("n_plus_one_sql:order-svc:a", "OPS-1");
        _jira.Issues["OPS-1"] = new JiraIssueState("OPS-1", "done", null, 97 * DayMs, null);
        _jira.ReadFailure = JiraFailure.RateLimited;

        await PassAsync();
        await PassAsync();

        Assert.Equal(ActionStatuses.Todo, (await ActionAsync("n_plus_one_sql:order-svc:a")).Status);
        Assert.Null((await _database.ReadJiraLinkAsync("n_plus_one_sql:order-svc:a", Token))!.ReadAtMs);
        Assert.Equal("jira_rate_limited", _health.LastError);
        Assert.Single(_logger.Warnings);
    }

    // ------------------------------------------------------------ comments

    [Fact]
    public async Task A_contradicted_verdict_is_commented_once()
    {
        await LinkDoneAsync("n_plus_one_sql:order-svc:a", "OPS-1");
        await DetectAsync("n_plus_one_sql:order-svc:a", 95, 3);

        await PassAsync();
        await PassAsync();

        var (key, body) = Assert.Single(_jira.Comments);
        Assert.Equal("OPS-1", key);
        Assert.StartsWith("Still detected on ", Flatten(body), StringComparison.Ordinal);
        Assert.Contains("3 times", Flatten(body), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_comment_Jira_refused_is_posted_at_the_next_pass()
    {
        await LinkDoneAsync("n_plus_one_sql:order-svc:a", "OPS-1");
        await DetectAsync("n_plus_one_sql:order-svc:a", 95, 3);
        _jira.CommentFailure = JiraFailure.Rejected;

        await PassAsync();
        Assert.Empty(_jira.Comments);

        _jira.CommentFailure = null;
        await PassAsync();

        Assert.Single(_jira.Comments);
    }

    [Fact]
    public async Task A_rate_limited_comment_stops_the_pass_and_is_posted_at_the_next()
    {
        await LinkDoneAsync("n_plus_one_sql:order-svc:a", "OPS-1");
        await DetectAsync("n_plus_one_sql:order-svc:a", 95, 3);
        _jira.CommentFailure = JiraFailure.RateLimited;

        await PassAsync();
        Assert.Empty(_jira.Comments);
        Assert.Equal("jira_rate_limited", _health.LastError);

        _jira.CommentFailure = null;
        await PassAsync();

        Assert.Single(_jira.Comments);
        Assert.Null(_health.LastError);
    }

    [Fact]
    public async Task A_contradiction_seen_only_as_observations_counts_its_days()
    {
        await LinkDoneAsync("n_plus_one_sql:order-svc:a", "OPS-1");
        await ObserveAsync("n_plus_one_sql:order-svc:a", 95);
        await ObserveAsync("n_plus_one_sql:order-svc:a", 96);

        await PassAsync();

        var body = Flatten(Assert.Single(_jira.Comments).Body);
        Assert.StartsWith("Still detected on ", body, StringComparison.Ordinal);
        Assert.Contains("2 times", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_comment_the_account_may_not_post_warns_once_and_keeps_the_failure()
    {
        await LinkDoneAsync("n_plus_one_sql:order-svc:a", "OPS-1");
        await DetectAsync("n_plus_one_sql:order-svc:a", 95, 3);
        _jira.CommentFailure = JiraFailure.Forbidden;

        await PassAsync();
        await PassAsync();

        Assert.Single(_logger.Warnings);
        Assert.Equal("jira_forbidden", _health.LastError);
        Assert.Empty(_jira.Comments);
    }

    [Fact]
    public async Task A_post_that_throws_is_posted_at_the_next_pass()
    {
        await LinkDoneAsync("n_plus_one_sql:order-svc:a", "OPS-1");
        await DetectAsync("n_plus_one_sql:order-svc:a", 95, 3);
        _jira.CommentException = new OperationCanceledException();

        await Assert.ThrowsAsync<OperationCanceledException>(PassAsync);

        _jira.CommentException = null;
        await PassAsync();

        Assert.Single(_jira.Comments);
    }

    [Fact]
    public async Task A_detection_during_the_grace_posts_nothing()
    {
        await LinkDoneAsync("n_plus_one_sql:order-svc:a", "OPS-1");
        await DetectAsync("n_plus_one_sql:order-svc:a", 91, 2);

        await PassAsync();

        Assert.Empty(_jira.Comments);
    }

    // ------------------------------------------------------------ members

    [Fact]
    public async Task A_twin_seen_after_the_link_joins_the_action_and_its_detections_count()
    {
        await LinkDoneAsync("n_plus_one_sql:order-svc:a", "OPS-1");
        await SeedAsync("redundant_sql:order-svc:a");
        await DetectAsync("redundant_sql:order-svc:a", 95, 1);

        await PassAsync();

        Assert.Equal(["redundant_sql:order-svc:a"],
            await _database.ReadActionMembersAsync("n_plus_one_sql:order-svc:a", Token));
        Assert.Equal("twin", await MemberColumnAsync("redundant_sql:order-svc:a", "reason"));
        Assert.Equal(JiraSync.Identity, await MemberColumnAsync("redundant_sql:order-svc:a", "attached_by"));
        Assert.StartsWith("Still detected on ", Flatten(Assert.Single(_jira.Comments).Body),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_lineage_successor_joins_the_action_and_its_detections_count()
    {
        await LinkDoneAsync("n_plus_one_sql:order-svc:a", "OPS-1");
        await SeedAsync("n_plus_one_sql:order-svc:a2");
        await LineageAsync("n_plus_one_sql:order-svc:a", "n_plus_one_sql:order-svc:a2");
        await DetectAsync("n_plus_one_sql:order-svc:a2", 95, 1);

        await PassAsync();

        Assert.Equal(["n_plus_one_sql:order-svc:a2"],
            await _database.ReadActionMembersAsync("n_plus_one_sql:order-svc:a", Token));
        Assert.Equal("lineage", await MemberColumnAsync("n_plus_one_sql:order-svc:a2", "reason"));
        Assert.Single(_jira.Comments);
    }

    [Fact]
    public async Task A_twin_with_an_action_of_its_own_stays_apart()
    {
        await LinkDoneAsync("n_plus_one_sql:order-svc:a", "OPS-1");
        await SeedAsync("redundant_sql:order-svc:a");
        await _database.CreateActionAsync("redundant_sql:order-svc:a", ActionStatuses.Todo, null, null, "alice",
            NowMs, null, Token);

        await PassAsync();

        Assert.Empty(await _database.ReadActionMembersAsync("n_plus_one_sql:order-svc:a", Token));
    }

    [Fact]
    public async Task A_twin_or_successor_seen_before_the_link_stays_apart()
    {
        // Seen on day 70, before the link of day 80: a take on them offers the ticket instead.
        await SeedAsync("redundant_sql:order-svc:a", 70 * DayMs);
        await SeedAsync("n_plus_one_sql:order-svc:a2", 70 * DayMs);
        await LinkDoneAsync("n_plus_one_sql:order-svc:a", "OPS-1");
        await LineageAsync("n_plus_one_sql:order-svc:a", "n_plus_one_sql:order-svc:a2");

        await PassAsync();

        Assert.Empty(await _database.ReadActionMembersAsync("n_plus_one_sql:order-svc:a", Token));
    }

    // ------------------------------------------------------------ reopen window

    [Fact]
    public async Task A_ticket_done_31_days_ago_is_no_longer_read()
    {
        await LinkAsync("n_plus_one_sql:order-svc:a", "OPS-1");
        await _database.ApplyJiraReadAsync("n_plus_one_sql:order-svc:a", "OPS-1", "OPS-1", "done", null,
            ActionStatuses.Done, NowMs - 31 * DayMs, NowMs - 31 * DayMs, Token);
        _jira.Issues["OPS-1"] = new JiraIssueState("OPS-1", "indeterminate", null, null, null);

        await PassAsync();

        Assert.Empty(_jira.Batches);
        Assert.Equal(ActionStatuses.Done, (await ActionAsync("n_plus_one_sql:order-svc:a")).Status);
    }

    // ------------------------------------------------------------ helpers

    private Task PassAsync()
    {
        return new JiraSyncPass(_database, _jira, Options.Create(_options), _clock, _health, _logger)
            .RunAsync(Token);
    }

    // First seen on day 80 and a half by default, after the link LinkAsync dates day 80.
    private async Task SeedAsync(string signature, long seenAtMs = NowMs - 20 * DayMs)
    {
        await _database.UpsertBatchAsync(
            new SourceSnapshot("test", "Test", "test", "0.26.2"),
            FindingJson.Batch(FindingJson.Envelope(signature, signature[..signature.IndexOf(':')],
                storedAtMs: seenAtMs)),
            seenAtMs,
            Token);
    }

    private async Task LinkAsync(string signature, string issueKey)
    {
        await SeedAsync(signature);
        await _database.CreateActionAsync(signature, ActionStatuses.Todo, null, null, "alice", 80 * DayMs, null,
            Token);
        await _database.LinkExistingActionAsync(signature, issueKey, issueKey[..issueKey.IndexOf('-')], "alice",
            80 * DayMs, Token);
    }

    // Done in Jira on day 90, which the pass reads back as it is.
    private async Task LinkDoneAsync(string signature, string issueKey)
    {
        await LinkAsync(signature, issueKey);
        _jira.Issues[issueKey] = new JiraIssueState(issueKey, "done", null, 90 * DayMs, null);
    }

    private async Task<StoredAction> ActionAsync(string signature)
    {
        return Assert.Single(await _database.ReadActionsAsync([signature], Token));
    }

    private async Task DetectAsync(string signature, int day, long detections)
    {
        await ExecuteAsync("""
                           INSERT INTO detection_counts(signature, source_id, ledger_id, day, detections)
                           VALUES ($signature, 'test', 'ledger', $day, $detections);
                           """, ("$signature", signature), ("$day", day), ("$detections", detections));
    }

    private async Task ObserveAsync(string signature, int day)
    {
        await ExecuteAsync("""
                           INSERT INTO finding_observations(signature, source_id, day, severity, severity_rank)
                           VALUES ($signature, 'test', $day, 'warning', 1);
                           """, ("$signature", signature), ("$day", day));
    }

    private async Task LineageAsync(string predecessor, string successor)
    {
        await ExecuteAsync("""
                           INSERT INTO finding_lineage(
                             successor_signature, predecessor_signature, predecessor_first_seen_ms,
                             origin_first_seen_ms, depth, linked_at_ms, method)
                           VALUES ($successor, $predecessor, 0, 0, 1, 0, 'template');
                           """, ("$successor", successor), ("$predecessor", predecessor));
    }

    private async Task<string> MemberColumnAsync(string member, string column)
    {
        await using var connection = await _database.OpenConnectionAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {column} FROM action_members WHERE member_signature = $member;";
        command.Parameters.AddWithValue("$member", member);
        return (string)(await command.ExecuteScalarAsync(Token))!;
    }

    private async Task ExecuteAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = await _database.OpenConnectionAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value);
        await command.ExecuteNonQueryAsync(Token);
    }

    private static string Flatten(JiraText text)
    {
        return string.Join("\n", text.Blocks.OfType<JiraParagraph>()
            .Select(paragraph => string.Concat(paragraph.Spans.Select(span => span.Text))));
    }
}
