namespace PerfSentinelHub.Collection;

public static class Backoff
{
    // The first retry after a failed poll, doubled at each failure up to the cap, then ±20 % jitter.
    private const double FirstDelayMs = 1_000d;
    private const double MaxDelayMs = 300_000d;

    public static TimeSpan Delay(int failures, double sample)
    {
        var exponent = Math.Min(Math.Max(0, failures - 1), 9);
        var baseMs = Math.Min(MaxDelayMs, FirstDelayMs * Math.Pow(2, exponent));
        var jitter = 0.8d + 0.4d * Math.Clamp(sample, 0d, 1d);
        return TimeSpan.FromMilliseconds(Math.Round(baseMs * jitter));
    }
}
