using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using PerfSentinelHub.Configuration;
using PerfSentinelHub.Recaps;

namespace PerfSentinelHub.Tests.Recaps;

public sealed class RecapLoopTests
{
    private const string Deprecated =
        "Hub:Recaps:MovementThreshold is deprecated and ignored: recap trends read a statistical test.";

    // With no subscription declared the loop returns before it touches the generator or the worker.
    private static async Task<ListLogger<RecapLoop>> StartedAsync(RecapsOptions recaps)
    {
        var logger = new ListLogger<RecapLoop>();
        using var loop = new RecapLoop(
            null!, null!, Options.Create(new HubOptions { Recaps = recaps }), new FakeTimeProvider(), logger);

        // Since .NET 10 ExecuteAsync runs on the pool: stopping at once could cancel it before its first line.
        await loop.StartAsync(TestContext.Current.CancellationToken);
        await loop.ExecuteTask!;
        return logger;
    }

    [Fact]
    public async Task A_set_movement_threshold_logs_one_warning_at_start()
    {
        var logger = await StartedAsync(new RecapsOptions { MovementThreshold = 0.2 });

        Assert.Equal(Deprecated, Assert.Single(logger.Warnings));
    }

    [Fact]
    public async Task An_unset_movement_threshold_logs_nothing()
    {
        var logger = await StartedAsync(new RecapsOptions());

        Assert.Empty(logger.Warnings);
    }
}
