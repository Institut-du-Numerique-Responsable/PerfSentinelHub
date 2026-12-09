using PerfSentinelHub.Recaps;

namespace PerfSentinelHub.Tests.Recaps;

public sealed class DetectorPrecisionTests
{
    [Fact]
    public void Shares_are_taken_over_typed_acks()
    {
        // 3 + 8 + 3 typed acks out of 16, the two others carrying no type.
        var row = DetectorPrecision.Of(new PrecisionCounts("n_plus_one_sql", 120, 16, 2, 3, 8, 3));

        Assert.True(row.Shown);
        Assert.Equal(0.2143, row.FpRate!.Value, 4);
        Assert.Equal(0.0757, row.FpCiLow!.Value, 4);
        Assert.Equal(0.4759, row.FpCiHigh!.Value, 4);
        Assert.Equal(0.7857, row.EffectiveRate!.Value, 4);
        Assert.Equal(0.5241, row.EffectiveCiLow!.Value, 4);
        Assert.Equal(0.9243, row.EffectiveCiHigh!.Value, 4);
    }

    [Fact]
    public void Fewer_than_five_typed_acks_hide_the_shares()
    {
        // Fourteen acks, ten of them untyped: only four are typed.
        var row = DetectorPrecision.Of(new PrecisionCounts("n_plus_one_sql", 40, 14, 10, 1, 2, 1));

        Assert.False(row.Shown);
        Assert.Null(row.FpRate);
        Assert.Null(row.FpCiLow);
        Assert.Null(row.FpCiHigh);
        Assert.Null(row.EffectiveRate);
        Assert.Null(row.EffectiveCiLow);
        Assert.Null(row.EffectiveCiHigh);
    }

    [Fact]
    public void Exactly_five_typed_acks_show_the_shares()
    {
        var row = DetectorPrecision.Of(new PrecisionCounts("n_plus_one_sql", 40, 5, 0, 2, 2, 1));

        Assert.True(row.Shown);
        Assert.Equal(0.4, row.FpRate!.Value, 4);
        Assert.Equal(0.8, row.EffectiveRate!.Value, 4);
        Assert.NotNull(row.FpCiLow);
        Assert.NotNull(row.FpCiHigh);
        Assert.NotNull(row.EffectiveCiLow);
        Assert.NotNull(row.EffectiveCiHigh);
    }

    [Fact]
    public void The_counts_come_back_unchanged()
    {
        var row = DetectorPrecision.Of(new PrecisionCounts("slow_sql", 7, 6, 1, 1, 2, 2));

        Assert.Equal("slow_sql", row.FindingType);
        Assert.Equal(7, row.FindingsTotal);
        Assert.Equal(6, row.Acked);
        Assert.Equal(1, row.Untyped);
        Assert.Equal(1, row.FalsePositive);
        Assert.Equal(2, row.Intentional);
        Assert.Equal(2, row.Other);
    }
}
