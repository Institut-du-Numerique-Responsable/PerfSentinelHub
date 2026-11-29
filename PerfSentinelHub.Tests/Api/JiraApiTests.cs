using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using PerfSentinelHub.Configuration;
using PerfSentinelHub.Jira;
using PerfSentinelHub.Storage;

namespace PerfSentinelHub.Tests.Api;

/// <summary>
///     The Jira gestures of POST /api/actions/jira, the routes and the assignable search, over a fake Jira.
///     Access is off, so every caller is an admin named by the proxy header; AccessRoutesTests owns the roles.
/// </summary>
public sealed class JiraApiTests(HubApplicationFactory factory) : IClassFixture<HubApplicationFactory>, IAsyncLifetime
{
    // The factory's clock, fixed.
    private const long NowMs = 10_000;
    private const string Path = "/api/actions/jira";
    private const long DayMs = 86_400_000;

    private readonly FakeJiraClient _jira = new();
    private HttpClient _client = null!;
    private WebApplicationFactory<Program> _scoped = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync()
    {
        _scoped = WithJira(AckRelayApiTests.Scoped(factory, true, TimeSpan.FromSeconds(10)), _jira);
        _client = _scoped.CreateClient();
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _scoped.DisposeAsync();
    }

    // ------------------------------------------------------------ take and assign

    [Fact]
    public async Task Take_creates_the_ticket_in_the_project_of_the_routed_service()
    {
        var signature = await SeedAsync("n_plus_one_sql", "routed", "pay-svc");
        await factory.Database.SetJiraRouteAsync("pay-svc", "PAY", "alice", NowMs, Token);

        using var response = await SendAsync(Body(signature, "take"));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var draft = Assert.Single(_jira.Created);
        Assert.Equal("PAY", draft.ProjectKey);
        var body = await JsonOf(response);
        Assert.Equal("in_progress", body["status"]!.GetValue<string>());
        Assert.Equal("alice", body["owner"]!.GetValue<string>());
        var jira = body["jira"]!;
        Assert.Equal("PAY-101", jira["issue_key"]!.GetValue<string>());
        Assert.Equal("https://acme.atlassian.net/browse/PAY-101", jira["url"]!.GetValue<string>());
        Assert.Equal("linked", jira["state"]!.GetValue<string>());
        Assert.Equal(new JiraLinkRow(signature, "PAY-101", "PAY", "linked", null, null, null, null),
            await factory.Database.ReadJiraLinkAsync(signature, Token));
    }

    [Fact]
    public async Task Take_without_a_route_goes_to_the_default_project()
    {
        var signature = await SeedAsync("n_plus_one_sql", "unrouted");

        using var response = await SendAsync(Body(signature, "take"));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("OPS", Assert.Single(_jira.Created).ProjectKey);
        Assert.Contains("Taken from Perf Sentinel Hub by alice",
            Flatten(Assert.Single(_jira.Created).Description), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Assign_to_the_project_of_the_body_files_a_todo_for_that_person()
    {
        var signature = await SeedAsync("n_plus_one_sql", "assigned", "pay-svc");
        await factory.Database.SetJiraRouteAsync("pay-svc", "PAY", "alice", NowMs, Token);

        using var response = await SendAsync(Body(signature, "assign", project: "WEB", assignee: "acc-42"));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var draft = Assert.Single(_jira.Created);
        Assert.Equal(("WEB", "acc-42"), (draft.ProjectKey, draft.AssigneeId));
        Assert.Equal("todo", (await JsonOf(response))["status"]!.GetValue<string>());
    }

    [Fact]
    public async Task Two_simultaneous_takes_create_one_ticket_and_the_second_is_a_409_before_Jira()
    {
        var signature = await SeedAsync("n_plus_one_sql", "double-click");
        _jira.CreateGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var first = SendAsync(Body(signature, "take"));
        await WaitUntilAsync(() => !_jira.Created.IsEmpty);
        using var second = await SendAsync(Body(signature, "take"));
        _jira.CreateGate.SetResult();
        using var firstResponse = await first;

        // The first take's action exists by then, with its ticket being created.
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal("jira_link_pending", (await JsonOf(second))["code"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.Created, firstResponse.StatusCode);
        Assert.Single(_jira.Created);
    }

    // ------------------------------------------------------------ an action that exists

    [Fact]
    public async Task Take_on_an_action_with_no_ticket_opens_one_keeps_its_status_and_names_the_caller()
    {
        var signature = await SeedAsync("n_plus_one_sql", "existing-take");
        await factory.Database.CreateActionAsync(signature, ActionStatuses.Todo, "bob", null, "bob", NowMs, null,
            Token);

        using var response = await SendAsync(Body(signature, "take", assignee: "acc-1"));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await JsonOf(response);
        Assert.Equal("todo", body["status"]!.GetValue<string>());
        Assert.Equal("alice", body["owner"]!.GetValue<string>());
        Assert.Equal("OPS-101", body["jira"]!["issue_key"]!.GetValue<string>());
        Assert.Equal(("OPS", "acc-1"), (Assert.Single(_jira.Created).ProjectKey, _jira.Created.Single().AssigneeId));
        Assert.Equal("linked", (await factory.Database.ReadJiraLinkAsync(signature, Token))!.State);
    }

    [Fact]
    public async Task Assign_on_an_action_whose_ticket_broke_opens_a_new_one_and_keeps_its_owner()
    {
        var signature = await SeedAsync("n_plus_one_sql", "existing-broken");
        await factory.Database.CreateActionAsync(signature, ActionStatuses.InProgress, "bob", null, "bob", NowMs,
            null, Token);
        await factory.Database.LinkExistingActionAsync(signature, "OPS-5", "OPS", "bob", NowMs, Token);
        await factory.Database.MarkJiraLinkBrokenAsync(signature, "OPS-5", NowMs, Token);

        using var response = await SendAsync(Body(signature, "assign", assignee: "acc-42"));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await JsonOf(response);
        Assert.Equal(("in_progress", "bob"), (body["status"]!.GetValue<string>(), body["owner"]!.GetValue<string>()));
        Assert.Equal(new JiraLinkRow(signature, "OPS-101", "OPS", "linked", null, null, null, null),
            await factory.Database.ReadJiraLinkAsync(signature, Token));
    }

    [Fact]
    public async Task A_ticket_for_an_existing_action_is_refused_when_done_linked_or_pending_before_Jira()
    {
        var done = await SeedAsync("n_plus_one_sql", "existing-done");
        var linked = await SeedAsync("n_plus_one_sql", "existing-linked");
        var pending = await SeedAsync("n_plus_one_sql", "existing-pending");
        await factory.Database.CreateActionAsync(done, ActionStatuses.Done, null, null, "bob", NowMs, null, Token);
        await factory.Database.CreateActionAsync(linked, ActionStatuses.Todo, null, null, "bob", NowMs, null, Token);
        await factory.Database.LinkExistingActionAsync(linked, "OPS-5", "OPS", "bob", NowMs, Token);
        await factory.Database.TryReserveJiraActionAsync(pending, ActionStatuses.Todo, null, null, "bob", NowMs,
            null, Token);

        using var onDone = await SendAsync(Body(done, "take"));
        using var onLinked = await SendAsync(Body(linked, "assign"));
        using var onPending = await SendAsync(Body(pending, "take"));

        Assert.Equal("action_done", (await JsonOf(onDone))["code"]!.GetValue<string>());
        Assert.Equal("action_linked", (await JsonOf(onLinked))["code"]!.GetValue<string>());
        Assert.Equal("jira_link_pending", (await JsonOf(onPending))["code"]!.GetValue<string>());
        Assert.All([onDone, onLinked, onPending], answer => Assert.Equal(HttpStatusCode.Conflict, answer.StatusCode));
        Assert.Equal(0, _jira.Calls);
    }

    [Fact]
    public async Task Two_simultaneous_takes_of_an_existing_action_create_one_ticket()
    {
        var signature = await SeedAsync("n_plus_one_sql", "existing-double");
        await factory.Database.CreateActionAsync(signature, ActionStatuses.Todo, null, null, "bob", NowMs, null,
            Token);
        _jira.CreateGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var first = SendAsync(Body(signature, "take"));
        await WaitUntilAsync(() => !_jira.Created.IsEmpty);
        using var second = await SendAsync(Body(signature, "take"));
        _jira.CreateGate.SetResult();
        using var firstResponse = await first;

        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal("jira_link_pending", (await JsonOf(second))["code"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.Created, firstResponse.StatusCode);
        Assert.Single(_jira.Created);
    }

    [Fact]
    public async Task A_refused_ticket_gives_an_existing_action_back_its_link_and_keeps_the_action()
    {
        var unlinked = await SeedAsync("n_plus_one_sql", "existing-refused");
        var broken = await SeedAsync("n_plus_one_sql", "existing-refused-broken");
        foreach (var signature in new[] { unlinked, broken })
            await factory.Database.CreateActionAsync(signature, ActionStatuses.Todo, null, null, "bob", NowMs, null,
                Token);
        await factory.Database.LinkExistingActionAsync(broken, "OPS-5", "OPS", "bob", NowMs, Token);
        await factory.Database.MarkJiraLinkBrokenAsync(broken, "OPS-5", NowMs, Token);
        _jira.CreateFailure = (JiraFailure.Rejected, "Summary is too long.");

        using var first = await SendAsync(Body(unlinked, "take"));
        using var second = await SendAsync(Body(broken, "take"));

        Assert.Equal("jira_rejected", (await JsonOf(first))["code"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, second.StatusCode);
        Assert.Equal(2, (await factory.Database.ReadActionsAsync([unlinked, broken], Token)).Count);
        Assert.Null(await factory.Database.ReadJiraLinkAsync(unlinked, Token));
        var link = (await factory.Database.ReadJiraLinkAsync(broken, Token))!;
        Assert.Equal(("OPS-5", "broken"), (link.IssueKey, link.State));
        // The owner a take would have set is not set either.
        Assert.All(await factory.Database.ReadActionsAsync([unlinked, broken], Token),
            action => Assert.Null(action.Owner));
    }

    [Fact]
    public async Task An_unreachable_Jira_keeps_the_existing_action_s_reservation_pending()
    {
        var signature = await SeedAsync("n_plus_one_sql", "existing-unreachable");
        await factory.Database.CreateActionAsync(signature, ActionStatuses.InProgress, "bob", null, "bob", NowMs,
            null, Token);
        _jira.CreateFailure = (JiraFailure.Unreachable, null);

        using var response = await SendAsync(Body(signature, "take"));
        using var retry = await SendAsync(Body(signature, "take"));

        Assert.Equal("jira_unreachable", (await JsonOf(response))["code"]!.GetValue<string>());
        Assert.Equal("jira_link_pending", (await JsonOf(retry))["code"]!.GetValue<string>());
        Assert.Equal("pending", (await factory.Database.ReadJiraLinkAsync(signature, Token))!.State);
        var action = Assert.Single(await factory.Database.ReadActionsAsync([signature], Token));
        Assert.Equal(("in_progress", "bob"), (action.Status, action.Owner));
        Assert.Single(_jira.Created);
    }

    [Fact]
    public async Task A_ticket_Jira_refuses_leaves_no_action_and_answers_422_with_its_detail()
    {
        var signature = await SeedAsync("n_plus_one_sql", "refused");
        _jira.CreateFailure = (JiraFailure.Rejected, "Field 'customfield_1' is required.");

        using var response = await SendAsync(Body(signature, "take"));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var body = await JsonOf(response);
        Assert.Equal("jira_rejected", body["code"]!.GetValue<string>());
        Assert.Equal("Field 'customfield_1' is required.", body["detail"]!.GetValue<string>());
        Assert.Empty(await factory.Database.ReadActionsAsync([signature], Token));
        Assert.Null(await factory.Database.ReadJiraLinkAsync(signature, Token));
        using var recap = await _client.GetAsync("/api/recap?period=day", Token);
        var priority = (await JsonOf(recap))["priorities"]!.AsArray()
            .Single(item => item!["signature"]!.GetValue<string>() == signature)!;
        Assert.Null(priority["action"]);
    }

    [Theory]
    [InlineData(JiraFailure.Unauthorized, "jira_unauthorized")]
    [InlineData(JiraFailure.Forbidden, "jira_forbidden")]
    public async Task A_Jira_that_refuses_the_Hub_is_a_502_and_leaves_no_action(JiraFailure failure, string code)
    {
        var signature = await SeedAsync("n_plus_one_sql", "fail-" + code);
        _jira.CreateFailure = (failure, null);

        using var response = await SendAsync(Body(signature, "take"));

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Equal(code, (await JsonOf(response))["code"]!.GetValue<string>());
        Assert.Empty(await factory.Database.ReadActionsAsync([signature], Token));
    }

    [Fact]
    public async Task An_unreachable_Jira_is_a_502_that_keeps_the_reservation_since_the_ticket_may_exist()
    {
        var signature = await SeedAsync("n_plus_one_sql", "fail-unreachable");
        _jira.CreateFailure = (JiraFailure.Unreachable, null);

        using var response = await SendAsync(Body(signature, "take"));
        using var retry = await SendAsync(Body(signature, "take"));

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Equal("jira_unreachable", (await JsonOf(response))["code"]!.GetValue<string>());
        Assert.Single(await factory.Database.ReadActionsAsync([signature], Token));
        Assert.Equal("pending", (await factory.Database.ReadJiraLinkAsync(signature, Token))!.State);
        // A retry never opens a second ticket.
        Assert.Equal(HttpStatusCode.Conflict, retry.StatusCode);
        Assert.Single(_jira.Created);
    }

    [Fact]
    public async Task A_rate_limited_take_is_a_503_with_Jira_s_Retry_After_and_leaves_no_action()
    {
        var signature = await SeedAsync("n_plus_one_sql", "rate-limited");
        _jira.CreateFailure = (JiraFailure.RateLimited, null);
        _jira.CreateRetryAfterSeconds = 30;

        using var response = await SendAsync(Body(signature, "take"));
        using var retry = await SendAsync(Body(signature, "assign"));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("jira_rate_limited", (await JsonOf(response))["code"]!.GetValue<string>());
        Assert.Equal(TimeSpan.FromSeconds(30), response.Headers.RetryAfter?.Delta);
        Assert.Empty(await factory.Database.ReadActionsAsync([signature], Token));
        Assert.Null(await factory.Database.ReadJiraLinkAsync(signature, Token));
        // Jira processed nothing, so a retry asks it again rather than waiting on a reservation.
        Assert.Equal(HttpStatusCode.ServiceUnavailable, retry.StatusCode);
        Assert.Equal(2, _jira.Created.Count);
    }

    [Fact]
    public async Task A_rate_limited_ticket_gives_an_existing_action_back_its_broken_link()
    {
        var signature = await SeedAsync("n_plus_one_sql", "existing-rate-limited");
        await factory.Database.CreateActionAsync(signature, ActionStatuses.Todo, null, null, "bob", NowMs, null,
            Token);
        await factory.Database.LinkExistingActionAsync(signature, "OPS-5", "OPS", "bob", NowMs, Token);
        await factory.Database.MarkJiraLinkBrokenAsync(signature, "OPS-5", NowMs, Token);
        _jira.CreateFailure = (JiraFailure.RateLimited, null);

        using var response = await SendAsync(Body(signature, "take"));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Null(response.Headers.RetryAfter);
        var link = (await factory.Database.ReadJiraLinkAsync(signature, Token))!;
        Assert.Equal(("OPS-5", "broken"), (link.IssueKey, link.State));
        Assert.Null(Assert.Single(await factory.Database.ReadActionsAsync([signature], Token)).Owner);
    }

    [Fact]
    public async Task A_finding_not_seen_for_a_month_is_still_taken()
    {
        var signature = await SeedAsync("n_plus_one_sql", "a-month-ago");
        var clock = new FakeTimeProvider(DateTimeOffset.FromUnixTimeMilliseconds(NowMs + 30 * DayMs));
        await using var later = _scoped.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(clock);
        }));
        using var client = later.CreateClient();
        using var request = Request("POST", Path, "alice");
        request.Content = Json(Body(signature, "take"));

        using var response = await client.SendAsync(request, Token);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Single(_jira.Created);
    }

    // ------------------------------------------------------------ twins

    [Fact]
    public async Task A_linked_twin_is_offered_then_joined_and_create_anyway_opens_a_second_ticket()
    {
        var linked = await SeedAsync("n_plus_one_sql", "twin");
        var twin = await SeedAsync("redundant_sql", "twin");
        var third = await SeedAsync("slow_sql", "twin");
        (await SendAsync(Body(linked, "take"))).Dispose();

        using var offered = await SendAsync(Body(twin, "take"));

        Assert.Equal(HttpStatusCode.Conflict, offered.StatusCode);
        var problem = await JsonOf(offered);
        Assert.Equal("jira_twin_linked", problem["code"]!.GetValue<string>());
        Assert.Equal("OPS-101", problem["issue_key"]!.GetValue<string>());
        Assert.Equal(linked, problem["action_signature"]!.GetValue<string>());

        using var joined = await SendAsync(Body(twin, "join", actionSignature: linked));

        Assert.Equal(HttpStatusCode.OK, joined.StatusCode);
        Assert.Equal("OPS-101", (await JsonOf(joined))["jira"]!["issue_key"]!.GetValue<string>());
        Assert.Equal([twin], await factory.Database.ReadActionMembersAsync(linked, Token));

        using var anyway = await SendAsync(Body(third, "take", createAnyway: true));

        Assert.Equal(HttpStatusCode.Created, anyway.StatusCode);
        Assert.Equal(2, _jira.Created.Count);
    }

    [Fact]
    public async Task A_joined_member_shows_its_action_in_the_recap()
    {
        var linked = await SeedAsync("n_plus_one_sql", "recap-member");
        var twin = await SeedAsync("redundant_sql", "recap-member");
        (await SendAsync(Body(linked, "take"))).Dispose();
        (await SendAsync(Body(twin, "join", actionSignature: linked))).Dispose();

        using var recap = await _client.GetAsync("/api/recap?period=day", Token);

        var priority = (await JsonOf(recap))["priorities"]!.AsArray()
            .Single(item => item!["signature"]!.GetValue<string>() == twin)!;
        Assert.Equal("OPS-101", priority["action"]!["jira"]!["issue_key"]!.GetValue<string>());
        // A member row is read only: the screen offers it no control of the action it follows.
        Assert.True(priority["action"]!["member"]!.GetValue<bool>());
        var own = (await JsonOf(recap))["priorities"]!.AsArray()
            .Single(item => item!["signature"]!.GetValue<string>() == linked)!;
        Assert.Null(own["action"]!["member"]);
    }

    [Fact]
    public async Task Join_refuses_what_is_not_a_twin_or_already_has_an_action()
    {
        var linked = await SeedAsync("n_plus_one_sql", "join-guard");
        var stranger = await SeedAsync("redundant_sql", "join-other");
        var owned = await SeedAsync("slow_sql", "join-guard");
        (await SendAsync(Body(linked, "take"))).Dispose();
        await factory.Database.CreateActionAsync(owned, ActionStatuses.Todo, null, null, "bob", NowMs, null, Token);

        using var notTwin = await SendAsync(Body(stranger, "join", actionSignature: linked));
        using var self = await SendAsync(Body(linked, "join", actionSignature: linked));
        using var hasAction = await SendAsync(Body(owned, "join", actionSignature: linked));

        Assert.Equal(HttpStatusCode.BadRequest, notTwin.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, self.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, hasAction.StatusCode);
        Assert.Equal("action_exists", (await JsonOf(hasAction))["code"]!.GetValue<string>());
        Assert.Empty(await factory.Database.ReadActionMembersAsync(linked, Token));
    }

    [Fact]
    public async Task Joining_twice_is_a_200_and_a_join_the_twin_s_own_action_won_is_a_409()
    {
        var linked = await SeedAsync("n_plus_one_sql", "join-twice");
        var twin = await SeedAsync("redundant_sql", "join-twice");
        var raced = await SeedAsync("slow_sql", "join-twice");
        (await SendAsync(Body(linked, "take"))).Dispose();

        using var first = await SendAsync(Body(twin, "join", actionSignature: linked));
        using var second = await SendAsync(Body(twin, "join", actionSignature: linked));
        // The twin files an action of its own after the join read it had none, as a simultaneous take would.
        await ExecuteAsync($"""
                            CREATE TRIGGER race_own_action BEFORE INSERT ON action_members
                            WHEN NEW.member_signature = '{raced}'
                            BEGIN
                              INSERT INTO finding_actions(signature, status, created_by, created_at_ms, updated_at_ms)
                              VALUES ('{raced}', 'todo', 'bob', 1, 1);
                              SELECT RAISE(IGNORE);
                            END;
                            """);
        try
        {
            using var lost = await SendAsync(Body(raced, "join", actionSignature: linked));

            Assert.Equal(HttpStatusCode.Conflict, lost.StatusCode);
            Assert.Equal("action_exists", (await JsonOf(lost))["code"]!.GetValue<string>());
        }
        finally
        {
            await ExecuteAsync("DROP TRIGGER race_own_action;");
        }

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.OK], [first.StatusCode, second.StatusCode]);
        Assert.Equal([twin], await factory.Database.ReadActionMembersAsync(linked, Token));
    }

    [Fact]
    public async Task Join_needs_an_action_whose_ticket_exists()
    {
        var unlinked = await SeedAsync("n_plus_one_sql", "join-unlinked");
        var pending = await SeedAsync("n_plus_one_sql", "join-pending");
        await factory.Database.CreateActionAsync(unlinked, ActionStatuses.Todo, null, null, "bob", NowMs, null,
            Token);
        await factory.Database.TryReserveJiraActionAsync(pending, ActionStatuses.Todo, null, null, "bob", NowMs,
            null, Token);
        var toUnlinked = await SeedAsync("redundant_sql", "join-unlinked");
        var toPending = await SeedAsync("redundant_sql", "join-pending");

        using var onUnlinked = await SendAsync(Body(toUnlinked, "join", actionSignature: unlinked));
        using var onPending = await SendAsync(Body(toPending, "join", actionSignature: pending));

        Assert.Equal(HttpStatusCode.Conflict, onUnlinked.StatusCode);
        Assert.Equal("action_not_linked", (await JsonOf(onUnlinked))["code"]!.GetValue<string>());
        Assert.Equal("jira_link_pending", (await JsonOf(onPending))["code"]!.GetValue<string>());
        Assert.Empty(await factory.Database.ReadActionMembersAsync(unlinked, Token));
        Assert.Empty(await factory.Database.ReadActionMembersAsync(pending, Token));
    }

    // ------------------------------------------------------------ link

    [Fact]
    public async Task Link_ties_a_new_action_to_a_ticket_that_exists()
    {
        var signature = await SeedAsync("n_plus_one_sql", "link-new");
        _jira.Issues["OPS-7"] = new JiraIssueState("OPS-7", "indeterminate", "Bob", null, null);

        using var response = await SendAsync(Body(signature, "link", issueKey: "OPS-7"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await JsonOf(response);
        Assert.Equal("in_progress", body["status"]!.GetValue<string>());
        Assert.Equal("Bob", body["jira"]!["assignee_display"]!.GetValue<string>());
        Assert.Equal("linked", (await factory.Database.ReadJiraLinkAsync(signature, Token))!.State);
    }

    [Fact]
    public async Task Link_on_a_done_action_is_a_409_action_done_without_Jira()
    {
        var signature = await SeedAsync("n_plus_one_sql", "link-done");
        await factory.Database.CreateActionAsync(signature, ActionStatuses.Done, null, null, "bob", NowMs, null,
            Token);
        _jira.Issues["OPS-8"] = new JiraIssueState("OPS-8", "new", null, null, null);

        using var response = await SendAsync(Body(signature, "link", issueKey: "OPS-8"));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("action_done", (await JsonOf(response))["code"]!.GetValue<string>());
        Assert.Equal(0, _jira.Calls);
    }

    [Fact]
    public async Task Link_refuses_a_linked_or_pending_action()
    {
        var linked = await SeedAsync("n_plus_one_sql", "link-linked");
        var pending = await SeedAsync("n_plus_one_sql", "link-pending");
        (await SendAsync(Body(linked, "take"))).Dispose();
        await factory.Database.TryReserveJiraActionAsync(pending, ActionStatuses.Todo, null, null, "bob", NowMs,
            null, Token);
        _jira.Issues["OPS-9"] = new JiraIssueState("OPS-9", "new", null, null, null);

        using var onLinked = await SendAsync(Body(linked, "link", issueKey: "OPS-9"));
        using var onPending = await SendAsync(Body(pending, "link", issueKey: "OPS-9"));

        Assert.Equal("action_linked", (await JsonOf(onLinked))["code"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.Conflict, onPending.StatusCode);
        Assert.Equal("jira_link_pending", (await JsonOf(onPending))["code"]!.GetValue<string>());
        Assert.Equal("pending", (await factory.Database.ReadJiraLinkAsync(pending, Token))!.State);
    }

    [Fact]
    public async Task Link_to_a_key_Jira_does_not_know_is_a_422()
    {
        var signature = await SeedAsync("n_plus_one_sql", "link-unknown");

        using var response = await SendAsync(Body(signature, "link", issueKey: "OPS-404"));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("jira_issue_not_found", (await JsonOf(response))["code"]!.GetValue<string>());
        Assert.Empty(await factory.Database.ReadActionsAsync([signature], Token));
    }

    // ------------------------------------------------------------ resume

    [Fact]
    public async Task Resume_opens_a_ticket_related_to_the_old_one_and_reopens_the_action()
    {
        var signature = await SeedAsync("n_plus_one_sql", "resume");
        (await SendAsync(Body(signature, "take"))).Dispose();
        await factory.Database.ApplyJiraReadAsync(signature, "OPS-101", "OPS-101", "done", null,
            ActionStatuses.Done, 0, NowMs, Token);
        await DetectAsync(signature, 5, 3);

        using var response = await SendAsync(Body(signature, "resume"));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await JsonOf(response);
        Assert.Equal("todo", body["status"]!.GetValue<string>());
        Assert.Equal("OPS-102", body["jira"]!["issue_key"]!.GetValue<string>());
        Assert.Equal(("OPS-102", "OPS-101"), Assert.Single(_jira.Links));
        Assert.Contains("This ticket resumes OPS-101", Flatten(_jira.Created.Last().Description),
            StringComparison.Ordinal);
        var action = Assert.Single(await factory.Database.ReadActionsAsync([signature], Token));
        Assert.Equal(new StoredActionEvent("done", "todo", "alice", null, "alice", NowMs), action.Events[^1]);
    }

    [Fact]
    public async Task Resume_of_a_fix_done_before_Jira_or_whose_ticket_broke_opens_a_ticket_related_to_none()
    {
        var unlinked = await SeedAsync("n_plus_one_sql", "resume-hub");
        var broken = await SeedAsync("n_plus_one_sql", "resume-broken");
        foreach (var signature in new[] { unlinked, broken })
        {
            await factory.Database.CreateActionAsync(signature, ActionStatuses.Done, null, null, "bob", 0, null,
                Token);
            await DetectAsync(signature, 5, 3);
        }
        await factory.Database.LinkExistingActionAsync(broken, "OPS-5", "OPS", "bob", NowMs, Token);
        await factory.Database.MarkJiraLinkBrokenAsync(broken, "OPS-5", NowMs, Token);

        using var first = await SendAsync(Body(unlinked, "resume"));
        using var second = await SendAsync(Body(broken, "resume"));

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        var body = await JsonOf(first);
        Assert.Equal("todo", body["status"]!.GetValue<string>());
        Assert.Equal("OPS-101", body["jira"]!["issue_key"]!.GetValue<string>());
        Assert.Equal("linked", (await factory.Database.ReadJiraLinkAsync(broken, Token))!.State);
        Assert.Empty(_jira.Links);
        Assert.All(_jira.Created, draft =>
        {
            var text = Flatten(draft.Description);
            Assert.Contains("This ticket resumes a fix marked done on", text, StringComparison.Ordinal);
            Assert.DoesNotContain("OPS-5", text, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task Resume_on_a_confirmed_action_is_a_409()
    {
        var signature = await SeedAsync("n_plus_one_sql", "resume-confirmed");
        (await SendAsync(Body(signature, "take"))).Dispose();
        await factory.Database.ApplyJiraReadAsync(signature, "OPS-101", "OPS-101", "done", null,
            ActionStatuses.Done, 0, NowMs, Token);
        await SealAsync(5);

        using var response = await SendAsync(Body(signature, "resume"));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("action_not_resumable", (await JsonOf(response))["code"]!.GetValue<string>());
        Assert.Single(_jira.Created);
    }

    [Fact]
    public async Task Resume_judges_a_fix_done_before_Jira_without_the_grace_as_the_recap_does()
    {
        // Done on day 0, detected on day 1, clean on day 3: contradicted without the grace, confirmed with it.
        var signature = await SeedAsync("n_plus_one_sql", "resume-no-grace", "nograce-svc");
        await factory.Database.CreateActionAsync(signature, ActionStatuses.Done, null, null, "bob", NowMs, null,
            Token);
        await DetectAsync(signature, 1, 2);
        await SealAsync(1);
        await SealAsync(3);

        using var recap = await _client.GetAsync("/api/recap?period=day&service=nograce-svc", Token);
        var offered = (await JsonOf(recap))["priorities"]!.AsArray()
            .Single(item => item!["signature"]!.GetValue<string>() == signature)!["action"]!["confirmation"]!;
        using var response = await SendAsync(Body(signature, "resume"));

        Assert.Equal("contradicted", offered.GetValue<string>());
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task Resume_waits_for_the_first_read_of_a_ticket_the_action_was_relinked_to()
    {
        // A resume whose write back to do found the lock busy: the action is still done, on a ticket never read.
        var signature = await SeedAsync("n_plus_one_sql", "resume-unread");
        (await SendAsync(Body(signature, "take"))).Dispose();
        await factory.Database.ApplyJiraReadAsync(signature, "OPS-101", "OPS-101", "done", null,
            ActionStatuses.Done, 0, NowMs, Token);
        await DetectAsync(signature, 5, 3);
        await factory.Database.RelinkJiraActionAsync(signature, "OPS-150", "OPS", "alice", NowMs, Token);

        using var response = await SendAsync(Body(signature, "resume"));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("action_not_resumable", (await JsonOf(response))["code"]!.GetValue<string>());
        Assert.Single(_jira.Created);
    }

    [Fact]
    public async Task Link_ties_a_contradicted_done_action_to_a_ticket_as_a_resume_does()
    {
        // The recovery after a resume Jira did not answer: the ticket it may have made is linked by hand.
        var unlinked = await SeedAsync("n_plus_one_sql", "link-resumed-hub");
        var linked = await SeedAsync("n_plus_one_sql", "link-resumed-jira");
        await factory.Database.CreateActionAsync(unlinked, ActionStatuses.Done, null, null, "bob", 0, null, Token);
        (await SendAsync(Body(linked, "take"))).Dispose();
        await factory.Database.ApplyJiraReadAsync(linked, "OPS-101", "OPS-101", "done", null,
            ActionStatuses.Done, 0, NowMs, Token);
        await DetectAsync(unlinked, 5, 3);
        await DetectAsync(linked, 5, 3);
        _jira.Issues["OPS-60"] = new JiraIssueState("OPS-60", "new", null, null, null);
        _jira.Issues["OPS-61"] = new JiraIssueState("OPS-61", "new", null, null, null);

        using var first = await SendAsync(Body(unlinked, "link", issueKey: "OPS-60"));
        using var second = await SendAsync(Body(linked, "link", issueKey: "OPS-61"));

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        foreach (var (signature, key) in new[] { (unlinked, "OPS-60"), (linked, "OPS-61") })
        {
            var action = Assert.Single(await factory.Database.ReadActionsAsync([signature], Token));
            Assert.Equal(ActionStatuses.Todo, action.Status);
            Assert.Equal(new StoredActionEvent("done", "todo", action.Owner, action.OwnerDisplay, "alice", NowMs),
                action.Events[^1]);
            var link = (await factory.Database.ReadJiraLinkAsync(signature, Token))!;
            Assert.Equal((key, "linked"), (link.IssueKey, link.State));
        }
    }

    [Fact]
    public async Task Resume_is_accepted_after_a_refused_take_gave_a_broken_link_back()
    {
        // The reservation Jira refused is restored to broken but stays unread: the ticket it replaced was read.
        var signature = await SeedAsync("n_plus_one_sql", "resume-restored");
        await factory.Database.CreateActionAsync(signature, ActionStatuses.Todo, null, null, "bob", 0, null, Token);
        await factory.Database.LinkExistingActionAsync(signature, "OPS-5", "OPS", "bob", NowMs, Token);
        await factory.Database.MarkJiraLinkBrokenAsync(signature, "OPS-5", NowMs, Token);
        _jira.CreateFailure = (JiraFailure.Rejected, "Summary is too long.");
        (await SendAsync(Body(signature, "take"))).Dispose();
        _jira.CreateFailure = null;
        await factory.Database.UpdateActionAsync(signature, ActionStatuses.Done, null, false, null, "bob", 0, null,
            Token);
        await DetectAsync(signature, 5, 3);
        var restored = (await factory.Database.ReadJiraLinkAsync(signature, Token))!;
        Assert.Equal(("broken", null), (restored.State, restored.ReadAtMs));

        using var response = await SendAsync(Body(signature, "resume"));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("linked", (await factory.Database.ReadJiraLinkAsync(signature, Token))!.State);
    }

    [Fact]
    public async Task A_link_that_resumes_waits_for_a_resume_on_the_same_action_and_ties_no_second_ticket()
    {
        var signature = await SeedAsync("n_plus_one_sql", "resume-then-link");
        await factory.Database.CreateActionAsync(signature, ActionStatuses.Done, null, null, "bob", 0, null, Token);
        await DetectAsync(signature, 5, 3);
        _jira.Issues["OPS-60"] = new JiraIssueState("OPS-60", "new", null, null, null);
        _jira.CreateGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var resume = SendAsync(Body(signature, "resume"));
        await WaitUntilAsync(() => !_jira.Created.IsEmpty);
        using var link = await SendAsync(Body(signature, "link", issueKey: "OPS-60"));
        _jira.CreateGate.SetResult();
        using var resumed = await resume;

        Assert.Equal(HttpStatusCode.Conflict, link.StatusCode);
        Assert.Equal("jira_link_pending", (await JsonOf(link))["code"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.Created, resumed.StatusCode);
        Assert.Single(_jira.Created);
        Assert.Equal("OPS-101", (await factory.Database.ReadJiraLinkAsync(signature, Token))!.IssueKey);
    }

    // ------------------------------------------------------------ the recap a screen keeps

    [Fact]
    public async Task A_kept_recap_shows_when_the_ticket_was_last_read_without_being_computed_again()
    {
        var signature = await SeedAsync("n_plus_one_sql", "read-ago");
        (await SendAsync(Body(signature, "take"))).Dispose();
        await factory.Database.ApplyJiraReadAsync(signature, "OPS-101", "OPS-101", "new", null,
            ActionStatuses.InProgress, null, NowMs, Token);
        var id = await RecapJobAsync(true);
        Assert.Equal(NowMs, (await KeptTicketAsync(id, signature))["read_at_ms"]!.GetValue<long>());

        // A read that found the ticket as it was only dates the link, and keeps the recap.
        await factory.Database.ApplyJiraReadAsync(signature, "OPS-101", "OPS-101", "new", null,
            ActionStatuses.InProgress, null, NowMs + 60_000, Token);

        Assert.Equal(id, await RecapJobAsync(false));
        var ticket = await KeptTicketAsync(id, signature);
        Assert.Equal(NowMs + 60_000, ticket["read_at_ms"]!.GetValue<long>());
        Assert.Equal(("OPS-101", "new"), (ticket["issue_key"]!.GetValue<string>(), ticket["category"]!.GetValue<string>()));
        using var direct = await GetAsync("/api/recap?period=day");
        var live = (await JsonOf(direct))["priorities"]!.AsArray()
            .Single(item => item!["signature"]!.GetValue<string>() == signature)!["action"]!["jira"]!;
        Assert.Equal(NowMs + 60_000, live["read_at_ms"]!.GetValue<long>());
    }

    // ------------------------------------------------------------ the action follows its ticket

    [Fact]
    public async Task A_PATCH_on_a_linked_action_is_a_409()
    {
        var signature = await SeedAsync("n_plus_one_sql", "patch-linked");
        (await SendAsync(Body(signature, "take"))).Dispose();

        using var request = Request("PATCH", "/api/actions", "alice");
        request.Content = Json(new JsonObject { ["signature"] = signature, ["status"] = "done" });
        using var response = await _client.SendAsync(request, Token);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var body = await JsonOf(response);
        Assert.Equal("action_linked", body["code"]!.GetValue<string>());
        Assert.Equal("This action follows its Jira ticket; change it in Jira.", body["detail"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_PATCH_while_the_ticket_is_being_created_is_a_409()
    {
        var signature = await SeedAsync("n_plus_one_sql", "patch-pending");
        await factory.Database.TryReserveJiraActionAsync(signature, ActionStatuses.Todo, null, null, "bob", NowMs,
            null, Token);

        using var request = Request("PATCH", "/api/actions", "alice");
        request.Content = Json(new JsonObject { ["signature"] = signature, ["status"] = "done" });
        using var response = await _client.SendAsync(request, Token);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("jira_link_pending", (await JsonOf(response))["code"]!.GetValue<string>());
        Assert.Equal(ActionStatuses.Todo,
            Assert.Single(await factory.Database.ReadActionsAsync([signature], Token)).Status);
    }

    [Fact]
    public async Task A_member_of_an_action_gets_no_action_of_its_own()
    {
        var linked = await SeedAsync("n_plus_one_sql", "member-own");
        var twin = await SeedAsync("redundant_sql", "member-own");
        (await SendAsync(Body(linked, "take"))).Dispose();
        (await SendAsync(Body(twin, "join", actionSignature: linked))).Dispose();

        using var request = Request("POST", "/api/actions", "alice");
        request.Content = Json(new JsonObject { ["signature"] = twin, ["status"] = "todo" });
        using var response = await _client.SendAsync(request, Token);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("action_exists", (await JsonOf(response))["code"]!.GetValue<string>());
        Assert.Empty(await factory.Database.ReadActionsAsync([twin], Token));
    }

    // ------------------------------------------------------------ rights

    [Fact]
    public async Task A_gesture_needs_an_identity_and_never_calls_Jira_without_one()
    {
        var signature = await SeedAsync("n_plus_one_sql", "no-identity");

        using var response = await SendAsync(Body(signature, "take"), null);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("unknown_caller", (await JsonOf(response))["code"]!.GetValue<string>());
        Assert.Equal(0, _jira.Calls);
    }

    [Fact]
    public async Task A_viewer_reads_its_email_but_may_not_take_and_Jira_is_never_called()
    {
        var signature = await SeedAsync("n_plus_one_sql", "viewer");
        await using var provider = await FakeProvider.StartAsync(Users);
        await using var hub = AccessHub(provider);
        using var client = FakeProvider.Client(hub);
        (await FakeProvider.SignInAsync(client, "viewer")).Dispose();
        using var response = await client.SendAsync(Browser(Body(signature, "take")), Token);
        using var status = await client.GetAsync("/api/status", Token);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("actions_forbidden", (await JsonOf(response))["code"]!.GetValue<string>());
        Assert.Equal(0, _jira.Calls);
        // The take dialog looks the caller up in Jira by the e-mail the session carries.
        Assert.Equal("view@example.internal", (await JsonOf(status))["email"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_scoped_caller_learns_nothing_of_an_action_at_a_source_it_cannot_read()
    {
        var hidden = await SeedAsync("n_plus_one_sql", "hidden-twin", source: "other");
        await factory.Database.CreateActionAsync(hidden, ActionStatuses.Done, "carol", null, "carol", 0, null, Token);
        await factory.Database.LinkExistingActionAsync(hidden, "SEC-1", "SEC", "carol", NowMs, Token);
        var joining = await SeedAsync("redundant_sql", "hidden-twin");
        var member = await SeedAsync("slow_sql", "hidden-twin");
        await factory.Database.AttachActionMemberAsync(hidden, member, "twin", "carol", NowMs, Token);
        var taking = await SeedAsync("chatty_service", "hidden-twin");
        await using var provider = await FakeProvider.StartAsync(Users);
        await using var hub = AccessHub(provider);
        using var client = FakeProvider.Client(hub);
        (await FakeProvider.SignInAsync(client, "scoped")).Dispose();

        using var join = await client.SendAsync(Browser(Body(joining, "join", actionSignature: hidden)), Token);
        using var resume = await client.SendAsync(Browser(Body(member, "resume")), Token);
        using var take = await client.SendAsync(Browser(Body(taking, "take")), Token);

        Assert.Equal(HttpStatusCode.NotFound, join.StatusCode);
        Assert.Equal("unknown_finding", (await JsonOf(join))["code"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.NotFound, resume.StatusCode);
        Assert.Equal("unknown_finding", (await JsonOf(resume))["code"]!.GetValue<string>());
        // The hidden twin is never offered: the take opens a ticket of its own.
        Assert.Equal(HttpStatusCode.Created, take.StatusCode);
        Assert.Equal([member], await factory.Database.ReadActionMembersAsync(hidden, Token));
        Assert.Equal(["OPS"], _jira.Created.Select(draft => draft.ProjectKey));
    }

    [Fact]
    public async Task Without_Jira_the_gesture_route_does_not_exist()
    {
        await using var plain = AckRelayApiTests.Scoped(factory, true, TimeSpan.FromSeconds(10));
        using var client = plain.CreateClient();
        using var request = Request("POST", Path, "alice");
        request.Content = Json(Body("n_plus_one_sql:order-svc:x", "take"));

        using var response = await client.SendAsync(request, Token);
        using var status = await client.GetAsync("/api/status", Token);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Null((await JsonOf(status))["jira"]);
    }

    [Fact]
    public async Task Status_names_the_Jira_site()
    {
        using var response = await _client.GetAsync("/api/status", Token);

        var jira = (await JsonOf(response))["jira"]!;
        Assert.True(jira["enabled"]!.GetValue<bool>());
        Assert.Equal("https://acme.atlassian.net/", jira["base_url"]!.GetValue<string>());
        Assert.Null(jira["last_error"]);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{"mode":"take"}""")]
    [InlineData("""{"signature":"..","mode":"take"}""")]
    [InlineData("""{"signature":"s","mode":"grab"}""")]
    [InlineData("""{"signature":"s","mode":"take","project":"ops"}""")]
    [InlineData("""{"signature":"s","mode":"take","assignee_id":""}""")]
    [InlineData("""{"signature":"s","mode":"link"}""")]
    [InlineData("""{"signature":"s","mode":"link","issue_key":"OPS-"}""")]
    [InlineData("""{"signature":"s","mode":"link","issue_key":"ops-1"}""")]
    [InlineData("""{"signature":"s","mode":"join"}""")]
    [InlineData("""{"signature":"s","mode":"take","create_anyway":"yes"}""")]
    public async Task An_invalid_gesture_is_a_400_without_Jira(string body)
    {
        using var request = Request("POST", Path, "alice");
        request.Content = new StringContent(body, Encoding.UTF8, "application/json");

        using var response = await _client.SendAsync(request, Token);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, _jira.Calls);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("""{"project":"OPS"}""")]
    [InlineData("""{"service":"order-svc"}""")]
    [InlineData("""{"service":"order-svc","project":"ops"}""")]
    public async Task An_invalid_route_is_a_400(string body)
    {
        using var request = Request("PUT", "/api/jira/routes", "alice");
        request.Content = new StringContent(body, Encoding.UTF8, "application/json");

        using var response = await _client.SendAsync(request, Token);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    // ------------------------------------------------------------ search and routes

    [Fact]
    public async Task The_assignable_search_asks_Jira_and_checks_its_query()
    {
        _jira.Assignable.Add(new JiraPerson("acc-1", "Ana Lima"));

        using var found = await GetAsync("/api/jira/assignable?project=OPS&query=ana");
        using var badProject = await GetAsync("/api/jira/assignable?project=ops&query=ana");
        using var longQuery = await GetAsync("/api/jira/assignable?project=OPS&query=" + new string('a', 65));

        Assert.Equal(HttpStatusCode.OK, found.StatusCode);
        var person = Assert.Single(JsonNode.Parse(await found.Content.ReadAsStringAsync(Token))!.AsArray())!;
        Assert.Equal(("acc-1", "Ana Lima"), (person["id"]!.GetValue<string>(), person["display"]!.GetValue<string>()));
        Assert.Equal(("OPS", "ana"), Assert.Single(_jira.Searches));
        Assert.Equal(HttpStatusCode.BadRequest, badProject.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, longQuery.StatusCode);
    }

    [Fact]
    public async Task A_route_is_set_read_and_cleared()
    {
        await SeedAsync("n_plus_one_sql", "route", "cart-svc");

        using var set = await PutRouteAsync(new JsonObject { ["service"] = "cart-svc", ["project"] = "CART" });
        using var listed = await GetAsync("/api/jira/routes");
        var body = await JsonOf(listed);
        using var cleared = await PutRouteAsync(new JsonObject { ["service"] = "cart-svc", ["project"] = null });
        using var unknown = await PutRouteAsync(new JsonObject { ["service"] = "nobody", ["project"] = "X" });

        Assert.Equal(HttpStatusCode.NoContent, set.StatusCode);
        Assert.Equal("OPS", body["default_project"]!.GetValue<string>());
        Assert.Contains(body["routes"]!.AsArray(), route =>
            route!["service"]!.GetValue<string>() == "cart-svc" && route["project"]!.GetValue<string>() == "CART");
        Assert.Equal(HttpStatusCode.NoContent, cleared.StatusCode);
        Assert.False((await factory.Database.ReadJiraRoutesAsync(Token)).ContainsKey("cart-svc"));
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    // ------------------------------------------------------------ helpers

    internal static WebApplicationFactory<Program> WithJira(WebApplicationFactory<Program> host, IJiraClient jira)
    {
        return host.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.PostConfigure<HubOptions>(options => options.Jira = new JiraOptions
            {
                Flavor = JiraFlavor.Cloud,
                BaseUrl = new Uri("https://acme.atlassian.net"),
                User = "bot@acme.com",
                Token = "synthetic", // gitleaks:allow -- synthetic test credential
                DefaultProject = "OPS"
            });
            services.RemoveAll<IJiraClient>();
            services.AddSingleton(jira);
        }));
    }

    // viewer reads both sources and acts on nothing; scoped reads and acts at the test source only.
    private static readonly Dictionary<string, string> Users = new(StringComparer.Ordinal)
    {
        ["viewer"] = """{"sub":"u-view","email":"view@example.internal","groups":["/viewers"]}""",
        ["scoped"] = """{"sub":"u-scoped","email":"scoped@example.internal","groups":["/test-team"]}"""
    };

    // Access on, over the test source and another one, with the factory's clock replaced: in 1970 every
    // session cookie has already expired.
    private WebApplicationFactory<Program> AccessHub(FakeProvider provider)
    {
        return WithJira(factory.WithWebHostBuilder(builder =>
        {
            provider.Configure(builder);
            builder.UseSetting("Hub:MetricsPort", "9464");
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton(TimeProvider.System);
                services.PostConfigure<HubOptions>(options =>
                {
                    options.Sources =
                    [
                        .. options.Sources,
                        new SourceOptions
                        {
                            Id = "other", Name = "Other", Environment = "test", BaseUrl = new Uri("http://127.0.0.1:3")
                        }
                    ];
                    options.Access = new AccessOptions
                    {
                        Enabled = true,
                        Admins = ["u-admin"],
                        Projects =
                        [
                            new ProjectOptions { Name = "test", Patterns = [new PatternOptions { Source = "test" }] },
                            new ProjectOptions { Name = "other", Patterns = [new PatternOptions { Source = "other" }] }
                        ],
                        Roles =
                        [
                            new RoleOptions { Name = "viewer", Permissions = ["findings.read"] },
                            new RoleOptions { Name = "actor", Permissions = ["findings.read", "actions.write"] }
                        ],
                        Grants =
                        [
                            new GrantOptions { Group = "/viewers", Project = "test", Role = "viewer" },
                            new GrantOptions { Group = "/viewers", Project = "other", Role = "viewer" },
                            new GrantOptions { Group = "/test-team", Project = "test", Role = "actor" }
                        ]
                    };
                });
            });
        }), _jira);
    }

    // A browser's own write: the launcher's fetch carries same-origin, and a session rather than a header names it.
    private static HttpRequestMessage Browser(JsonObject body)
    {
        var request = Request("POST", Path, null);
        request.Headers.Add("Sec-Fetch-Site", "same-origin");
        request.Content = Json(body);
        return request;
    }

    private async Task<string> SeedAsync(string type, string name, string service = "order-svc",
        string source = "test")
    {
        var signature = $"{type}:{service}:{name}";
        await factory.Database.UpsertBatchAsync(
            new SourceSnapshot(source, source == "test" ? "Test" : "Other", "test", "0.26.2"),
            FindingJson.Batch(FindingJson.Envelope(signature, type, service: service)),
            NowMs,
            Token);
        return signature;
    }

    private async Task DetectAsync(string signature, int day, long detections)
    {
        await using var connection = await factory.Database.OpenConnectionAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText = """
                              INSERT INTO detection_counts(signature, source_id, ledger_id, day, detections)
                              VALUES ($signature, 'test', 'ledger', $day, $detections);
                              """;
        command.Parameters.AddWithValue("$signature", signature);
        command.Parameters.AddWithValue("$day", day);
        command.Parameters.AddWithValue("$detections", detections);
        await command.ExecuteNonQueryAsync(Token);
    }

    private async Task ExecuteAsync(string sql)
    {
        await using var connection = await factory.Database.OpenConnectionAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(Token);
    }

    private async Task SealAsync(int day)
    {
        await using var connection = await factory.Database.OpenConnectionAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText = """
                              INSERT OR IGNORE INTO detection_days(
                                source_id, ledger_id, day, sealed, gap, overflow_detections, shed_traces,
                                ingest_rejected, sampling_rate, last_read_ms)
                              VALUES ('test', 'ledger', $day, 1, 0, 0, 0, 0, 1.0, 500);
                              """;
        command.Parameters.AddWithValue("$day", day);
        await command.ExecuteNonQueryAsync(Token);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var attempt = 0; attempt < 500 && !condition(); attempt++)
            await Task.Delay(10, Token);
        Assert.True(condition());
    }

    private Task<HttpResponseMessage> SendAsync(JsonObject body, string? identity = "alice")
    {
        var request = Request("POST", Path, identity);
        request.Content = Json(body);
        return _client.SendAsync(request, Token);
    }

    // Starts or joins the day's recap job of the screen and waits for it.
    private async Task<string> RecapJobAsync(bool refresh)
    {
        using var start = RecapJobsApiTests.Start("period=day" + (refresh ? "&refresh=true" : ""));
        start.Headers.TryAddWithoutValidation("X-Forwarded-User", "alice");
        using var started = await _client.SendAsync(start, Token);
        var id = await RecapJobsApiTests.IdAsync(started);
        for (var tries = 0; tries < 1000; tries++)
        {
            using var job = await GetAsync($"/api/recap/jobs/{id}");
            if ((await JsonOf(job))["status"]!.GetValue<string>() != "running")
                return id;
            await Task.Delay(10, Token);
        }

        throw new TimeoutException("The recap job never finished.");
    }

    private async Task<JsonNode> KeptTicketAsync(string id, string signature)
    {
        using var result = await GetAsync($"/api/recap/jobs/{id}/result");
        return (await JsonOf(result))["priorities"]!.AsArray()
            .Single(item => item!["signature"]!.GetValue<string>() == signature)!["action"]!["jira"]!;
    }

    private Task<HttpResponseMessage> PutRouteAsync(JsonObject body)
    {
        var request = Request("PUT", "/api/jira/routes", "alice");
        request.Content = Json(body);
        return _client.SendAsync(request, Token);
    }

    private Task<HttpResponseMessage> GetAsync(string path)
    {
        return _client.SendAsync(Request("GET", path, "alice"), Token);
    }

    private static HttpRequestMessage Request(string method, string path, string? identity)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (identity is not null)
            request.Headers.TryAddWithoutValidation("X-Forwarded-User", identity);
        return request;
    }

    private static StringContent Json(JsonObject body)
    {
        return new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
    }

    private static JsonObject Body(
        string signature,
        string mode,
        string? project = null,
        string? assignee = null,
        string? issueKey = null,
        string? actionSignature = null,
        bool createAnyway = false)
    {
        var body = new JsonObject { ["signature"] = signature, ["mode"] = mode };
        if (project is not null) body["project"] = project;
        if (assignee is not null) body["assignee_id"] = assignee;
        if (issueKey is not null) body["issue_key"] = issueKey;
        if (actionSignature is not null) body["action_signature"] = actionSignature;
        if (createAnyway) body["create_anyway"] = true;
        return body;
    }

    private static string Flatten(JiraText text)
    {
        return string.Join("\n", text.Blocks.Select(block => block switch
        {
            JiraParagraph paragraph => string.Concat(paragraph.Spans.Select(span => span.Text)),
            JiraCode code => code.Text,
            _ => ""
        }));
    }

    private static async Task<JsonObject> JsonOf(HttpResponseMessage response)
    {
        return JsonNode.Parse(await response.Content.ReadAsStringAsync(Token))!.AsObject();
    }
}
