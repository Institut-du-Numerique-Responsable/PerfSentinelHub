using PerfSentinelHub.Recaps;

namespace PerfSentinelHub.Tests.Recaps;

public sealed class RateRatioTests
{
    [Fact]
    public void Fay_example_gives_the_central_p_value_and_the_matching_interval()
    {
        // poisson.exact(c(2, 10), c(17877, 20000)) in Fay 2010: central p 0.061, CI (0.024, 1.050).
        var result = RateRatio.Compare(kPrev: 10, tPrev: 20000, kCur: 2, tCur: 17877);
        Assert.Equal(0.2238, result.Ratio!.Value, 0.0001);
        Assert.Equal(0.0238, result.CiLow!.Value, 0.0001);
        Assert.Equal(1.0500, result.CiHigh!.Value, 0.0001);
        Assert.Equal(0.0606, result.PValue, 0.0001);
        Assert.True(result.EnoughData);
    }

    [Fact]
    public void Six_detections_are_the_floor_at_equal_exposure()
    {
        Assert.False(RateRatio.Compare(2, 1, 3, 1).EnoughData);
        Assert.True(RateRatio.Compare(3, 1, 3, 1).EnoughData);
        var five = RateRatio.Compare(0, 1, 5, 1);
        Assert.False(five.EnoughData);
        Assert.Equal(0.0625, five.PValue, 1e-9);
        var six = RateRatio.Compare(0, 1, 6, 1);
        Assert.True(six.EnoughData);
        Assert.Equal(0.03125, six.PValue, 1e-9);
        Assert.Null(six.Ratio);
        Assert.Null(six.CiHigh);
        Assert.Equal(1.1774, six.CiLow!.Value, 0.0001);
    }

    [Fact]
    public void One_then_two_says_nothing()
    {
        var result = RateRatio.Compare(1, 1, 2, 1);
        Assert.Equal(1.0, result.PValue, 1e-9);
        Assert.Equal(0.104, result.CiLow!.Value, 0.001);
        Assert.Equal(118.0, result.CiHigh!.Value, 0.1);
    }

    [Fact]
    public void Twice_the_traffic_for_the_same_count_is_a_drop()
    {
        var result = RateRatio.Compare(40, 1000, 40, 2000);
        Assert.Equal(0.5, result.Ratio!.Value, 1e-12);
        Assert.Equal(0.3144, result.CiLow!.Value, 0.0001);
        Assert.Equal(0.7952, result.CiHigh!.Value, 0.0001);
        Assert.Equal(0.0030, result.PValue, 0.0001);
    }

    [Fact]
    public void Doubling_on_more_traffic_stays_inside_the_interval()
    {
        var result = RateRatio.Compare(10, 1000, 20, 2500);
        Assert.Equal(0.8, result.Ratio!.Value, 1e-12);
        Assert.Equal(0.3574, result.CiLow!.Value, 0.0001);
        Assert.Equal(1.9138, result.CiHigh!.Value, 0.0001);
    }

    [Fact]
    public void No_current_detection_has_a_zero_lower_bound()
    {
        var result = RateRatio.Compare(5, 1, 0, 1);
        Assert.Equal(0.0, result.Ratio!.Value);
        Assert.Equal(0.0, result.CiLow!.Value);
        Assert.Equal(1.0913, result.CiHigh!.Value, 0.0001);
        Assert.Equal(0.0625, result.PValue, 1e-9);
    }

    [Fact]
    public void No_detection_at_all_compares_nothing()
    {
        Assert.Equal(new RateRatioResult(null, null, null, 1.0, false), RateRatio.Compare(0, 1, 0, 1));
    }

    [Fact]
    public void Dispersion_widens_the_interval_and_never_narrows_it()
    {
        var widened = RateRatio.Compare(40, 1000, 40, 2000, dispersion: 4);
        Assert.Equal(0.1977, widened.CiLow!.Value, 0.0001);
        Assert.Equal(1.2646, widened.CiHigh!.Value, 0.0001);
        Assert.Equal(0.0030, widened.PValue, 0.0001); // the exact p-value is never adjusted
        Assert.Equal(RateRatio.Compare(40, 1000, 40, 2000), RateRatio.Compare(40, 1000, 40, 2000, dispersion: 0.5));
    }

    [Fact]
    public void Dispersion_keeps_the_open_ends_open_and_the_zero_floor_at_zero()
    {
        var onlyNow = RateRatio.Compare(0, 1, 6, 1, dispersion: 4);
        Assert.Null(onlyNow.CiHigh);
        Assert.True(onlyNow.CiLow!.Value < RateRatio.Compare(0, 1, 6, 1).CiLow!.Value);
        var gone = RateRatio.Compare(5, 1, 0, 1, dispersion: 4);
        Assert.Equal(0.0, gone.CiLow!.Value);
        Assert.True(gone.CiHigh!.Value > RateRatio.Compare(5, 1, 0, 1).CiHigh!.Value);
    }

    [Fact]
    public void A_dispersion_past_the_double_range_leaves_the_interval_without_an_upper_end()
    {
        // One detection then a burst of 100 000: phi near 5e4 sends the widened high bound past double.
        var result = RateRatio.Compare(1, 4, 100_000, 4, dispersion: 50_000);

        Assert.Null(result.CiHigh);
        Assert.True(double.IsFinite(result.CiLow!.Value));
        Assert.Equal(100_000, result.Ratio!.Value, 1e-9);
    }

    [Fact]
    public void Millions_of_detections_are_compared_in_well_under_a_second()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var result = RateRatio.Compare(5_000_000, 1, 5_100_000, 1);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1));
        Assert.Equal(1.0187, result.CiLow!.Value, 0.0001);
        Assert.Equal(1.0213, result.CiHigh!.Value, 0.0001);
        Assert.True(result.PValue < 1e-100);
    }

    [Fact]
    public void A_drop_on_millions_reads_the_other_tail()
    {
        var result = RateRatio.Compare(5_100_000, 1, 5_000_000, 1);
        Assert.True(result.PValue < 1e-100);
        Assert.True(result.CiHigh!.Value < 1.0);
    }

    [Fact]
    public void Exposures_so_lopsided_that_the_split_rounds_to_one_never_claim_enough_data()
    {
        Assert.False(RateRatio.Compare(3, 1e-300, 3, 1e300).EnoughData);
    }

    [Fact]
    public void Equal_exposures_near_the_double_ceiling_still_split_in_half()
    {
        var result = RateRatio.Compare(3, 1e308, 3, 1e308);
        Assert.Equal(1.0, result.PValue, 1e-9);
        Assert.Equal(1.0, result.Ratio!.Value, 1e-9);
        Assert.True(result.CiLow!.Value < 1.0 && 1.0 < result.CiHigh!.Value);
    }

    [Fact]
    public void A_total_beyond_the_long_range_throws_instead_of_wrapping()
    {
        Assert.Throws<OverflowException>(() => RateRatio.Compare(long.MaxValue, 1, 1, 1));
    }

    private static DayCount[] Days(params long[] counts) => [.. counts.Select(count => new DayCount(count, 1))];

    [Fact]
    public void Bursty_days_give_the_pearson_ratio() =>
        Assert.Equal(15.0, RateRatio.Dispersion(Days(10, 10, 10), Days(0, 30, 0)), 1e-9);

    [Fact]
    public void Even_days_never_narrow() => Assert.Equal(1.0, RateRatio.Dispersion(Days(10, 10, 10), Days(10, 10, 10)));

    [Fact]
    public void Too_few_days_read_one() => Assert.Equal(1.0, RateRatio.Dispersion(Days(3), Days(1)));

    [Fact]
    public void Days_without_exposure_are_left_out() =>
        Assert.Equal(20.0, RateRatio.Dispersion([new(10, 1), new(10, 1), new(0, 0)], Days(0, 30, 0)), 1e-9);

    [Fact]
    public void A_period_without_detection_estimates_no_rate() =>
        Assert.Equal(1.0, RateRatio.Dispersion(Days(3, 3, 3, 3, 3, 3, 3), Days(0, 0)));

    [Fact]
    public void A_period_without_detection_costs_no_degree_of_freedom() =>
        Assert.Equal(10.0, RateRatio.Dispersion(Days(10, 0, 20), Days(0, 0)), 1e-9);

    [Fact]
    public void A_period_with_no_kept_day_costs_no_degree_of_freedom() =>
        Assert.Equal(10.0, RateRatio.Dispersion([new(5, 0)], Days(10, 0, 20)), 1e-9);

    [Theory]
    [InlineData(-1, 1, 1, 1, 0.05, 1)]
    [InlineData(1, 1, -1, 1, 0.05, 1)]
    [InlineData(1, 0, 1, 1, 0.05, 1)]
    [InlineData(1, double.PositiveInfinity, 1, 1, 0.05, 1)]
    [InlineData(1, 1, 1, double.NaN, 0.05, 1)]
    [InlineData(1, 1, 1, 1, 1.0, 1)]
    [InlineData(1, 1, 1, 1, 0.0, 1)]
    [InlineData(1, 1, 1, 1, double.NaN, 1)]
    [InlineData(1, 1, 1, 1, 0.05, double.NaN)]
    [InlineData(1, 1, 1, 1, 0.05, -1)]
    public void Impossible_inputs_are_refused(
        long kPrev, double tPrev, long kCur, double tCur, double alpha, double dispersion)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => RateRatio.Compare(kPrev, tPrev, kCur, tCur, alpha, dispersion));
    }
}
