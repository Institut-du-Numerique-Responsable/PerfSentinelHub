using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using PerfSentinelHub.Api;
using PerfSentinelHub.Storage;

namespace PerfSentinelHub.Tests.Api;

/// <summary>
///     GET /api/recap on the factory's clock, 10 s past the epoch: day 0, 1970-01-01. What each caller
///     reads is AccessRoutesTests' business, and the arithmetic RecapServiceTests'.
/// </summary>
public sealed class RecapApiTests(HubApplicationFactory factory) : IClassFixture<HubApplicationFactory>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Recap_answers_a_snapshot_for_today()
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/recap?period=day", Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Token));
        var root = document.RootElement;
        Assert.Equal(1, root.GetProperty("schema_version").GetInt32());
        Assert.Equal("tech", root.GetProperty("view").GetString());
        var period = root.GetProperty("period");
        Assert.Equal("1970-01-01", period.GetProperty("from").GetString());
        Assert.True(period.GetProperty("in_progress").GetBoolean());
        // The screen's cut: each list's whole length rides beside it.
        Assert.Equal(0, root.GetProperty("movements").GetProperty("counts").GetProperty("new").GetInt32());
    }

    [Theory]
    [InlineData("/api/recap?period=day")]
    [InlineData("/api/recap/filters?period=day")]
    public async Task A_recap_computed_in_the_request_is_a_503_while_every_place_is_taken(string path)
    {
        using var client = factory.CreateClient();
        var gate = factory.Services.GetRequiredService<RecapComputeGate>();
        var entered = Enumerable.Range(0, RecapComputeGate.MaxRunning).Count(_ => gate.TryEnter(null));
        try
        {
            using var refused = await client.GetAsync(path, Token);

            Assert.Equal(HttpStatusCode.ServiceUnavailable, refused.StatusCode);
            Assert.Equal("1", refused.Headers.RetryAfter?.ToString());
            Assert.Contains("\"recap_busy\"", await refused.Content.ReadAsStringAsync(Token), StringComparison.Ordinal);
        }
        finally
        {
            for (var slot = 0; slot < entered; slot++)
                gate.Exit(null);
        }

        using var admitted = await client.GetAsync(path, Token);
        Assert.Equal(HttpStatusCode.OK, admitted.StatusCode);
    }

    // A reader who wants to dig past the cut asks for every move: whole lists, so no counts.
    [Fact]
    public async Task Moves_all_lists_every_move_without_counts()
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/recap?period=day&moves=all", Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Token));
        Assert.False(document.RootElement.GetProperty("movements").TryGetProperty("counts", out _));
    }

    [Fact]
    public async Task A_quarter_recap_is_a_400()
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/recap?period=quarter", Token);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData("period=year")]
    [InlineData("at=2026-13-01")]
    [InlineData("at=1970-01-02")]
    [InlineData("view=other")]
    [InlineData("environment=nowhere")]
    [InlineData("period=day&period=week")]
    [InlineData("moves=some")]
    public async Task A_bad_query_is_a_400(string query)
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync($"/api/recap?{query}", Token);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task The_pilotage_view_carries_no_tech_key()
    {
        const string signature = "n_plus_one_sql:order-svc:recap-pilotage";
        await factory.Database.UpsertBatchAsync(
            new SourceSnapshot("test", "Test", "test", "0.26.2"),
            FindingJson.Batch(FindingJson.Envelope(signature)), 5_000, Token);
        // Every endpoint the day names is labelled, so the pilotage view keeps no endpoint at all.
        await factory.Database.SetEndpointLabelAsync("order-svc", "GET /orders", "Listing orders", "alice", Token);
        using var client = factory.CreateClient();

        using var tech = await client.GetAsync("/api/recap?period=day", Token);
        using var pilotage = await client.GetAsync("/api/recap?period=day&view=pilotage", Token);

        var techText = await tech.Content.ReadAsStringAsync(Token);
        var pilotageText = await pilotage.Content.ReadAsStringAsync(Token);
        Assert.Contains(signature, techText);
        Assert.Contains("\"plain\"", pilotageText);
        Assert.Contains("\"view\":\"pilotage\"", pilotageText);
        Assert.Contains("\"label\":\"Listing orders\"", pilotageText);
        foreach (var key in new[]
                 {
                     "signature", "endpoint", "template", "suggestion", "suggested_fix", "code_location",
                     "confidence", "events"
                 })
            Assert.DoesNotContain($"\"{key}\"", pilotageText);
    }
}
