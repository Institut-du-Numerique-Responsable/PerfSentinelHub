using PerfSentinelHub.Api;

namespace PerfSentinelHub.Jira;

/// <summary>
///     How the Hub's last calls to Jira went, for <c>/api/status</c>: the problem code of the failure that stands
///     (<c>jira_unauthorized</c>, <c>jira_forbidden</c>, <c>jira_unreachable</c> or
///     <c>jira_rate_limited</c>), null since a success, and when
///     Jira last answered. The sync writes it, and each write tells whether the state changed, so the sync logs
///     a transition once rather than every pass.
/// </summary>
public sealed class JiraHealth
{
    private long _lastSuccessAtMs = -1;
    private volatile string? _lastError;

    public string? LastError => _lastError;

    public long? LastSuccessAtMs => Interlocked.Read(ref _lastSuccessAtMs) is var at and >= 0 ? at : null;

    /// <summary>Records an answer; true when it ends a failure.</summary>
    public bool Succeeded(long nowMs)
    {
        Interlocked.Exchange(ref _lastSuccessAtMs, nowMs);
        return Interlocked.Exchange(ref _lastError, null) is not null;
    }

    /// <summary>Records a failure; true when it is not the one that already stood.</summary>
    public bool Failed(string code)
    {
        return Interlocked.Exchange(ref _lastError, code) != code;
    }

    /// <summary>The problem code of a failure that stops a pass, null for one that concerns a single ticket.</summary>
    public static string? Code(JiraFailure? failure)
    {
        return failure switch
        {
            JiraFailure.Unauthorized => ProblemCodes.JiraUnauthorized,
            JiraFailure.Forbidden => ProblemCodes.JiraForbidden,
            JiraFailure.Unreachable => ProblemCodes.JiraUnreachable,
            JiraFailure.RateLimited => ProblemCodes.JiraRateLimited,
            _ => null
        };
    }
}
