using PerfSentinelHub.Recaps;

namespace PerfSentinelHub.Tests.Recaps;

public sealed class ActionConfirmationTests
{
    private const int Done = 100;

    [Fact]
    public void The_done_day_is_ignored()
    {
        Assert.Equal("confirmed", ActionConfirmation.Judge(Done, [Done], [Done + 1]));
    }

    [Fact]
    public void A_later_detection_contradicts()
    {
        Assert.Equal("contradicted", ActionConfirmation.Judge(Done, [Done + 1], []));
    }

    [Fact]
    public void Clean_then_detected_came_back()
    {
        Assert.Equal("came_back", ActionConfirmation.Judge(Done, [Done + 2], [Done + 1]));
    }

    [Fact]
    public void Nothing_sealed_yet_is_awaiting()
    {
        Assert.Equal("awaiting", ActionConfirmation.Judge(Done, [Done], [Done]));
    }

    private const long DayMs = 86_400_000;

    [Fact]
    public void A_linked_action_counts_from_the_done_day_plus_the_grace()
    {
        Assert.Equal(Done + 2, ActionConfirmation.ReferenceDay(Done * DayMs + 3_600_000, true, 2));
    }

    [Fact]
    public void An_unlinked_action_counts_from_the_done_day()
    {
        Assert.Equal(Done, ActionConfirmation.ReferenceDay(Done * DayMs + 3_600_000, false, 2));
    }

    [Fact]
    public void A_detection_within_the_grace_does_not_contradict()
    {
        var reference = ActionConfirmation.ReferenceDay(Done * DayMs, true, 2);

        Assert.Equal("awaiting", ActionConfirmation.Judge(reference, [Done + 1], []));
        Assert.Equal("contradicted", ActionConfirmation.Judge(reference, [Done + 3], []));
    }
}
