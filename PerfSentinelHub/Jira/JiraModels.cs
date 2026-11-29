using System.Text.Json.Serialization;
using PerfSentinelHub.Configuration;
using PerfSentinelHub.Storage;

namespace PerfSentinelHub.Jira;

public enum JiraFailure
{
    Unauthorized,
    Forbidden,
    NotFound,
    Rejected,
    Unreachable,

    /// <summary>A 429: Jira processed nothing and asks the Hub to slow down.</summary>
    RateLimited
}

/// <summary>
///     What a Jira call answered: a value, or the failure with Jira's own explanation. Detail holds the
///     errorMessages and errors of the answer, cleaned: 500 characters at most, no URL, no token, no header.
/// </summary>
public sealed record JiraResult<T>(T? Value, JiraFailure? Failure, string? Detail)
{
    /// <summary>The seconds of a 429's Retry-After, capped at 300; null for any other answer or a date.</summary>
    public int? RetryAfterSeconds { get; init; }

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

/// <summary>
///     A ticket link as the Hub shows it: the key and its page in Jira, the link's state (linked or broken), and
///     what the last read of the ticket found. Category is the statusCategory key, as stored. A frozen
///     management report keeps the key and the category alone, so the rest is left out when null.
/// </summary>
public sealed record JiraLinkView(
    string IssueKey,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    Uri? Url,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? State,
    string? Category,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? AssigneeDisplay,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    long? ReadAtMs)
{
    /// <summary>The view of a stored link, null for none, for a reservation Jira has not answered, or without a site.</summary>
    public static JiraLinkView? Of(JiraLinkRow? link, JiraOptions? jira)
    {
        if (link is not { IssueKey.Length: > 0 } || jira?.Browse(link.IssueKey) is not { } url)
            return null;
        return new JiraLinkView(link.IssueKey, url, link.State, link.Category, link.AssigneeDisplay, link.ReadAtMs);
    }
}
