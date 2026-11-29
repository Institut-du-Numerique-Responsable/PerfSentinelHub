namespace PerfSentinelHub.Recaps;

public static class ActionConfirmation
{
    private const long DayMs = 86_400_000;

    /// <summary>
    ///     The day a verdict counts from: the done day, plus the grace when Jira tracks the action, since a
    ///     ticket goes done before its fix reaches every source.
    /// </summary>
    public static int ReferenceDay(long doneAtMs, bool linked, int graceDays)
    {
        return (int)(doneAtMs / DayMs) + (linked ? graceDays : 0);
    }

    /// <summary>
    ///     Whether a fix marked done held. Only days after the done day count, since the fix
    ///     may have shipped late that day: a clean sealed day with no detection confirms,
    ///     a detection after a clean day means it came back, a detection before one
    ///     contradicts it, and nothing sealed yet leaves it awaiting.
    /// </summary>
    public static string Judge(int doneDay, IEnumerable<int> detectionDays, IEnumerable<int> cleanSealedDays)
    {
        var detected = detectionDays.Where(day => day > doneDay).Order().Select(day => (int?)day).FirstOrDefault();
        var clean = cleanSealedDays.Where(day => day > doneDay).ToList();

        if (detected is not { } first) return clean.Count > 0 ? "confirmed" : "awaiting";
        return clean.Any(day => day < first) ? "came_back" : "contradicted";
    }
}
