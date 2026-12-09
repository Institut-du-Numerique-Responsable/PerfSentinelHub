namespace PerfSentinelHub.Recaps;

public static class Wilson
{
    /// <summary>
    ///     The Wilson score interval of a proportion, 95 percent by default. An empty sample says
    ///     nothing, so it spans 0 to 1. Successes outside 0 to n throw.
    /// </summary>
    public static (double Low, double High) Interval(long successes, long n, double z = 1.959964)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(successes);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(successes, n);
        if (n == 0) return (0, 1);

        // Wilson (1927); Brown, Cai and DasGupta (2001, p. 115) recommend it for n <= 40.
        var p = (double)successes / n;
        var z2 = z * z;
        var scale = 1 + z2 / n;
        var centre = (p + z2 / (2 * n)) / scale;
        var half = z * Math.Sqrt(p * (1 - p) / n + z2 / (4.0 * n * n)) / scale;
        return (Math.Max(0, centre - half), Math.Min(1, centre + half));
    }
}
