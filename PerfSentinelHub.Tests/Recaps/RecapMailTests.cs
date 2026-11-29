using System.Net.Mail;
using System.Text;
using PerfSentinelHub.Configuration;
using PerfSentinelHub.Recaps;
using PerfSentinelHub.Storage;

namespace PerfSentinelHub.Tests.Recaps;

/// <summary>
///     The message a subscriber receives: the management report as the one attachment, the engineering
///     view only as a link to the Hub, and nothing from the engineering snapshot in the text.
/// </summary>
public sealed class RecapMailTests
{
    private const string Id = "0123456789abcdef0123456789abcdef";
    private static readonly MailAddress Relay = new("hub@example.test");

    [Fact]
    public void The_attachment_is_the_management_report_only()
    {
        using var mail = Build(new Uri("https://hub.example/"));

        var attachment = Assert.Single(mail.Attachments);
        Assert.Equal("perf-sentinel-recap-2026-10-19-pilotage.html", attachment.Name);
        Assert.Equal("text/html", attachment.ContentType.MediaType);
        Assert.Equal("utf-8", attachment.ContentType.CharSet);
        var html = new StreamReader(attachment.ContentStream, Encoding.UTF8).ReadToEnd();
        Assert.Contains("Label OK", html, StringComparison.Ordinal);
        var everything = mail.Subject + mail.Body + html;
        foreach (var value in RecapSnapshots.Values)
            Assert.DoesNotContain(value, everything, StringComparison.Ordinal);
        foreach (var key in new[]
                 {
                     "signature", "endpoint", "template", "suggestion", "suggested_fix", "code_location",
                     "confidence", "events"
                 })
            Assert.DoesNotContain($"\"{key}\"", everything, StringComparison.Ordinal);
        Assert.Equal("Perf Sentinel Hub", mail.From!.DisplayName);
        Assert.Equal("hub@example.test", mail.From.Address);
        Assert.Equal("pm@example.test", Assert.Single(mail.To).Address);
    }

    [Fact]
    public void The_attachment_names_the_ticket_by_key_and_category_only()
    {
        using var mail = Build(new Uri("https://hub.example/"), snapshot: RecapSnapshots.WithTicket());

        var html = new StreamReader(Assert.Single(mail.Attachments).ContentStream, Encoding.UTF8).ReadToEnd();
        var everything = mail.Subject + mail.Body + html;
        Assert.Contains("Tracked in Jira: OPS-7, in progress", html, StringComparison.Ordinal);
        Assert.Contains("\"jira\":{\"issue_key\":\"OPS-7\",\"category\":\"indeterminate\"}", html,
            StringComparison.Ordinal);
        foreach (var value in new[] { RecapSnapshots.Assignee, "Dev One", "atlassian", "/browse/", "\"state\":\"linked\"" })
            Assert.DoesNotContain(value, everything, StringComparison.Ordinal);
    }

    [Fact]
    public void The_attachment_names_no_endpoint_of_an_unlabelled_row()
    {
        var snapshot = RecapSnapshots.Distinctive() with
        {
            Priorities = [RecapSnapshots.Priority(1, null)],
            Movements = new RecapMovements([RecapSnapshots.Move(null)], [], 0, [], [], [], [])
        };
        using var mail = Build(null, snapshot: snapshot);

        var html = new StreamReader(Assert.Single(mail.Attachments).ContentStream, Encoding.UTF8).ReadToEnd();

        Assert.Contains("An unnamed step in checkout-api", html, StringComparison.Ordinal);
        Assert.DoesNotContain(RecapSnapshots.Endpoint, html, StringComparison.Ordinal);
    }

    [Fact]
    public void The_engineering_view_is_a_link_when_the_hub_has_a_public_url()
    {
        using var mail = Build(new Uri("https://hub.example/"));

        Assert.Equal("Perf Sentinel recap: week 2026-10-19 to 2026-10-25", mail.Subject);
        Assert.Equal(
            [
                "Recap \"weekly-shop\" for 2026-10-19 to 2026-10-25.",
                "The management view is attached. Open it in a browser; it needs no network.",
                $"Engineering view, after signing in to the Hub: https://hub.example/recaps/{Id}/tech.html",
                "Figures are frozen at generation. CO2 is an order-of-magnitude estimate."
            ],
            Lines(mail));
    }

    [Fact]
    public void The_mail_lists_the_incidents_and_the_suspects_without_endpoint()
    {
        using var mail = Build(new Uri("https://hub.example/"), snapshot: RecapSnapshots.WithIncidents(5));

        Assert.Contains("Incidents: 7 (previous week 3), 4 OOM kill, 2 restart, 1 deploy.", Lines(mail));
        Assert.Contains("Recurring suspects:", Lines(mail));
        Assert.Contains("1. N+1 SQL, checkout-api: strong in 3 OOM kill, 1 restart, medium in 1 other incident.",
            Lines(mail));
        Assert.DoesNotContain("4. N+1 SQL", mail.Body, StringComparison.Ordinal);
        Assert.Contains("2 more in the engineering view.", Lines(mail));
        Assert.Contains("Incidents screen, after signing in to the Hub: https://hub.example/#/incidents",
            Lines(mail));
        Assert.DoesNotContain("GET /orders", mail.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("cause", mail.Body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_suspect_s_service_and_type_never_break_the_mail_into_extra_lines()
    {
        var snapshot = RecapSnapshots.WithIncidents(service: "svc\r\nBcc: x@example.test");
        snapshot = snapshot with
        {
            Incidents = snapshot.Incidents! with
            {
                Suspects = [snapshot.Incidents.Suspects[0] with { FindingType = "type\nInjected line" }]
            }
        };
        using var mail = Build(new Uri("https://hub.example/"), snapshot: snapshot);

        Assert.DoesNotContain(mail.Body.Split('\n'), line => line.StartsWith("Bcc:", StringComparison.Ordinal));
        Assert.DoesNotContain(mail.Body.Split('\n'), line => line.StartsWith("Injected", StringComparison.Ordinal));
        Assert.Contains("svc  Bcc: x@example.test", mail.Body, StringComparison.Ordinal);
    }

    // A mail client may break on the Unicode line and paragraph separators, which are not control characters.
    [Fact]
    public void A_suspect_s_service_never_carries_a_unicode_line_separator()
    {
        using var mail = Build(new Uri("https://hub.example/"),
            snapshot: RecapSnapshots.WithIncidents(service: "svc\u2028Injected\u2029line"));

        Assert.DoesNotContain('\u2028', mail.Body);
        Assert.DoesNotContain('\u2029', mail.Body);
        Assert.Contains("svc Injected line", mail.Body, StringComparison.Ordinal);
    }

    [Fact]
    public void A_french_mail_words_the_incidents_in_french()
    {
        var summary = new RecapReportSummary(
            Id, "weekly-shop", "week", "2026-10-19", "2026-10-25", [RecapViewNames.Pilotage], true, false, null,
            10_000, "fr");
        using var mail = RecapMail.Build(summary, RecapSnapshots.WithIncidents(), "pm@example.test", Relay, null,
            "fr");

        Assert.Contains("Incidents\u00a0: 7 (semaine précédente 3), 4 OOM kill, 2 redémarrage, 1 déploiement.",
            Lines(mail));
        Assert.Contains("fort dans 3 OOM kill, 1 redémarrage", mail.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("#/incidents", mail.Body, StringComparison.Ordinal);
    }

    [Fact]
    public void A_mail_has_no_incident_line_without_incidents()
    {
        using var mail = Build(new Uri("https://hub.example/"));

        Assert.DoesNotContain("Incidents", mail.Body, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_a_public_url_the_mail_says_why_there_is_no_link()
    {
        using var mail = Build(null);

        Assert.Contains(
            "No link to the engineering view: the Hub has no public address set (Hub:Recaps:PublicUrl).",
            Lines(mail));
        Assert.DoesNotContain("tech.html", mail.Body, StringComparison.Ordinal);
    }

    [Fact]
    public void A_tech_only_subscription_attaches_nothing()
    {
        using var mail = Build(new Uri("https://hub.example/"), [RecapViewNames.Tech]);

        Assert.Empty(mail.Attachments);
        Assert.DoesNotContain("attached", mail.Body, StringComparison.Ordinal);
        Assert.Contains($"https://hub.example/recaps/{Id}/tech.html", mail.Body, StringComparison.Ordinal);
    }

    [Fact]
    public void A_management_only_subscription_has_no_engineering_line()
    {
        using var mail = Build(null, [RecapViewNames.Pilotage]);

        Assert.Single(mail.Attachments);
        Assert.DoesNotContain("engineering", mail.Body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void An_incomplete_period_says_so_in_the_subject_and_the_body()
    {
        using var mail = Build(null, complete: false);

        Assert.Equal("Perf Sentinel recap: week 2026-10-19 to 2026-10-25 (incomplete)", mail.Subject);
        Assert.Equal(
            "Some days of this period are incomplete, so the comparison with the previous period is not exact.",
            Lines(mail)[1]);
    }

    [Fact]
    public void A_french_address_gets_a_french_mail()
    {
        using var mail = Build(new Uri("https://hub.example/"), complete: false, language: "fr", lang: "fr");

        Assert.Equal("Récap Perf Sentinel\u00a0: semaine du 19 oct. 2026 au 25 oct. 2026 (période incomplète)",
            mail.Subject);
        Assert.Equal(
            [
                "Récap «\u00a0weekly-shop\u00a0» pour la semaine du 19 oct. 2026 au 25 oct. 2026.",
                "Certains jours de cette période sont incomplets\u00a0: la comparaison avec la période précédente "
                + "n'est donc pas exacte.",
                "Le rapport Pilotage est en pièce jointe. Ouvrez-le dans un navigateur, il fonctionne sans réseau.",
                $"Vue Technique, après connexion au Hub\u00a0: https://hub.example/recaps/{Id}/tech.html",
                "Les chiffres sont figés au moment où le rapport est produit. Le CO2 est une estimation, un ordre "
                + "de grandeur."
            ],
            Lines(mail));
        var html = new StreamReader(Assert.Single(mail.Attachments).ContentStream, Encoding.UTF8).ReadToEnd();
        Assert.Contains("<html lang=\"fr\" ", html, StringComparison.Ordinal);
        Assert.Equal("perf-sentinel-recap-2026-10-19-pilotage.html", Assert.Single(mail.Attachments).Name);
    }

    [Fact]
    public void A_french_mail_without_a_public_url_says_why_there_is_no_link()
    {
        using var mail = Build(null, language: "fr", lang: "fr");

        Assert.Contains(
            "Pas de lien vers la vue Technique\u00a0: le Hub n'a pas d'adresse publique (Hub:Recaps:PublicUrl).",
            Lines(mail));
    }

    [Theory]
    [InlineData("day", "2026-10-29", "2026-10-29", "journée du 29 oct. 2026", "pour la journée du 29 oct. 2026.")]
    [InlineData("month", "2026-10-01", "2026-10-31", "octobre 2026", "pour octobre 2026.")]
    public void A_french_mail_names_its_period(string kind, string from, string to, string subject, string intro)
    {
        using var mail = Build(null, language: "fr", lang: "fr", kind: kind, from: from, to: to);

        Assert.Equal("Récap Perf Sentinel\u00a0: " + subject, mail.Subject);
        Assert.Equal("Récap «\u00a0weekly-shop\u00a0» " + intro, Lines(mail)[0]);
    }

    [Fact]
    public void An_english_address_of_a_french_subscription_gets_english()
    {
        using var mail = Build(new Uri("https://hub.example/"), language: "fr", lang: "en");

        Assert.Equal("Perf Sentinel recap: week 2026-10-19 to 2026-10-25", mail.Subject);
        Assert.Equal(
            [
                "Recap \"weekly-shop\" for 2026-10-19 to 2026-10-25.",
                "The management view is attached. Open it in a browser; it needs no network.",
                $"Engineering view, after signing in to the Hub: https://hub.example/recaps/{Id}/tech.html?lang=en",
                "Figures are frozen at generation. CO2 is an order-of-magnitude estimate."
            ],
            Lines(mail));
        var html = new StreamReader(Assert.Single(mail.Attachments).ContentStream, Encoding.UTF8).ReadToEnd();
        Assert.Contains("<html lang=\"en\" ", html, StringComparison.Ordinal);
    }

    [Fact]
    public void A_french_address_of_an_english_subscription_links_the_french_page()
    {
        using var mail = Build(new Uri("https://hub.example/"), "fr");

        Assert.Contains($"https://hub.example/recaps/{Id}/tech.html?lang=fr", mail.Body, StringComparison.Ordinal);
    }

    private static string[] Lines(MailMessage mail)
    {
        return mail.Body.Split('\n', StringSplitOptions.RemoveEmptyEntries);
    }

    private static MailMessage Build(
        Uri? publicUrl, string[]? views = null, bool complete = true, RecapSnapshot? snapshot = null)
    {
        var summary = new RecapReportSummary(
            Id, "weekly-shop", "week", "2026-10-19", "2026-10-25",
            views ?? [RecapViewNames.Pilotage, RecapViewNames.Tech], complete, false, null, 10_000);
        return RecapMail.Build(summary, snapshot ?? RecapSnapshots.Distinctive(), "pm@example.test", Relay, publicUrl);
    }

    // A report frozen in the subscription's language, mailed to an address that reads lang.
    private static MailMessage Build(
        Uri? publicUrl, string lang, string language = "en", bool complete = true, string kind = "week",
        string from = "2026-10-19", string to = "2026-10-25")
    {
        var summary = new RecapReportSummary(
            Id, "weekly-shop", kind, from, to, [RecapViewNames.Pilotage, RecapViewNames.Tech], complete, false, null,
            10_000, language);
        return RecapMail.Build(summary, RecapSnapshots.Distinctive(), "pm@example.test", Relay, publicUrl, lang);
    }
}
