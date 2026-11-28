namespace PerfSentinelHub.Jira;

public interface IJiraClient
{
    /// <summary>Creates the issue and answers its key.</summary>
    Task<JiraResult<string>> CreateIssueAsync(JiraIssueDraft draft, CancellationToken cancellationToken);

    /// <summary>
    ///     Reads one issue. A moved issue answers under its new key: the key of the state is the one Jira
    ///     knows it by, which is not always the one asked for.
    /// </summary>
    Task<JiraResult<JiraIssueState>> ReadIssueAsync(string key, CancellationToken cancellationToken);

    /// <summary>
    ///     Reads the issues in batches. An issue the search does not return is absent from the list, with no
    ///     failure: a moved one is, so the caller reads it alone.
    /// </summary>
    Task<JiraResult<IReadOnlyList<JiraIssueState>>> ReadIssuesAsync(
        IReadOnlyList<string> keys, CancellationToken cancellationToken);

    Task<JiraResult<IReadOnlyList<JiraPerson>>> FindAssignableAsync(
        string projectKey, string query, CancellationToken cancellationToken);

    Task<JiraResult<bool>> AddCommentAsync(string key, JiraText body, CancellationToken cancellationToken);

    Task<JiraResult<bool>> LinkRelatesAsync(string fromKey, string toKey, CancellationToken cancellationToken);
}
