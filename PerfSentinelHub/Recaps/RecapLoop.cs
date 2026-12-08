using Microsoft.Extensions.Options;
using PerfSentinelHub.Configuration;

namespace PerfSentinelHub.Recaps;

/// <summary>Generates the scheduled recaps, then sends what is due, every 15 seconds while a subscription is declared.</summary>
public sealed partial class RecapLoop(
    RecapGenerator generator,
    RecapDeliveryWorker deliveries,
    IOptions<HubOptions> options,
    TimeProvider timeProvider,
    ILogger<RecapLoop> logger) : BackgroundService
{
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(15);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (options.Value.Recaps.MovementThreshold is not null)
            LogMovementThresholdIgnored(logger);
        if (options.Value.Recaps.Subscriptions.Count == 0)
            return;
        using var timer = new PeriodicTimer(Tick, timeProvider);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
                try
                {
                    await generator.RunOnceAsync(stoppingToken);
                    await deliveries.RunOnceAsync(stoppingToken);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    LogPassFailed(logger, exception);
                }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Stopping: the next start generates what is still missing.
        }
    }

    [LoggerMessage(2505, LogLevel.Warning, "A recap pass failed; the next one retries.")]
    private static partial void LogPassFailed(ILogger logger, Exception exception);

    [LoggerMessage(2509, LogLevel.Warning,
        "Hub:Recaps:MovementThreshold is deprecated and ignored: recap trends read a statistical test.")]
    private static partial void LogMovementThresholdIgnored(ILogger logger);
}
