namespace PerfSentinelHub.Collection;

/// <summary>
///     Why an ack was taken, as the engine writes it from 0.52.0. The hyphenated false-positive
///     only comes from hand-written or CLI input: the daemon's /api/acks always writes false_positive.
/// </summary>
public static class AckKinds
{
    public const string FalsePositive = "false_positive";
    public const string Intentional = "intentional";
    public const string Other = "other";

    private const string HyphenatedFalsePositive = "false-positive";

    public static bool IsKnown(string? kind)
    {
        return kind is FalsePositive or Intentional or Other;
    }

    /// <summary>The kind in the engine's form, or null for one this Hub does not know: the ack stays untyped.</summary>
    public static string? Normalize(string? kind)
    {
        if (kind == HyphenatedFalsePositive)
            return FalsePositive;
        return IsKnown(kind) ? kind : null;
    }
}
