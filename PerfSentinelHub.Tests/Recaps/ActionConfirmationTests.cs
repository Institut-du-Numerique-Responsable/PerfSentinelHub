using PerfSentinelHub.Recaps;

namespace PerfSentinelHub.Tests.Recaps;

public sealed class ActionConfirmationTests
{
    private const int Done = 100;
    private const long DayMs = 86_400_000;

    // The 7 days before the action, 3 detections each at one sealed source.
    private static readonly ConfirmationDay[] ThreeADay =
        [.. Enumerable.Range(Done - ActionConfirmation.PreDays, ActionConfirmation.PreDays).Select(day => Day(day, 3))];

    [Fact]
    public void One_clean_day_after_three_a_day_is_not_enough()
    {
        // 21 against 0 over 7 days and 1: the upper end of the ratio is 1.34.
        Assert.Equal("awaiting", Judge([.. ThreeADay, Day(Done + 1, 0)]));
    }

    [Fact]
    public void Two_clean_days_after_three_a_day_confirm()
    {
        // 21 against 0 over 7 days and 2: the upper end of the ratio is 0.67.
        Assert.Equal("confirmed", Judge([.. ThreeADay, Day(Done + 1, 0), Day(Done + 2, 0)]));
    }

    [Fact]
    public void One_detection_in_the_week_before_does_not_confirm_after_30_clean_days()
    {
        ConfirmationDay[] before =
            [.. Enumerable.Range(Done - 7, 7).Select(day => Day(day, day == Done - 5 ? 1 : 0))];

        Assert.Equal("awaiting", Judge([.. before, .. Enumerable.Range(Done + 1, 30).Select(day => Day(day, 0))]));
    }

    [Fact]
    public void No_sealed_day_before_the_action_is_awaiting()
    {
        Assert.Equal("awaiting", Judge([.. Enumerable.Range(Done + 1, 30).Select(day => Day(day, 0))]));
    }

    [Fact]
    public void Days_outside_the_week_before_do_not_count()
    {
        ConfirmationDay[] early = [.. Enumerable.Range(Done - 30, 23).Select(day => Day(day, 3))];

        Assert.Equal("awaiting", Judge([.. early, Day(Done, 50), Day(Done + 1, 0), Day(Done + 2, 0)]));
    }

    [Fact]
    public void Traffic_counts_when_every_day_has_it()
    {
        ConfirmationDay[] days =
        [
            .. ThreeADay.Select(day => day with { Traces = 1000 }),
            Day(Done + 1, 0) with { Traces = 100 }, Day(Done + 2, 0) with { Traces = 100 }
        ];

        Assert.Equal("awaiting", Judge(days));
    }

    [Fact]
    public void Missing_traffic_on_one_day_counts_sealed_sources()
    {
        ConfirmationDay[] days =
        [
            .. ThreeADay.Select(day => day with { Traces = day.Day == Done - 7 ? null : 1000 }),
            Day(Done + 1, 0) with { Traces = 100 }, Day(Done + 2, 0) with { Traces = 100 }
        ];

        Assert.Equal("confirmed", Judge(days));
    }

    [Fact]
    public void Idle_days_after_the_fix_do_not_confirm()
    {
        // The service ran no traffic after the fix: no detection proves nothing.
        ConfirmationDay[] days =
        [
            .. ThreeADay.Select(day => day with { Traces = 1000 }),
            Day(Done + 1, 0) with { Traces = 0 }, Day(Done + 2, 0) with { Traces = 0 }
        ];

        Assert.Equal("awaiting", Judge(days));
    }

    [Fact]
    public void Idle_days_before_the_fix_do_not_confirm()
    {
        // The service ran no traffic in the week before: the detections it counted prove no rate.
        ConfirmationDay[] days =
        [
            .. ThreeADay.Select(day => day with { Traces = 0 }),
            Day(Done + 1, 0) with { Traces = 1000 }, Day(Done + 2, 0) with { Traces = 1000 }
        ];

        Assert.Equal("awaiting", Judge(days));
    }

    [Fact]
    public void A_day_without_a_trace_count_after_the_fix_counts_sealed_sources()
    {
        ConfirmationDay[] days =
        [
            .. ThreeADay.Select(day => day with { Traces = 1000 }),
            Day(Done + 1, 0), Day(Done + 2, 0) with { Traces = 100 }
        ];

        Assert.Equal("confirmed", Judge(days));
    }

    [Fact]
    public void A_later_detection_contradicts()
    {
        Assert.Equal("contradicted", Judge([.. ThreeADay, Day(Done + 1, 2)], [Done + 1]));
    }

    [Fact]
    public void Clean_then_detected_came_back()
    {
        Assert.Equal("came_back", Judge([.. ThreeADay, Day(Done + 1, 0), Day(Done + 2, 1)], [Done + 2]));
    }

    [Fact]
    public void The_done_day_is_ignored()
    {
        Assert.Equal("confirmed",
            Judge([.. ThreeADay, Day(Done, 9), Day(Done + 1, 0), Day(Done + 2, 0)], [Done]));
    }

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
        ConfirmationDay[] days = [.. ThreeADay, Day(Done + 1, 1), Day(Done + 3, 0), Day(Done + 4, 0)];

        Assert.Equal("confirmed", ActionConfirmation.Judge(reference, Done, [Done + 1], days));
        Assert.Equal("contradicted", ActionConfirmation.Judge(reference, Done, [Done + 1, Done + 3], days));
    }

    private static string Judge(IReadOnlyList<ConfirmationDay> days, IReadOnlyCollection<int>? detected = null)
    {
        return ActionConfirmation.Judge(Done, Done, detected ?? [], days);
    }

    private static ConfirmationDay Day(int day, long detections)
    {
        return new ConfirmationDay(day, detections, null, 1);
    }
}
