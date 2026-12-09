using Microsoft.Extensions.Options;
using PerfSentinelHub.Access;
using PerfSentinelHub.Collection;
using PerfSentinelHub.Configuration;
using PerfSentinelHub.Recaps;
using PerfSentinelHub.Storage;

namespace PerfSentinelHub.Tests.Storage;

/// <summary>
///     What the acks say about each detector, read from the mirror over the findings observed in a
///     window. Every test has a database of its own.
/// </summary>
public sealed class PrecisionStorageTests : IAsyncLifetime
{
    private const long DayMs = 86_400_000;
    private const long NowMs = 1_800_000_500_000;

    private readonly string _path = Path.Combine(
        Path.GetTempPath(),
        $"perf-sentinel-hub-precision-{Guid.NewGuid():N}.db");

    private HubDatabase _database = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _database = new HubDatabase(Options.Create(new HubOptions { DatabasePath = _path }), TimeProvider.System);
        await _database.InitializeAsync(Token);
    }

    public ValueTask DisposeAsync()
    {
        TestPool.DeleteDatabase(_path);
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task Counts_split_by_type_and_kind()
    {
        await SeedAsync("a", ("fp", "n_plus_one_sql"), ("int", "n_plus_one_sql"), ("none", "n_plus_one_sql"),
            ("slow", "slow_sql"));
        await AckAsync("a", Ack("fp", AckKinds.FalsePositive), Ack("int", AckKinds.Intentional),
            Ack("slow", AckKinds.Other));

        var rows = await ReadAsync(["a"]);

        Assert.Equal(
            [
                new PrecisionCounts("n_plus_one_sql", 3, 2, 0, 1, 1, 0),
                new PrecisionCounts("slow_sql", 1, 1, 0, 0, 0, 1)
            ],
            rows);
    }

    [Fact]
    public async Task An_untyped_ack_counts_as_acked_and_untyped()
    {
        await SeedAsync("a", ("sig", "n_plus_one_sql"));
        await AckAsync("a", Ack("sig", null));

        Assert.Equal(new PrecisionCounts("n_plus_one_sql", 1, 1, 1, 0, 0, 0), Assert.Single(await ReadAsync(["a"])));
    }

    [Fact]
    public async Task Conflicting_kinds_across_sources_take_false_positive_first()
    {
        await SeedAsync("a", ("sig", "n_plus_one_sql"));
        await SeedAsync("b", ("sig", "n_plus_one_sql"));
        await AckAsync("a", Ack("sig", AckKinds.Intentional));
        await AckAsync("b", Ack("sig", AckKinds.FalsePositive));

        var row = Assert.Single(await ReadAsync(["a", "b"]));

        Assert.Equal(new PrecisionCounts("n_plus_one_sql", 1, 1, 0, 1, 0, 0), row);
    }

    [Fact]
    public async Task An_expired_ack_does_not_count()
    {
        await SeedAsync("a", ("sig", "n_plus_one_sql"));
        await AckAsync("a", Ack("sig", AckKinds.FalsePositive) with { ExpiresAtMs = NowMs - 1 });

        Assert.Equal(new PrecisionCounts("n_plus_one_sql", 1, 0, 0, 0, 0, 0), Assert.Single(await ReadAsync(["a"])));
    }

    [Fact]
    public async Task A_finding_outside_the_window_is_not_counted()
    {
        await SeedAsync("a", ("sig", "n_plus_one_sql"));
        await AckAsync("a", Ack("sig", AckKinds.FalsePositive));
        var day = NowMs / DayMs;

        Assert.Empty(await ReadAsync(["a"], (day + 1) * DayMs, (day + 2) * DayMs));
        Assert.Single(await ReadAsync(["a"], day * DayMs, day * DayMs + 1));
    }

    [Fact]
    public async Task A_restricted_scope_counts_only_the_copies_it_reads()
    {
        await SeedAsync("a", ("sig", "n_plus_one_sql"));
        await SeedAsync("b", ("sig", "n_plus_one_sql"));
        await AckAsync("a");
        await AckAsync("b", Ack("sig", AckKinds.FalsePositive));
        var onlyA = AccessScope.Of([AccessPattern.Compile(new PatternOptions { Source = "a" })]);

        Assert.Equal(new PrecisionCounts("n_plus_one_sql", 1, 0, 0, 0, 0, 0),
            Assert.Single(await ReadAsync(["a", "b"], access: onlyA)));
        // The same read unrestricted sees the ack at b.
        Assert.Equal(new PrecisionCounts("n_plus_one_sql", 1, 1, 0, 1, 0, 0),
            Assert.Single(await ReadAsync(["a", "b"])));
    }

    [Fact]
    public async Task A_source_left_out_of_the_read_is_not_counted()
    {
        await SeedAsync("a", ("sig", "n_plus_one_sql"));
        await SeedAsync("b", ("other", "slow_sql"));

        Assert.Equal(["n_plus_one_sql"], (await ReadAsync(["a"])).Select(row => row.FindingType));
        Assert.Empty(await ReadAsync([]));
    }

    private Task<IReadOnlyList<PrecisionCounts>> ReadAsync(
        IReadOnlyList<string> sourceIds,
        long fromMs = 0,
        long toMs = long.MaxValue,
        AccessScope? access = null)
    {
        return _database.ReadDetectorPrecisionAsync(sourceIds, fromMs, toMs, NowMs, access, Token);
    }

    private Task SeedAsync(string sourceId, params (string Signature, string Type)[] findings)
    {
        return _database.UpsertBatchAsync(
            new SourceSnapshot(sourceId, sourceId, "test", "0.52.0"),
            FindingJson.Batch([
                .. findings.Select(finding =>
                    FindingJson.Envelope(finding.Signature, finding.Type, storedAtMs: NowMs - 1000))
            ]),
            NowMs - 1000,
            Token);
    }

    private Task AckAsync(string sourceId, params ParsedAck[] acks)
    {
        return _database.ReplaceSourceAcksAsync(sourceId, acks, AckReadStates.Ok, NowMs - 500, Token);
    }

    private static ParsedAck Ack(string signature, string? kind)
    {
        return new ParsedAck(signature, "daemon", "robin", "known", "2027-01-15T10:00:00Z", null, null, kind);
    }
}
