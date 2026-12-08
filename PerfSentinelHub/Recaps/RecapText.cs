using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using PerfSentinelHub.Configuration;
using PerfSentinelHub.Localization;

namespace PerfSentinelHub.Recaps;

/// <summary>
///     A carbon estimate's range and how it was obtained. The <see cref="Basis" /> qualifies a range, so it shows
///     only with both <see cref="Low" /> and <see cref="High" />.
/// </summary>
public readonly record struct Co2Range(double? Low, double? High, string? Basis);

/// <summary>
///     The recap page's copy, in C#. Each method returns exactly the string the launcher.js helper of the
///     same role returns for the same input (PSL.co2Text, trendText, ...), so a frozen report and the
///     #/recap screen cannot read differently: keep this class in step with launcher.js, and
///     RecapTextTests pins the examples both sides share. Numbers follow JavaScript's rounding, not
///     .NET's: Math.round is round-half-up, where Math.Round is banker's.
/// </summary>
public static class RecapText
{
    /// <summary>The closing sentence of the Management "What to fix first" help, as in RECAP_HELP.</summary>
    public const string NamingHelp =
        "A team can name its services and steps in the Hub, so this report speaks its language.";

    private const string CountName = "count";
    private const int MaxSignificantDigits = 6;

    private static readonly string[] FrenchMonths =
        ["janv.", "févr.", "mars", "avr.", "mai", "juin", "juil.", "août", "sept.", "oct.", "nov.", "déc."];

    private static readonly string[] FrenchMonthNames =
    [
        "janvier", "février", "mars", "avril", "mai", "juin", "juillet", "août", "septembre", "octobre", "novembre",
        "décembre"
    ];

    private static string T(string lang, string key, params (string Name, string Value)[] values)
    {
        return HubText.Get(lang, key, values);
    }

    private static string Audience(string view)
    {
        return view == RecapViewNames.Pilotage ? "pilotage" : "tech";
    }

    /// <summary>A count with its groups, as PSL.num writes it.</summary>
    public static string Number(double value, string lang)
    {
        return value.ToString("#,0.###", HubLang.Culture(lang));
    }

    /// <summary>
    ///     The carbon estimate in three pieces, as <c>co2Parts</c> returns them. With <paramref name="low" /> and
    ///     <paramref name="high" />, the figure is the range; it covers the same priced days as the grams, so the
    ///     "at least" lead keeps reading it as a partial minimum.
    /// </summary>
    public static (string Lead, string Figure, string Unit) Co2Parts(
        double? grams, int sourcesWithoutCoefficient, string? missingReason, string view = "tech",
        string lang = HubLang.En, double? low = null, double? high = null)
    {
        if (grams is null && view == RecapViewNames.Pilotage)
            return ("", "—", T(lang, "recap.co2.na"));
        if (grams is not { } value)
            return ("", "—",
                T(lang, missingReason == "no_avoidable_io" ? "recap.co2.no_avoidable_io" : "recap.co2.no_coefficient"));
        string figure;
        if (low is { } from && high is { } to)
        {
            var (shownLow, shownHigh) = (Co2Bound(from, lang), Co2Bound(to, lang));
            figure = shownLow == shownHigh
                ? Approximate(shownLow)
                : T(lang, "recap.co2.range", ("low", shownLow), ("high", shownHigh));
        }
        else
        {
            figure = Approximate(Co2Bound(value, lang));
        }

        // A nonzero estimate never rounds to zero; "at least" would contradict "< 1 g".
        return (sourcesWithoutCoefficient > 0 && !figure.StartsWith('<') ? T(lang, "recap.co2.lead") : "", figure,
            "CO2e");
    }

    // "< 1 g" already says it is rounded; any other single amount takes the "~".
    private static string Approximate(string bound)
    {
        return bound.StartsWith('<') ? bound : "~" + bound;
    }

    // One amount of carbon, as co2Bound writes it: "< 1 g" under a nonzero gram, kilos with three
    // significant figures (toPrecision(3)) from 1,000 g, the gram rounded with Math.round below.
    private static string Co2Bound(double value, string lang)
    {
        if (value is > 0 and < 1)
            return "< 1 g";
        if (value < 1000)
            return Number(Math.Floor(value + 0.5), lang) + " g";
        return Number(
            double.Parse((value / 1000).ToString("E2", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture),
            lang) + " kg";
    }

    /// <summary>
    ///     The carbon estimate as one sentence, as <c>co2Text</c> writes it, with the <paramref name="range" />
    ///     when the estimate has one.
    /// </summary>
    public static string Co2(double? grams, int sourcesWithoutCoefficient, string? missingReason, string view = "tech",
        string lang = HubLang.En, int days = 0, Co2Range range = default)
    {
        var (lead, figure, unit) =
            Co2Parts(grams, sourcesWithoutCoefficient, missingReason, view, lang, range.Low, range.High);
        if (grams is null)
            return figure + " " + unit;
        // Without its "at least", a partial figure under a gram would read as whole: the word says it instead.
        var key = sourcesWithoutCoefficient > 0 && lead.Length == 0 ? "recap.co2.text.partial" : "recap.co2.text";
        return T(lang, key, ("value", (lead.Length > 0 ? lead + " " : "") + figure + " " + unit),
            ("tail", Co2Tail(sourcesWithoutCoefficient, view, lang, days, range.Low, range.High, range.Basis)));
    }

    /// <summary>
    ///     How a carbon range was obtained when <paramref name="basis" /> is <c>proxy</c> or <c>mixed</c> and a
    ///     range is shown (<paramref name="low" /> and <paramref name="high" />), then what a partial figure leaves
    ///     out, each after a comma; nothing when it is whole and plain. The basis comes first so it never reads as
    ///     qualifying the missing part. With <paramref name="days" />, the distinct days left unpriced; 0 for a
    ///     report frozen before they were counted.
    /// </summary>
    public static string Co2Tail(int sourcesWithoutCoefficient, string view, string lang = HubLang.En, int days = 0,
        double? low = null, double? high = null, string? basis = null)
    {
        var basisText = low is not null && high is not null && basis is RecapCo2.ProxyBasis or RecapCo2.MixedBasis
            ? T(lang, "recap.co2.basis." + basis + "." + Audience(view))
            : "";
        return basisText + MissingTail(sourcesWithoutCoefficient, view, lang, days);
    }

    /// <summary>
    ///     The previous period's carbon figure with its own range, then how the two ranges compared
    ///     (<see cref="Trend" />) when the Hub could compare them, as <c>co2Previous</c> writes it; null with no figure.
    /// </summary>
    public static string? Co2Previous(double? grams, double? low, double? high, string? trend, double? change,
        string lang = HubLang.En)
    {
        if (grams is null)
            return null;
        var figure = Co2Parts(grams, 0, null, RecapViewNames.Tech, lang, low, high).Figure;
        return trend is null ? figure : figure + " (" + Trend(trend, change, lang) + ")";
    }

    private static string MissingTail(int sourcesWithoutCoefficient, string view, string lang, int days)
    {
        if (sourcesWithoutCoefficient <= 0)
            return "";
        if (view == RecapViewNames.Pilotage)
            return T(lang, "recap.co2.tail.pilotage");
        var count = (CountName, sourcesWithoutCoefficient.ToString(CultureInfo.InvariantCulture));
        var plural = HubLang.Plural(lang, sourcesWithoutCoefficient);
        if (days <= 0)
            return T(lang, "recap.co2.tail.tech." + plural, count);
        return T(lang, "recap.co2.tail.tech.days." + plural, count,
            ("days", T(lang, "recap.co2.days." + HubLang.Plural(lang, days),
                (CountName, days.ToString(CultureInfo.InvariantCulture)))));
    }

    /// <summary>
    ///     A row's trend as a person reads it: a word, or the relative change as a signed percentage. The two
    ///     trends the test could not read have plainer words in the Management <paramref name="view" />.
    /// </summary>
    public static string Trend(string trend, double? change, string lang = HubLang.En, string view = RecapViewNames.Tech)
    {
        if (trend is not ("new" or "gone" or "flat" or "up" or "down" or "not_enough_data" or "not_comparable"))
            return "";
        if (trend is not ("up" or "down") || change is not { } value)
            return T(lang,
                "recap.trend." + trend +
                (view == RecapViewNames.Pilotage && trend is "not_enough_data" or "not_comparable" ? ".pilotage" : ""));
        // The cast to long also turns -0 into 0, as String(-0) does in JavaScript.
        var percent = (long)Math.Floor(value * 100 + 0.5);
        return (value > 0 ? "+" : "") + percent.ToString(CultureInfo.InvariantCulture) +
               (lang == HubLang.Fr ? "\u202f%" : "%");
    }

    /// <summary>
    ///     What a trend chip says when read closely, as <c>trendTitle</c> writes it: the traffic the detections
    ///     were set against and, in the engineering view, the rate ratio with its 95% interval, which reads
    ///     <c>from {low}, no upper limit</c> when it has no upper end. A trend the test did not run on, a report
    ///     frozen before the statistics (no <paramref name="exposure" />) and a figure that is not a number leave
    ///     less: the basis alone, then the plain title. The server drops the exposure from the Management view, so
    ///     the basis never reaches it in practice.
    /// </summary>
    public static string TrendTitle(string trend, double? ratio, double? low, double? high, string? exposure,
        string view, string lang)
    {
        if (trend is not ("up" or "down" or "flat" or "not_enough_data") ||
            exposure is not ("service" or "total" or "days"))
            return T(lang, "recap.trend.title");
        var basis = ("basis", T(lang, "recap.trend.basis." + exposure));
        if (view == RecapViewNames.Pilotage || Finite(ratio) is not { } factor || Finite(low) is not { } from)
            return T(lang, "recap.trend.title.basis", basis);
        var (ratioText, lowText) = (("ratio", Significant(factor, lang)), ("low", Significant(from, lang)));
        return Finite(high) is { } to
            ? T(lang, "recap.trend.title.stats", basis, ratioText, lowText, ("high", Significant(to, lang)))
            : T(lang, "recap.trend.title.stats.open", basis, ratioText, lowText);
    }

    // The JSON never carries an infinity or a NaN, but a title that printed one would read as a bug.
    private static double? Finite(double? value)
    {
        return value is { } number && double.IsFinite(number) ? number : null;
    }

    // Three significant figures, as toPrecision(3) writes them, exact ties rounded up as it does, in the
    // language's own digits and with no cap on the decimals. A figure that rounds to 1 but is not 1 gets a digit
    // more, up to six, so a bound of 1.004 never reads as no change.
    private static string Significant(double value, string lang)
    {
        var digits = 3;
        var rounded = RoundedTo(value, digits);
        while (rounded is 1.0 && value is not 1.0 && digits < MaxSignificantDigits)
            rounded = RoundedTo(value, ++digits);
        return rounded.ToString("#,0.###############", HubLang.Culture(lang));
    }

    // The E format sends an exact tie to the even digit, toPrecision up: a tie, which 30 exact digits tell apart
    // from any double beside it, moves up one ulp first.
    private static double RoundedTo(double value, int digits)
    {
        var magnitude = Math.Abs(value);
        var exact = magnitude.ToString("E30", CultureInfo.InvariantCulture);
        if (exact[digits + 1] == '5' && exact.AsSpan(digits + 2, 30 - digits).IndexOfAnyExcept('0') < 0)
            magnitude = Math.BitIncrement(magnitude);
        return Math.CopySign(double.Parse(magnitude.ToString("E" + (digits - 1), CultureInfo.InvariantCulture),
            CultureInfo.InvariantCulture), value);
    }

    /// <summary>
    ///     The label of a done action's verdict. A report frozen before the rate test keeps the label its
    ///     confirmed had then, one clean sealed day: <paramref name="rateTested" /> is false for it.
    /// </summary>
    public static string Confirmation(
        string? state, string view = "tech", string lang = HubLang.En, bool rateTested = true)
    {
        var pilotage = view == RecapViewNames.Pilotage ? ".pilotage" : "";
        return state switch
        {
            "confirmed" when !rateTested => T(lang, "recap.confirm.confirmed.day" + pilotage),
            "confirmed" or "awaiting" => T(lang, "recap.confirm." + state + pilotage),
            "contradicted" or "came_back" => T(lang, "recap.confirm." + state),
            _ => ""
        };
    }

    public static string Truncated(string view, string lang = HubLang.En)
    {
        return T(lang, "recap.truncated." + Audience(view));
    }

    public static string SourcesWithoutVolume(IReadOnlyList<string> sources, string view, string lang = HubLang.En)
    {
        return T(lang, "recap.sources_note." + Audience(view), ("sources", string.Join(", ", sources)));
    }

    // Plain in both views: it says what happened, not how the Hub reads it.
    public static string LateSources(IReadOnlyList<string> sources, string lang = HubLang.En)
    {
        return T(lang, "recap.late_note", ("sources", string.Join(", ", sources)));
    }

    public static string Period(RecapPeriodInfo period, string lang = HubLang.En)
    {
        var days = period.Kind == "day"
            ? Day(period.From, lang)
            : T(lang, "recap.period.range", ("from", Day(period.From, lang)), ("to", Day(period.To, lang)));
        return period.InProgress ? T(lang, "recap.period.in_progress", ("days", days)) : days;
    }

    /// <summary>A recap day: <c>yyyy-MM-dd</c> in English, <c>29 oct. 2026</c> in French, as PSL.recapDay.</summary>
    public static string Day(string iso, string lang = HubLang.En)
    {
        if (lang != HubLang.Fr ||
            !DateOnly.TryParseExact(iso, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
            return iso;
        return (day.Day == 1 ? "1er" : day.Day.ToString(CultureInfo.InvariantCulture)) + " " +
               FrenchMonths[day.Month - 1] + " " + day.Year.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>The calendar month a French month recap mail names: <c>octobre 2026</c>.</summary>
    public static string FrenchMonth(string iso)
    {
        return DateOnly.TryParseExact(iso, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
            ? FrenchMonthNames[day.Month - 1] + " " + day.Year.ToString(CultureInfo.InvariantCulture)
            : iso;
    }

    public static string Incomplete(IReadOnlyList<string> reasons, string view = "tech", string lang = HubLang.En)
    {
        return reasons.Count > 0 ? T(lang, "recap.incomplete", ("reasons", Gaps(reasons, view, lang))) : "";
    }

    /// <summary>The gaps in words, comma-joined, as the incomplete line lists them.</summary>
    public static string Gaps(IReadOnlyList<string> reasons, string view = "tech", string lang = HubLang.En)
    {
        return string.Join(", ", reasons.Select(reason => Gap(reason, view, lang)));
    }

    public static string Notes(IReadOnlyList<string> notes, double? samplingRate, string view = "tech",
        string lang = HubLang.En)
    {
        if (notes.Count == 0)
            return "";
        return T(lang, "recap.notes", ("notes", string.Join(", ", notes.Select(note =>
            Gap(note, view, lang) + (note == "sampling" && samplingRate is { } rate
                ? T(lang, "recap.notes.rate", ("rate", Decimal(rate, lang)))
                : "")))));
    }

    // The rate as JavaScript's String writes it, with the decimal comma in French.
    private static string Decimal(double rate, string lang)
    {
        var text = rate.ToString(CultureInfo.InvariantCulture);
        return lang == HubLang.Fr ? text.Replace('.', ',') : text;
    }

    /// <summary>A gap in words. Engineering gets a reason a newer engine adds as it was sent, Management a plain stand-in.</summary>
    public static string Gap(string reason, string view = "tech", string lang = HubLang.En)
    {
        if (view == RecapViewNames.Pilotage)
            return T(lang, HubText.Has("gap.pilotage." + reason) ? "gap.pilotage." + reason : "gap.pilotage.other");
        return HubText.Has("gap.tech." + reason) ? T(lang, "gap.tech." + reason) : reason;
    }

    public static string IncidentKind(string kind, string lang = HubLang.En)
    {
        return HubText.Has("incident.kind." + kind) ? T(lang, "incident.kind." + kind) : kind;
    }

    /// <summary>Counts per incident kind, the most frequent first: <c>4 OOM kill, 2 restart</c>.</summary>
    public static string Kinds(IReadOnlyDictionary<string, int> byKind, string lang = HubLang.En)
    {
        return string.Join(", ", byKind.Where(pair => pair.Value > 0).OrderByDescending(pair => pair.Value)
            .ThenBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => pair.Value.ToString(CultureInfo.InvariantCulture) + " " + IncidentKind(pair.Key, lang)));
    }

    /// <summary>Why a finding is a suspect: strong in some kinds of incident, medium in a few more.</summary>
    public static string SuspectWhy(RecapSuspect suspect, string lang = HubLang.En)
    {
        var parts = new List<string>();
        if (suspect.Strong > 0)
            parts.Add(T(lang, "recap.suspect.strong", ("kinds", Kinds(suspect.StrongByKind, lang))));
        if (suspect.Medium > 0)
            // "other" only after a strong part, which already counted some incidents.
            parts.Add(T(lang, (suspect.Strong > 0 ? "recap.suspect.medium." : "recap.suspect.medium_only.")
                              + HubLang.Plural(lang, suspect.Medium),
                (CountName, suspect.Medium.ToString(CultureInfo.InvariantCulture))));
        return string.Join(", ", parts);
    }

    /// <summary>"previous week 3", with the days it was cut to when that comparison was not over.</summary>
    public static string Previous(RecapPeriodInfo previous, string value, string lang = HubLang.En)
    {
        var cut = previous.TruncatedToDays is > 0 and var days
            ? T(lang, "recap.previous.cut." + HubLang.Plural(lang, days),
                (CountName, days.ToString(CultureInfo.InvariantCulture)))
            : "";
        return T(lang, "recap.previous." + previous.Kind, ("cut", cut), ("value", value));
    }

    public static string Type(string findingType, string lang = HubLang.En)
    {
        return HubText.Has("finding.type." + findingType) ? T(lang, "finding.type." + findingType) : findingType;
    }

    /// <summary>The address when it is an absolute http or https one, else null: it comes from a daemon.</summary>
    public static string? HttpUrl(string? value)
    {
        return Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
               (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            ? value
            : null;
    }

    public static (string Io, string Findings, string Moved) Labels(string view, string lang = HubLang.En)
    {
        var prefix = "recap.label." + Audience(view) + ".";
        return (T(lang, prefix + "io"), T(lang, prefix + "findings"), T(lang, prefix + "moved"));
    }

    /// <summary>The volume's label inside a sentence, never a capital mid-line.</summary>
    public static string IoInSentence(string view, string lang = HubLang.En)
    {
        return T(lang, "recap.label." + Audience(view) + ".io_lower");
    }

    /// <summary>
    ///     An action owner as a person reads it: the name the SSO gave wins, with the identity as the
    ///     title; a machine or a hand-typed owner as it is; an identity turned into a name.
    /// </summary>
    public static (string Text, string? Title) Owner(string? owner, string? ownerDisplay)
    {
        if (!string.IsNullOrEmpty(ownerDisplay))
            return (ownerDisplay, string.IsNullOrEmpty(owner) ? null : owner);
        if (string.IsNullOrEmpty(owner))
            return ("", null);
        if (owner.StartsWith("machine:", StringComparison.Ordinal) ||
            owner.Any(c => char.IsWhiteSpace(c) || char.IsUpper(c)))
            return (owner, null);
        var identity = owner.StartsWith("local:", StringComparison.Ordinal) ? owner["local:".Length..] : owner;
        var local = identity.Split('@')[0];
        var name = string.Join(' ', local.Split(['.', '_'], StringSplitOptions.RemoveEmptyEntries)
            .Select(word =>
                string.Join('-', word.Split('-', StringSplitOptions.RemoveEmptyEntries).Select(Capitalize))));
        return name.Length > 0 ? (name, owner) : (owner, null);
    }

    private static string Capitalize(string word)
    {
        var first = char.IsSurrogatePair(word, 0) ? 2 : 1;
        return word[..first].ToUpperInvariant() + word[first..];
    }

    /// <summary>
    ///     HTML for a sentence in which the engine wrote code in backticks: those parts become
    ///     <c>code</c> elements, every part encoded. An odd count of backticks (a stray one) is left alone.
    /// </summary>
    public static string Prose(string text)
    {
        var encoder = HtmlEncoder.Default;
        var parts = text.Split('`');
        if (parts.Length % 2 == 0)
            return encoder.Encode(text);
        var html = new StringBuilder();
        for (var index = 0; index < parts.Length; index++)
        {
            if (parts[index].Length == 0)
                continue;
            html.Append(index % 2 == 1
                ? "<code class=\"code-inline\">" + encoder.Encode(parts[index]) + "</code>"
                : encoder.Encode(parts[index]));
        }

        return html.ToString();
    }

    public static string NamingHelpIn(string lang)
    {
        return T(lang, "recap.help.naming");
    }

    /// <summary>
    ///     RECAP_HELP of launcher.js: the seven sentences the page shows behind its "?", which a report
    ///     with no script prints in a closing section. The term of an entry is the heading it explains. A report
    ///     frozen before the rate test keeps the actions sentence of its day: <paramref name="rateTested" /> is
    ///     false for it. One frozen before the rate test of trends keeps the period and priorities sentences of
    ///     v0.26.0: <paramref name="trendsTested" /> is false for it, and the Management priorities sentence never
    ///     changed.
    /// </summary>
    public static IReadOnlyList<(string Term, string Text)> Help(
        string view, string lang = HubLang.En, bool rateTested = true, bool trendsTested = true)
    {
        var (io, findings, moved) = Labels(view, lang);
        var audience = Audience(view);
        var help = "recap.help." + audience + ".";
        var volume = trendsTested ? "" : ".volume";
        return
        [
            (T(lang, "recap.term.period"), T(lang, help + "period" + volume)),
            (io, T(lang, help + "io")),
            (T(lang, "recap.tile.co2"), T(lang, help + "co2")),
            (findings, T(lang, help + "findings")),
            (T(lang, "recap.tile.actions"), T(lang, help + (rateTested ? "actions" : "actions.day"))),
            (T(lang, "recap.prio.title"), T(lang, help + "prio" + (audience == "tech" ? volume : ""))),
            (moved, T(lang, help + "moved"))
        ];
    }
}
