using Microsoft.Extensions.Options;
using PerfSentinelHub.Configuration;

namespace PerfSentinelHub.Jira;

/// <summary>
///     Runs a <see cref="JiraSyncPass" /> at start and every <c>Hub:Jira:PollInterval</c>. Registered with
///     Jira configured only.
/// </summary>
public sealed partial class JiraSyncWorker(
    JiraSyncPass pass,
    IOptions<HubOptions> options,
    TimeProvider timeProvider,
    ILogger<JiraSyncWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await RunOnceAsync(stoppingToken);
            using var timer = new PeriodicTimer(options.Value.Jira!.PollInterval, timeProvider);
            while (await timer.WaitForNextTickAsync(stoppingToken))
                await RunOnceAsync(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The host is stopping: the loop ends without a failure.
        }
    }

    private async Task RunOnceAsync(CancellationToken stoppingToken)
    {
        try
        {
            await pass.RunAsync(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            // Not fatal: the next pass reads every ticket again.
            LogPassFailed(logger, exception);
        }
    }

    [LoggerMessage(2703, LogLevel.Error, "A Jira sync pass failed; the next one retries.")]
    private static partial void LogPassFailed(ILogger logger, Exception exception);
}
