using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using PerfSentinelHub.Api;
using PerfSentinelHub.Collection;
using PerfSentinelHub.Links.Models;
using PerfSentinelHub.Storage;

namespace PerfSentinelHub.Tests.Api;

public sealed class IncidentsApiTests(HubApplicationFactory factory) : IClassFixture<HubApplicationFactory>
{
    private const string FixtureId = "d650edad80ac5c2d99b8d1dde07100c2";
    private const string EmptyId = "0000000000000000000000000000000e";
    private const string CompleteId = "0000000000000000000000000000000c";

    private const string EndedId = "0000000000000000000000000000000d";

    // The fixture's at_ms plus 45 s.
    private const long EndedAtMs = 1_788_607_484_029;

    private readonly HttpClient _client = factory.CreateClient();

    private static string FixturePath => Path.Combine(
        AppContext.BaseDirectory,
        "Fixtures",
        "daemon-incidents-0.20.0.json");

    [Fact]
    public async Task The_listing_carries_the_hub_fields_and_no_findings()
    {
        await SeedAsync();
        var incident = Assert.Single(
            (await ListAsync("/api/incidents?service=shop-svc")).EnumerateArray());

        Assert.Equal(FixtureId, incident.GetProperty("id").GetString());
        Assert.Equal("oom_kill", incident.GetProperty("kind").GetString());
        Assert.Equal("container memory limit reached", incident.GetProperty("detail").GetString());
        Assert.False(incident.TryGetProperty("findings", out _));
        Assert.Equal(JsonValueKind.Null, incident.GetProperty("ended_at_ms").ValueKind);
        Assert.Equal("test", incident.GetProperty("source_id").GetString());
        Assert.Equal("Test", incident.GetProperty("source_name").GetString());
        Assert.Equal("test", incident.GetProperty("environment").GetString());
        Assert.Equal(5000, incident.GetProperty("first_seen").GetInt64());
        Assert.Equal(5000, incident.GetProperty("last_seen").GetInt64());
        Assert.Equal(2, incident.GetProperty("finding_count").GetInt32());
        // The capture's oldest finding sits inside the window, so the ring no
        // longer reached back to the window's start.
        Assert.Equal("partial", incident.GetProperty("capture").GetString());
    }

    [Fact]
    public async Task One_incident_carries_its_findings()
    {
        await SeedAsync();
        using var response =
            await _client.GetAsync($"/api/incidents/{FixtureId}", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(
            await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
        var incident = document.RootElement;
        Assert.Equal(2, incident.GetProperty("findings").GetArrayLength());
        Assert.Equal(
            "n_plus_one_sql",
            incident.GetProperty("findings")[0].GetProperty("finding").GetProperty("type").GetString());
        Assert.Equal("partial", incident.GetProperty("capture").GetString());
        Assert.Equal("Test", incident.GetProperty("source_name").GetString());
    }

    [Fact]
    public async Task Capture_reads_the_oldest_finding_against_the_window()
    {
        await SeedAsync();
        var captures = (await ListAsync("/api/incidents?source_id=test")).EnumerateArray()
            .ToDictionary(item => item.GetProperty("id").GetString()!, item => item.GetProperty("capture").GetString());

        Assert.Equal("partial", captures[FixtureId]);
        Assert.Equal("empty", captures[EmptyId]);
        Assert.Equal("complete", captures[CompleteId]);
    }

    [Fact]
    public async Task Filters_and_paging_follow_the_query()
    {
        await SeedAsync();
        var all = (await ListAsync("/api/incidents")).EnumerateArray().Select(Id).ToArray();
        // Newest first, the daemon's own order.
        Assert.Equal([CompleteId, EmptyId, FixtureId, EndedId], all);
        Assert.Equal([EmptyId], (await ListAsync("/api/incidents?service=other-svc")).EnumerateArray().Select(Id));
        Assert.Equal([EmptyId], (await ListAsync("/api/incidents?limit=1&offset=1")).EnumerateArray().Select(Id));
        Assert.Empty((await ListAsync("/api/incidents?service=missing")).EnumerateArray());
        Assert.Equal([EmptyId], (await ListAsync("/api/incidents?kind=deploy")).EnumerateArray().Select(Id));
        Assert.Equal([CompleteId], (await ListAsync("/api/incidents?namespace=checkout")).EnumerateArray().Select(Id));
        Assert.Empty((await ListAsync("/api/incidents?namespace=nowhere")).EnumerateArray());
        Assert.Equal(all, (await ListAsync("/api/incidents?environment=test")).EnumerateArray().Select(Id));
        // The filters intersect rather than override: the one source is in that
        // environment, so the pair narrows to it.
        Assert.Equal(
            all,
            (await ListAsync("/api/incidents?environment=test&source_id=test")).EnumerateArray().Select(Id));
        // And they AND with the others rather than replacing them.
        Assert.Equal(
            [CompleteId],
            (await ListAsync("/api/incidents?namespace=checkout&source_id=test")).EnumerateArray().Select(Id));
        Assert.Empty((await ListAsync("/api/incidents?kind=deploy&namespace=checkout")).EnumerateArray());
    }

    // Every seeded copy spans the fixture's window, and the ended one runs past it to its end.
    [Fact]
    public async Task From_and_to_keep_the_incidents_whose_span_overlaps()
    {
        await SeedAsync();
        using var fixture = JsonDocument.Parse(
            await File.ReadAllBytesAsync(FixturePath, TestContext.Current.CancellationToken));
        var windowFrom = fixture.RootElement[0].GetProperty("window_from_ms").GetInt64();
        var windowTo = fixture.RootElement[0].GetProperty("window_to_ms").GetInt64();
        var all = (await ListAsync("/api/incidents")).EnumerateArray().Select(Id).ToArray();

        Assert.Equal(all, (await ListAsync($"/api/incidents?from={windowTo}")).EnumerateArray().Select(Id));
        Assert.Equal(all, (await ListAsync($"/api/incidents?to={windowFrom}")).EnumerateArray().Select(Id));
        // Past the window, only the copy whose end came later still reaches.
        Assert.Equal([EndedId], (await ListAsync($"/api/incidents?from={windowTo + 1}")).EnumerateArray().Select(Id));
        Assert.Empty((await ListAsync($"/api/incidents?from={EndedAtMs + 1}")).EnumerateArray());
        Assert.Empty((await ListAsync($"/api/incidents?to={windowFrom - 1}")).EnumerateArray());
        Assert.Equal(
            [EndedId],
            (await ListAsync($"/api/incidents?from={windowTo + 1}&to={EndedAtMs}")).EnumerateArray().Select(Id));
    }

    /// <summary>
    ///     A source outside the named environment leaves the intersection empty,
    ///     which is a page with nothing on it and not the whole fleet. Asserted on
    ///     the store, the one source of the test Hub being in its one environment.
    /// </summary>
    [Fact]
    public async Task An_empty_source_set_lists_nothing()
    {
        await SeedAsync();
        var rows = await factory.Database.ListIncidentsAsync(
            new IncidentQuery(null, null, null, [], 0, 100),
            TestContext.Current.CancellationToken);
        Assert.Empty(rows);
    }

    // Grafana sends a single space for its All choice, and a query string spells it %20 or +.
    [Theory]
    [InlineData("kind")]
    [InlineData("environment")]
    [InlineData("source_id")]
    [InlineData("service")]
    [InlineData("namespace")]
    public async Task A_blank_filter_reads_as_absent(string name)
    {
        await SeedAsync();
        var unfiltered = (await ListAsync("/api/incidents")).GetRawText();

        Assert.NotEqual("[]", unfiltered);
        Assert.Equal(unfiltered, (await ListAsync($"/api/incidents?{name}=")).GetRawText());
        Assert.Equal(unfiltered, (await ListAsync($"/api/incidents?{name}=%20")).GetRawText());
        Assert.Equal(unfiltered, (await ListAsync($"/api/incidents?{name}=+")).GetRawText());
    }

    [Theory]
    [InlineData("/api/incidents?limit=0")]
    [InlineData("/api/incidents?limit=10001")]
    [InlineData("/api/incidents?offset=-1")]
    [InlineData("/api/incidents?offset=x")]
    [InlineData("/api/incidents?service=a&service=b")]
    [InlineData("/api/incidents?service=%FF")]
    [InlineData("/api/incidents?source_id=nope")]
    [InlineData("/api/incidents?kind=bogus")]
    [InlineData("/api/incidents?environment=nope")]
    [InlineData("/api/incidents?from=x")]
    [InlineData("/api/incidents?to=-1")]
    public async Task Invalid_query_is_rejected(string path)
    {
        using var response = await _client.GetAsync(path, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task An_unknown_incident_is_not_found()
    {
        using var response = await _client.GetAsync(
            "/api/incidents/ffffffffffffffffffffffffffffffff",
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData(null, 100L, "empty")]
    [InlineData(100L, 100L, "complete")]
    [InlineData(99L, 100L, "complete")]
    [InlineData(101L, 100L, "partial")]
    public void Capture_is_the_daemon_reading_of_oldest_finding_ms(long? oldest, long windowFrom, string expected)
    {
        Assert.Equal(expected, IncidentWriter.Capture(oldest, windowFrom));
    }

    [Fact]
    public async Task An_end_kept_in_the_column_alone_is_still_written()
    {
        await SeedAsync();
        using var response = await _client.GetAsync($"/api/incidents/{EndedId}", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(
            await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
        var incident = document.RootElement;
        // The richer document was kept, findings and all, and the end the
        // poorer re-capture carried is read from the column, not from it.
        Assert.Equal(2, incident.GetProperty("findings").GetArrayLength());
        Assert.Equal(EndedAtMs, incident.GetProperty("ended_at_ms").GetInt64());
    }

    [Fact]
    public async Task Incident_detail_carries_links_by_signature()
    {
        await SeedAsync();
        await factory.Database.ReplaceLinksAsync(
            new IncidentKey(FixtureId, "test"),
            [
                new StoredLink("sig-a", LinkLevel.Strong,
                    [new LinkReason("recurrence", K: 4, N: 5, UsualShare: 0.2), new LinkReason("mechanism_compatible")],
                    1),
                new StoredLink("sig-b", LinkLevel.Weak, [], 1)
            ],
            TestContext.Current.CancellationToken);

        var incident = await GetAsync(FixtureId);
        var links = incident.GetProperty("links");
        var strong = links.GetProperty("sig-a");
        Assert.Equal("strong", strong.GetProperty("level").GetString());
        Assert.Equal(1, strong.GetProperty("rules_version").GetInt32());
        var reasons = strong.GetProperty("reasons");
        Assert.Equal("recurrence", reasons[0].GetProperty("code").GetString());
        Assert.Equal(4, reasons[0].GetProperty("k").GetInt32());
        Assert.Equal(5, reasons[0].GetProperty("n").GetInt32());
        Assert.Equal(0.2, reasons[0].GetProperty("usual_share").GetDouble());
        Assert.False(reasons[0].TryGetProperty("ratio", out _));
        Assert.False(reasons[1].TryGetProperty("k", out _));
        Assert.Equal("weak", links.GetProperty("sig-b").GetProperty("level").GetString());
        Assert.Equal(0, links.GetProperty("sig-b").GetProperty("reasons").GetArrayLength());
    }

    [Fact]
    public async Task Incident_detail_omits_links_before_assessment()
    {
        await SeedAsync();
        // Another incident has links: this one, not yet assessed, must not borrow them.
        await factory.Database.ReplaceLinksAsync(
            new IncidentKey(FixtureId, "test"), [new StoredLink("sig-a", LinkLevel.Weak, [], 1)],
            TestContext.Current.CancellationToken);

        Assert.True((await GetAsync(FixtureId)).TryGetProperty("links", out _));
        Assert.False((await GetAsync(CompleteId)).TryGetProperty("links", out _));
    }

    [Fact]
    public async Task A_links_property_in_the_relayed_document_is_not_duplicated()
    {
        var context = new DefaultHttpContext { Response = { Body = new MemoryStream() } };
        var row = new StoredIncident("test", null, 0, null, 0, """{"id":"x","links":{"daemon":1}}""", 0, 0, "[]");

        await IncidentWriter.WriteObjectAsync(
            context.Response, row, [new StoredLink("sig-a", LinkLevel.Weak, [], 1)], [], true,
            TestContext.Current.CancellationToken);

        context.Response.Body.Position = 0;
        var text = await new StreamReader(context.Response.Body).ReadToEndAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, text.Split("\"links\"").Length - 1);
        Assert.Contains("sig-a", text, StringComparison.Ordinal);
        Assert.DoesNotContain("daemon", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Every_key_the_hub_writes_itself_is_dropped_from_the_relayed_document()
    {
        // A daemon's own source_id or environment would precede the Hub's in the same object, and a
        // reader that keeps the first value would take the daemon's word for the source it came from.
        string[] hubKeys =
            ["findings", "ended_at_ms", "source_id", "source_name", "environment", "first_seen", "last_seen",
             "finding_count", "capture"];
        var forged = string.Join(',', hubKeys.Select(key => $"\"{key}\":\"forged\""));
        var context = new DefaultHttpContext { Response = { Body = new MemoryStream() } };
        var row = new StoredIncident("test", null, 0, null, 0, $"{{\"id\":\"x\",{forged}}}", 0, 0, "[]");

        await IncidentWriter.WriteObjectAsync(context.Response, row, [], [], true,
            TestContext.Current.CancellationToken);

        context.Response.Body.Position = 0;
        var text = await new StreamReader(context.Response.Body).ReadToEndAsync(TestContext.Current.CancellationToken);
        Assert.DoesNotContain("forged", text, StringComparison.Ordinal);
        Assert.All(hubKeys, key => Assert.Equal(1, text.Split($"\"{key}\"").Length - 1));
    }

    [Fact]
    public async Task Incident_listing_never_carries_links()
    {
        await SeedAsync();
        await factory.Database.ReplaceLinksAsync(
            new IncidentKey(FixtureId, "test"), [new StoredLink("sig-a", LinkLevel.Weak, [], 1)],
            TestContext.Current.CancellationToken);

        foreach (var incident in (await ListAsync("/api/incidents?source_id=test")).EnumerateArray())
            Assert.False(incident.TryGetProperty("links", out _));
    }

    private async Task<JsonElement> GetAsync(string id)
    {
        using var response = await _client.GetAsync($"/api/incidents/{id}", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(
            await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
        return document.RootElement.Clone();
    }

    private static string Id(JsonElement incident)
    {
        return incident.GetProperty("id").GetString()!;
    }

    private async Task<JsonElement> ListAsync(string path)
    {
        using var response = await _client.GetAsync(path, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(
            await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
        Assert.Equal(JsonValueKind.Array, document.RootElement.ValueKind);
        return document.RootElement.Clone();
    }

    // The capture plus three variants of it: one from an empty ring, one whose
    // ring still reached past the window's start, one whose end arrived later.
    private async Task SeedAsync()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var fixture = JsonDocument.Parse(await File.ReadAllBytesAsync(FixturePath, cancellationToken));
        var template = fixture.RootElement[0].GetRawText();
        var atMs = fixture.RootElement[0].GetProperty("at_ms").GetInt64();

        var empty = JsonNode.Parse(template)!;
        empty["id"] = EmptyId;
        empty["service"] = "other-svc";
        empty["kind"] = "deploy";
        empty["at_ms"] = atMs + 1000;
        empty["findings"] = new JsonArray();
        empty.AsObject().Remove("oldest_finding_ms");

        var complete = JsonNode.Parse(template)!;
        complete["id"] = CompleteId;
        complete["service"] = "complete-svc";
        complete["at_ms"] = atMs + 2000;
        complete["oldest_finding_ms"] = complete["window_from_ms"]!.GetValue<long>() - 1;
        // The one field a 0.20.0 daemon adds when the alert named a namespace.
        complete["namespace"] = "checkout";

        // And one whose end arrived on a poorer re-capture: the column takes
        // the end, the richer document is kept without it.
        var ended = JsonNode.Parse(template)!;
        ended["id"] = EndedId;
        ended["service"] = "ended-svc";
        ended["at_ms"] = atMs - 1000;
        var recapture = JsonNode.Parse(ended.ToJsonString())!;
        recapture["findings"] = new JsonArray();
        recapture.AsObject().Remove("oldest_finding_ms");
        recapture["ended_at_ms"] = EndedAtMs;

        await UpsertAsync(
            $"[{template},{empty.ToJsonString()},{complete.ToJsonString()},{ended.ToJsonString()}]",
            cancellationToken);
        await UpsertAsync($"[{recapture.ToJsonString()}]", cancellationToken);
    }

    private async Task UpsertAsync(string payload, CancellationToken cancellationToken)
    {
        var page = IncidentParser.Parse(Encoding.UTF8.GetBytes(payload));
        Assert.Equal(0, page.RejectedCount);
        await factory.Database.UpsertIncidentsAsync("test", page.Incidents, 5000, cancellationToken);
    }
}
