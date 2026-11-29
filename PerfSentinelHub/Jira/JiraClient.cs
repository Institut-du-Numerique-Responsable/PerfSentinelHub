using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using PerfSentinelHub.Configuration;

namespace PerfSentinelHub.Jira;

/// <summary>
///     Talks to Jira Cloud and Data Center. One class: the two flavors differ by a path, an auth scheme, the text
///     format, the person field and the search paging, and each of those is a switch on the flavor below. Every
///     call goes to <see cref="JiraOptions.ApiRoot" /> and nowhere else, redirects are never followed, and a
///     failure carries Jira's own explanation with the token, any header and any URL taken out of it.
/// </summary>
public sealed partial class JiraClient(IHttpClientFactory clients, IOptions<HubOptions> options) : IJiraClient
{
    public const string ClientName = "jira";

    private const int BatchSize = 50;
    private const int DetailLimit = 500;
    private const long BodyLimit = 8 * 1024 * 1024;
    private const string FieldsKey = "fields";
    private const string Unreadable = "Jira's answer could not be read.";
    private const int MaxRetryAfterSeconds = 300;
    private static readonly string[] IssueFields = ["status", "assignee", "statuscategorychangedate", "resolutiondate"];

    private readonly JiraOptions _jira = options.Value.Jira
                                         ?? throw new InvalidOperationException("Hub:Jira is not configured.");

    private bool IsCloud => _jira.Flavor == JiraFlavor.Cloud;

    public Task<JiraResult<string>> CreateIssueAsync(JiraIssueDraft draft, CancellationToken cancellationToken)
    {
        return JiraOptions.IsProjectKey(draft.ProjectKey)
            ? CallAsync(HttpMethod.Post, "issue", IssueBody(draft),
                node => Text(At(node, "key")) is { } key
                    ? JiraResult<string>.Success(key)
                    : JiraResult<string>.Failed(JiraFailure.Unreachable, Unreadable),
                cancellationToken)
            : Refused<string>();
    }

    public Task<JiraResult<JiraIssueState>> ReadIssueAsync(string key, CancellationToken cancellationToken)
    {
        return IsIssueKey(key)
            ? CallAsync(HttpMethod.Get, $"issue/{key}?fields={string.Join(',', IssueFields)}", null,
                node => StateOf(node) is { } state
                    ? JiraResult<JiraIssueState>.Success(state)
                    : JiraResult<JiraIssueState>.Failed(JiraFailure.Unreachable, Unreadable),
                cancellationToken)
            : Refused<JiraIssueState>();
    }

    public async Task<JiraResult<IReadOnlyList<JiraIssueState>>> ReadIssuesAsync(
        IReadOnlyList<string> keys,
        CancellationToken cancellationToken)
    {
        // Each key goes into a JQL string: one that is not a plain issue key never gets that far.
        if (!keys.All(IsIssueKey))
            return Refusal<IReadOnlyList<JiraIssueState>>();
        var states = new List<JiraIssueState>();
        foreach (var batch in keys.Chunk(BatchSize))
        {
            var search = await SearchAsync(batch, states, cancellationToken);
            if (search.Failure is { } failure)
                return JiraResult<IReadOnlyList<JiraIssueState>>.Failed(failure, search.Detail);
        }

        return JiraResult<IReadOnlyList<JiraIssueState>>.Success(states);
    }

    public Task<JiraResult<IReadOnlyList<JiraPerson>>> FindAssignableAsync(
        string projectKey,
        string query,
        CancellationToken cancellationToken)
    {
        var search = IsCloud ? "query" : "username";
        return JiraOptions.IsProjectKey(projectKey)
            ? CallAsync(HttpMethod.Get,
                $"user/assignable/search?project={projectKey}&{search}={Uri.EscapeDataString(query)}", null,
                node => JiraResult<IReadOnlyList<JiraPerson>>.Success(PeopleOf(node)), cancellationToken)
            : Refused<IReadOnlyList<JiraPerson>>();
    }

    public Task<JiraResult<bool>> AddCommentAsync(string key, JiraText body, CancellationToken cancellationToken)
    {
        return IsIssueKey(key)
            ? DoneAsync(HttpMethod.Post, $"issue/{key}/comment", new JsonObject { ["body"] = Body(body) },
                cancellationToken)
            : Refused<bool>();
    }

    public Task<JiraResult<bool>> LinkRelatesAsync(string fromKey, string toKey, CancellationToken cancellationToken)
    {
        return IsIssueKey(fromKey) && IsIssueKey(toKey)
            ? DoneAsync(HttpMethod.Post, "issueLink", new JsonObject
            {
                ["type"] = new JsonObject { ["name"] = "Relates" },
                ["inwardIssue"] = new JsonObject { ["key"] = fromKey },
                ["outwardIssue"] = new JsonObject { ["key"] = toKey }
            }, cancellationToken)
            : Refused<bool>();
    }

    // The same pattern as the project key's, for an issue: nothing a JQL string or a URL could not carry.
    // \z, not $: the latter lets a trailing newline through.
    [GeneratedRegex(@"^[A-Z][A-Z0-9_]*-[0-9]+\z")]
    private static partial Regex IssueKeyShape();

    // Jira writes an offset as +0100, which DateTimeOffset reads only as +01:00.
    [GeneratedRegex(@"([+-]\d{2})(\d{2})\z")]
    private static partial Regex OffsetWithoutColon();

    [GeneratedRegex(@"https?://\S+", RegexOptions.IgnoreCase)]
    private static partial Regex UrlShape();

    [GeneratedRegex(@"authorization(\s*:\s*(basic|bearer)?\s*\S*)?", RegexOptions.IgnoreCase)]
    private static partial Regex HeaderShape();

    [GeneratedRegex(@"[\s\p{Cc}]+")]
    private static partial Regex Whitespace();

    private static bool IsIssueKey(string key)
    {
        return IssueKeyShape().IsMatch(key);
    }

    private static JiraResult<T> Refusal<T>()
    {
        return JiraResult<T>.Failed(JiraFailure.Rejected, "Not a Jira issue or project key.");
    }

    private static Task<JiraResult<T>> Refused<T>()
    {
        return Task.FromResult(Refusal<T>());
    }

    private Task<JiraResult<bool>> DoneAsync(
        HttpMethod method,
        string path,
        JsonNode body,
        CancellationToken cancellationToken)
    {
        return CallAsync(method, path, body, _ => JiraResult<bool>.Success(true), cancellationToken);
    }

    private JsonObject IssueBody(JiraIssueDraft draft)
    {
        var (issueType, labels, extraFields) = _jira.Settings(draft.ProjectKey);
        // The operator's extra fields first, so the fields the Hub sets itself always win.
        var fields = extraFields ?? new JsonObject();
        fields["project"] = new JsonObject { ["key"] = draft.ProjectKey };
        fields["summary"] = draft.Summary;
        fields["issuetype"] = new JsonObject { ["name"] = issueType };
        fields["labels"] = Strings(labels);
        fields["description"] = Body(draft.Description);
        if (draft.AssigneeId is not null)
            fields["assignee"] = new JsonObject { [IsCloud ? "accountId" : "name"] = draft.AssigneeId };
        return new JsonObject { [FieldsKey] = fields };
    }

    // ADF on Cloud, wiki markup on Data Center.
    private JsonNode Body(JiraText text)
    {
        return IsCloud ? JiraAdf.Render(text) : JsonValue.Create(JiraWikiMarkup.Render(text));
    }

    // JsonArray.Add<T> is not AOT safe: typed as JsonNode?, the spread binds to Add(JsonNode?) instead.
    private static JsonArray Strings(IEnumerable<string> values)
    {
        return [.. values.Select(JsonNode? (value) => JsonValue.Create(value))];
    }

    // One batch of keys, page after page. A page with no issue ends the walk, and a batch asks for 50 issues at
    // most: more pages than keys is a server repeating itself.
    private async Task<JiraResult<bool>> SearchAsync(
        string[] batch,
        List<JiraIssueState> states,
        CancellationToken cancellationToken)
    {
        var jql = "key in (" + string.Join(", ", batch) + ")";
        string? token = null;
        var startAt = 0;
        for (var pages = 0; pages < batch.Length; pages++)
        {
            var reply = await CallAsync(HttpMethod.Post, IsCloud ? "search/jql" : "search",
                SearchBody(jql, token, startAt), ReadPage, cancellationToken);
            if (reply.Failure is { } failure)
                return JiraResult<bool>.Failed(failure, reply.Detail);
            var page = reply.Value!;
            states.AddRange(page.Issues);
            startAt += page.Issues.Count;
            token = page.NextPageToken;
            if (page.Issues.Count == 0 || (IsCloud ? token is null : startAt >= page.Total))
                break;
        }

        return JiraResult<bool>.Success(true);
    }

    private JsonObject SearchBody(string jql, string? nextPageToken, int startAt)
    {
        var body = new JsonObject { ["jql"] = jql, [FieldsKey] = Strings(IssueFields), ["maxResults"] = BatchSize };
        if (!IsCloud)
            body["startAt"] = startAt;
        else if (nextPageToken is not null)
            body["nextPageToken"] = nextPageToken;
        return body;
    }

    private static JiraResult<SearchPage> ReadPage(JsonNode? node)
    {
        if (At(node, "issues") is not JsonArray issues)
            return JiraResult<SearchPage>.Failed(JiraFailure.Unreachable, Unreadable);
        var total = At(node, "total") is JsonValue value && value.TryGetValue<int>(out var count) ? count : 0;
        return JiraResult<SearchPage>.Success(new SearchPage(
            [.. issues.Select(StateOf).OfType<JiraIssueState>()], Text(At(node, "nextPageToken")), total));
    }

    private static JiraIssueState? StateOf(JsonNode? issue)
    {
        return Text(At(issue, "key")) is not { } key
            ? null
            : new JiraIssueState(
                key,
                Text(At(issue, FieldsKey, "status", "statusCategory", "key")) ?? "undefined",
                Text(At(issue, FieldsKey, "assignee", "displayName")),
                Millis(Text(At(issue, FieldsKey, "statuscategorychangedate"))),
                Millis(Text(At(issue, FieldsKey, "resolutiondate"))));
    }

    private IReadOnlyList<JiraPerson> PeopleOf(JsonNode? node)
    {
        var idField = IsCloud ? "accountId" : "name";
        return node is not JsonArray users
            ? []
            : [.. users.Select(user => Text(At(user, idField)) is { } id
                    ? new JiraPerson(id, Text(At(user, "displayName")) ?? id)
                    : null)
                .OfType<JiraPerson>()];
    }

    private static long? Millis(string? jiraDate)
    {
        return jiraDate is not null &&
               DateTimeOffset.TryParse(OffsetWithoutColon().Replace(jiraDate, "$1:$2"),
                   CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date)
            ? date.ToUnixTimeMilliseconds()
            : null;
    }

    // The child at a path, or null at the first step that is not an object holding it: the answer is Jira's, and
    // an indexer on any other node would throw.
    private static JsonNode? At(JsonNode? node, params string[] path)
    {
        return path.Aggregate(node, (current, name) => current is JsonObject parent ? parent[name] : null);
    }

    private static string? Text(JsonNode? node)
    {
        return node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
    }

    private async Task<JiraResult<T>> CallAsync<T>(
        HttpMethod method,
        string path,
        JsonNode? body,
        Func<JsonNode?, JiraResult<T>> read,
        CancellationToken cancellationToken)
    {
        var address = new Uri(_jira.ApiRoot, (IsCloud ? "rest/api/3/" : "rest/api/2/") + path);
        using var request = new HttpRequestMessage(method, address);
        request.Headers.Authorization = Authorization();
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (body is not null)
            request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(options.Value.HttpTimeout);
        try
        {
            using var response = await clients.CreateClient(ClientName)
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            await response.Content.LoadIntoBufferAsync(BodyLimit, limit.Token);
            var answer = Parse(await response.Content.ReadAsByteArrayAsync(limit.Token));
            return response.IsSuccessStatusCode
                ? read(answer)
                : Failure<T>(response.StatusCode, answer, response.Headers.RetryAfter?.Delta);
        }
        catch (Exception exception) when (exception is HttpRequestException ||
                                          (exception is OperationCanceledException &&
                                           !cancellationToken.IsCancellationRequested))
        {
            // Fixed text: the exception names the host, and the request line it was sent on.
            return JiraResult<T>.Failed(JiraFailure.Unreachable, "Jira could not be reached in time.");
        }
    }

    private AuthenticationHeaderValue Authorization()
    {
        return IsCloud && _jira.CloudId is null
            ? new AuthenticationHeaderValue("Basic", Credentials())
            : new AuthenticationHeaderValue("Bearer", _jira.Token);
    }

    private string Credentials()
    {
        return Convert.ToBase64String(Encoding.UTF8.GetBytes($"{_jira.User}:{_jira.Token}"));
    }

    // The bytes, not a string: JSON is UTF-8 (RFC 8259), and ReadAsStringAsync throws on a charset it does not
    // know, such as the charset=bogus of a proxy's or a login page's reply. Invalid UTF-8 is a JsonException.
    private static JsonNode? Parse(byte[] utf8)
    {
        try
        {
            return utf8.Length == 0 ? null : JsonNode.Parse(utf8);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // 5xx is Jira not being there right now, 429 Jira processing nothing until later, anything else not listed
    // Jira refusing the request. Only the seconds form of a 429's Retry-After is kept, a date is not.
    private JiraResult<T> Failure<T>(HttpStatusCode status, JsonNode? answer, TimeSpan? retryAfter)
    {
        var failure = status switch
        {
            HttpStatusCode.Unauthorized => JiraFailure.Unauthorized,
            HttpStatusCode.Forbidden => JiraFailure.Forbidden,
            HttpStatusCode.NotFound => JiraFailure.NotFound,
            HttpStatusCode.TooManyRequests => JiraFailure.RateLimited,
            >= HttpStatusCode.InternalServerError => JiraFailure.Unreachable,
            _ => JiraFailure.Rejected
        };
        return JiraResult<T>.Failed(failure, Detail(status, answer)) with
        {
            RetryAfterSeconds = failure == JiraFailure.RateLimited && retryAfter is { } delay
                ? (int)Math.Min(delay.TotalSeconds, MaxRetryAfterSeconds)
                : null
        };
    }

    // The errorMessages and the errors Jira wrote, as "field: message", else the status alone.
    private string Detail(HttpStatusCode status, JsonNode? answer)
    {
        var parts = new List<string?>();
        if (At(answer, "errorMessages") is JsonArray messages)
            parts.AddRange(messages.Select(Text));
        if (At(answer, "errors") is JsonObject errors)
            parts.AddRange(errors.Select(error => Text(error.Value) is { } text ? $"{error.Key}: {text}" : null));
        parts.Add(Text(At(answer, "message")));
        var detail = Clean(string.Join("; ", parts.OfType<string>().Where(part => part.Length > 0)));
        return detail.Length > 0 ? detail : $"HTTP {(int)status}";
    }

    // Jira can echo what it was sent, and the detail travels on to an operator's screen: the credentials, any
    // header and any URL are taken out, then the text is flattened to one line and cut.
    private string Clean(string text)
    {
        text = text.Replace(Credentials(), "[redacted]", StringComparison.Ordinal)
            .Replace(_jira.Token!, "[redacted]", StringComparison.Ordinal);
        text = Whitespace().Replace(HeaderShape().Replace(UrlShape().Replace(text, "[url]"), "[header]"), " ").Trim();
        if (text.Length <= DetailLimit)
            return text;
        var end = char.IsHighSurrogate(text[DetailLimit - 1]) ? DetailLimit - 1 : DetailLimit;
        return text[..end];
    }

    private sealed record SearchPage(IReadOnlyList<JiraIssueState> Issues, string? NextPageToken, int Total);
}
