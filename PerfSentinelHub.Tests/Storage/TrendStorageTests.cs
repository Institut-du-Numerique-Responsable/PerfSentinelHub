using Microsoft.Extensions.Options;
using PerfSentinelHub.Configuration;
using PerfSentinelHub.Storage;

namespace PerfSentinelHub.Tests.Storage;

public sealed class TrendStorageTests : IAsyncLifetime
{
    private const long ObservedAt = 1_800_000_500_000;
    private const int Day = 20_400;
    private const string SourceA = "daemon-a";
    private const string SourceB = "daemon-b";
    private const string LedgerA = "6f1c2a8e-3b4d-4e5f-8a9b-0c1d2e3f4a5b";
    private const string LedgerB = "0d9e8f7a-6b5c-4d3e-8f2a-1b0c9d8e7f6a";
    private const string Signature = "n_plus_one_sql:order-svc:SELECT * FROM orders WHERE id = ?";
    private const string OtherSignature = "slow_sql:order-svc:SELECT * FROM audit";

    private readonly string _path = Path.Combine(
        Path.GetTempPath(),
        $"perf-sentinel-hub-trends-{Guid.NewGuid():N}.db");

    private HubDatabase _database = null!;

    public async ValueTask InitializeAsync()
    {
        _database = new HubDatabase(Options.Create(new HubOptions { DatabasePath = _path }), TimeProvider.System);
        await _database.InitializeAsync(TestContext.Current.CancellationToken);
    }

    public ValueTask DisposeAsync()
    {
        TestPool.DeleteDatabase(_path);
        return ValueTask.CompletedTask;
    }

    private static DetectionCountRow Count(int day, long detections, string signature = Signature, string grouping = "")
    {
        return new DetectionCountRow(day, signature, detections, null, Grouping: grouping);
    }

    private static DetectionDayRow DayRow(
        int day,
        long? traces = null,
        Dictionary<string, long>? byService = null,
        DetectionThresholds? thresholds = null,
        long overflow = 0)
    {
        return new DetectionDayRow(day, false, false, overflow, 0, 0, 0, 1.0,
            Thresholds: thresholds, TracesAnalyzed: traces, TracesByService: byService);
    }

    private Task<DetectionMergeResult> SeedAsync(
        string sourceId, string ledgerId, DetectionCountRow[] counts, DetectionDayRow[] days, bool split = false)
    {
        var page = new DetectionLedgerPage(
            ledgerId, 1_799_000_000_000, days.Max(day => day.Day), days.Min(day => day.Day), null, counts, days, null,
            split);
        return _database.MergeDetectionPageAsync(
            sourceId, page, false, ObservedAt, TestContext.Current.CancellationToken);
    }

    private Task<TrendDays> ReadAsync(
        string[] signatures, string[] services, string[] sourceIds, int fromDay = Day, int toDay = Day)
    {
        return _database.ReadTrendDaysAsync(
            signatures, services, sourceIds, fromDay, toDay, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Counts_are_summed_over_groupings_per_ledger_day()
    {
        await SeedAsync(SourceA, LedgerA,
            [Count(Day, 6, grouping: "a"), Count(Day, 4, grouping: "b"), Count(Day, 9, OtherSignature, "a")],
            [DayRow(Day)], true);
        await SeedAsync(SourceA, LedgerB, [Count(Day, 3)], [DayRow(Day)]);

        var trend = await ReadAsync([Signature], [], [SourceA]);

        Assert.Equal(
            [new TrendCount(Signature, SourceA, LedgerB, Day, 3), new TrendCount(Signature, SourceA, LedgerA, Day, 10)],
            trend.Counts.OrderBy(count => count.LedgerId, StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_count_on_a_day_its_ledger_does_not_cover_is_not_read()
    {
        await SeedAsync(SourceA, LedgerA, [Count(Day, 6), Count(Day + 1, 8)], [DayRow(Day)]);
        await SeedAsync(SourceA, LedgerB, [], [DayRow(Day + 1)]);

        var trend = await ReadAsync([Signature], [], [SourceA], Day, Day + 1);

        Assert.Equal([new TrendCount(Signature, SourceA, LedgerA, Day, 6)], trend.Counts);
        Assert.Equal(2, trend.Days.Count);
    }

    [Fact]
    public async Task A_row_that_detected_nothing_is_not_read()
    {
        await SeedAsync(SourceA, LedgerA, [Count(Day, 0)], [DayRow(Day)]);

        Assert.Empty((await ReadAsync([Signature], [], [SourceA])).Counts);
    }

    [Fact]
    public async Task Days_carry_the_traffic_and_every_threshold()
    {
        await SeedAsync(SourceA, LedgerA, [],
        [
            DayRow(Day, 9000, thresholds: new DetectionThresholds(1, 2, 3, 4, 5, 6, 7, 8), overflow: 12),
            DayRow(Day + 1)
        ]);

        var trend = await ReadAsync([], [], [SourceA], Day, Day + 1);

        Assert.Equal(
        [
            new TrendLedgerDay(SourceA, LedgerA, Day, 9000, new DetectionThresholds(1, 2, 3, 4, 5, 6, 7, 8), 12),
            new TrendLedgerDay(SourceA, LedgerA, Day + 1, null,
                new DetectionThresholds(null, null, null, null, null, null, null, null))
        ], trend.Days.OrderBy(day => day.Day));
    }

    [Fact]
    public async Task Only_the_asked_services_and_the_overflow_are_read()
    {
        await SeedAsync(SourceA, LedgerA, [],
            [DayRow(Day, byService: new Dictionary<string, long> { ["order-svc"] = 50, ["pay-svc"] = 30, ["_other"] = 5 })]);

        var trend = await ReadAsync([], ["order-svc"], [SourceA]);

        Assert.Equal(
            [new TrendServiceDay(SourceA, LedgerA, Day, "_other", 5), new TrendServiceDay(SourceA, LedgerA, Day, "order-svc", 50)],
            trend.Services.OrderBy(service => service.Service, StringComparer.Ordinal));
        Assert.Equal([new TrendServiceDay(SourceA, LedgerA, Day, "_other", 5)],
            (await ReadAsync([], [], [SourceA])).Services);
    }

    [Fact]
    public async Task Sources_and_days_outside_the_window_are_not_read()
    {
        var byService = new Dictionary<string, long> { ["order-svc"] = 50 };
        await SeedAsync(SourceA, LedgerA, [Count(Day - 1, 1), Count(Day, 2), Count(Day + 1, 3)],
            [DayRow(Day - 1, byService: byService), DayRow(Day, byService: byService), DayRow(Day + 1, byService: byService)]);
        await SeedAsync(SourceB, LedgerB, [Count(Day, 4)], [DayRow(Day, byService: byService)]);

        var trend = await ReadAsync([Signature], ["order-svc"], [SourceA]);

        Assert.Equal([new TrendCount(Signature, SourceA, LedgerA, Day, 2)], trend.Counts);
        Assert.Equal([new TrendServiceDay(SourceA, LedgerA, Day, "order-svc", 50)], trend.Services);
        Assert.Equal([Day], trend.Days.Select(day => day.Day));
        Assert.Equal([SourceA], trend.Days.Select(day => day.SourceId));
    }
}
