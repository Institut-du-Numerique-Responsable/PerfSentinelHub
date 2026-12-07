using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using PerfSentinelHub.Collection;
using PerfSentinelHub.Configuration;
using PerfSentinelHub.Links;
using PerfSentinelHub.Maintenance;
using PerfSentinelHub.Storage;

namespace PerfSentinelHub.Tests.Maintenance;

public sealed class WorkerAndRetentionTests : IDisposable
{
    private readonly string _databasePath = Path.Combine(
        Path.GetTempPath(),
        $"perf-sentinel-hub-retention-{Guid.NewGuid():N}.db");

    private static string UnwritablePath => Path.Combine(
        Path.GetTempPath(),
        $"perf-sentinel-hub-missing-{Guid.NewGuid():N}",
        "hub.db");

    public void Dispose()
    {
        TestPool.DeleteDatabase(_databasePath);
    }

    [Theory]
    [InlineData(1, 0.0, 800)]
    [InlineData(1, 1.0, 1200)]
    [InlineData(10, 0.5, 300000)]
    public void Backoff_is_jittered_and_capped(int failures, double sample, int expectedMs)
    {
        Assert.Equal(TimeSpan.FromMilliseconds(expectedMs), Backoff.Delay(failures, sample));
    }

    [Fact]
    public async Task Purge_uses_last_seen_for_findings_sources_heartbeats_and_state()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var database = new HubDatabase(
            Options.Create(new HubOptions { DatabasePath = _databasePath }),
            TimeProvider.System);
        await database.InitializeAsync(cancellationToken);
        await using (var connection = await database.OpenConnectionAsync(cancellationToken))
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                                  INSERT INTO findings VALUES
                                    ('old','svc','type','warning','/old','h',NULL,100,500,'local_batch',1),
                                    ('recent','svc','type','warning','/recent','h',NULL,1200,1500,'local_batch',1),
                                    ('seen-again','svc','type','warning','/again','h',NULL,100,1500,'local_batch',1);
                                  INSERT INTO endpoint_heartbeats VALUES
                                    ('a','svc','/old',500),
                                    ('a','svc','/recent',1500);
                                  INSERT INTO finding_sources
                                    (signature,source_id,source_name,environment,producer_version,
                                     first_seen_ms,last_seen_ms)
                                  VALUES
                                    ('seen-again','stale','Stale','staging','0.11.2',100,500),
                                    ('seen-again','fresh','Fresh','production','0.11.2',100,1500);
                                  INSERT INTO source_state(source_id, last_attempt_ms) VALUES
                                    ('retired',500),
                                    ('active',1500);
                                  INSERT INTO incidents VALUES
                                    ('old-incident','a','svc','restart',100,NULL,0,200,NULL,0,'{}',100,500,'[]'),
                                    ('kept-incident','a','svc','restart',100,NULL,0,200,NULL,0,'{}',100,1500,'[]');
                                  """;
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        await database.PurgeAsync(1000, 1000, 0, 0, cancellationToken);

        await using var reopened = await database.OpenConnectionAsync(cancellationToken);
        Assert.Equal(2L, await CountAsync(reopened, "findings", cancellationToken));
        Assert.Equal(1L, await CountAsync(reopened, "endpoint_heartbeats", cancellationToken));
        Assert.Equal(1L, await CountAsync(reopened, "finding_sources", cancellationToken));
        Assert.Equal(1L, await CountAsync(reopened, "source_state", cancellationToken));
        // On the Hub clock, like a finding: at_ms is the alerting clock and says
        // nothing about when this copy was last refreshed.
        Assert.Equal(1L, await CountAsync(reopened, "incidents", cancellationToken));
    }

    [Fact]
    public async Task Purge_drops_observation_days_before_the_cutoff_day_and_keeps_the_boundary_day()
    {
        const long dayMs = 86_400_000;
        var cancellationToken = TestContext.Current.CancellationToken;
        var database = new HubDatabase(
            Options.Create(new HubOptions { DatabasePath = _databasePath }),
            TimeProvider.System);
        await database.InitializeAsync(cancellationToken);
        await using (var connection = await database.OpenConnectionAsync(cancellationToken))
        await using (var command = connection.CreateCommand())
        {
            // No findings row behind them: an orphan observation leaves with its day too.
            command.CommandText = """
                                  INSERT INTO finding_observations(signature, source_id, day, severity, severity_rank)
                                  VALUES
                                    ('orphan','a',1,'warning',2),
                                    ('orphan','a',2,'warning',2),
                                    ('orphan','a',3,'warning',2),
                                    ('orphan','a',4,'critical',3);
                                  """;
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        // The cutoff falls inside day 3, which is kept whole.
        await database.PurgeAsync(3 * dayMs + dayMs / 2, 3 * dayMs + dayMs / 2, 0, 0, cancellationToken);

        await using var reopened = await database.OpenConnectionAsync(cancellationToken);
        await using var read = reopened.CreateCommand();
        read.CommandText = "SELECT group_concat(day, ',') FROM (SELECT day FROM finding_observations ORDER BY day);";
        Assert.Equal("3,4", (string)(await read.ExecuteScalarAsync(cancellationToken))!);
    }

    // Counts and days leave by their day, the cutoff's own day kept whole; a ledger by its last read.
    [Fact]
    public async Task Detection_rows_leave_with_their_day()
    {
        const long dayMs = 86_400_000;
        const string ledger = "6f1c2a8e-3b4d-4e5f-8a9b-0c1d2e3f4a5b";
        var cancellationToken = TestContext.Current.CancellationToken;
        var database = new HubDatabase(
            Options.Create(new HubOptions { DatabasePath = _databasePath }),
            TimeProvider.System);
        await database.InitializeAsync(cancellationToken);
        await database.MergeDetectionPageAsync("a", new DetectionLedgerPage(
                ledger, 0, 4, 2, null,
                [new DetectionCountRow(2, "sig", 1, null), new DetectionCountRow(3, "sig", 1, null)],
                [
                    new DetectionDayRow(2, false, false, 0, null, 0, 0, 1.0,
                        TracesByService: new Dictionary<string, long> { ["orders"] = 2 }),
                    new DetectionDayRow(3, false, false, 0, null, 0, 0, 1.0)
                ],
                null, true),
            false, 3 * dayMs, cancellationToken);
        await database.MergeDetectionPageAsync("b", new DetectionLedgerPage(
                ledger, 0, 4, 4, null, [],
                [
                    new DetectionDayRow(4, false, false, 0, null, 0, 0, 1.0,
                        TracesByService: new Dictionary<string, long> { ["orders"] = 4 })
                ], null),
            false, 4 * dayMs, cancellationToken);

        await database.PurgeAsync(3 * dayMs + dayMs / 2, 3 * dayMs + dayMs / 2, 0, 0, cancellationToken);

        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var read = connection.CreateCommand();
        read.CommandText = """
                           SELECT (SELECT group_concat(day, ',') FROM detection_counts) || ' | ' ||
                                  (SELECT group_concat(day, ',') FROM (SELECT day FROM detection_days ORDER BY day)) || ' | ' ||
                                  (SELECT group_concat(source_id, ',') FROM detection_ledgers) || ' | ' ||
                                  (SELECT group_concat(day, ',') FROM detection_split_days) || ' | ' ||
                                  (SELECT group_concat(day, ',') FROM detection_day_services);
                           """;
        Assert.Equal("3 | 3,4 | b | 3 | 4", (string)(await read.ExecuteScalarAsync(cancellationToken))!);
    }

    [Fact]
    public async Task Detection_aggregates_outlive_the_finding_retention()
    {
        const long dayMs = 86_400_000;
        var cancellationToken = TestContext.Current.CancellationToken;
        var database = new HubDatabase(
            Options.Create(new HubOptions { DatabasePath = _databasePath }),
            TimeProvider.System);
        await database.InitializeAsync(cancellationToken);
        await using (var connection = await database.OpenConnectionAsync(cancellationToken))
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = $"""
                                   INSERT INTO findings VALUES
                                     ('sig','svc','type','warning','/old','h',NULL,{50 * dayMs},{50 * dayMs},'local_batch',1);
                                   """;
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        await database.MergeDetectionPageAsync("a", new DetectionLedgerPage(
                "6f1c2a8e-3b4d-4e5f-8a9b-0c1d2e3f4a5b", 0, 50, 5, null,
                [new DetectionCountRow(5, "sig", 1, null), new DetectionCountRow(50, "sig", 1, null)],
                [
                    new DetectionDayRow(5, false, false, 0, null, 0, 0, 1.0),
                    new DetectionDayRow(50, false, false, 0, null, 0, 0, 1.0)
                ],
                null),
            false, 50 * dayMs, cancellationToken);

        await database.PurgeAsync(100 * dayMs, 10 * dayMs, 0, 0, cancellationToken);

        await using var reopened = await database.OpenConnectionAsync(cancellationToken);
        Assert.Equal(0L, await CountAsync(reopened, "findings", cancellationToken));
        Assert.Equal(1L, await CountAsync(reopened, "detection_ledgers", cancellationToken));
        await using var read = reopened.CreateCommand();
        read.CommandText = """
                           SELECT (SELECT group_concat(day, ',') FROM detection_counts) || ' | ' ||
                                  (SELECT group_concat(day, ',') FROM detection_days);
                           """;
        Assert.Equal("50 | 50", (string)(await read.ExecuteScalarAsync(cancellationToken))!);
    }

    // A detection retention shorter than Retention reads as Retention: the recap reads the detection
    // days of every finding the Hub holds.
    [Theory]
    [InlineData(10, 30)]
    [InlineData(30, 10)]
    public async Task The_worker_purges_detections_on_the_longer_clock(int retentionDays, int detectionDays)
    {
        const long dayMs = 86_400_000;
        var cancellationToken = TestContext.Current.CancellationToken;
        var options = Options.Create(new HubOptions
        {
            DatabasePath = _databasePath,
            Retention = TimeSpan.FromDays(retentionDays),
            DetectionRetention = TimeSpan.FromDays(detectionDays)
        });
        var clock = new FakeTimeProvider(DateTimeOffset.FromUnixTimeMilliseconds(1_800_000_000_000));
        var database = new HubDatabase(options, clock);
        await database.InitializeAsync(cancellationToken);
        var today = (int)(clock.GetUtcNow().ToUnixTimeMilliseconds() / dayMs);
        // The 40-day-old row is the proof the pass ran; the 20-day-old one sits between the two clocks.
        await database.MergeDetectionPageAsync("a", new DetectionLedgerPage(
                "6f1c2a8e-3b4d-4e5f-8a9b-0c1d2e3f4a5b", 0, today, today - 40, null, [],
                [
                    new DetectionDayRow(today - 40, false, false, 0, null, 0, 0, 1.0),
                    new DetectionDayRow(today - 20, false, false, 0, null, 0, 0, 1.0)
                ],
                null),
            false, clock.GetUtcNow().ToUnixTimeMilliseconds(), cancellationToken);
        using var worker = new RetentionWorker(database, options, clock, new ListLogger<RetentionWorker>());

        await worker.StartAsync(cancellationToken);
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        for (var attempt = 0;
             attempt < 500 && await CountAsync(connection, "detection_days", cancellationToken) > 1;
             attempt++)
            await Task.Delay(10, cancellationToken);

        await using var read = connection.CreateCommand();
        read.CommandText = "SELECT group_concat(day, ',') FROM detection_days;";
        Assert.Equal($"{today - 20}", (string)(await read.ExecuteScalarAsync(cancellationToken))!);
        await StopQuietlyAsync(worker, cancellationToken);
    }

    [Fact]
    public async Task Purge_removes_a_grouping_no_source_saw_since_the_cutoff()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var database = new HubDatabase(
            Options.Create(new HubOptions { DatabasePath = _databasePath }),
            TimeProvider.System);
        await database.InitializeAsync(cancellationToken);
        await using (var connection = await database.OpenConnectionAsync(cancellationToken))
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                                  INSERT INTO finding_groupings(signature, source_id, grouping, last_seen_ms)
                                  VALUES ('sig','a','test',500), ('sig','a','staging',1500);
                                  """;
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        await database.PurgeAsync(1000, 1000, 0, 0, cancellationToken);

        await using var reopened = await database.OpenConnectionAsync(cancellationToken);
        await using var read = reopened.CreateCommand();
        read.CommandText = "SELECT group_concat(grouping, ',') FROM finding_groupings;";
        Assert.Equal("staging", (string)(await read.ExecuteScalarAsync(cancellationToken))!);
    }

    [Fact]
    public async Task Purge_drops_an_episode_last_seen_before_the_cutoff()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var database = new HubDatabase(
            Options.Create(new HubOptions { DatabasePath = _databasePath }),
            TimeProvider.System);
        await database.InitializeAsync(cancellationToken);
        await database.TryUpsertEpisodesAsync("a", EpisodeJson.Parsed(
                EpisodeJson.Episode(EpisodeJson.Id(1), lastSeenMs: 1_800_000_060_000),
                EpisodeJson.Episode(EpisodeJson.Id(2), lastSeenMs: 1_800_000_960_000)),
            1_800_001_000_000, cancellationToken);

        await database.PurgeAsync(1_800_000_500_000, 1_800_000_500_000, 0, 0, cancellationToken);

        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var read = connection.CreateCommand();
        read.CommandText = "SELECT group_concat(id, ',') FROM correlation_episodes;";
        Assert.Equal(EpisodeJson.Id(2), (string)(await read.ExecuteScalarAsync(cancellationToken))!);
    }

    // An attribute rides its own last_seen_ms, an incident's pairs leave with the incident.
    [Fact]
    public async Task Purge_removes_attributes_no_source_saw_since_the_cutoff_and_the_pairs_of_purged_incidents()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var database = new HubDatabase(
            Options.Create(new HubOptions { DatabasePath = _databasePath }),
            TimeProvider.System);
        await database.InitializeAsync(cancellationToken);
        await using (var connection = await database.OpenConnectionAsync(cancellationToken))
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                                  INSERT INTO finding_attributes VALUES
                                    ('sig','a','team','old','team','old',500),
                                    ('sig','a','team','new','team','new',1500);
                                  INSERT INTO incidents VALUES
                                    ('old-incident','a','svc','restart',100,NULL,0,200,NULL,0,'[]',100,500,'[]'),
                                    ('kept-incident','a','svc','restart',100,NULL,0,200,NULL,0,'[]',100,1500,'[]');
                                  INSERT INTO incident_attributes VALUES
                                    ('old-incident','a','team','old',500),
                                    ('kept-incident','a','team','new',1500);
                                  """;
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        await database.PurgeAsync(1000, 1000, 0, 0, cancellationToken);

        await using var reopened = await database.OpenConnectionAsync(cancellationToken);
        await using var read = reopened.CreateCommand();
        read.CommandText = "SELECT group_concat(attr_value, ',') FROM finding_attributes;";
        Assert.Equal("new", (string)(await read.ExecuteScalarAsync(cancellationToken))!);
        read.CommandText = "SELECT group_concat(id || ' ' || attr_value, ',') FROM incident_attributes;";
        Assert.Equal("kept-incident new", (string)(await read.ExecuteScalarAsync(cancellationToken))!);
    }

    [Fact]
    public async Task Purge_removes_a_mirrored_ack_that_no_read_refreshed_since_the_cutoff()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var database = new HubDatabase(
            Options.Create(new HubOptions { DatabasePath = _databasePath }),
            TimeProvider.System);
        await database.InitializeAsync(cancellationToken);
        await using (var connection = await database.OpenConnectionAsync(cancellationToken))
        await using (var command = connection.CreateCommand())
        {
            // Every read rewrites its source's rows, so an old read_at_ms is a
            // source the Hub stopped reading, not an ack that aged.
            command.CommandText = """
                                  INSERT INTO source_acks
                                    (source_id, signature, origin, acked_by, acked_at, read_at_ms)
                                  VALUES
                                    ('retired','sig','daemon','alice','2026-01-01T00:00:00Z',500),
                                    ('active','sig','toml','ci-bot','2026-01-01',1500);
                                  """;
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        await database.PurgeAsync(1000, 1000, 0, 0, cancellationToken);

        await using var reopened = await database.OpenConnectionAsync(cancellationToken);
        await using var read = reopened.CreateCommand();
        read.CommandText = "SELECT group_concat(source_id, ',') FROM source_acks;";
        Assert.Equal("active", (string)(await read.ExecuteScalarAsync(cancellationToken))!);
    }

    [Fact]
    public async Task Poll_worker_keeps_running_when_a_storage_write_fails()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var options = Options.Create(new HubOptions
        {
            DatabasePath = UnwritablePath,
            Sources =
            [
                new SourceOptions
                {
                    Id = "unreachable",
                    Name = "Unreachable",
                    Environment = "test",
                    BaseUrl = new Uri("http://127.0.0.1:1")
                }
            ]
        });
        var clock = new FakeTimeProvider();
        var logger = new ListLogger<PollWorker>();
        var client = new DaemonClient(new HttpClient(), options);
        var database = new HubDatabase(options, clock);
        var poller = new SourcePoller(
            client,
            database,
            new IncidentReader(client, database, NullLogger<IncidentReader>.Instance, new IncidentLinkQueue()),
            new AckReader(client, database, NullLogger<AckReader>.Instance),
            new DetectionReader(client, database, new DetectionWatch(), NullLogger<DetectionReader>.Instance),
            new RingWatch(),
            clock,
            NullLogger<SourcePoller>.Instance);
        using var worker = new PollWorker(poller, options, clock, logger);

        await worker.StartAsync(cancellationToken);
        await WaitForAsync(() => logger.Messages.Count > 0);

        Assert.Contains(logger.Messages, message => message.Contains("unreachable", StringComparison.Ordinal));
        Assert.False(worker.ExecuteTask!.IsCompleted);
        await StopQuietlyAsync(worker, cancellationToken);
    }

    [Fact]
    public async Task A_trace_backend_is_never_polled()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var options = Options.Create(new HubOptions
        {
            DatabasePath = UnwritablePath,
            Sources =
            [
                new SourceOptions
                {
                    Id = "victoria",
                    Name = "Victoria Traces",
                    Environment = "test",
                    Kind = SourceKinds.JaegerQuery,
                    BaseUrl = new Uri("http://127.0.0.1:1")
                }
            ]
        });
        var clock = new FakeTimeProvider();
        var client = new DaemonClient(new HttpClient(), options);
        var database = new HubDatabase(options, clock);
        var poller = new SourcePoller(
            client,
            database,
            new IncidentReader(client, database, NullLogger<IncidentReader>.Instance, new IncidentLinkQueue()),
            new AckReader(client, database, NullLogger<AckReader>.Instance),
            new DetectionReader(client, database, new DetectionWatch(), NullLogger<DetectionReader>.Instance),
            new RingWatch(),
            clock,
            NullLogger<SourcePoller>.Instance);
        using var worker = new PollWorker(poller, options, clock, NullLogger<PollWorker>.Instance);

        await worker.StartAsync(cancellationToken);
        await WaitForAsync(() => worker.ExecuteTask!.IsCompleted);

        // The daemon case above never completes because it polls forever. With
        // nothing pollable the loop has no source at all, which is the point:
        // a backend serves no findings endpoint and would be marked
        // unreachable on every interval.
        Assert.True(worker.ExecuteTask!.IsCompleted);
        await StopQuietlyAsync(worker, cancellationToken);
    }

    [Fact]
    public async Task Retention_worker_keeps_running_when_a_purge_fails()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var options = Options.Create(new HubOptions { DatabasePath = UnwritablePath });
        var clock = new FakeTimeProvider();
        var logger = new ListLogger<RetentionWorker>();
        using var worker = new RetentionWorker(new HubDatabase(options, clock), options, clock, logger);

        await worker.StartAsync(cancellationToken);
        await WaitForAsync(() => logger.Messages.Count > 0);

        Assert.False(worker.ExecuteTask!.IsCompleted);
        await StopQuietlyAsync(worker, cancellationToken);
    }

    [Fact]
    public async Task The_daily_pass_purges_reports_past_their_retention()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var options = Options.Create(new HubOptions
        {
            DatabasePath = _databasePath,
            Recaps = new RecapsOptions { Retention = TimeSpan.FromDays(32) }
        });
        var clock = new FakeTimeProvider(DateTimeOffset.FromUnixTimeMilliseconds(1_800_000_000_000));
        var database = new HubDatabase(options, clock);
        await database.InitializeAsync(cancellationToken);
        var nowMs = clock.GetUtcNow().ToUnixTimeMilliseconds();
        await database.InsertRecapReportAsync(
            Report("old", nowMs - (long)TimeSpan.FromDays(33).TotalMilliseconds), [(RecapChannels.Webhook, "ops")],
            cancellationToken);
        await database.InsertRecapReportAsync(
            Report("kept", nowMs - (long)TimeSpan.FromDays(31).TotalMilliseconds), [], cancellationToken);
        using var worker = new RetentionWorker(database, options, clock, new ListLogger<RetentionWorker>());

        await worker.StartAsync(cancellationToken);
        for (var attempt = 0;
             attempt < 500 && (await database.ListRecapReportsAsync(null, 10, cancellationToken)).Count > 1;
             attempt++)
            await Task.Delay(10, cancellationToken);

        Assert.Equal(["kept"], (await database.ListRecapReportsAsync(null, 10, cancellationToken)).Select(r => r.Id));
        Assert.Empty(await database.ListRecapDeliveriesAsync(["old"], cancellationToken));
        await StopQuietlyAsync(worker, cancellationToken);
    }

    private static RecapReportRecord Report(string id, long generatedAtMs)
    {
        return new RecapReportRecord(
            new RecapReportSummary(id, id, "week", "2026-10-19", "2026-10-25", RecapViewNames.All, true, false, null,
                generatedAtMs), "{}");
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        for (var attempt = 0; attempt < 500 && !condition(); attempt++)
            await Task.Delay(10);
    }

    private static async Task StopQuietlyAsync(
        BackgroundService worker,
        CancellationToken cancellationToken)
    {
        try
        {
            await worker.StopAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // The stop token cancels the worker loop; that is the expected shutdown path.
        }
    }

    [Fact]
    public async Task Purge_removes_finished_runs_and_never_an_unfinished_one()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var database = new HubDatabase(
            Options.Create(new HubOptions { DatabasePath = _databasePath }),
            TimeProvider.System);
        await database.InitializeAsync(cancellationToken);
        await using (var connection = await database.OpenConnectionAsync(cancellationToken))
        await using (var command = connection.CreateCommand())
        {
            // finished_at_ms is the 11th column; a queued run has none, which is
            // why the purge falls back to created_at_ms rather than skipping it.
            command.CommandText = """
                                  INSERT INTO analysis_runs
                                    (id,status,source_id,source_name,environment,kind,request_json,
                                     requested_by,created_at_ms,started_at_ms,finished_at_ms)
                                  VALUES
                                    ('old-done','succeeded','a','A','prod','daemon','{}','u',100,100,500),
                                    ('fresh-done','succeeded','a','A','prod','daemon','{}','u',1200,1200,1500),
                                    ('old-expired','expired','a','A','prod','daemon','{}','u',100,100,500),
                                    ('ancient-pending','pending','a','A','prod','daemon','{}','u',1,NULL,NULL),
                                    ('ancient-running','running','a','A','prod','daemon','{}','u',1,1,NULL);
                                  """;
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        await database.PurgeAsync(0, 0, 1000, 0, cancellationToken);

        await using var reopened = await database.OpenConnectionAsync(cancellationToken);
        var surviving = await IdsAsync(reopened, cancellationToken);
        // A run still queued or in flight is never purged, however old its row
        // looks: a worker is about to write to it, or already is.
        string[] expected = ["ancient-pending", "ancient-running", "fresh-done"];
        Assert.Equal(expected, surviving);
    }

    private static async Task<string[]> IdsAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT id FROM analysis_runs ORDER BY id;";
        var ids = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            ids.Add(reader.GetString(0));
        return [.. ids];
    }

    private static async Task<long> CountAsync(
        SqliteConnection connection,
        string table,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM {table};";
        return (long)(await command.ExecuteScalarAsync(cancellationToken))!;
    }
}
