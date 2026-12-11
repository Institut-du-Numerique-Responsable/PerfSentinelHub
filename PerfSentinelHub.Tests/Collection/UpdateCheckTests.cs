using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using PerfSentinelHub.Collection;
using PerfSentinelHub.Configuration;
using PerfSentinelHub.Tests.Configuration;

namespace PerfSentinelHub.Tests.Collection;

public sealed class UpdateCheckTests
{
    [Theory]
    [InlineData("v0.17.0", "0.17.0")]
    [InlineData("0.17.0", "0.17.0")]
    [InlineData("v1.0.0-rc.1", "1.0.0-rc.1")]
    [InlineData("  v0.16.0  ", "0.16.0")]
    // A tag that is not a version at all, which the launcher would otherwise
    // interpolate into a release URL.
    [InlineData("nightly", null)]
    [InlineData("v", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    [InlineData("v0.1.0/../../etc", null)]
    [InlineData("v0.1.0 0.2.0", null)]
    public void A_tag_becomes_a_version_or_nothing(string? tag, string? expected)
    {
        Assert.Equal(expected, UpdateChecker.Normalize(tag));
    }

    [Fact]
    public void The_default_check_is_https_and_states_its_whole_destination()
    {
        var settings = new UpdateCheckOptions();

        Assert.True(settings.Enabled);
        Assert.Equal(TimeSpan.FromDays(1), settings.Interval);
        foreach (var endpoint in new[] { settings.EngineEndpoint, settings.HubEndpoint })
        {
            Assert.Equal(Uri.UriSchemeHttps, endpoint.Scheme);
            Assert.Empty(endpoint.Query);
            Assert.Empty(endpoint.UserInfo);
        }
    }

    [Fact]
    public void An_endpoint_that_hides_part_of_itself_is_rejected()
    {
        UpdateCheckOptions[] invalid =
        [
            new() { Interval = TimeSpan.FromMinutes(1) },
            new() { EngineEndpoint = new Uri("http://api.github.com/x") },
            // Userinfo without a password: the validator refuses any of it, and a
            // literal user:pass here is a credential shape every secret scanner
            // is right to stop on.
            new() { EngineEndpoint = new Uri("https://someone@api.github.com/x") },
            new() { HubEndpoint = new Uri("https://api.github.com/x?token=secret") },
            new() { HubEndpoint = new Uri("https://api.github.com/x#frag") }
        ];

        Assert.All(invalid, update => Assert.False(
            new HubOptionsValidator().Validate(null, ConfigurationTests.ValidOptions() with { UpdateCheck = update })
                .Succeeded));
    }

    [Theory]
    // The floor itself is allowed, one tick under it is not. Tested at the edge
    // because a comparison that slipped to <= would pass every other case.
    [InlineData(15, true)]
    [InlineData(14, false)]
    public void The_interval_floor_is_the_fifteen_minutes_the_readme_documents(int minutes, bool valid)
    {
        var options = ConfigurationTests.ValidOptions() with
        {
            UpdateCheck = new UpdateCheckOptions { Interval = TimeSpan.FromMinutes(minutes) }
        };

        Assert.Equal(valid, new HubOptionsValidator().Validate(null, options).Succeeded);
    }

    [Fact]
    public void A_disabled_check_stops_validating_what_it_will_never_read()
    {
        // Off, the endpoints are inert, so a deployment with no egress is not
        // forced to keep a URL it does not use in a valid shape.
        var options = ConfigurationTests.ValidOptions() with
        {
            UpdateCheck = new UpdateCheckOptions
            {
                Enabled = false,
                Interval = TimeSpan.FromSeconds(1),
                EngineEndpoint = new Uri("http://nowhere.invalid/x?a=b")
            }
        };

        Assert.True(new HubOptionsValidator().Validate(null, options).Succeeded);
    }

    [Fact]
    public async Task A_release_body_that_is_not_an_object_is_a_failed_read_and_never_stops_the_hub()
    {
        // The engine endpoint answers a JSON array. Before the fix TryGetProperty threw past the
        // catch filter, the background service faulted and the host's default StopHost ended the Hub.
        var engine = new Uri("https://api.github.com/repos/x/engine/releases/latest");
        var hub = new Uri("https://api.github.com/repos/x/hub/releases/latest");
        using var handler = new ReleaseHandler(request => request.RequestUri == engine ? "[]" : """{"tag_name":"v1.2.3"}""");
        var options = Options.Create(ConfigurationTests.ValidOptions() with
        {
            UpdateCheck = new UpdateCheckOptions { EngineEndpoint = engine, HubEndpoint = hub }
        });
        using var checker = new UpdateChecker(handler, options, NullLogger<UpdateChecker>.Instance);

        await checker.StartAsync(TestContext.Current.CancellationToken);
        var first = await Task.WhenAny(checker.ExecuteTask!, handler.HubRead.Task)
            .WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await checker.StopAsync(TestContext.Current.CancellationToken);

        Assert.Same(handler.HubRead.Task, first);
        Assert.False(checker.ExecuteTask!.IsFaulted);
        Assert.Null(checker.LatestEngineVersion);
    }

    private sealed class ReleaseHandler(Func<HttpRequestMessage, string> body) : HttpMessageHandler, IHttpClientFactory
    {
        public TaskCompletionSource HubRead { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public HttpClient CreateClient(string name)
        {
            return new HttpClient(this, false);
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsolutePath.Contains("/hub/", StringComparison.Ordinal))
                HubRead.TrySetResult();
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(body(request), System.Text.Encoding.UTF8, "application/json")
            });
        }
    }
}
