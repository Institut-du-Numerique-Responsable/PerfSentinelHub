using System.Globalization;
using Microsoft.Extensions.Options;
using PerfSentinelHub.Collection;
using PerfSentinelHub.Configuration;
using PerfSentinelHub.Storage;

namespace PerfSentinelHub.Tests.Storage;

public sealed class AckStorageTests : IAsyncLifetime
{
    private const long NowMs = 1_800_000_500_000;

    private readonly string _path = Path.Combine(
        Path.GetTempPath(),
        $"perf-sentinel-hub-acks-{Guid.NewGuid():N}.db");

    private HubDatabase _database = null!;

    public async ValueTask InitializeAsync()
    {
        _database = Open();
        await _database.InitializeAsync(TestContext.Current.CancellationToken);
    }

    public ValueTask DisposeAsync()
    {
        TestPool.DeleteDatabase(_path);
        return ValueTask.CompletedTask;
    }

    private HubDatabase Open()
    {
        return new HubDatabase(Options.Create(new HubOptions { DatabasePath = _path }), TimeProvider.System);
    }

    private static ParsedAck Ack(string signature, string? kind = null)
    {
        return new ParsedAck(signature, "daemon", "robin", "known", "2026-09-20T10:00:00Z", null, null, kind);
    }

    private Task ReplaceAsync(params ParsedAck[] acks)
    {
        return _database.ReplaceSourceAcksAsync(
            "daemon-a", acks, AckReadStates.Ok, NowMs, TestContext.Current.CancellationToken);
    }

    private Task<IReadOnlyList<ListedAck>> ListAsync()
    {
        return _database.ReadSourceAcksAsync("daemon-a", NowMs, 10, TestContext.Current.CancellationToken);
    }

    private async Task<string> ScalarAsync(string sql)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var connection = await _database.OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToString(await command.ExecuteScalarAsync(cancellationToken),
            CultureInfo.InvariantCulture)!;
    }

    [Fact]
    public async Task A_mirrored_kind_is_listed()
    {
        await ReplaceAsync(Ack("a-typed", AckKinds.FalsePositive), Ack("b-untyped"));

        var listed = await ListAsync();

        Assert.Equal(["a-typed", "b-untyped"], listed.Select(ack => ack.Signature));
        Assert.Equal("false_positive", listed[0].Kind);
        Assert.Null(listed[1].Kind);
    }

    [Fact]
    public async Task A_replaced_mirror_follows_the_kind_the_daemon_lists_now()
    {
        await ReplaceAsync(Ack("sig", AckKinds.Other));

        await ReplaceAsync(Ack("sig", AckKinds.Intentional));
        Assert.Equal("intentional", Assert.Single(await ListAsync()).Kind);

        // The ack was re-taken without a kind.
        await ReplaceAsync(Ack("sig"));
        Assert.Null(Assert.Single(await ListAsync()).Kind);
    }

    [Fact]
    public async Task A_database_before_ack_kinds_gains_the_column()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await ReplaceAsync(Ack("kept"));
        await using (var connection = await _database.OpenConnectionAsync(cancellationToken))
        await using (var downgrade = connection.CreateCommand())
        {
            downgrade.CommandText = LegacySchema.WithoutAckKind;
            await downgrade.ExecuteNonQueryAsync(cancellationToken);
        }

        _database = Open();
        await _database.InitializeAsync(cancellationToken);
        // A third boot must not replay the ALTER.
        _database = Open();
        await _database.InitializeAsync(cancellationToken);

        Assert.Equal("1", await ScalarAsync(
            "SELECT count(*) FROM pragma_table_info('source_acks') WHERE name = 'kind' AND type = 'TEXT';"));
        Assert.Equal("1", await ScalarAsync("SELECT count(*) FROM schema_migrations WHERE version = 30;"));
        Assert.Equal("kept -", await ScalarAsync("SELECT signature || ' ' || IFNULL(kind, '-') FROM source_acks;"));
        Assert.Null(Assert.Single(await ListAsync()).Kind);

        await ReplaceAsync(Ack("kept", AckKinds.Intentional));
        Assert.Equal("intentional", Assert.Single(await ListAsync()).Kind);
    }
}
