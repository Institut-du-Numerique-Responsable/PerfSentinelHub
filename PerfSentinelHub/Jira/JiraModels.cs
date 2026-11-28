namespace PerfSentinelHub.Jira;

public enum JiraFailure
{
    Unauthorized,
    Forbidden,
    NotFound,
    Rejected,
    Unreachable
}

/// <summary>
///     What a Jira call answered: a value, or the failure with Jira's own explanation. Detail holds the
///     errorMessages and errors of the answer, cleaned: 500 characters at most, no URL, no token, no header.
/// </summary>
public sealed record JiraResult<T>(T? Value, JiraFailure? Failure, string? Detail)
{
    public static JiraResult<T> Success(T value)
    {
        return new JiraResult<T>(value, null, null);
    }

    public static JiraResult<T> Failed(JiraFailure failure, string? detail)
    {
        return new JiraResult<T>(default, failure, detail);
    }
}

public sealed record JiraIssueDraft(string ProjectKey, string Summary, JiraText Description, string? AssigneeId);

/// <summary>
///     An issue as the sync reads it. Category is Jira's statusCategory key (new, indeterminate, done, or
///     undefined): the key, never the name, which an administrator can rename. The dates are UTC milliseconds.
/// </summary>
public sealed record JiraIssueState(
    string Key,
    string Category,
    string? AssigneeDisplay,
    long? StatusCategoryChangedMs,
    long? ResolutionMs);

/// <summary>A person a ticket can go to. Id is the accountId on Cloud and the name on Data Center.</summary>
public sealed record JiraPerson(string Id, string Display);
