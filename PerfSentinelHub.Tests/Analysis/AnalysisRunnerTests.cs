using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using PerfSentinelHub.Analysis;
using PerfSentinelHub.Collection;
using PerfSentinelHub.Configuration;
using PerfSentinelHub.Storage;

namespace PerfSentinelHub.Tests.Analysis;

// Runs a real subprocess against a stub engine, the way the container will.
public sealed class AnalysisRunnerTests : IDisposable
{
    private const long Now = 1_787_839_140_000;

    private const string ReportJson = """
                                      {
                                        "analysis": {"traces_analyzed": 12},
                                        "findings": [
                                          {"severity": "critical"}, {"severity": "warning"},
                                          {"severity": "warning"}, {"severity": "info"}
                                        ],
                                        "quality_gate": {"passed": false},
                                        "binary_version": "0.16.0",
                                        "warning_details": [
                                          {"kind": "snapshot_scope", "message": "Findings capped at 4 of 118 retained"}
                                        ]
                                      }
                                      """;

    private readonly string _workspace = Path.Combine(
        Path.GetTempPath(),
        $"perf-sentinel-hub-runner-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_workspace))
            Directory.Delete(_workspace, true);
    }

    [Fact]
    public async Task A_backend_run_queries_then_renders_and_summarises()
    {
        var runner = Runner(StubEngine(ReportJson, 0));

        var outcome = await runner.RunAsync(Run(), Source(), Request(), TestContext.Current.CancellationToken);

        Assert.Equal(AnalysisStatuses.Succeeded, outcome.Status);
        Assert.Null(outcome.ErrorCode);
        // Read back from the engine's own output, never assumed by the Hub.
        Assert.Equal("0.16.0", outcome.ProducerVersion);
        var summary = outcome.Summary!;
        Assert.False(summary.Empty);
        Assert.Equal(4, summary.Findings);
        Assert.Equal(1, summary.Critical);
        Assert.Equal(2, summary.Warning);
        Assert.Equal(1, summary.Info);
        Assert.Equal(12, summary.TracesAnalyzed);
        Assert.False(summary.QualityGatePassed);
        Assert.Equal("snapshot_scope", Assert.Single(summary.Warnings).Kind);

        Assert.True(File.Exists(runner.ReportPath("run-1")));
        // The weight is the file's own, so the launcher shows a measurement.
        Assert.Equal(new FileInfo(runner.ReportPath("run-1")).Length, summary.ReportBytes);
        // The scratch input must not survive: it is a copy of the report.
        Assert.False(File.Exists(Path.Combine(_workspace, "reports", "run-1.input.json")));
    }

    [Fact]
    public async Task A_partial_read_reaches_the_summary_as_a_warning()
    {
        var runner = Runner(StubEngine(
            """
            {
              "analysis": {"traces_analyzed": 60},
              "findings": [],
              "quality_gate": {"passed": true},
              "warning_details": [{"kind": "partial_fetch", "message": "40 of 100 trace reads failed"}]
            }
            """,
            0));

        var outcome = await runner.RunAsync(Run(), Source(), Request(), TestContext.Current.CancellationToken);

        var warning = Assert.Single(outcome.Summary!.Warnings);
        Assert.Equal("partial_fetch", warning.Kind);
        Assert.Equal("40 of 100 trace reads failed", warning.Message);
    }

    [Fact]
    public async Task A_run_is_refused_before_the_engine_when_the_container_lacks_memory()
    {
        // 1 GiB limit, 1,000,000,000 bytes in use and no reclaimable cache: 73 MiB left.
        var memory = Cgroup("1073741824", "1000000000", "anon 990000000\ninactive_file 0\n");
        var runner = Runner(StubEngine(ReportJson, 0), memory: memory);

        var outcome = await runner.RunAsync(Run(), Source(), Request(), TestContext.Current.CancellationToken);

        Assert.Equal(AnalysisStatuses.Failed, outcome.Status);
        Assert.Equal(AnalysisErrorCodes.HubMemoryLow, outcome.ErrorCode);
        Assert.False(File.Exists(runner.ReportPath("run-1")));
    }

    [Fact]
    public async Task A_report_the_hub_cannot_hold_is_a_memory_refusal()
    {
        // What DOTNET_GCHeapHardLimit throws when the report outgrows the Hub's heap: the run
        // fails alone, as hub_memory_low, rather than as internal with its "retry now".
        var options = RunnerOptions(StubEngine(ReportJson, 0));
        var runner = new AnalysisRunner(
            new DaemonClient(new HttpClient(new OutOfMemoryHandler()), options),
            new EngineProbe(options, NullLogger<EngineProbe>.Instance),
            options,
            NullLogger<AnalysisRunner>.Instance,
            new CgroupMemory(Path.Combine(_workspace, "no-cgroup")));
        var source = Source() with { Kind = SourceKinds.Daemon, BaseUrl = new Uri("http://daemon.svc:4318/") };

        var outcome = await runner.RunAsync(Run(), source, Request(), TestContext.Current.CancellationToken);

        Assert.Equal(AnalysisStatuses.Failed, outcome.Status);
        Assert.Equal(AnalysisErrorCodes.HubMemoryLow, outcome.ErrorCode);
    }

    [Fact]
    public async Task Reclaimable_page_cache_counts_as_free_memory()
    {
        // The same usage, 800 MB of it cache the kernel drops under pressure.
        var memory = Cgroup("1073741824", "1000000000", "anon 190000000\ninactive_file 800000000\n");
        Assert.Equal(873_741_824, memory.HeadroomBytes());

        var outcome = await Runner(StubEngine(ReportJson, 0), memory: memory)
            .RunAsync(Run(), Source(), Request(), TestContext.Current.CancellationToken);

        Assert.Equal(AnalysisStatuses.Succeeded, outcome.Status);
    }

    [Fact]
    public void A_container_without_a_memory_limit_is_not_checked()
    {
        Assert.Null(Cgroup("max", "1000000000", "inactive_file 0\n").HeadroomBytes());
        Assert.Null(new CgroupMemory(Path.Combine(_workspace, "no-cgroup")).HeadroomBytes());
    }

    [Fact]
    public async Task The_render_always_caps_embedded_traces_so_no_finding_is_dropped()
    {
        var runner = Runner(StubEngine(ReportJson, 0));

        await runner.RunAsync(Run(), Source(), Request(), TestContext.Current.CancellationToken);

        var arguments = (await File.ReadAllTextAsync(
            Path.Combine(_workspace, "reports", "render-args.txt"),
            TestContext.Current.CancellationToken)).TrimEnd();
        // Passing the flag at all opts the sink out of size targeting, which is
        // the point: every finding reaches the report, the trees are capped.
        // EndsWith pins the exact value: a bare Contains("50") also matches
        // 500. And no --sort: impact is the 0.17.0 engine's own default, and
        // the released 0.16.0 rejects the flag outright.
        Assert.EndsWith("--max-traces-embedded 50", arguments, StringComparison.Ordinal);
        Assert.DoesNotContain("--sort", arguments, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_query_and_the_render_run_under_the_configured_cap()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var options = RunnerOptions(new FakeEngine { Version = "0.43.2", Output = ReportJson }
            .WriteTo(Path.Combine(_workspace, "perf-sentinel")));
        options.Value.Analysis.EngineMemoryLimitMiB = 448;
        var probe = new EngineProbe(options, NullLogger<EngineProbe>.Instance);
        await probe.StartAsync(cancellationToken);
        var runner = new AnalysisRunner(
            new DaemonClient(new HttpClient(), options),
            probe,
            options,
            NullLogger<AnalysisRunner>.Instance,
            new CgroupMemory(Path.Combine(_workspace, "no-cgroup")));

        var outcome = await runner.RunAsync(Run(), Source(), Request(), cancellationToken);

        Assert.Equal(AnalysisStatuses.Succeeded, outcome.Status);
        // The fake appends the cap it was handed on every call, so two lines are the two steps.
        var seen = await File.ReadAllLinesAsync(
            Path.Combine(_workspace, "reports", "memory-limit.txt"),
            cancellationToken);
        Assert.Equal(["448", "448"], seen);
    }

    [Fact]
    public void A_daemon_report_goes_live_only_against_a_bare_origin()
    {
        // The engine's --daemon-url takes an origin and nothing else, so a
        // daemon behind a path-based ingress gets a static report instead of
        // a render that dies at argument parsing.
        var origin = new SourceOptions
        {
            Id = "d",
            Name = "D",
            Environment = "production",
            Kind = SourceKinds.Daemon,
            BaseUrl = new Uri("http://daemon.svc:4318/")
        };
        var prefixed = origin with { BaseUrl = new Uri("http://ingress.svc/daemon/") };
        var backend = origin with { Kind = SourceKinds.Tempo, BaseUrl = new Uri("http://tempo.svc:3200") };

        Assert.Equal("http://daemon.svc:4318", AnalysisRunner.LiveDaemonUrl(origin, true));
        Assert.Null(AnalysisRunner.LiveDaemonUrl(prefixed, true));
        Assert.Null(AnalysisRunner.LiveDaemonUrl(backend, true));
        // And an engine that does not take the flag renders every one of them
        // static, rather than being handed an argument it refuses to parse.
        Assert.Null(AnalysisRunner.LiveDaemonUrl(origin, false));
    }

    [Fact]
    public void A_daemon_report_goes_live_against_its_public_url_when_one_is_declared()
    {
        // The Hub polls over the cluster network, the viewer's browser cannot:
        // a declared PublicUrl is what the report talks to, and its own shape
        // decides whether the report can go live at all.
        var inCluster = new SourceOptions
        {
            Id = "d",
            Name = "D",
            Environment = "production",
            Kind = SourceKinds.Daemon,
            BaseUrl = new Uri("http://daemon.svc:4318/")
        };
        var published = inCluster with { PublicUrl = new Uri("http://localhost:14318/") };
        var prefixed = inCluster with { PublicUrl = new Uri("https://gw.example/perf-sentinel/") };

        Assert.Equal("http://localhost:14318", AnalysisRunner.LiveDaemonUrl(published, true));
        Assert.Null(AnalysisRunner.LiveDaemonUrl(prefixed, true));
    }

    // With access on a live report would ack at the daemon directly, around acks.write.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_daemon_run_is_rendered_live_when_the_probed_engine_takes_the_flag_and_access_is_off(
        bool accessOn)
    {
        // The pure helper above says what the URL should be, and EngineProbeTests
        // says what the binary answers. This is the wire between them: without it
        // a render that ignored the probe entirely would keep every test green.
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var daemon = await FakeDaemon.StartAsync(async context =>
        {
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync(ReportJson, cancellationToken);
        }, cancellationToken);
        var options = RunnerOptions(StubEngine(
            ReportJson, 0, help: "      --daemon-url <URL>  live mode"));
        options.Value.Access.Enabled = accessOn;
        var probe = new EngineProbe(options, NullLogger<EngineProbe>.Instance);
        await probe.StartAsync(cancellationToken);
        var runner = new AnalysisRunner(
            new DaemonClient(new HttpClient(), options),
            probe,
            options,
            NullLogger<AnalysisRunner>.Instance);
        var source = new SourceOptions
        {
            Id = "live",
            Name = "Live",
            Environment = "production",
            Kind = SourceKinds.Daemon,
            BaseUrl = daemon.BaseUrl
        };

        var outcome = await runner.RunAsync(Run(), source, Request(), cancellationToken);

        Assert.True(probe.SupportsDaemonUrl);
        Assert.Equal(AnalysisStatuses.Succeeded, outcome.Status);
        var arguments = await File.ReadAllTextAsync(
            Path.Combine(_workspace, "reports", "render-args.txt"),
            cancellationToken);
        Assert.Equal(
            !accessOn,
            arguments.Contains($"--daemon-url {source.EndpointArgument}", StringComparison.Ordinal));
    }

    // The relay acks in the reader's name with the Hub's key and checks acks.write, so
    // it serves access on and off alike, and needs no CORS entry at the daemon.
    [Theory]
    [InlineData(false, "--daemon-url <URL>  live mode\n      --hub-relay <SOURCE_ID>  relay", "--hub-relay relayed")]
    [InlineData(true, "--daemon-url <URL>  live mode\n      --hub-relay <SOURCE_ID>  relay", "--hub-relay relayed")]
    // An engine before 0.31.0 keeps the direct live mode where it is allowed.
    [InlineData(false, "--daemon-url <URL>  live mode", "--daemon-url ")]
    [InlineData(true, "--daemon-url <URL>  live mode", "")]
    public async Task A_daemon_with_an_ack_credential_is_rendered_through_the_hub_relay(
        bool accessOn,
        string help,
        string expected)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var daemon = await FakeDaemon.StartAsync(async context =>
        {
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync(ReportJson, cancellationToken);
        }, cancellationToken);
        var options = RunnerOptions(StubEngine(ReportJson, 0, help: "      " + help));
        options.Value.Access.Enabled = accessOn;
        var probe = new EngineProbe(options, NullLogger<EngineProbe>.Instance);
        await probe.StartAsync(cancellationToken);
        var runner = new AnalysisRunner(
            new DaemonClient(new HttpClient(), options),
            probe,
            options,
            NullLogger<AnalysisRunner>.Instance);
        var source = new SourceOptions
        {
            Id = "relayed",
            Name = "Relayed",
            Environment = "production",
            Kind = SourceKinds.Daemon,
            BaseUrl = daemon.BaseUrl,
            AckHeaderName = "X-API-Key",
            AckHeaderValue = "ack-key" // gitleaks:allow -- synthetic test credential
        };

        var outcome = await runner.RunAsync(Run(), source, Request(), cancellationToken);

        Assert.Equal(AnalysisStatuses.Succeeded, outcome.Status);
        var arguments = await File.ReadAllTextAsync(
            Path.Combine(_workspace, "reports", "render-args.txt"),
            cancellationToken);
        if (expected.Length == 0)
        {
            Assert.DoesNotContain("--hub-relay", arguments, StringComparison.Ordinal);
            Assert.DoesNotContain("--daemon-url", arguments, StringComparison.Ordinal);
        }
        else
        {
            Assert.Contains(expected, arguments, StringComparison.Ordinal);
            Assert.False(arguments.Contains("--hub-relay", StringComparison.Ordinal) &&
                         arguments.Contains("--daemon-url", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task A_source_with_database_statistics_renders_its_tabs_and_keeps_the_header_off_the_command_line()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var runner = Runner(StubEngine(ReportJson, 0));
        var source = Source() with
        {
            PgStat = new DbStatOptions
            {
                Prometheus = new Uri("http://vm.svc:8428/"),
                Metric = "pg_stat_statements_total_exec_time",
                QueryLabel = "query_sample",
                CallsMetric = "pg_stat_statements_calls",
                Unit = "milliseconds",
                Selector = "namespace=\"shop\"",
                Top = 20,
                AuthHeaderName = "Authorization",
                AuthHeaderValue = "Bearer pg-token" // gitleaks:allow -- synthetic test credential
            },
            MySqlStat = new DbStatOptions { Prometheus = new Uri("http://vm.svc:8428") }
        };

        var outcome = await runner.RunAsync(Run(), source, Request(), cancellationToken);

        Assert.Equal(AnalysisStatuses.Succeeded, outcome.Status);
        var arguments = await File.ReadAllTextAsync(
            Path.Combine(_workspace, "reports", "render-args.txt"),
            cancellationToken);
        // The batch engine records the command line itself, where .NET quotes an argument holding a quote.
        var selector = OperatingSystem.IsWindows() ? "\"namespace=\\\"shop\\\"\"" : "namespace=\"shop\"";
        Assert.Contains(
            "--pg-stat-prometheus http://vm.svc:8428 --pg-stat-metric pg_stat_statements_total_exec_time " +
            "--pg-stat-query-label query_sample --pg-stat-calls-metric pg_stat_statements_calls " +
            $"--pg-stat-unit milliseconds --pg-stat-selector {selector} --pg-stat-top 20 " +
            "--mysql-stat-prometheus http://vm.svc:8428",
            arguments,
            StringComparison.Ordinal);
        Assert.DoesNotContain("pg-token", arguments, StringComparison.Ordinal);
        Assert.Equal(
            "Authorization: Bearer pg-token",
            (await File.ReadAllTextAsync(
                Path.Combine(_workspace, "reports", "render-env.txt"),
                cancellationToken)).Trim());
    }

    [Fact]
    public async Task A_render_that_fails_with_database_statistics_is_tried_again_without_them()
    {
        // A Prometheus that is down fails the engine's whole render, and a report
        // without its pg_stat tab is worth more than a failed run.
        var cancellationToken = TestContext.Current.CancellationToken;
        var runner = Runner(new FakeEngine
        {
            Output = ReportJson,
            RenderFailsOn = "--pg-stat-prometheus"
        }.WriteTo(Path.Combine(_workspace, "perf-sentinel")));
        var source = Source() with { PgStat = new DbStatOptions { Prometheus = new Uri("http://vm.svc:8428") } };

        var outcome = await runner.RunAsync(Run(), source, Request(), cancellationToken);

        Assert.Equal(AnalysisStatuses.Succeeded, outcome.Status);
        var renders = await File.ReadAllLinesAsync(
            Path.Combine(_workspace, "reports", "render-args.txt"),
            cancellationToken);
        Assert.Equal(2, renders.Length);
        Assert.Contains("--pg-stat-prometheus", renders[0], StringComparison.Ordinal);
        Assert.DoesNotContain("--pg-stat-prometheus", renders[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_daemon_run_renders_static_when_the_engine_does_not_take_the_flag()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var daemon = await FakeDaemon.StartAsync(async context =>
        {
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync(ReportJson, cancellationToken);
        }, cancellationToken);
        // Same run, same source, a binary whose help names no such flag.
        var options = RunnerOptions(StubEngine(
            ReportJson, 0, help: "      --output <FILE>  where to write"));
        var probe = new EngineProbe(options, NullLogger<EngineProbe>.Instance);
        await probe.StartAsync(cancellationToken);
        var runner = new AnalysisRunner(
            new DaemonClient(new HttpClient(), options),
            probe,
            options,
            NullLogger<AnalysisRunner>.Instance);
        var source = new SourceOptions
        {
            Id = "static",
            Name = "Static",
            Environment = "production",
            Kind = SourceKinds.Daemon,
            BaseUrl = daemon.BaseUrl
        };

        var outcome = await runner.RunAsync(Run(), source, Request(), cancellationToken);

        Assert.False(probe.SupportsDaemonUrl);
        // The run still produces its report: a missing flag costs the live
        // controls, never the render.
        Assert.Equal(AnalysisStatuses.Succeeded, outcome.Status);
        var arguments = await File.ReadAllTextAsync(
            Path.Combine(_workspace, "reports", "render-args.txt"),
            cancellationToken);
        Assert.DoesNotContain("--daemon-url", arguments, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Zero_traces_is_an_empty_success_rather_than_a_failure()
    {
        var runner = Runner(StubEngine(
            """{"analysis": {"traces_analyzed": 0}, "findings": [], "quality_gate": {"passed": true}}""",
            0));

        var outcome = await runner.RunAsync(Run(), Source(), Request(), TestContext.Current.CancellationToken);

        Assert.Equal(AnalysisStatuses.Succeeded, outcome.Status);
        // A gate that passes on zero traces has not measured anything, so the
        // launcher labels this run empty rather than green.
        Assert.True(outcome.Summary!.Empty);
        Assert.True(outcome.Summary.QualityGatePassed);
    }

    [Theory]
    [InlineData("error sending request for url: Connection refused", AnalysisErrorCodes.SourceUnreachable)]
    [InlineData("HTTP status 401 Unauthorized", AnalysisErrorCodes.SourceAuthFailed)]
    [InlineData("Error: backend returned HTTP 400 for https://tempo/api/search", AnalysisErrorCodes.SourceRejectedRequest)]
    // A bare 400 is a count in the engine's text, not a status.
    [InlineData("Error: max_traces=400 is past the cap", AnalysisErrorCodes.BinaryFailed)]
    [InlineData("thread 'main' panicked", AnalysisErrorCodes.BinaryFailed)]
    // A window too wide for the engine's request deadline, not a backend down.
    [InlineData("Error fetching traces from Tempo: request timed out", AnalysisErrorCodes.Timeout)]
    public async Task A_refused_query_names_an_owner_without_leaking_stderr(string stderr, string expected)
    {
        var runner = Runner(StubEngine(ReportJson, 1, stderr));

        var outcome = await runner.RunAsync(Run(), Source(), Request(), TestContext.Current.CancellationToken);

        Assert.Equal(AnalysisStatuses.Failed, outcome.Status);
        Assert.Equal(expected, outcome.ErrorCode);
        Assert.Null(outcome.Summary);
    }

    [Fact]
    public async Task A_render_killed_by_its_memory_cap_is_named_as_such()
    {
        var runner = Runner(new FakeEngine
        {
            Output = ReportJson,
            RenderFailsOn = "--output",
            RenderError = "memory allocation of 208 bytes failed"
        }.WriteTo(Path.Combine(_workspace, "perf-sentinel")));

        var outcome = await runner.RunAsync(Run(), Source(), Request(), TestContext.Current.CancellationToken);

        Assert.Equal(AnalysisStatuses.Failed, outcome.Status);
        Assert.Equal(AnalysisErrorCodes.EngineOutOfMemory, outcome.ErrorCode);
    }

    [Fact]
    public async Task A_failed_query_leaves_its_stderr_in_the_log()
    {
        var logger = new ListLogger<AnalysisRunner>();
        var runner = Runner(StubEngine(ReportJson, 1, "thread 'main' panicked"), logger: logger);

        await runner.RunAsync(Run(), Source(), Request(), TestContext.Current.CancellationToken);

        Assert.Contains(
            logger.Warnings,
            message => message.Contains("exited 1 as binary_failed: thread 'main' panicked", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(
        "memory allocation of 208 bytes failed",
        "exited 75 as engine_out_of_memory: memory allocation of 208 bytes failed")]
    // A silent crash still leaves a line to read, never a blank message.
    [InlineData("", "exited 75 as binary_failed: (empty)")]
    // The engine colors even a piped stream: the log keeps the text, not the escape codes.
    [InlineData(
        "\e[2m2026-11-06T22:45:15Z\e[0m \e[31mERROR\e[0m a: boom",
        "exited 75 as binary_failed: 2026-11-06T22:45:15Z ERROR a: boom")]
    public async Task A_failed_render_leaves_its_code_and_its_stderr_in_the_log(string stderr, string expected)
    {
        var logger = new ListLogger<AnalysisRunner>();
        var runner = Runner(new FakeEngine
        {
            Output = ReportJson,
            RenderFailsOn = "--output",
            RenderError = stderr
        }.WriteTo(Path.Combine(_workspace, "perf-sentinel")), logger: logger);

        await runner.RunAsync(Run(), Source(), Request(), TestContext.Current.CancellationToken);

        Assert.Contains(logger.Warnings, message => message.Contains(expected, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_long_stderr_keeps_its_last_chars_so_the_diagnostic_still_classifies_and_logs()
    {
        // The engine prints its tracing first and its diagnostic last: a cut at
        // the head of the text would drop the very line the classifier reads.
        const string diagnostic = "Error fetching traces from Tempo: the search matched 10 trace(s) but every fetch failed";
        var tracing = string.Join(
            '\n',
            Enumerable.Range(0, 100).Select(i => $"2026-11-06T22:45:15Z  INFO sentinel_core::ingest::tempo: fetch {i}"));
        var logger = new ListLogger<AnalysisRunner>();
        var runner = Runner(StubEngine(ReportJson, 1, $"{tracing}\n{diagnostic}"), logger: logger);

        var outcome = await runner.RunAsync(Run(), Source(), Request(), TestContext.Current.CancellationToken);

        Assert.Equal(AnalysisErrorCodes.FetchesFailed, outcome.ErrorCode);
        var message = Assert.Single(logger.Warnings, m => m.StartsWith("Query for run", StringComparison.Ordinal));
        Assert.EndsWith(diagnostic, message, StringComparison.Ordinal);
        Assert.DoesNotContain("fetch 0\n", message, StringComparison.Ordinal);
        // The cut landed inside a tracing line: its fragment has no timestamp, and
        // would pass for a diagnostic line, so the text starts at the next line.
        var logged = LoggedStandardError(message);
        Assert.StartsWith("2026-11-06T22:45:15Z", logged, StringComparison.Ordinal);
        Assert.True(logged.Length <= 4096);
    }

    [Fact]
    public async Task A_cut_that_lands_on_a_line_start_keeps_that_line()
    {
        const string diagnostic = "Error: backend returned HTTP 403 for https://tempo/api/search";
        const string firstLine = "2026-11-06T22:45:15Z  INFO sentinel_core: ";
        // The tail is exactly 4,096 characters, so the cut falls right after the first newline.
        var tail = $"{firstLine}{new string('y', 4096 - firstLine.Length - 1 - diagnostic.Length)}\n{diagnostic}";
        var logger = new ListLogger<AnalysisRunner>();
        var runner = Runner(StubEngine(ReportJson, 1, $"dropped\n{tail}"), logger: logger);

        var outcome = await runner.RunAsync(Run(), Source(), Request(), TestContext.Current.CancellationToken);

        Assert.Equal(AnalysisErrorCodes.SourceAuthFailed, outcome.ErrorCode);
        Assert.Equal(
            tail,
            LoggedStandardError(Assert.Single(logger.Warnings, m => m.StartsWith("Query for run", StringComparison.Ordinal))));
    }

    [Fact]
    public async Task A_long_single_line_keeps_its_last_chars_rather_than_nothing()
    {
        // Only the final newline: it ends the line, nothing follows it to start from.
        var logger = new ListLogger<AnalysisRunner>();
        var runner = Runner(StubEngine(ReportJson, 1, new string('a', 5000) + "b\n"), logger: logger);

        await runner.RunAsync(Run(), Source(), Request(), TestContext.Current.CancellationToken);

        Assert.Equal(
            new string('a', 4094) + "b\n",
            LoggedStandardError(Assert.Single(logger.Warnings, m => m.StartsWith("Query for run", StringComparison.Ordinal))));
    }

    // "Query for run {RunId} exited {ExitCode} as {ErrorCode}: " comes first, and no code holds a colon.
    private static string LoggedStandardError(string message)
    {
        return message[(message.IndexOf(": ", StringComparison.Ordinal) + 2)..];
    }

    [Fact]
    public async Task A_query_that_dies_without_a_word_still_leaves_a_line_in_the_log()
    {
        var logger = new ListLogger<AnalysisRunner>();
        var runner = Runner(StubEngine(ReportJson, 1), logger: logger);

        await runner.RunAsync(Run(), Source(), Request(), TestContext.Current.CancellationToken);

        Assert.Contains(
            logger.Warnings,
            message => message.EndsWith("exited 1 as binary_failed: (empty)", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Output_that_is_not_a_report_fails_rather_than_rendering_nothing()
    {
        var runner = Runner(StubEngine("not json at all", 0));

        var outcome = await runner.RunAsync(Run(), Source(), Request(), TestContext.Current.CancellationToken);

        Assert.Equal(AnalysisErrorCodes.BinaryFailed, outcome.ErrorCode);
        Assert.False(File.Exists(runner.ReportPath("run-1")));
    }

    [Fact]
    public async Task A_run_past_the_ceiling_is_killed_and_reported_as_a_timeout()
    {
        var runner = Runner(StubEngine(ReportJson, 0, sleepSeconds: 30), TimeSpan.FromSeconds(1));

        var outcome = await runner.RunAsync(Run(), Source(), Request(), TestContext.Current.CancellationToken);

        Assert.Equal(AnalysisErrorCodes.Timeout, outcome.ErrorCode);
    }

    [Fact]
    public async Task No_engine_binary_is_an_internal_failure_rather_than_a_crash()
    {
        var runner = Runner(null);

        var outcome = await runner.RunAsync(Run(), Source(), Request(), TestContext.Current.CancellationToken);

        Assert.Equal(AnalysisErrorCodes.Internal, outcome.ErrorCode);
    }

    private IOptions<HubOptions> RunnerOptions(string? binaryPath, TimeSpan? timeout = null)
    {
        return Options.Create(new HubOptions
        {
            Analysis = new AnalysisOptions
            {
                EngineBinaryPath = binaryPath,
                ReportDirectory = Path.Combine(_workspace, "reports"),
                Timeout = timeout ?? TimeSpan.FromSeconds(30)
            }
        });
    }

    private AnalysisRunner Runner(
        string? binaryPath,
        TimeSpan? timeout = null,
        CgroupMemory? memory = null,
        ILogger<AnalysisRunner>? logger = null)
    {
        var options = RunnerOptions(binaryPath, timeout);
        return new AnalysisRunner(
            new DaemonClient(new HttpClient(), options),
            // Unprobed, so it reports no --daemon-url: these runs are backend
            // ones, where the flag never applies anyway.
            new EngineProbe(options, NullLogger<EngineProbe>.Instance),
            options,
            logger ?? NullLogger<AnalysisRunner>.Instance,
            memory ?? new CgroupMemory(Path.Combine(_workspace, "no-cgroup")));
    }

    /// <summary>A cgroup v2 directory holding the three files the Hub reads.</summary>
    private CgroupMemory Cgroup(string max, string current, string stat)
    {
        var root = Path.Combine(_workspace, "cgroup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "memory.max"), max + "\n");
        File.WriteAllText(Path.Combine(root, "memory.current"), current + "\n");
        File.WriteAllText(Path.Combine(root, "memory.stat"), stat);
        return new CgroupMemory(root);
    }

    /// <summary>
    ///     A stub perf-sentinel: answers the query subcommand with the given JSON
    ///     and writes an HTML file for `report --output`, which is the two-step
    ///     shape the real binary imposes.
    /// </summary>
    private string StubEngine(
        string reportJson,
        int exitCode,
        string standardError = "",
        int sleepSeconds = 0,
        string help = "")
    {
        return new FakeEngine
        {
            Help = help,
            Output = reportJson,
            Error = standardError,
            ExitCode = exitCode,
            SleepSeconds = sleepSeconds
        }.WriteTo(Path.Combine(_workspace, "perf-sentinel"));
    }

    private static AnalysisRun Run()
    {
        return new AnalysisRun(
            "run-1", AnalysisStatuses.Running, "target", "Target", "production",
            SourceKinds.Tempo, "{}", "operator@example.internal", Now, Now, null, null, null, null, null);
    }

    private static SourceOptions Source()
    {
        return new SourceOptions
        {
            Id = "target",
            Name = "Target",
            Environment = "production",
            Kind = SourceKinds.Tempo,
            BaseUrl = new Uri("http://tempo.example:3200")
        };
    }

    private static AnalysisRequest Request()
    {
        using var document = JsonDocument.Parse("""{"service":"orders","lookback":"1h"}""");
        return AnalysisRequest.TryParse(document.RootElement, Source(), new AnalysisOptions(), Now, out _)!;
    }

    private sealed class OutOfMemoryHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            throw new OutOfMemoryException();
        }
    }
}
