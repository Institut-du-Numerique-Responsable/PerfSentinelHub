using System.Collections.Concurrent;
using PerfSentinelHub.Jira;

namespace PerfSentinelHub.Tests.Support;

/// <summary>
///     A Jira behind the client contract: it numbers the issues it creates in their project, knows the
///     issues a test gives it, and records every call. <c>CreateGate</c>, when set, holds each create until
///     the test releases it, and <c>CreateFailure</c> makes every create fail. <c>ReadFailure</c> and
///     <c>CommentFailure</c> do the same for reads and comments, <c>CommentException</c> makes a comment
///     throw, and <c>RejectUnknownKeys</c> fails a batch that asks for a key it does not know, as Jira's
///     JQL does.
/// </summary>
internal sealed class FakeJiraClient : IJiraClient
{
    private int _next;

    public ConcurrentQueue<JiraIssueDraft> Created { get; } = new();
    public ConcurrentQueue<(string From, string To)> Links { get; } = new();
    public ConcurrentQueue<(string Project, string Query)> Searches { get; } = new();
    public ConcurrentDictionary<string, JiraIssueState> Issues { get; } = new(StringComparer.Ordinal);
    public List<JiraPerson> Assignable { get; } = [];
    public ConcurrentQueue<IReadOnlyList<string>> Batches { get; } = new();
    public ConcurrentQueue<(string Key, JiraText Body)> Comments { get; } = new();
    public (JiraFailure Failure, string? Detail)? CreateFailure { get; set; }
    public int? CreateRetryAfterSeconds { get; set; }
    public JiraFailure? ReadFailure { get; set; }
    public JiraFailure? CommentFailure { get; set; }
    public Exception? CommentException { get; set; }
    public bool RejectUnknownKeys { get; set; }
    public TaskCompletionSource? CreateGate { get; set; }

    private int _calls;

    // Every call, of any kind.
    public int Calls => Volatile.Read(ref _calls);

    public async Task<JiraResult<string>> CreateIssueAsync(JiraIssueDraft draft, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _calls);
        Created.Enqueue(draft);
        if (CreateGate is { } gate)
            await gate.Task.WaitAsync(cancellationToken);
        if (CreateFailure is { } failure)
            return JiraResult<string>.Failed(failure.Failure, failure.Detail) with
            {
                RetryAfterSeconds = CreateRetryAfterSeconds
            };
        var key = draft.ProjectKey + "-" + (100 + Interlocked.Increment(ref _next));
        Issues[key] = new JiraIssueState(key, "new", null, null, null);
        return JiraResult<string>.Success(key);
    }

    public Task<JiraResult<JiraIssueState>> ReadIssueAsync(string key, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _calls);
        if (ReadFailure is { } failure)
            return Task.FromResult(JiraResult<JiraIssueState>.Failed(failure, null));
        return Task.FromResult(Issues.TryGetValue(key, out var state)
            ? JiraResult<JiraIssueState>.Success(state)
            : JiraResult<JiraIssueState>.Failed(JiraFailure.NotFound, null));
    }

    public Task<JiraResult<IReadOnlyList<JiraIssueState>>> ReadIssuesAsync(
        IReadOnlyList<string> keys,
        CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _calls);
        Batches.Enqueue([.. keys]);
        if (ReadFailure is not null || (RejectUnknownKeys && !keys.All(Issues.ContainsKey)))
            return Task.FromResult(
                JiraResult<IReadOnlyList<JiraIssueState>>.Failed(ReadFailure ?? JiraFailure.Rejected, null));
        IReadOnlyList<JiraIssueState> found = [.. keys.Where(Issues.ContainsKey).Select(key => Issues[key])];
        return Task.FromResult(JiraResult<IReadOnlyList<JiraIssueState>>.Success(found));
    }

    public Task<JiraResult<IReadOnlyList<JiraPerson>>> FindAssignableAsync(
        string projectKey,
        string query,
        CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _calls);
        Searches.Enqueue((projectKey, query));
        return Task.FromResult(JiraResult<IReadOnlyList<JiraPerson>>.Success([.. Assignable]));
    }

    public Task<JiraResult<bool>> AddCommentAsync(string key, JiraText body, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _calls);
        if (CommentException is { } exception)
            return Task.FromException<JiraResult<bool>>(exception);
        if (CommentFailure is { } failure)
            return Task.FromResult(JiraResult<bool>.Failed(failure, null));
        Comments.Enqueue((key, body));
        return Task.FromResult(JiraResult<bool>.Success(true));
    }

    public Task<JiraResult<bool>> LinkRelatesAsync(string fromKey, string toKey, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _calls);
        Links.Enqueue((fromKey, toKey));
        return Task.FromResult(JiraResult<bool>.Success(true));
    }
}
