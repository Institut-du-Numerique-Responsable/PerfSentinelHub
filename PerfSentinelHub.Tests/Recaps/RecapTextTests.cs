using PerfSentinelHub.Configuration;
using PerfSentinelHub.Localization;
using PerfSentinelHub.Recaps;

namespace PerfSentinelHub.Tests.Recaps;

// Every expected string below is what launcher.js returns for the same input (checked with node
// against PSL when pinned), so the frozen report and the #/recap page cannot read differently.
public sealed class RecapTextTests
{
    public static TheoryData<double?, int, string?, double?, double?, string?, string> Co2Cases()
    {
        return new TheoryData<double?, int, string?, double?, double?, string?, string>
        {
            { 300, 0, null, null, null, null, "~300 g CO2e, estimate" },
            { 2000, 1, null, null, null, null, "at least ~2 kg CO2e, estimate, 1 source without a coefficient" },
            { 2500, 2, null, null, null, null, "at least ~2.5 kg CO2e, estimate, 2 sources without a coefficient" },
            { null, 0, "no_coefficient", null, null, null, "— no coefficient from the engine" },
            { null, 0, "no_avoidable_io", null, null, null, "— no avoidable I/O" },
            { 0.5, 0, null, null, null, null, "< 1 g CO2e, estimate" },
            { 0.0002, 0, null, null, null, null, "< 1 g CO2e, estimate" },
            { 0.4, 1, null, null, null, null, "< 1 g CO2e, partial estimate, 1 source without a coefficient" },
            { 0, 0, null, null, null, null, "~0 g CO2e, estimate" },
            { 999.5, 0, null, null, null, null, "~1,000 g CO2e, estimate" },
            { 1234567, 0, null, null, null, null, "~1,230 kg CO2e, estimate" },
            { 1234.5, 0, null, null, null, null, "~1.23 kg CO2e, estimate" },
            { 1005, 0, null, null, null, null, "~1 kg CO2e, estimate" },
            { 1e6, 0, null, null, null, null, "~1,000 kg CO2e, estimate" },
            { 500, 0, null, 100, 5000, null, "100 g to 5 kg CO2e, estimate" },
            { 500, 0, null, 0.4, 3, null, "< 1 g to 3 g CO2e, estimate" },
            { 2000, 1, null, 400, 20000, null, "at least 400 g to 20 kg CO2e, estimate, 1 source without a coefficient" },
            { 500, 0, null, 100, 5000, "proxy", "100 g to 5 kg CO2e, estimate, from the I/O proxy, uncertainty ×/÷10" },
            { 500, 0, null, 100, 5000, "mixed", "100 g to 5 kg CO2e, estimate, energy from mixed sources" },
            { 0.5, 0, null, 0.2, 0.9, null, "< 1 g CO2e, estimate" },
            // "at least" would contradict a range that starts under a gram; the tail still says partial.
            { 5, 1, null, 0.5, 50, null, "< 1 g to 50 g CO2e, partial estimate, 1 source without a coefficient" },
            { 0.5, 1, null, 0.2, 5, null, "< 1 g to 5 g CO2e, partial estimate, 1 source without a coefficient" },
            // A range whose bounds print alike reads as the single figure, approximate.
            { 300, 0, null, 299.6, 300.4, null, "~300 g CO2e, estimate" },
            {
                2000, 1, null, 400, 20000, "proxy",
                "at least 400 g to 20 kg CO2e, estimate, from the I/O proxy, uncertainty ×/÷10, 1 source without a coefficient"
            },
            // A basis qualifies a range, so a figure without one never carries it.
            { 300, 0, null, null, null, "proxy", "~300 g CO2e, estimate" }
        };
    }

    [Theory]
    [MemberData(nameof(Co2Cases))]
    public void Co2_matches_the_launcher(double? grams, int without, string? reason, double? low, double? high,
        string? basis, string expected)
    {
        Assert.Equal(expected, RecapText.Co2(grams, without, reason, range: new Co2Range(low, high, basis)));
    }

    [Theory]
    [InlineData("up", 0.35, "+35%")]
    [InlineData("down", -0.2, "-20%")]
    [InlineData("up", 0.125, "+13%")]
    [InlineData("down", -0.125, "-12%")]
    [InlineData("up", 0.001, "+0%")]
    [InlineData("down", -0.004, "0%")]
    [InlineData("up", null, "up")]
    [InlineData("flat", 0.0, "stable")]
    [InlineData("new", null, "new")]
    [InlineData("gone", null, "gone")]
    [InlineData("unknown", null, "")]
    [InlineData("not_enough_data", null, "too few detections")]
    [InlineData("not_enough_data", 0.5, "too few detections")]
    [InlineData("not_comparable", null, "thresholds changed")]
    public void Trend_matches_the_launcher(string trend, double? change, string expected)
    {
        Assert.Equal(expected, RecapText.Trend(trend, change));
    }

    [Theory]
    [InlineData("not_enough_data", "en", "too little to compare")]
    [InlineData("not_comparable", "en", "settings changed")]
    [InlineData("not_enough_data", "fr", "trop peu pour comparer")]
    [InlineData("not_comparable", "fr", "réglages modifiés")]
    [InlineData("up", "en", "+35%")]
    public void The_management_view_words_the_new_trends_plainly(string trend, string lang, string expected)
    {
        Assert.Equal(expected, RecapText.Trend(trend, 0.35, lang, RecapViewNames.Pilotage));
    }

    [Theory]
    [InlineData("down", 0.5, 0.3144, 0.7952, "service", "tech", "en",
        "Detections per trace of the service, against the previous period: ×0.5, 95% interval 0.314 to 0.795")]
    [InlineData("down", 0.5, 0.3144, 0.7952, "service", "pilotage", "en",
        "against the previous period, per trace of the service")]
    // No upper end: the interval reads "from {low}", never "to" a limit.
    [InlineData("up", 2.5, 1.4, null, "total", "tech", "en",
        "Detections per trace across all services, against the previous period: ×2.5, 95% interval from 1.4, no upper limit")]
    [InlineData("up", 2.0, 1.5, double.PositiveInfinity, "total", "tech", "en",
        "Detections per trace across all services, against the previous period: ×2, 95% interval from 1.5, no upper limit")]
    [InlineData("flat", 1.04, 0.9, 1.2, "days", "tech", "en",
        "Detections per day covered and per source, not normalised on traffic, against the previous period: ×1.04, 95% interval 0.9 to 1.2")]
    [InlineData("flat", 1.0, 0.9, 1.1, "service", "tech", "en",
        "Detections per trace of the service, against the previous period: ×1, 95% interval 0.9 to 1.1")]
    [InlineData("up", 12.34, 0.0, 1234.5, "service", "tech", "en",
        "Detections per trace of the service, against the previous period: ×12.3, 95% interval 0 to 1,230")]
    // Three significant figures, one more while a bound would round to 1 and read as no change.
    [InlineData("up", 1.04, 1.01, 1.07, "service", "tech", "en",
        "Detections per trace of the service, against the previous period: ×1.04, 95% interval 1.01 to 1.07")]
    [InlineData("up", 1.05, 1.0004, 1.1, "service", "tech", "en",
        "Detections per trace of the service, against the previous period: ×1.05, 95% interval 1.0004 to 1.1")]
    [InlineData("down", 0.97, 0.9, 0.9996, "service", "tech", "en",
        "Detections per trace of the service, against the previous period: ×0.97, 95% interval 0.9 to 0.9996")]
    // The ceiling of six figures: a bound that still rounds to 1 prints as 1.
    [InlineData("up", 1.5, 1.0000004, 2.0, "service", "tech", "en",
        "Detections per trace of the service, against the previous period: ×1.5, 95% interval 1 to 2")]
    // A small rate ratio keeps its figures: no three-decimal cap.
    [InlineData("down", 0.00042, 0.00031, 0.0006, "service", "tech", "en",
        "Detections per trace of the service, against the previous period: ×0.00042, 95% interval 0.00031 to 0.0006")]
    // An exact tie rounds up, as toPrecision does, so the live and the frozen title print the same.
    [InlineData("up", 1.125, 1.0125, 2.125, "service", "tech", "en",
        "Detections per trace of the service, against the previous period: ×1.13, 95% interval 1.01 to 2.13")]
    // 2.675 is stored a hair under the tie, so it rounds down on both sides.
    [InlineData("up", 2.675, 2.125, 3.0, "service", "tech", "en",
        "Detections per trace of the service, against the previous period: ×2.67, 95% interval 2.13 to 3")]
    // No ratio when nothing was detected before: the interval has nothing to say about a factor.
    [InlineData("up", null, 1.4, 9.0, "days", "tech", "en",
        "against the previous period, per day covered and per source, not normalised on traffic")]
    [InlineData("up", 2.0, null, 3.0, "service", "tech", "en", "against the previous period, per trace of the service")]
    // A report frozen before the statistics carries no exposure.
    [InlineData("up", null, null, null, null, "tech", "en", "against the previous period")]
    [InlineData("new", null, null, null, null, "tech", "en", "against the previous period")]
    // Not a trend the test ran on: the figures never show.
    [InlineData("not_comparable", 2.0, 1.0, 3.0, "service", "tech", "en",
        "against the previous period")]
    public void TrendTitle_says_the_basis_and_the_interval_in_english(string trend, double? ratio, double? low,
        double? high, string? exposure, string view, string lang, string expected)
    {
        Assert.Equal(expected, RecapText.TrendTitle(trend, ratio, low, high, exposure, view, lang));
    }

    [Theory]
    [InlineData("down", 0.5, 0.3144, 0.7952, "service", "tech",
        "Détections par trace du service, par rapport à la période précédente\u00a0: ×0,5, intervalle à 95\u202f% de 0,314 à 0,795")]
    [InlineData("down", 0.5, 0.3144, 0.7952, "service", "pilotage",
        "par rapport à la période précédente, par trace du service")]
    [InlineData("up", 2.5, 1.4, null, "total", "tech",
        "Détections par trace, tous services confondus, par rapport à la période précédente\u00a0: ×2,5, intervalle à 95\u202f% à partir de 1,4, sans borne haute")]
    [InlineData("up", 12.34, 0.0, 1234.5, "days", "tech",
        "Détections par jour couvert et par source, sans normalisation sur le trafic, par rapport à la période précédente\u00a0: ×12,3, intervalle à 95\u202f% de 0 à 1\u202f230")]
    [InlineData("up", 1.04, 1.01, 1.07, "service", "tech",
        "Détections par trace du service, par rapport à la période précédente\u00a0: ×1,04, intervalle à 95\u202f% de 1,01 à 1,07")]
    [InlineData("down", 0.00042, 0.00031, 0.0006, "service", "tech",
        "Détections par trace du service, par rapport à la période précédente\u00a0: ×0,00042, intervalle à 95\u202f% de 0,00031 à 0,0006")]
    [InlineData("up", null, null, null, null, "tech", "par rapport à la période précédente")]
    public void TrendTitle_matches_the_launcher_in_french(string trend, double? ratio, double? low, double? high,
        string? exposure, string view, string expected)
    {
        Assert.Equal(expected, RecapText.TrendTitle(trend, ratio, low, high, exposure, view, HubLang.Fr));
    }

    [Theory]
    [InlineData(double.PositiveInfinity, 1.0, double.PositiveInfinity)]
    [InlineData(double.NaN, double.NaN, double.NaN)]
    public void TrendTitle_never_prints_a_figure_that_is_not_a_number(double ratio, double low, double high)
    {
        var title = RecapText.TrendTitle("up", ratio, low, high, "service", "tech", HubLang.En);

        Assert.DoesNotContain("Infinity", title, StringComparison.Ordinal);
        Assert.DoesNotContain("NaN", title, StringComparison.Ordinal);
        Assert.DoesNotContain("∞", title, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("confirmed", "Confirmed: detections dropped clearly")]
    [InlineData("contradicted", "Still detected")]
    [InlineData("came_back", "Came back")]
    [InlineData("awaiting", "No detection yet, not enough evidence")]
    [InlineData("later", "")]
    [InlineData(null, "")]
    public void Confirmation_matches_the_launcher(string? state, string expected)
    {
        Assert.Equal(expected, RecapText.Confirmation(state));
    }

    [Fact]
    public void Periods_notes_and_gaps_match_the_launcher()
    {
        Assert.Equal("2026-10-29, in progress",
            RecapText.Period(new RecapPeriodInfo("day", "2026-10-29", "2026-10-29", true, [], [], null, null)));
        Assert.Equal("2026-10-26 to 2026-11-01",
            RecapText.Period(new RecapPeriodInfo("week", "2026-10-26", "2026-11-01", false, [], [], null, null)));
        Assert.Equal("Incomplete: a day still open, x", RecapText.Incomplete(["open_day", "x"]));
        Assert.Equal("", RecapText.Incomplete([]));
        Assert.Equal("Note: sampled traces (rate 0.5), traces shed under memory pressure",
            RecapText.Notes(["sampling", "shed"], 0.5));
        Assert.Equal("Note: sampled traces (rate 1)", RecapText.Notes(["sampling"], 1));
        Assert.Equal("Note: zzz", RecapText.Notes(["zzz"], null));
        Assert.Equal("", RecapText.Notes([], 0.5));
        Assert.Equal("a daemon restart", RecapText.Gap("restart"));
        Assert.Equal("brand_new", RecapText.Gap("brand_new"));
    }

    [Theory]
    [InlineData("uncovered_days", "days with no data")]
    [InlineData("open_day", "a day not finished yet")]
    [InlineData("restart", "a restart of the measuring tool")]
    [InlineData("sampling", "only part of the traffic was looked at")]
    [InlineData("shed", "some activity was dropped under load")]
    [InlineData("ingest_rejected", "some data was refused")]
    [InlineData("overflow", "too many problems to count them all")]
    [InlineData("multi_instance", "several copies of one service")]
    [InlineData("brand_new", "another measurement gap")]
    public void Management_gaps_match_the_launcher(string reason, string expected)
    {
        Assert.Equal(expected, RecapText.Gap(reason, "pilotage"));
    }

    [Fact]
    public void Co2_previous_matches_the_launcher()
    {
        Assert.Null(RecapText.Co2Previous(null, null, null, "flat", 0.01));
        Assert.Equal("~1 kg", RecapText.Co2Previous(1000, null, null, null, null));
        Assert.Equal("1 kg to 50 kg (stable)", RecapText.Co2Previous(1000, 1000, 50000, "flat", 0.01));
        Assert.Equal("~100 g (+51%)", RecapText.Co2Previous(100, null, null, "up", 0.51));
        Assert.Equal("~100 g (up)", RecapText.Co2Previous(100, null, null, "up", null));
        Assert.Equal("1 kg à 50 kg (-30\u202f%)",
            RecapText.Co2Previous(1000, 1000, 50000, "down", -0.3, HubLang.Fr));
    }

    [Fact]
    public void Management_text_matches_the_launcher_helpers()
    {
        Assert.Equal("Incomplete: a day not finished yet, another measurement gap",
            RecapText.Incomplete(["open_day", "x"], "pilotage"));
        Assert.Equal("Note: only part of the traffic was looked at (rate 0.5), some activity was dropped under load",
            RecapText.Notes(["sampling", "shed"], 0.5, "pilotage"));
        Assert.Equal("at least ~2 kg CO2e, estimate, part of the activity has no CO2 estimate",
            RecapText.Co2(2000, 1, null, "pilotage"));
        Assert.Equal("< 1 g CO2e, partial estimate, part of the activity has no CO2 estimate",
            RecapText.Co2(0.4, 2, null, "pilotage"));
        Assert.Equal("< 1 g to 50 g CO2e, partial estimate, combines figures obtained in different ways, part of the "
                     + "activity has no CO2 estimate",
            RecapText.Co2(5, 1, null, "pilotage", range: new Co2Range(0.5, 50, "mixed")));
        Assert.Equal("~300 g CO2e, estimate", RecapText.Co2(300, 0, null, "pilotage"));
        Assert.Equal("— not available", RecapText.Co2(null, 0, "no_coefficient", "pilotage"));
        Assert.Equal("— not available", RecapText.Co2(null, 0, "no_avoidable_io", "pilotage"));
        Assert.Equal(("", "—", "not available"), RecapText.Co2Parts(null, 0, "no_coefficient", "pilotage"));
        Assert.Equal(", part of the activity has no CO2 estimate", RecapText.Co2Tail(1, "pilotage"));
        Assert.Equal(", 2 sources without a coefficient", RecapText.Co2Tail(2, "tech"));
        Assert.Equal(", 1 source without a coefficient", RecapText.Co2Tail(1, "tech"));
        // With the days counted, the tail says over how many days the figure is short.
        Assert.Equal(", 2 sources without a coefficient on 3 days", RecapText.Co2Tail(2, "tech", days: 3));
        Assert.Equal(", 1 source without a coefficient on 1 day", RecapText.Co2Tail(1, "tech", days: 1));
        Assert.Equal(", part of the activity has no CO2 estimate", RecapText.Co2Tail(1, "pilotage", days: 2));
        Assert.Equal(", 2 sources sans coefficient sur 3 jours", RecapText.Co2Tail(2, "tech", HubLang.Fr, 3));
        Assert.Equal(", 1 source sans coefficient sur 1 jour", RecapText.Co2Tail(1, "tech", HubLang.Fr, 1));
        Assert.Equal("", RecapText.Co2Tail(0, "pilotage"));
        Assert.Equal(", energy from mixed sources", RecapText.Co2Tail(0, "tech", low: 100, high: 5000, basis: "mixed"));
        // A basis qualifies a range, so the tail drops it when no range is shown.
        Assert.Equal("", RecapText.Co2Tail(0, "tech", basis: "mixed"));
        Assert.Equal(", from operation counts, hence the wide range, part of the activity has no CO2 estimate",
            RecapText.Co2Tail(1, "pilotage", low: 100, high: 5000, basis: "proxy"));
        Assert.Equal("Confirmed by observation: detections dropped clearly", RecapText.Confirmation("confirmed", "pilotage"));
        Assert.Equal("Still detected", RecapText.Confirmation("contradicted", "pilotage"));
        Assert.Equal("Came back", RecapText.Confirmation("came_back", "pilotage"));
        Assert.Equal("Not detected since, too early to confirm", RecapText.Confirmation("awaiting", "pilotage"));
        Assert.Equal("", RecapText.Confirmation("later", "pilotage"));
        Assert.Equal("The Hub read the first 50,000 problems and stopped there. Narrow the filters to see the others.",
            RecapText.Truncated("pilotage"));
        Assert.Equal("The Hub read the first 50,000 findings and stopped there. Narrow the filters to see the others.",
            RecapText.Truncated("tech"));
        Assert.Equal("No figures came from: a, b.", RecapText.SourcesWithoutVolume(["a", "b"], "pilotage"));
        Assert.Equal("Sources without a detection volume: a, b.", RecapText.SourcesWithoutVolume(["a", "b"], "tech"));
        Assert.Equal("Left out, as they recorded nothing until after this period: a, b.",
            RecapText.LateSources(["a", "b"]));
        // The Engineering view keeps the engine's words.
        Assert.Equal("Incomplete: a day still open, x", RecapText.Incomplete(["open_day", "x"]));
        Assert.Equal("Confirmed: detections dropped clearly", RecapText.Confirmation("confirmed"));
    }

    [Fact]
    public void Finding_types_match_the_launcher()
    {
        Assert.Equal("N+1 SQL", RecapText.Type("n_plus_one_sql"));
        Assert.Equal("Serialized calls", RecapText.Type("serialized_calls"));
        Assert.Equal("blocking_wait", RecapText.Type("blocking_wait"));
    }

    [Theory]
    [InlineData("http://a.b/c", "http://a.b/c")]
    [InlineData("https://a.b/c?d=1", "https://a.b/c?d=1")]
    [InlineData("javascript:alert(1)", null)]
    [InlineData("ftp://x.test/a", null)]
    [InlineData("/relative", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void HttpUrl_accepts_only_absolute_http_addresses(string? value, string? expected)
    {
        Assert.Equal(expected, RecapText.HttpUrl(value));
    }

    [Fact]
    public void Labels_match_the_launcher_per_view()
    {
        Assert.Equal(("Avoidable I/O", "Active findings", "What moved"), RecapText.Labels("tech"));
        Assert.Equal(("Unnecessary operations", "Open problems", "What changed"), RecapText.Labels("pilotage"));
    }

    [Theory]
    [InlineData("alice.martin@acme.com", null, "Alice Martin", "alice.martin@acme.com")]
    [InlineData("local:alice", null, "Alice", "local:alice")]
    [InlineData("jean-eric.dupont@acme.fr", null, "Jean-Eric Dupont", "jean-eric.dupont@acme.fr")]
    [InlineData("jean-eric.dupont@acme.fr", "Jean-Éric Dupont", "Jean-Éric Dupont", "jean-eric.dupont@acme.fr")]
    [InlineData("Équipe paiement", null, "Équipe paiement", null)]
    [InlineData("machine:ci", null, "machine:ci", null)]
    [InlineData("Élodie", null, "Élodie", null)]
    [InlineData("alice_martin", null, "Alice Martin", "alice_martin")]
    [InlineData(null, null, "", null)]
    [InlineData("", null, "", null)]
    public void Owner_matches_the_launcher(string? owner, string? display, string text, string? title)
    {
        Assert.Equal((text, title), RecapText.Owner(owner, display));
    }

    [Fact]
    public void Prose_turns_backticks_into_code_and_encodes_the_rest()
    {
        Assert.Equal("set <code class=\"code-inline\">a&lt;b</code> now", RecapText.Prose("set `a<b` now"));
        // An odd count of backticks is left alone, as the page leaves it.
        Assert.Equal("a `b", RecapText.Prose("a `b"));
        Assert.Equal("&lt;b&gt;", RecapText.Prose("<b>"));
    }

    [Fact]
    public void Help_gives_the_launchers_seven_sentences_for_each_view()
    {
        var tech = RecapText.Help("tech");
        var pilotage = RecapText.Help("pilotage");

        Assert.Equal(7, tech.Count);
        Assert.Equal(7, pilotage.Count);
        Assert.Contains("Gone means not detected this period: a presumption, not proof that the fix shipped.",
            tech.Select(entry => entry.Text));
        Assert.Contains("\"Gone\" means it was not seen this period: probably fixed, but not proven.",
            pilotage.Select(entry => entry.Text));
        Assert.EndsWith(" " + RecapText.NamingHelp, pilotage[5].Text, StringComparison.Ordinal);
        Assert.Equal("A team can name its services and steps in the Hub, so this report speaks its language.",
            RecapText.NamingHelp);
        Assert.DoesNotContain(RecapText.NamingHelp, tech[5].Text, StringComparison.Ordinal);
        Assert.Equal("Avoidable I/O", tech[1].Term);
        Assert.Equal("Unnecessary operations", pilotage[1].Term);
        Assert.EndsWith("summed over findings that can overlap.", HubText.Get(HubLang.En, "recap.help.tech.io"),
            StringComparison.Ordinal);
    }

    // The French twins of the facts above: each expected string is what launcher.js returns with the shown
    // language fr, pinned in tests/text.test.js too.
    public static TheoryData<double?, int, string?, string, double?, double?, string?, string> FrenchCo2Cases()
    {
        return new TheoryData<double?, int, string?, string, double?, double?, string?, string>
        {
            { 2000, 1, null, "tech", null, null, null, "au moins ~2 kg CO2e, estimation, 1 source sans coefficient" },
            { 2500, 2, null, "tech", null, null, null, "au moins ~2,5 kg CO2e, estimation, 2 sources sans coefficient" },
            { 1234567, 0, null, "tech", null, null, null, "~1\u202f230 kg CO2e, estimation" },
            { 999.5, 0, null, "tech", null, null, null, "~1\u202f000 g CO2e, estimation" },
            { null, 0, "no_coefficient", "tech", null, null, null, "— aucun coefficient du moteur" },
            { null, 0, "no_avoidable_io", "tech", null, null, null, "— aucune I/O évitable" },
            { null, 0, "no_coefficient", "pilotage", null, null, null, "— non disponible" },
            { 0.4, 2, null, "pilotage", null, null, null, "< 1 g CO2e, estimation partielle, une partie de l'activité n'a pas d'estimation CO2" },
            {
                500, 0, null, "tech", 100, 5000, "proxy",
                "100 g à 5 kg CO2e, estimation, calculée au proxy d'E/S, incertitude ×/÷10"
            },
            {
                500, 0, null, "pilotage", 100, 5000, "proxy",
                "100 g à 5 kg CO2e, estimation, calculée à partir du nombre d'opérations, d'où une plage aussi large"
            },
            { 5, 1, null, "tech", 0.5, 50, null, "< 1 g à 50 g CO2e, estimation partielle, 1 source sans coefficient" },
            {
                5, 1, null, "pilotage", 0.5, 50, "mixed",
                "< 1 g à 50 g CO2e, estimation partielle, combine des chiffres obtenus de façons différentes, une partie de l'activité n'a pas d'estimation CO2"
            },
            {
                2000000, 0, null, "tech", 1234567, 12345678, null,
                "1\u202f230 kg à 12\u202f300 kg CO2e, estimation"
            },
            {
                2000, 1, null, "tech", 400, 20000, "proxy",
                "au moins 400 g à 20 kg CO2e, estimation, calculée au proxy d'E/S, incertitude ×/÷10, 1 source sans coefficient"
            },
            {
                2000, 1, null, "pilotage", 400, 20000, "proxy",
                "au moins 400 g à 20 kg CO2e, estimation, calculée à partir du nombre d'opérations, d'où une plage aussi large, une partie de l'activité n'a pas d'estimation CO2"
            }
        };
    }

    [Theory]
    [MemberData(nameof(FrenchCo2Cases))]
    public void Co2_matches_the_launcher_in_french(double? grams, int without, string? reason, string view,
        double? low, double? high, string? basis, string expected)
    {
        Assert.Equal(expected,
            RecapText.Co2(grams, without, reason, view, HubLang.Fr, range: new Co2Range(low, high, basis)));
    }

    [Theory]
    [InlineData("up", 0.35, "+35\u202f%")]
    [InlineData("down", -0.2, "-20\u202f%")]
    [InlineData("down", -0.004, "0\u202f%")]
    [InlineData("up", null, "en hausse")]
    [InlineData("flat", 0.0, "stable")]
    [InlineData("new", null, "nouveau")]
    [InlineData("gone", null, "disparu")]
    [InlineData("unknown", null, "")]
    [InlineData("not_enough_data", null, "trop peu de détections")]
    [InlineData("not_comparable", null, "seuils modifiés")]
    public void Trend_matches_the_launcher_in_french(string trend, double? change, string expected)
    {
        Assert.Equal(expected, RecapText.Trend(trend, change, HubLang.Fr));
    }

    [Fact]
    public void Periods_notes_and_labels_match_the_launcher_in_french()
    {
        const string fr = HubLang.Fr;
        Assert.Equal("du 26 oct. 2026 au 1er nov. 2026, en cours",
            RecapText.Period(new RecapPeriodInfo("week", "2026-10-26", "2026-11-01", true, [], [], null, null), fr));
        Assert.Equal("29 oct. 2026",
            RecapText.Period(new RecapPeriodInfo("day", "2026-10-29", "2026-10-29", false, [], [], null, null), fr));
        Assert.Equal("Période incomplète\u00a0: une journée pas encore terminée, un autre manque de mesure",
            RecapText.Incomplete(["open_day", "x"], "pilotage", fr));
        Assert.Equal("Période incomplète\u00a0: un jour encore ouvert, x",
            RecapText.Incomplete(["open_day", "x"], "tech", fr));
        Assert.Equal(
            "Note\u00a0: seule une partie du trafic a été examinée (taux 0,5), une partie de l'activité a été écartée sous la charge",
            RecapText.Notes(["sampling", "shed"], 0.5, "pilotage", fr));
        Assert.Equal("Confirmée\u00a0: les détections ont nettement baissé", RecapText.Confirmation("confirmed", "tech", fr));
        Assert.Equal("Plus détecté depuis, trop tôt pour confirmer", RecapText.Confirmation("awaiting", "pilotage", fr));
        Assert.Equal("Confirmée par l'observation\u00a0: les détections ont nettement baissé",
            RecapText.Confirmation("confirmed", "pilotage", fr));
        Assert.Equal(
            "Le Hub a lu les 50\u202f000 premiers problèmes et s'est arrêté là. Resserrez les filtres pour voir les autres.",
            RecapText.Truncated("pilotage", fr));
        Assert.Equal("Sources sans volume de détection\u00a0: a, b.",
            RecapText.SourcesWithoutVolume(["a", "b"], "tech", fr));
        Assert.Equal(("Opérations inutiles", "Problèmes ouverts", "Ce qui a changé"), RecapText.Labels("pilotage", fr));
        Assert.Equal(("I/O évitables", "Findings actifs", "Ce qui a bougé"), RecapText.Labels("tech", fr));
        Assert.Equal("SQL redondant", RecapText.Type("redundant_sql", fr));
        Assert.Equal("blocking_wait", RecapText.Type("blocking_wait", fr));
        Assert.Equal("brand_new", RecapText.Gap("brand_new", "tech", fr));
    }

    [Fact]
    public void Help_gives_the_launchers_seven_french_sentences_for_each_view()
    {
        var pilotage = RecapText.Help("pilotage", HubLang.Fr);

        Assert.Equal(7, RecapText.Help("tech", HubLang.Fr).Count);
        Assert.Equal(7, pilotage.Count);
        Assert.Equal("Opérations inutiles", pilotage[1].Term);
        Assert.EndsWith(" " + RecapText.NamingHelpIn(HubLang.Fr), pilotage[5].Text, StringComparison.Ordinal);
        Assert.Equal(
            "Une équipe peut nommer ses applications et ses étapes dans le Hub, pour que ce rapport parle sa langue.",
            RecapText.NamingHelpIn(HubLang.Fr));
        Assert.Equal(RecapText.NamingHelp, RecapText.NamingHelpIn(HubLang.En));
        Assert.StartsWith("Les problèmes qui font le plus d'opérations inutiles",
            HubText.Get(HubLang.Fr, "recap.help.pilotage.prio"), StringComparison.Ordinal);
    }
}
