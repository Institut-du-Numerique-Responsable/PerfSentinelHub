using PerfSentinelHub.Storage;

namespace PerfSentinelHub.Jira;

/// <summary>How a ticket's state reads as an action, and which findings are twins.</summary>
public static class JiraRules
{
    /// <summary>The action status of a statusCategory key. An unknown key reads as work under way.</summary>
    public static string ActionStatus(string category)
    {
        return category switch
        {
            "new" => ActionStatuses.Todo,
            "done" => ActionStatuses.Done,
            _ => ActionStatuses.InProgress
        };
    }

    /// <summary>
    ///     When a ticket went done: the category change, else the resolution, else what was already
    ///     known, else now. Null while the ticket is not done, a reopened one included.
    /// </summary>
    public static long? DoneAtMs(JiraIssueState state, long? previousDoneAtMs, long nowMs)
    {
        if (state.Category != "done")
            return null;
        return state.StatusCategoryChangedMs ?? state.ResolutionMs ?? previousDoneAtMs ?? nowMs;
    }

    /// <summary>The tail a signature shares with its twins: everything after its type, null without one.</summary>
    public static string? TwinKey(string signature)
    {
        var colon = signature.IndexOf(':');
        return colon < 0 ? null : signature[(colon + 1)..];
    }

    /// <summary>Two signatures of the same service, endpoint and template hash that differ by type only.</summary>
    public static bool AreTwins(string a, string b)
    {
        var key = TwinKey(a);
        return key is not null && key == TwinKey(b) && a != b;
    }
}
