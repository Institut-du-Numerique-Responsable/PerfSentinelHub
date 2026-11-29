using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using PerfSentinelHub.Configuration;
using PerfSentinelHub.Jira;

namespace PerfSentinelHub.Tests.Jira;

public sealed class JiraClientTests
{
    private const string Token = "jira-api-token"; // gitleaks:allow -- synthetic test credential

    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    private static readonly JiraText Text = new([new JiraParagraph([new JiraSpan("Seen in prod.")])]);

    private static JiraOptions Cloud(string? cloudId = null)
    {
        return new JiraOptions
        {
            Flavor = JiraFlavor.Cloud,
            BaseUrl = new Uri("https://acme.atlassian.net"),
            CloudId = cloudId,
            User = "u@x",
            Token = Token
        };
    }

    private static JiraOptions DataCenter()
    {
        return new JiraOptions
        {
            Flavor = JiraFlavor.DataCenter,
            BaseUrl = new Uri("https://jira.corp/jira"),
            Token = Token
        };
    }

    private static JiraClient Client(FakeJiraHandler fake, JiraOptions jira, TimeSpan? timeout = null)
    {
        return new JiraClient(fake, Options.Create(new HubOptions
        {
            Jira = jira,
            HttpTimeout = timeout ?? TimeSpan.FromSeconds(10)
        }));
    }

    private static string Basic(string credentials)
    {
        return "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(credentials));
    }

    private static string Issue(string key, string category = "new", string? assignee = null,
        string? changed = null, string? resolved = null)
    {
        return new JsonObject
        {
            ["key"] = key,
            ["fields"] = new JsonObject
            {
                ["status"] = new JsonObject { ["statusCategory"] = new JsonObject { ["key"] = category } },
                ["assignee"] = assignee is null ? null : new JsonObject { ["displayName"] = assignee },
                ["statuscategorychangedate"] = changed,
                ["resolutiondate"] = resolved
            }
        }.ToJsonString();
    }

    private static string Page(IEnumerable<string> issues, string? nextPageToken = null, int? total = null)
    {
        var json = $"{{\"issues\":[{string.Join(',', issues)}]";
        if (nextPageToken is not null) json += $",\"nextPageToken\":\"{nextPageToken}\"";
        if (total is not null) json += $",\"total\":{total}";
        return json + "}";
    }

    private static List<string> Keys(int count)
    {
        return [.. Enumerable.Range(1, count).Select(index => $"OPS-{index}")];
    }

    [Fact]
    public async Task Cloud_creates_an_issue_with_basic_auth_an_adf_description_and_the_assignee()
    {
        var fake = new FakeJiraHandler().Answer(HttpStatusCode.Created, """{"id":"1","key":"OPS-7"}""");
        var jira = Cloud() with { ExtraFields = """{"customfield_10100":"x"}""" };

        var result = await Client(fake, jira).CreateIssueAsync(
            new JiraIssueDraft("OPS", "Slow query", Text, "acc-1"), Ct);

        Assert.Equal("OPS-7", result.Value);
        var request = Assert.Single(fake.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://acme.atlassian.net/rest/api/3/issue", request.Uri.ToString());
        Assert.Equal(Basic("u@x:" + Token), request.Authorization);
        var fields = request.Json["fields"]!;
        Assert.Equal("OPS", (string?)fields["project"]!["key"]);
        Assert.Equal("Slow query", (string?)fields["summary"]);
        Assert.Equal("Task", (string?)fields["issuetype"]!["name"]);
        Assert.Equal("perf-sentinel", (string?)fields["labels"]![0]);
        Assert.Equal("doc", (string?)fields["description"]!["type"]);
        Assert.Equal("acc-1", (string?)fields["assignee"]!["accountId"]);
        Assert.Equal("x", (string?)fields["customfield_10100"]);
    }

    [Fact]
    public async Task Cloud_through_the_gateway_calls_api_atlassian_com_with_a_bearer()
    {
        var fake = new FakeJiraHandler().Answer(HttpStatusCode.Created, """{"key":"OPS-7"}""");

        await Client(fake, Cloud("abc")).CreateIssueAsync(new JiraIssueDraft("OPS", "S", Text, null), Ct);

        var request = Assert.Single(fake.Requests);
        Assert.StartsWith("https://api.atlassian.com/ex/jira/abc/rest/api/3/issue", request.Uri.ToString());
        Assert.Equal("Bearer " + Token, request.Authorization);
        Assert.Null(request.Json["fields"]!["assignee"]);
    }

    [Fact]
    public async Task A_project_overrides_the_issue_type_and_labels()
    {
        var fake = new FakeJiraHandler().Answer(HttpStatusCode.Created, """{"key":"WEB-1"}""");
        var jira = Cloud() with
        {
            Projects = new Dictionary<string, JiraProjectOptions>
            {
                ["WEB"] = new("Bug", ["web", "perf"], """{"customfield_9":{"id":"3"}}""")
            }
        };

        await Client(fake, jira).CreateIssueAsync(new JiraIssueDraft("WEB", "S", Text, null), Ct);

        var fields = fake.Requests[0].Json["fields"]!;
        Assert.Equal("Bug", (string?)fields["issuetype"]!["name"]);
        Assert.Equal(["web", "perf"], fields["labels"]!.AsArray().Select(label => (string?)label));
        Assert.Equal("3", (string?)fields["customfield_9"]!["id"]);
    }

    [Fact]
    public async Task Data_center_creates_an_issue_with_a_bearer_a_wiki_description_and_the_assignee_name()
    {
        var fake = new FakeJiraHandler().Answer(HttpStatusCode.Created, """{"key":"OPS-8"}""");

        var result = await Client(fake, DataCenter()).CreateIssueAsync(
            new JiraIssueDraft("OPS", "Slow query", Text, "ana"), Ct);

        Assert.Equal("OPS-8", result.Value);
        var request = Assert.Single(fake.Requests);
        Assert.Equal("https://jira.corp/jira/rest/api/2/issue", request.Uri.ToString());
        Assert.Equal("Bearer " + Token, request.Authorization);
        var fields = request.Json["fields"]!;
        Assert.Equal("Seen in prod.", (string?)fields["description"]);
        Assert.Equal("ana", (string?)fields["assignee"]!["name"]);
    }

    [Fact]
    public async Task An_issue_is_read_with_its_category_assignee_and_dates_in_utc_milliseconds()
    {
        var fake = new FakeJiraHandler().Answer(HttpStatusCode.OK, Issue(
            "NEW-7", "done", "Ana", "2026-11-28T10:15:30.000+0100", "2026-11-27T22:00:00.000-0500"));

        var result = await Client(fake, Cloud()).ReadIssueAsync("OPS-1", Ct);

        // The key is the one Jira answers with: a moved issue is known by its new key.
        var state = result.Value!;
        Assert.Equal("NEW-7", state.Key);
        Assert.Equal("done", state.Category);
        Assert.Equal("Ana", state.AssigneeDisplay);
        Assert.Equal(new DateTimeOffset(2026, 11, 28, 9, 15, 30, TimeSpan.Zero).ToUnixTimeMilliseconds(),
            state.StatusCategoryChangedMs);
        Assert.Equal(new DateTimeOffset(2026, 11, 28, 3, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds(),
            state.ResolutionMs);
        var request = Assert.Single(fake.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal(
            "https://acme.atlassian.net/rest/api/3/issue/OPS-1?fields=status,assignee,statuscategorychangedate,resolutiondate",
            request.Uri.ToString());
    }

    [Fact]
    public async Task An_issue_without_assignee_or_dates_reads_with_nulls()
    {
        var fake = new FakeJiraHandler().Answer(HttpStatusCode.OK, Issue("OPS-1", "indeterminate"));

        var state = (await Client(fake, DataCenter()).ReadIssueAsync("OPS-1", Ct)).Value!;

        Assert.Equal("indeterminate", state.Category);
        Assert.Null(state.AssigneeDisplay);
        Assert.Null(state.StatusCategoryChangedMs);
        Assert.Null(state.ResolutionMs);
        Assert.StartsWith("https://jira.corp/jira/rest/api/2/issue/OPS-1?", fake.Requests[0].Uri.ToString());
    }

    [Fact]
    public async Task Cloud_reads_120_keys_in_three_searches_of_50_and_follows_the_page_token()
    {
        var fake = new FakeJiraHandler()
            .Answer(HttpStatusCode.OK, Page([Issue("OPS-1", "done")], "tok-1"))
            .Answer(HttpStatusCode.OK, Page([Issue("OPS-2")]))
            .Answer(HttpStatusCode.OK, Page([Issue("OPS-51")]))
            .Answer(HttpStatusCode.OK, Page([Issue("OPS-101")]));

        var result = await Client(fake, Cloud()).ReadIssuesAsync(Keys(120), Ct);

        Assert.Equal(["OPS-1", "OPS-2", "OPS-51", "OPS-101"], result.Value!.Select(state => state.Key));
        Assert.Equal(4, fake.Requests.Count);
        Assert.All(fake.Requests, request =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("https://acme.atlassian.net/rest/api/3/search/jql", request.Uri.ToString());
            Assert.Equal(50, (int?)request.Json["maxResults"]);
            Assert.Equal(
                ["status", "assignee", "statuscategorychangedate", "resolutiondate"],
                request.Json["fields"]!.AsArray().Select(field => (string?)field));
        });
        Assert.StartsWith("key in (OPS-1, OPS-2,", (string?)fake.Requests[0].Json["jql"]);
        Assert.Null(fake.Requests[0].Json["nextPageToken"]);
        Assert.Equal("tok-1", (string?)fake.Requests[1].Json["nextPageToken"]);
        Assert.Equal(fake.Requests[0].Json["jql"]!.ToJsonString(), fake.Requests[1].Json["jql"]!.ToJsonString());
        Assert.StartsWith("key in (OPS-51,", (string?)fake.Requests[2].Json["jql"]);
        Assert.StartsWith("key in (OPS-101,", (string?)fake.Requests[3].Json["jql"]);
        Assert.EndsWith("OPS-120)", (string?)fake.Requests[3].Json["jql"]);
    }

    [Fact]
    public async Task Data_center_pages_with_start_at_until_the_total()
    {
        var first = Enumerable.Range(1, 30).Select(index => Issue($"OPS-{index}"));
        var second = Enumerable.Range(31, 20).Select(index => Issue($"OPS-{index}"));
        var fake = new FakeJiraHandler()
            .Answer(HttpStatusCode.OK, Page(first, total: 50))
            .Answer(HttpStatusCode.OK, Page(second, total: 50));

        var result = await Client(fake, DataCenter()).ReadIssuesAsync(Keys(50), Ct);

        Assert.Equal(50, result.Value!.Count);
        Assert.Equal(2, fake.Requests.Count);
        Assert.All(fake.Requests, request =>
            Assert.Equal("https://jira.corp/jira/rest/api/2/search", request.Uri.ToString()));
        Assert.Equal(0, (int?)fake.Requests[0].Json["startAt"]);
        Assert.Equal(30, (int?)fake.Requests[1].Json["startAt"]);
        Assert.Equal(50, (int?)fake.Requests[1].Json["maxResults"]);
    }

    [Fact]
    public async Task A_failed_search_stops_the_batches_and_carries_its_failure()
    {
        var fake = new FakeJiraHandler().Answer(HttpStatusCode.Unauthorized);

        var result = await Client(fake, Cloud()).ReadIssuesAsync(Keys(120), Ct);

        Assert.Equal(JiraFailure.Unauthorized, result.Failure);
        Assert.Single(fake.Requests);
    }

    [Fact]
    public async Task A_search_answer_without_issues_is_unreachable()
    {
        var fake = new FakeJiraHandler().Answer(HttpStatusCode.OK, """{"errorMessages":[]}""");

        var result = await Client(fake, DataCenter()).ReadIssuesAsync(Keys(3), Ct);

        Assert.Equal(JiraFailure.Unreachable, result.Failure);
    }

    [Fact]
    public async Task Reading_no_keys_calls_nothing()
    {
        var fake = new FakeJiraHandler();

        var result = await Client(fake, Cloud()).ReadIssuesAsync([], Ct);

        Assert.Empty(result.Value!);
        Assert.Empty(fake.Requests);
    }

    [Fact]
    public async Task Cloud_finds_the_assignable_people_by_query()
    {
        var fake = new FakeJiraHandler().Answer(HttpStatusCode.OK,
            """[{"accountId":"acc-1","displayName":"Ana"},{"displayName":"No id"}]""");

        var result = await Client(fake, Cloud()).FindAssignableAsync("OPS", "ana lopez&x", Ct);

        Assert.Equal([new JiraPerson("acc-1", "Ana")], result.Value);
        var request = Assert.Single(fake.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal(
            "https://acme.atlassian.net/rest/api/3/user/assignable/search?project=OPS&query=ana%20lopez%26x",
            request.Uri.AbsoluteUri);
    }

    [Fact]
    public async Task Data_center_finds_the_assignable_people_by_username()
    {
        var fake = new FakeJiraHandler().Answer(HttpStatusCode.OK, """[{"name":"ana","displayName":"Ana"}]""");

        var result = await Client(fake, DataCenter()).FindAssignableAsync("OPS", "ana", Ct);

        Assert.Equal([new JiraPerson("ana", "Ana")], result.Value);
        Assert.Equal("https://jira.corp/jira/rest/api/2/user/assignable/search?project=OPS&username=ana",
            fake.Requests[0].Uri.ToString());
    }

    [Fact]
    public async Task A_comment_is_adf_on_cloud_and_a_wiki_string_on_data_center()
    {
        var cloud = new FakeJiraHandler().Answer(HttpStatusCode.Created, """{"id":"9"}""");
        var center = new FakeJiraHandler().Answer(HttpStatusCode.Created, """{"id":"9"}""");

        var onCloud = await Client(cloud, Cloud()).AddCommentAsync("OPS-1", Text, Ct);
        var onCenter = await Client(center, DataCenter()).AddCommentAsync("OPS-1", Text, Ct);

        Assert.True(onCloud.Value);
        Assert.True(onCenter.Value);
        Assert.Equal("https://acme.atlassian.net/rest/api/3/issue/OPS-1/comment", cloud.Requests[0].Uri.ToString());
        Assert.Equal("doc", (string?)cloud.Requests[0].Json["body"]!["type"]);
        Assert.Equal("https://jira.corp/jira/rest/api/2/issue/OPS-1/comment", center.Requests[0].Uri.ToString());
        Assert.Equal("Seen in prod.", (string?)center.Requests[0].Json["body"]);
    }

    [Fact]
    public async Task A_relates_link_answers_true_on_an_empty_201()
    {
        var fake = new FakeJiraHandler().Answer(HttpStatusCode.Created);

        var result = await Client(fake, DataCenter()).LinkRelatesAsync("OPS-1", "OPS-2", Ct);

        Assert.True(result.Value);
        var request = Assert.Single(fake.Requests);
        Assert.Equal("https://jira.corp/jira/rest/api/2/issueLink", request.Uri.ToString());
        Assert.Equal("Relates", (string?)request.Json["type"]!["name"]);
        Assert.Equal("OPS-1", (string?)request.Json["inwardIssue"]!["key"]);
        Assert.Equal("OPS-2", (string?)request.Json["outwardIssue"]!["key"]);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, JiraFailure.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden, JiraFailure.Forbidden)]
    [InlineData(HttpStatusCode.NotFound, JiraFailure.NotFound)]
    [InlineData(HttpStatusCode.BadRequest, JiraFailure.Rejected)]
    [InlineData(HttpStatusCode.InternalServerError, JiraFailure.Unreachable)]
    [InlineData(HttpStatusCode.BadGateway, JiraFailure.Unreachable)]
    [InlineData(HttpStatusCode.TooManyRequests, JiraFailure.RateLimited)]
    [InlineData(HttpStatusCode.Redirect, JiraFailure.Rejected)]
    public async Task An_http_status_maps_to_its_failure(HttpStatusCode status, JiraFailure expected)
    {
        var fake = new FakeJiraHandler().Answer(status);

        var result = await Client(fake, Cloud()).ReadIssueAsync("OPS-1", Ct);

        Assert.Equal(expected, result.Failure);
        Assert.Null(result.Value);
    }

    [Theory]
    [InlineData("120", 120)]
    [InlineData("9999", 300)]
    [InlineData("Wed, 21 Oct 2026 07:28:00 GMT", null)]
    [InlineData(null, null)]
    public async Task A_429_carries_the_seconds_of_Jira_s_Retry_After_capped_at_five_minutes(
        string? header,
        int? expected)
    {
        var fake = new FakeJiraHandler().Answer((_, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = new StringContent("") };
            if (header is not null)
                response.Headers.TryAddWithoutValidation("Retry-After", header);
            return Task.FromResult(response);
        });

        var result = await Client(fake, Cloud()).CreateIssueAsync(new JiraIssueDraft("OPS", "Fix it", Text, null), Ct);

        Assert.Equal(JiraFailure.RateLimited, result.Failure);
        Assert.Equal(expected, result.RetryAfterSeconds);
    }

    [Fact]
    public async Task A_401_detail_never_carries_the_token_a_header_or_a_url()
    {
        var echoed = $$"""
                       {"errorMessages":["Bad credentials Authorization: Basic {{Convert.ToBase64String(Encoding.UTF8.GetBytes("u@x:" + Token))}} for https://acme.atlassian.net/rest/api/3/issue", "token {{Token}} refused"]}
                       """;
        var fake = new FakeJiraHandler().Answer(HttpStatusCode.Unauthorized, echoed);

        var result = await Client(fake, Cloud()).ReadIssueAsync("OPS-1", Ct);

        Assert.Equal(JiraFailure.Unauthorized, result.Failure);
        Assert.Contains("Bad credentials", result.Detail);
        Assert.DoesNotContain(Token, result.Detail);
        Assert.DoesNotContain(Convert.ToBase64String(Encoding.UTF8.GetBytes("u@x:" + Token)), result.Detail);
        Assert.DoesNotContain("Authorization", result.Detail, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("http", result.Detail, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_400_names_the_field_jira_refused()
    {
        var fake = new FakeJiraHandler().Answer(HttpStatusCode.BadRequest,
            """{"errorMessages":["Issue could not be created"],"errors":{"customfield_1":"required"}}""");

        var result = await Client(fake, Cloud()).CreateIssueAsync(new JiraIssueDraft("OPS", "S", Text, null), Ct);

        Assert.Equal(JiraFailure.Rejected, result.Failure);
        Assert.Contains("customfield_1", result.Detail);
        Assert.Contains("required", result.Detail);
        Assert.Contains("Issue could not be created", result.Detail);
    }

    [Fact]
    public async Task A_description_over_the_jira_limit_comes_back_rejected_with_a_readable_detail()
    {
        var fake = new FakeJiraHandler().Answer(HttpStatusCode.BadRequest,
            """{"errorMessages":[],"errors":{"description":"The entered text is too long. It exceeds the allowed limit of 32,767 characters."}}""");

        var result = await Client(fake, DataCenter()).CreateIssueAsync(new JiraIssueDraft("OPS", "S", Text, null), Ct);

        Assert.Equal(JiraFailure.Rejected, result.Failure);
        Assert.Equal("description: The entered text is too long. It exceeds the allowed limit of 32,767 characters.",
            result.Detail);
    }

    [Fact]
    public async Task A_detail_is_capped_at_500_characters()
    {
        var fake = new FakeJiraHandler().Answer(HttpStatusCode.BadRequest,
            $$"""{"errorMessages":["{{new string('x', 2000)}}"]}""");

        var result = await Client(fake, Cloud()).ReadIssueAsync("OPS-1", Ct);

        Assert.Equal(500, result.Detail!.Length);
    }

    [Fact]
    public async Task A_key_that_could_alter_the_jql_is_refused_before_any_call()
    {
        var fake = new FakeJiraHandler();
        var client = Client(fake, Cloud());

        var batch = await client.ReadIssuesAsync(["OPS-1", "X) OR project = Y"], Ct);
        var single = await client.ReadIssueAsync("../OPS-1", Ct);
        var comment = await client.AddCommentAsync("OPS-1?x", Text, Ct);
        var link = await client.LinkRelatesAsync("OPS-1", "ops-2", Ct);
        var created = await client.CreateIssueAsync(new JiraIssueDraft("ops", "S", Text, null), Ct);
        var people = await client.FindAssignableAsync("OPS&x", "ana", Ct);

        Assert.Equal(JiraFailure.Rejected, batch.Failure);
        Assert.Equal(JiraFailure.Rejected, single.Failure);
        Assert.Equal(JiraFailure.Rejected, comment.Failure);
        Assert.Equal(JiraFailure.Rejected, link.Failure);
        Assert.Equal(JiraFailure.Rejected, created.Failure);
        Assert.Equal(JiraFailure.Rejected, people.Failure);
        Assert.Empty(fake.Requests);
        Assert.DoesNotContain("OR", batch.Detail);
    }

    [Fact]
    public async Task A_connection_failure_is_unreachable_without_the_exception_text()
    {
        var fake = new FakeJiraHandler().Answer((_, _) =>
            throw new HttpRequestException("Name or service not known (jira.corp:443)"));

        var result = await Client(fake, DataCenter()).ReadIssueAsync("OPS-1", Ct);

        Assert.Equal(JiraFailure.Unreachable, result.Failure);
        Assert.DoesNotContain("jira.corp", result.Detail);
    }

    [Fact]
    public async Task A_late_answer_is_unreachable_and_the_callers_cancellation_still_throws()
    {
        var fake = new FakeJiraHandler()
            .Answer(async (_, token) =>
            {
                await Task.Delay(Timeout.Infinite, token);
                return new HttpResponseMessage();
            })
            .Answer(async (_, token) =>
            {
                await Task.Delay(Timeout.Infinite, token);
                return new HttpResponseMessage();
            });
        var client = Client(fake, Cloud(), TimeSpan.FromMilliseconds(100));

        var late = await client.ReadIssueAsync("OPS-1", Ct);
        using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        await cancelled.CancelAsync();

        Assert.Equal(JiraFailure.Unreachable, late.Failure);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.ReadIssueAsync("OPS-1", cancelled.Token));
    }

    [Fact]
    public async Task A_2xx_that_is_not_json_is_unreachable()
    {
        var fake = new FakeJiraHandler().Answer(HttpStatusCode.OK, "<html>Log in</html>");

        var result = await Client(fake, Cloud()).ReadIssueAsync("OPS-1", Ct);

        Assert.Equal(JiraFailure.Unreachable, result.Failure);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, JiraFailure.Unreachable)]
    [InlineData(HttpStatusCode.Unauthorized, JiraFailure.Unauthorized)]
    public async Task A_reply_with_an_unknown_charset_is_a_failure_not_an_exception(
        HttpStatusCode status, JiraFailure expected)
    {
        var fake = new FakeJiraHandler().Answer((_, _) => Task.FromResult(new HttpResponseMessage(status)
        {
            Content = new ByteArrayContent("<html>Log in</html>"u8.ToArray())
            {
                Headers = { { "Content-Type", "text/html; charset=bogus" } }
            }
        }));

        var result = await Client(fake, Cloud()).ReadIssueAsync("OPS-1", Ct);

        Assert.Equal(expected, result.Failure);
    }

    [Fact]
    public async Task A_reply_that_is_not_utf8_is_a_failure_not_an_exception()
    {
        var fake = new FakeJiraHandler().Answer((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent([0x7B, 0xFF, 0xFE, 0x7D])
        }));

        var result = await Client(fake, Cloud()).ReadIssueAsync("OPS-1", Ct);

        Assert.Equal(JiraFailure.Unreachable, result.Failure);
    }

    [Fact]
    public async Task The_client_is_registered_only_with_the_jira_section()
    {
        await using var off = new Support.HubApplicationFactory();
        await using var on = off.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Hub:Jira:Flavor", "DataCenter");
            builder.UseSetting("Hub:Jira:BaseUrl", "https://jira.corp");
            builder.UseSetting("Hub:Jira:Token", Token);
        });

        Assert.Null(off.Services.GetService<IJiraClient>());
        Assert.IsType<JiraClient>(on.Services.GetRequiredService<IJiraClient>());
    }
}
