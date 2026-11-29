namespace PerfSentinelHub.Jira;

/// <summary>
///     How the Hub's last calls to Jira went, for <c>/api/status</c>: the problem code of the failure that stands
///     (<c>jira_unauthorized</c>, <c>jira_forbidden</c> or <c>jira_unreachable</c>), null since a success, and when
///     Jira last answered. The sync writes it.
/// </summary>
public sealed class JiraHealth
{
    private long _lastSuccessAtMs = -1;
    private volatile string? _lastError;

    public string? LastError => _lastError;

    public long? LastSuccessAtMs => Interlocked.Read(ref _lastSuccessAtMs) is var at and >= 0 ? at : null;

    public void Succeeded(long nowMs)
    {
        Interlocked.Exchange(ref _lastSuccessAtMs, nowMs);
        _lastError = null;
    }

    public void Failed(string code)
    {
        _lastError = code;
    }
}
