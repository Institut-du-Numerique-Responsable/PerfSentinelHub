using System.Collections.Concurrent;
using PerfSentinelHub.Jira;

namespace PerfSentinelHub.Tests.Support;

/// <summary>
///     A Jira behind the client contract: it numbers the issues it creates in their project, knows the
///     issues a test gives it, and records every call. <c>CreateGate</c>, when set, holds each create until
///     the test releases it, and <c>CreateFailure</c> makes every create fail.
/// </summary>
internal sealed class FakeJiraClient : IJiraClient
{
    private int _next;

    public ConcurrentQueue<JiraIssueDraft> Created { get; } = new();
    public ConcurrentQueue<(string From, string To)> Links { get; } = new();
    public ConcurrentQueue<(string Project, string Query)> Searches { get; } = new();
    public ConcurrentDictionary<string, JiraIssueState> Issues { get; } = new(StringComparer.Ordinal);
    public List<JiraPerson> Assignable { get; } = [];
    public (JiraFailure Failure, string? Detail)? CreateFailure { get; set; }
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
            return JiraResult<string>.Failed(failure.Failure, failure.Detail);
        var key = draft.ProjectKey + "-" + (100 + Interlocked.Increment(ref _next));
        Issues[key] = new JiraIssueState(key, "new", null, null, null);
        return JiraResult<string>.Success(key);
    }

    public Task<JiraResult<JiraIssueState>> ReadIssueAsync(string key, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _calls);
        return Task.FromResult(Issues.TryGetValue(key, out var state)
            ? JiraResult<JiraIssueState>.Success(state)
            : JiraResult<JiraIssueState>.Failed(JiraFailure.NotFound, null));
    }

    public Task<JiraResult<IReadOnlyList<JiraIssueState>>> ReadIssuesAsync(
        IReadOnlyList<string> keys,
        CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _calls);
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
        return Task.FromResult(JiraResult<bool>.Success(true));
    }

    public Task<JiraResult<bool>> LinkRelatesAsync(string fromKey, string toKey, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _calls);
        Links.Enqueue((fromKey, toKey));
        return Task.FromResult(JiraResult<bool>.Success(true));
    }
}
