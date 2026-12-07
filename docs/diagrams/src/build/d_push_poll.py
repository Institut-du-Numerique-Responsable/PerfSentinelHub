"""push-and-poll: the two collection paths, what each writes, and the fact only one owns.

Redraw of the former docs/diagrams/mmd/push-and-poll.mmd, checked against
PerfSentinelHub/Api/ApiEndpoints.cs (ImportFindingsAsync, PushImportAsync, AdmitImport,
the import caps), Api/RequestGate.cs (ImportGate), Collection/FindingParser.cs,
Collection/PollWorker.cs, Collection/Backoff.cs, Collection/SourcePoller.cs (PollAsync),
Collection/DaemonClient.cs, Collection/DetectionReader.cs, Collection/DetectionLedgerParser.cs,
Storage/HubDatabase.cs (WriteGateWait) and Storage/HubDatabase.Detections.cs (the merge rules).
Since the Mermaid source the push gained incidents, correlations and the detection ledger,
the poll its incident, ack and ledger reads, and a ledger day the scoring fields of
perf-sentinel 0.51.0 with the per-service traces of detection_day_services.
"""
from lib import Fig, fr_int

SLUG = "push-and-poll"
TITLE = "Push and poll: which path owns which fact"
DESC = ("The daemon pushes findings, incidents, correlation episodes and detection ledger pages to the import routes, "
        "under a key, a size cap and a five-second wait for the write lock. Every hour the Hub polls the daemon's "
        "status, findings, incidents, acks and detection ledger, and backs off from one second to five minutes after "
        "a failure. Both paths write the same idempotent rows; only the poll's first two reads set or clear "
        "reachability.")
W = 1040

# Code constants the figure draws, checked against the C# sources by build.py.
MIB = 1024 * 1024
BATCH = 100
FINDINGS_MIB, INCIDENTS_MIB, CORRELATIONS_MIB, DETECTIONS_MIB = 2, 4, 1, 8
IMPORTS = 4
LOCK_S = 5
POLL_H = 1
POLLS = 4
FINDINGS_LIMIT = 1000
INCIDENT_PAGE = 100
LEDGER_PAGE = 5000
LEDGER_PAGES = 128
BACKOFF_FIRST_S, BACKOFF_MAX_S = 1, 300
SERVICES = 1025
CS_INPUTS = {
    "PerfSentinelHub/Api/ApiEndpoints.cs": {
        "ApiEndpoints.MaxBodyBytes": FINDINGS_MIB * MIB,
        "ApiEndpoints.IncidentImportMaxBytes": INCIDENTS_MIB * MIB,
        "ApiEndpoints.CorrelationImportMaxBytes": CORRELATIONS_MIB * MIB,
        "ApiEndpoints.DetectionImportMaxBytes": DETECTIONS_MIB * MIB,
    },
    "PerfSentinelHub/Collection/FindingParser.cs": {"FindingParser.MaxImportFindings": BATCH},
    "PerfSentinelHub/Api/RequestGate.cs": {"ImportGate.MaxImports": IMPORTS},
    "PerfSentinelHub/Storage/HubDatabase.cs": {"HubDatabase.WriteGateWait": LOCK_S},
    "PerfSentinelHub/Configuration/HubOptions.cs": {
        "HubOptions.PollInterval": POLL_H * 3600,
        "HubOptions.MaxConcurrentPolls": POLLS,
    },
    "PerfSentinelHub/Collection/DaemonClient.cs": {
        "DaemonClient.FindingsLimit": FINDINGS_LIMIT,
        "DaemonClient.IncidentsPageSize": INCIDENT_PAGE,
        "DaemonClient.DetectionsPageSize": LEDGER_PAGE,
    },
    "PerfSentinelHub/Collection/DetectionReader.cs": {"DetectionReader.PagesCap": LEDGER_PAGES},
    "PerfSentinelHub/Collection/DetectionLedgerParser.cs": {"DetectionLedgerParser.MaxServicesPerDay": SERVICES},
    "PerfSentinelHub/Collection/Backoff.cs": {
        "Backoff.FirstDelayMs": BACKOFF_FIRST_S * 1000,
        "Backoff.MaxDelayMs": BACKOFF_MAX_S * 1000,
    },
}
L_PUSH_SUB = f"the source's `X-API-Key`; one body per source, {IMPORTS} at once"
L_FINDINGS = f"1 to {BATCH} findings, {FINDINGS_MIB} MiB"
L_INCIDENTS = f"{INCIDENTS_MIB} MiB"
L_CORRELATIONS = f"{CORRELATIONS_MIB} MiB, push only"
L_DETECTIONS = f"{DETECTIONS_MIB} MiB"
L_LOCK = f"Write lock: waits {LOCK_S} s"
L_POLL_SUB = f"every `PollInterval`, {POLL_H} hour; {POLLS} sources at once"
L_STEP2 = f"2 · `GET api/findings`, `limit={FINDINGS_LIMIT}`, `include_acked=true`"
L_STEP3 = f"3 · `GET api/incidents`, pages of {INCIDENT_PAGE}"
L_STEP5 = f"5 · `GET api/detections`, {LEDGER_PAGE:,} rows a page,"
L_STEP5B = f"{LEDGER_PAGES} pages at most"
L_BACKOFF = (f"retries after {BACKOFF_FIRST_S} s, doubling up to {BACKOFF_MAX_S} s,\n"
             "back to `PollInterval` once it succeeds")
L_SERVICES = f"go to `detection_day_services`, {SERVICES:,} services a day at most"
NOTE = ("A push that lands while the poll fails leaves the source unreachable: reachability is a poll fact, not a "
        "data fact.",)

TITLE_FR = "Push et poll : quel chemin possède quel fait"
DESC_FR = ("Le daemon pousse findings, incidents, épisodes de corrélation et pages du registre de détections vers les "
           "routes d'import, sous une clé, un plafond de taille et cinq secondes d'attente du verrou d'écriture. "
           "Toutes les heures, le Hub interroge le statut, les findings, les incidents, les acks et le registre de "
           "détections du daemon, et espace ses essais d'une seconde à cinq minutes après un échec. Les deux chemins "
           "écrivent les mêmes lignes idempotentes ; seules les deux premières lectures du poll posent ou lèvent la "
           "joignabilité.")
NOTE_FR = ("Un push qui arrive pendant que le poll échoue laisse la source injoignable : la joignabilité est un fait du "
           "poll, pas des données.",)
# English label -> French label; `code` spans are never translated.
FR = {
    "perf-sentinel daemon": "Daemon perf-sentinel",
    "pushes through `[daemon.hub_export]`, answers the poll on its own HTTP port":
        "pousse via `[daemon.hub_export]`, répond au poll sur son propre port HTTP",
    "Push, the primary path": "Push, le chemin principal",
    L_PUSH_SUB: f"la `X-API-Key` de la source ; un corps par source, {IMPORTS} à la fois",
    "Import routes": "Routes d'import",
    "and its `/by-grouping` form, split by grouping": "et sa forme `/by-grouping`, scindée par grouping",
    L_FINDINGS: f"1 à {BATCH} findings, {FINDINGS_MIB} Mio",
    L_INCIDENTS: f"{INCIDENTS_MIB} Mio",
    L_CORRELATIONS: f"{CORRELATIONS_MIB} Mio, push seul",
    L_DETECTIONS: f"{DETECTIONS_MIB} Mio",
    "The ledger push answers `watch`": "Le push du registre répond `watch`",
    "the fixed findings this source has not yet\nconfirmed fixed; the daemon then counts\ntheir passes below the threshold":
        "les findings corrigés que cette source n'a\npas encore confirmés ; le daemon compte\nensuite leurs "
        "passages sous le seuil",
    L_LOCK: f"Verrou d'écriture : {LOCK_S} s d'attente",
    "then `503`, `Retry-After: 1`, nothing written:\na slow uploader never stalls the fleet":
        "puis `503`, `Retry-After: 1`, rien n'est écrit :\nun envoi lent ne bloque jamais la flotte",
    "Poll, the safety net": "Poll, le filet de sécurité",
    L_POLL_SUB: f"chaque `PollInterval`, {POLL_H} heure ; {POLLS} sources à la fois",
    "Five reads, in order": "Cinq lectures, dans l'ordre",
    "1 · `GET api/status`, the version is mandatory": "1 · `GET api/status`, la version est obligatoire",
    L_STEP3: f"3 · `GET api/incidents`, pages de {INCIDENT_PAGE}",
    L_STEP5: f"5 · `GET api/detections`, {fr_int(LEDGER_PAGE)} lignes par page,",
    L_STEP5B: f"{LEDGER_PAGES} pages au plus",
    "only 1 and 2 decide reachability": "seules 1 et 2 décident de la joignabilité",
    "Write lock: waits as long as it takes": "Verrou d'écriture : attend le temps qu'il faut",
    "the Hub's own scheduled work, which can wait": "le travail planifié du Hub, qui peut attendre",
    "A failed poll": "Un poll en échec",
    L_BACKOFF: (f"réessaie après {BACKOFF_FIRST_S} s, en doublant jusqu'à {BACKOFF_MAX_S} s,\n"
                "puis revient à `PollInterval` après un succès"),
    "pushes": "pousse",
    "asks": "interroge",
    "writes": "écrit",
    "SQLite, one file": "SQLite, un seul fichier",
    "both paths write the same rows, idempotent: a replay or an overlap lands on the same values":
        "les deux chemins écrivent les mêmes lignes, idempotentes : un rejeu ou un chevauchement donne les mêmes valeurs",
    "keyed on signature,": "clé : la signature,",
    "both paths": "les deux chemins",
    "one merge rule": "une seule règle de fusion",
    "for both paths": "pour les deux chemins",
    "push only": "push seul",
    "poll only, the mirror": "poll seul, le miroir",
    "of the daemon's acks": "des acks du daemon",
    "Detection ledger": "Registre de détections",
    "absolute values per UTC day, merged by maximum, from both paths":
        "valeurs absolues par jour UTC, fusionnées par maximum, depuis les deux chemins",
    "a day also keeps `avoidable_gco2_high`, `energy_models`, `traces_analyzed`":
        "un jour garde aussi `avoidable_gco2_high`, `energy_models`, `traces_analyzed`",
    "and the N+1 threshold and window; the traces of each service":
        "ainsi que le seuil et la fenêtre N+1 ; les traces de chaque service",
    L_SERVICES: f"vont dans `detection_day_services`, {fr_int(SERVICES)} services par jour au plus",
    "a page with one value out of bounds is refused whole:": "une page avec une seule valeur hors bornes est refusée",
    "a maximum once stored never comes down": "en entier : un maximum stocké ne redescend jamais",
    "set and cleared by poll": "posé et levé par les",
    "reads 1 and 2; the push": "lectures 1 et 2 du poll ;",
    "never touches it": "le push n'y touche jamais",
}


def draw(theme, prefix, lang="en"):
    f = Fig(theme, prefix, lang, FR)

    # The daemon (perf-sentinel [daemon.hub_export]; DaemonClient for the poll).
    dmn = f.node(52, 24, 936, [("name", "perf-sentinel daemon"),
                               ("body", "pushes through `[daemon.hub_export]`, answers the poll on its own HTTP port")])

    # Push (ApiEndpoints.cs MapHubApi import routes, AdmitImport, PushImportAsync, ImportDetectionsAsync).
    z1 = dmn[1] + dmn[3] + 48
    py = z1 + 64
    routes = f.node(52, py, 440, [
        ("name", "Import routes"), ("gap", 2),
        ("row", "body", "`POST /api/import/findings`", "body", L_FINDINGS),
        ("row", "body", "`POST /api/import/incidents`", "body", L_INCIDENTS),
        ("row", "body", "`POST /api/import/correlations`", "body", L_CORRELATIONS),
        ("row", "body", "`POST /api/import/detections`", "body", L_DETECTIONS),
        ("body", "and its `/by-grouping` form, split by grouping"),
    ])
    watch = f.node(52, routes[1] + routes[3] + 16, 440, [
        ("name", "The ledger push answers `watch`"),
        ("body", "the fixed findings this source has not yet\nconfirmed fixed; the daemon then counts\n"
                 "their passes below the threshold"),
    ])
    lock = f.node(52, watch[1] + watch[3] + 16, 440, [
        ("name", L_LOCK),
        ("body", "then `503`, `Retry-After: 1`, nothing written:\na slow uploader never stalls the fleet"),
    ])

    # Poll (PollWorker, SourcePoller.PollAsync, DaemonClient, DetectionReader, Backoff).
    steps = f.node(548, py, 440, [
        ("name", "Five reads, in order"), ("gap", 2),
        ("bodyink", "1 · `GET api/status`, the version is mandatory"),
        ("bodyink", L_STEP2),
        ("bodyink", L_STEP3),
        ("bodyink", "4 · `GET api/acks?include_toml=true`"),
        ("bodyink", L_STEP5),
        ("bodyink", L_STEP5B),
        ("gap", 4), ("tag", "only 1 and 2 decide reachability"),
    ], kind="focal")
    block = f.node(548, steps[1] + steps[3] + 16, 440, [
        ("name", "Write lock: waits as long as it takes"),
        ("body", "the Hub's own scheduled work, which can wait"),
    ])
    retry = f.node(548, block[1] + block[3] + 16, 440, [("name", "A failed poll"), ("body", L_BACKOFF)])

    z1b = max(lock[1] + lock[3], retry[1] + retry[3]) + 24
    f.zone(32, z1, 480, z1b - z1, "Push, the primary path", L_PUSH_SUB)
    f.zone(528, z1, 480, z1b - z1, "Poll, the safety net", L_POLL_SUB)
    dy = dmn[1] + dmn[3]
    f.wire([(272, dy), (272, z1)])
    f.label(282, (dy + z1) / 2, "pushes", anchor="start")
    f.wire([(768, z1), (768, dy)])
    f.label(778, (dy + z1) / 2, "asks", anchor="start")

    # Stores (Schema.cs; HubDatabase.Detections.cs DetectionDayUpsert, DetectionDayServiceUpsert;
    # DetectionLedgerParser.cs, refused whole; SourcePoller MarkSource calls).
    z2 = z1b + 48
    sy = z2 + 64
    xs = (52, 292, 532, 772)
    row = [
        [("name", "`findings`"), ("body", "keyed on signature,"), ("body", "both paths")],
        [("name", "`incidents`"), ("body", "one merge rule"), ("body", "for both paths")],
        [("name", "`correlation_episodes`"), ("body", "push only")],
        [("name", "`source_acks`"), ("body", "poll only, the mirror"), ("body", "of the daemon's acks")],
    ]
    rh = max(f.height(lines) for lines in row)
    for x, lines in zip(xs, row):
        f.node(x, sy, 216, lines, h=rh, valign="top")
    ly = sy + rh + 20
    ledger = f.node(52, ly, 696, [
        ("name", "Detection ledger"),
        ("mono", "`detection_days`, `detection_day_services`, `detection_counts`"),
        ("body", "absolute values per UTC day, merged by maximum, from both paths"),
        ("gap", 4),
        ("bodyink", "a day also keeps `avoidable_gco2_high`, `energy_models`, `traces_analyzed`"),
        ("bodyink", "and the N+1 threshold and window; the traces of each service"),
        ("bodyink", L_SERVICES),
        ("gap", 4),
        ("body", "a page with one value out of bounds is refused whole:"),
        ("body", "a maximum once stored never comes down"),
    ], kind="focal")
    state = f.node(772, ly, 216, [
        ("name", "`source_state`"), ("mono", "`unreachable_since_ms`"), ("gap", 2),
        ("body", "set and cleared by poll"), ("body", "reads 1 and 2; the push"), ("body", "never touches it"),
    ], h=ledger[3], valign="top")
    z2b = ly + ledger[3] + 24
    f.zone(32, z2, 976, z2b - z2, "SQLite, one file",
           "both paths write the same rows, idempotent: a replay or an overlap lands on the same values")
    f.wire([(272, z1b), (272, z2)])
    f.label(282, (z1b + z2) / 2, "writes", anchor="start")
    f.wire([(768, z1b), (768, z2)])
    f.label(778, (z1b + z2) / 2, "writes", anchor="start")

    ny = z2b + 36
    f.text_lines(32, ny, NOTE if lang == "en" else NOTE_FR, "note")
    fig_h = ny + 24
    return f.svg(W, fig_h, *((TITLE, DESC) if lang == "en" else (TITLE_FR, DESC_FR)))
