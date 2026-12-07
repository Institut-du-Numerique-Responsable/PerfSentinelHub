using System.Globalization;
using System.Text;
using Microsoft.Extensions.Options;
using PerfSentinelHub.Configuration;

namespace PerfSentinelHub.Analysis;

/// <summary>
///     Reads the version of the perf-sentinel binary the Hub runs, and whether it
///     takes `--daemon-url`, once, at startup and before the listener opens. A
///     missing or unusable binary leaves the version null and the Hub starts
///     anyway: collection and the read API do not depend on it.
/// </summary>
public sealed partial class EngineProbe(
    IOptions<HubOptions> options,
    ILogger<EngineProbe> logger,
    CgroupMemory? memory = null,
    Func<string, string?>? environment = null) : IHostedService
{
    // A `--version` line is a dozen bytes. Anything beyond this is not one,
    // and reading to the end would let a wrong binary size the buffer.
    private const int MaxOutputBytes = 1024;

    // `report --help` is clap's own page, around 8 KiB on the engine this Hub
    // embeds. Generous enough for a longer one, still a bounded read.
    private const int MaxHelpBytes = 64 * 1024;

    // Declared inside `#[cfg(feature = "daemon")]` in the engine, so a binary
    // built without that feature does not ignore the flag, it refuses to parse
    // it at all and renders nothing.
    private const string DaemonUrlFlag = "--daemon-url";
    private const string HubRelayFlag = "--hub-relay";
    private const long Mebibyte = 1024 * 1024;
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(5);

    // card.json's equivalence_country, which an older engine refuses as an unknown key.
    private static readonly Version CardCountrySince = new(0, 40, 0);

    // Card format 2: figures.co2_high_ug, which an older engine refuses as an unknown key.
    private static readonly Version CardRangeSince = new(0, 51, 0);

    private readonly AnalysisOptions _analysis = options.Value.Analysis;
    private readonly CgroupMemory _memory = memory ?? CgroupMemory.Container;

    /// <summary>Null until probed, and null forever if the probe failed.</summary>
    public string? Version { get; private set; }

    /// <summary>
    ///     Whether this binary's `report` accepts `--daemon-url`, which is what
    ///     makes a daemon's report live rather than a photograph. False until
    ///     probed, and false whenever the probe could not answer: the cost of
    ///     being wrong that way is a static report, where being wrong the other
    ///     way is a run that renders nothing.
    /// </summary>
    public bool SupportsDaemonUrl { get; private set; }

    /// <summary>
    ///     Whether `report` accepts `--hub-relay` (0.31.0 and later): the report then
    ///     acks through this Hub's relay, at its own origin, in the reader's name.
    ///     False until probed, and whenever the probe could not answer.
    /// </summary>
    public bool SupportsHubRelay { get; private set; }

    /// <summary>
    ///     Whether the binary has `disclose-pdf` (0.31.0 and later, `pdf` feature): its
    ///     own `--help` exits 0. Without it a disclosure is stored unrendered, "not
    ///     checked here", and rendered again once the engine is upgraded.
    /// </summary>
    public bool SupportsDisclosePdf { get; private set; }

    /// <summary>
    ///     Whether the binary has `card`: its `card render --help` exits 0. Without it the Hub
    ///     renders no share card. False until probed, and whenever the probe could not answer.
    /// </summary>
    public bool SupportsCard { get; private set; }

    /// <summary>
    ///     Whether the configured memory cap reaches the engine: one is set and this binary reads
    ///     it. An engine before 0.43.2 refuses the flag, so it runs uncapped rather than not at all.
    /// </summary>
    public bool MemoryLimitApplies => _analysis.EngineMemoryLimitMiB > 0 &&
                                      DetectionOverrides.ReadsMemoryLimit(Version);

    /// <summary>
    ///     The global flag to put before the subcommand of every run, empty when it does not apply.
    ///     Not for the probe: it runs before the version is known.
    /// </summary>
    public string[] MemoryLimitArguments =>
        MemoryLimitApplies
            ? ["--memory-limit-mib", _analysis.EngineMemoryLimitMiB.ToString(CultureInfo.InvariantCulture)]
            : [];

    public bool SupportsCardCountry => DetectionOverrides.ParseEngineVersion(Version) is { } engine &&
                                       engine >= CardCountrySince;

    public bool SupportsCardRange => DetectionOverrides.ParseEngineVersion(Version) is { } engine &&
                                     engine >= CardRangeSince;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (_analysis.EngineBinaryPath is not { } path)
        {
            LogNoBinaryConfigured(logger);
            return;
        }


        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ProbeTimeout);
        try
        {
            // Concurrent, and not one after the other: the deadline below is one
            // budget for the pair, so a slow `--version` would otherwise eat the
            // help probe's share of it and every daemon report would quietly
            // render static. WhenAll observes both even when the first faults.
            var version = RunVersionAsync(path, _analysis.ReportDirectory, timeout.Token);
            var help = ReadReportHelpAsync(path, _analysis.ReportDirectory, timeout.Token);
            var disclosePdf = EngineProcess.RunAsync(
                path, ["disclose-pdf", "--help"], MaxHelpBytes, _analysis.ReportDirectory, timeout.Token);
            var card = EngineProcess.RunAsync(
                path, ["card", "render", "--help"], MaxHelpBytes, _analysis.ReportDirectory, timeout.Token);
            await Task.WhenAll(version, help, disclosePdf, card);

            Version = ParseVersion(version.Result);
            if (Version is null)
                LogUnreadableVersion(logger, path);
            else
                LogEngineVersion(logger, Version, path);

            SupportsDaemonUrl = help.Result?.Contains(DaemonUrlFlag, StringComparison.Ordinal) == true;
            SupportsHubRelay = help.Result?.Contains(HubRelayFlag, StringComparison.Ordinal) == true;
            SupportsDisclosePdf = disclosePdf.Result.Succeeded;
            SupportsCard = card.Result.Succeeded;
            if (!SupportsDaemonUrl)
                LogNoDaemonUrl(logger, path);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            LogProbeTimedOut(logger, path);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogProbeFailed(logger, exception, path);
        }

        // After the probe whatever its outcome: a binary that did not answer leaves the
        // version unknown, and the cap is withheld from it just the same.
        if (_analysis.EngineMemoryLimitMiB > 0 && !MemoryLimitApplies)
            LogMemoryLimitIgnored(logger, _analysis.EngineMemoryLimitMiB, Version);
        CheckMemoryBudget();
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }

    /// <summary>
    ///     The Hub's heap cap and every worker's engine cap against the container's limit. Said, never
    ///     refused: collection and the read API run whatever the sum, and only an analysis risks the
    ///     limit. Without a heap cap, an applied engine cap or a container limit, nothing is summed.
    /// </summary>
    private void CheckMemoryBudget()
    {
        if (!MemoryLimitApplies || HeapHardLimitBytes() is not { } heap || _memory.LimitBytes() is not { } limit)
            return;
        var engines = (long)_analysis.Workers * _analysis.EngineMemoryLimitMiB * Mebibyte;
        // The margin a run needs free before it starts: without it the heap and the caps fit
        // the limit while every run is refused hub_memory_low.
        var headroom = _analysis.MinFreeMemoryMiB * Mebibyte;
        if (heap + engines + headroom > limit)
            LogMemoryBudgetExceeded(
                logger, heap / Mebibyte, _analysis.Workers, _analysis.EngineMemoryLimitMiB,
                _analysis.MinFreeMemoryMiB, limit / Mebibyte);
    }

    // Bare hexadecimal digits, the way the NativeAOT runtime reads it: it ignores a value with a
    // 0x prefix (measured on the image) and takes its default, 75% of the limit, not summed here.
    private long? HeapHardLimitBytes()
    {
        return long.TryParse(
                   (environment ?? Environment.GetEnvironmentVariable)("DOTNET_GCHeapHardLimit"),
                   NumberStyles.AllowHexSpecifier,
                   CultureInfo.InvariantCulture,
                   out var bytes) && bytes > 0
            ? bytes
            : null;
    }

    private static async Task<string?> RunVersionAsync(
        string path,
        string workingDirectory,
        CancellationToken cancellationToken)
    {
        var result = await EngineProcess.RunAsync(
            path, ["--version"], MaxOutputBytes, workingDirectory, cancellationToken);
        return result.Succeeded ? Encoding.UTF8.GetString(result.StandardOutput) : null;
    }

    /// <summary>
    ///     Asks the binary itself rather than inferring it from the version: two
    ///     binaries of the same version differ here if they were built with
    ///     different features.
    /// </summary>
    private static async Task<string?> ReadReportHelpAsync(
        string path,
        string workingDirectory,
        CancellationToken cancellationToken)
    {
        var result = await EngineProcess.RunAsync(
            path, ["report", "--help"], MaxHelpBytes, workingDirectory, cancellationToken);
        return result.Succeeded ? Encoding.UTF8.GetString(result.StandardOutput) : null;
    }

    // clap prints `perf-sentinel 0.16.0`. The version is the last token of the
    // first line. It must start with a digit: a pre-release carries letters
    // (0.16.0-rc.1) so letters alone cannot be the test, and without the
    // leading digit the last word of any sentence would pass as a version.
    private static string? ParseVersion(string? output)
    {
        var firstLine = output?.Split('\n', 2)[0].Trim();
        if (string.IsNullOrEmpty(firstLine))
            return null;

        var candidate = firstLine[(firstLine.LastIndexOf(' ') + 1)..];
        return candidate.Length is > 0 and <= 64 &&
               char.IsAsciiDigit(candidate[0]) &&
               candidate.All(character =>
                   char.IsAsciiLetterOrDigit(character) || character is '.' or '-' or '+')
            ? candidate
            : null;
    }

    [LoggerMessage(1400, LogLevel.Information,
        "No Hub:Analysis:EngineBinaryPath configured, analysis runs are unavailable.")]
    private static partial void LogNoBinaryConfigured(ILogger logger);

    [LoggerMessage(1401, LogLevel.Information, "Engine version {Version} from {Path}.")]
    private static partial void LogEngineVersion(ILogger logger, string version, string path);

    [LoggerMessage(1402, LogLevel.Warning, "Engine binary {Path} did not report a usable version.")]
    private static partial void LogUnreadableVersion(ILogger logger, string path);

    [LoggerMessage(1403, LogLevel.Warning, "Engine binary {Path} did not answer within the probe timeout.")]
    private static partial void LogProbeTimedOut(ILogger logger, string path);

    [LoggerMessage(1404, LogLevel.Warning, "Engine binary {Path} could not be run.")]
    private static partial void LogProbeFailed(ILogger logger, Exception exception, string path);

    // What was observed, not what was concluded: a help page that could not be
    // read is not proof the flag is missing, and an operator wondering why
    // their reports are static needs the difference.
    [LoggerMessage(1405, LogLevel.Information,
        "No --daemon-url in `report --help` from {Path}, so daemon reports render static.")]
    private static partial void LogNoDaemonUrl(ILogger logger, string path);

    [LoggerMessage(1406, LogLevel.Warning,
        "Hub:Analysis:EngineMemoryLimitMiB is {LimitMib} MiB but --memory-limit-mib needs engine 0.43.2 or later, "
        + "and the version read from the binary is '{Version}', so engine runs are not capped.")]
    private static partial void LogMemoryLimitIgnored(ILogger logger, int limitMib, string? version);

    [LoggerMessage(1407, LogLevel.Warning,
        "The Hub's heap of {HeapMib} MiB, {Workers} runs of {EngineMib} MiB and {HeadroomMib} MiB of "
        + "Hub:Analysis:MinFreeMemoryMiB exceed the container's {LimitMib} MiB: an analysis can get the Hub "
        + "OOM-killed or be refused. Lower Hub:Analysis:Workers or Hub:Analysis:EngineMemoryLimitMiB, or raise "
        + "the memory limit.")]
    private static partial void LogMemoryBudgetExceeded(
        ILogger logger,
        long heapMib,
        int workers,
        int engineMib,
        int headroomMib,
        long limitMib);
}
