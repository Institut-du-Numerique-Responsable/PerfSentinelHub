using System.Globalization;
using PerfSentinelHub.Access;
using PerfSentinelHub.Api;
using PerfSentinelHub.Configuration;
using PerfSentinelHub.Recaps;
using PerfSentinelHub.Storage;

namespace PerfSentinelHub.Jira;

/// <summary>
///     What a ticket says about a finding, read from the Hub's store as the caller sees it: the copies they read,
///     the labels the Hub holds, and for the volume and the carbon the seven UTC days up to today, that day still
///     open, the length of the recap's default week, whenever the finding was last seen.
/// </summary>
public static class JiraFacts
{
    private const long DayMs = 86_400_000;
    private const int PeriodDays = 7;

    /// <summary>The facts of the finding, null when the caller reads no copy of it.</summary>
    // The finding, who reads it and as whom, the resume and the clock, each its own part of the ticket.
#pragma warning disable S107
    public static async Task<JiraTicketFacts?> ReadAsync(
        HubDatabase database,
        HubOptions options,
        string signature,
        AccessScope? reads,
        string takenBy,
        JiraResumeFacts? resume,
        long nowMs,
        CancellationToken cancellationToken)
#pragma warning restore S107
    {
        var stored = (await database.QueryFindingsAsync(
            new FindingQuery(null, null, null, 1, Signature: signature, Access: reads), cancellationToken)).SingleOrDefault();
        if (stored is null)
            return null;

        // A windowed read leaves out a finding the window did not see, so it only gives the volume. The window
        // starts at midnight UTC, so its day bounds hold seven days, today included.
        var fromMs = (nowMs / DayMs - PeriodDays + 1) * DayMs;
        var windowed = (await database.QueryFindingsAsync(
            new FindingQuery(null, null, null, 1, FromMs: fromMs, ToMs: nowMs, Signature: signature, Access: reads),
            cancellationToken)).SingleOrDefault();
        var finding = RecapEnvelope.Read(stored);
        var endpointLabels = await database.ReadEndpointLabelsAsync([(finding.Service, finding.Endpoint)],
            cancellationToken);
        var serviceLabels = await database.ReadServiceLabelsAsync([finding.Service], cancellationToken);
        var carbon = await database.ReadCarbonDaysAsync([signature], finding.SourceIds,
            (int)(fromMs / DayMs), (int)(nowMs / DayMs), cancellationToken);
        return new JiraTicketFacts(
            finding.FindingType,
            finding.Service,
            serviceLabels.GetValueOrDefault(finding.Service),
            finding.Endpoint,
            endpointLabels.GetValueOrDefault((finding.Service, finding.Endpoint)),
            finding.Template,
            windowed?.Volume?.AvoidableIoOps ?? 0,
            RecapCo2.Estimate([.. carbon.Select(row => row.Day)]),
            finding.Suggestion,
            finding.SuggestedFix?.Recommendation,
            Location(finding.CodeLocation),
            signature,
            HubLink(options.RecapPublicUrl, finding.Service),
            takenBy,
            resume,
            options.Jira!.Language);
    }

    // file:line (function), each part when the engine gave it.
    private static string? Location(RecapCodeLocation? location)
    {
        if (location is null)
            return null;
        var place = location is { Lineno: { } line, Filepath: not null }
            ? location.Filepath + ":" + line.ToString(CultureInfo.InvariantCulture)
            : location.Filepath;
        var text = string.Join(" ", new[] { place, location.Function is null ? null : "(" + location.Function + ")" }
            .Where(part => part is not null));
        return text.Length == 0 ? null : text;
    }

    // The Hub has no page per finding: the link opens the recap of the finding's service.
    internal static Uri? HubLink(Uri? publicUrl, string service)
    {
        return publicUrl is null ? null : new Uri(publicUrl, "#/recap?service=" + Uri.EscapeDataString(service));
    }
}
