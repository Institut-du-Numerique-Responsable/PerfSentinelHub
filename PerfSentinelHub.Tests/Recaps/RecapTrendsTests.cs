using PerfSentinelHub.Recaps;
using PerfSentinelHub.Storage;

namespace PerfSentinelHub.Tests.Recaps;

public sealed class RecapTrendsTests
{
    private const string Signature = "n_plus_one_sql:order-svc:abc";
    private const string OrderService = "order-svc";

    private static readonly DetectionThresholds NoThresholds = new(null, null, null, null, null, null);

    private static readonly TrendWindows Windows = new(
        new VolumeWindow(7, 10), new VolumeWindow(0, 3), new VolumeWindow(7, 10), new VolumeWindow(0, 3));

    private static readonly int[] Before = [0, 1, 2, 3];
    private static readonly int[] During = [7, 8, 9, 10];

    [Fact]
    public void No_previous_reads_new()
    {
        var index = TrendIndex.Of(new TrendDays([], [], []));
        Assert.Equal(new RecapTrend("new"), RecapTrends.Of(Finding(), null, true, Windows, index));
    }

    [Fact]
    public void Service_traffic_normalizes_the_rate()
    {
        var trend = new Scenario().Side(Before, 250, 10).Side(During, 500, 10).Trend();

        Assert.Equal("down", trend.Trend);
        Assert.Equal("service", trend.Exposure);
        Assert.True(trend.Normalized);
        Assert.Equal(0.5, trend.RateRatio!.Value, 1e-12);
        Assert.Equal(-0.5, trend.Change!.Value, 1e-12);
        Assert.True(trend.CiHigh < 1);
    }

    [Fact]
    public void A_service_folded_into_other_falls_back_to_total_traffic()
    {
        var scenario = new Scenario().Side(Before, 250, 10).Side(During, 500, 10);
        // No detection that day either: only the overflow row can make the service's traffic unknown.
        scenario.Services.RemoveAll(row => row.Day == 8);
        scenario.Counts.RemoveAll(row => row.Day == 8);
        scenario.Services.Add(Service("a", 8, RecapTrends.OtherServices, 300));

        Assert.Equal("total", scenario.Trend().Exposure);
    }

    [Fact]
    public void A_day_with_detections_and_no_service_traffic_falls_back_to_total_traffic()
    {
        var scenario = new Scenario().Side(Before, 250, 10).Side(During, 500, 10);
        scenario.Services.RemoveAll(row => row.Day == 8);

        Assert.Equal("total", scenario.Trend().Exposure);
    }

    [Fact]
    public void A_day_without_traffic_figures_falls_back_to_covered_days()
    {
        // The open windows reach one day further on each side, a day the closed windows leave out: a
        // days exposure read on the open windows would see 40 more detections before and none after.
        var windows = new TrendWindows(
            new VolumeWindow(7, 11), new VolumeWindow(0, 4), new VolumeWindow(7, 10), new VolumeWindow(0, 3));
        var scenario = new Scenario().Side(Before, 250, 2).Side(During, 250, 6).Side([4], 250, 40).Side([11], 250, 0);
        scenario.Days[5] = scenario.Days[5] with { TracesAnalyzed = null };

        var trend = scenario.Trend(windows: windows);

        Assert.Equal("days", trend.Exposure);
        Assert.False(trend.Normalized);
        Assert.Equal("up", trend.Trend);
        Assert.Equal(3.0, trend.RateRatio!.Value, 1e-12);
    }

    [Fact]
    public void A_restart_day_counts_its_source_once_and_sums_its_ledgers()
    {
        // Day 9 split across two ledgers of source a, three detections each: the same 6 as one ledger.
        var scenario = new Scenario().Side(Before, 250, 2).Side(During, 250, 6);
        scenario.Days[5] = scenario.Days[5] with { TracesAnalyzed = null };
        scenario.Counts.RemoveAll(row => row.Day == 9);
        scenario.Days.Add(new TrendLedgerDay("a", "a-restarted", 9, null, NoThresholds));
        scenario.Counts.Add(Count(Signature, "a", 9, 3));
        scenario.Counts.Add(new TrendCount(Signature, "a", "a-restarted", 9, 3));

        var trend = scenario.Trend();

        Assert.Equal("days", trend.Exposure);
        Assert.Equal(3.0, trend.RateRatio!.Value, 1e-12);
    }

    [Fact]
    public void A_source_without_traffic_figures_sets_the_exposure_of_the_whole_finding()
    {
        // Source b only appears in the previous read: the scope is the union of both reads.
        var scenario = new Scenario().Side(Before, 250, 10).Side(During, 500, 10)
            .Side(Before, 250, 10, "b", traces: null).Side(During, 250, 10, "b", traces: null);

        Assert.Equal("days", scenario.Trend(Finding("a"), Finding("a", "b")).Exposure);
    }

    [Fact]
    public void Unnormalized_and_absent_from_the_closed_read_is_unknown()
    {
        var scenario = new Scenario().Side(Before, 250, 10, traces: null).Side(During, 250, 10, traces: null);

        Assert.Equal(new RecapTrend("unknown"), scenario.Trend(seenOnClosedDays: false));
    }

    [Fact]
    public void No_detection_on_either_side_is_unknown()
    {
        var trend = new Scenario().Side(Before, 250, 0).Side(During, 250, 0).Trend();

        Assert.Equal(new RecapTrend("unknown"), trend);
    }

    [Fact]
    public void A_changed_n_plus_one_threshold_is_not_comparable()
    {
        var trend = new Scenario()
            .Side(Before, 250, 10, thresholds: NoThresholds with { NPlusOneThreshold = 5 })
            .Side(During, 250, 10, thresholds: NoThresholds with { NPlusOneThreshold = 10 })
            .Trend();

        Assert.Equal(new RecapTrend("not_comparable"), trend);
    }

    [Fact]
    public void A_changed_n_plus_one_window_is_not_comparable()
    {
        var trend = new Scenario()
            .Side(Before, 250, 10, thresholds: NoThresholds with { NPlusOneWindowMs = 500 })
            .Side(During, 250, 10, thresholds: NoThresholds with { NPlusOneWindowMs = 1000 })
            .Trend();

        Assert.Equal(new RecapTrend("not_comparable"), trend);
    }

    [Fact]
    public void Another_detector_threshold_change_keeps_it_comparable()
    {
        var trend = new Scenario()
            .Side(Before, 250, 10, thresholds: NoThresholds with { SlowQueryThresholdMs = 500, NPlusOneThreshold = 5 })
            .Side(During, 250, 10, thresholds: NoThresholds with { SlowQueryThresholdMs = 900, NPlusOneThreshold = 5 })
            .Trend();

        Assert.NotEqual("not_comparable", trend.Trend);
        Assert.Equal("service", trend.Exposure);
    }

    [Fact]
    public void A_changed_slow_threshold_makes_a_slow_finding_not_comparable()
    {
        var trend = new Scenario()
            .Side(Before, 250, 10, thresholds: NoThresholds with { SlowQueryThresholdMs = 500 })
            .Side(During, 250, 10, thresholds: NoThresholds with { SlowQueryThresholdMs = 900 })
            .Trend(Typed("slow_sql"), Typed("slow_sql"));

        Assert.Equal(new RecapTrend("not_comparable"), trend);
    }

    [Fact]
    public void Few_detections_read_not_enough_data()
    {
        var scenario = new Scenario().Side(Before, 250, 0).Side(During, 250, 0);
        scenario.Counts.Add(Count(Signature, "a", 1, 1));
        scenario.Counts.Add(Count(Signature, "a", 8, 2));

        var trend = scenario.Trend();

        Assert.Equal("not_enough_data", trend.Trend);
        Assert.NotNull(trend.PValue);
        Assert.NotNull(trend.CiLow);
    }

    [Fact]
    public void Bursty_days_widen_the_interval()
    {
        var scenario = new Scenario().Side(Before, 250, 10).Side(During, 500, 0);
        scenario.Counts.Add(Count(Signature, "a", 7, 40));

        // The series the trend reads: 40 detections on one day of four make phi 20.
        var phi = RateRatio.Dispersion(
            [new DayCount(10, 250), new DayCount(10, 250), new DayCount(10, 250), new DayCount(10, 250)],
            [new DayCount(40, 500), new DayCount(0, 500), new DayCount(0, 500), new DayCount(0, 500)]);
        Assert.Equal(20, phi, 1e-9);

        var trend = scenario.Trend();

        Assert.Equal("flat", trend.Trend);
        Assert.True(trend.CiHigh > 1);
    }

    [Fact]
    public void An_overflow_day_reads_as_if_it_were_not_there()
    {
        var without = new Scenario().Side(Before, 250, 10).Side(During, 500, 10);
        without.Days.RemoveAll(row => row.Day == 8);
        without.Services.RemoveAll(row => row.Day == 8);
        without.Counts.RemoveAll(row => row.Day == 8);
        // Day 8 overflowed: the finding reads 0 there against full traffic, which would pull its rate down.
        var with = new Scenario().Side(Before, 250, 10).Side(During, 500, 10);
        with.Days[5] = with.Days[5] with { OverflowDetections = 40 };
        with.Counts.RemoveAll(row => row.Day == 8);

        Assert.Equal(without.Trend(), with.Trend());
        Assert.Equal("service", with.Trend().Exposure);
    }

    [Fact]
    public void A_window_that_overflowed_every_day_is_unknown()
    {
        var scenario = new Scenario().Side(Before, 250, 10).Side(During, 500, 10);
        for (var i = 4; i < 8; i++) scenario.Days[i] = scenario.Days[i] with { OverflowDetections = 1 };

        Assert.Equal(new RecapTrend("unknown"), scenario.Trend());
    }

    [Fact]
    public void An_unbounded_rise_has_no_ratio()
    {
        var trend = new Scenario().Side(Before, 250, 0).Side(During, 250, 3).Trend();

        Assert.Equal("up", trend.Trend);
        Assert.Null(trend.RateRatio);
        Assert.Null(trend.CiHigh);
        Assert.Null(trend.Change);
    }

    private static RecapFinding Finding(params string[] sources)
    {
        return new RecapFinding(
            Signature, "n_plus_one_sql", "warning", OrderService, "GET /orders", null, null, null, null, "high", null,
            null, false, sources.Length == 0 ? ["a"] : sources);
    }

    private static RecapFinding Typed(string type)
    {
        return Finding() with { FindingType = type };
    }

    private static TrendLedgerDay Ledger(string source, int day, long? traces, DetectionThresholds thresholds)
    {
        return new TrendLedgerDay(source, source + "-ledger", day, traces, thresholds);
    }

    private static TrendServiceDay Service(string source, int day, string name, long traces)
    {
        return new TrendServiceDay(source, source + "-ledger", day, name, traces);
    }

    private static TrendCount Count(string signature, string source, int day, long n)
    {
        return new TrendCount(signature, source, source + "-ledger", day, n);
    }

    private sealed class Scenario
    {
        public List<TrendLedgerDay> Days { get; } = [];
        public List<TrendServiceDay> Services { get; } = [];
        public List<TrendCount> Counts { get; } = [];

        // Each day: the source's ledger with 1000 traces in all, the service's share, and the finding's count.
        public Scenario Side(
            int[] days, long serviceTraces, long perDay, string source = "a", long? traces = 1000,
            DetectionThresholds? thresholds = null)
        {
            foreach (var day in days)
            {
                Days.Add(Ledger(source, day, traces, thresholds ?? NoThresholds));
                Services.Add(Service(source, day, OrderService, serviceTraces));
                if (perDay > 0) Counts.Add(Count(Signature, source, day, perDay));
            }

            return this;
        }

        public RecapTrend Trend(
            RecapFinding? current = null, RecapFinding? previous = null, bool seenOnClosedDays = true,
            TrendWindows? windows = null)
        {
            var index = TrendIndex.Of(new TrendDays(Days, Services, Counts));
            return RecapTrends.Of(
                current ?? Finding(), previous ?? Finding(), seenOnClosedDays, windows ?? Windows, index);
        }
    }
}
