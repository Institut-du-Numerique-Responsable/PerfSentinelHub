using System.Globalization;
using System.Text;
using PerfSentinelHub.Configuration;
using PerfSentinelHub.Localization;
using PerfSentinelHub.Recaps;

namespace PerfSentinelHub.Jira;

/// <summary>
///     What a ticket says again about the finding it resumes: the previous key (null for a fix done in the Hub
///     with no ticket to relate to), the day it was done, the detections since.
/// </summary>
public sealed record JiraResumeFacts(string? PreviousKey, int DoneDay, int DetectionsSince);

/// <summary>
///     Everything a ticket says, as the engine and the Hub's labels gave it. <c>Co2</c> is the finding's
///     estimate, with its range and basis (null when there is none) and <c>Language</c> is en or fr.
/// </summary>
public sealed record JiraTicketFacts(
    string FindingType,
    string Service,
    string? ServiceLabel,
    string? Endpoint,
    string? EndpointLabel,
    string? Template,
    long ExtraIoOps,
    Co2Estimate? Co2,
    string? Suggestion,
    string? SuggestedFix,
    string? CodeLocation,
    string Signature,
    Uri? HubLink,
    string TakenBy,
    JiraResumeFacts? Resume,
    string Language);

/// <summary>
///     The words of a ticket and of the comments the Hub posts on it, as <see cref="JiraText" />. The finding types
///     and the carbon figure come from the recap's own texts, so a ticket never reads differently from the recap.
///     A value the engine or a person wrote is always placed last when a text is filled, so a placeholder
///     it happens to contain is never filled in.
/// </summary>
public static class JiraTicketWriter
{
    private const int SummaryMax = 255;
    private const int TemplateMax = 120;
    private const int TypeMax = 60;
    private const string Ellipsis = "\u2026";
    private static readonly DateOnly Epoch = new(1970, 1, 1);

    /// <summary>The endpoint (else the service), the template or target, then the type, on one line.</summary>
    public static string Summary(JiraTicketFacts facts)
    {
        var lang = HubLang.Normalize(facts.Language);
        var suffix = " (" + Cut(Flatten(RecapText.Type(facts.FindingType, lang)), TypeMax) + ")";
        var place = Flatten(string.IsNullOrWhiteSpace(facts.Endpoint) ? facts.Service : facts.Endpoint);
        var target = Cut(Flatten(facts.Template), TemplateMax);
        var head = target.Length == 0 ? place : place + HubText.Get(lang, "jira.ticket.sep") + target;
        return Cut(head, SummaryMax - suffix.Length) + suffix;
    }

    public static JiraText Description(JiraTicketFacts facts)
    {
        var lang = HubLang.Normalize(facts.Language);
        var blocks = new List<IJiraBlock>
        {
            Line(Label(lang, "service"), new JiraSpan(Named(facts.Service, facts.ServiceLabel)))
        };
        if (!string.IsNullOrWhiteSpace(facts.Endpoint))
            blocks.Add(Line(Label(lang, "endpoint"), new JiraSpan(Named(facts.Endpoint, facts.EndpointLabel))));
        if (!string.IsNullOrWhiteSpace(facts.Template))
        {
            blocks.Add(Line(Label(lang, "template")));
            blocks.Add(new JiraCode(facts.Template));
        }

        blocks.Add(Line(
            HubText.Get(lang, "jira.ticket.volume", ("label", RecapText.Labels(RecapViewNames.Tech, lang).Io)),
            new JiraSpan(RecapText.Number(facts.ExtraIoOps, lang))));
        if (facts.Co2 is { Grams: { } grams } co2 && double.IsFinite(grams) && grams > 0)
            blocks.Add(Line(Label(lang, "co2"), new JiraSpan(Carbon(co2, lang))));
        AddText(blocks, Label(lang, "suggestion"), facts.Suggestion);
        AddText(blocks, Label(lang, "fix"), facts.SuggestedFix);
        AddText(blocks, Label(lang, "location"), facts.CodeLocation, true);
        blocks.Add(Line(Label(lang, "signature"), new JiraSpan(facts.Signature, true)));
        if (facts.HubLink is not null)
            blocks.Add(HubLink(lang, facts.HubLink));
        blocks.Add(Paragraph(HubText.Get(lang, "jira.ticket.taken_by", ("by", facts.TakenBy))));
        if (facts.Resume is { } resume)
            blocks.Add(Paragraph(Resumed(resume, lang)));
        return new JiraText(blocks);
    }

    /// <summary>
    ///     The comment for a verdict change: <c>confirmed</c>, <c>contradicted</c> or <c>came_back</c>, with the
    ///     day (days since 1970-01-01) of the detection or of the last one, and the detections after the done day.
    /// </summary>
    public static JiraText VerdictComment(string verdict, int day, int detections, Uri? hubLink, string language)
    {
        var lang = HubLang.Normalize(language);
        var when = ("day", Day(day, lang));
        var text = verdict switch
        {
            "confirmed" => HubText.Get(lang, "jira.verdict.confirmed", when),
            "contradicted" => HubText.Get(lang, "jira.verdict.contradicted." + HubLang.Plural(lang, detections), when,
                ("count", detections.ToString(CultureInfo.InvariantCulture))),
            "came_back" => HubText.Get(lang, "jira.verdict.came_back", when),
            _ => throw new ArgumentOutOfRangeException(nameof(verdict), verdict, "This state has no comment.")
        };
        List<IJiraBlock> blocks = [Paragraph(text)];
        if (hubLink is not null)
            blocks.Add(HubLink(lang, hubLink));
        return new JiraText(blocks);
    }

    private static string Label(string lang, string name)
    {
        return HubText.Get(lang, "jira.ticket." + name);
    }

    private static JiraParagraph Paragraph(string text)
    {
        return new JiraParagraph([new JiraSpan(text)]);
    }

    private static JiraParagraph Line(string label, JiraSpan? value = null)
    {
        return new JiraParagraph(value is null ? [new JiraSpan(label)] : [new JiraSpan(label + " "), value]);
    }

    private static void AddText(List<IJiraBlock> blocks, string label, string? value, bool code = false)
    {
        if (!string.IsNullOrWhiteSpace(value))
            blocks.Add(Line(label, new JiraSpan(value, code)));
    }

    private static JiraParagraph HubLink(string lang, Uri link)
    {
        return new JiraParagraph([new JiraSpan(Label(lang, "hub_link"), Link: link)]);
    }

    private static string Named(string value, string? label)
    {
        return string.IsNullOrWhiteSpace(label) ? value : value + " (" + label + ")";
    }

    // The recap's own sentence, already rounded by the estimate: "at least" and the missing sources, the range and its basis.
    private static string Carbon(Co2Estimate co2, string lang)
    {
        return RecapText.Co2(co2.Grams, co2.SourcesWithoutCoefficient, co2.MissingReason, RecapViewNames.Tech, lang,
            co2.DaysWithoutCoefficient, new Co2Range(co2.LowGrams, co2.HighGrams, co2.Basis));
    }

    private static string Resumed(JiraResumeFacts resume, string lang)
    {
        var count = ("count", resume.DetectionsSince.ToString(CultureInfo.InvariantCulture));
        var day = ("day", Day(resume.DoneDay, lang));
        var plural = HubLang.Plural(lang, resume.DetectionsSince);
        return resume.PreviousKey is { } key
            ? HubText.Get(lang, "jira.ticket.resume." + plural, day, count, ("key", key))
            : HubText.Get(lang, "jira.ticket.resume_hub." + plural, day, count);
    }

    private static string Day(int sinceEpoch, string lang)
    {
        return RecapText.Day(Epoch.AddDays(sinceEpoch).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), lang);
    }

    // One line: whitespace runs become one space and any other control character goes.
    private static string Flatten(string? text)
    {
        var flat = new StringBuilder(text?.Length ?? 0);
        foreach (var c in text ?? "")
            if (char.IsWhiteSpace(c))
            {
                if (flat.Length > 0 && flat[^1] != ' ')
                    flat.Append(' ');
            }
            else if (!char.IsControl(c))
            {
                flat.Append(c);
            }

        return flat.ToString().TrimEnd();
    }

    private static string Cut(string text, int max)
    {
        if (text.Length <= max)
            return text;
        var end = max - 1;
        if (char.IsHighSurrogate(text[end - 1]))
            end--;
        return text[..end].TrimEnd() + Ellipsis;
    }
}
