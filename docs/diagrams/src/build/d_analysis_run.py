"""analysis-run: what a launched analysis does, from the form to the embedded report.

Redraw of the former docs/diagrams/mmd/analysis-run.mmd as a five-lifeline sequence,
checked against PerfSentinelHub/Api/ApiEndpoints.Analysis.cs (SubmitAnalysisAsync,
GetAnalysisAsync, GetReportAsync), Analysis/AnalysisWorker.cs (DrainAsync, TryRunOneAsync,
ExecuteRunAsync), Analysis/AnalysisRunner.cs (RunAsync, QueryBackendAsync,
RenderWithDbStatAsync, RenderAsync), Collection/DaemonClient.cs (FetchReportSnapshotAsync)
and Storage/HubDatabase.Analysis.cs (TryClaimNextRunAsync). SQLite is no lifeline here:
the run's row changes are named on the messages and in the notes.
"""
from lib import Fig, STYLES

SLUG = "analysis-run"
TITLE = "What a launched analysis actually does"
DESC = ("The launcher posts the request, which the Hub validates against the source before queuing it, and gets a "
        "202 with the run's location. An analysis worker, idle for a second at a time, claims the oldest pending run. "
        "For a daemon source it fetches the daemon's report export; for a trace backend it spawns the engine's tempo "
        "or jaeger-query, which queries the backend and returns the report JSON. A second spawn, report, writes the "
        "HTML. The launcher polls the run until it reads succeeded and shows the report in an iframe.")
W = 1040

# Code constants the figure draws, checked against the C# sources by build.py.
IDLE_S = 1
WORKERS = 2
PER_WORKER = 4
JSON_MIB = 256
CS_INPUTS = {
    "PerfSentinelHub/Analysis/AnalysisWorker.cs": {"AnalysisWorker.IdleDelay": IDLE_S},
    "PerfSentinelHub/Configuration/HubOptions.cs": {"AnalysisOptions.Workers": WORKERS},
    "PerfSentinelHub/Api/ApiEndpoints.Analysis.cs": {"ApiEndpoints.PendingRunsPerWorker": PER_WORKER},
    "PerfSentinelHub/Analysis/AnalysisRunner.cs": {"AnalysisRunner.MaxReportJsonBytes": JSON_MIB * 1024 * 1024},
}
L_WORKERS = f"`Workers`, {WORKERS}"
N_SUBMIT = ("Validated against the source kind before",
            "anything is queued: an impossible pair is",
            "refused while the form is still open.",
            f"{PER_WORKER} pending runs per worker, then `503`.")
N_ACCEPT = ("with `Location: /api/analyses/{id}`",)
N_EXPORT = ("`GET api/export/report`: the daemon already",
            "holds the report JSON, so nothing queries.")
N_CLAIM = ("`TryClaimNextRunAsync`: the oldest `pending`",
           "run becomes `running`. The source is read",
           "again, the free memory checked, and",
           "`Timeout` starts.")
N_SPAWN = ("`tempo` or `jaeger-query`. The auth header",
           "travels in an environment variable, never",
           f"on argv; the JSON comes on stdout, {JSON_MIB} MiB",
           "at most.")
N_RENDER = ("`report --input --output`, the only command",
            "that writes HTML, in the report directory;",
            "run once more without the `pg-stat` and",
            "`mysql-stat` tabs when they make it fail.")
N_DONE = ("The run is `succeeded`, its html kept",
          "`ReportRetention`.")
N_SHOW = ("`GET /api/analyses/{id}` until the run ends;",
          "then the launcher shows `/reports/{id}.html`",
          "in an iframe.")

TITLE_FR = "Ce que fait vraiment une analyse lancée"
DESC_FR = ("Le lanceur envoie la demande, que le Hub valide contre la source avant de la mettre en file, et reçoit un "
           "202 avec l'adresse du run. Un worker d'analyse, au repos, essaie chaque seconde de prendre le plus ancien "
           "run pending. Pour une source daemon, il lit l'export de rapport du daemon ; pour un backend de traces, il "
           "lance tempo ou jaeger-query, qui interroge le backend et renvoie le JSON du rapport. Un second lancement, "
           "report, écrit le HTML. Le lanceur interroge le run jusqu'à lire succeeded et affiche le rapport dans une "
           "iframe.")
NOTES_FR = {
    N_SUBMIT: ("Validé contre le type de source avant toute",
               "mise en file : une combinaison impossible est",
               "refusée pendant que le formulaire est ouvert.",
               f"{PER_WORKER} runs en attente par worker, puis `503`."),
    N_ACCEPT: ("avec `Location: /api/analyses/{id}`",),
    N_EXPORT: ("`GET api/export/report` : le daemon tient",
               "déjà le JSON du rapport, aucune requête",
               "n'est lancée."),
    N_CLAIM: ("`TryClaimNextRunAsync` : le plus ancien run",
              "`pending` passe à `running`. La source est",
              "relue, la mémoire libre vérifiée, et le",
              "`Timeout` démarre."),
    N_SPAWN: ("`tempo` ou `jaeger-query`. L'en-tête",
              "d'authentification passe par une variable",
              "d'environnement, jamais par argv ; le JSON",
              f"arrive sur stdout, {JSON_MIB} Mio au plus."),
    N_RENDER: ("`report --input --output`, la seule commande",
               "qui écrit du HTML, dans le dossier des rapports ;",
               "relancée une fois sans les onglets `pg-stat` et",
               "`mysql-stat` quand ils la font échouer."),
    N_DONE: ("Le run est `succeeded`, son html gardé",
             "`ReportRetention`."),
    N_SHOW: ("`GET /api/analyses/{id}` jusqu'à la fin du run ;",
             "le lanceur affiche alors `/reports/{id}.html`",
             "dans une iframe."),
}
# A label the drawing and the French table share.
L_REPORT = "report JSON"
# English label -> French label; `code` spans are never translated.
FR = {
    "Launcher": "Lanceur",
    "the browser": "le navigateur",
    "Hub API": "API du Hub",
    "Analysis workers": "Workers d'analyse",
    "perf-sentinel": "perf-sentinel",
    "a subprocess": "un sous-processus",
    "Source": "Source",
    "daemon or backend": "daemon ou backend",
    "each second": "chaque seconde",
    "while idle": "au repos",
    "daemon source": "source daemon",
    "trace backend": "backend de traces",
    L_REPORT: "JSON du rapport",
    "spawns the query": "lance la requête",
    "queries the backend": "interroge le backend",
    "spawns `report`": "lance `report`",
    "`{id}.html` written": "`{id}.html` écrit",
    "polls": "interroge",
}

XS = (88, 240, 392, 544, 696)  # Launcher, Hub API, worker, engine, source
NOTE_X = 752


def draw(theme, prefix, lang="en"):
    f = Fig(theme, prefix, lang, FR)
    launcher, api, worker, engine, source = XS

    heads = [
        [("name", "Launcher"), ("body", "the browser")],
        [("name", "Hub API")],
        [("name", "Analysis workers"), ("body", L_WORKERS)],
        [("name", "perf-sentinel"), ("body", "a subprocess")],
        [("name", "Source"), ("body", "daemon or backend")],
    ]
    hh = max(f.height(lines) for lines in heads)
    for cx, lines in zip(XS, heads):
        f.node(cx - 72, 24, 144, lines, h=hh, align="middle", pad=8)
    top = 24 + hh

    def note(y, lines):
        f.text_lines(NOTE_X, y, lines if lang == "en" else NOTES_FR[lines], "note")

    def msg(y, a, b, s, ret=False, color="conn", anchor="middle"):
        """A message from lifeline a to b at y, its label just above the arrow."""
        end = b - 6 if b > a else b + 6
        f.wire([(a + (4 if b > a else -4), y), (end, y)], color=color, dashed=ret)
        lx = (a + b) / 2 if anchor == "middle" else min(a, b) + 12
        f.label(lx, y - 12, s, anchor=anchor, style="body")

    rows = []
    y = top + 56
    # Submission (SubmitAnalysisAsync).
    msg(y, launcher, api, "`POST /api/analyses`")
    note(y - 12, N_SUBMIT)
    rows.append(y)
    y += 72
    msg(y, api, launcher, "`202`", ret=True)
    note(y - 4, N_ACCEPT)
    y += 72

    # Claim (DrainAsync, TryClaimNextRunAsync, ExecuteRunAsync, RunAsync).
    claim_y = y
    loop_r = worker + 40
    f.wire([(worker + 4, y - 12), (loop_r, y - 12), (loop_r, y + 8), (worker + 6, y + 8)])
    # Two lines: one would reach the Hub API lifeline in French.
    f.label(worker - 12, y - 28, "each second", anchor="end", style="body")
    f.label(worker - 12, y - 10, "while idle", anchor="end", style="body")
    note(y - 20, N_CLAIM)
    y += 72

    # The two sources (FetchReportSnapshotAsync, or QueryBackendAsync on the engine).
    fx0, fx1 = worker - 64, source + 32
    frame_top = y - 8
    y += 40
    msg(y, worker, source, "`api/export/report`", anchor="start")
    note(y - 12, N_EXPORT)
    y += 44
    msg(y, source, worker, L_REPORT, ret=True, anchor="start")
    div_y = y + 24
    y = div_y + 48
    spawn_top = y
    msg(y, worker, engine, "spawns the query", anchor="start")
    note(y - 12, N_SPAWN)
    y += 44
    msg(y, engine, source, "queries the backend")
    y += 44
    msg(y, engine, worker, L_REPORT, ret=True, anchor="start")
    spawn_end = y
    frame_bot = y + 20
    f.raw(f'<rect x="{fx0}" y="{frame_top}" width="{fx1 - fx0}" height="{frame_bot - frame_top}" rx="4" '
          f'fill="none" stroke="{f.c("node_stroke")}" stroke-width="1"/>', layer="under")
    f.raw(f'<line x1="{fx0 + 8}" y1="{div_y}" x2="{fx1 - 8}" y2="{div_y}" stroke="{f.c("node_stroke")}" '
          f'stroke-width="1" stroke-dasharray="4,3"/>', layer="under")
    f.raw(f'<rect x="{fx0}" y="{frame_top}" width="40" height="18" rx="2" fill="{f.c("paper")}" '
          f'stroke="{f.c("node_stroke")}" stroke-width="1"/>', layer="labels")
    f.text(fx0 + 20, frame_top + 13, "alt", "tag", anchor="middle", layer="labels", translated=True)
    for gy, guard in ((frame_top + 13, "daemon source"), (div_y + 18, "trace backend")):
        f.text(worker + 16, gy, "[" + f.t(guard) + "]", "alabel", layer="labels", translated=True)
        f.box(worker + 16, gy, "[" + f.t(guard) + "]", "alabel")
    y = frame_bot + 48

    # The render (RenderWithDbStatAsync, RenderAsync).
    render_top = y
    msg(y, worker, engine, "spawns `report`", anchor="start")
    note(y - 12, N_RENDER)
    y += 52
    msg(y, engine, worker, "`{id}.html` written", ret=True, anchor="start")
    render_end = y
    note(y + 44, N_DONE)
    work_end = y + 16
    y += 124

    # The launcher's poll (GetAnalysisAsync) and the report (GetReportAsync).
    poll_top = y
    msg(y, launcher, api, "polls")
    note(y - 12, N_SHOW)
    y += 64
    msg(y, api, launcher, "`succeeded`", ret=True, color="accent")
    poll_end = y
    bottom = y + 32

    # Lifelines, then the activation bars over them.
    for cx in XS:
        f.lifeline(cx, top, bottom)

    def bar(cx, y0, y1):
        f.raw(f'<rect x="{cx - 4}" y="{y0}" width="8" height="{y1 - y0}" fill="{f.c("chip")}" '
              f'stroke="{f.c("conn")}" stroke-width="0.8"/>', layer="wires")

    bar(api, rows[0] - 8, rows[0] + 80)
    bar(worker, claim_y - 20, work_end)
    bar(engine, spawn_top - 8, spawn_end + 8)
    bar(engine, render_top - 8, render_end + 8)
    bar(api, poll_top - 8, poll_end + 8)

    fig_h = bottom + 24
    return f.svg(W, fig_h, *((TITLE, DESC) if lang == "en" else (TITLE_FR, DESC_FR)))
