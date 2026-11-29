using PerfSentinelHub.Jira;

namespace PerfSentinelHub.Tests.Jira;

public sealed class JiraRulesTests
{
    private const long Now = 9_000;

    private static JiraIssueState State(string category, long? changed = null, long? resolution = null)
    {
        return new JiraIssueState("PERF-1", category, null, changed, resolution);
    }

    [Theory]
    [InlineData("new", "todo")]
    [InlineData("indeterminate", "in_progress")]
    [InlineData("done", "done")]
    [InlineData("undefined", "in_progress")]
    public void A_category_maps_to_an_action_status(string category, string status)
    {
        Assert.Equal(status, JiraRules.ActionStatus(category));
    }

    [Fact]
    public void Done_at_takes_the_category_change_first()
    {
        Assert.Equal(1_000, JiraRules.DoneAtMs(State("done", 1_000, 2_000), 3_000, Now));
    }

    [Fact]
    public void Done_at_falls_back_to_the_resolution()
    {
        Assert.Equal(2_000, JiraRules.DoneAtMs(State("done", resolution: 2_000), 3_000, Now));
    }

    [Fact]
    public void Done_at_falls_back_to_the_previous_value()
    {
        Assert.Equal(3_000, JiraRules.DoneAtMs(State("done"), 3_000, Now));
    }

    [Fact]
    public void Done_at_falls_back_to_now()
    {
        Assert.Equal(Now, JiraRules.DoneAtMs(State("done"), null, Now));
    }

    [Fact]
    public void A_reopened_ticket_has_no_done_at()
    {
        Assert.Null(JiraRules.DoneAtMs(State("indeterminate", 1_000, 2_000), 3_000, Now));
    }

    [Fact]
    public void The_twin_key_is_everything_after_the_type()
    {
        Assert.Equal("svc:GET /a:ab12", JiraRules.TwinKey("n_plus_one_sql:svc:GET /a:ab12"));
        Assert.Null(JiraRules.TwinKey("bare"));
    }

    [Fact]
    public void Twins_share_the_tail_and_differ_by_type()
    {
        Assert.True(JiraRules.AreTwins("n_plus_one_sql:s:e:h", "redundant_sql:s:e:h"));
        Assert.False(JiraRules.AreTwins("n_plus_one_sql:s:e:h", "redundant_sql:s:e:other"));
        Assert.False(JiraRules.AreTwins("n_plus_one_sql:s:e:h", "n_plus_one_sql:s:e:h"));
        Assert.False(JiraRules.AreTwins("bare", "bare"));
    }
}
