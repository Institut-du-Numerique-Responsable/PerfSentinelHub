using System.Runtime.CompilerServices;

namespace PerfSentinelHub.Recaps;

/// <summary>
///     The comparison of two detection rates. Ratio is null when nothing was detected before, since
///     the rate it would divide by is zero. CiHigh is null when the interval has no upper end.
///     EnoughData is false while the sample is too small for the test to ever reach alpha.
/// </summary>
public sealed record RateRatioResult(double? Ratio, double? CiLow, double? CiHigh, double PValue, bool EnoughData);

public static class RateRatio
{
    private const int Halvings = 64;
    private const double TailEpsilon = 1e-16;
    private const int LogFactorialTableSize = 1024;

    private static readonly double[] LogFactorials = BuildLogFactorials();

    /// <summary>
    ///     Compares the rate of the current period with the one before it, given a count and an
    ///     exposure (traces analyzed, or any denominator) for each. The test is the exact
    ///     conditional one: given the total, the current count is binomial, so the p-value is
    ///     the central one and the interval is the matching Clopper-Pearson interval mapped back
    ///     to a ratio, which is what poisson.exact does in Fay 2010. A dispersion above 1
    ///     widens the interval on the log scale by its square root and never narrows it; the
    ///     p-value is the exact one and is not adjusted. A dispersion below 1 counts as 1.
    /// </summary>
    public static RateRatioResult Compare(
        long kPrev, double tPrev, long kCur, double tCur, double alpha = 0.05, double dispersion = 1.0)
    {
        Validate(kPrev, tPrev, kCur, tCur, alpha, dispersion);
        var n = checked(kPrev + kCur);
        if (n == 0) return new RateRatioResult(null, null, null, 1.0, false);

        var theta0 = 1 / (1 + tPrev / tCur); // not tCur / (tPrev + tCur), whose sum overflows
        var (low, high) = ExactInterval(kCur, n, tPrev, tCur, alpha);
        if (dispersion > 1) (low, high) = Widen(low, high, Center(kPrev, tPrev, kCur, tCur), dispersion);

        var pValue = Math.Min(1, 2 * Math.Min(Upper(kCur, n, theta0), Lower(kCur, n, theta0)));
        double? ratio = kPrev == 0 ? null : kCur / tCur / (kPrev / tPrev);
        return new RateRatioResult(ratio, low, high, pValue, EnoughData(n, theta0, alpha));
    }

    /// <summary>
    ///     The quasi-Poisson overdispersion of the daily counts of two periods: Pearson's chi-square
    ///     of every day against the rate of its own period, per degree of freedom. It is never below
    ///     1, so passed to Compare it only widens the interval. Days with no expected detection
    ///     (no exposure, or a period that detected nothing) are left out, and a period that
    ///     detected something and has at least one day with exposure costs one degree of freedom
    ///     for its rate; with no degree of freedom left the answer is 1.
    /// </summary>
    public static double Dispersion(IReadOnlyList<DayCount> previous, IReadOnlyList<DayCount> current)
    {
        var (chiPrev, daysPrev, ratesPrev) = Pearson(previous);
        var (chiCur, daysCur, ratesCur) = Pearson(current);
        var degrees = daysPrev + daysCur - ratesPrev - ratesCur;
        return degrees < 1 ? 1 : Math.Max(1, (chiPrev + chiCur) / degrees);
    }

    // The chi-square of a period's days against the period's own rate, the days it was computed on,
    // and 1 when the period has a rate estimated on at least one day.
    private static (double ChiSquare, int Days, int Rates) Pearson(IReadOnlyList<DayCount> days)
    {
        long count = 0;
        double exposure = 0;
        foreach (var day in days)
        {
            count += day.Count;
            exposure += day.Exposure;
        }

        if (count <= 0) return (0, 0, 0);

        var rate = count / exposure;
        double chiSquare = 0;
        var kept = 0;
        foreach (var day in days)
        {
            var expected = day.Exposure * rate;
            if (!(expected > 0)) continue;
            var gap = day.Count - expected;
            chiSquare += gap * gap / expected;
            kept++;
        }

        return (chiSquare, kept, kept > 0 ? 1 : 0);
    }

    private static void Validate(long kPrev, double tPrev, long kCur, double tCur, double alpha, double dispersion)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(kPrev);
        ArgumentOutOfRangeException.ThrowIfNegative(kCur);
        RequireExposure(tPrev);
        RequireExposure(tCur);
        if (!(alpha > 0 && alpha < 1))
            throw new ArgumentOutOfRangeException(nameof(alpha), alpha, "The risk must lie strictly between 0 and 1.");
        if (!double.IsFinite(dispersion) || dispersion < 0)
            throw new ArgumentOutOfRangeException(nameof(dispersion), dispersion, "The dispersion must be finite and not negative.");
    }

    private static void RequireExposure(double exposure, [CallerArgumentExpression(nameof(exposure))] string? name = null)
    {
        if (!(double.IsFinite(exposure) && exposure > 0))
            throw new ArgumentOutOfRangeException(name, exposure, "An exposure must be finite and positive.");
    }

    // The Clopper-Pearson bounds of the current share of the total, as rate ratios. A zero current
    // count has a zero floor, and a total made only of current detections has no ceiling.
    private static (double Low, double? High) ExactInterval(long kCur, long n, double tPrev, double tCur, double alpha)
    {
        var halfAlpha = alpha / 2;
        var low = kCur == 0 ? 0 : RatioOf(Bisect(theta => Upper(kCur, n, theta) < halfAlpha), tPrev, tCur);
        if (kCur == n) return (low, null);

        var thetaHigh = Bisect(theta => Lower(kCur, n, theta) > halfAlpha);
        return (low, thetaHigh >= 1 ? null : RatioOf(thetaHigh, tPrev, tCur));
    }

    private static double RatioOf(double theta, double tPrev, double tCur)
    {
        return tPrev / tCur * (theta / (1 - theta));
    }

    // The root of a monotone function of theta: rootAbove tells whether it lies above the probe.
    private static double Bisect(Func<double, bool> rootAbove)
    {
        double lo = 0, hi = 1;
        for (var i = 0; i < Halvings; i++)
        {
            var mid = (lo + hi) / 2;
            if (rootAbove(mid)) lo = mid;
            else hi = mid;
        }

        return (lo + hi) / 2;
    }

    // The log of the observed ratio, or of the ratio on counts plus a half when one period has none.
    private static double Center(long kPrev, double tPrev, long kCur, double tCur)
    {
        var half = kPrev > 0 && kCur > 0 ? 0 : 0.5;
        return Math.Log((kCur + half) / tCur / ((kPrev + half) / tPrev));
    }

    private static (double Low, double? High) Widen(double low, double? high, double center, double dispersion)
    {
        var scale = Math.Sqrt(dispersion);
        var widenedLow = low == 0 ? 0 : Math.Min(low, Math.Exp(center - scale * (center - Math.Log(low))));
        double? widenedHigh = high is { } top ? Math.Max(top, Math.Exp(center + scale * (Math.Log(top) - center))) : null;
        // A dispersion of tens of thousands overflows the exponential: past double, the interval has no upper end.
        return (widenedLow, double.IsFinite(widenedHigh ?? 0) ? widenedHigh : null);
    }

    // The smallest total for which the heavier side of the split can still reach alpha.
    private static bool EnoughData(long n, double theta0, double alpha)
    {
        var heavier = Math.Max(theta0, 1 - theta0);
        return heavier < 1 && n >= Math.Ceiling(Math.Log(alpha / 2) / Math.Log(heavier));
    }

    // P(X <= k) for X ~ Bin(n, theta). A tail is summed term by term only on the side of the mode
    // where its terms shrink, and is the complement of the other tail elsewhere: O(sqrt(n)) terms.
    private static double Lower(long k, long n, double theta)
    {
        if (k < 0) return 0;
        if (k >= n || theta <= 0) return 1;
        if (theta >= 1) return 0;
        return k < Mode(n, theta) ? SumDown(k, n, theta) : Math.Clamp(1 - Upper(k + 1, n, theta), 0, 1);
    }

    // P(X >= k) for X ~ Bin(n, theta).
    private static double Upper(long k, long n, double theta)
    {
        if (k <= 0) return 1;
        if (k > n || theta <= 0) return 0;
        if (theta >= 1) return 1;
        return k > Mode(n, theta) ? SumUp(k, n, theta) : Math.Clamp(1 - Lower(k - 1, n, theta), 0, 1);
    }

    private static long Mode(long n, double theta)
    {
        return (long)Math.Floor((n + 1.0) * theta);
    }

    private static double SumDown(long k, long n, double theta)
    {
        var term = Math.Exp(LogPmf(k, n, theta));
        var sum = term;
        for (var i = k; i > 0 && term > sum * TailEpsilon; i--)
        {
            term *= i * (1 - theta) / ((n - i + 1) * theta);
            sum += term;
        }

        return Math.Min(1, sum);
    }

    private static double SumUp(long k, long n, double theta)
    {
        var term = Math.Exp(LogPmf(k, n, theta));
        var sum = term;
        for (var i = k; i < n && term > sum * TailEpsilon; i++)
        {
            term *= (n - i) * theta / ((i + 1) * (1 - theta));
            sum += term;
        }

        return Math.Min(1, sum);
    }

    private static double LogPmf(long i, long n, double theta)
    {
        return LogFactorial(n) - LogFactorial(i) - LogFactorial(n - i)
               + i * Math.Log(theta) + (n - i) * Math.Log(1 - theta);
    }

    private static double[] BuildLogFactorials()
    {
        var table = new double[LogFactorialTableSize];
        for (var i = 2; i < table.Length; i++) table[i] = table[i - 1] + Math.Log(i);
        return table;
    }

    // Stirling's series past the table, whose error there is far below the double precision.
    private static double LogFactorial(long m)
    {
        if (m < LogFactorialTableSize) return LogFactorials[m];
        var x = (double)m;
        return x * Math.Log(x) - x + 0.5 * Math.Log(2 * Math.PI * x) + 1 / (12 * x) - 1 / (360 * x * x * x);
    }
}
