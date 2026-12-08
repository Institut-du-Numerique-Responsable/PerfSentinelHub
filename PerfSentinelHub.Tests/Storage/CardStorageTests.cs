using PerfSentinelHub.Recaps;
using PerfSentinelHub.Storage;

namespace PerfSentinelHub.Tests.Storage;

// Each test counts at a source of its own, so the other tests' done actions stay off its watch list.
public sealed class CardStorageTests(HubApplicationFactory factory) : IClassFixture<HubApplicationFactory>
{
    private const int Today = 20741;
    private const long DoneMs = Today * 86_400_000L + 36_000_000;
    private const string LedgerA = "00000000-0000-4000-8000-00000000000a";
    private const string LedgerB = "00000000-0000-4000-8000-00000000000b";

    private static readonly DetectionThresholds Slow500 = new(500, null, null, null, null, null);

    private HubDatabase Database => factory.Database;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // One pushed page of one ledger: a single count on a single day.
    private Task<DetectionMergeResult> CountAsync(
        string sourceId, string ledgerId, int day, string signature, long detections, long? passes = null,
        bool sealedDay = false, long? extraIoOps = null)
    {
        return PageAsync(sourceId, ledgerId,
            new DetectionDayRow(day, sealedDay, false, 0, null, 0, 0, 1.0, Thresholds: Slow500),
            new DetectionCountRow(day, signature, detections, extraIoOps, passes));
    }

    private Task<DetectionMergeResult> PageAsync(string sourceId, string ledgerId, DetectionDayRow day, params DetectionCountRow[] counts)
    {
        var page = new DetectionLedgerPage(ledgerId, 0, day.Day, day.Day, null, counts, [day], null);
        return Database.MergeDetectionPageAsync(sourceId, page, true, DoneMs, Token);
    }

    private Task<ActionWriteOutcome> DoneAsync(string signature, long atMs)
    {
        return Database.CreateActionAsync(signature, ActionStatuses.Done, null, null, "alice", atMs, null, Token);
    }

    [Fact]
    public async Task The_watch_list_is_capped_newest_first()
    {
        string[] signatures = ["slow_sql:capped:a", "slow_http:capped:b", "excessive_fanout:capped:c"];
        for (var index = 0; index < signatures.Length; index++)
        {
            await CountAsync("capped", LedgerA, Today - 1, signatures[index], 1);
            await DoneAsync(signatures[index], DoneMs + index + 1);
        }

        Assert.Equal(["excessive_fanout:capped:c", "slow_http:capped:b"],
            await Database.ReadWatchAsync("capped", 2, Token));
    }

    [Fact]
    public async Task A_day_with_a_detection_in_another_ledger_does_not_confirm()
    {
        // The daemon restarted that day: the new ledger saw only passes below the threshold, the old one a detection.
        const string signature = "slow_sql:restarted:a";
        await CountAsync("restarted", LedgerA, Today - 1, signature, 2);
        await DoneAsync(signature, DoneMs);
        await CountAsync("restarted", LedgerA, Today + 1, signature, 0, 5, true);
        await CountAsync("restarted", LedgerB, Today + 1, signature, 1, null, true);

        Assert.Equal([signature], await Database.ReadWatchAsync("restarted", 10, Token));
    }

    [Fact]
    public async Task Action_evidence_reads_the_sealed_ledgers_of_a_day()
    {
        const string signature = "slow_sql:evidence:a";
        DetectionDayRow Day(int day, bool sealedDay, long? traces) =>
            new(day, sealedDay, false, 0, null, 0, 0, 1.0, TracesAnalyzed: traces);
        await PageAsync("evidence", LedgerA, Day(Today - 2, true, 100), new DetectionCountRow(Today - 2, signature, 2, null));
        await PageAsync("evidence", LedgerB, Day(Today - 2, true, 50), new DetectionCountRow(Today - 2, signature, 3, null));
        await PageAsync("evidence", LedgerA, Day(Today - 1, true, 100), new DetectionCountRow(Today - 1, signature, 4, null));
        await PageAsync("evidence", LedgerB, Day(Today - 1, true, null));
        // An open ledger proves nothing: neither its detections nor its traffic count.
        await PageAsync("evidence", LedgerA, Day(Today, false, 100), new DetectionCountRow(Today, signature, 7, null));

        var evidence = await Database.ReadActionEvidenceAsync([signature], ["evidence"], Today, Today - 2, Token);

        Assert.Equal(
            [(LedgerA, Today - 2, (long?)100), (LedgerB, Today - 2, 50), (LedgerA, Today - 1, 100), (LedgerB, Today - 1, null)],
            evidence.SealedReachable.OrderBy(item => item.Day).ThenBy(item => item.LedgerId, StringComparer.Ordinal)
                .Select(item => (item.LedgerId, item.Day, item.TracesAnalyzed)).ToList());
        Assert.Equal([(signature, "evidence", Today - 2, 5L), (signature, "evidence", Today - 1, 4L)],
            evidence.Counts.OrderBy(item => item.Day).ToList());
    }

    [Fact]
    public async Task Action_evidence_reads_the_service_traffic_and_thresholds_of_sealed_days()
    {
        const string signature = "slow_sql:checkout:a";
        await using (var connection = await Database.OpenConnectionAsync(Token))
        await using (var seed = connection.CreateCommand())
        {
            seed.CommandText = """
                               INSERT INTO findings(
                                 signature, service, finding_type, severity, endpoint,
                                 template_hash, sample_trace_id, first_seen_ms, last_seen_ms,
                                 max_confidence, max_confidence_rank)
                               VALUES ('slow_sql:checkout:a', 'checkout', 'slow_sql', 'warning',
                                 'GET /pay', 'hash', 'trace', 500, 900, 'daemon_staging', 2);
                               """;
            await seed.ExecuteNonQueryAsync(Token);
        }

        Dictionary<string, long> byService = new() { ["checkout"] = 40, ["billing"] = 9, ["_other"] = 5 };
        await PageAsync("services", LedgerA,
            new DetectionDayRow(Today - 1, true, false, 0, null, 0, 0, 1.0, Thresholds: Slow500, TracesAnalyzed: 60,
                TracesByService: byService), new DetectionCountRow(Today - 1, signature, 2, null));
        // An open day's traffic proves nothing either.
        await PageAsync("services", LedgerA,
            new DetectionDayRow(Today, false, false, 0, null, 0, 0, 1.0, TracesAnalyzed: 60, TracesByService: byService));

        var evidence = await Database.ReadActionEvidenceAsync([signature], ["services"], Today, Today - 1, Token);

        Assert.Equal(Slow500, Assert.Single(evidence.SealedReachable).Thresholds);
        Assert.Equal([("_other", 5L), ("checkout", 40L)],
            evidence.Services.Where(item => item.Day == Today - 1).Select(item => (item.Service, item.Traces))
                .OrderBy(item => item.Service, StringComparer.Ordinal).ToList());
        Assert.DoesNotContain(evidence.Services, item => item.Day == Today);
        Assert.Equal("checkout", evidence.ServiceOf[signature]);
    }

    [Fact]
    public async Task Signal_days_are_sealed_zero_detection_rows_with_passes()
    {
        const string signature = "slow_sql:signal:a";
        await CountAsync("signal", LedgerA, Today, signature, 0, 5, true);
        await CountAsync("signal", LedgerA, Today + 1, signature, 0, 5, true);
        await CountAsync("signal", LedgerA, Today + 2, signature, 0, 5);
        await CountAsync("signal", LedgerA, Today + 3, signature, 0, null, true);
        await CountAsync("signal", LedgerA, Today + 4, signature, 2, 5, true);
        await CountAsync("signal-other", LedgerA, Today + 1, signature, 0, 5, true);

        var day = Assert.Single(await Database.ReadSignalDaysAsync([signature], ["signal"], Today, Token));

        Assert.Equal(new SignalDay(signature, "signal", Today + 1, Slow500), day);
    }

    [Fact]
    public async Task A_day_with_a_detection_in_another_ledger_gives_no_signal()
    {
        const string signature = "slow_sql:signal-restart:a";
        await CountAsync("signal-restart", LedgerA, Today + 1, signature, 0, 5, true);
        await CountAsync("signal-restart", LedgerB, Today + 1, signature, 1, null, true);

        Assert.Empty(await Database.ReadSignalDaysAsync([signature], ["signal-restart"], Today, Token));
    }

    [Fact]
    public async Task Day_totals_read_the_three_columns()
    {
        await PageAsync("totals", LedgerA, new DetectionDayRow(Today - 2, true, false, 0, null, 0, 0, 1.0));
        await PageAsync("totals", LedgerA,
            new DetectionDayRow(Today - 1, true, false, 0, null, 0, 0, 1.0, null, 100, 3.0, 1000));
        await PageAsync("totals", LedgerA,
            new DetectionDayRow(Today + 1, true, false, 0, null, 0, 0, 1.0, null, 7, 1.0, 70));
        await PageAsync("totals-other", LedgerA,
            new DetectionDayRow(Today - 1, true, false, 0, null, 0, 0, 1.0, null, 9, 1.0, 90));

        var totals = await Database.ReadDayTotalsAsync(["totals"], Today - 2, Today, Token);

        Assert.Equal(
            [
                new DayTotals("totals", Today - 2, null, null, null, null),
                new DayTotals("totals", Today - 1, 100, 1000, 3.0, null)
            ],
            totals.OrderBy(row => row.Day));
    }

    [Fact]
    public async Task Day_totals_read_the_high_coefficient()
    {
        await PageAsync("totals-high", LedgerA,
            new DetectionDayRow(Today - 2, true, false, 0, null, 0, 0, 1.0, null, 100, 3.0, 1000));
        await PageAsync("totals-high", LedgerA,
            new DetectionDayRow(Today - 1, true, false, 0, null, 0, 0, 1.0, null, 100, 3.0, 1000,
                AvoidableGco2High: 130));

        var totals = (await Database.ReadDayTotalsAsync(["totals-high"], Today - 2, Today, Token))
            .OrderBy(row => row.Day).ToList();

        Assert.Equal((null, 130), (totals[0].AvoidableGco2High, totals[1].AvoidableGco2High));
    }

    [Fact]
    public async Task Carbon_days_read_the_low_coefficient()
    {
        const string signature = "n_plus_one_sql:carbon-low:a";
        await PageAsync("carbon-low", LedgerA,
            new DetectionDayRow(Today - 1, true, false, 0, null, 0, 0, 1.0, 9.0, 1000, 3.0, 5000),
            new DetectionCountRow(Today - 1, signature, 2, 100));

        var (_, day) = Assert.Single(
            await Database.ReadCarbonDaysAsync([signature], ["carbon-low"], Today - 1, Today - 1, Token));

        Assert.Equal(3.0, day.AvoidableGco2Low);
    }

    [Fact]
    public async Task Carbon_days_read_the_high_coefficient_and_the_energy_models()
    {
        const string signature = "n_plus_one_sql:carbon-high:a";
        await PageAsync("carbon-high", LedgerA,
            new DetectionDayRow(Today - 1, true, false, 0, null, 0, 0, 1.0, 9.0, 1000, 3.0, 5000,
                AvoidableGco2High: 130, EnergyModels: ["alumet_rapl", "io_proxy_v3"]),
            new DetectionCountRow(Today - 1, signature, 2, 100));
        await PageAsync("carbon-high", LedgerA,
            new DetectionDayRow(Today - 2, true, false, 0, null, 0, 0, 1.0, 9.0, 1000, 3.0, 5000),
            new DetectionCountRow(Today - 2, signature, 2, 100));

        var days = (await Database.ReadCarbonDaysAsync([signature], ["carbon-high"], Today - 2, Today - 1, Token))
            .Select(row => row.Day).OrderBy(day => day.Day).ToList();

        Assert.Equal((null, null), (days[0].AvoidableGco2High, days[0].EnergyModels));
        Assert.Equal(130, days[1].AvoidableGco2High);
        Assert.Equal(["alumet_rapl", "io_proxy_v3"], days[1].EnergyModels!);
    }

    // A split day of the grouped source: each count row in its own grouping, the passes on the empty one.
    private Task<DetectionMergeResult> SplitAsync(DetectionDayRow day, params (string Grouping, long Detections, long? Io, long? Passes)[] rows)
    {
        var counts = rows.Select(row =>
            new DetectionCountRow(day.Day, "slow_sql:grouped:a", row.Detections, row.Io, row.Passes, row.Grouping));
        var page = new DetectionLedgerPage(LedgerA, 0, day.Day, day.Day, null, [.. counts], [day], null, true);
        return Database.MergeDetectionPageAsync("grouped", page, true, DoneMs, Token);
    }

    [Fact]
    public async Task Cards_and_carbon_sum_a_signature_over_its_groupings()
    {
        const string signature = "slow_sql:grouped:a";
        await SplitAsync(
            new DetectionDayRow(Today - 1, true, false, 0, null, 0, 0, 1.0, 9.0, 1000, 3.0, 5000,
                AvoidableGco2High: 30.0),
            ("a", 2, 100, null), ("b", 3, 50, null));
        await DoneAsync(signature, DoneMs);
        // Detected in two groupings that day while the empty one saw passes only: no confirmation.
        await SplitAsync(new DetectionDayRow(Today + 2, true, false, 0, null, 0, 0, 1.0, Thresholds: Slow500),
            ("", 0, null, 5), ("a", 1, null, null), ("b", 1, null, null));

        Assert.Equal([(signature, "grouped")], await Database.ReadCountedSourcesAsync([signature], ["grouped"], Token));
        var carbon = await Database.ReadCarbonDaysAsync([signature], ["grouped"], Today - 1, Today - 1, Token);
        Assert.Equal(150, carbon.Sum(row => row.Day.ExtraIoOps));
        var (low, high) = RecapCo2.Bounds([.. carbon.Select(row => row.Day)])!.Value;
        Assert.Equal(0.45, low, 9);
        Assert.Equal(4.5, high, 9);
        Assert.Equal([(signature, "grouped", Today + 2)],
            (await Database.ReadActionEvidenceAsync([signature], ["grouped"], Today, Today, Token)).Detected);
        Assert.Empty(await Database.ReadSignalDaysAsync([signature], ["grouped"], Today, Token));
        Assert.Equal([signature], await Database.ReadWatchAsync("grouped", 10, Token));

        // A day of passes only, a grouping row of zero beside them: it confirms, once.
        await SplitAsync(new DetectionDayRow(Today + 1, true, false, 0, null, 0, 0, 1.0, Thresholds: Slow500),
            ("", 0, null, 5), ("a", 0, null, null));

        Assert.Equal(new SignalDay(signature, "grouped", Today + 1, Slow500),
            Assert.Single(await Database.ReadSignalDaysAsync([signature], ["grouped"], Today, Token)));
        Assert.Empty(await Database.ReadWatchAsync("grouped", 10, Token));
    }
}
