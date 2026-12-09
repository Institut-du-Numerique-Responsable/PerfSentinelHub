using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using PerfSentinelHub.Api;
using PerfSentinelHub.Configuration;
using PerfSentinelHub.Storage;

namespace PerfSentinelHub.Tests.Storage;

public sealed class CorrelationStorageTests : IAsyncLifetime
{
    private const long ObservedAt = 1_800_000_500_000;

    private readonly string _path = Path.Combine(
        Path.GetTempPath(),
        $"perf-sentinel-hub-episodes-{Guid.NewGuid():N}.db");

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

    private async Task StoreAsync(string sourceId, params JsonObject[] copies)
    {
        // One call per copy, so a test decides the order in which they land.
        foreach (var copy in copies)
            Assert.True(await _database.TryUpsertEpisodesAsync(
                sourceId, EpisodeJson.Parsed(copy), ObservedAt, TestContext.Current.CancellationToken));
    }

    // One line per row, so a failure prints every merged column at once.
    private async Task<string> RowAsync(string id, string sourceId = "daemon-a")
    {
        return await ScalarAsync(
            """
            SELECT started_at_ms || ' ' || last_seen_ms || ' ' || IFNULL(ended_at_ms, '-') || ' ' ||
                   peak_confidence || ' ' || peak_co_occurrences || ' ' || last_confidence || ' ' ||
                   last_co_occurrences || ' ' || IFNULL(sample_trace_id, '-')
            FROM correlation_episodes WHERE id = $id AND source_id = $source_id;
            """, id, sourceId);
    }

    // peak_lift min_q_value last_lift last_q_value last_approximate, '-' for NULL.
    private async Task<string> StatisticsAsync(string id, string sourceId = "daemon-a")
    {
        return await ScalarAsync(
            """
            SELECT IFNULL(peak_lift, '-') || ' ' || IFNULL(min_q_value, '-') || ' ' || IFNULL(last_lift, '-') || ' ' ||
                   IFNULL(last_q_value, '-') || ' ' || IFNULL(last_approximate, '-')
            FROM correlation_episodes WHERE id = $id AND source_id = $source_id;
            """, id, sourceId);
    }

    private async Task<string> ScalarAsync(string sql, string id = "", string sourceId = "daemon-a")
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var connection = await _database.OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$source_id", sourceId);
        return Convert.ToString(await command.ExecuteScalarAsync(cancellationToken),
            CultureInfo.InvariantCulture)!;
    }

    [Fact]
    public async Task A_pushed_episode_keeps_both_sides_and_records_the_import()
    {
        await StoreAsync("daemon-a", EpisodeJson.Episode(EpisodeJson.Id(1)));

        Assert.Equal("1800000000000 1800000060000 - 0.92 41 0.88 37 4bf92f3577b34da6a3ce929d0e0e4736",
            await RowAsync(EpisodeJson.Id(1)));
        Assert.Equal("n_plus_one_sql order-svc pool_saturation payment-svc 1800000500000 1800000500000",
            await ScalarAsync(
                """
                SELECT source_type || ' ' || source_service || ' ' || target_type || ' ' || target_service || ' ' ||
                       first_seen_ms || ' ' || last_seen_hub_ms
                FROM correlation_episodes WHERE id = $id AND source_id = $source_id;
                """, EpisodeJson.Id(1)));
        Assert.Equal("1800000500000",
            await ScalarAsync("SELECT last_import_ms FROM source_imports WHERE source_id = $source_id;"));
        Assert.Equal("0", await ScalarAsync("SELECT COUNT(*) FROM source_state WHERE source_id = $source_id;"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Two_copies_converge_whatever_their_order(bool olderFirst)
    {
        var id = EpisodeJson.Id(2);
        var older = EpisodeJson.Episode(id);
        // A later round: a start precise to one round, rolling values that drifted, an end.
        var newer = EpisodeJson.Episode(id, 1_800_000_010_000, 1_800_000_120_000, 1_800_000_120_000);
        newer["peak_confidence"] = 0.8;
        newer["peak_co_occurrences"] = 30;
        newer["last_confidence"] = 0.7;
        newer["last_co_occurrences"] = 25;
        newer["sample_trace_id"] = "abababababababababababababababab";

        await StoreAsync("daemon-a", olderFirst ? [older, newer] : [newer, older]);

        Assert.Equal("1800000000000 1800000120000 1800000120000 0.92 41 0.7 25 abababababababababababababababab",
            await RowAsync(id));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_close_and_an_update_of_the_same_moment_converge_on_the_close(bool updateFirst)
    {
        var id = EpisodeJson.Id(3);
        var update = EpisodeJson.Episode(id);
        // Queued at the last co-occurrence of the update before it, its rolling values drifted since.
        var close = EpisodeJson.Episode(id, endedAtMs: 1_800_000_060_000);
        close["last_confidence"] = 0.8;
        close["last_co_occurrences"] = 30;

        await StoreAsync("daemon-a", updateFirst ? [update, close] : [close, update]);

        Assert.Equal("1800000000000 1800000060000 1800000060000 0.92 41 0.8 30 4bf92f3577b34da6a3ce929d0e0e4736",
            await RowAsync(id));
    }

    [Fact]
    public async Task Two_daemons_keep_a_copy_each()
    {
        var id = EpisodeJson.Id(4);
        var other = EpisodeJson.Episode(id);
        other["peak_confidence"] = 0.5;

        await StoreAsync("daemon-a", EpisodeJson.Episode(id));
        await StoreAsync("daemon-b", other);

        Assert.StartsWith("1800000000000 1800000060000 - 0.92 ", await RowAsync(id));
        Assert.StartsWith("1800000000000 1800000060000 - 0.5 ", await RowAsync(id, "daemon-b"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Two_copies_keep_the_highest_lift_and_the_lowest_q_value(bool olderFirst)
    {
        var id = EpisodeJson.Id(5);
        var a = EpisodeJson.Episode(id);
        a["peak_lift"] = 3.0;
        a["min_q_value"] = 0.01;
        var b = EpisodeJson.Episode(id, lastSeenMs: 1_800_000_120_000);
        b["peak_lift"] = 2.0;
        b["min_q_value"] = 0.001;
        b["last_lift"] = 1.5;
        b["last_q_value"] = 0.02;
        b["last_approximate"] = true;

        await StoreAsync("daemon-a", olderFirst ? [a, b] : [b, a]);

        Assert.Equal("3.0 0.001 1.5 0.02 1", await StatisticsAsync(id));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Test_figures_survive_a_copy_without_them(bool olderFirst)
    {
        var id = EpisodeJson.Id(6);
        // The newer copy comes from a daemon older than 0.52.0.
        var a = EpisodeJson.Episode(id, lastSeenMs: 1_800_000_120_000);
        foreach (var key in new[] { "peak_lift", "last_lift", "min_q_value", "last_q_value", "last_approximate" })
            a.Remove(key);
        var b = EpisodeJson.Episode(id);

        await StoreAsync("daemon-a", olderFirst ? [b, a] : [a, b]);

        Assert.Equal("4.2 0.0004 - - -", await StatisticsAsync(id));
    }

    [Fact]
    public async Task A_database_from_before_the_test_figures_gains_their_columns()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var id = EpisodeJson.Id(7);
        await StoreAsync("daemon-a", EpisodeJson.Episode(id));
        await using (var connection = await _database.OpenConnectionAsync(cancellationToken))
        await using (var downgrade = connection.CreateCommand())
        {
            downgrade.CommandText = LegacySchema.WithoutCorrelationStatistics;
            await downgrade.ExecuteNonQueryAsync(cancellationToken);
        }

        _database = new HubDatabase(Options.Create(new HubOptions { DatabasePath = _path }), TimeProvider.System);
        await _database.InitializeAsync(cancellationToken);
        // A third boot must not replay the ALTER.
        _database = new HubDatabase(Options.Create(new HubOptions { DatabasePath = _path }), TimeProvider.System);
        await _database.InitializeAsync(cancellationToken);

        var listed = Assert.Single(await _database.ListEpisodesAsync(
            new CorrelationQuery(null, null, null, null, null, false, ObservedAt, 0, 10), cancellationToken));
        Assert.Null(listed.PeakLift);
        Assert.Null(listed.LastLift);
        Assert.Null(listed.MinQValue);
        Assert.Null(listed.LastQValue);
        Assert.Null(listed.LastApproximate);
        Assert.Equal("1", await ScalarAsync("SELECT count(*) FROM schema_migrations WHERE version = 29;"));

        // A later co-occurrence: the last_* follow the newer copy, the extremes take the first known value.
        await StoreAsync("daemon-a", EpisodeJson.Episode(id, lastSeenMs: 1_800_000_120_000));

        Assert.Equal("4.2 0.0004 3.9 0.001 0", await StatisticsAsync(id));
    }
}
