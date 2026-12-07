using System.Globalization;

namespace PerfSentinelHub.Recaps;

/// <summary>
///     One ledger's day as the CO2 estimate reads it: the extra I/O and the day's grams per avoidable I/O,
///     at the central tier and at the low and high bounds, with the energy models the engine priced it with.
///     The bounds and models are null on a day from an engine before 0.51.0.
/// </summary>
public sealed record CarbonDay(
    string SourceId,
    string LedgerId,
    int Day,
    long ExtraIoOps,
    double? AvoidableGco2,
    long? AvoidableIoOps,
    double? AvoidableGco2Low = null,
    double? AvoidableGco2High = null,
    IReadOnlyList<string>? EnergyModels = null);

/// <summary>
///     The estimate, with the sources and the distinct days whose extra I/O it could not price, its rounded
///     range and basis when every priced day carries them, and the unrounded central grams.
/// </summary>
public sealed record Co2Estimate(
    double? Grams,
    int SourcesWithoutCoefficient,
    string? MissingReason,
    int DaysWithoutCoefficient = 0,
    double? LowGrams = null,
    double? HighGrams = null,
    string? Basis = null,
    double? RawGrams = null);

public static class RecapCo2
{
    public const string ProxyBasis = "proxy";
    public const string MixedBasis = "mixed";

    /// <summary>
    ///     A partial minimum: the extra I/O of each day priced at that day's own coefficient,
    ///     the days without one left out and counted, by source and by day. Never extrapolated.
    /// </summary>
    public static Co2Estimate Estimate(IReadOnlyList<CarbonDay> rows)
    {
        var counted = rows.Where(row => row.ExtraIoOps > 0).ToList();
        if (counted.Count == 0)
            return new Co2Estimate(null, 0, "no_avoidable_io");

        var priced = counted.Where(HasCoefficient).ToList();
        var unpriced = counted.Where(row => !HasCoefficient(row)).ToList();
        var without = unpriced.Select(row => row.SourceId).Distinct().Count();
        var days = unpriced.Select(row => row.Day).Distinct().Count();
        if (priced.Count == 0)
            return new Co2Estimate(null, without, "no_coefficient", days);

        var grams = priced.Sum(row => row.ExtraIoOps * row.AvoidableGco2!.Value / row.AvoidableIoOps!.Value);
        var bounds = Bounds(priced);
        return new Co2Estimate(Magnitude(grams), without, null, days,
            bounds is { } low ? Magnitude(low.Low) : null, bounds is { } high ? Magnitude(high.High) : null,
            BasisOf(priced), grams);
    }

    /// <summary>
    ///     The unrounded sums of each day's extra I/O priced at its own low and high coefficients. Null when no
    ///     day has extra I/O, or when one of them lacks a bound: a range over part of the days is no range.
    /// </summary>
    public static (double Low, double High)? Bounds(IReadOnlyList<CarbonDay> rows)
    {
        var counted = rows.Where(row => row.ExtraIoOps > 0).ToList();
        if (counted.Count == 0 || counted.Any(row =>
                row is not { AvoidableGco2Low: not null, AvoidableGco2High: not null, AvoidableIoOps: > 0 }))
            return null;
        return (counted.Sum(row => row.ExtraIoOps * row.AvoidableGco2Low!.Value / row.AvoidableIoOps!.Value),
            counted.Sum(row => row.ExtraIoOps * row.AvoidableGco2High!.Value / row.AvoidableIoOps!.Value));
    }

    /// <summary>
    ///     Proxy when every day with extra I/O was priced by an uncalibrated I/O proxy, whatever its version;
    ///     mixed when they carry at least two other models between them; null when a day has no models.
    /// </summary>
    public static string? BasisOf(IReadOnlyList<CarbonDay> rows)
    {
        var counted = rows.Where(row => row.ExtraIoOps > 0).ToList();
        if (counted.Count == 0 || counted.Any(row => row.EnergyModels is not { Count: > 0 }))
            return null;
        var models = counted.SelectMany(row => row.EnergyModels!).ToHashSet(StringComparer.Ordinal);
        if (models.All(model => model.StartsWith("io_proxy_", StringComparison.Ordinal) &&
                                !model.Contains("+cal", StringComparison.Ordinal)))
            return ProxyBasis;
        return models.Count >= 2 ? MixedBasis : null;
    }

    /// <summary>
    ///     A share card's partial minimum: the extra I/O of each day priced at its low-tier coefficient,
    ///     unrounded, since the card floors it to micrograms. Null when no day is priced.
    /// </summary>
    public static double? LowGrams(IReadOnlyList<CarbonDay> rows)
    {
        var priced = rows.Where(row => row is { ExtraIoOps: > 0, AvoidableGco2Low: not null, AvoidableIoOps: > 0 })
            .ToList();
        return priced.Count == 0
            ? null
            : priced.Sum(row => row.ExtraIoOps * row.AvoidableGco2Low!.Value / row.AvoidableIoOps!.Value);
    }

    /// <summary>One significant figure; zero stays zero.</summary>
    public static double Magnitude(double grams)
    {
        return double.Parse(grams.ToString("E0", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
    }

    private static bool HasCoefficient(CarbonDay row)
    {
        return row.AvoidableGco2 is not null && row.AvoidableIoOps > 0;
    }
}
