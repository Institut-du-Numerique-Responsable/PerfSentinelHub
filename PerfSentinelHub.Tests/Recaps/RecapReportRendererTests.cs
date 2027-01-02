using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using PerfSentinelHub.Api;
using PerfSentinelHub.Localization;
using PerfSentinelHub.Recaps;

namespace PerfSentinelHub.Tests.Recaps;

public sealed partial class RecapReportRendererTests
{
    // The script the renderer pins, spelled out here so a change to it fails a test.
    private const string ThemeScript =
        "if(matchMedia('(prefers-color-scheme: dark)').matches)document.documentElement.dataset.theme='dark';";

    // The Hub's own source-generated options, so a test reads the JSON the Hub writes.
    private static readonly JsonSerializerOptions Wire = HubJsonContext.Default.Options;

    private static string Html(RecapSnapshot snapshot)
    {
        return Encoding.UTF8.GetString(RecapReportRenderer.Render(snapshot));
    }

    private static string Decoded(string html)
    {
        return WebUtility.HtmlDecode(html);
    }

    private static string Management()
    {
        return Html(RecapViews.Frozen(RecapSnapshots.Distinctive()));
    }

    /// <summary>What a reader sees: no script, no style, no tag, entities decoded.</summary>
    private static string Visible(string html)
    {
        var body = ScriptOrStyle().Replace(html, " ");
        // A <time> sits inside a sentence; any other tag breaks the words around it.
        return WebUtility.HtmlDecode(Tag().Replace(TimeTag().Replace(body, ""), " "));
    }

    private static List<string> ExecutableScripts(string html)
    {
        return
        [
            .. Script().Matches(html).Where(match =>
                    !match.Groups[1].Value.Contains("type=\"application/json\"", StringComparison.Ordinal))
                .Select(match => match.Groups[2].Value)
        ];
    }

    private static string Island(string html)
    {
        return DataIsland().Match(html).Groups[1].Value;
    }

    private static string Hash(string script)
    {
        return "'sha256-" + Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(script))) + "'";
    }

    [Fact]
    public void The_french_management_report_uses_no_technical_word()
    {
        var html = Encoding.UTF8.GetString(
            RecapReportRenderer.Render(RecapViews.Frozen(RecapSnapshots.Distinctive(3)), HubLang.Fr));
        // The service a team runs is a value the report shows, not a word it chose.
        var visible = Visible(html).Replace("checkout-api", "", StringComparison.Ordinal);

        RecapSentencesTests.AssertPlainFrench(visible);
        Assert.Contains("Ce qui a changé", visible, StringComparison.Ordinal);
        Assert.Contains(RecapSentences.For("n_plus_one_sql", HubLang.Fr), visible, StringComparison.Ordinal);
    }

    [Fact]
    public void The_engineering_report_shows_the_incidents_and_the_recurring_suspects()
    {
        var visible = Visible(Html(RecapSnapshots.WithIncidents()));

        Assert.Contains("Incidents", visible, StringComparison.Ordinal);
        Assert.Contains("previous week 3", visible, StringComparison.Ordinal);
        Assert.Contains("4 OOM kill, 2 restart, 1 deploy", visible, StringComparison.Ordinal);
        Assert.Contains("Recurring suspects", visible, StringComparison.Ordinal);
        Assert.Contains("N+1 SQL", visible, StringComparison.Ordinal);
        Assert.Contains("GET /orders", visible, StringComparison.Ordinal);
        Assert.Contains("Strong in 3 OOM kill, 1 restart", visible, StringComparison.Ordinal);
        Assert.Contains("medium in 1 other incident", visible, StringComparison.Ordinal);
        Assert.Contains("href=\"/#/incidents\"", Html(RecapSnapshots.WithIncidents()), StringComparison.Ordinal);
        // The link opens the screen, not one incident: its words say so.
        Assert.Contains("Open the Incidents screen", visible, StringComparison.Ordinal);
        Assert.DoesNotContain("cause", visible, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void The_engineering_report_says_the_suspects_it_left_out()
    {
        var snapshot = RecapSnapshots.WithIncidents();
        snapshot = snapshot with { Incidents = snapshot.Incidents! with { MoreSuspects = 4 } };

        Assert.Contains("…and 4 more, not listed.", Visible(Html(snapshot)), StringComparison.Ordinal);
    }

    [Fact]
    public void A_suspect_never_strong_reads_medium_without_other()
    {
        var snapshot = RecapSnapshots.WithIncidents();
        var suspect = snapshot.Incidents!.Suspects[0] with
        {
            Strong = 0,
            Medium = 2,
            StrongByKind = new Dictionary<string, int>()
        };
        snapshot = snapshot with { Incidents = snapshot.Incidents with { Suspects = [suspect] } };

        Assert.Contains("Medium in 2 incidents", Visible(Html(snapshot)), StringComparison.Ordinal);
        Assert.Contains("Moyen dans 2 incidents",
            Visible(Encoding.UTF8.GetString(RecapReportRenderer.Render(snapshot, HubLang.Fr))),
            StringComparison.Ordinal);
    }

    [Fact]
    public void A_suspect_with_no_strong_and_no_medium_incident_renders_without_a_why()
    {
        var snapshot = RecapSnapshots.WithIncidents();
        var suspect = snapshot.Incidents!.Suspects[0] with
        {
            Strong = 0,
            Medium = 0,
            StrongByKind = new Dictionary<string, int>()
        };
        snapshot = snapshot with { Incidents = snapshot.Incidents with { Suspects = [suspect] } };

        var visible = Visible(Html(snapshot));

        Assert.Contains("N+1 SQL", visible, StringComparison.Ordinal);
        Assert.Contains("Open the Incidents screen", visible, StringComparison.Ordinal);
    }

    [Fact]
    public void The_incidents_tile_is_labelled_apart_from_its_section_heading()
    {
        var html = Html(RecapSnapshots.WithIncidents());
        var french = Encoding.UTF8.GetString(RecapReportRenderer.Render(RecapSnapshots.WithIncidents(), HubLang.Fr));

        Assert.Contains("<span class=\"tile-label\">This period", html, StringComparison.Ordinal);
        Assert.Contains("<span class=\"tile-label\">Sur la p", french, StringComparison.Ordinal);
    }

    [Fact]
    public void The_french_report_words_the_suspects_without_a_cause()
    {
        var html = Encoding.UTF8.GetString(RecapReportRenderer.Render(RecapSnapshots.WithIncidents(), HubLang.Fr));
        var visible = Visible(html);

        Assert.Contains("Suspects récurrents", visible, StringComparison.Ordinal);
        Assert.Contains("3 OOM kill, 1 redémarrage", visible, StringComparison.Ordinal);
        Assert.Contains("Fort dans", visible, StringComparison.Ordinal);
        Assert.Contains("Ouvrir l'écran des incidents", visible, StringComparison.Ordinal);
        Assert.DoesNotContain("cause", visible, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_suspect_s_service_is_encoded()
    {
        var html = Html(RecapSnapshots.WithIncidents(service: "<img src=x>"));

        Assert.DoesNotContain("<img src=x>", html.Split("<script type=\"application/json\"")[0],
            StringComparison.Ordinal);
        Assert.Contains("&lt;img src=x&gt;", html, StringComparison.Ordinal);
    }

    [Fact]
    public void The_management_report_keeps_three_suspects_without_endpoint_or_link()
    {
        var html = Html(RecapViews.Frozen(RecapSnapshots.WithIncidents(5)));
        var visible = Visible(html);

        Assert.Contains("Recurring suspects", visible, StringComparison.Ordinal);
        Assert.Equal(3, StrongIn().Count(visible));
        Assert.Contains("2 more in the engineering view.", visible, StringComparison.Ordinal);
        Assert.DoesNotContain("GET /orders", visible, StringComparison.Ordinal);
        Assert.DoesNotContain("#/incidents", html.Split("<script type=\"application/json\"")[0],
            StringComparison.Ordinal);
    }

    [Fact]
    public void No_incident_block_without_incidents_or_suspects()
    {
        var empty = RecapSnapshots.Distinctive() with
        {
            Incidents = new RecapIncidents(0, 0, new Dictionary<string, int>(), [], 0)
        };

        foreach (var snapshot in new[] { RecapSnapshots.Distinctive(), empty })
            Assert.DoesNotContain("Recurring suspects", Visible(Html(snapshot)), StringComparison.Ordinal);
        Assert.DoesNotContain("<h2 class=\"section-head\">Incidents", Html(empty), StringComparison.Ordinal);
    }

    [Fact]
    public void A_french_report_says_lang_fr()
    {
        var html = Encoding.UTF8.GetString(RecapReportRenderer.Render(RecapSnapshots.Distinctive(), HubLang.Fr));

        Assert.StartsWith("<!doctype html>\n<html lang=\"fr\" data-theme=\"light\">", html, StringComparison.Ordinal);
        Assert.Contains("<title>Récap Perf Sentinel, du 26 oct. 2026 au 1er nov. 2026</title>",
            WebUtility.HtmlDecode(html),
            StringComparison.Ordinal);
        Assert.Contains("<time datetime=\"2026-10-29T14:32:05Z\">29/10/2026 14:32 UTC</time>", html,
            StringComparison.Ordinal);
        // The engine's own suggestion stays English, and says so.
        Assert.Contains("<p class=\"suggest\" lang=\"en\">", html, StringComparison.Ordinal);
        // Its own time script, hashed in its own policy, while the English policy keeps its two.
        var policy = RecapReportRenderer.ContentSecurityPolicyFor(HubLang.Fr);
        foreach (var script in ExecutableScripts(html))
            Assert.Contains(Hash(script), policy, StringComparison.Ordinal);
        Assert.Equal(RecapReportRenderer.ContentSecurityPolicy,
            RecapReportRenderer.ContentSecurityPolicyFor(HubLang.En));
        Assert.NotEqual(RecapReportRenderer.ContentSecurityPolicy, policy);
    }

    [Fact]
    public void An_old_report_renders_as_it_did()
    {
        // Frozen before the language existed: no language reads English, and a type this Hub does not
        // know keeps the English sentence its snapshot stored.
        const string stored = "The application waits on something this Hub has no sentence for.";
        var old = RecapSnapshots.Distinctive() with
        {
            Priorities = [RecapSnapshots.Priority(1, null) with { FindingType = "blocking_wait", Plain = stored }]
        };

        var html = RecapReportRenderer.Render(RecapViews.Frozen(old));

        Assert.Equal(html, RecapReportRenderer.Render(RecapViews.Frozen(old)));
        Assert.Contains(stored, Visible(Encoding.UTF8.GetString(html)), StringComparison.Ordinal);
        Assert.Contains(stored,
            Visible(Encoding.UTF8.GetString(RecapReportRenderer.Render(RecapViews.Frozen(old), HubLang.Fr))),
            StringComparison.Ordinal);
        Assert.StartsWith("<!doctype html>\n<html lang=\"en\"", Encoding.UTF8.GetString(html),
            StringComparison.Ordinal);
        // Frozen before the CO2 range: no range, no basis, no comparison.
        var visible = Visible(Encoding.UTF8.GetString(html));
        Assert.DoesNotContain(" to ", Co2TileOf(Encoding.UTF8.GetString(html)), StringComparison.Ordinal);
        Assert.DoesNotContain("proxy", visible, StringComparison.Ordinal);
        Assert.DoesNotContain("(stable)", visible, StringComparison.Ordinal);
    }

    [Fact]
    public void The_report_loads_nothing_from_outside()
    {
        foreach (var html in new[] { Html(RecapSnapshots.Distinctive(12)), Management() })
        {
            Assert.DoesNotContain("<link", html, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("src=", html, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("@import", html, StringComparison.OrdinalIgnoreCase);
            foreach (Match match in UrlCall().Matches(html))
                Assert.StartsWith("data:", html[(match.Index + 4)..], StringComparison.Ordinal);
        }
    }

    [Fact]
    public void The_data_island_reads_back_as_the_snapshot()
    {
        var snapshot = RecapSnapshots.Distinctive(3);

        var back = JsonSerializer.Deserialize<RecapSnapshot>(Island(Html(snapshot)), Wire);

        Assert.NotNull(back);
        Assert.Equal(JsonSerializer.Serialize(snapshot, Wire), JsonSerializer.Serialize(back, Wire));
    }

    [Fact]
    public void Markup_in_a_finding_is_escaped()
    {
        const string template = "</script><img src=x onerror=alert(1)>";
        var snapshot = RecapSnapshots.Distinctive() with
        {
            Priorities = [RecapSnapshots.Priority(1, template: template)]
        };

        var html = Html(snapshot);

        Assert.DoesNotContain("<img", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("&lt;/script&gt;", html, StringComparison.Ordinal);
        var back = JsonSerializer.Deserialize<RecapSnapshot>(Island(html), Wire);
        Assert.Equal(template, back!.Priorities[0].Template);
    }

    [Fact]
    public void A_javascript_reference_url_is_not_a_link()
    {
        var priority = RecapSnapshots.Priority(1) with
        {
            SuggestedFix = new RecapFix("fix it", null, "javascript:alert(1)")
        };

        var html = Html(RecapSnapshots.Distinctive() with { Priorities = [priority] });

        Assert.DoesNotContain("href=\"javascript:", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Reference: javascript:alert(1)", Visible(html), StringComparison.Ordinal);
    }

    [Fact]
    public void An_http_reference_url_is_a_link()
    {
        Assert.Contains("<a href=\"https://example.test/ref\"", Html(RecapSnapshots.Distinctive()),
            StringComparison.Ordinal);
    }

    [Fact]
    public void The_csp_hash_matches_the_inline_script()
    {
        var scripts = ExecutableScripts(Html(RecapSnapshots.Distinctive()));

        // The theme script and the time script, and nothing else can run.
        Assert.Equal(2, scripts.Count);
        Assert.Equal(ThemeScript, scripts[0]);
        Assert.Contains(Hash(ThemeScript), RecapReportRenderer.ContentSecurityPolicy, StringComparison.Ordinal);
        Assert.StartsWith(
            "default-src 'none'; style-src 'unsafe-inline'; script-src ", RecapReportRenderer.ContentSecurityPolicy,
            StringComparison.Ordinal);
        Assert.EndsWith(
            "; img-src data:; base-uri 'none'; form-action 'none'; frame-ancestors 'self'",
            RecapReportRenderer.ContentSecurityPolicy, StringComparison.Ordinal);
    }

    [Fact]
    public void The_csp_lists_both_inline_scripts()
    {
        var policy = RecapReportRenderer.ContentSecurityPolicy;

        foreach (var script in ExecutableScripts(Html(RecapSnapshots.Distinctive())))
            Assert.Contains(Hash(script), policy, StringComparison.Ordinal);
        Assert.Equal(2, ScriptHash().Count(policy));
    }

    [Fact]
    public void Times_are_utc_without_script()
    {
        var html = Html(RecapSnapshots.Distinctive());

        Assert.Contains("<time datetime=\"2026-10-29T14:32:05Z\">2026-10-29 14:32 UTC</time>", html,
            StringComparison.Ordinal);
        Assert.Contains("Frozen on 2026-10-29 14:32 UTC.", Visible(html), StringComparison.Ordinal);
        var times = TimeElement().Matches(html);
        Assert.NotEmpty(times);
        foreach (Match time in times)
            Assert.Matches("""^<time datetime="\d{4}-\d\d-\d\dT\d\d:\d\d:\d\dZ">\d{4}-\d\d-\d\d \d\d:\d\d UTC</time>$""",
                time.Value);
    }

    [Fact]
    public void The_management_report_carries_no_engineering_value()
    {
        var html = Management();

        foreach (var value in RecapSnapshots.Values)
            Assert.DoesNotContain(value, html, StringComparison.Ordinal);
        var island = Island(html);
        foreach (var key in new[]
                 {
                     "signature", "endpoint", "template", "suggestion", "suggested_fix", "code_location",
                     "confidence", "events"
                 })
            Assert.DoesNotContain($"\"{key}\"", island, StringComparison.Ordinal);
        Assert.Contains("Label OK", Visible(html), StringComparison.Ordinal);
    }

    [Fact]
    public void An_unlabelled_row_reads_as_an_unnamed_step_in_the_management_report()
    {
        var snapshot = RecapSnapshots.Distinctive() with
        {
            Priorities = [RecapSnapshots.Priority(1, null)],
            Movements = new RecapMovements([RecapSnapshots.Move(null)], [], 0, [], [], [], [])
        };

        var html = Html(RecapViews.Frozen(snapshot));
        var visible = Visible(html);

        Assert.Contains("<p class=\"label\">An unnamed step in checkout-api</p><div class=\"where\">" +
                        "Name it in the Hub to see it here.</div>", html, StringComparison.Ordinal);
        Assert.Contains("An unnamed step in checkout-api. ", visible, StringComparison.Ordinal);
        Assert.DoesNotContain(RecapSnapshots.Endpoint, html, StringComparison.Ordinal);
        Assert.DoesNotContain("\"endpoint\"", Island(html), StringComparison.Ordinal);
        Assert.DoesNotContain("<code", html, StringComparison.Ordinal);
        Assert.DoesNotContain(RecapSnapshots.Signature, html, StringComparison.Ordinal);
        Assert.DoesNotContain(RecapSnapshots.Template, html, StringComparison.Ordinal);
    }

    [Fact]
    public void A_named_service_reads_by_its_name_in_the_management_report()
    {
        var named = RecapSnapshots.Priority(2) with { ServiceLabel = "Payment" };
        var snapshot = RecapSnapshots.Distinctive() with
        {
            Priorities = [RecapSnapshots.Priority(1, null) with { ServiceLabel = "Payment" }, named],
            Movements = new RecapMovements(
                [RecapSnapshots.Move(null) with { ServiceLabel = "Payment" }],
                [RecapSnapshots.Move() with { ServiceLabel = "Payment" }], 0, [], [], [], [])
        };

        var html = Html(RecapViews.Frozen(snapshot));
        var visible = Visible(html);

        Assert.Contains("<p class=\"label\">An unnamed step in Payment</p><div class=\"where\">" +
                        "Name it in the Hub to see it here.</div>", html, StringComparison.Ordinal);
        Assert.Contains("<div class=\"where\">in Payment</div>", html, StringComparison.Ordinal);
        Assert.Contains("An unnamed step in Payment. ", visible, StringComparison.Ordinal);
        Assert.Contains("In Payment.", visible, StringComparison.Ordinal);
        // The technical service stays in the data, as service, and nowhere a reader sees it.
        Assert.DoesNotContain("checkout-api", visible, StringComparison.Ordinal);
        Assert.Equal(Occurrences(html, "\"service\":\"checkout-api\""), Occurrences(html, "checkout-api"));
    }

    [Fact]
    public void An_unnamed_service_keeps_its_technical_name_in_the_management_report()
    {
        var html = Management();

        Assert.Contains("<div class=\"where\">in checkout-api</div>", html, StringComparison.Ordinal);
        Assert.Contains("In checkout-api.", Visible(html), StringComparison.Ordinal);
    }

    [Fact]
    public void The_management_scope_reads_a_named_service_by_its_name()
    {
        var snapshot = RecapSnapshots.Distinctive() with
        {
            Filters = new RecapFilters("prod", null, "checkout-api", null, "Payment"),
            Priorities = [RecapSnapshots.Priority(1) with { ServiceLabel = "Payment" }],
            Movements = new RecapMovements([], [], 0, [], [], [], [])
        };

        var management = Visible(Html(RecapViews.Frozen(snapshot)));

        Assert.Contains("Scope: prod, Payment", management, StringComparison.Ordinal);
        Assert.DoesNotContain("checkout-api", management, StringComparison.Ordinal);
        Assert.Contains("Scope: environment prod, service checkout-api", Visible(Html(snapshot)),
            StringComparison.Ordinal);
        Assert.Contains("Scope: prod, checkout-api",
            Visible(Html(RecapViews.Frozen(snapshot with { Filters = snapshot.Filters with { ServiceLabel = null } }))),
            StringComparison.Ordinal);
    }

    [Fact]
    public void The_scope_names_the_services_left_out()
    {
        var snapshot = RecapSnapshots.Distinctive() with
        {
            Filters = new RecapFilters("prod", null, null, null, ExcludedServices: ["batch-api", "legacy-api"])
        };

        Assert.Contains("Scope: environment prod, every service but batch-api, legacy-api",
            Visible(Html(snapshot)), StringComparison.Ordinal);
        Assert.Contains("Scope: prod, every service but batch-api, legacy-api",
            Visible(Html(RecapViews.Frozen(snapshot))), StringComparison.Ordinal);
        Assert.Contains("Périmètre : environnement prod, tous les services sauf batch-api, legacy-api",
            Visible(Encoding.UTF8.GetString(RecapReportRenderer.Render(snapshot, HubLang.Fr))),
            StringComparison.Ordinal);
    }

    [Fact]
    public void The_scope_names_every_service_and_namespace_chosen()
    {
        var snapshot = RecapSnapshots.Distinctive() with
        {
            Filters = RecapFilters.Of("prod", null, ["checkout-api", "cart-api"], ["shop", "billing"])
        };

        var engineering = Visible(Html(snapshot));
        var management = Visible(Html(RecapViews.Frozen(snapshot)));

        Assert.Contains("Scope: environment prod, service checkout-api, cart-api, grouping shop, billing",
            engineering, StringComparison.Ordinal);
        // The management scope reads values only, and no service has one name to give for a list.
        Assert.Contains("Scope: prod, checkout-api, cart-api", management, StringComparison.Ordinal);
        Assert.Contains("Périmètre\u00a0: environnement prod, service checkout-api, cart-api, regroupement shop, billing",
            Visible(Encoding.UTF8.GetString(RecapReportRenderer.Render(snapshot, HubLang.Fr))),
            StringComparison.Ordinal);
    }

    [Fact]
    public void One_chosen_value_renders_as_the_single_filter_did()
    {
        var single = RecapSnapshots.Distinctive() with { Filters = new RecapFilters("prod", null, "cart-api", "shop") };
        var listed = RecapSnapshots.Distinctive() with
        {
            Filters = RecapFilters.Of("prod", null, ["cart-api"], ["shop"])
        };

        Assert.Equal(single.Filters, listed.Filters);
        Assert.Equal(Html(single), Html(listed));
    }

    [Fact]
    public void The_engineering_report_shows_a_named_service_beside_its_technical_name()
    {
        var snapshot = RecapSnapshots.Distinctive() with
        {
            Priorities = [RecapSnapshots.Priority(1) with { ServiceLabel = "Payment" }]
        };

        var html = Html(snapshot);

        Assert.Contains("<span class=\"strong\">Payment</span><code class=\"code-inline\">checkout-api</code>", html,
            StringComparison.Ordinal);
        Assert.Contains("<span class=\"strong\">checkout-api</span>", Html(RecapSnapshots.Distinctive()),
            StringComparison.Ordinal);
    }

    private static int Occurrences(string text, string value)
    {
        return (text.Length - text.Replace(value, "", StringComparison.Ordinal).Length) / value.Length;
    }

    [Fact]
    public void The_management_report_shows_the_owner_by_name_only()
    {
        var html = Html(RecapViews.Frozen(RecapSnapshots.Distinctive()));

        Assert.Contains("Alice Martin", Visible(html), StringComparison.Ordinal);
        Assert.DoesNotContain("alice.martin@acme.com", html, StringComparison.Ordinal);
        Assert.DoesNotContain("acme.com", html, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Alice.Martin@Acme.com", null, "Alice Martin")]
    [InlineData("Alice <alice.martin@acme.com>", null, "Alice")]
    [InlineData("Alice<alice.martin@acme.com>", null, "Alice")]
    [InlineData("alice.martin@acme.com", "alice.martin@acme.com", "Alice Martin")]
    [InlineData("local:Alice", null, "Alice")]
    public void The_management_report_never_shows_an_identity_however_the_owner_is_spelled(
        string owner, string? display, string name)
    {
        var snapshot = RecapSnapshots.Distinctive();
        var priority = snapshot.Priorities[0];
        snapshot = snapshot with
        {
            Priorities = [priority with { Action = priority.Action! with { Owner = owner, OwnerDisplay = display } }]
        };

        var html = Html(RecapViews.Frozen(snapshot));
        var withoutStyle = html[..html.IndexOf("<style>", StringComparison.Ordinal)] +
                           html[html.IndexOf("</style>", StringComparison.Ordinal)..];

        Assert.Contains("<span class=\"owner\">" + name + "</span>", html, StringComparison.Ordinal);
        // The stylesheet's @media rules aside, no character of an e-mail is left.
        Assert.DoesNotContain("@", withoutStyle, StringComparison.Ordinal);
        Assert.DoesNotContain("acme", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("local:", html, StringComparison.Ordinal);
    }

    [Fact]
    public void The_engineering_report_keeps_the_owner_identity_on_hover()
    {
        Assert.Contains("<span class=\"owner\" title=\"alice.martin@acme.com\">Alice Martin</span>",
            Html(RecapSnapshots.Distinctive()), StringComparison.Ordinal);
    }

    [Fact]
    public void The_management_report_uses_no_technical_word()
    {
        var html = Html(RecapViews.Frozen(Everything()));

        RecapSentencesTests.AssertPlain(Visible(html));
        foreach (Match title in TitleAttribute().Matches(html))
            RecapSentencesTests.AssertPlain(WebUtility.HtmlDecode(title.Groups[1].Value));
        var visible = Visible(html);
        Assert.Contains("Done, confirmed by observation: detections dropped clearly", visible, StringComparison.Ordinal);
        Assert.Contains("Done, not detected since, too early to confirm", visible, StringComparison.Ordinal);
        Assert.Contains("order of magnitude, part of the activity has no CO₂ estimate", visible,
            StringComparison.Ordinal);
        Assert.Contains("Incomplete: days with no data, a day not finished yet, a restart of the measuring tool, " +
                        "too many problems to count them all, another measurement gap", visible,
            StringComparison.Ordinal);
        Assert.Contains("No figures came from: svc-quiet.", visible, StringComparison.Ordinal);
        Assert.Contains("The Hub read the first 50,000 problems", visible, StringComparison.Ordinal);
        Assert.Contains("2 more in the engineering view.", visible, StringComparison.Ordinal);
    }

    [Fact]
    public void The_engineering_report_keeps_the_engine_words()
    {
        var visible = Visible(Html(Everything()));

        Assert.Contains("Done, confirmed: detections dropped clearly", visible, StringComparison.Ordinal);
        Assert.Contains("2 sources without a coefficient", visible, StringComparison.Ordinal);
        Assert.Contains("Incomplete: days the ledger does not cover", visible, StringComparison.Ordinal);
        Assert.Contains("Sources without a detection volume: svc-quiet.", visible, StringComparison.Ordinal);
    }

    [Fact]
    public void A_report_frozen_before_the_rate_test_keeps_its_confirmed_label()
    {
        var snapshot = RecapSnapshots.Distinctive(1);
        var old = BeforeTheRateTest(snapshot);

        string Label(RecapSnapshot frozen, string lang) =>
            Visible(Encoding.UTF8.GetString(RecapReportRenderer.Render(frozen, lang)));

        Assert.Contains("Done, confirmed by the engine", Label(old, HubLang.En), StringComparison.Ordinal);
        Assert.Contains("Done, confirmed by observation ", Label(RecapViews.Frozen(old), HubLang.En),
            StringComparison.Ordinal);
        Assert.Contains("confirmée par l'observation ", Label(RecapViews.Frozen(old), HubLang.Fr),
            StringComparison.Ordinal);
        Assert.DoesNotContain("dropped clearly", Label(old, HubLang.En), StringComparison.Ordinal);
        Assert.Contains("Done, confirmed: detections dropped clearly", Label(snapshot, HubLang.En),
            StringComparison.Ordinal);
        Assert.Contains("Done, confirmed by observation: detections dropped clearly",
            Label(RecapViews.Frozen(snapshot), HubLang.En), StringComparison.Ordinal);
    }

    [Fact]
    public void A_report_frozen_before_the_rate_test_keeps_its_glossary_of_actions()
    {
        var snapshot = RecapSnapshots.Distinctive(1);
        var old = BeforeTheRateTest(snapshot);
        // The glossary of a report with no done action says nothing of a verdict: it reads as today's.
        var idle = snapshot with { Priorities = [snapshot.Priorities[0] with { Action = null }] };

        string Glossary(RecapSnapshot frozen, string lang) =>
            Visible(Encoding.UTF8.GetString(RecapReportRenderer.Render(frozen, lang)));

        const string techOld = "confirmed after a sealed day with no detection";
        const string techNew = "confirmed once detections drop clearly against the 7 days before the action";
        const string pilotageOld = "went unseen for a full day after the action was marked done";
        const string pilotageNew = "clearly went down after the action was marked done, compared with the week before";
        const string techOldFr = "confirmées après un jour scellé sans détection";
        const string techNewFr = "confirmées quand les détections baissent nettement par rapport aux 7 jours";
        const string pilotageOldFr = "n'a plus été vu pendant une journée complète";
        const string pilotageNewFr = "a nettement baissé une fois l'action";

        Assert.Contains(techOld, Glossary(old, HubLang.En), StringComparison.Ordinal);
        Assert.DoesNotContain(techNew, Glossary(old, HubLang.En), StringComparison.Ordinal);
        Assert.Contains(techNew, Glossary(snapshot, HubLang.En), StringComparison.Ordinal);
        Assert.DoesNotContain(techOld, Glossary(snapshot, HubLang.En), StringComparison.Ordinal);
        Assert.Contains(pilotageOld, Glossary(RecapViews.Frozen(old), HubLang.En), StringComparison.Ordinal);
        Assert.DoesNotContain(pilotageNew, Glossary(RecapViews.Frozen(old), HubLang.En), StringComparison.Ordinal);
        Assert.Contains(pilotageNew, Glossary(RecapViews.Frozen(snapshot), HubLang.En), StringComparison.Ordinal);
        Assert.DoesNotContain(pilotageOld, Glossary(RecapViews.Frozen(snapshot), HubLang.En), StringComparison.Ordinal);
        Assert.Contains(techOldFr, Glossary(old, HubLang.Fr), StringComparison.Ordinal);
        Assert.Contains(techNewFr, Glossary(snapshot, HubLang.Fr), StringComparison.Ordinal);
        Assert.Contains(pilotageOldFr, Glossary(RecapViews.Frozen(old), HubLang.Fr), StringComparison.Ordinal);
        Assert.Contains(pilotageNewFr, Glossary(RecapViews.Frozen(snapshot), HubLang.Fr), StringComparison.Ordinal);
        Assert.Contains(techNew, Glossary(idle, HubLang.En), StringComparison.Ordinal);
        Assert.Contains(pilotageNew, Glossary(RecapViews.Frozen(idle), HubLang.En), StringComparison.Ordinal);
    }

    [Fact]
    public void A_report_frozen_before_the_rate_test_of_trends_keeps_its_period_and_priorities_help()
    {
        var snapshot = RecapSnapshots.Distinctive(1);
        // A new snapshot whose trends carry no exposure, a fleet's first week for one: the marker decides.
        var open = snapshot with { Period = snapshot.Period with { InProgress = true } };
        Assert.DoesNotContain(open.Priorities, priority => priority.Exposure is not null);
        var exposed = open with { Priorities = [open.Priorities[0] with { Exposure = "service" }] };
        var old = open with { TrendRule = null };

        string Page(RecapSnapshot frozen, string lang = HubLang.En) =>
            Visible(Encoding.UTF8.GetString(RecapReportRenderer.Render(frozen, lang)));

        const string techPeriodOld = "trends compare its closed days with the same days of the previous period";
        const string techPeriodNew = "Trends compare detections per trace, today included";
        const string techPrioOld = "Trends compare closed days only.";
        const string techPrioNew = "A trend moves only when its 95% interval excludes no change.";
        const string pilotagePeriodOld = "comparisons only use the days already finished";
        const string pilotagePeriodNew = "taking traffic into account where it is known";
        Assert.Contains(techPeriodOld, Page(old), StringComparison.Ordinal);
        Assert.Contains(techPrioOld, Page(old), StringComparison.Ordinal);
        Assert.Contains(", trends on closed days", Page(old), StringComparison.Ordinal);
        Assert.DoesNotContain(techPeriodNew, Page(old), StringComparison.Ordinal);
        Assert.DoesNotContain(techPrioNew, Page(old), StringComparison.Ordinal);
        foreach (var tested in new[] { open, exposed })
        {
            Assert.Contains(techPeriodNew, Page(tested), StringComparison.Ordinal);
            Assert.Contains(techPrioNew, Page(tested), StringComparison.Ordinal);
            Assert.Contains(", trends per trace where the traffic is known", Page(tested), StringComparison.Ordinal);
            Assert.DoesNotContain(techPrioOld, Page(tested), StringComparison.Ordinal);
            // The Management view keeps the marker it reads: it drops the exposure, not the rule.
            Assert.Contains(pilotagePeriodNew, Page(RecapViews.Frozen(tested)), StringComparison.Ordinal);
            Assert.Contains(", trends set against the traffic where it is known", Page(RecapViews.Frozen(tested)),
                StringComparison.Ordinal);
        }

        // The Management view printed the same hint as the engineering view then.
        Assert.Contains(pilotagePeriodOld, Page(RecapViews.Frozen(old)), StringComparison.Ordinal);
        Assert.Contains(", trends on closed days", Page(RecapViews.Frozen(old)), StringComparison.Ordinal);
        Assert.DoesNotContain(pilotagePeriodNew, Page(RecapViews.Frozen(old)), StringComparison.Ordinal);
        Assert.Contains("Les tendances ne comparent que les jours clos.", Page(old, HubLang.Fr),
            StringComparison.Ordinal);
        Assert.Contains("les comparaisons n'utilisent que les jours déjà terminés",
            Page(RecapViews.Frozen(old), HubLang.Fr), StringComparison.Ordinal);
    }

    [Fact]
    public void The_trend_rule_is_left_out_of_an_old_snapshot_and_reads_back_from_a_new_one()
    {
        var snapshot = RecapSnapshots.Distinctive(1);
        var context = HubJsonContext.Default.RecapSnapshot;

        var json = JsonSerializer.Serialize(RecapViews.Frozen(snapshot), context);
        var oldJson = JsonSerializer.Serialize(snapshot with { TrendRule = null }, context);

        Assert.Contains("\"trend_rule\":\"rate\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain("trend_rule", oldJson, StringComparison.Ordinal);
        Assert.Null(JsonSerializer.Deserialize(oldJson, context)!.TrendRule);
        Assert.Equal(RecapSnapshot.RateTrendRule, JsonSerializer.Deserialize(json, context)!.TrendRule);
    }

    [Fact]
    public void The_rate_tested_flag_is_left_out_of_the_json_when_null_and_an_old_snapshot_reads_back()
    {
        var snapshot = RecapSnapshots.Distinctive(1);
        var context = HubJsonContext.Default.RecapSnapshot;

        var json = JsonSerializer.Serialize(snapshot, context);
        var oldJson = JsonSerializer.Serialize(BeforeTheRateTest(snapshot), context);
        var back = JsonSerializer.Deserialize(oldJson, context);

        Assert.Contains("\"rate_tested\":true", json, StringComparison.Ordinal);
        Assert.DoesNotContain("rate_tested", oldJson, StringComparison.Ordinal);
        Assert.Equal("confirmed", back!.Priorities[0].Action!.Confirmation);
        Assert.Null(back.Priorities[0].Action!.RateTested);
        Assert.True(JsonSerializer.Deserialize(json, context)!.Priorities[0].Action!.RateTested);
    }

    // What a report frozen before the rate test holds: the verdict, with no mark that a rate test gave it.
    private static RecapSnapshot BeforeTheRateTest(RecapSnapshot snapshot)
    {
        return snapshot with
        {
            Priorities = [.. snapshot.Priorities.Select(p => p with { Action = p.Action! with { RateTested = null } })]
        };
    }

    // Every gap, every action state, a partial carbon figure, a cut read and an unnamed row.
    private static RecapSnapshot Everything()
    {
        // Seven rows: the management view keeps five and says two more are in the engineering view.
        var snapshot = RecapSnapshots.Distinctive(7);
        string?[] states = ["confirmed", "contradicted", "came_back", "awaiting", null, null, null];
        return snapshot with
        {
            Period = snapshot.Period with
            {
                Incomplete = ["uncovered_days", "open_day", "restart", "overflow", "brand_new"],
                Notes = ["sampling", "shed", "ingest_rejected", "multi_instance"],
                SamplingRate = 0.5
            },
            Previous = snapshot.Previous with { Incomplete = ["restart"], Notes = ["sampling"] },
            Tiles = snapshot.Tiles with { Co2SourcesWithoutCoefficient = 2 },
            Priorities =
            [
                .. snapshot.Priorities.Select((priority, index) => priority with
                {
                    Label = index == 4 ? null : priority.Label,
                    Action = priority.Action! with { Confirmation = states[index] }
                })
            ],
            Truncated = true
        };
    }

    // A list the Hub kept the costliest of counts its whole length and says what it left out.
    [Fact]
    public void A_kept_list_shows_its_whole_length_and_what_it_left_out()
    {
        var snapshot = RecapSnapshots.Distinctive() with
        {
            MorePriorities = 7,
            Movements = RecapSnapshots.Distinctive().Movements with { Counts = new RecapMoveCounts(9001, 1, 1, 1, 1, 1) }
        };

        var engineering = Visible(Html(snapshot));
        var management = Visible(Html(RecapViews.Frozen(snapshot)));

        Assert.Contains("9001", engineering, StringComparison.Ordinal);
        Assert.Contains("…and 9000 more, not listed.", engineering, StringComparison.Ordinal);
        Assert.Contains("…and 7 more, not listed.", engineering, StringComparison.Ordinal);
        // Only the cut list and the priorities: a whole list says nothing.
        Assert.Equal(2, engineering.Split("more, not listed").Length - 1);
        // The management view sends the priorities to the engineering view, the moves still say their rest.
        Assert.Contains("…and 9000 more, not listed.", management, StringComparison.Ordinal);
        Assert.DoesNotContain("…and 7 more", management, StringComparison.Ordinal);
    }

    [Fact]
    public void The_engineering_report_shows_the_engineering_values()
    {
        var visible = Visible(Html(RecapSnapshots.Distinctive()));

        foreach (var value in RecapSnapshots.Values)
            Assert.Contains(value, visible, StringComparison.Ordinal);
    }

    [Fact]
    public void The_engineering_report_puts_code_in_code_elements()
    {
        var html = Html(RecapSnapshots.Distinctive());

        Assert.Contains("<pre class=\"code\">TechOnly.load\nsrc/TechOnly.java:42</pre>", html,
            StringComparison.Ordinal);
        Assert.Contains("<code class=\"code-inline\">sig-TECH-1</code>", html, StringComparison.Ordinal);
        Assert.Contains("<code class=\"code-inline\">batch_size</code>", html, StringComparison.Ordinal);
        Assert.Contains("Alice Martin", Visible(html), StringComparison.Ordinal);
    }

    [Fact]
    public void An_incomplete_period_says_the_comparison_is_not_exact()
    {
        var snapshot = RecapSnapshots.Distinctive();
        var incomplete = snapshot with { Period = snapshot.Period with { Incomplete = ["open_day"] } };

        var visible = Visible(Html(incomplete));

        Assert.Contains("Incomplete: a day still open. The comparison with the previous period is not exact.", visible,
            StringComparison.Ordinal);
        Assert.Contains("role=\"note\"", Html(incomplete), StringComparison.Ordinal);
        Assert.DoesNotContain("not exact", Visible(Html(snapshot)), StringComparison.Ordinal);
    }

    [Fact]
    public void Nothing_moved_says_so()
    {
        var snapshot = RecapSnapshots.Distinctive() with
        {
            NothingMoved = true,
            Movements = new RecapMovements([], [], 0, [], [], [], [])
        };

        Assert.Contains("Nothing moved since the previous period.", Visible(Html(snapshot)), StringComparison.Ordinal);
    }

    [Fact]
    public void The_hint_of_a_period_in_progress_says_trends_follow_the_traffic_in_words_each_view_can_read()
    {
        var snapshot = RecapSnapshots.Distinctive();
        var open = snapshot with { Period = snapshot.Period with { InProgress = true } };

        Assert.Contains(", trends per trace where the traffic is known", Visible(Html(open)),
            StringComparison.Ordinal);
        Assert.Contains(", trends set against the traffic where it is known", Visible(Html(RecapViews.Frozen(open))),
            StringComparison.Ordinal);
        Assert.Contains(", tendances rapportées au trafic quand il est connu",
            Visible(Encoding.UTF8.GetString(RecapReportRenderer.Render(RecapViews.Frozen(open), HubLang.Fr))),
            StringComparison.Ordinal);
        Assert.DoesNotContain("trends per trace", Visible(Html(snapshot)), StringComparison.Ordinal);
    }

    [Fact]
    public void The_io_tile_of_a_period_in_progress_adds_the_closed_days_it_compares()
    {
        var snapshot = RecapSnapshots.Distinctive();
        var open = snapshot with
        {
            Period = snapshot.Period with { InProgress = true },
            Previous = snapshot.Previous with { TruncatedToDays = 3 },
            Tiles = snapshot.Tiles with { ClosedAvoidableIoOps = 100 }
        };

        Assert.Contains("100 over the 3 closed days", Visible(Html(open)), StringComparison.Ordinal);
        // The pilotage view the frozen reports carry compares the same days, so it says it too, in its own words.
        Assert.Contains("100 over the 3 days already finished", Visible(Html(RecapViews.Frozen(open))),
            StringComparison.Ordinal);
        Assert.Contains("100 sur les 3 jours déjà terminés",
            Visible(Encoding.UTF8.GetString(RecapReportRenderer.Render(RecapViews.Frozen(open), HubLang.Fr))),
            StringComparison.Ordinal);
        Assert.Contains("100 sur les 3 jours clos",
            Visible(Encoding.UTF8.GetString(RecapReportRenderer.Render(open, HubLang.Fr))),
            StringComparison.Ordinal);
        var oneDay = open with { Previous = open.Previous with { TruncatedToDays = 1 } };
        Assert.Contains("100 over the closed day", Visible(Html(oneDay)), StringComparison.Ordinal);
        Assert.Contains("100 sur le jour clos",
            Visible(Encoding.UTF8.GetString(RecapReportRenderer.Render(oneDay, HubLang.Fr))),
            StringComparison.Ordinal);
        // A report frozen before the figure, or one whose previous period was not cut, has no such line.
        Assert.DoesNotContain("100 over",
            Visible(Html(open with { Tiles = open.Tiles with { ClosedAvoidableIoOps = null } })),
            StringComparison.Ordinal);
        Assert.DoesNotContain("100 over",
            Visible(Html(open with { Previous = open.Previous with { TruncatedToDays = null } })),
            StringComparison.Ordinal);
    }

    [Fact]
    public void Co2_reads_as_an_estimate()
    {
        var visible = Visible(Html(RecapSnapshots.Distinctive()));

        Assert.Contains("~2\u00a0kg", visible, StringComparison.Ordinal);
        Assert.Contains("order of magnitude", visible, StringComparison.Ordinal);
        Assert.Contains("CO₂ is an order-of-magnitude estimate.", visible, StringComparison.Ordinal);
    }

    [Fact]
    public void Co2_tile_shows_the_range_the_basis_and_the_unrounded_trend()
    {
        var snapshot = RecapSnapshots.Distinctive();
        snapshot = snapshot with
        {
            Tiles = snapshot.Tiles with
            {
                Co2LowGrams = 400,
                Co2HighGrams = 20000,
                Co2Basis = "proxy",
                PreviousCo2LowGrams = 1000,
                PreviousCo2HighGrams = 50000,
                Co2Trend = "flat",
                Co2Change = 0.01
            }
        };

        var html = Html(snapshot);
        var tile = Co2TileOf(html);

        // An amount keeps its unit when a narrow tile wraps the range.
        Assert.Equal("400\u00a0g to 20\u00a0kg", Co2FigureText(html, "CO₂ estimate"));
        Assert.Contains("from the I/O proxy, uncertainty ×/÷10", tile, StringComparison.Ordinal);
        Assert.Contains("previous week 1\u00a0kg to 50\u00a0kg (stable)", tile, StringComparison.Ordinal);
        Assert.Contains("title=\"400 g to 20 kg CO&#x2082;e, estimate, from the I/O proxy", html, StringComparison.Ordinal);
        var french = Co2TileOf(Encoding.UTF8.GetString(RecapReportRenderer.Render(snapshot, HubLang.Fr)),
            "Estimation CO₂");
        Assert.Equal("400\u00a0g à 20\u00a0kg",
            Co2FigureText(Encoding.UTF8.GetString(RecapReportRenderer.Render(snapshot, HubLang.Fr)), "Estimation CO₂"));
        Assert.Contains("1\u00a0kg à 50\u00a0kg (stable)", french, StringComparison.Ordinal);
    }

    private static RecapSnapshot WithTestedTrend()
    {
        var snapshot = RecapSnapshots.Distinctive();
        return snapshot with
        {
            Priorities =
            [
                snapshot.Priorities[0] with
                {
                    Trend = "down", Change = -0.5, RateRatio = 0.5, CiLow = 0.3144, CiHigh = 0.7952,
                    PValue = 0.001, Normalized = true, Exposure = "service"
                }
            ],
            Movements = snapshot.Movements with
            {
                Down =
                [
                    RecapSnapshots.Move() with
                    {
                        Trend = "down", Change = -0.5, RateRatio = 0.5, CiLow = 0.3144, CiHigh = null,
                        Normalized = false, Exposure = "days"
                    }
                ]
            }
        };
    }

    [Fact]
    public void A_trend_title_gives_the_ratio_and_the_interval_and_a_reader_who_hears_it_gets_them_too()
    {
        var html = Decoded(Html(WithTestedTrend()));

        const string title = "Detections per trace of the service, against the previous period: ×0.5, 95% interval 0.314 to 0.795";
        Assert.Contains("data-trend=\"down\" title=\"" + title + "\">-50%<span class=\"visually-hidden\"> " + title +
                        "</span></span>", html, StringComparison.Ordinal);
        // A move without an upper end says so, and never prints one.
        Assert.Contains("Detections per day covered and per source, not normalised on traffic, against the previous " +
                        "period: ×0.5, 95% interval from 0.314, no upper limit", html, StringComparison.Ordinal);
        var visible = Visible(html);
        Assert.DoesNotContain("Infinity", visible, StringComparison.Ordinal);
        Assert.DoesNotContain("NaN", visible, StringComparison.Ordinal);
        Assert.Contains(".visually-hidden", html, StringComparison.Ordinal);
    }

    [Fact]
    public void A_trend_frozen_before_the_statistics_keeps_its_plain_title_and_adds_no_hidden_text()
    {
        var html = Decoded(Html(RecapSnapshots.Distinctive()));

        Assert.Contains("data-trend=\"up\" title=\"against the previous period\">+35%</span>", html,
            StringComparison.Ordinal);
        Assert.DoesNotContain("<span class=\"visually-hidden\">", html, StringComparison.Ordinal);
    }

    [Fact]
    public void A_trend_title_reads_in_french()
    {
        var html = Decoded(Encoding.UTF8.GetString(RecapReportRenderer.Render(WithTestedTrend(), HubLang.Fr)));

        Assert.Contains("Détections par trace du service, par rapport à la période précédente\u00a0: ×0,5, " +
                        "intervalle à 95\u202f% de 0,314 à 0,795", html, StringComparison.Ordinal);
    }

    [Fact]
    public void The_management_report_words_a_trend_without_enough_data_plainly_and_drops_the_statistics()
    {
        var tested = WithTestedTrend();
        var snapshot = tested with
        {
            Priorities = [tested.Priorities[0] with { Trend = "not_enough_data", Change = 1.5, RateRatio = 2.5 }]
        };

        var html = Decoded(Html(RecapViews.Frozen(snapshot)));
        var french = Decoded(Encoding.UTF8.GetString(RecapReportRenderer.Render(RecapViews.Frozen(snapshot), HubLang.Fr)));

        Assert.Contains("data-trend=\"not_enough_data\" title=\"against the previous period\">too little to compare</span>",
            html, StringComparison.Ordinal);
        Assert.Contains(">trop peu pour comparer</span>", french, StringComparison.Ordinal);
        Assert.DoesNotContain("95% interval", html, StringComparison.Ordinal);
        Assert.DoesNotContain("visually-hidden\">", html, StringComparison.Ordinal);
        // The engineering report names the cause and keeps the figures.
        Assert.Contains("data-trend=\"not_enough_data\" title=\"Detections per trace of the service, against the " +
                        "previous period: ×2.5, 95% interval 0.314 to 0.795\">too few detections<span",
            Decoded(Html(snapshot)), StringComparison.Ordinal);
    }

    [Fact]
    public void A_partial_range_under_a_gram_says_partial_and_keeps_its_amounts_whole()
    {
        var snapshot = RecapSnapshots.Distinctive();
        snapshot = snapshot with
        {
            Tiles = snapshot.Tiles with
            {
                Co2Grams = 5,
                Co2LowGrams = 0.5,
                Co2HighGrams = 50,
                Co2SourcesWithoutCoefficient = 1,
                PreviousCo2Grams = 0.4
            }
        };

        var html = Html(snapshot);
        var tile = Co2TileOf(html);
        var french = Co2TileOf(Encoding.UTF8.GetString(RecapReportRenderer.Render(snapshot, HubLang.Fr)),
            "Estimation CO₂");

        Assert.Contains("partial estimate, order of magnitude", tile, StringComparison.Ordinal);
        Assert.Contains("title=\"&lt; 1 g to 50 g CO&#x2082;e, partial estimate", html, StringComparison.Ordinal);
        Assert.Contains("estimation partielle, ordre de grandeur", french, StringComparison.Ordinal);
        // "<" stays with its amount, and the connector is set apart from the bounds.
        Assert.Contains("<\u00a01\u00a0g", tile, StringComparison.Ordinal);
        Assert.Contains("previous week <\u00a01\u00a0g", tile, StringComparison.Ordinal);
        Assert.Matches("<small>to</small>", html);
        // A whole figure keeps the plain magnitude line.
        Assert.DoesNotContain("partial", Co2TileOf(Html(RecapSnapshots.Distinctive())), StringComparison.Ordinal);
    }

    [Fact]
    public void The_co2_range_reads_whole_as_text()
    {
        var snapshot = RecapSnapshots.Distinctive();
        snapshot = snapshot with { Tiles = snapshot.Tiles with { Co2LowGrams = 400, Co2HighGrams = 20000 } };

        Assert.Equal("400\u00a0g to 20\u00a0kg", Co2FigureText(Html(snapshot), "CO₂ estimate"));
        Assert.Equal("400\u00a0g à 20\u00a0kg",
            Co2FigureText(Encoding.UTF8.GetString(RecapReportRenderer.Render(snapshot, HubLang.Fr)), "Estimation CO₂"));
    }

    // The tile figure's text content as a screen reader or a copy gets it: tags dropped, nothing added.
    private static string Co2FigureText(string html, string label)
    {
        var tile = html.IndexOf("<span class=\"tile-label\">" + HtmlEncoder.Default.Encode(label), StringComparison.Ordinal);
        var from = html.IndexOf('>', html.IndexOf("<span class=\"tile-value\"", tile, StringComparison.Ordinal)) + 1;
        var to = html.IndexOf("<span class=\"tile-unit\">", from, StringComparison.Ordinal);
        return WebUtility.HtmlDecode(Tag().Replace(html[from..to], "")).Trim();
    }

    // The visible text of the CO2 tile alone.
    private static string Co2TileOf(string html, string label = "CO₂ estimate")
    {
        var from = html.IndexOf("<span class=\"tile-label\">" + HtmlEncoder.Default.Encode(label), StringComparison.Ordinal);
        return Visible(html[from..html.IndexOf("</div>", from, StringComparison.Ordinal)]);
    }

    [Fact]
    public void The_gone_list_is_a_presumption()
    {
        Assert.Contains("Gone (presumed fixed: not detected this period)", Visible(Html(RecapSnapshots.Distinctive())),
            StringComparison.Ordinal);
        Assert.Contains("Gone (presumed fixed: not detected this period)", Visible(Management()),
            StringComparison.Ordinal);
    }

    [Fact]
    public void The_engineering_report_shows_ten_then_the_rest_folded()
    {
        var html = Html(RecapSnapshots.Distinctive(12));

        var folded = html.IndexOf("<details class=\"more\">", StringComparison.Ordinal);
        Assert.True(folded > 0);
        Assert.Equal(10, Rows().Count(html[..folded]));
        Assert.Equal(2, Rows().Count(html[folded..html.LastIndexOf("</details>", StringComparison.Ordinal)]));
        Assert.Contains("<summary>Show all 12</summary>", html, StringComparison.Ordinal);
    }

    [Fact]
    public void A_move_group_shows_five_then_the_rest_folded()
    {
        var snapshot = RecapSnapshots.Distinctive() with
        {
            Movements = new RecapMovements(
                [.. Enumerable.Range(0, 7).Select(_ => RecapSnapshots.Move())], [RecapSnapshots.Move()], 0, [], [], [], [])
        };

        var html = Html(RecapViews.Frozen(snapshot));
        var start = html.IndexOf("<div class=\"moves\">", StringComparison.Ordinal);
        var moves = html[start..html.IndexOf("</section>", start, StringComparison.Ordinal)];
        var groups = moves.Split("<div class=\"move\"")[1..];

        var folded = groups[0].IndexOf("<details class=\"more\">", StringComparison.Ordinal);
        Assert.True(folded > 0);
        Assert.Equal(5, MoveRows().Count(groups[0][..folded]));
        Assert.Equal(2, MoveRows().Count(groups[0][folded..]));
        Assert.Contains("<summary>Show all 7</summary>", groups[0], StringComparison.Ordinal);
        Assert.DoesNotContain("<details", groups[1], StringComparison.Ordinal);
    }

    // The divider separates the rows with a volume from the ones without, so it needs one of each.
    [Theory]
    [InlineData(new long[] { 0, 0 }, 0)]
    [InlineData(new long[] { 5, 0, 0 }, 1)]
    [InlineData(new long[] { 5, 3 }, 0)]
    public void The_divider_follows_a_row_with_a_volume(long[] volumes, int dividers)
    {
        var snapshot = RecapSnapshots.Distinctive(volumes.Length);
        snapshot = snapshot with
        {
            Priorities =
            [.. snapshot.Priorities.Select((priority, index) => priority with { AvoidableIoOps = volumes[index] })]
        };

        Assert.Equal(dividers, Divider().Count(Html(snapshot)));
    }

    [Fact]
    public void The_management_report_lists_five_and_counts_the_rest()
    {
        var html = Html(RecapViews.Frozen(RecapSnapshots.Distinctive(12)));

        Assert.Equal(5, Rows().Count(html));
        Assert.DoesNotContain("<details class=\"more\">", html, StringComparison.Ordinal);
        Assert.Contains("7 more in the engineering view.", Visible(html), StringComparison.Ordinal);
    }

    [Fact]
    public void The_report_explains_how_to_read_it_and_which_view_it_is()
    {
        var tech = Visible(Html(RecapSnapshots.Distinctive()));
        var management = Visible(Management());

        Assert.Contains("How to read this report", tech, StringComparison.Ordinal);
        Assert.Contains("Gone means not detected this period", tech, StringComparison.Ordinal);
        Assert.Contains("Engineering view.", tech, StringComparison.Ordinal);
        Assert.Contains("\"Gone\" means it was not seen this period", management, StringComparison.Ordinal);
        Assert.Contains("Management view.", management, StringComparison.Ordinal);
        Assert.Contains("Sources without a detection volume: svc-quiet.", tech, StringComparison.Ordinal);
    }

    [Fact]
    public void The_page_is_light_without_script_and_titled_by_its_period()
    {
        var html = Html(RecapSnapshots.Distinctive());

        Assert.Contains("<html lang=\"en\" data-theme=\"light\">", html, StringComparison.Ordinal);
        Assert.Contains("<title>Perf Sentinel recap, 2026-10-26 to 2026-11-01</title>", html, StringComparison.Ordinal);
    }

    [GeneratedRegex("""<li class="row[ ""]""")]
    private static partial Regex Rows();

    [GeneratedRegex("<li>")]
    private static partial Regex MoveRows();

    [GeneratedRegex("<(script|style)[^>]*>.*?</\\1>", RegexOptions.Singleline)]
    private static partial Regex ScriptOrStyle();

    [GeneratedRegex("</?time[^>]*>")]
    private static partial Regex TimeTag();

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex Tag();

    [GeneratedRegex("<script([^>]*)>(.*?)</script>", RegexOptions.Singleline)]
    private static partial Regex Script();

    [GeneratedRegex(@"url\(")]
    private static partial Regex UrlCall();

    [GeneratedRegex("<script type=\"application/json\" id=\"recap-data\">(.*?)</script>", RegexOptions.Singleline)]
    private static partial Regex DataIsland();

    [GeneratedRegex("'sha256-")]
    private static partial Regex ScriptHash();

    [GeneratedRegex("<time[^>]*>[^<]*</time>")]
    private static partial Regex TimeElement();

    [GeneratedRegex("title=\"([^\"]*)\"")]
    private static partial Regex TitleAttribute();

    [GeneratedRegex("<li class=\"divider\">Below, ")]
    private static partial Regex Divider();

    [GeneratedRegex("Strong in")]
    private static partial Regex StrongIn();
}
