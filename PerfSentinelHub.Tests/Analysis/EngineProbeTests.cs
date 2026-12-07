using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using PerfSentinelHub.Analysis;
using PerfSentinelHub.Configuration;

namespace PerfSentinelHub.Tests.Analysis;

// The probe runs a real subprocess, a FakeEngine script.
public sealed class EngineProbeTests : IDisposable
{
    private readonly string _workspace = Path.Combine(
        Path.GetTempPath(),
        $"perf-sentinel-hub-probe-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_workspace))
            Directory.Delete(_workspace, true);
    }

    [Fact]
    public async Task No_configured_binary_leaves_the_version_unknown()
    {
        var probe = Probe(null);

        await probe.StartAsync(TestContext.Current.CancellationToken);

        Assert.Null(probe.Version);
    }

    [Theory]
    // clap prints the name and the version on one line.
    [InlineData("perf-sentinel 0.16.0", "0.16.0")]
    [InlineData("perf-sentinel 0.16.0-rc.1\n", "0.16.0-rc.1")]
    // A binary that answers something else is not one we can compare against.
    // The last token of a sentence is a word, and a version starts with a digit.
    [InlineData("not a version line", null)]
    [InlineData("perf-sentinel version unknown", null)]
    [InlineData("", null)]
    public async Task A_version_line_is_read_and_anything_else_is_refused(string output, string? expected)
    {
        var probe = Probe(WriteEngine(new FakeEngine { Version = output, Help = output }));

        await probe.StartAsync(TestContext.Current.CancellationToken);

        Assert.Equal(expected, probe.Version);
    }

    [Theory]
    // The card format 2 key co2_high_ug is refused as unknown by an engine before 0.51.0.
    [InlineData("perf-sentinel 0.50.3", false)]
    [InlineData("perf-sentinel 0.51.0-rc.1", true)]
    [InlineData("perf-sentinel 0.51.0", true)]
    [InlineData("perf-sentinel 0.52.1", true)]
    [InlineData("not a version line", false)]
    public async Task A_card_range_needs_an_engine_from_0_51(string version, bool expected)
    {
        var probe = Probe(WriteEngine(new FakeEngine { Version = version }));

        await probe.StartAsync(TestContext.Current.CancellationToken);

        Assert.Equal(expected, probe.SupportsCardRange);
    }

    [Theory]
    // The engine declares --daemon-url inside #[cfg(feature = "daemon")], so
    // two binaries of the same version disagree here. The binary is asked
    // rather than the version consulted.
    [InlineData("      --daemon-url <URL>\n          Daemon URL for the HTML live mode.", true)]
    [InlineData("      --output <FILE>\n          Where to write the report.", false)]
    public async Task Whether_the_binary_takes_a_daemon_url_is_read_from_its_own_help(
        string help,
        bool expected)
    {
        var probe = Probe(WriteEngine(new FakeEngine { Version = "perf-sentinel 0.16.0", Help = help }));

        await probe.StartAsync(TestContext.Current.CancellationToken);

        Assert.Equal("0.16.0", probe.Version);
        Assert.Equal(expected, probe.SupportsDaemonUrl);
    }

    [Theory]
    // 0.31.0 and later: a report the Hub serves acks through the Hub's relay.
    [InlineData("      --daemon-url <URL>\n      --hub-relay <SOURCE_ID>\n          Hub source id.", true)]
    [InlineData("      --daemon-url <URL>\n          Daemon URL for the HTML live mode.", false)]
    public async Task Whether_the_binary_takes_a_hub_relay_is_read_from_its_own_help(
        string help,
        bool expected)
    {
        var probe = Probe(WriteEngine(new FakeEngine { Version = "perf-sentinel 0.31.0", Help = help }));

        await probe.StartAsync(TestContext.Current.CancellationToken);

        Assert.Equal(expected, probe.SupportsHubRelay);
        Assert.True(probe.SupportsDaemonUrl);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Whether_the_binary_renders_disclosures_is_read_from_its_own_subcommand(bool supported)
    {
        var probe = Probe(WriteEngine(new FakeEngine { Version = "perf-sentinel 0.31.0", DisclosePdf = supported }));

        await probe.StartAsync(TestContext.Current.CancellationToken);

        Assert.Equal(supported, probe.SupportsDisclosePdf);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_probe_reads_card_support(bool supported)
    {
        var probe = Probe(WriteEngine(new FakeEngine { Version = "perf-sentinel 0.38.0", Card = supported }));

        await probe.StartAsync(TestContext.Current.CancellationToken);

        Assert.Equal(supported, probe.SupportsCard);
    }

    [Fact]
    public async Task A_binary_whose_help_cannot_be_read_renders_static_rather_than_failing()
    {
        // Refusing the help is not proof the flag is missing, but guessing the
        // other way costs every daemon run its report.
        var probe = Probe(WriteEngine(new FakeEngine { Version = "perf-sentinel 0.16.0", HelpExitCode = 2 }));

        await probe.StartAsync(TestContext.Current.CancellationToken);

        Assert.Equal("0.16.0", probe.Version);
        Assert.False(probe.SupportsDaemonUrl);
    }

    [Fact]
    public async Task A_binary_that_fails_leaves_the_version_unknown()
    {
        var probe = Probe(WriteEngine(new FakeEngine { Version = "perf-sentinel 0.16.0", VersionExitCode = 1 }));

        await probe.StartAsync(TestContext.Current.CancellationToken);

        Assert.Null(probe.Version);
    }

    [Fact]
    public async Task A_missing_binary_leaves_the_version_unknown_without_taking_the_host_down()
    {
        var probe = Probe(Path.Combine(Path.GetTempPath(), $"absent-{Guid.NewGuid():N}"));

        await probe.StartAsync(TestContext.Current.CancellationToken);

        Assert.Null(probe.Version);
    }

    [Fact]
    public async Task A_cap_is_said_withheld_even_when_the_binary_could_not_be_run()
    {
        var logger = new ListLogger<EngineProbe>();
        var probe = Probe(Path.Combine(Path.GetTempPath(), $"absent-{Guid.NewGuid():N}"), 448, logger);

        await probe.StartAsync(TestContext.Current.CancellationToken);

        Assert.Empty(probe.MemoryLimitArguments);
        Assert.Contains(logger.Warnings, warning => warning.Contains("not capped", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_cap_is_handed_to_an_engine_that_reads_it()
    {
        var logger = new ListLogger<EngineProbe>();
        var probe = Probe(WriteEngine(new FakeEngine { Version = "0.43.2" }), 448, logger);

        await probe.StartAsync(TestContext.Current.CancellationToken);

        Assert.True(probe.MemoryLimitApplies);
        Assert.Equal(["--memory-limit-mib", "448"], probe.MemoryLimitArguments);
        Assert.Empty(logger.Warnings);
    }

    [Fact]
    public async Task A_cap_an_older_engine_would_refuse_is_withheld_and_said_so()
    {
        var logger = new ListLogger<EngineProbe>();
        var probe = Probe(WriteEngine(new FakeEngine { Version = "0.43.1" }), 448, logger);

        await probe.StartAsync(TestContext.Current.CancellationToken);

        Assert.False(probe.MemoryLimitApplies);
        Assert.Empty(probe.MemoryLimitArguments);
        var warning = Assert.Single(logger.Warnings);
        Assert.Contains("448", warning, StringComparison.Ordinal);
        Assert.Contains("0.43.1", warning, StringComparison.Ordinal);
    }

    [Fact]
    public async Task No_cap_means_no_argument_and_no_warning()
    {
        var logger = new ListLogger<EngineProbe>();
        var probe = Probe(WriteEngine(new FakeEngine { Version = "0.43.2" }), 0, logger);

        await probe.StartAsync(TestContext.Current.CancellationToken);

        Assert.False(probe.MemoryLimitApplies);
        Assert.Empty(probe.MemoryLimitArguments);
        Assert.Empty(logger.Warnings);
    }

    [Theory]
    // 384 MiB of heap, two runs of 448 MiB and the 256 MiB of MinFreeMemoryMiB: 1,536 MiB, over a
    // 1 GiB limit, over 1.5 GiB less 64 MiB, and exactly within 1.5 GiB.
    [InlineData("18000000", "1073741824", true)]
    [InlineData("18000000", "1543503872", true)]
    [InlineData("18000000", "1610612736", false)]
    // Without the variable the runtime takes its default heap, 75% of the limit, which the
    // probe does not sum. The NativeAOT runtime ignores a 0x prefix, so that value counts as none.
    [InlineData(null, "1073741824", false)]
    [InlineData("0x18000000", "1073741824", false)]
    public async Task A_memory_budget_over_the_container_limit_is_said_at_startup(
        string? heapHardLimit,
        string memoryMax,
        bool warns)
    {
        var logger = new ListLogger<EngineProbe>();
        var cgroup = Path.Combine(_workspace, "cgroup");
        Directory.CreateDirectory(cgroup);
        await File.WriteAllTextAsync(
            Path.Combine(cgroup, "memory.max"),
            memoryMax + "\n",
            TestContext.Current.CancellationToken);
        var probe = Probe(
            WriteEngine(new FakeEngine { Version = "0.43.2" }),
            448,
            logger,
            new CgroupMemory(cgroup),
            name => name == "DOTNET_GCHeapHardLimit" ? heapHardLimit : null);

        await probe.StartAsync(TestContext.Current.CancellationToken);

        if (!warns)
        {
            Assert.Empty(logger.Warnings);
            return;
        }

        var warning = Assert.Single(logger.Warnings);
        Assert.Contains("384 MiB", warning, StringComparison.Ordinal);
        Assert.Contains("2 runs of 448 MiB", warning, StringComparison.Ordinal);
        Assert.Contains("256 MiB of Hub:Analysis:MinFreeMemoryMiB", warning, StringComparison.Ordinal);
        Assert.Contains(long.Parse(memoryMax) / (1024 * 1024) + " MiB", warning, StringComparison.Ordinal);
    }

    private EngineProbe Probe(
        string? binaryPath,
        int memoryLimitMiB = 0,
        ILogger<EngineProbe>? logger = null,
        CgroupMemory? memory = null,
        Func<string, string?>? environment = null)
    {
        return new EngineProbe(
            Options.Create(new HubOptions
            {
                Analysis = new AnalysisOptions
                {
                    EngineBinaryPath = binaryPath,
                    EngineMemoryLimitMiB = memoryLimitMiB,
                    // The probe runs from the report directory, so the test must
                    // name one it owns rather than inherit the /data default.
                    ReportDirectory = _workspace
                }
            }),
            logger ?? NullLogger<EngineProbe>.Instance,
            // The host's own cgroup must not decide a test, so none unless one is given.
            memory ?? new CgroupMemory(Path.Combine(_workspace, "no-cgroup")),
            environment);
    }

    private string WriteEngine(FakeEngine engine)
    {
        return engine.WriteTo(Path.Combine(_workspace, $"engine-probe-{Guid.NewGuid():N}"));
    }
}
