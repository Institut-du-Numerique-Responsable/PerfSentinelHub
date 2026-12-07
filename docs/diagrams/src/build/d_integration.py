"""hub-integration: who reaches the Hub, what it collects, what it spawns, where it calls out.

Redraw of the former docs/diagrams/mmd/hub-integration.mmd, checked against
PerfSentinelHub/Program.cs (the hosted services), Api/ApiEndpoints.cs (MapHubApi),
Api/ApiEndpoints.Analysis.cs, Api/ApiEndpoints.Terminal.cs, Access/Models/TerminalAccess.cs,
Collection/SourcePoller.cs, Collection/DaemonClient.cs, Api/AckRelay.cs,
Analysis/AnalysisRunner.cs, Cards/CardRenderer.cs, Disclosures/DisclosureRenderer.cs,
Collection/UpdateChecker.cs, Jira/JiraClient.cs, Recaps/RecapMailer.cs, Recaps/RecapWebhook.cs,
Disclosures/WebhookDelivery.cs, Recaps/RecapCo2.cs and docs/DEPLOYMENT.md (every flow).
Corrections to the Mermaid source: a daemon run spawns the engine once, a backend run twice;
api.github.com is the one outbound call on by default, no longer the only one that is not a
source; the screens, the disclosure push, the cards and the recap were added since.
"""
from lib import Fig

SLUG = "hub-integration"
TITLE = "How the Hub fits with its readers, its fleet and the engine"
DESC = ("People reach the launcher's screens in a browser; a developer's terminal signs in with perf-sentinel login "
        "and reads findings with a terminal token; an IDE plugin or a CI job reads GET /api/findings; a CI job pushes "
        "disclosures. The Hub, one service over one SQLite file, collects from the perf-sentinel daemons by push and "
        "by poll, spawns the engine for runs, share cards, card checks and disclosure PDFs, and keeps rendered reports "
        "24 hours. "
        "It calls out to api.github.com once a day by default, and to Jira, an SMTP relay, webhooks and a DNS "
        "service only once configured or asked.")
W = 1040

# Code constants the figure draws, checked against the C# sources by build.py.
REPORT_H = 24
DOH = "cloudflare-dns.com"
CS_INPUTS = {
    "PerfSentinelHub/Configuration/HubOptions.cs": {
        "AnalysisOptions.ReportRetention": REPORT_H * 3600,
        "UpdateCheckOptions.Interval": 86400,
    },
    "PerfSentinelHub/Cards/CardRenderer.cs": {"CardRenderer.DohHost": DOH},
    "PerfSentinelHub/Access/Models/TerminalAccess.cs": {"TerminalAccess.TokenPrefix": "pshub_"},
}
L_HTML = f"kept {REPORT_H} hours, then deleted"
L_RETRY = "a render the `pg-stat` or `mysql-stat` tab fails\nruns once more without those tabs"
L_VERIFY = f"`verify-card --online`: asks `{DOH}`"
L_DOH = f"`{DOH}` and the\ncard's domain, on an\nadmin's request"
L_LOGIN = "`/auth/device`, approved\non `/device` in a browser,\nthen a `pshub_` token on\n`/api/findings`"

TITLE_FR = "Comment le Hub s'articule avec ses lecteurs, sa flotte et le moteur"
DESC_FR = ("Les utilisateurs ouvrent les écrans du lanceur dans un navigateur ; le terminal d'un développeur se connecte "
           "avec perf-sentinel login et lit les findings avec un jeton de terminal ; un plugin d'IDE ou un job de CI lit "
           "GET /api/findings ; un job de CI pousse les divulgations. Le Hub, un service sur un seul fichier SQLite, "
           "collecte les daemons perf-sentinel par push et par poll, lance le moteur pour les runs, la vérification et "
           "le rendu des cartes à "
           "partager et les PDF de divulgation, et garde les rapports rendus 24 heures. Il appelle api.github.com une "
           "fois par jour par défaut, et Jira, un relais SMTP, des webhooks et un service DNS seulement une fois "
           "configurés ou sollicités.")
# English label -> French label; `code` spans are never translated.
FR = {
    "Readers and clients": "Lecteurs et clients",
    "each asks for its own side; `Hub:Auth` and `Hub:Access` decide who may":
        "chacun demande sa part ; `Hub:Auth` et `Hub:Access` décident qui le peut",
    "People in a browser": "Utilisateurs d'un\nnavigateur",
    "the launcher's screens:": "les écrans du lanceur :",
    "New analysis, Recent,\nSources, Incidents,\nCorrelations, Recap,\nDisclosures, Coverage":
        "Nouvelle analyse, Récents,\nSources, Incidents,\nCorrélations, Récap,\nDivulgations, Couverture",
    "a developer's terminal": "le terminal d'un développeur",
    L_LOGIN: "`/auth/device`, approuvé\ndans un navigateur sur\n`/device`, puis un jeton\n`pshub_` sur `/api/findings`",
    "PerfSentinelHub": "PerfSentinelHub",
    "api.github.com": "api.github.com",
    "IDE plugin, CI job": "Plugin d'IDE, job de CI",
    "never a screen; with": "jamais un écran ; avec",
    "`Hub:Access`, a bearer": "`Hub:Access`, un jeton",
    "machine token": "machine en bearer",
    "CI job, disclosures": "Job de CI, divulgations",
    "a period's public report\nto `/api/import/disclosures`":
        "le rapport public d'une\npériode vers\n`/api/import/disclosures`",
    "with its own `X-API-Key`": "avec sa propre `X-API-Key`",
    "one NativeAOT service, one SQLite file: findings, detection ledger, incidents, runs, recaps, disclosures":
        "un service NativeAOT, un seul fichier SQLite : findings, registre de détections, incidents, runs, récaps, "
        "divulgations",
    "the recap reads the ledger: the counted avoidable volume and a low to high CO2 range":
        "le récap lit le registre : le volume évitable compté et une fourchette de CO2, de la borne basse à la "
        "borne haute",
    "The fleet": "La flotte",
    "only configured `Sources`": "uniquement les `Sources` configurées",
    "perf-sentinel daemons": "Daemons perf-sentinel",
    "one per environment": "un par environnement",
    "push: `POST /api/import/*`": "push : `POST /api/import/*`",
    "poll: status, findings, incidents,": "poll : statut, findings, incidents,",
    "acks, detection ledger": "acks, registre de détections",
    "a run: `GET api/export/report`": "un run : `GET api/export/report`",
    "an ack: the relay, in the reader's name": "un ack : le relais, au nom du lecteur",
    "Trace backends": "Backends de traces",
    "Tempo, Jaeger query; read by the\nengine during a run, never otherwise":
        "Tempo, Jaeger query ; le moteur\nles lit pendant un run, jamais\nen dehors",
    "The engine, spawned": "Le moteur, lancé",
    "the perf-sentinel binary shipped in the image": "le binaire perf-sentinel livré dans l'image",
    "perf-sentinel": "perf-sentinel",
    "a subprocess, never resident; every spawn:": "un sous-processus, jamais résident ; chaque lancement :",
    "a backend run: `tempo` or `jaeger-query`, then `report`":
        "un run sur backend : `tempo` ou `jaeger-query`, puis `report`",
    "a daemon run: `report`": "un run sur daemon : `report`",
    L_RETRY: "un rendu que fait échouer l'onglet `pg-stat` ou\n`mysql-stat` est relancé une fois sans ces onglets",
    "share cards: `card keygen`, `card render`": "les cartes à partager : `card keygen`, `card render`",
    L_VERIFY: f"`verify-card --online` : interroge `{DOH}`",
    "a disclosure PDF: `disclose-pdf`": "un PDF de divulgation : `disclose-pdf`",
    "at startup: `--version` and `--help` probes": "au démarrage : sondes `--version` et `--help`",
    L_HTML: f"gardé {REPORT_H} heures, puis supprimé",
    "served to the launcher's iframe": "servi à l'iframe du lanceur",
    "Outbound, besides the sources": "Appels sortants, hors sources",
    "dashed: off until configured or asked": "en pointillé : désactivé tant que non configuré ou demandé",
    "once a day, the newest\nreleases; on by default,\n`Hub:UpdateCheck`":
        "une fois par jour, les\ndernières versions ;\nactif par défaut,\n`Hub:UpdateCheck`",
    "Jira": "Jira",
    "`Hub:Jira`: the tickets": "`Hub:Jira` : les tickets",
    "of the recap's actions": "des actions du récap",
    "SMTP relay, webhooks": "Relais SMTP, webhooks",
    "`Hub:Recaps:Smtp`,": "`Hub:Recaps:Smtp`,",
    "`Hub:Recaps:Webhooks`,": "`Hub:Recaps:Webhooks`,",
    "`Hub:Disclosures:Webhooks`": "`Hub:Disclosures:Webhooks`",
    "Card attachment check": "Vérification du\nrattachement d'une carte",
    L_DOH: f"`{DOH}` et le\ndomaine de la carte, à la\ndemande d'un admin",
    "push": "push",
    "poll": "poll",
    "spawns": "lance",
    "calls out": "appelle",
    "writes": "écrit",
}


def draw(theme, prefix, lang="en"):
    f = Fig(theme, prefix, lang, FR)
    xs = (52, 292, 532, 772)

    # Readers and clients (ApiEndpoints*.cs, HubAuthentication, HubTokenHandler, the device flow).
    readers = [
        [("name", "People in a browser"), ("body", "the launcher's screens:"),
         ("bodyink", "New analysis, Recent,\nSources, Incidents,\nCorrelations, Recap,\nDisclosures, Coverage")],
        [("name", "`perf-sentinel login`"), ("body", "a developer's terminal"), ("gap", 2),
         ("body", L_LOGIN)],
        [("name", "IDE plugin, CI job"), ("mono", "`GET /api/findings`"),
         ("body", "never a screen; with"), ("body", "`Hub:Access`, a bearer"), ("body", "machine token")],
        [("name", "CI job, disclosures"), ("body", "a period's public report\nto `/api/import/disclosures`"),
         ("body", "with its own `X-API-Key`")],
    ]
    rh = max(f.height(lines) for lines in readers)
    for x, lines in zip(xs, readers):
        f.node(x, 88, 216, lines, h=rh, valign="top")
    z1b = 88 + rh + 24
    f.zone(32, 24, 976, z1b - 24, "Readers and clients",
           "each asks for its own side; `Hub:Auth` and `Hub:Access` decide who may")

    # The Hub (Program.cs, Storage/Schema.cs, Recaps/RecapCo2.cs).
    hy = z1b + 40
    hub = f.node(52, hy, 936, [
        ("name", "PerfSentinelHub"),
        ("body", "one NativeAOT service, one SQLite file: findings, detection ledger, incidents, runs, recaps, disclosures"),
        ("body", "the recap reads the ledger: the counted avoidable volume and a low to high CO2 range"),
    ], kind="focal")
    for x in xs:
        f.wire([(x + 108, z1b), (x + 108, hy)])

    # The fleet (SourcePoller, DaemonClient, AckRelay; the import routes).
    z2 = hub[1] + hub[3] + 56
    ny = z2 + 64
    dmn = f.node(52, ny, 424, [
        ("name", "perf-sentinel daemons"), ("body", "one per environment"), ("gap", 2),
        ("bodyink", "push: `POST /api/import/*`"),
        ("bodyink", "poll: status, findings, incidents,"), ("bodyink", "acks, detection ledger"),
        ("bodyink", "a run: `GET api/export/report`"),
        ("bodyink", "an ack: the relay, in the reader's name"),
    ])
    back = f.node(52, dmn[1] + dmn[3] + 20, 424, [
        ("name", "Trace backends"), ("body", "Tempo, Jaeger query; read by the\nengine during a run, never otherwise"),
    ])

    # The engine (AnalysisRunner, CardRenderer, DisclosureRenderer).
    ex = 564
    eng = f.node(ex, ny, 424, [
        ("name", "perf-sentinel"), ("body", "a subprocess, never resident; every spawn:"), ("gap", 2),
        ("bodyink", "a backend run: `tempo` or `jaeger-query`, then `report`"),
        ("bodyink", "a daemon run: `report`"),
        ("bodyink", L_RETRY),
        ("bodyink", "share cards: `card keygen`, `card render`"),
        ("bodyink", L_VERIFY),
        ("bodyink", "a disclosure PDF: `disclose-pdf`"),
        ("bodyink", "at startup: `--version` and `--help` probes"),
    ])
    html = f.node(ex, eng[1] + eng[3] + 20, 424, [
        ("name", "`{id}.html`"), ("body", L_HTML), ("body", "served to the launcher's iframe"),
    ])
    z2b = max(back[1] + back[3], html[1] + html[3]) + 24
    f.zone(32, z2, 464, z2b - z2, "The fleet", "only configured `Sources`")
    f.zone(544, z2, 464, z2b - z2, "The engine, spawned", "the perf-sentinel binary shipped in the image")

    hb = hub[1] + hub[3]
    f.wire([(200, z2), (200, hb)])
    f.label(190, (hb + z2) / 2, "push", anchor="end")
    f.wire([(328, hb), (328, z2)])
    f.label(338, (hb + z2) / 2, "poll", anchor="start")
    f.wire([(776, hb), (776, z2)])
    f.label(786, (hb + z2) / 2, "spawns", anchor="start")
    f.wire([(ex + 212, eng[1] + eng[3]), (ex + 212, html[1])])
    f.label(ex + 222, (eng[1] + eng[3] + html[1]) / 2, "writes", anchor="start", bg="zone")

    # Outbound (UpdateChecker, JiraClient, RecapMailer, RecapWebhook, WebhookDelivery, CardRenderer.VerifyAsync).
    z3 = z2b + 48
    oy = z3 + 64
    outs = [
        ([("name", "api.github.com"), ("body", "once a day, the newest\nreleases; on by default,\n`Hub:UpdateCheck`")], "step"),
        ([("name", "Jira"), ("body", "`Hub:Jira`: the tickets"), ("body", "of the recap's actions")], "soft"),
        ([("name", "SMTP relay, webhooks"), ("body", "`Hub:Recaps:Smtp`,"), ("body", "`Hub:Recaps:Webhooks`,"),
          ("body", "`Hub:Disclosures:Webhooks`")], "soft"),
        ([("name", "Card attachment check"), ("body", L_DOH)], "soft"),
    ]
    oh = max(f.height(lines) for lines, _ in outs)
    for x, (lines, kind) in zip(xs, outs):
        f.node(x, oy, 216, lines, kind=kind, h=oh, valign="top")
    z3b = oy + oh + 24
    f.zone(32, z3, 976, z3b - z3, "Outbound, besides the sources", "dashed: off until configured or asked")
    # Down from the Hub, through the gap between the fleet and the engine.
    f.wire([(520, hb), (520, z3)])
    f.label(530, (z2b + z3) / 2, "calls out", anchor="start")

    fig_h = z3b + 24
    return f.svg(W, fig_h, *((TITLE, DESC) if lang == "en" else (TITLE_FR, DESC_FR)))
