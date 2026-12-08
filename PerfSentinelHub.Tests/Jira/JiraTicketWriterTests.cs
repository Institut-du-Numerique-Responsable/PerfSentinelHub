using PerfSentinelHub.Jira;
using PerfSentinelHub.Recaps;

namespace PerfSentinelHub.Tests.Jira;

public sealed class JiraTicketWriterTests
{
    private const string Template = "SELECT * FROM order_line WHERE order_id = ?";

    private static readonly JiraTicketFacts Base = new(
        "n_plus_one_sql", "orders-api", null, "GET /api/orders", null,
        Template, 1234, null,
        null, null, null,
        "n_plus_one_sql:orders-api:abc123", null, "robin", null, "en");

    private static int Day(string iso)
    {
        return DateOnly.ParseExact(iso, "yyyy-MM-dd").DayNumber - new DateOnly(1970, 1, 1).DayNumber;
    }

    // Each block as the plain text a reader sees, the code block in braces.
    private static List<string> Plain(JiraText text)
    {
        return
        [
            .. text.Blocks.Select(block => block switch
            {
                JiraParagraph paragraph => string.Concat(paragraph.Spans.Select(span => span.Text)),
                JiraCode code => "{" + code.Text + "}",
                _ => throw new InvalidOperationException()
            })
        ];
    }

    [Fact]
    public void The_summary_leads_with_the_endpoint_and_ends_with_the_type_label()
    {
        Assert.Equal("GET /api/orders: " + Template + " (N+1 SQL)", JiraTicketWriter.Summary(Base));
    }

    [Fact]
    public void The_french_summary_uses_the_french_separator_and_type_label()
    {
        var facts = Base with { FindingType = "slow_sql", Language = "fr" };

        Assert.Equal("GET /api/orders : " + Template + " (SQL lent)", JiraTicketWriter.Summary(facts));
    }

    [Fact]
    public void Without_an_endpoint_the_service_leads_the_summary()
    {
        var facts = Base with { Endpoint = null };

        Assert.Equal("orders-api: " + Template + " (N+1 SQL)", JiraTicketWriter.Summary(facts));
    }

    [Fact]
    public void Without_a_template_the_summary_is_the_place_and_the_type()
    {
        var facts = Base with { Template = null };

        Assert.Equal("GET /api/orders (N+1 SQL)", JiraTicketWriter.Summary(facts));
    }

    [Fact]
    public void An_unknown_finding_type_is_shown_as_the_engine_wrote_it()
    {
        Assert.EndsWith("(blocking_wait)", JiraTicketWriter.Summary(Base with { FindingType = "blocking_wait" }));
    }

    [Fact]
    public void The_template_is_cut_to_120_characters_in_the_summary()
    {
        var facts = Base with { Template = new string('a', 300) };

        var summary = JiraTicketWriter.Summary(facts);

        Assert.Equal("GET /api/orders: " + new string('a', 119) + "\u2026 (N+1 SQL)", summary);
    }

    [Fact]
    public void A_long_summary_is_cut_to_255_characters_and_keeps_the_type_label()
    {
        var facts = Base with { Endpoint = "GET /" + new string('x', 400) };

        var summary = JiraTicketWriter.Summary(facts);

        Assert.Equal(255, summary.Length);
        Assert.EndsWith("\u2026 (N+1 SQL)", summary);
    }

    [Fact]
    public void A_cut_never_splits_a_surrogate_pair()
    {
        var facts = Base with { Template = new string('a', 118) + "\U0001F600\U0001F600" };

        var summary = JiraTicketWriter.Summary(facts);

        Assert.Equal("GET /api/orders: " + new string('a', 118) + "\u2026 (N+1 SQL)", summary);
    }

    [Fact]
    public void The_summary_has_no_control_character()
    {
        var facts = Base with { Endpoint = "GET /a\nb\tc\a\r\n d", Template = "x\u2028y\u0085z" };

        var summary = JiraTicketWriter.Summary(facts);

        Assert.Equal("GET /a b c d: x y z (N+1 SQL)", summary);
        Assert.DoesNotContain(summary, char.IsControl);
    }

    [Fact]
    public void The_description_carries_the_template_as_a_code_block()
    {
        var description = JiraTicketWriter.Description(Base);

        Assert.Contains(new JiraCode(Template), description.Blocks);
    }

    [Fact]
    public void The_description_follows_the_documented_order()
    {
        var facts = Base with
        {
            ServiceLabel = "Orders",
            EndpointLabel = "Order list",
            Co2 = new Co2Estimate(40, 0, null),
            Suggestion = "Batch the lookups",
            SuggestedFix = "Use a join",
            CodeLocation = "OrderRepo.load (OrderRepo.cs:42)",
            HubLink = new Uri("https://hub.example.com/#/findings/abc"),
            Resume = new JiraResumeFacts("PERF-7", Day("2026-11-20"), 3)
        };

        var plain = Plain(JiraTicketWriter.Description(facts));

        Assert.Equal(
        [
            "Service: orders-api (Orders)",
            "Endpoint: GET /api/orders (Order list)",
            "Template or target:",
            "{" + Template + "}",
            "Avoidable I/O over the period: 1,234",
            "Carbon: ~40 g CO2e, estimate",
            "Suggestion: Batch the lookups",
            "Suggested fix: Use a join",
            "Code location: OrderRepo.load (OrderRepo.cs:42)",
            "Signature: n_plus_one_sql:orders-api:abc123",
            "Open in Perf Sentinel Hub",
            "Taken from Perf Sentinel Hub by robin",
            "This ticket resumes PERF-7, marked done on 2026-11-20. Perf Sentinel has detected the finding 3 times since."
        ], plain);
    }

    [Fact]
    public void Absent_facts_leave_their_lines_out()
    {
        var facts = Base with { Endpoint = null, Template = null, Co2 = null };

        var plain = Plain(JiraTicketWriter.Description(facts));

        Assert.Equal(
        [
            "Service: orders-api",
            "Avoidable I/O over the period: 1,234",
            "Signature: n_plus_one_sql:orders-api:abc123",
            "Taken from Perf Sentinel Hub by robin"
        ], plain);
    }

    [Fact]
    public void The_description_link_points_to_the_hub_and_the_code_values_are_code_spans()
    {
        var hub = new Uri("https://hub.example.com/#/findings/abc");

        var blocks = JiraTicketWriter.Description(Base with { HubLink = hub, CodeLocation = "A.cs:1" }).Blocks;

        var link = blocks.OfType<JiraParagraph>().SelectMany(paragraph => paragraph.Spans).Single(span => span.Link is not null);
        Assert.Equal(hub, link.Link);
        var signature = blocks.OfType<JiraParagraph>().SelectMany(paragraph => paragraph.Spans)
            .Single(span => span.Text == Base.Signature);
        Assert.True(signature.Code);
    }

    // The estimate arrives rounded by RecapCo2.Estimate, the line only words it.
    [Theory]
    [InlineData(0.4, "Carbon: < 1 g CO2e, estimate")]
    [InlineData(4.0, "Carbon: ~4 g CO2e, estimate")]
    [InlineData(10.0, "Carbon: ~10 g CO2e, estimate")]
    [InlineData(2000.0, "Carbon: ~2 kg CO2e, estimate")]
    public void The_carbon_line_follows_the_recap_rounding(double grams, string expected)
    {
        var plain = Plain(JiraTicketWriter.Description(Base with { Co2 = new Co2Estimate(grams, 0, null) }));

        Assert.Contains(expected, plain);
    }

    [Fact]
    public void A_zero_carbon_estimate_leaves_the_line_out()
    {
        var plain = Plain(JiraTicketWriter.Description(Base with { Co2 = new Co2Estimate(0, 0, null) }));

        Assert.DoesNotContain(plain, line => line.StartsWith("Carbon", StringComparison.Ordinal));
    }

    [Fact]
    public void The_carbon_line_says_at_least_when_a_source_lacks_a_coefficient()
    {
        var plain = Plain(JiraTicketWriter.Description(Base with { Co2 = new Co2Estimate(2000, 1, null) }));

        Assert.Contains("Carbon: at least ~2 kg CO2e, estimate, 1 source without a coefficient", plain);
    }

    [Fact]
    public void The_carbon_line_counts_the_days_without_a_coefficient()
    {
        var estimate = new Co2Estimate(2000, 2, null, 3);

        var plain = Plain(JiraTicketWriter.Description(Base with { Co2 = estimate }));

        Assert.Contains("Carbon: at least ~2 kg CO2e, estimate, 2 sources without a coefficient on 3 days", plain);
    }

    [Fact]
    public void The_carbon_line_says_partial_estimate_under_a_gram_with_a_source_missing()
    {
        var plain = Plain(JiraTicketWriter.Description(Base with { Co2 = new Co2Estimate(0.4, 1, null) }));

        Assert.Contains("Carbon: < 1 g CO2e, partial estimate, 1 source without a coefficient", plain);
    }

    [Fact]
    public void The_carbon_line_shows_the_range_and_the_proxy_basis()
    {
        var estimate = new Co2Estimate(500, 0, null, LowGrams: 100, HighGrams: 5000, Basis: RecapCo2.ProxyBasis);

        var plain = Plain(JiraTicketWriter.Description(Base with { Co2 = estimate }));

        Assert.Contains("Carbon: 100 g to 5 kg CO2e, estimate, from the I/O proxy, uncertainty ×/÷10", plain);
    }

    [Fact]
    public void The_carbon_line_puts_the_basis_before_the_missing_sources()
    {
        var estimate = new Co2Estimate(500, 1, null, LowGrams: 100, HighGrams: 5000, Basis: RecapCo2.MixedBasis);

        var plain = Plain(JiraTicketWriter.Description(Base with { Co2 = estimate }));

        Assert.Contains(
            "Carbon: at least 100 g to 5 kg CO2e, estimate, energy from mixed sources, 1 source without a coefficient",
            plain);
    }

    [Fact]
    public void The_carbon_line_leaves_the_basis_out_without_a_range()
    {
        var estimate = new Co2Estimate(500, 0, null, Basis: RecapCo2.ProxyBasis);

        var plain = Plain(JiraTicketWriter.Description(Base with { Co2 = estimate }));

        Assert.Contains("Carbon: ~500 g CO2e, estimate", plain);
    }

    [Fact]
    public void The_french_carbon_line_says_au_moins_the_range_and_its_basis()
    {
        var estimate = new Co2Estimate(500, 1, null, LowGrams: 100, HighGrams: 5000, Basis: RecapCo2.ProxyBasis);

        var plain = Plain(JiraTicketWriter.Description(Base with { Co2 = estimate, Language = "fr" }));

        Assert.Contains("Carbone : au moins 100 g à 5 kg CO2e, estimation, calculée au proxy d'E/S, incertitude ×/÷10, 1 source sans coefficient", plain);
    }

    [Theory]
    [InlineData(2000.0, "Carbone : au moins ~2 kg CO2e, estimation, 1 source sans coefficient")]
    [InlineData(0.4, "Carbone : < 1 g CO2e, estimation partielle, 1 source sans coefficient")]
    public void The_french_carbon_line_says_au_moins_or_estimation_partielle(double grams, string expected)
    {
        var facts = Base with { Co2 = new Co2Estimate(grams, 1, null), Language = "fr" };

        Assert.Contains(expected, Plain(JiraTicketWriter.Description(facts)));
    }

    [Fact]
    public void The_french_description_reads_in_french()
    {
        var facts = Base with
        {
            Language = "fr",
            ServiceLabel = "Commandes",
            Co2 = new Co2Estimate(0.4, 0, null),
            Suggestion = "Grouper les lectures",
            Resume = new JiraResumeFacts("PERF-7", Day("2026-11-01"), 1)
        };

        var plain = Plain(JiraTicketWriter.Description(facts));

        Assert.Equal(
        [
            "Service : orders-api (Commandes)",
            "Endpoint : GET /api/orders",
            "Gabarit ou cible :",
            "{" + Template + "}",
            "I/O évitables sur la période : 1\u202F234",
            "Carbone : < 1 g CO2e, estimation",
            "Suggestion : Grouper les lectures",
            "Signature : n_plus_one_sql:orders-api:abc123",
            "Pris depuis Perf Sentinel Hub par robin",
            "Ce ticket reprend PERF-7, marqué terminé le 1er nov. 2026. Perf Sentinel a détecté le finding 1 fois depuis."
        ], plain);
    }

    [Fact]
    public void A_resume_paragraph_cites_the_previous_ticket_and_one_detection_is_singular()
    {
        var facts = Base with { Resume = new JiraResumeFacts("PERF-7", Day("2026-11-20"), 1) };

        var plain = Plain(JiraTicketWriter.Description(facts));

        Assert.Equal("This ticket resumes PERF-7, marked done on 2026-11-20. Perf Sentinel has detected the finding 1 time since.", plain[^1]);
        Assert.DoesNotContain(Plain(JiraTicketWriter.Description(Base)), line => line.Contains("resumes", StringComparison.Ordinal));
    }

    [Fact]
    public void A_resume_with_no_previous_ticket_says_when_the_Hub_marked_it_done()
    {
        var facts = Base with { Resume = new JiraResumeFacts(null, Day("2026-11-20"), 2) };

        Assert.Equal("This ticket resumes a fix marked done on 2026-11-20 in Perf Sentinel Hub. Perf Sentinel has " +
                     "detected the finding 2 times since.", Plain(JiraTicketWriter.Description(facts))[^1]);
        Assert.Equal("Ce ticket reprend un correctif marqué terminé le 20 nov. 2026 dans Perf Sentinel Hub. Perf " +
                     "Sentinel a détecté le finding 2 fois depuis.",
            Plain(JiraTicketWriter.Description(facts with { Language = "fr" }))[^1]);
    }

    [Fact]
    public void A_name_that_looks_like_a_placeholder_is_shown_as_written()
    {
        var facts = Base with
        {
            TakenBy = "{by} {day}",
            Resume = new JiraResumeFacts("{count}", Day("2026-11-20"), 3)
        };

        var plain = Plain(JiraTicketWriter.Description(facts));

        Assert.Contains("Taken from Perf Sentinel Hub by {by} {day}", plain);
        Assert.Contains("This ticket resumes {count}, marked done on 2026-11-20. Perf Sentinel has detected the finding 3 times since.", plain);
    }

    [Fact]
    public void An_unknown_language_reads_in_english()
    {
        Assert.Equal(JiraTicketWriter.Summary(Base), JiraTicketWriter.Summary(Base with { Language = "de" }));
        Assert.Equal(Plain(JiraTicketWriter.Description(Base)), Plain(JiraTicketWriter.Description(Base with { Language = "de" })));
    }

    [Theory]
    [InlineData("confirmed", "fr", "Perf Sentinel ne détecte plus ce finding depuis le 20 nov. 2026")]
    [InlineData("contradicted", "fr", "Encore détecté le 20 nov. 2026, 3 fois, après le passage à terminé")]
    [InlineData("came_back", "fr", "De nouveau détecté le 20 nov. 2026 après un jour propre")]
    [InlineData("confirmed", "en", "Perf Sentinel has not detected this finding since 2026-11-20")]
    [InlineData("contradicted", "en", "Still detected on 2026-11-20, 3 times, after it was marked done")]
    [InlineData("came_back", "en", "Detected again on 2026-11-20 after a clean day")]
    public void A_verdict_comment_is_the_text_of_the_spec(string verdict, string language, string expected)
    {
        var comment = JiraTicketWriter.VerdictComment(verdict, Day("2026-11-20"), 3, null, language);

        Assert.Equal([expected], Plain(comment));
    }

    [Fact]
    public void A_contradicted_comment_counts_one_detection_in_the_singular()
    {
        var comment = JiraTicketWriter.VerdictComment("contradicted", Day("2026-11-20"), 1, null, "en");

        Assert.Equal(["Still detected on 2026-11-20, 1 time, after it was marked done"], Plain(comment));
    }

    [Fact]
    public void A_verdict_comment_carries_a_link_to_the_hub_when_there_is_one()
    {
        var hub = new Uri("https://hub.example.com/#/findings/abc");

        var comment = JiraTicketWriter.VerdictComment("came_back", Day("2026-11-20"), 0, hub, "fr");

        Assert.Equal(["De nouveau détecté le 20 nov. 2026 après un jour propre", "Ouvrir dans Perf Sentinel Hub"], Plain(comment));
        Assert.Equal(hub, Assert.Single(((JiraParagraph)comment.Blocks[1]).Spans).Link);
    }

    [Theory]
    [InlineData("awaiting")]
    [InlineData("")]
    [InlineData("other")]
    public void A_state_that_has_no_comment_is_refused(string verdict)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            JiraTicketWriter.VerdictComment(verdict, Day("2026-11-20"), 1, null, "en"));
    }
}
