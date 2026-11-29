namespace PerfSentinelHub.Jira;

public static class JiraSync
{
    // What the sync worker signs its writes with, where a person's identity would go.
    public const string Identity = "jira-sync";

    // How long a done ticket is still read, so a ticket reopened in Jira reopens its action.
    public static readonly TimeSpan ReopenWindow = TimeSpan.FromDays(30);
}
