using PerfSentinelHub.Recaps;

namespace PerfSentinelHub.Tests.Recaps;

public sealed class WilsonTests
{
    [Theory]
    [InlineData(0, 5, 0.0000, 0.4345)]
    [InlineData(2, 10, 0.0567, 0.5098)]
    [InlineData(5, 50, 0.0435, 0.2136)]
    [InlineData(5, 5, 0.5655, 1.0000)]
    public void The_interval_matches_the_score_interval_at_95_percent(long successes, long n, double low, double high)
    {
        var interval = Wilson.Interval(successes, n);

        Assert.Equal(low, interval.Low, 4);
        Assert.Equal(high, interval.High, 4);
    }

    [Fact]
    public void An_empty_sample_spans_zero_to_one()
    {
        var interval = Wilson.Interval(0, 0);

        Assert.Equal(0.0, interval.Low, 4);
        Assert.Equal(1.0, interval.High, 4);
    }

    [Theory]
    [InlineData(-1, 5)]
    [InlineData(6, 5)]
    public void Successes_outside_zero_to_n_throw(long successes, long n)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Wilson.Interval(successes, n));
    }
}
