using System.Globalization;
using Microsoft.Extensions.Time.Testing;
using PerfSentinelHub.Collection;
using PerfSentinelHub.Configuration;
using PerfSentinelHub.Jira;
using PerfSentinelHub.Storage;

namespace PerfSentinelHub.Tests.Jira;

/// <summary>The facts a ticket reads from the store, on Thursday 2026-10-29 10:00 UTC.</summary>
public sealed class JiraFactsTests : IAsyncLifetime
{
    private const long DayMs = 86_400_000;
    private const int Thu = 20755;
    private const string Ledger = "00000000-0000-4000-8000-000000000001";
    private const string S = "n_plus_one_sql:cart:0000000000000000000000000000000000000001";

    private readonly FakeTimeProvider _clock =
        new(DateTimeOffset.Parse("2026-10-29T10:00:00Z", CultureInfo.InvariantCulture));

    private readonly HubOptions _options;
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"perf-sentinel-hub-jira-{Guid.NewGuid():N}.db");
    private HubDatabase _database = null!;

    public JiraFactsTests()
    {
        _options = new HubOptions
        {
            DatabasePath = _path,
            Sources = [new SourceOptions { Id = "a", Name = "Shop", Environment = "prod", BaseUrl = new Uri("http://127.0.0.1:1") }],
            Jira = new JiraOptions()
        };
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _database = new HubDatabase(Microsoft.Extensions.Options.Options.Create(_options), _clock);
        await _database.InitializeAsync(Token);
    }

    public ValueTask DisposeAsync()
    {
        TestPool.DeleteDatabase(_path);
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task A_ticket_reads_the_seven_utc_days_up_to_today()
    {
        await _database.UpsertBatchAsync(
            new SourceSnapshot("a", "Shop", "prod", "0.51.0"),
            FindingJson.Batch(FindingJson.Envelope(S)), Thu * DayMs + 3_600_000, Token);
        // A priced day with 100 extra I/O on each of the eight days from Thu - 7 to today.
        var days = Enumerable.Range(Thu - 7, 7)
            .Select(day => new DetectionDayRow(day, true, false, 0, null, 0, 0, 1.0, 1.0, 1))
            .Append(new DetectionDayRow(Thu, false, false, 0, null, 0, 0, 1.0, 1.0, 1));
        var counts = Enumerable.Range(Thu - 7, 8).Select(day => new DetectionCountRow(day, S, 1, 100));
        await _database.MergeDetectionPageAsync("a",
            new DetectionLedgerPage(Ledger, (Thu - 40L) * DayMs, Thu, Thu - 30, null, [.. counts], [.. days], null),
            true, _clock.GetUtcNow().ToUnixTimeMilliseconds(), Token);

        var facts = await JiraFacts.ReadAsync(_database, _options, S, null, "alice", null,
            _clock.GetUtcNow().ToUnixTimeMilliseconds(), Token);

        Assert.NotNull(facts);
        Assert.Equal(700, facts.ExtraIoOps);
        Assert.Equal(700, facts.Co2!.Grams);
    }
}
