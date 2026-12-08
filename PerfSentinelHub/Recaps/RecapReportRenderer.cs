using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using PerfSentinelHub.Api;
using PerfSentinelHub.Configuration;
using PerfSentinelHub.Jira;
using PerfSentinelHub.Localization;

namespace PerfSentinelHub.Recaps;

/// <summary>
///     A frozen recap as one self-contained HTML file: no request leaves it, no script reads the Hub, and
///     a reader with no script (a mail preview) still gets the light theme and the times in UTC. The
///     snapshot rides along in a JSON data island; every value shown goes through the HTML encoder.
/// </summary>
public static partial class RecapReportRenderer
{
    internal const string ThemeScript =
        "if(matchMedia('(prefers-color-scheme: dark)').matches)document.documentElement.dataset.theme='dark';";

    // Rewrites each <time> from UTC to the reader's own time and zone, keeping the UTC on hover.
    internal const string TimeScript =
        "document.querySelectorAll('time[datetime]').forEach(function(t){var d=new Date(t.getAttribute('datetime'));" +
        "if(isNaN(d))return;var p={};new Intl.DateTimeFormat('en-GB',{year:'numeric',month:'2-digit',day:'2-digit'," +
        "hour:'2-digit',minute:'2-digit',hour12:false,timeZoneName:'short'}).formatToParts(d).forEach(function(x){p[x.type]=x.value;});" +
        "t.title=t.textContent;t.textContent=p.year+'-'+p.month+'-'+p.day+' '+(p.hour==='24'?'00':p.hour)+':'+p.minute+' '+p.timeZoneName;});";

    // The same rewrite in the French order, day first, as PSL.localTime writes it in French.
    internal const string FrenchTimeScript =
        "document.querySelectorAll('time[datetime]').forEach(function(t){var d=new Date(t.getAttribute('datetime'));" +
        "if(isNaN(d))return;var p={};new Intl.DateTimeFormat('en-GB',{year:'numeric',month:'2-digit',day:'2-digit'," +
        "hour:'2-digit',minute:'2-digit',hour12:false,timeZoneName:'short'}).formatToParts(d).forEach(function(x){p[x.type]=x.value;});" +
        "t.title=t.textContent;t.textContent=p.day+'/'+p.month+'/'+p.year+' '+(p.hour==='24'?'00':p.hour)+':'+p.minute+' '+p.timeZoneName;});";

    private const int FirstPage = 10;
    private const int MovesFirstPage = 5;
    private const string FoldedAt = "<details class=\"more\">";

    private const string SpanEnd = "</span>";
    private const string DivEnd = "</div>";
    private const string SmallStart = "<small>";
    private const string DivEndLine = "</div>\n";
    private const string ParagraphEndLine = "</p>\n";
    private const string CountName = "count";
    private const string InProgress = "in_progress";

    private static readonly Lazy<string> Style = new(() =>
        Resource("recap-tokens.css") + "\n" + Resource("recap-report.css"));

    private static readonly Lazy<string> Policy = new(() => PolicyWith(TimeScript));

    private static readonly Lazy<string> FrenchPolicy = new(() => PolicyWith(FrenchTimeScript));

    public static string ContentSecurityPolicy => Policy.Value;

    /// <summary>The policy of a page in <paramref name="lang" />: each language runs its own time script.</summary>
    public static string ContentSecurityPolicyFor(string lang)
    {
        return lang == HubLang.Fr ? FrenchPolicy.Value : Policy.Value;
    }

    private static string PolicyWith(string timeScript)
    {
        return "default-src 'none'; style-src 'unsafe-inline'; " +
               $"script-src {Hash(ThemeScript)} {Hash(timeScript)}; " +
               "img-src data:; base-uri 'none'; form-action 'none'; frame-ancestors 'self'";
    }

    /// <summary>
    ///     Whether a stored tech snapshot comes from the rate test of trends: one of its priorities or moves
    ///     carries an exposure. Read it before the Management view drops the exposure.
    /// </summary>
    public static bool TrendsTested(RecapSnapshot tech)
    {
        var moves = tech.Movements;
        return tech.Priorities.Any(priority => priority.Exposure is not null) ||
               new[] { moves.New, moves.Gone, moves.Up, moves.Down, moves.CameBack, moves.DoneStillDetected }
                   .Any(list => list.Any(move => move.Exposure is not null));
    }

    /// <summary>
    ///     The HTML of a snapshot. <paramref name="trendsTested" /> is false for a report frozen before the rate
    ///     test of trends, which keeps the help and the hint it had then.
    /// </summary>
    public static byte[] Render(RecapSnapshot snapshot, string lang = HubLang.En, bool trendsTested = true)
    {
        var page = new Page(snapshot, lang, trendsTested);
        var labels = RecapText.Labels(snapshot.View, lang);
        var html = new StringBuilder(32 * 1024);
        html.Append("<!doctype html>\n<html lang=\"").Append(lang)
            .Append("\" data-theme=\"light\">\n<head>\n<meta charset=\"utf-8\">\n")
            .Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n")
            .Append("<title>")
            .Append(E(page.T("recap.page.title", ("period", RecapText.Period(snapshot.Period, lang)))))
            .Append("</title>\n")
            .Append("<style>").Append(Style.Value).Append("</style>\n")
            .Append("<script>").Append(ThemeScript).Append("</script>\n</head>\n<body>\n<main class=\"recap\">\n");
        Header(html, page);
        Tiles(html, page, labels);
        Priorities(html, page);
        Incidents(html, page);
        Moves(html, page, labels);
        Help(html, page);
        Footer(html, page);
        html.Append("</main>\n<script type=\"application/json\" id=\"recap-data\">")
            .Append(JsonSerializer.Serialize(snapshot, HubJsonContext.Default.RecapSnapshot))
            .Append("</script>\n<script>").Append(lang == HubLang.Fr ? FrenchTimeScript : TimeScript)
            .Append("</script>\n</body>\n</html>\n");
        return Encoding.UTF8.GetBytes(html.ToString());
    }

    // ---- the head of the page

    private static void Header(StringBuilder html, Page page)
    {
        var snapshot = page.Snapshot;
        var lang = page.Lang;
        var period = snapshot.Period;
        var previous = snapshot.Previous;
        html.Append("<header>\n").Append(Overline(page.T("recap.overline")))
            .Append("<h1>").Append(E(page.T("recap.title"))).Append("</h1>\n")
            .Append("<p class=\"period\"><span class=\"period-main\">").Append(E(RecapText.Period(period, lang)))
            .Append("</span><span class=\"period-tz\">UTC</span><span class=\"period-prev\">")
            .Append(E(Against(page, "recap.period.compared.", previous))).Append("</span></p>\n");
        Note(html, RecapText.Notes(period.Notes, period.SamplingRate, snapshot.View, lang));
        var previousNotes = RecapText.Notes(previous.Notes, previous.SamplingRate, snapshot.View, lang);
        Note(html, previousNotes.Length > 0 ? page.T("recap.notes.previous", ("notes", previousNotes)) : "");
        Note(html, Scope(page));
        Incomplete(html, page);
        html.Append("</header>\n");
    }

    // "compared with" or "since" the previous period, worded for a day or for a range of days.
    private static string Against(Page page, string prefix, RecapPeriodInfo previous)
    {
        return page.T(prefix + (previous.Kind == "day" ? "day" : "range"),
            ("period", RecapText.Period(previous, page.Lang)));
    }

    private static void Note(StringBuilder html, string text, string css = "notes")
    {
        if (text.Length > 0)
            html.Append("<p class=\"").Append(css).Append("\">").Append(E(text)).Append(ParagraphEndLine);
    }

    // The filters the report was cut with. Management reads values only, a named service by its name:
    // its words stay plain.
    private static string Scope(Page page)
    {
        var filters = page.Snapshot.Filters;
        var excluded = Named(page, "excluded", Joined(null, filters.ExcludedServices));
        var parts = page.Management
            ? new[] { filters.Environment, filters.ServiceLabel ?? Joined(filters.Service, filters.Services), excluded }
                .Where(value => !string.IsNullOrEmpty(value)).Select(value => value!)
            : new[]
            {
                Named(page, "environment", filters.Environment), Named(page, "source", filters.SourceId),
                Named(page, "service", Joined(filters.Service, filters.Services)), excluded,
                Named(page, "grouping", Joined(filters.Grouping, filters.Groupings))
            }.Where(value => value.Length > 0);
        var list = parts.ToList();
        return list.Count > 0 ? page.T("recap.scope", ("parts", string.Join(", ", list))) : "";
    }

    // The one value, or the several named side by side.
    private static string? Joined(string? one, IReadOnlyList<string>? many)
    {
        return many is null ? one : string.Join(", ", many);
    }

    private static string Named(Page page, string name, string? value)
    {
        return value is null ? "" : page.T("recap.scope." + name, ("value", value));
    }

    private static void Incomplete(StringBuilder html, Page page)
    {
        var snapshot = page.Snapshot;
        var reasons = new List<string> { RecapText.Incomplete(snapshot.Period.Incomplete, snapshot.View, page.Lang) };
        if (snapshot.Previous.Incomplete.Count > 0)
            reasons.Add(page.T("recap.incomplete.previous",
                ("reasons", RecapText.Gaps(snapshot.Previous.Incomplete, snapshot.View, page.Lang))));
        reasons.RemoveAll(reason => reason.Length == 0);
        if (reasons.Count == 0)
            return;
        html.Append(
                "<div class=\"banner\" role=\"note\"><svg viewBox=\"0 0 24 24\" fill=\"none\" stroke=\"currentColor\" ")
            .Append("stroke-width=\"2\" stroke-linecap=\"round\" stroke-linejoin=\"round\" aria-hidden=\"true\">")
            .Append("<path d=\"M10.3 3.9 1.9 18a2 2 0 0 0 1.7 3h16.8a2 2 0 0 0 1.7-3L13.7 3.9a2 2 0 0 0-3.4 0z\"/>")
            .Append("<path d=\"M12 9v4M12 17h.01\"/></svg><p>")
            .Append(E(page.T("recap.banner", ("reasons", string.Join(page.T("recap.banner.join"), reasons)))))
            .Append("</p></div>\n");
    }

    // ---- the four tiles

    private static void Tiles(StringBuilder html, Page page, (string Io, string Findings, string Moved) labels)
    {
        var snapshot = page.Snapshot;
        var tiles = snapshot.Tiles;
        var actions = tiles.Actions;
        html.Append("<div class=\"tiles\">\n");
        Tile(html, page, labels.Io, snapshot.Period.InProgress, Count(page, tiles.AvoidableIoOps) ?? "—",
            [PreviousText(page, Count(page, tiles.PreviousAvoidableIoOps)), ClosedIoText(page)]);
        Co2Tile(html, page);
        Tile(html, page, labels.Findings, false, N(tiles.ActiveFindings),
        [
            PreviousText(page, N(tiles.PreviousActiveFindings)),
            page.T("recap.tile.acked." + (page.Management ? "pilotage." : "tech.") + page.Plural(tiles.AckedFindings),
                (CountName, N(tiles.AckedFindings)))
        ]);
        Tile(html, page, page.T("recap.tile.actions"), false,
            E(N(actions.Done)) + Unit(page.T("recap.tile.done." + page.Plural(actions.Done))),
            [
                page.T("recap.tile.actions.checked", ("confirmed", N(actions.Confirmed)),
                    ("contradicted", N(actions.Contradicted)), ("came_back", N(actions.CameBack))),
                page.T("recap.tile.actions.open", (InProgress, N(actions.InProgress)), ("todo", N(actions.Todo)))
            ], true);
        html.Append(DivEndLine);
    }

    // A tile count, without the groups of page.Number.
    private static string N(int value)
    {
        return value.ToString(CultureInfo.InvariantCulture);
    }

    private static void Co2Tile(StringBuilder html, Page page)
    {
        var snapshot = page.Snapshot;
        var lang = page.Lang;
        var tiles = snapshot.Tiles;
        var without = tiles.Co2SourcesWithoutCoefficient;
        var (low, high, basis) = (tiles.Co2LowGrams, tiles.Co2HighGrams, tiles.Co2Basis);
        var (lead, figure, unit) =
            RecapText.Co2Parts(tiles.Co2Grams, without, tiles.Co2MissingReason, snapshot.View, lang, low, high);
        var known = tiles.Co2Grams is not null;
        var value = (lead.Length > 0 ? SmallStart + E(lead) + "</small>" : "") +
                    Co2Figure(figure, page.T("recap.co2.range", ("low", ""), ("high", "")).Trim()) + Unit(unit);
        // Without its "at least", a partial figure under a gram would read as whole: the line says it instead.
        var magnitude = without > 0 && lead.Length == 0 ? "recap.tile.magnitude.partial" : "recap.tile.magnitude";
        Tile(html, page, page.T("recap.tile.co2"), snapshot.Period.InProgress, value,
        [
            known
                ? page.T(magnitude,
                    ("tail", RecapText.Co2Tail(without, snapshot.View, lang, tiles.Co2DaysWithoutCoefficient, low,
                        high, basis)))
                : "",
            PreviousText(page, KeepUnits(RecapText.Co2Previous(tiles.PreviousCo2Grams, tiles.PreviousCo2LowGrams,
                tiles.PreviousCo2HighGrams, tiles.Co2Trend, tiles.Co2Change, lang)))
        ], true, RecapText.Co2(tiles.Co2Grams, without, tiles.Co2MissingReason, snapshot.View, lang,
            tiles.Co2DaysWithoutCoefficient, new Co2Range(low, high, basis)));
    }

    // A range's two bounds, the connector set small between them as the lead is, so they read as a pair. The
    // spaces keep the text whole for a screen reader or a copy; the flex box lays the pieces out the same.
    private static string Co2Figure(string figure, string connector)
    {
        var bounds = figure.Split(" " + connector + " ", 2, StringSplitOptions.None);
        return bounds.Length == 2
            ? E(KeepUnits(bounds[0])) + " " + SmallStart + E(connector) + "</small> " + E(KeepUnits(bounds[1]))
            : E(KeepUnits(figure));
    }

    // A narrow tile wraps a range at "to", never between an amount, its "<" and its unit.
    [return: NotNullIfNotNull(nameof(text))]
    private static string? KeepUnits(string? text)
    {
        return text is null
            ? null
            : AmountUnit().Replace(text, "\u00a0$1").Replace("< ", "<\u00a0", StringComparison.Ordinal);
    }

    [GeneratedRegex(" (k?g)(?![a-z])")]
    private static partial Regex AmountUnit();

    // A tile's label, value and lines, each written where the tile shows it.
#pragma warning disable S107
    private static void Tile(
        StringBuilder html, Page page, string label, bool inProgress, string value, string[] subs,
        bool valueIsHtml = false, string? title = null)
#pragma warning restore S107
    {
        html.Append("<div class=\"tile\"><span class=\"tile-label\">").Append(E(label));
        if (inProgress)
            html.Append("<span class=\"chip\" data-tone=\"progress\">").Append(E(page.T("recap.chip.in_progress")))
                .Append(SpanEnd);
        html.Append("</span><span class=\"tile-value\"");
        if (title is not null)
            html.Append(" title=\"").Append(E(title)).Append('"');
        html.Append('>').Append(valueIsHtml ? value : E(value)).Append(SpanEnd);
        foreach (var sub in subs.Where(sub => sub.Length > 0))
            html.Append("<span class=\"tile-sub\">").Append(E(sub)).Append(SpanEnd);
        html.Append(DivEndLine);
    }

    private static string Unit(string text)
    {
        return "<span class=\"tile-unit\">" + E(text) + SpanEnd;
    }

    // "previous week 168,900", with the days it was cut to when this period was not over.
    private static string PreviousText(Page page, string? value)
    {
        return value is null ? "" : RecapText.Previous(page.Snapshot.Previous, value, page.Lang);
    }

    // The volume of the closed days, the figure the previous period's cut days compare with: the tile's own
    // figure still holds today's partial one.
    private static string ClosedIoText(Page page)
    {
        var snapshot = page.Snapshot;
        return snapshot.Tiles.ClosedAvoidableIoOps is { } io && snapshot.Previous.TruncatedToDays is > 0 and var days
            ? page.T("recap.tile.io.closed." + (page.Management ? "pilotage." : "") + page.Plural(days),
                ("value", page.Number(io)),
                (CountName, N(days)))
            : "";
    }

    private static string? Count(Page page, long? value)
    {
        return value is { } count ? page.Number(count) : null;
    }

    // ---- the priorities

    // Before the rate test of trends both views said trends compared closed days.
    private static string ClosedHintKey(Page page)
    {
        if (!page.TrendsTested) return "recap.prio.hint.closed.volume";
        return page.Management ? "recap.prio.hint.closed.pilotage" : "recap.prio.hint.closed";
    }

    private static void Priorities(StringBuilder html, Page page)
    {
        var snapshot = page.Snapshot;
        var management = page.Management;
        var all = snapshot.Priorities;
        var hint = page.T("recap.prio.hint", ("io", RecapText.IoInSentence(snapshot.View, page.Lang))) +
                   (management ? "" : page.T("recap.prio.hint.co2")) +
                   (snapshot.Period.InProgress ? page.T(ClosedHintKey(page)) : "");
        html.Append("<section class=\"section\">\n").Append(Overline(page.T("recap.prio.overline")))
            .Append("<h2 class=\"section-head\">").Append(E(page.T("recap.prio.title"))).Append(SmallStart)
            .Append(E(hint)).Append("</small></h2>\n");
        if (all.Count == 0)
        {
            html.Append("<p class=\"empty\">").Append(E(page.T("recap.prio.empty"))).Append("</p>\n</section>\n");
            return;
        }

        var max = all[0].AvoidableIoOps ?? 0;
        var first = management ? all.Count : Math.Min(FirstPage, all.Count);
        PriorityList(html, page, 0, first, max);
        if (first < all.Count)
        {
            Fold(html, page, all.Count);
            PriorityList(html, page, first, all.Count, max);
            html.Append("</details>\n");
        }

        if (management && snapshot.MorePriorities > 0)
            html.Append("<p class=\"more-note\">")
                .Append(E(page.T("recap.more.report." + page.Plural(snapshot.MorePriorities),
                    (CountName, snapshot.MorePriorities.ToString(CultureInfo.InvariantCulture)))))
                .Append(ParagraphEndLine);
        // The tech list keeps the MaxFindings costliest; the management view sends the rest there.
        if (!management)
            Rest(html, page, snapshot.MorePriorities);
        if (snapshot.Truncated)
            html.Append("<p class=\"sources-note\">").Append(E(RecapText.Truncated(snapshot.View, page.Lang)))
                .Append(ParagraphEndLine);
        html.Append("</section>\n");
    }

    // ---- the incidents and their recurring suspects

    private static void Incidents(StringBuilder html, Page page)
    {
        if (page.Snapshot.Incidents is not { } incidents || incidents is { Count: 0, Suspects.Count: 0 })
            return;
        var kinds = RecapText.Kinds(incidents.ByKind, page.Lang);
        html.Append("<section class=\"section\">\n").Append(Overline(page.T("recap.incidents.overline")))
            .Append("<h2 class=\"section-head\">").Append(E(page.T("recap.incidents.title"))).Append(SmallStart)
            .Append(E(page.T("recap.incidents.hint"))).Append("</small></h2>\n<div class=\"tiles tiles-one\">\n");
        Tile(html, page, page.T("recap.incidents.tile"), page.Snapshot.Period.InProgress,
            page.Number(incidents.Count),
            [PreviousText(page, page.Number(incidents.PreviousCount)), kinds]);
        html.Append(DivEndLine);
        if (incidents.Suspects.Count > 0)
            Suspects(html, page, incidents);
        html.Append("</section>\n");
    }

    private static void Suspects(StringBuilder html, Page page, RecapIncidents incidents)
    {
        html.Append("<h3 class=\"suspects-head\">").Append(E(page.T("recap.suspects.title"))).Append(SmallStart)
            .Append(E(page.T("recap.suspects.hint"))).Append("</small></h3>\n<ol class=\"suspects\">\n");
        foreach (var suspect in incidents.Suspects)
        {
            var why = RecapText.SuspectWhy(suspect, page.Lang);
            html.Append("<li><span class=\"rank\">").Append(suspect.Rank.ToString(CultureInfo.InvariantCulture))
                .Append("</span><div class=\"what\"><div class=\"head\"><span class=\"chip\">")
                .Append(E(RecapText.Type(suspect.FindingType, page.Lang))).Append(SpanEnd)
                .Append("<span class=\"strong\">").Append(E(suspect.Service)).Append(SpanEnd);
            if (suspect.Endpoint is not null)
                html.Append("<span class=\"endpoint\">").Append(E(suspect.Endpoint)).Append(SpanEnd);
            // Strong and medium both at zero leaves nothing to say: the link alone stays.
            html.Append(DivEnd).Append("<p class=\"why\">")
                .Append(E(why.Length == 0 ? "" : char.ToUpperInvariant(why[0]) + why[1..]));
            // The launcher lives at the Hub's root; a frozen management report has no Hub to open it on.
            if (!page.Management)
                html.Append(" <a href=\"/#/incidents\">").Append(E(page.T("recap.suspect.link"))).Append("</a>");
            html.Append("</p></div></li>\n");
        }

        html.Append("</ol>\n");
        if (page.Management && incidents.MoreSuspects > 0)
            html.Append("<p class=\"more-note\">")
                .Append(E(page.T("recap.more.report." + page.Plural(incidents.MoreSuspects),
                    (CountName, incidents.MoreSuspects.ToString(CultureInfo.InvariantCulture)))))
                .Append(ParagraphEndLine);
        // The tech list keeps the first TechSuspects; the rest is said under it, as for the priorities.
        if (!page.Management)
            Rest(html, page, incidents.MoreSuspects);
    }

    // What a list the Hub kept the costliest of left out, said under it.
    private static void Rest(StringBuilder html, Page page, int rest)
    {
        if (rest > 0)
            html.Append("<p class=\"more-note\">")
                .Append(E(page.T("recap.moves.rest." + page.Plural(rest),
                    (CountName, rest.ToString(CultureInfo.InvariantCulture)))))
                .Append(ParagraphEndLine);
    }

    // Opens the fold a long list hides its rest under; the caller closes it after the rest.
    private static void Fold(StringBuilder html, Page page, int count) =>
        html.Append(FoldedAt).Append("<summary>")
            .Append(E(page.T("recap.prio.show_all", (CountName, count.ToString(CultureInfo.InvariantCulture)))))
            .Append("</summary>\n");

    private static void PriorityList(StringBuilder html, Page page, int from, int to, long max)
    {
        var snapshot = page.Snapshot;
        var management = page.Management;
        var all = snapshot.Priorities;
        html.Append("<ol class=\"rows\">\n");
        for (var index = from; index < to; index++)
        {
            var priority = all[index];
            // The ranking puts the rows with a volume first: the divider goes before the first one without,
            // and only after one with, as launcher.js dividesBefore.
            if (index > 0 && !HasVolume(priority) && HasVolume(all[index - 1]))
                html.Append("<li class=\"divider\">")
                    .Append(E(page.T("recap.prio.divider." + (management ? "pilotage" : "tech")))).Append("</li>\n");

            html.Append("<li class=\"row\"><span class=\"rank\">")
                .Append(priority.Rank.ToString(CultureInfo.InvariantCulture)).Append("</span>\n");
            if (management)
                PriorityPilotage(html, page, priority);
            else
                PriorityTech(html, page, priority);
            Figure(html, page, priority, max);
            if (!management)
                Fix(html, page, priority);
            html.Append("<div class=\"foot\">");
            if (!management)
                html.Append("<span class=\"facts\"><b>").Append(Detections(page, priority.Detections))
                    .Append("</b>").Append(E(page.T("recap.foot.detections"))).Append(SpanEnd);
            html.Append("<div class=\"action\">").Append(ActionHtml(page, priority.Action))
                .Append("</div></div></li>\n");
        }

        html.Append("</ol>\n");
    }

    private static bool HasVolume(RecapPriority priority)
    {
        return priority.AvoidableIoOps is > 0;
    }

    private static string Detections(Page page, long? value)
    {
        return Count(page, value) ?? "—";
    }

    private static void PriorityTech(StringBuilder html, Page page, RecapPriority priority)
    {
        html.Append("<div class=\"what\">");
        if (priority.Label is not null)
            html.Append("<p class=\"label\">").Append(E(priority.Label)).Append("</p>");
        html.Append("<div class=\"head\"><span class=\"chip\">")
            .Append(E(RecapText.Type(priority.FindingType, page.Lang)))
            .Append(SpanEnd).Append(ServiceHead(priority.Service, priority.ServiceLabel))
            .Append("<span class=\"endpoint\">").Append(E(priority.Endpoint ?? "")).Append("</span></div>");
        if (priority.Suggestion is not null)
            html.Append("<p class=\"suggest\"").Append(EngineLang(page)).Append('>')
                .Append(RecapText.Prose(priority.Suggestion)).Append("</p>");
        html.Append(DivEndLine);
    }

    // The service by its business name, the technical one beside it once someone named it.
    private static string ServiceHead(string service, string? label)
    {
        var head = "<span class=\"strong\">" + E(label ?? service) + SpanEnd;
        return label is null ? head : head + "<code class=\"code-inline\">" + E(service) + "</code>";
    }

    // The label when someone named the endpoint, else a neutral title: a report never shows the endpoint.
    private static void PriorityPilotage(StringBuilder html, Page page, RecapPriority priority)
    {
        var service = priority.ServiceLabel ?? priority.Service;
        html.Append("<div class=\"what\">");
        if (priority.Label is not null)
            html.Append("<p class=\"label\">").Append(E(priority.Label)).Append("</p>");
        else
            html.Append("<p class=\"label\">").Append(E(Unnamed(page, service))).Append("</p><div class=\"where\">")
                .Append(E(page.T("recap.name_it"))).Append(DivEnd);
        html.Append("<p class=\"plain\">").Append(E(Plain(page, priority.FindingType, priority.Plain))).Append("</p>");
        if (priority.Label is not null)
            html.Append("<div class=\"where\">").Append(E(page.T("recap.where", ("service", service)))).Append(DivEnd);
        html.Append(DivEndLine);
    }

    // Read now, in the page's language; a type this Hub has no sentence for keeps the one its snapshot stored.
    private static string Plain(Page page, string findingType, string stored)
    {
        return RecapSentences.Knows(findingType) ? RecapSentences.For(findingType, page.Lang) : stored;
    }

    private static string Unnamed(Page page, string service)
    {
        return page.T("recap.unnamed", ("service", service));
    }

    private static void Figure(StringBuilder html, Page page, RecapPriority priority, long max)
    {
        html.Append("<div class=\"figure\">");
        if (HasVolume(priority))
        {
            var share = max > 0
                ? Math.Max(2, (int)Math.Floor((double)priority.AvoidableIoOps!.Value / max * 100 + 0.5))
                : 2;
            html.Append("<span class=\"figure-n\">").Append(Count(page, priority.AvoidableIoOps))
                .Append("</span><span class=\"figure-u\">")
                .Append(E(RecapText.IoInSentence(page.Snapshot.View, page.Lang)))
                .Append("</span><span class=\"bar\" aria-hidden=\"true\"><i style=\"width:")
                .Append(share.ToString(CultureInfo.InvariantCulture)).Append("%\"></i></span>");
        }
        else
        {
            html.Append("<span class=\"figure-n\">—</span><span class=\"figure-u\">")
                .Append(E(page.T(page.Management ? "recap.figure.none" : "recap.co2.no_avoidable_io")))
                .Append(SpanEnd);
        }

        html.Append(TrendHtml(page, priority.Trend, priority.Change, priority.RateRatio, priority.CiLow,
            priority.CiHigh, priority.Exposure)).Append(DivEndLine);
    }

    // The title says how the Hub compared the periods. With a basis it also goes in text a screen reader reads,
    // since a title alone shows to a pointer only.
    private static string TrendHtml(
        Page page, string trend, double? change, double? ratio, double? low, double? high, string? exposure)
    {
        var text = RecapText.Trend(trend, change, page.Lang, page.Snapshot.View);
        if (text.Length == 0)
            return "";
        var title = RecapText.TrendTitle(trend, ratio, low, high, exposure, page.Snapshot.View, page.Lang);
        return "<span class=\"trend\" data-trend=\"" + E(trend) + "\" title=\"" + E(title) + "\">" + E(text) +
               (exposure is null ? "" : "<span class=\"visually-hidden\"> " + E(title) + SpanEnd) + SpanEnd;
    }

    // ---- the folded technical detail (engineering)

    private static void Fix(StringBuilder html, Page page, RecapPriority priority)
    {
        html.Append("<details class=\"fix\"").Append(priority.Rank == 1 ? " open" : "")
            .Append("><summary>").Append(E(page.T("recap.fix.summary"))).Append("</summary><div class=\"fix-body\">");
        if (priority.Template is not null)
            html.Append("<pre class=\"code\">").Append(Lines(priority.Template)).Append("</pre>");
        FixBox(html, page, priority.SuggestedFix);
        CodeLocation(html, page, priority.CodeLocation);
        html.Append("<dl class=\"kv\"><dt>").Append(E(page.T("recap.fact.detections"))).Append("</dt><dd>")
            .Append(Detections(page, priority.Detections))
            .Append("</dd><dt>").Append(E(page.T("recap.fact.confidence"))).Append("</dt><dd>")
            .Append(E(priority.Confidence ?? "—"))
            .Append("</dd><dt>").Append(E(page.T("recap.fact.signature")))
            .Append("</dt><dd><code class=\"code-inline\">").Append(E(priority.Signature ?? ""))
            .Append("</code></dd></dl>");
        Events(html, page, priority.Action);
        html.Append("</div></details>\n");
    }

    private static void FixBox(StringBuilder html, Page page, RecapFix? fix)
    {
        if (fix is null)
            return;
        html.Append("<div class=\"fix-box\"><div class=\"sub-head\">").Append(E(page.T("recap.fix.suggested")));
        if (fix.Framework is not null)
            html.Append("<span class=\"chip\">").Append(E(fix.Framework)).Append(SpanEnd);
        html.Append("</div><p").Append(EngineLang(page)).Append('>').Append(RecapText.Prose(fix.Recommendation))
            .Append("</p>");
        if (fix.ReferenceUrl is not null)
        {
            var url = RecapText.HttpUrl(fix.ReferenceUrl);
            html.Append("<div class=\"fix-ref\">").Append(url is null
                    ? "<span>" + E(page.T("recap.fix.reference_at", ("url", fix.ReferenceUrl))) + SpanEnd
                    : "<a href=\"" + E(url) + "\" rel=\"noopener noreferrer\" target=\"_blank\">" +
                      E(page.T("recap.fix.reference")) + "</a>")
                .Append(DivEnd);
        }

        html.Append(DivEnd);
    }

    // The function on one line and path:line on the next, as a stack trace reads.
    private static void CodeLocation(StringBuilder html, Page page, RecapCodeLocation? location)
    {
        if (location is null)
            return;
        var at = string.Join(':', new[] { location.Filepath, location.Lineno?.ToString(CultureInfo.InvariantCulture) }
            .Where(part => !string.IsNullOrEmpty(part)));
        var lines = string.Join('\n', new[] { location.Function, at }.Where(part => !string.IsNullOrEmpty(part)));
        if (lines.Length > 0)
            html.Append("<div><div class=\"sub-head\">").Append(E(page.T("recap.fix.where")))
                .Append("</div><pre class=\"code\">").Append(Lines(lines))
                .Append("</pre></div>");
    }

    private static void Events(StringBuilder html, Page page, RecapAction? action)
    {
        if (action?.Events is not { Count: > 0 } events)
            return;
        html.Append("<div><div class=\"sub-head\">").Append(E(page.T("recap.events.title")))
            .Append("</div><ul class=\"events\">");
        foreach (var change in events)
        {
            var owner = RecapText.Owner(change.Owner, change.OwnerDisplay).Text;
            html.Append("<li>").Append(TimeTag(page, change.AtMs)).Append(E(
                (change.From is null ? "" : Todo(page, change.From) + " → ") + Todo(page, change.To) +
                (owner.Length > 0 ? ", " + owner : "") + page.T("recap.event.by", ("who", change.By)))).Append("</li>");
        }

        html.Append("</ul></div>");
    }

    private static string Todo(Page page, string status)
    {
        return status is "todo" or InProgress or "done" ? page.T("recap.status." + status) : status;
    }

    // An action, read only: a report cannot change it.
    private static string ActionHtml(Page page, RecapAction? action)
    {
        if (action is null)
            return State("none", page.T("recap.state.not_taken"));
        var owner = RecapText.Owner(action.Owner, action.OwnerDisplay);
        var chip = action.Status switch
        {
            "todo" => State("none", page.T("recap.state.todo")),
            InProgress => State(InProgress, page.T("recap.state.in_progress")),
            _ => DoneState(page, action)
        };
        var done = action is { Status: "done", DoneAtMs: not null };
        var at = TimeTag(page, done ? action.DoneAtMs!.Value : action.UpdatedAtMs);
        return chip + OwnerHtml(owner) +
               "<span class=\"when\">" + WithTime(page.T(done ? "recap.when.done" : "recap.when.updated"), at) +
               SpanEnd + TicketHtml(page, action.Jira);
    }

    // The ticket as text, never a link: a report names no Jira site.
    private static string TicketHtml(Page page, JiraLinkView? ticket)
    {
        if (ticket is null)
            return "";
        var status = ticket.Category switch
        {
            "new" => "todo",
            "indeterminate" => InProgress,
            "done" => "done",
            _ => null
        };
        var text = status is null
            ? page.T("recap.jira.tracked", ("key", ticket.IssueKey))
            : page.T("recap.jira.tracked_status", ("key", ticket.IssueKey), ("status", Todo(page, status)));
        return "<span class=\"when\">" + E(text) + SpanEnd;
    }

    // The engine writes its suggestions in English: a French page says so to a screen reader.
    private static string EngineLang(Page page)
    {
        return page.Lang == HubLang.Fr ? " lang=\"en\"" : "";
    }

    // A sentence with a <time> in it: the words encoded, the element as it is.
    private static string WithTime(string sentence, string timeTag)
    {
        return E(sentence).Replace("{time}", timeTag, StringComparison.Ordinal);
    }

    private static string OwnerHtml((string Text, string? Title) owner)
    {
        if (owner.Text.Length == 0)
            return "";
        var title = owner.Title is null ? "" : " title=\"" + E(owner.Title) + "\"";
        return "<span class=\"owner\"" + title + ">" + E(owner.Text) + SpanEnd;
    }

    private static string DoneState(Page page, RecapAction action)
    {
        var confirmation = action.Confirmation;
        var label = RecapText.Confirmation(confirmation, page.Snapshot.View, page.Lang, action.RateTested is true);
        return label.Length > 0
            ? State(confirmation!, page.T("recap.state.done_with", ("label", label.ToLowerInvariant())))
            : State("none", page.T("recap.state.done"));
    }

    private static string State(string kind, string text)
    {
        return "<span class=\"state\" data-state=\"" + E(kind) + "\">" + E(text) + SpanEnd;
    }

    // ---- what moved

    private static void Moves(StringBuilder html, Page page, (string Io, string Findings, string Moved) labels)
    {
        var snapshot = page.Snapshot;
        var lang = page.Lang;
        var moves = snapshot.Movements;
        var confirmed = moves.GoneWithConfirmedAction;
        // A list the Hub kept the costliest of counts its whole length.
        var whole = RecapViews.WholeCounts(moves);
        (string Title, IReadOnlyList<RecapMove> Items, int Whole, string Sub, string Tone)[] groups =
        [
            (page.T("recap.moves.new"), moves.New, whole.New, "", ""),
            (page.T("recap.moves.gone.report"), moves.Gone, whole.Gone,
                confirmed > 0
                    ? page.T("recap.moves.confirmed." + page.Plural(confirmed),
                        (CountName, confirmed.ToString(CultureInfo.InvariantCulture)))
                    : "", ""),
            (page.T("recap.moves.up"), moves.Up, whole.Up, "", "crit"),
            (page.T("recap.moves.down"), moves.Down, whole.Down, "", ""),
            (page.T("recap.moves.came_back"), moves.CameBack, whole.CameBack, "", "warn"),
            (page.T("recap.moves.done_still"), moves.DoneStillDetected, whole.DoneStillDetected, "", "crit")
        ];
        html.Append("<section class=\"section\">\n").Append(Overline(page.T("recap.moves.overline")))
            .Append("<h2 class=\"section-head\">").Append(E(labels.Moved)).Append(SmallStart)
            .Append(E(Against(page, "recap.moves.since.", snapshot.Previous))).Append("</small></h2>\n");
        Note(html, MovedNote(page), "more-note");
        var shown = groups.Where(group => group.Items.Count > 0).ToList();
        if (shown.Count > 0)
        {
            html.Append("<div class=\"moves\">\n");
            foreach (var group in shown)
                MoveGroup(html, page, group.Title, group.Items, group.Whole, group.Sub, group.Tone);
            html.Append(DivEndLine);
        }

        if (snapshot.SourcesWithoutVolume.Count > 0)
            html.Append("<p class=\"sources-note\">")
                .Append(E(RecapText.SourcesWithoutVolume(snapshot.SourcesWithoutVolume, snapshot.View, lang)))
                .Append(ParagraphEndLine);
        if (snapshot.LateSources is { Count: > 0 } late)
            html.Append("<p class=\"sources-note\">").Append(E(RecapText.LateSources(late, lang)))
                .Append(ParagraphEndLine);
        html.Append("</section>\n");
    }

    // The first day of a period has no closed day to compare, which is not the same as nothing moving.
    private static string MovedNote(Page page)
    {
        if (page.Snapshot.Previous.TruncatedToDays == 0)
            return page.T("recap.moves.none_closed");
        return page.Snapshot.NothingMoved ? page.T("recap.moves.nothing") : "";
    }

    private static void MoveGroup(
        StringBuilder html, Page page, string title, IReadOnlyList<RecapMove> items, int whole, string sub,
        string tone)
    {
        html.Append("<div class=\"move\"").Append(tone.Length > 0 ? " data-tone=\"" + tone + "\"" : "")
            .Append("><h3>").Append(E(title)).Append("<span class=\"n\">")
            .Append(whole.ToString(CultureInfo.InvariantCulture)).Append(SpanEnd);
        if (sub.Length > 0)
            html.Append("<span class=\"sub\">").Append(E(sub)).Append(SpanEnd);
        html.Append("</h3>");
        var first = Math.Min(MovesFirstPage, items.Count);
        MoveList(html, page, items, 0, first);
        if (first < items.Count)
        {
            Fold(html, page, items.Count);
            MoveList(html, page, items, first, items.Count);
            html.Append("</details>");
        }

        Rest(html, page, whole - items.Count);
        html.Append("</div>\n");
    }

    private static void MoveList(StringBuilder html, Page page, IReadOnlyList<RecapMove> items, int from, int to)
    {
        html.Append("<ul>");
        for (var index = from; index < to; index++)
        {
            var item = items[index];
            html.Append("<li><span class=\"who\">");
            if (page.Management)
                MoveWho(html, page, item);
            else
                html.Append("<span class=\"chip\">").Append(E(RecapText.Type(item.FindingType, page.Lang)))
                    .Append("</span><span class=\"strong\">").Append(E(item.Service))
                    .Append("</span><span class=\"endpoint\">").Append(E(item.Endpoint ?? "")).Append(SpanEnd);
            html.Append(SpanEnd)
                .Append(TrendHtml(page, item.Trend, item.Change, item.RateRatio, item.CiLow, item.CiHigh, item.Exposure))
                .Append("</li>");
        }

        html.Append("</ul>");
    }

    private static void MoveWho(StringBuilder html, Page page, RecapMove item)
    {
        var service = item.ServiceLabel ?? item.Service;
        html.Append("<span class=\"plain\"><b>").Append(E((item.Label ?? Unnamed(page, service)) + ". "))
            .Append("</b>").Append(E(Plain(page, item.FindingType, item.Plain))).Append("</span><span class=\"where\">")
            .Append(E(item.Label is null ? page.T("recap.name_it") : page.T("recap.where.move", ("service", service))))
            .Append(SpanEnd);
    }

    // ---- the closing sections

    private static void Help(StringBuilder html, Page page)
    {
        html.Append("<section class=\"section help\">\n").Append(Overline(page.T("recap.help.overline")))
            .Append("<h2>").Append(E(page.T("recap.help.title"))).Append("</h2>\n<dl>\n");
        // A report frozen before the rate test has done actions with a verdict and none from the rate test.
        var rateTested = !page.Snapshot.Priorities.Any(
            item => item.Action is { Confirmation: not null, RateTested: not true });
        foreach (var (term, text) in RecapText.Help(page.Snapshot.View, page.Lang, rateTested, page.TrendsTested))
            html.Append("<dt>").Append(E(term)).Append("</dt><dd>").Append(E(text)).Append("</dd>\n");
        html.Append("</dl>\n</section>\n");
    }

    private static void Footer(StringBuilder html, Page page)
    {
        var view = page.T("recap.view." + (page.Management ? "pilotage" : "tech"));
        html.Append("<footer><p>")
            .Append(WithTime(page.T("recap.footer", ("view", view)), TimeTag(page, page.Snapshot.GeneratedAtMs)))
            .Append("</p></footer>\n");
    }

    // ---- helpers

    private static string Overline(string text)
    {
        return "<p class=\"overline-ruled\"><span class=\"overline\">" + E(text) +
               "</span><span class=\"overline-rule\"></span></p>\n";
    }

    // UTC in the markup, so a reader with no script sees the zone the report was cut in.
    private static string TimeTag(Page page, long ms)
    {
        var at = DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime;
        var shown = page.Lang == HubLang.Fr ? "dd'/'MM'/'yyyy HH:mm" : "yyyy-MM-dd HH:mm";
        return "<time datetime=\"" + at.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture) + "\">" +
               at.ToString(shown, CultureInfo.InvariantCulture) + " UTC</time>";
    }

    // Encoded line by line, so a <pre> keeps real line breaks rather than &#xA;.
    private static string Lines(string text)
    {
        return string.Join('\n', text.Split('\n').Select(E));
    }

    private static string E(string text)
    {
        return HtmlEncoder.Default.Encode(text);
    }

    private static string Hash(string script)
    {
        return "'sha256-" + Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(script))) + "'";
    }

    private static string Resource(string name)
    {
        using var stream = typeof(RecapReportRenderer).Assembly.GetManifestResourceStream(name) ??
                           throw new InvalidOperationException($"The embedded resource {name} is missing.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    // What every part of the page reads: the snapshot, the language and the text in that language.
    private sealed record Page(RecapSnapshot Snapshot, string Lang, bool TrendsTested)
    {
        public bool Management => Snapshot.View == RecapViewNames.Pilotage;

        public string T(string key, params (string Name, string Value)[] values)
        {
            return HubText.Get(Lang, key, values);
        }

        public string Number(long value)
        {
            return RecapText.Number(value, Lang);
        }

        public string Plural(long count)
        {
            return HubLang.Plural(Lang, count);
        }
    }
}
