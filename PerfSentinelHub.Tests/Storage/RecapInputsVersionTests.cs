using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using PerfSentinelHub.Collection;
using PerfSentinelHub.Configuration;
using PerfSentinelHub.Storage;

namespace PerfSentinelHub.Tests.Storage;

/// <summary>What moves the version a kept recap is reused under, and what leaves it alone.</summary>
public sealed class RecapInputsVersionTests : IAsyncLifetime
{
    private readonly string _path =
        Path.Combine(Path.GetTempPath(), $"perf-sentinel-hub-inputs-{Guid.NewGuid():N}.db");

    private HubDatabase _database = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _database = new HubDatabase(
            Options.Create(new HubOptions { DatabasePath = _path }),
            new FakeTimeProvider(DateTimeOffset.FromUnixTimeMilliseconds(1_000_000)));
        await _database.InitializeAsync(Token);
    }

    public ValueTask DisposeAsync()
    {
        TestPool.ClearFor(_path);
        File.Delete(_path);
        File.Delete($"{_path}-shm");
        File.Delete($"{_path}-wal");
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task A_failed_ack_read_moves_it_once_and_its_recovery_again()
    {
        await _database.RecordAckReadAsync("a", 1_000, AckReadStates.Ok, null, Token);
        var ok = _database.RecapInputsVersion;

        await _database.RecordAckReadAsync("a", 2_000, AckReadStates.Error, "timeout", Token);
        var failed = _database.RecapInputsVersion;
        await _database.RecordAckReadAsync("a", 3_000, AckReadStates.Error, "timeout", Token);
        var stillFailed = _database.RecapInputsVersion;
        await _database.RecordAckReadAsync("a", 4_000, AckReadStates.Ok, null, Token);

        Assert.True(failed > ok);
        Assert.Equal(failed, stillFailed);
        Assert.True(_database.RecapInputsVersion > stillFailed);
    }

    [Fact]
    public async Task Every_Jira_write_the_recap_shows_moves_it_and_a_bare_read_does_not()
    {
        await _database.CreateActionAsync("sig", "todo", null, null, "alice", 1_000, null, Token);
        var steps = new List<long> { _database.RecapInputsVersion };

        await _database.LinkExistingActionAsync("sig", "OPS-1", "OPS", "alice", 2_000, Token);
        steps.Add(_database.RecapInputsVersion);
        await _database.CompleteJiraLinkAsync("sig", "OPS-2", "OPS", "alice", 3_000, Token);
        steps.Add(_database.RecapInputsVersion);
        await _database.RelinkJiraActionAsync("sig", "OPS-3", "OPS", "alice", 3_500, Token);
        steps.Add(_database.RecapInputsVersion);
        await _database.AttachActionMemberAsync("sig", "twin", "twin", "alice", 4_000, Token);
        steps.Add(_database.RecapInputsVersion);
        await _database.ApplyJiraReadAsync("sig", "OPS-3", "OPS-3", "new", "Bob", "todo", null, 5_000, Token);
        steps.Add(_database.RecapInputsVersion);
        await _database.MarkJiraLinkBrokenAsync("sig", "OPS-3", 6_000, Token);
        steps.Add(_database.RecapInputsVersion);
        var beforeBareRead = _database.RecapInputsVersion;
        await _database.ApplyJiraReadAsync("sig", "OPS-3", "OPS-3", "new", "Bob", "todo", null, 7_000, Token);

        Assert.All(steps.Zip(steps.Skip(1)), pair => Assert.True(pair.Second > pair.First));
        Assert.Equal(beforeBareRead, _database.RecapInputsVersion);
    }

    [Fact]
    public async Task An_action_and_a_label_move_it()
    {
        var start = _database.RecapInputsVersion;

        await _database.CreateActionAsync("sig", "todo", null, null, "alice", 1_000, null, Token);
        var afterCreate = _database.RecapInputsVersion;
        await _database.UpdateActionAsync("sig", "in_progress", null, false, null, "alice", 2_000, null, Token);
        var afterUpdate = _database.RecapInputsVersion;
        await _database.SetEndpointLabelAsync("svc", "GET /a", "Orders", "alice", Token);
        var afterLabel = _database.RecapInputsVersion;

        Assert.True(afterCreate > start);
        Assert.True(afterUpdate > afterCreate);
        Assert.True(afterLabel > afterUpdate);
    }

    [Fact]
    public async Task A_source_listing_new_acks_moves_it_and_the_same_listing_does_not()
    {
        var acks = new[] { new ParsedAck("sig", "daemon", "alice", null, "2026-11-04T10:00:00Z", null, null) };
        await _database.ReplaceSourceAcksAsync("a", acks, AckReadStates.Ok, 1_000, Token);
        var listed = _database.RecapInputsVersion;

        await _database.ReplaceSourceAcksAsync("a", acks, AckReadStates.Ok, 2_000, Token);
        Assert.Equal(listed, _database.RecapInputsVersion);

        await _database.ReplaceSourceAcksAsync("a", [], AckReadStates.Ok, 3_000, Token);
        Assert.True(_database.RecapInputsVersion > listed);
    }

    // The daemon lists a signature twice, its own ack then its baseline, and the mirror keeps the last.
    [Fact]
    public async Task A_signature_listed_twice_does_not_move_it_on_every_poll()
    {
        var acks = new[]
        {
            new ParsedAck("sig", "daemon", "alice", null, "2026-11-04T10:00:00Z", "2026-12-04T10:00:00Z", 5_000_000),
            new ParsedAck("sig", "toml", "ci", null, "2026-11-01T10:00:00Z", null, null)
        };
        await _database.ReplaceSourceAcksAsync("a", acks, AckReadStates.Ok, 1_000, Token);
        var listed = _database.RecapInputsVersion;

        await _database.ReplaceSourceAcksAsync("a", acks, AckReadStates.Ok, 2_000, Token);

        Assert.Equal(listed, _database.RecapInputsVersion);
    }

    // A mirror read again after it failed is what the recap counts acks from again, though it lists the same.
    [Fact]
    public async Task A_change_of_the_mirrors_state_moves_it()
    {
        var acks = new[] { new ParsedAck("sig", "daemon", "alice", null, "2026-11-04T10:00:00Z", null, null) };
        await _database.ReplaceSourceAcksAsync("a", acks, AckReadStates.Ok, 1_000, Token);
        var listed = _database.RecapInputsVersion;

        await _database.ReplaceSourceAcksAsync("a", acks, AckReadStates.Truncated, 2_000, Token);

        Assert.True(_database.RecapInputsVersion > listed);
    }
}
