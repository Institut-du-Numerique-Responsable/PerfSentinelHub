using PerfSentinelHub.Recaps;

namespace PerfSentinelHub.Tests.Recaps;

public sealed class RecapCo2Tests
{
    private static CarbonDay Row(string source, long io, double? grams = null, long? ops = null, int day = 20750)
    {
        return new CarbonDay(source, "L", day, io, grams, ops);
    }

    private static CarbonDay Day(long io, double? gco2 = null, long? ops = null, double? low = null,
        double? high = null, string[]? models = null, int day = 20750)
    {
        return new CarbonDay("a", "L", day, io, gco2, ops, low, high, models);
    }

    [Theory]
    [InlineData(1234, 1000)]
    [InlineData(0.0456, 0.05)]
    [InlineData(96, 100)]
    [InlineData(0, 0)]
    public void Magnitude_keeps_one_significant_figure(double grams, double expected)
    {
        Assert.Equal(expected, RecapCo2.Magnitude(grams));
    }

    [Fact]
    public void A_source_without_coefficient_makes_a_partial_minimum()
    {
        var estimate = RecapCo2.Estimate([Row("a", 40, 3.0, 120), Row("b", 50)]);

        Assert.Equal(new Co2Estimate(1, 1, null, 1, RawGrams: 1), estimate);
    }

    [Fact]
    public void No_coefficient_anywhere_is_null_with_its_reason()
    {
        var estimate = RecapCo2.Estimate([Row("a", 40), Row("a", 10, day: 20751), Row("b", 5)]);

        // Two sources over two distinct days: the days are counted once each, whatever the source.
        Assert.Equal(new Co2Estimate(null, 2, "no_coefficient", 2), estimate);
    }

    [Fact]
    public void Zero_io_rows_are_ignored()
    {
        var estimate = RecapCo2.Estimate([Row("a", 0, 3.0, 120), Row("b", 0)]);

        Assert.Equal(new Co2Estimate(null, 0, "no_avoidable_io"), estimate);
        Assert.Equal(new Co2Estimate(null, 0, "no_avoidable_io"), RecapCo2.Estimate([]));
    }

    [Fact]
    public void A_zero_ops_day_has_no_coefficient()
    {
        var estimate = RecapCo2.Estimate([Row("a", 40, 0.0, 0)]);

        Assert.Equal(new Co2Estimate(null, 1, "no_coefficient", 1), estimate);
    }

    [Fact]
    public void Low_grams_price_each_day_at_its_low_coefficient()
    {
        CarbonDay[] rows = [new("a", "L", 20750, 40, null, 120, 1.5), new("b", "L", 20750, 10, null, 120)];

        Assert.Equal(0.5, RecapCo2.LowGrams(rows));
        Assert.Null(RecapCo2.LowGrams([rows[1]]));
        Assert.Null(RecapCo2.LowGrams([new CarbonDay("a", "L", 20750, 0, null, 120, 1.5)]));
    }

    [Fact]
    public void Each_day_is_priced_at_its_own_coefficient()
    {
        var estimate = RecapCo2.Estimate([Row("a", 100, 1.0, 100), Row("a", 100, 3.0, 100, 20751)]);

        Assert.Equal(new Co2Estimate(4, 0, null, RawGrams: 4), estimate);
    }

    [Fact]
    public void The_estimate_carries_its_rounded_range_and_raw_grams()
    {
        var estimate = RecapCo2.Estimate([Day(100, 1.49, 1, 0.149, 15.6, ["io_proxy_v3"])]);

        Assert.Equal((100.0, 10.0, 2000.0, 149.0),
            (estimate.Grams!.Value, estimate.LowGrams!.Value, estimate.HighGrams!.Value, estimate.RawGrams!.Value));
        Assert.Equal(RecapCo2.ProxyBasis, estimate.Basis);
    }

    [Fact]
    public void An_old_engine_day_gives_no_range_and_no_basis()
    {
        var estimate = RecapCo2.Estimate([Day(100, 1.49, 1, 0.149)]);

        Assert.Equal(100.0, estimate.Grams);
        Assert.Equal((null, null, null), (estimate.LowGrams, estimate.HighGrams, estimate.Basis));
    }

    [Fact]
    public void A_period_spanning_the_upgrade_has_no_range_and_no_basis()
    {
        var estimate = RecapCo2.Estimate([
            Day(100, 1.49, 1, 0.149, 15.6, ["io_proxy_v3"]), Day(100, 1.49, 1, 0.149, day: 20751)
        ]);

        Assert.Equal(300.0, estimate.Grams);
        Assert.Equal((null, null, null), (estimate.LowGrams, estimate.HighGrams, estimate.Basis));
    }

    [Fact]
    public void Two_proxy_versions_read_proxy()
    {
        var rows = new[] { Day(10, models: ["io_proxy_v2"]), Day(10, models: ["io_proxy_v3"], day: 20751) };

        Assert.Equal(RecapCo2.ProxyBasis, RecapCo2.BasisOf(rows));
    }

    [Fact]
    public void A_calibrated_proxy_alone_has_no_basis()
    {
        Assert.Null(RecapCo2.BasisOf([Day(10, models: ["io_proxy_v3+cal"])]));
    }

    [Fact]
    public void A_measured_and_a_proxy_day_read_mixed()
    {
        var rows = new[] { Day(10, models: ["alumet_rapl"]), Day(10, models: ["io_proxy_v3"], day: 20751) };

        Assert.Equal(RecapCo2.MixedBasis, RecapCo2.BasisOf(rows));
    }

    [Fact]
    public void Days_without_io_do_not_weigh_on_the_basis()
    {
        Assert.Equal(RecapCo2.ProxyBasis, RecapCo2.BasisOf([Day(10, models: ["io_proxy_v3"]), Day(0)]));
        Assert.Null(RecapCo2.BasisOf([Day(0, models: ["io_proxy_v3"])]));
    }

    [Fact]
    public void Bounds_price_each_day_at_its_own_low_and_high()
    {
        var rows = new[]
        {
            Day(40, ops: 120, low: 1.5, high: 6.0), Day(10, ops: 100, low: 2.5, high: 30.0, day: 20751),
            Day(0, ops: 100)
        };

        Assert.Equal((0.75, 5.0), RecapCo2.Bounds(rows)!.Value);
    }

    [Fact]
    public void Bounds_are_null_when_a_day_with_io_lacks_one()
    {
        Assert.Null(RecapCo2.Bounds([Day(40, ops: 120, low: 1.5, high: 6.0), Day(10, ops: 100, low: 2.0)]));
        Assert.Null(RecapCo2.Bounds([Day(40, ops: 120, low: 1.5, high: 6.0), Day(10, ops: 100, high: 2.0)]));
        Assert.Null(RecapCo2.Bounds([Day(40, ops: 0, low: 1.5, high: 6.0)]));
        Assert.Null(RecapCo2.Bounds([Day(0, ops: 100, low: 1.5, high: 6.0)]));
    }
}
