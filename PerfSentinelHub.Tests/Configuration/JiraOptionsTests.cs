using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using PerfSentinelHub.Configuration;
using PerfSentinelHub.Localization;
using PerfSentinelHub.Tests.Support;

namespace PerfSentinelHub.Tests.Configuration;

/// <summary>The optional Hub:Jira section: what binds, what the validator refuses, what the options derive.</summary>
public sealed class JiraOptionsTests
{
    private const string ApiToken = "jira-api-token"; // gitleaks:allow -- synthetic test credential

    private static readonly (JiraOptions Jira, string Key)[] RefusedCases =
    [
        (Cloud() with { Flavor = null }, "Hub:Jira:Flavor"),
        (Cloud() with { Flavor = (JiraFlavor)7 }, "Hub:Jira:Flavor"),
        (Cloud() with { BaseUrl = new Uri("jira", UriKind.Relative) }, "Hub:Jira:BaseUrl"),
        (Cloud() with { BaseUrl = new Uri("ftp://acme.atlassian.net") }, "Hub:Jira:BaseUrl"),
        // Built from its parts so the secret scanners read no credential in the source.
        (Cloud() with { BaseUrl = new UriBuilder("https", "acme.atlassian.net") { UserName = "bot", Password = "pw" }.Uri }, "Hub:Jira:BaseUrl"),
        (Cloud() with { BaseUrl = null }, "Hub:Jira:BaseUrl"),
        (DataCenter() with { BaseUrl = null, CloudId = null }, "Hub:Jira:BaseUrl"),
        // The ticket link names the site even when the calls go through the gateway.
        (Cloud() with { BaseUrl = null, CloudId = "0f1e2d3c-aaaa-bbbb-cccc-0123456789ab" }, "Hub:Jira:BaseUrl"),
        (DataCenter() with { CloudId = "abc" }, "Hub:Jira:CloudId"),
        (Cloud() with { CloudId = "../other" }, "Hub:Jira:CloudId"),
        (Cloud() with { User = null }, "Hub:Jira:User"),
        (Cloud() with { User = " " }, "Hub:Jira:User"),
        (DataCenter() with { User = "bot" }, "Hub:Jira:User"),
        (Cloud() with { Token = null }, "Hub:Jira:Token"),
        (DataCenter() with { Token = "" }, "Hub:Jira:Token"),
        (Cloud() with { DefaultProject = "ops" }, "Hub:Jira:DefaultProject"),
        (Cloud() with { DefaultProject = "1OPS" }, "Hub:Jira:DefaultProject"),
        (Cloud() with { DefaultProject = "OPS\n" }, "Hub:Jira:DefaultProject"),
        (Cloud() with { DefaultProject = new string('A', 21) }, "Hub:Jira:DefaultProject"),
        (Cloud() with { ExtraFields = "[1]" }, "Hub:Jira:ExtraFields"),
        (Cloud() with { ExtraFields = "\"text\"" }, "Hub:Jira:ExtraFields"),
        (Cloud() with { ExtraFields = "null" }, "Hub:Jira:ExtraFields"),
        (Cloud() with { ExtraFields = "{\"a\":" }, "Hub:Jira:ExtraFields"),
        (Cloud() with { ExtraFields = "{\"project\":{\"key\":\"X\"}}" }, "Hub:Jira:ExtraFields"),
        (Cloud() with { ExtraFields = "{\"issuetype\":{}}" }, "Hub:Jira:ExtraFields"),
        (Cloud() with { ExtraFields = "{\"summary\":\"x\"}" }, "Hub:Jira:ExtraFields"),
        (Cloud() with { ExtraFields = "{\"description\":\"x\"}" }, "Hub:Jira:ExtraFields"),
        (Cloud() with { ExtraFields = "{\"labels\":[]}" }, "Hub:Jira:ExtraFields"),
        (Cloud() with { ExtraFields = "{\"assignee\":{}}" }, "Hub:Jira:ExtraFields"),
        (Cloud() with { PollInterval = TimeSpan.FromSeconds(59) }, "Hub:Jira:PollInterval"),
        (Cloud() with { PollInterval = TimeSpan.FromMinutes(61) }, "Hub:Jira:PollInterval"),
        (Cloud() with { GraceDays = -1 }, "Hub:Jira:GraceDays"),
        (Cloud() with { GraceDays = 15 }, "Hub:Jira:GraceDays"),
        (Cloud() with { Language = "de" }, "Hub:Jira:Language"),
        (Cloud() with { Projects = Projects(("ops", new JiraProjectOptions())) }, "Hub:Jira:Projects"),
        (Cloud() with { Projects = Projects(("OPS-1", new JiraProjectOptions())) }, "Hub:Jira:Projects"),
        (
            Cloud() with { Projects = Projects(("OPS", new JiraProjectOptions(null, null, "{\"labels\":[]}"))) },
            "Hub:Jira:Projects:OPS:ExtraFields"
        ),
        (
            Cloud() with { Projects = Projects(("OPS", new JiraProjectOptions(null, null, "{}x"))) },
            "Hub:Jira:Projects:OPS:ExtraFields"
        )
    ];

    // JiraOptions is not serializable, so Test Explorer lists a row by its index and the setting it names.
    public static TheoryData<int, string> Refused
    {
        get
        {
            var rows = new TheoryData<int, string>();
            for (var index = 0; index < RefusedCases.Length; index++)
                rows.Add(index, RefusedCases[index].Key);
            return rows;
        }
    }

    [Fact]
    public async Task An_absent_section_leaves_the_integration_off()
    {
        await using var hub = new HubApplicationFactory();

        Assert.Null(Options(hub).Jira);
        Assert.Empty(Failures(null));
    }

    [Fact]
    public void An_empty_section_stops_the_host()
    {
        using var hub = new HubApplicationFactory();
        using var scoped = hub.WithWebHostBuilder(builder => builder.UseSetting("Hub:Jira:Flavor", ""));

        var exception = Assert.Throws<OptionsValidationException>(() => scoped.Services);

        Assert.Contains("Hub:Jira:Flavor", Assert.Single(exception.Failures, failure => failure.Contains("Flavor")));
    }

    // The host binds with the generated binder, which the reflection binder of a unit test does not mirror.
    [Fact]
    public async Task The_section_binds_in_the_host_trimmed_and_with_its_defaults()
    {
        await using var hub = new HubApplicationFactory();
        await using var scoped = hub.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Hub:Jira:Flavor", "datacenter");
            builder.UseSetting("Hub:Jira:BaseUrl", "https://jira.corp/jira");
            builder.UseSetting("Hub:Jira:Token", " t0k \n");
            builder.UseSetting("Hub:Jira:Labels:0", "ops");
            builder.UseSetting("Hub:Jira:Labels:1", "perf");
            builder.UseSetting("Hub:Jira:Projects:OPS:IssueType", "Bug");
            builder.UseSetting("Hub:Jira:Projects:WEB:Labels:0", "web");
            builder.UseSetting("Hub:Jira:Projects:WEB:ExtraFields", "{\"customfield_10100\":\"x\"}");
        });

        var jira = Options(scoped).Jira!;

        Assert.Equal(JiraFlavor.DataCenter, jira.Flavor);
        Assert.Equal(new Uri("https://jira.corp/jira"), jira.BaseUrl);
        Assert.Equal("t0k", jira.Token);
        Assert.Equal(["ops", "perf"], jira.Labels);
        Assert.Equal("Task", jira.IssueType);
        Assert.Equal(TimeSpan.FromMinutes(5), jira.PollInterval);
        Assert.Equal(2, jira.GraceDays);
        Assert.Equal(HubLang.En, jira.Language);
        Assert.Equal(new JiraProjectOptions("Bug", null, null), jira.Projects["OPS"]);
        Assert.Equal(["web"], jira.Projects["WEB"].Labels);
        Assert.Equal("{\"customfield_10100\":\"x\"}", jira.Projects["WEB"].ExtraFields);
        Assert.Empty(new JiraOptions().Labels);
        Assert.Equal(["perf-sentinel"], new JiraOptions().Settings("OPS").Labels);
        Assert.Equal(["ops", "perf"], jira.Settings("OPS").Labels);
        Assert.Equal(["web"], jira.Settings("WEB").Labels);
    }

    [Theory]
    [MemberData(nameof(Refused))]
    public void A_wrong_setting_is_refused_and_named(int index, string key)
    {
        var failure = Assert.Single(Failures(RefusedCases[index].Jira));

        Assert.Contains(key, failure, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_wrong_setting_is_reported_in_one_pass()
    {
        var failures = Failures(Cloud() with { User = null, Token = null, GraceDays = 99 });

        Assert.Equal(3, failures.Length);
    }

    [Fact]
    public void A_valid_section_is_accepted_on_either_flavor_and_at_each_bound()
    {
        JiraOptions[] valid =
        [
            Cloud(),
            DataCenter(),
            // A scoped API token reaches Jira through the Atlassian gateway; BaseUrl still names the site.
            Cloud() with { CloudId = "0f1e2d3c-aaaa-bbbb-cccc-0123456789ab" },
            Cloud() with { PollInterval = TimeSpan.FromMinutes(1), GraceDays = 0, DefaultProject = "A" },
            Cloud() with { PollInterval = TimeSpan.FromHours(1), GraceDays = 14, Language = HubLang.Fr },
            Cloud() with { DefaultProject = "OPS_2" + new string('X', 15) },
            Cloud() with
            {
                ExtraFields = "{\"customfield_10100\":{\"id\":\"1\"}}",
                Projects = Projects(("OPS", new JiraProjectOptions("Bug", ["x"], "{}")))
            },
            Cloud() with { ExtraFields = "  " }
        ];

        Assert.All(valid, jira => Assert.Empty(Failures(jira)));
    }

    [Theory]
    [InlineData(JiraFlavor.Cloud, "https://acme.atlassian.net", null, "https://acme.atlassian.net/")]
    [InlineData(JiraFlavor.Cloud, "https://acme.atlassian.net/", "abc", "https://api.atlassian.com/ex/jira/abc/")]
    [InlineData(JiraFlavor.DataCenter, "https://jira.corp/jira", null, "https://jira.corp/jira/")]
    [InlineData(JiraFlavor.DataCenter, "https://jira.corp/jira/", null, "https://jira.corp/jira/")]
    public void The_api_root_is_the_gateway_on_cloud_with_a_cloud_id_and_the_base_url_otherwise(
        JiraFlavor flavor, string? baseUrl, string? cloudId, string expected)
    {
        var jira = new JiraOptions
        {
            Flavor = flavor,
            BaseUrl = baseUrl is null ? null : new Uri(baseUrl),
            CloudId = cloudId
        };

        Assert.Equal(new Uri(expected), jira.ApiRoot);
    }

    [Fact]
    public void Reading_the_api_root_never_throws_on_a_half_written_section()
    {
        var jira = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Hub:Jira:Flavor"] = "Cloud" }).Build()
            .GetSection(HubOptions.SectionName).Get<HubOptions>()!.Jira!;

        // The configuration binder reads every public getter, before the validator has had its say.
        Assert.Null(Record.Exception(() => jira.ApiRoot));
    }

    [Fact]
    public void A_project_replaces_the_defaults_field_by_field()
    {
        var jira = Cloud() with
        {
            ExtraFields = "{\"customfield_10100\":\"base\"}",
            Projects = Projects(
                ("OPS", new JiraProjectOptions("Bug", null, null)),
                ("WEB", new JiraProjectOptions(null, ["web", "perf"], "{\"customfield_10200\":1}")))
        };

        var (issueType, labels, extra) = jira.Settings("OPS");
        Assert.Equal("Bug", issueType);
        Assert.Equal(["perf-sentinel"], labels);
        Assert.Equal("base", extra!["customfield_10100"]!.GetValue<string>());

        (issueType, labels, extra) = jira.Settings("WEB");
        Assert.Equal("Task", issueType);
        Assert.Equal(["web", "perf"], labels);
        Assert.Null(extra!["customfield_10100"]);
        Assert.Equal(1, extra["customfield_10200"]!.GetValue<int>());
    }

    [Fact]
    public void A_project_the_section_does_not_list_gets_the_defaults()
    {
        var jira = Cloud() with { Projects = Projects(("OPS", new JiraProjectOptions("Bug", null, null))) };

        var (issueType, labels, extra) = jira.Settings("OTHER");

        Assert.Equal("Task", issueType);
        Assert.Equal(["perf-sentinel"], labels);
        Assert.Null(extra);
    }

    [Fact]
    public void Each_call_returns_extra_fields_a_caller_may_attach_elsewhere()
    {
        var jira = Cloud() with { ExtraFields = "{\"customfield_10100\":\"x\"}" };

        var first = jira.Settings("OPS").ExtraFields!;
        var second = jira.Settings("OPS").ExtraFields!;

        Assert.NotSame(first, second);
        Assert.Null(second.Parent);
    }

    private static HubOptions Options(WebApplicationFactory<Program> hub)
    {
        return hub.Services.GetRequiredService<IOptions<HubOptions>>().Value;
    }

    private static JiraOptions Cloud()
    {
        return new JiraOptions
        {
            Flavor = JiraFlavor.Cloud,
            BaseUrl = new Uri("https://acme.atlassian.net"),
            User = "bot@acme.example",
            Token = ApiToken
        };
    }

    private static JiraOptions DataCenter()
    {
        return new JiraOptions
        {
            Flavor = JiraFlavor.DataCenter,
            BaseUrl = new Uri("https://jira.corp/jira"),
            Token = ApiToken
        };
    }

    private static Dictionary<string, JiraProjectOptions> Projects(
        params (string Key, JiraProjectOptions Project)[] projects)
    {
        return projects.ToDictionary(project => project.Key, project => project.Project);
    }

    private static string[] Failures(JiraOptions? jira)
    {
        var options = ConfigurationTests.ValidOptions() with { Jira = jira };
        return [.. new HubOptionsValidator().Validate(null, options).Failures ?? []];
    }
}
