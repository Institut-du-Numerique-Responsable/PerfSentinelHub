using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PerfSentinelHub.Collection;
using PerfSentinelHub.Configuration;
using PerfSentinelHub.Storage;

namespace PerfSentinelHub.Tests.Api;

/// <summary>
///     GET /api/detectors/precision on two daemons, a and b (one test adds c), on the factory's clock. Each test gets a
///     Hub of its own, since every row adds up across the sources a read counts.
/// </summary>
public sealed class PrecisionApiTests : IAsyncLifetime
{
    // The factory's clock reads 10,000 ms.
    private const long SeenAtMs = 5_000;

    private readonly HubApplicationFactory _base = new();
    private FakeProvider? _provider;

    private WebApplicationFactory<Program> Factory { get; set; } = null!;

    private HubDatabase Database => Factory.Services.GetRequiredService<HubDatabase>();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync()
    {
        Factory = Hub(_ => { });
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await Factory.DisposeAsync();
        await _base.DisposeAsync();
        if (_provider is not null)
            await _provider.DisposeAsync();
    }

    [Fact]
    public async Task Precision_hides_shares_below_five_typed_acks()
    {
        await SeedAsync("a", "n_plus_one_sql", "fp-1", "fp-2", "open");
        await Database.ReplaceSourceAcksAsync("a",
            [Ack("fp-1", AckKinds.FalsePositive), Ack("fp-2", AckKinds.FalsePositive)], AckReadStates.Ok, SeenAtMs,
            Token);
        await Database.ReplaceSourceAcksAsync("b", [], AckReadStates.Ok, SeenAtMs, Token);

        var body = await GetAsync("");

        Assert.Equal(JsonValueKind.Null, body.GetProperty("from").ValueKind);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("to").ValueKind);
        Assert.Equal(2, body.GetProperty("sources_counted").GetInt32());
        Assert.Equal(0, body.GetProperty("sources_skipped").GetInt32());
        var row = Assert.Single(body.GetProperty("detectors").EnumerateArray());
        Assert.Equal("n_plus_one_sql", row.GetProperty("finding_type").GetString());
        Assert.Equal(3, row.GetProperty("findings_total").GetInt64());
        Assert.Equal(2, row.GetProperty("acked").GetInt64());
        Assert.Equal(2, row.GetProperty("false_positive").GetInt64());
        Assert.False(row.GetProperty("shown").GetBoolean());
        Assert.Equal(JsonValueKind.Null, row.GetProperty("fp_rate").ValueKind);
        Assert.Equal(JsonValueKind.Null, row.GetProperty("effective_ci_high").ValueKind);
    }

    [Fact]
    public async Task Precision_skips_sources_whose_acks_are_not_read()
    {
        // A third daemon, c, whose acks are never read.
        Factory = Hub(builder => builder.ConfigureServices(services => services.PostConfigure<HubOptions>(options =>
            options.Sources = [.. options.Sources, Daemon("c")])));
        await SeedAsync("a", "n_plus_one_sql", "at-a");
        await SeedAsync("b", "slow_sql", "at-b");
        await Database.ReplaceSourceAcksAsync("a", [], AckReadStates.Ok, SeenAtMs, Token);
        await Database.RecordAckReadAsync("b", SeenAtMs, AckReadStates.Error, "timeout", Token);

        var body = await GetAsync("from=0&to=20000");

        Assert.Equal(0, body.GetProperty("from").GetInt64());
        Assert.Equal(20_000, body.GetProperty("to").GetInt64());
        Assert.Equal(1, body.GetProperty("sources_counted").GetInt32());
        Assert.Equal(2, body.GetProperty("sources_skipped").GetInt32());
        Assert.Equal(["n_plus_one_sql"],
            body.GetProperty("detectors").EnumerateArray().Select(row => row.GetProperty("finding_type").GetString()));
        // b, read in error, and c, never read, are each skipped: a scope of one of them counts nothing.
        foreach (var skipped in new[] { "b", "c" })
        {
            var only = await GetAsync("source_id=" + skipped);
            Assert.Equal(0, only.GetProperty("sources_counted").GetInt32());
            Assert.Equal(1, only.GetProperty("sources_skipped").GetInt32());
            Assert.Empty(only.GetProperty("detectors").EnumerateArray());
        }
    }

    [Fact]
    public async Task Precision_refuses_from_after_to()
    {
        using var client = Factory.CreateClient();

        using var response = await client.GetAsync("/api/detectors/precision?from=2&to=1", Token);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("invalid_request", await CodeAsync(response));
    }

    [Theory]
    [InlineData("from=1&from=2")]
    [InlineData("to=-1")]
    [InlineData("from=1.5")]
    [InlineData("environment=nowhere")]
    [InlineData("source_id=unknown")]
    public async Task Precision_refuses_a_malformed_query(string query)
    {
        using var client = Factory.CreateClient();

        using var response = await client.GetAsync("/api/detectors/precision?" + query, Token);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("invalid_request", await CodeAsync(response));
    }

    [Fact]
    public async Task Precision_without_findings_read_is_refused()
    {
        _provider = await FakeProvider.StartAsync(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["sourcer"] = """{"sub":"u-sourcer","email":"sourcer@example.internal","groups":["/sourcers"]}"""
        });
        await using var hub = Hub(builder =>
        {
            _provider.Configure(builder);
            builder.UseSetting("Hub:Access:Enabled", "true");
            builder.UseSetting("Hub:MetricsPort", "9464");
            builder.ConfigureServices(services =>
            {
                // A sign-in on the factory's 1970 clock would expire at once.
                services.RemoveAll<TimeProvider>();
                services.AddSingleton(TimeProvider.System);
                services.PostConfigure<HubOptions>(options => options.Access = new AccessOptions
                {
                    Enabled = true,
                    Admins = ["u-root"],
                    Projects = [new ProjectOptions { Name = "a", Patterns = [new PatternOptions { Source = "a" }] }],
                    Roles = [new RoleOptions { Name = "sourcer", Permissions = ["sources.read"] }],
                    Grants = [new GrantOptions { Group = "/sourcers", Project = "a", Role = "sourcer" }]
                });
            });
        });
        using var client = FakeProvider.Client(hub);
        using var callback = await FakeProvider.SignInAsync(client, "sourcer");
        Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);

        using var response = await client.GetAsync("/api/detectors/precision", Token);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("no_findings_read", await CodeAsync(response));
    }

    private WebApplicationFactory<Program> Hub(Action<IWebHostBuilder> configure)
    {
        return _base.WithWebHostBuilder(builder =>
        {
            builder.ConfigureServices(services => services.PostConfigure<HubOptions>(options =>
                options.Sources = [Daemon("a"), Daemon("b")]));
            configure(builder);
        });
    }

    private static SourceOptions Daemon(string id)
    {
        return new SourceOptions { Id = id, Name = id, Environment = "test", BaseUrl = new Uri("http://127.0.0.1:1") };
    }

    private Task SeedAsync(string sourceId, string type, params string[] signatures)
    {
        return Database.UpsertBatchAsync(
            new SourceSnapshot(sourceId, sourceId, "test", "0.52.0"),
            FindingJson.Batch([.. signatures.Select(signature => FindingJson.Envelope(signature, type))]),
            SeenAtMs,
            Token);
    }

    private static ParsedAck Ack(string signature, string kind)
    {
        return new ParsedAck(signature, "daemon", "robin", null, "1970-01-01T00:00:05Z", null, null, kind);
    }

    private async Task<JsonElement> GetAsync(string query)
    {
        using var client = Factory.CreateClient();
        using var response = await client.GetAsync("/api/detectors/precision?" + query, Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(Token));
        return document.RootElement.Clone();
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Token));
        return document.RootElement.GetProperty("code").GetString();
    }
}
