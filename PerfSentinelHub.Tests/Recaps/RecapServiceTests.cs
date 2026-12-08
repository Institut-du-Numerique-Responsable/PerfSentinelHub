using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using PerfSentinelHub.Access;
using PerfSentinelHub.Api;
using PerfSentinelHub.Collection;
using PerfSentinelHub.Configuration;
using PerfSentinelHub.Links;
using PerfSentinelHub.Links.Models;
using PerfSentinelHub.Recaps;
using PerfSentinelHub.Storage;

namespace PerfSentinelHub.Tests.Recaps;

/// <summary>
///     The recap against its own database, on Thursday 2026-10-29 10:00 UTC unless a test moves the
///     clock. Ledgers are pushed, so a day sealed in a page is sealed in the store.
/// </summary>
public sealed class RecapServiceTests : IAsyncLifetime
{
    private const long DayMs = 86_400_000;

    // Monday 2026-10-26 and the Monday before; today is the Thursday of the first.
    private const int Mon = 20752;
    private const int Thu = 20755;
    private const int LastMon = 20745;
    private const string Ledger = "00000000-0000-4000-8000-000000000001";
    private const string S = "n_plus_one_sql:cart:0000000000000000000000000000000000000001";
    // The twin of S, the same tail under another type.
    private const string R = "redundant_sql:cart:0000000000000000000000000000000000000001";
    private const string T = "slow_sql:cart:0000000000000000000000000000000000000002";
    private const string U = "slow_sql:cart:0000000000000000000000000000000000000003";
    private const string V = "slow_sql:cart:0000000000000000000000000000000000000004";

    private static readonly SourceOptions[] Sources =
    [
        new() { Id = "a", Name = "Shop", Environment = "prod", BaseUrl = new Uri("http://127.0.0.1:1") },
        new() { Id = "b", Name = "Lab", Environment = "lab", BaseUrl = new Uri("http://127.0.0.1:2") },
        new()
        {
            Id = "t", Name = "Traces", Environment = "prod", Kind = SourceKinds.Tempo,
            BaseUrl = new Uri("http://127.0.0.1:3")
        }
    ];

    private readonly string _path = Path.Combine(Path.GetTempPath(), $"perf-sentinel-hub-recap-{Guid.NewGuid():N}.db");

    private FakeTimeProvider _clock = Clock("2026-10-29T10:00:00Z");

    private HubDatabase _database = null!;
    private RecapService _service = null!;

    private long NowMs => _clock.GetUtcNow().ToUnixTimeMilliseconds();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await StartAtAsync(_clock);
    }

    public ValueTask DisposeAsync()
    {
        TestPool.DeleteDatabase(_path);
        return ValueTask.CompletedTask;
    }

    private static FakeTimeProvider Clock(string utc)
    {
        return new FakeTimeProvider(DateTimeOffset.Parse(utc, CultureInfo.InvariantCulture));
    }

    // A fake clock only moves forward, so a test that needs an earlier day starts over on an empty store.
    private async Task StartAtAsync(FakeTimeProvider clock)
    {
        _clock = clock;
        _database = new HubDatabase(Configured(), _clock);
        await _database.InitializeAsync(Token);
        _service = new RecapService(_database, Configured(), _clock);
    }

    private IOptions<HubOptions> Configured()
    {
        return Options.Create(new HubOptions
        {
            DatabasePath = _path,
            Sources = [.. Sources]
        });
    }

    // ------------------------------------------------------------ ranking and tiles

    [Fact]
    public async Task Findings_with_io_rank_first_then_by_severity()
    {
        await SeedAsync("a", "w", Thu);
        await SeedAsync("a", "i", Thu, "info");
        await SeedAsync("a", "c", Thu, "critical");
        await SeedAsync("a", "n", Thu, "info");
        await LedgerAsync("a", [Sealed(Mon), Open(Thu)], [Count(Mon, "w", 50), Count(Mon, "i", 10)]);

        var snapshot = await RecapAsync();

        Assert.Equal(["w", "i", "c", "n"], snapshot.Priorities.Select(priority => priority.Signature));
        Assert.Equal([1, 2, 3, 4], snapshot.Priorities.Select(priority => priority.Rank));
    }

    [Fact]
    public async Task An_acked_finding_is_counted_not_ranked()
    {
        await SeedAsync("a", "big", Thu);
        await SeedAsync("a", "small", Thu);
        await SeedAsync("b", "alone", Thu);
        await LedgerAsync("a", [Sealed(Mon), Open(Thu)], [Count(Mon, "big", 300), Count(Mon, "small", 100)]);
        await _database.ReplaceSourceAcksAsync(
            "a", [new ParsedAck("big", "daemon", "robin", "known", "2026-09-20T10:00:00Z", null, null)],
            AckReadStates.Ok, NowMs, Token);

        var snapshot = await RecapAsync("prod");

        Assert.Equal(1, snapshot.Tiles.AckedFindings);
        Assert.Equal(1, snapshot.Tiles.ActiveFindings);
        Assert.Equal(100, snapshot.Tiles.AvoidableIoOps);
        Assert.Equal(0, snapshot.MorePriorities);
        // The Lab source has no ledger: its finding has no known I/O, which is not zero.
        var lab = await RecapAsync("lab");
        Assert.Null(lab.Tiles.AvoidableIoOps);
        Assert.Equal(0, lab.MorePriorities);
    }

    [Fact]
    public async Task Past_the_list_cap_the_costliest_finding_leads_and_the_tiles_count_the_whole_week()
    {
        // The costly finding was last seen on Monday, every filler after it: a recency cut drops it.
        await SeedAsync("a", "costly", Mon);
        var configured = Sources.Single(item => item.Id == "a");
        await _database.UpsertBatchAsync(
            new SourceSnapshot("a", configured.Name, configured.Environment, "0.37.1"),
            FindingJson.Batch([
                .. Enumerable.Range(0, RecapService.MaxFindings + 1)
                    .Select(index => FindingJson.Envelope($"filler-{index:D5}"))
            ]),
            Thu * DayMs + 3_600_000, Token);
        await LedgerAsync("a", [Sealed(Mon), Open(Thu)], [Count(Mon, "costly", 900)]);

        var snapshot = await RecapAsync();

        Assert.False(snapshot.Truncated);
        Assert.Equal(RecapService.MaxFindings, snapshot.Priorities.Count);
        Assert.Equal("costly", snapshot.Priorities[0].Signature);
        // The window is read slim, the kept priorities in full.
        Assert.Equal("SELECT * FROM orders WHERE id = ?", snapshot.Priorities[0].Template);
        Assert.Equal("Batch the lookups", snapshot.Priorities[^1].Suggestion);
        Assert.Equal(RecapService.MaxFindings + 2, snapshot.Tiles.ActiveFindings);
        Assert.Equal(900, snapshot.Tiles.AvoidableIoOps);
        Assert.Equal(RecapService.MaxFindings + 2 - RecapViews.PilotagePriorities, RecapViews.Pilotage(snapshot).MorePriorities);
        // The tech view says how many it left out past the cap.
        Assert.Equal(2, snapshot.MorePriorities);
    }

    [Fact]
    public async Task Past_the_list_cap_every_finding_still_moves_and_each_list_keeps_its_whole_length()
    {
        await SeedAsync("a", "costly", Mon);
        var configured = Sources.Single(item => item.Id == "a");
        // On a closed day with nothing the week before: every one of them is new.
        await _database.UpsertBatchAsync(
            new SourceSnapshot("a", configured.Name, configured.Environment, "0.37.1"),
            FindingJson.Batch([
                .. Enumerable.Range(0, RecapService.MaxFindings + 1)
                    .Select(index => FindingJson.Envelope($"filler-{index:D5}"))
            ]),
            Mon * DayMs + 3_600_000, Token);
        await LedgerAsync("a", [.. Days(Mon, 3), Open(Thu)], [Count(Mon, "costly", 900)]);

        var snapshot = await RecapAsync();

        Assert.Equal(RecapService.MaxFindings, snapshot.Movements.New.Count);
        Assert.Equal("costly", snapshot.Movements.New[0].Signature);
        Assert.Equal("filler-04998", snapshot.Movements.New[^1].Signature);
        Assert.Equal(new RecapMoveCounts(RecapService.MaxFindings + 2, 0, 0, 0, 0, 0), snapshot.Movements.Counts);
        // The screen's cut keeps the whole length, not the kept one.
        Assert.Equal(RecapService.MaxFindings + 2, RecapViews.Listed(snapshot).Movements.Counts!.New);
        Assert.False(snapshot.NothingMoved);
    }

    [Fact]
    public async Task Lists_under_the_cap_carry_no_counts()
    {
        await SeedAsync("a", T, Mon);
        await LedgerAsync("a", [.. Days(Mon, 3), Open(Thu)], [Count(Mon, T, 5)]);

        var snapshot = await RecapAsync();

        Assert.Single(snapshot.Movements.New);
        Assert.Null(snapshot.Movements.Counts);
        Assert.Equal(0, snapshot.MorePriorities);
    }

    [Fact]
    public async Task Action_counts_cover_the_current_signatures()
    {
        await SeedAsync("a", S, Thu);
        await SeedAsync("a", T, Thu);
        await SeedAsync("a", U, Mon);
        await SeedAsync("a", V, Mon);
        await SeedAsync("a", "gone", LastMon);
        await LedgerAsync("a", [.. WeekBefore(), Sealed(Mon + 1), Sealed(Mon + 2), Open(Thu)],
            [.. ThreeADay(U), Count(Mon + 1, V, 5)]);
        await ActionAsync(S, ActionStatuses.Todo);
        await ActionAsync(T, ActionStatuses.InProgress);
        await ActionAsync(U, ActionStatuses.Done);
        await ActionAsync(V, ActionStatuses.Done);
        // Done last week on a finding absent from the current read: not counted.
        await ActionAsync("gone", ActionStatuses.Done, LastMon * DayMs + 43_200_000);

        var actions = (await RecapAsync()).Tiles.Actions;

        Assert.Equal(new RecapActionCounts(1, 1, 2, 1, 1, 0), actions);
    }

    [Fact]
    public async Task A_source_without_a_ledger_ranks_by_severity_and_says_so()
    {
        await SeedAsync("a", "with-io", Thu);
        await SeedAsync("b", "bare", Thu, "critical");
        await LedgerAsync("a", [Sealed(Mon), Open(Thu)], [Count(Mon, "with-io", 50)]);

        var snapshot = await RecapAsync();

        Assert.Equal(["with-io", "bare"], snapshot.Priorities.Select(priority => priority.Signature));
        Assert.True(snapshot.Priorities[0].VolumeKnown);
        Assert.False(snapshot.Priorities[1].VolumeKnown);
        // The Tempo source holds no finding, so it is not listed.
        Assert.Equal(["Lab"], snapshot.SourcesWithoutVolume);
    }

    // ------------------------------------------------------------ periods and coverage

    [Fact]
    public async Task A_week_in_progress_compares_with_the_same_days_of_the_previous_week()
    {
        await SeedAsync("a", S, Thu);
        // Today against last Thursday; last Friday's burst lies past the same days and stays out.
        await LedgerAsync(
            "a",
            [.. Busy(Mon, 3), Traffic(Open(Thu)), .. Busy(LastMon, 7)],
            [
                Count(Mon, S, 40, 10), Count(Mon + 1, S, 30, 10), Count(Mon + 2, S, 30, 10), Count(Thu, S, 10, 10),
                Count(LastMon, S, 40, 10), Count(LastMon + 1, S, 30, 10), Count(LastMon + 2, S, 30, 10),
                Count(LastMon + 3, S, 100, 10), Count(LastMon + 4, S, 50, 500)
            ]);

        var snapshot = await RecapAsync();

        var priority = Assert.Single(snapshot.Priorities);
        Assert.Equal("flat", priority.Trend);
        Assert.Equal(1.0, priority.RateRatio!.Value, 1e-12);
        Assert.Equal(0.0, priority.Change!.Value, 1e-12);
        Assert.Equal(3, snapshot.Previous.TruncatedToDays);
        Assert.Empty(snapshot.Period.Incomplete);
        Assert.True(snapshot.Period.InProgress);
        Assert.Equal(110, snapshot.Tiles.AvoidableIoOps);
        Assert.Equal(100, snapshot.Tiles.PreviousAvoidableIoOps);
        // Today's partial volume stays in the tile; the closed days are what the previous days compare with.
        Assert.Equal(100, snapshot.Tiles.ClosedAvoidableIoOps);
        Assert.Contains("\"closed_avoidable_io_ops\":100",
            JsonSerializer.Serialize(snapshot, HubJsonContext.Default.RecapSnapshot), StringComparison.Ordinal);
    }

    // A closed period compares as it stands, and the first day of one has no closed day: no second figure.
    [Fact]
    public async Task A_closed_period_and_the_first_day_of_one_carry_no_closed_io_figure()
    {
        await SeedAsync("a", S, LastMon + 1);
        await LedgerAsync("a", [.. Days(LastMon - 7, 14)], [Count(LastMon + 1, S, 50)]);

        var closed = await _service.ComputeAsync(Request() with { At = new DateOnly(2026, 10, 20) }, Token);

        Assert.Equal(50, closed.Tiles.AvoidableIoOps);
        Assert.Null(closed.Tiles.ClosedAvoidableIoOps);
        Assert.DoesNotContain("closed_avoidable_io_ops",
            JsonSerializer.Serialize(closed, HubJsonContext.Default.RecapSnapshot), StringComparison.Ordinal);

        await StartAtAsync(Clock("2026-10-26T10:00:00Z"));
        await SeedAsync("a", S, Mon);
        await LedgerAsync("a", [Open(Mon), .. Days(LastMon, 7)], [Count(Mon, S, 40)]);

        var firstDay = await _service.ComputeAsync(Request() with { At = new DateOnly(2026, 10, 26) }, Token);

        Assert.Equal(40, firstDay.Tiles.AvoidableIoOps);
        Assert.Null(firstDay.Tiles.ClosedAvoidableIoOps);
    }

    [Fact]
    public async Task A_partial_today_does_not_read_as_a_drop()
    {
        await StartAtAsync(Clock("2026-10-26T10:00:00Z"));
        await SeedAsync("a", S, Mon);
        await LedgerAsync("a", [Open(Mon), .. Days(LastMon, 7)],
            [Count(Mon, S, 40), Count(LastMon, S, 100)]);

        var snapshot = await RecapAsync();

        Assert.Equal("unknown", Assert.Single(snapshot.Priorities).Trend);
        Assert.Empty(snapshot.Movements.Down);
        Assert.Empty(snapshot.Movements.Up);
        Assert.Equal(0, snapshot.Previous.TruncatedToDays);
        Assert.Empty(snapshot.Period.Incomplete);
    }

    [Fact]
    public async Task A_gap_day_marks_the_period_incomplete_and_the_comparison_inexact()
    {
        await SeedAsync("a", S, Thu);
        await LedgerAsync("a", [Sealed(Mon), Sealed(Mon + 1, gap: true), Sealed(Mon + 2), Open(Thu)],
            [Count(Mon, S, 10)]);

        var snapshot = await RecapAsync();

        Assert.Contains("restart", snapshot.Period.Incomplete);
        Assert.False(snapshot.ComparisonExact);
    }

    [Fact]
    public async Task Sampling_is_a_note_not_an_incompleteness()
    {
        await SeedAsync("a", S, Thu);
        await LedgerAsync("a", [Sealed(Mon), Sealed(Mon + 1, 0.5), Sealed(Mon + 2), Open(Thu), .. Days(LastMon, 7)],
            [Count(Mon, S, 10)]);

        var snapshot = await RecapAsync();

        Assert.Contains("sampling", snapshot.Period.Notes);
        Assert.Empty(snapshot.Period.Incomplete);
        Assert.Equal(0.5, snapshot.Period.SamplingRate);
        Assert.True(snapshot.ComparisonExact);
    }

    [Fact]
    public async Task The_days_before_the_ledger_are_uncovered()
    {
        await SeedAsync("a", S, Thu);
        await LedgerAsync("a", [Sealed(Mon + 2), Open(Thu)], [Count(Mon + 2, S, 10)]);

        var snapshot = await RecapAsync();

        Assert.Contains("uncovered_days", snapshot.Period.Incomplete);
    }

    // Last week, read on its own: b's daemon started this Monday, after it ended. It recorded nothing
    // there, so it is out of both weeks of the comparison, named rather than read as uncovered.
    [Fact]
    public async Task A_source_that_started_after_the_period_is_left_out_and_named()
    {
        await _database.MergeDetectionPageAsync("a", new DetectionLedgerPage(
                Ledger, (LastMon - 20L) * DayMs, Thu, LastMon - 7, null, [], [.. Days(LastMon - 7, 14)], null),
            true, NowMs, Token);
        await _database.MergeDetectionPageAsync("b", new DetectionLedgerPage(
                "00000000-0000-4000-8000-000000000002", Mon * DayMs, Thu, Mon, null, [], [Sealed(Mon)], null),
            true, NowMs, Token);

        var snapshot = await _service.ComputeAsync(new RecapRequest(
            RecapPeriodKind.Week, new DateOnly(2026, 10, 22), null, null, null, null, Sources,
            new RecapFilters(null, null, null, null)), Token);

        Assert.Empty(snapshot.Period.Incomplete);
        Assert.Empty(snapshot.Previous.Incomplete);
        Assert.Equal(["Lab"], snapshot.LateSources);
    }

    // b started during the week shown: the week before, which it never saw, stays uncovered.
    [Fact]
    public async Task A_source_that_started_during_the_period_still_leaves_the_week_before_uncovered()
    {
        await _database.MergeDetectionPageAsync("a", new DetectionLedgerPage(
                Ledger, (LastMon - 20L) * DayMs, Thu, LastMon - 7, null, [], [.. Days(LastMon - 7, 14)], null),
            true, NowMs, Token);
        await _database.MergeDetectionPageAsync("b", new DetectionLedgerPage(
            "00000000-0000-4000-8000-000000000002", LastMon * DayMs, Thu, LastMon, null, [],
            [.. Days(LastMon, 7)], null), true, NowMs, Token);

        var snapshot = await _service.ComputeAsync(new RecapRequest(
            RecapPeriodKind.Week, new DateOnly(2026, 10, 22), null, null, null, null, Sources,
            new RecapFilters(null, null, null, null)), Token);

        Assert.Empty(snapshot.Period.Incomplete);
        Assert.Contains("uncovered_days", snapshot.Previous.Incomplete);
        Assert.Empty(snapshot.LateSources!);
    }

    [Fact]
    public async Task A_retired_ledger_is_not_judged()
    {
        await _database.MergeDetectionPageAsync(
            "b", Page([Sealed(Mon - 20)], []), true, (Mon - 19) * DayMs, Token);
        await LedgerAsync("a", [Sealed(Mon)], []);

        var live = await _database.ReadRecapCoverageAsync(["a", "b"], Mon, Mon + 6, Token);
        var wide = await _database.ReadRecapCoverageAsync(["a", "b"], Mon - 20, Mon + 6, Token);

        Assert.Equal(["a"], live.Select(source => source.SourceId));
        Assert.Equal(["a", "b"], wide.Select(source => source.SourceId));
    }

    [Fact]
    public async Task A_finding_observed_last_week_and_not_this_week_is_gone()
    {
        await SeedAsync("a", S, LastMon);
        await SeedAsync("a", T, Thu);

        var snapshot = await RecapAsync();

        var gone = Assert.Single(snapshot.Movements.Gone);
        Assert.Equal(S, gone.Signature);
        Assert.Equal("gone", gone.Trend);
        Assert.Null(gone.Change);
        Assert.Equal([T], snapshot.Priorities.Select(priority => priority.Signature));
        Assert.False(snapshot.NothingMoved);
    }

    [Fact]
    public async Task The_snapshot_carries_the_labels()
    {
        await SeedAsync("a", S, LastMon, endpoint: "GET /vanished");
        await SeedAsync("a", T, Thu, endpoint: "GET /named");
        await SeedAsync("a", U, Thu, endpoint: "GET /bare");
        await _database.SetEndpointLabelAsync("order-svc", "GET /named", "Showing a cart", "alice", Token);
        await _database.SetEndpointLabelAsync("order-svc", "GET /vanished", "Paying an invoice", "alice", Token);
        // A label on another service's endpoint of the same text names nothing here.
        await _database.SetEndpointLabelAsync("other-svc", "GET /bare", "Elsewhere", "alice", Token);

        var snapshot = await RecapAsync();

        Assert.Equal("Showing a cart", snapshot.Priorities.Single(priority => priority.Signature == T).Label);
        Assert.Null(snapshot.Priorities.Single(priority => priority.Signature == U).Label);
        Assert.Equal("Paying an invoice", Assert.Single(snapshot.Movements.Gone).Label);
    }

    [Fact]
    public async Task The_snapshot_carries_the_service_labels()
    {
        await SeedAsync("a", S, LastMon, service: "billing-svc");
        // On a closed day with nothing the week before, so it is new.
        await SeedAsync("a", T, Mon);
        await LedgerAsync("a", [.. Days(Mon, 3), Open(Thu)], [Count(Mon, T, 5)]);
        await SeedAsync("a", U, Thu, service: "bare-svc");
        await _database.SetServiceLabelAsync("order-svc", "Ordering", "alice", Token);
        await _database.SetServiceLabelAsync("billing-svc", "Paying", "alice", Token);

        var snapshot = await RecapAsync();

        Assert.Equal("Ordering", snapshot.Priorities.Single(priority => priority.Signature == T).ServiceLabel);
        Assert.Null(snapshot.Priorities.Single(priority => priority.Signature == U).ServiceLabel);
        Assert.Equal("Ordering", Assert.Single(snapshot.Movements.New, move => move.Signature == T).ServiceLabel);
        var gone = Assert.Single(snapshot.Movements.Gone);
        Assert.Equal("billing-svc", gone.Service);
        Assert.Equal("Paying", gone.ServiceLabel);
    }

    [Fact]
    public async Task A_moving_priority_carries_its_label_into_the_movement()
    {
        await SeedAsync("a", S, Thu, endpoint: "GET /named");
        await LedgerAsync(
            "a",
            [.. Busy(Mon, 3), Traffic(Open(Thu)), .. Busy(LastMon, 7)],
            [
                .. Enumerable.Range(0, 4).SelectMany(offset => new[]
                {
                    Count(Mon + offset, S, 1, 60), Count(LastMon + offset, S, 1, 10)
                })
            ]);
        await _database.SetEndpointLabelAsync("order-svc", "GET /named", "Showing a cart", "alice", Token);
        await _database.SetServiceLabelAsync("order-svc", "Ordering", "alice", Token);

        var snapshot = await RecapAsync();

        Assert.Equal("Showing a cart", Assert.Single(snapshot.Priorities).Label);
        Assert.Equal("Showing a cart", Assert.Single(snapshot.Movements.Up).Label);
        Assert.Equal("Ordering", Assert.Single(snapshot.Movements.Up).ServiceLabel);
    }

    [Fact]
    public async Task The_service_filter_carries_its_name()
    {
        await SeedAsync("a", T, Thu);
        await _database.SetServiceLabelAsync("order-svc", "Ordering", "alice", Token);
        await _database.SetServiceLabelAsync("quiet-svc", "Quiet", "alice", Token);

        var named = await _service.ComputeAsync(Request(service: "order-svc"), Token);
        // A typed filter names no service the caller reads no finding of: names are Hub-wide, so
        // resolving one here would tell a caller the business name of a service outside its scope.
        var quiet = await _service.ComputeAsync(Request(service: "quiet-svc"), Token);
        var bare = await _service.ComputeAsync(Request(service: "bare-svc"), Token);

        Assert.Equal("Ordering", named.Filters.ServiceLabel);
        Assert.Equal("order-svc", named.Filters.Service);
        Assert.Null(quiet.Filters.ServiceLabel);
        Assert.Null(bare.Filters.ServiceLabel);
        Assert.Null((await RecapAsync()).Filters.ServiceLabel);
    }

    [Fact]
    public async Task Several_services_widen_the_recap_and_are_echoed_as_a_list()
    {
        await SeedAsync("a", "one", Thu, service: "svc-1");
        await SeedAsync("a", "two", Thu, service: "svc-2");
        await SeedAsync("a", "three", Thu, service: "svc-3");
        await _database.SetServiceLabelAsync("svc-1", "First", "alice", Token);

        var snapshot = await _service.ComputeAsync(Request(services: ["svc-1", "svc-2"]), Token);

        Assert.Equal(["one", "two"], snapshot.Priorities.Select(priority => priority.Signature).Order());
        Assert.Null(snapshot.Filters.Service);
        Assert.Equal(["svc-1", "svc-2"], snapshot.Filters.Services);
        // A name belongs to one service: a list of two carries none.
        Assert.Null(snapshot.Filters.ServiceLabel);
        var single = await _service.ComputeAsync(Request(services: ["svc-1"]), Token);
        Assert.Equal("svc-1", single.Filters.Service);
        Assert.Null(single.Filters.Services);
        Assert.Equal("First", single.Filters.ServiceLabel);
    }

    [Fact]
    public async Task A_service_list_and_a_namespace_list_combine_with_and()
    {
        await SeedAsync("a", "one-x", Thu, service: "svc-1", grouping: "ns-x");
        await SeedAsync("a", "one-y", Thu, service: "svc-1", grouping: "ns-y");
        await SeedAsync("a", "two-x", Thu, service: "svc-2", grouping: "ns-x");
        await SeedAsync("a", "three-x", Thu, service: "svc-3", grouping: "ns-x");

        var snapshot = await _service.ComputeAsync(
            Request(services: ["svc-1", "svc-2"], groupings: ["ns-x", "ns-z"]), Token);

        Assert.Equal(["one-x", "two-x"], snapshot.Priorities.Select(priority => priority.Signature).Order());
        Assert.Equal(["ns-x", "ns-z"], snapshot.Filters.Groupings);
        Assert.Null(snapshot.Filters.Grouping);
    }

    // The lists ride the same access-scoped read as the single values: a list never reaches past the scope.
    [Fact]
    public async Task A_narrowed_scope_holds_when_the_recap_asks_for_several_services()
    {
        await SeedAsync("a", "one", Thu, service: "svc-1");
        await SeedAsync("a", "two", Thu, service: "svc-2");
        var onlyOne = AccessScope.Of([AccessPattern.Compile(new PatternOptions { Service = "svc-1" })]);

        var snapshot = await _service.ComputeAsync(Request(services: ["svc-1", "svc-2"], access: onlyOne), Token);

        Assert.Equal("one", Assert.Single(snapshot.Priorities).Signature);
    }

    // ------------------------------------------------------------ filter options

    [Fact]
    public async Task The_filter_names_keep_to_the_period_and_the_environment()
    {
        await SeedAsync("a", "now", Thu, service: "svc-now", grouping: "ns-now");
        await SeedAsync("a", "old", LastMon, service: "svc-old", grouping: "ns-old");
        await SeedAsync("b", "lab", Thu, service: "svc-lab", grouping: "ns-lab");

        var options = await _service.FilterOptionsAsync(Request("prod"), Token);

        Assert.Equal(["svc-now"], options.Services);
        Assert.Equal(["ns-now"], options.Groupings);
    }

    // The period is judged copy by copy: a sibling seen this week does not bring back last week's names.
    [Fact]
    public async Task A_copy_out_of_the_period_offers_no_name_through_a_sibling_in_it()
    {
        await SeedAsync("a", "f", LastMon, service: "svc-old", grouping: "ns-old");
        await SeedAsync("b", "f", Thu, service: "svc-now", grouping: "ns-now");

        var options = await _service.FilterOptionsAsync(Request(), Token);

        Assert.Equal(["svc-now"], options.Services);
        Assert.Equal(["ns-now"], options.Groupings);
    }

    // The signature is grouping-blind: a service moved between namespaces stays one copy, in both.
    [Fact]
    public async Task A_namespace_last_seen_before_the_period_is_not_offered_by_a_copy_still_in_it()
    {
        await SeedAsync("a", "f", LastMon, grouping: "ns-old");
        await SeedAsync("a", "f", Mon, grouping: "ns-first-day");
        await SeedAsync("a", "f", Thu, grouping: "ns-now");

        var options = await _service.FilterOptionsAsync(Request(), Token);

        Assert.Equal(["ns-first-day", "ns-now"], options.Groupings);
    }

    [Fact]
    public async Task The_filter_names_are_sorted_and_each_appears_once()
    {
        await SeedAsync("a", "one", Thu, service: "svc-b", grouping: "ns-b");
        await SeedAsync("a", "two", Thu, service: "svc-a", grouping: "ns-c");
        await SeedAsync("b", "three", Thu, service: "svc-a", grouping: "ns-a");
        await SeedAsync("b", "four", Thu, service: "svc-c", grouping: "ns-b");

        var options = await _service.FilterOptionsAsync(Request(), Token);

        Assert.Equal(["svc-a", "svc-b", "svc-c"], options.Services);
        Assert.Equal(["ns-a", "ns-b", "ns-c"], options.Groupings);
    }

    // The recap answers 400 on each of these and the screen's route drops them: a box that filters on
    // nothing is no offer. Only a push can store one, the engine sends neither.
    [Fact]
    public async Task A_name_the_recap_would_refuse_is_not_offered()
    {
        var tooLong = new string('l', RecapFilterValues.MaxChars + 1);
        await SeedAsync("a", "long", Thu, service: tooLong, grouping: tooLong);
        await SeedAsync("a", "control", Thu, service: "svc\u0001", grouping: "ns\\u0001");
        await SeedAsync("a", "blank", Thu, service: "   ", grouping: "   ");
        await SeedAsync("a", "fine", Thu, service: "svc-ok", grouping: "ns-ok");

        var options = await _service.FilterOptionsAsync(Request(), Token);

        Assert.Equal(["svc-ok"], options.Services);
        Assert.Equal(["ns-ok"], options.Groupings);
    }

    // The recap still counts an acked finding, and can be filtered down to it.
    [Fact]
    public async Task An_acked_finding_keeps_its_names_on_offer()
    {
        await SeedAsync("a", "acked", Thu, service: "svc-1", grouping: "ns-x");
        await _database.ReplaceSourceAcksAsync(
            "a", [new ParsedAck("acked", "daemon", "robin", "known", "2026-09-20T10:00:00Z", null, null)],
            AckReadStates.Ok, NowMs, Token);

        var options = await _service.FilterOptionsAsync(Request(), Token);

        Assert.Equal(["svc-1"], options.Services);
        Assert.Equal(["ns-x"], options.Groupings);
    }

    [Fact]
    public async Task A_choice_already_made_does_not_narrow_the_filter_options()
    {
        await SeedAsync("a", "one", Thu, service: "svc-1", grouping: "ns-x");
        await SeedAsync("a", "two", Thu, service: "svc-2", grouping: "ns-y");

        var options = await _service.FilterOptionsAsync(Request(services: ["svc-1"], groupings: ["ns-x"]), Token);

        Assert.Equal(["svc-1", "svc-2"], options.Services);
        Assert.Equal(["ns-x", "ns-y"], options.Groupings);
    }

    [Fact]
    public async Task Up_and_down_follow_the_rate_ratio_interval()
    {
        await SeedAsync("a", S, Thu);
        await SeedAsync("a", T, Thu);
        await LedgerAsync(
            "a",
            [.. Busy(Mon, 3), Traffic(Open(Thu)), .. Busy(LastMon, 7)],
            [
                .. Enumerable.Range(0, 4).SelectMany(offset => new[]
                {
                    Count(Mon + offset, S, 1, 60), Count(LastMon + offset, S, 1, 10),
                    Count(Mon + offset, T, 1, 10), Count(LastMon + offset, T, 1, 60)
                })
            ]);

        var snapshot = await RecapAsync();

        var up = snapshot.Priorities.Single(priority => priority.Signature == S);
        var down = snapshot.Priorities.Single(priority => priority.Signature == T);
        Assert.Equal("up", up.Trend);
        Assert.True(up.CiLow > 1);
        Assert.Equal("down", down.Trend);
        Assert.True(down.CiHigh < 1);
        Assert.Equal(S, Assert.Single(snapshot.Movements.Up).Signature);
        Assert.Equal(T, Assert.Single(snapshot.Movements.Down).Signature);
        Assert.Equal(6.0, snapshot.Movements.Up[0].RateRatio!.Value, 1e-12);
        Assert.Equal("service", snapshot.Movements.Down[0].Exposure);
    }

    [Fact]
    public async Task Nothing_moved_when_the_change_is_within_the_interval()
    {
        await SeedAsync("a", S, Thu);
        await LedgerAsync(
            "a",
            [.. Busy(Mon, 3), Traffic(Open(Thu)), .. Busy(LastMon, 7)],
            [
                Count(Mon, S, 1, 26), Count(Mon + 1, S, 1, 27), Count(Mon + 2, S, 1, 26), Count(Thu, S, 1, 26),
                .. Enumerable.Range(0, 4).Select(offset => Count(LastMon + offset, S, 1, 25))
            ]);

        var snapshot = await RecapAsync();

        var priority = Assert.Single(snapshot.Priorities);
        Assert.Equal("flat", priority.Trend);
        Assert.Equal(0.05, priority.Change!.Value, 1e-12);
        Assert.True(priority.CiLow < 1 && priority.CiHigh > 1);
        Assert.True(snapshot.NothingMoved);
    }

    [Fact]
    public async Task Trends_count_today_when_the_traffic_is_known()
    {
        await SeedAsync("a", S, Thu);
        await LedgerAsync(
            "a",
            [.. Busy(Mon, 3), Traffic(Open(Thu), 500), .. Busy(LastMon, 7)],
            [
                Count(Mon, S, 1, 10), Count(Mon + 1, S, 1, 10), Count(Mon + 2, S, 1, 10), Count(Thu, S, 1, 15),
                .. Enumerable.Range(0, 4).Select(offset => Count(LastMon + offset, S, 1, 10))
            ]);

        var priority = Assert.Single((await RecapAsync()).Priorities);

        // 45 detections over 3500 traces against 40 over 4000; the closed days alone are even at 1.
        Assert.Equal(9.0 / 7, priority.RateRatio!.Value, 1e-12);
        Assert.Equal("service", priority.Exposure);
        Assert.True(priority.Normalized);
        Assert.NotNull(priority.PValue);
    }

    [Fact]
    public async Task A_closed_month_compares_with_the_whole_previous_month_of_another_length()
    {
        // 5 March 2026: February (28 days) is over, and January (31 days) came before it.
        await StartAtAsync(Clock("2026-03-05T10:00:00Z"));
        const int jan1 = 20454;
        const int feb1 = jan1 + 31;
        await SeedAsync("a", S, feb1 - 1);
        await SeedAsync("a", S, feb1);
        var page = new DetectionLedgerPage(Ledger, (jan1 - 10L) * DayMs, feb1 + 27, jan1, null,
            [Count(feb1 - 1, S, 1, 10), Count(feb1, S, 1, 10)], [.. Days(jan1, 59)], null);
        await _database.MergeDetectionPageAsync("a", page, true, NowMs, Token);

        var priority = Assert.Single((await _service.ComputeAsync(
            Request() with { Kind = RecapPeriodKind.Month, At = new DateOnly(2026, 2, 10) }, Token)).Priorities);

        // No traffic: 10 detections over February's 28 covered days against 10 over all 31 of January's, so
        // January's last day counts. Cut to February's length, January would hold none.
        Assert.Equal("days", priority.Exposure);
        Assert.Equal(31.0 / 28, priority.RateRatio!.Value, 1e-12);
    }

    [Fact]
    public async Task A_finding_seen_only_today_and_absent_before_reads_new()
    {
        await SeedAsync("a", S, Thu);
        await LedgerAsync("a", [.. Busy(Mon, 3), Traffic(Open(Thu)), .. Busy(LastMon, 7)], [Count(Thu, S, 1, 5)]);

        var snapshot = await RecapAsync();

        // No trend here carries an exposure, and the snapshot still says which rule read them.
        Assert.Equal(RecapSnapshot.RateTrendRule, snapshot.TrendRule);
        Assert.Equal("new", Assert.Single(snapshot.Priorities).Trend);
        Assert.Equal(S, Assert.Single(snapshot.Movements.New).Signature);
    }

    [Fact]
    public async Task An_unbounded_interval_is_omitted_from_the_json()
    {
        // Seen last week, so not new, but never detected on the days the trend compares.
        await SeedAsync("a", S, LastMon);
        await SeedAsync("a", S, Thu);
        await LedgerAsync(
            "a",
            [.. Busy(Mon, 3), Traffic(Open(Thu)), .. Busy(LastMon, 7)],
            [.. Enumerable.Range(0, 4).Select(offset => Count(Mon + offset, S, 1, 10))]);

        var snapshot = await RecapAsync();
        var json = JsonSerializer.Serialize(snapshot, HubJsonContext.Default.RecapSnapshot);

        var priority = Assert.Single(snapshot.Priorities);
        Assert.Equal("up", priority.Trend);
        Assert.Null(priority.CiHigh);
        Assert.DoesNotContain("Infinity", json, StringComparison.Ordinal);
        Assert.DoesNotContain("NaN", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\"ci_high\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\"rate_ratio\"", json, StringComparison.Ordinal);
        Assert.Contains("\"ci_low\"", json, StringComparison.Ordinal);
        Assert.Contains("\"exposure\":\"service\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_burst_wide_enough_to_overflow_the_interval_still_writes_the_json()
    {
        // One detection last week, then three quiet days and a burst today: phi near 5e4.
        await SeedAsync("a", S, LastMon);
        await SeedAsync("a", S, Thu);
        await LedgerAsync(
            "a",
            [.. Busy(Mon, 3), Traffic(Open(Thu)), .. Busy(LastMon, 7)],
            [Count(LastMon, S, 1, 1), Count(Thu, S, 1, 100_000)]);

        var snapshot = await RecapAsync();
        var json = JsonSerializer.Serialize(snapshot, HubJsonContext.Default.RecapSnapshot);

        var priority = Assert.Single(snapshot.Priorities);
        Assert.Equal(100_000, priority.RateRatio!.Value, 1e-9);
        Assert.Null(priority.CiHigh);
        Assert.DoesNotContain("Infinity", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\"ci_high\"", json, StringComparison.Ordinal);
        Assert.Contains("\"ci_low\"", json, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------ carbon

    [Fact]
    public async Task Co2_is_a_partial_minimum_when_a_source_lacks_a_coefficient()
    {
        await SeedAsync("a", S, Thu);
        await SeedAsync("b", S, Thu);
        await LedgerAsync("a", [Sealed(Mon, gco2: 3.0, avoidable: 120), Open(Thu)], [Count(Mon, S, 40)]);
        await LedgerAsync("b", [Sealed(Mon), Open(Thu)], [Count(Mon, S, 50)]);

        var snapshot = await RecapAsync();

        Assert.Equal(1, snapshot.Tiles.Co2Grams);
        Assert.Equal(1, snapshot.Tiles.Co2SourcesWithoutCoefficient);
        Assert.Equal(1, snapshot.Tiles.Co2DaysWithoutCoefficient);
        Assert.Null(snapshot.Tiles.Co2MissingReason);
        Assert.True(Assert.Single(snapshot.Priorities).Co2Partial);
    }

    [Fact]
    public async Task Co2_is_null_on_an_old_engine()
    {
        await SeedAsync("a", S, Thu);
        await LedgerAsync("a", [Sealed(Mon), Open(Thu)], [Count(Mon, S, 40)]);

        var snapshot = await RecapAsync();

        Assert.Null(snapshot.Tiles.Co2Grams);
        Assert.Equal("no_coefficient", snapshot.Tiles.Co2MissingReason);
    }

    [Fact]
    public async Task Co2_tiles_carry_the_range_and_the_basis()
    {
        await SeedAsync("a", S, Thu);
        await LedgerAsync("a",
            [Sealed(Mon, gco2: 3.0, avoidable: 120, gco2Low: 0.6, gco2High: 30.0, models: ["io_proxy_v3"]), Open(Thu)],
            [Count(Mon, S, 40)]);

        var tiles = (await RecapAsync()).Tiles;

        Assert.Equal(1, tiles.Co2Grams);
        Assert.Equal(0.2, tiles.Co2LowGrams);
        Assert.Equal(10, tiles.Co2HighGrams);
        Assert.Equal("proxy", tiles.Co2Basis);
    }

    [Fact]
    public async Task The_co2_trend_is_flat_when_the_ranges_overlap()
    {
        await SeedAsync("a", S, Thu);
        await LedgerAsync(
            "a",
            [
                Sealed(Mon, gco2: 1.51, avoidable: 1, gco2Low: 0.5, gco2High: 5.0), Sealed(Mon + 1), Sealed(Mon + 2),
                Open(Thu),
                Sealed(LastMon, gco2: 1.49, avoidable: 1, gco2Low: 0.5, gco2High: 5.0), .. Days(LastMon + 1, 6)
            ],
            [Count(Mon, S, 100), Count(LastMon, S, 100)]);

        var tiles = (await RecapAsync()).Tiles;

        Assert.Equal(200, tiles.Co2Grams);
        Assert.Equal(100, tiles.PreviousCo2Grams);
        Assert.Equal(50, tiles.PreviousCo2LowGrams);
        Assert.Equal(500, tiles.PreviousCo2HighGrams);
        Assert.Equal("flat", tiles.Co2Trend);
        // The change stays that of the unrounded central grams.
        Assert.NotNull(tiles.Co2Change);
        Assert.Equal(0.0134, tiles.Co2Change!.Value, 4);
    }

    [Fact]
    public async Task The_co2_trend_is_up_when_the_closed_range_clears_the_previous_one()
    {
        await SeedAsync("a", S, Thu);
        await LedgerAsync(
            "a",
            [
                Sealed(Mon, gco2: 3.0, avoidable: 1, gco2Low: 2.2, gco2High: 4.0), Sealed(Mon + 1), Sealed(Mon + 2),
                Open(Thu),
                Sealed(LastMon, gco2: 1.0, avoidable: 1, gco2Low: 0.8, gco2High: 1.2), .. Days(LastMon + 1, 6)
            ],
            [Count(Mon, S, 100), Count(LastMon, S, 100)]);

        var tiles = (await RecapAsync()).Tiles;

        Assert.Equal("up", tiles.Co2Trend);
        Assert.Equal(2.0, tiles.Co2Change!.Value, 9);
    }

    [Fact]
    public async Task The_co2_trend_is_down_when_the_closed_range_lies_under_the_previous_one()
    {
        await SeedAsync("a", S, Thu);
        await LedgerAsync(
            "a",
            [
                Sealed(Mon, gco2: 1.0, avoidable: 1, gco2Low: 0.8, gco2High: 1.2), Sealed(Mon + 1), Sealed(Mon + 2),
                Open(Thu),
                Sealed(LastMon, gco2: 3.0, avoidable: 1, gco2Low: 2.2, gco2High: 4.0), .. Days(LastMon + 1, 6)
            ],
            [Count(Mon, S, 100), Count(LastMon, S, 100)]);

        var tiles = (await RecapAsync()).Tiles;

        Assert.Equal("down", tiles.Co2Trend);
        Assert.Equal(-2.0 / 3, tiles.Co2Change!.Value, 9);
    }

    [Fact]
    public async Task No_co2_trend_without_a_range_on_either_side()
    {
        await SeedAsync("a", S, Thu);
        await LedgerAsync(
            "a",
            [
                Sealed(Mon, gco2: 3.0, avoidable: 1), Sealed(Mon + 1), Sealed(Mon + 2), Open(Thu),
                Sealed(LastMon, gco2: 1.0, avoidable: 1, gco2Low: 0.8, gco2High: 1.2), .. Days(LastMon + 1, 6)
            ],
            [Count(Mon, S, 100), Count(LastMon, S, 100)]);

        var tiles = (await RecapAsync()).Tiles;

        Assert.NotNull(tiles.Co2Grams);
        Assert.Null(tiles.Co2Trend);
        Assert.Null(tiles.Co2Change);
    }

    [Fact]
    public async Task The_open_day_stays_out_of_the_co2_trend()
    {
        await SeedAsync("a", S, Thu);
        await LedgerAsync(
            "a",
            [
                Sealed(Mon, gco2: 1.0, avoidable: 1, gco2Low: 0.8, gco2High: 1.2), Sealed(Mon + 1), Sealed(Mon + 2),
                new DetectionDayRow(Thu, false, false, 0, null, 0, 0, 1.0, 1.0, 1, 0.8, AvoidableGco2High: 1.2),
                Sealed(LastMon, gco2: 1.0, avoidable: 1, gco2Low: 0.8, gco2High: 1.2), .. Days(LastMon + 1, 6)
            ],
            [Count(Mon, S, 100), Count(Thu, S, 100), Count(LastMon, S, 100)]);

        var tiles = (await RecapAsync()).Tiles;

        Assert.Equal(200, tiles.Co2Grams);
        Assert.Equal(100, tiles.PreviousCo2Grams);
        Assert.Equal("flat", tiles.Co2Trend);
        Assert.Equal(0, tiles.Co2Change);
    }

    [Fact]
    public async Task No_co2_trend_when_a_period_is_partial()
    {
        await SeedAsync("a", S, Thu);
        await SeedAsync("b", S, Thu);
        await LedgerAsync(
            "a",
            [Sealed(Mon, gco2: 3.0, avoidable: 1), Open(Thu), Sealed(LastMon, gco2: 1.0, avoidable: 1), .. Days(LastMon + 1, 6)],
            [Count(Mon, S, 100), Count(LastMon, S, 100)]);
        await LedgerAsync("b", [Sealed(Mon), Open(Thu), .. Days(LastMon, 7)], [Count(Mon, S, 50)]);

        var tiles = (await RecapAsync()).Tiles;

        Assert.NotNull(tiles.Co2Grams);
        Assert.NotNull(tiles.PreviousCo2Grams);
        Assert.Null(tiles.Co2Trend);
        Assert.Null(tiles.Co2Change);
    }

    // ------------------------------------------------------------ actions

    [Fact]
    public async Task A_done_action_is_confirmed_by_a_clear_drop()
    {
        await SeedAsync("a", S, Mon);
        await LedgerAsync("a", [.. WeekBefore(), Sealed(Mon + 1), Sealed(Mon + 2), Open(Thu)], [.. ThreeADay(S)]);
        await ActionAsync(S, ActionStatuses.Done);

        var snapshot = await RecapAsync();

        Assert.Equal("confirmed", Assert.Single(snapshot.Priorities).Action!.Confirmation);
        Assert.True(snapshot.Priorities[0].Action!.RateTested);
        Assert.True(Assert.Single(RecapViews.Pilotage(snapshot).Priorities).Action!.RateTested);
        Assert.Equal(1, snapshot.Tiles.Actions.Confirmed);
    }

    [Fact]
    public async Task The_snapshot_carries_the_owner_display()
    {
        await SeedAsync("a", S, Mon);
        await ActionAsync(S, ActionStatuses.InProgress, owner: "alice@acme.com", ownerDisplay: "Alice Martin");

        var snapshot = await RecapAsync();

        var action = Assert.Single(snapshot.Priorities).Action!;
        Assert.Equal("alice@acme.com", action.Owner);
        Assert.Equal("Alice Martin", action.OwnerDisplay);
        var change = Assert.Single(action.Events!);
        Assert.Equal("Alice Martin", change.OwnerDisplay);
        // Names are not technical: the Management view keeps both owner fields.
        var shown = Assert.Single(RecapViews.Pilotage(snapshot).Priorities).Action!;
        Assert.Equal("alice@acme.com", shown.Owner);
        Assert.Equal("Alice Martin", shown.OwnerDisplay);
        Assert.Null(shown.Events);
    }

    [Fact]
    public async Task A_done_action_still_detected_is_listed_as_done_but_still_detected()
    {
        await SeedAsync("a", S, Mon);
        await LedgerAsync("a", [Sealed(Mon + 1), Sealed(Mon + 2), Open(Thu)], [Count(Mon + 1, S, 5)]);
        await ActionAsync(S, ActionStatuses.Done);

        var snapshot = await RecapAsync();

        Assert.Equal(S, Assert.Single(snapshot.Movements.DoneStillDetected).Signature);
        Assert.Empty(snapshot.Movements.CameBack);
        Assert.False(snapshot.NothingMoved);
    }

    [Fact]
    public async Task An_unreachable_source_never_confirms_an_action()
    {
        await SeedAsync("a", S, Mon);
        await LedgerAsync("a", [.. WeekBefore(), Sealed(Mon + 1), Sealed(Mon + 2), Open(Thu)], [.. ThreeADay(S)]);
        await ActionAsync(S, ActionStatuses.Done);
        await _database.MarkSourceFailureAsync("a", NowMs, "timeout", Token);

        var snapshot = await RecapAsync();

        Assert.Equal("awaiting", Assert.Single(snapshot.Priorities).Action!.Confirmation);
    }

    [Fact]
    public async Task An_action_is_judged_within_the_filter()
    {
        await SeedAsync("a", S, Mon);
        await SeedAsync("b", S, Mon);
        await LedgerAsync("a", [.. WeekBefore(), Sealed(Mon + 1), Sealed(Mon + 2), Open(Thu)], [.. ThreeADay(S)]);
        await LedgerAsync("b", [Sealed(Mon + 1), Sealed(Mon + 2), Open(Thu)], [Count(Mon + 1, S, 5)]);
        await ActionAsync(S, ActionStatuses.Done);

        var shop = await RecapAsync("prod");
        var lab = await RecapAsync("lab");

        Assert.Equal("confirmed", Assert.Single(shop.Priorities).Action!.Confirmation);
        Assert.Equal("contradicted", Assert.Single(lab.Priorities).Action!.Confirmation);
    }

    [Fact]
    public async Task An_action_is_contradicted_by_a_member_still_detected()
    {
        await SeedAsync("a", S, Mon);
        await SeedAsync("a", R, Mon);
        await LedgerAsync("a", [Sealed(Mon + 1), Sealed(Mon + 2), Open(Thu)], [Count(Mon + 1, R, 5)]);
        await ActionAsync(S, ActionStatuses.Done);
        await _database.AttachActionMemberAsync(S, R, "twin", "alice", NowMs, Token);

        var snapshot = await RecapAsync();

        Assert.Equal("contradicted",
            snapshot.Priorities.Single(priority => priority.Signature == S).Action!.Confirmation);
    }

    [Fact]
    public async Task A_linked_action_detected_within_the_grace_is_awaiting()
    {
        await SeedAsync("a", S, Mon);
        await LedgerAsync("a", [Sealed(Mon + 1), Sealed(Mon + 2), Open(Thu)], [Count(Mon + 1, S, 5)]);
        await ActionAsync(S, ActionStatuses.Done);
        await _database.LinkExistingActionAsync(S, "PERF-1", "PERF", "alice", NowMs, Token);
        var options = Configured();
        options.Value.Jira = new JiraOptions { GraceDays = 2 };

        var snapshot = await new RecapService(_database, options, _clock).ComputeAsync(Request(), Token);

        Assert.Equal("awaiting", Assert.Single(snapshot.Priorities).Action!.Confirmation);
    }

    [Fact]
    public async Task An_action_shown_on_its_own_row_and_its_members_rows_counts_once()
    {
        await SeedAsync("a", S, Thu);
        await SeedAsync("a", R, Thu);
        await SeedAsync("a", T, Thu);
        await ActionAsync(S, ActionStatuses.Todo);
        await _database.AttachActionMemberAsync(S, R, "twin", "alice", NowMs, Token);
        await _database.AttachActionMemberAsync(S, T, "lineage", "alice", NowMs, Token);

        var actions = (await WithJira().ComputeAsync(Request(), Token)).Tiles.Actions;

        Assert.Equal(new RecapActionCounts(1, 0, 0, 0, 0, 0), actions);
    }

    [Fact]
    public async Task A_member_row_names_the_type_of_the_action_it_follows_and_why()
    {
        await SeedAsync("a", S, Thu);
        await SeedAsync("a", R, Thu);
        await SeedAsync("a", T, Thu);
        await ActionAsync(S, ActionStatuses.Todo);
        await _database.AttachActionMemberAsync(S, R, "twin", "alice", NowMs, Token);
        await _database.AttachActionMemberAsync(S, T, "lineage", "alice", NowMs, Token);

        var snapshot = await WithJira().ComputeAsync(Request(), Token);

        Assert.Equal(new RecapMemberOf("n_plus_one_sql", "twin"), ActionOf(snapshot, R).MemberOf);
        Assert.Equal(new RecapMemberOf("n_plus_one_sql", "lineage"), ActionOf(snapshot, T).MemberOf);
        Assert.Null(ActionOf(snapshot, S).MemberOf);
        Assert.Null(ActionOf(snapshot, S).Member);
    }

    [Fact]
    public async Task Without_Jira_a_member_row_names_no_action_it_follows()
    {
        await SeedAsync("a", S, Thu);
        await SeedAsync("a", R, Thu);
        await ActionAsync(S, ActionStatuses.Todo);
        await _database.AttachActionMemberAsync(S, R, "twin", "alice", NowMs, Token);

        var snapshot = await RecapAsync();

        Assert.True(ActionOf(snapshot, R).Member);
        Assert.Null(ActionOf(snapshot, R).MemberOf);
    }

    [Fact]
    public async Task An_action_is_judged_over_its_members_at_every_source()
    {
        await SeedAsync("a", S, Mon);
        await SeedAsync("b", R, Mon);
        await LedgerAsync("a", [.. WeekBefore(), Sealed(Mon + 1), Sealed(Mon + 2), Open(Thu)], [.. ThreeADay(S)]);
        await LedgerAsync("b", [Sealed(Mon + 1), Sealed(Mon + 2), Open(Thu)], [Count(Mon + 1, R, 5)]);
        const long doneAtMs = Mon * DayMs + 43_200_000;
        await ActionAsync(S, ActionStatuses.Done, doneAtMs);

        Assert.Equal("confirmed", await ActionVerdict.JudgeAsync(_database, S, doneAtMs, false, 2, Token));

        await _database.AttachActionMemberAsync(S, R, "twin", "alice", NowMs, Token);

        Assert.Equal("contradicted", await ActionVerdict.JudgeAsync(_database, S, doneAtMs, false, 2, Token));
        Assert.Equal("awaiting", await ActionVerdict.JudgeAsync(_database, S, doneAtMs, true, 2, Token));
    }

    // ------------------------------------------------------------ progress

    [Fact]
    public async Task A_period_in_progress_reports_every_stage_in_order()
    {
        var progress = new RecordedProgress();

        await _service.ComputeAsync(Request(), progress, Token);

        Assert.Equal(
        [
            "enter findings_period", "enter findings_open", "enter findings_closed", "enter findings_previous",
            "enter coverage", "enter carbon", "enter actions", "enter labels", "enter incidents", "enter assemble"
        ], progress.Seen);
    }

    [Fact]
    public async Task A_closed_period_skips_the_closed_days_read_it_does_not_make()
    {
        var progress = new RecordedProgress();

        await _service.ComputeAsync(Request() with { At = new DateOnly(2026, 10, 20) }, progress, Token);

        Assert.Equal(
        [
            "enter findings_period", "enter findings_open", "skip findings_closed", "enter findings_previous",
            "enter coverage", "enter carbon", "enter actions", "enter labels", "enter incidents", "enter assemble"
        ], progress.Seen);
    }

    [Fact]
    public async Task The_first_day_of_a_period_skips_both_windows_it_cannot_read()
    {
        await StartAtAsync(Clock("2026-10-26T10:00:00Z"));
        var progress = new RecordedProgress();

        await _service.ComputeAsync(Request() with { At = new DateOnly(2026, 10, 26) }, progress, Token);

        Assert.Equal(
        [
            "enter findings_period", "enter findings_open", "skip findings_closed", "skip findings_previous",
            "enter coverage", "enter carbon", "enter actions", "enter labels", "enter incidents", "enter assemble"
        ], progress.Seen);
    }

    // ------------------------------------------------------------ helpers

    // ------------------------------------------------------------ incidents

    [Fact]
    public async Task Recap_counts_period_incidents_once_per_id_and_by_kind()
    {
        await IncidentAsync("a", "i1", "oom_kill", Mon * DayMs + 1000);
        await IncidentAsync("b", "i1", "oom_kill", Mon * DayMs + 1000);
        await IncidentAsync("a", "i2", "error_spike", Thu * DayMs + 1000);
        await IncidentAsync("a", "i3", "oom_kill", (LastMon + 1) * DayMs);

        var incidents = (await RecapAsync()).Incidents;

        Assert.NotNull(incidents);
        Assert.Equal(2, incidents.Count);
        Assert.Equal(1, incidents.ByKind["oom_kill"]);
        Assert.Equal(1, incidents.ByKind["error_spike"]);
    }

    [Fact]
    public async Task Recap_counts_only_the_incidents_of_the_sources_in_scope()
    {
        await IncidentAsync("a", "i1", "oom_kill", Mon * DayMs + 1000, ("s1", LinkLevel.Strong));
        await IncidentAsync("b", "i2", "oom_kill", Mon * DayMs + 1000, ("s1", LinkLevel.Strong));

        var incidents = (await RecapAsync("prod")).Incidents;

        Assert.NotNull(incidents);
        Assert.Equal(1, incidents.Count);
        Assert.Equal(1, incidents.Suspects.Single().Strong);
    }

    [Fact]
    public async Task A_narrowed_caller_counts_only_the_incidents_its_access_reaches()
    {
        const long at = Mon * DayMs;
        await IncidentAsync("a", "i1", "oom_kill", at + 1000, ("s1", LinkLevel.Strong));
        await IncidentAsync("b", "i2", "oom_kill", at + 2000, ("s1", LinkLevel.Strong));
        await IncidentAsync("a", "i3", "oom_kill", at + 3000, "billing-svc", ("s1", LinkLevel.Strong));
        var onlyOrders = AccessScope.Of([
            AccessPattern.Compile(new PatternOptions { Source = "a", Service = "order-svc" })
        ]);

        var incidents = (await _service.ComputeAsync(Request(access: onlyOrders), Token)).Incidents;

        Assert.NotNull(incidents);
        Assert.Equal(1, incidents.Count);
        var suspect = Assert.Single(incidents.Suspects);
        Assert.Equal(1, suspect.Strong);
        Assert.Equal("i1", suspect.LatestIncidentId);
    }

    [Fact]
    public async Task Recap_previous_count_uses_the_truncated_previous_range()
    {
        // Three closed days in: the previous week counts its Monday to Wednesday only.
        await IncidentAsync("a", "p1", "oom_kill", (LastMon + 2) * DayMs + 5000);
        await IncidentAsync("a", "p2", "oom_kill", (LastMon + 3) * DayMs + 5000);

        var incidents = (await RecapAsync()).Incidents;

        Assert.NotNull(incidents);
        Assert.Equal(0, incidents.Count);
        Assert.Equal(1, incidents.PreviousCount);
    }

    [Fact]
    public async Task Recap_without_incidents_still_carries_an_empty_section()
    {
        var incidents = (await RecapAsync()).Incidents;

        Assert.NotNull(incidents);
        Assert.Equal(0, incidents.Count);
        Assert.Empty(incidents.ByKind);
        Assert.Empty(incidents.Suspects);
        Assert.Equal(0, incidents.MoreSuspects);
    }

    [Fact]
    public async Task Recap_ranks_suspects_by_strong_then_medium()
    {
        await SeedAsync("a", "s-a", Mon);
        const long at = Mon * DayMs;
        await IncidentAsync("a", "i1", "oom_kill", at + 1000, ("s-a", LinkLevel.Strong), ("s-b", LinkLevel.Strong),
            ("s-c", LinkLevel.Medium), ("s-weak", LinkLevel.Weak));
        await IncidentAsync("a", "i2", "error_spike", at + 2000, ("s-a", LinkLevel.Strong), ("s-b", LinkLevel.Medium),
            ("s-c", LinkLevel.Medium), ("s-weak", LinkLevel.Weak));
        await IncidentAsync("a", "i3", "oom_kill", at + 3000, ("s-b", LinkLevel.Medium), ("s-c", LinkLevel.Weak));
        // The same incident seen by a second source counts once.
        await IncidentAsync("b", "i2", "error_spike", at + 2000, ("s-a", LinkLevel.Strong));

        var incidents = (await RecapAsync()).Incidents!;
        var suspects = incidents.Suspects;

        Assert.Equal(3, incidents.Count);
        Assert.Equal(["s-a", "s-b", "s-c"], suspects.Select(suspect => suspect.Signature));
        Assert.Equal([1, 2, 3], suspects.Select(suspect => suspect.Rank));
        Assert.Equal(2, suspects[0].Strong);
        Assert.Equal(0, suspects[0].Medium);
        Assert.Equal(1, suspects[0].StrongByKind["oom_kill"]);
        Assert.Equal(1, suspects[0].StrongByKind["error_spike"]);
        Assert.Equal((1, 2), (suspects[1].Strong, suspects[1].Medium));
        Assert.Equal("i2", suspects[0].LatestIncidentId);
        // i3 is newer but links s-c only weakly, so the latest incident is the newest medium one; a
        // finding the store holds names its endpoint.
        Assert.Equal("i2", suspects[2].LatestIncidentId);
        Assert.Equal("GET /orders", suspects[0].Endpoint);
        Assert.Equal("unknown", suspects[1].FindingType);
    }

    private Task IncidentAsync(
        string source, string id, string kind, long atMs, params (string Signature, LinkLevel Level)[] links)
    {
        return IncidentAsync(source, id, kind, atMs, "order-svc", links);
    }

    private async Task IncidentAsync(
        string source, string id, string kind, long atMs, string service,
        params (string Signature, LinkLevel Level)[] links)
    {
        await _database.UpsertIncidentsAsync(
            source, [new ParsedIncident(id, service, kind, atMs, null, atMs - 1000, atMs, null, 0, "{}", "[]")],
            NowMs, Token);
        await _database.ReplaceLinksAsync(
            new IncidentKey(id, source),
            [.. links.Select(link => new StoredLink(link.Signature, link.Level, [], IncidentLinkRules.RulesVersion))],
            Token);
    }

    private RecapService WithJira()
    {
        var options = Configured();
        options.Value.Jira = new JiraOptions { GraceDays = 2 };
        return new RecapService(_database, options, _clock);
    }

    private static RecapAction ActionOf(RecapSnapshot snapshot, string signature)
    {
        return snapshot.Priorities.Single(priority => priority.Signature == signature).Action!;
    }

    private Task<RecapSnapshot> RecapAsync(string? environment = null)
    {
        return _service.ComputeAsync(Request(environment), Token);
    }

    private static RecapRequest Request(
        string? environment = null,
        string? service = null,
        IReadOnlyList<string>? services = null,
        IReadOnlyList<string>? groupings = null,
        AccessScope? access = null)
    {
        var ids = environment is null
            ? null
            : (IReadOnlyList<string>)[.. Sources.Where(source => source.Environment == environment).Select(s => s.Id)];
        var chosen = services ?? (service is null ? null : [service]);
        return new RecapRequest(
            RecapPeriodKind.Week, new DateOnly(2026, 10, 29), ids, chosen, groupings, access, Sources,
            RecapFilters.Of(environment, null, chosen, groupings));
    }

    private Task SeedAsync(
        string source,
        string signature,
        int day,
        string severity = "warning",
        string endpoint = "GET /orders",
        string service = "order-svc",
        string? grouping = null)
    {
        var configured = Sources.Single(item => item.Id == source);
        return _database.UpsertBatchAsync(
            new SourceSnapshot(source, configured.Name, configured.Environment, "0.37.1"),
            FindingJson.Batch(FindingJson.Envelope(signature, service: service, severity: severity,
                endpoint: endpoint,
                grouping: grouping is null
                    ? null
                    : $$"""[{"key":"k8s.namespace.name","value":"{{grouping}}"}]""")),
            day * DayMs + 3_600_000, Token);
    }

    // Done on Monday noon unless said otherwise: the actions here are written by the test, not the route.
    private async Task ActionAsync(
        string signature,
        string status,
        long? atMs = null,
        string? owner = null,
        string? ownerDisplay = null)
    {
        await _database.CreateActionAsync(signature, status, owner, ownerDisplay, "alice",
            atMs ?? Mon * DayMs + 43_200_000, null, Token);
    }

    private static DetectionDayRow Sealed(
        int day,
        double samplingRate = 1.0,
        bool gap = false,
        double? gco2 = null,
        long? avoidable = null,
        double? gco2Low = null,
        double? gco2High = null,
        string[]? models = null)
    {
        return new DetectionDayRow(day, true, gap, 0, null, 0, 0, samplingRate, gco2, avoidable, gco2Low,
            AvoidableGco2High: gco2High, EnergyModels: models);
    }

    private static IEnumerable<DetectionDayRow> Days(int from, int count)
    {
        return Enumerable.Range(from, count).Select(day => Sealed(day));
    }

    // The week before Monday, the done day, sealed: with 3 detections a day there, two clean sealed
    // days after it are a drop clear enough to confirm.
    private static IEnumerable<DetectionDayRow> WeekBefore()
    {
        return Days(Mon - ActionConfirmation.PreDays, ActionConfirmation.PreDays);
    }

    private static IEnumerable<DetectionCountRow> ThreeADay(string signature)
    {
        return Enumerable.Range(Mon - ActionConfirmation.PreDays, ActionConfirmation.PreDays)
            .Select(day => Count(day, signature, 5, 3));
    }

    private static DetectionDayRow Open(int day)
    {
        return new DetectionDayRow(day, false, false, 0, null, 0, 0, 1.0);
    }

    private static DetectionCountRow Count(int day, string signature, long io, long detections = 1)
    {
        return new DetectionCountRow(day, signature, detections, io);
    }

    // A day whose traces all went through order-svc, the service every seeded finding sits on by default.
    private static DetectionDayRow Traffic(DetectionDayRow day, long traces = 1000)
    {
        return day with
        {
            TracesAnalyzed = traces,
            TracesByService = new Dictionary<string, long> { ["order-svc"] = traces }
        };
    }

    private static IEnumerable<DetectionDayRow> Busy(int from, int count)
    {
        return Days(from, count).Select(day => Traffic(day));
    }

    private static DetectionLedgerPage Page(DetectionDayRow[] days, DetectionCountRow[] counts)
    {
        return new DetectionLedgerPage(
            Ledger, (Mon - 40L) * DayMs, Thu, Mon - 30, null, counts, days, null);
    }

    private Task<DetectionMergeResult> LedgerAsync(string source, DetectionDayRow[] days, DetectionCountRow[] counts)
    {
        return _database.MergeDetectionPageAsync(source, Page(days, counts), true, NowMs, Token);
    }

    private sealed class RecordedProgress : IRecapProgress
    {
        public List<string> Seen { get; } = [];

        public void Enter(RecapStage stage)
        {
            Seen.Add("enter " + RecapStages.Name(stage));
        }

        public void Skip(RecapStage stage)
        {
            Seen.Add("skip " + RecapStages.Name(stage));
        }
    }
}
