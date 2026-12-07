"""run-states: the states an analysis run passes through and what moves each edge.

Redraw of the former docs/diagrams/mmd/run-states.mmd, checked against
PerfSentinelHub/Analysis/AnalysisWorker.cs (StartAsync, DrainAsync,
SweepExpiredReportsAsync, ExecuteRunAsync), Analysis/AnalysisRunner.cs (RunAsync),
Storage/HubDatabase.Analysis.cs (TryClaimNextRunAsync, InterruptRunningRunsAsync,
ExpireRunsAsync), Api/ApiEndpoints.Analysis.cs (SubmitAnalysisAsync),
Maintenance/RetentionWorker.cs and Storage/HubDatabase.cs (PurgeChunkAsync).
Two corrections to the Mermaid source: a source removed or changed while the run
waited fails it once claimed, from running, and a restart interrupts pending runs too.
"""
from lib import Fig

SLUG = "run-states"
TITLE = "A run reaches a terminal state, whatever happens"
DESC = ("A submitted run waits as pending until one of the analysis workers claims the oldest one, which makes it "
        "running. It ends succeeded when the report is rendered, failed with one of eleven codes, or interrupted when "
        "the Hub restarts while it waits or runs. A succeeded run becomes expired when its report is swept. Nothing "
        "is retried, and every finished row leaves after the run retention.")
W = 1040

# Code constants the figure draws, checked against the C# sources by build.py.
WORKERS = 2
PER_WORKER = 4
TIMEOUT_S = 300
REPORT_H = 24
RUN_DAYS = 30
CODES = ["source_unreachable", "source_auth_failed", "source_rejected_request", "fetches_failed", "timeout",
         "output_too_large", "binary_failed", "engine_out_of_memory", "invalid_request", "hub_memory_low", "internal"]
CS_INPUTS = {
    "PerfSentinelHub/Configuration/HubOptions.cs": {
        "AnalysisOptions.Workers": WORKERS,
        "AnalysisOptions.Timeout": TIMEOUT_S,
        "AnalysisOptions.ReportRetention": REPORT_H * 3600,
        "AnalysisOptions.RunRetention": RUN_DAYS * 86400,
    },
    "PerfSentinelHub/Api/ApiEndpoints.Analysis.cs": {"ApiEndpoints.PendingRunsPerWorker": PER_WORKER},
    "PerfSentinelHub/Analysis/Models/AnalysisErrorCodes.cs": {"AnalysisErrorCodes.*": CODES},
    "PerfSentinelHub/Storage/Models/StorageModels.cs": {
        "AnalysisStatuses.*": ["pending", "running", "succeeded", "failed", "interrupted", "expired"],
    },
}
L_PENDING = f"{PER_WORKER} per worker at most, then `503`"
L_RUNNING = f"one of `Workers` ({WORKERS}) runs it,"
L_TIMEOUT = f"all of it under `Timeout`, {TIMEOUT_S} s"
L_INTR = "the Hub stopped while the run\nwaited or ran; marked at its\nnext startup, never resumed"
L_KEPT = f"kept `ReportRetention`, {REPORT_H} h"
NOTE = ("Nothing is retried, ever: a silent replay would fire a second heavy query at a backend nobody asked twice.",
        f"Every finished row leaves after `Hub:Analysis:RunRetention`, {RUN_DAYS} days; until then an expired run "
        "can be launched again as it was.")

TITLE_FR = "Un run atteint toujours un état final"
DESC_FR = ("Un run soumis attend à l'état pending qu'un des workers d'analyse prenne le plus ancien, qui passe alors "
           "à running. Il finit succeeded quand le rapport est rendu, failed avec l'un des onze codes, ou interrupted "
           "quand le Hub redémarre pendant qu'il attend ou tourne. Un run succeeded devient expired quand son rapport "
           "est balayé. Rien n'est relancé, et chaque ligne terminée part au bout de la rétention des runs.")
NOTE_FR = ("Rien n'est jamais relancé : un rejeu silencieux enverrait une seconde requête lourde à un backend qu'on n'a "
           "sollicité qu'une fois.",
           f"Chaque ligne terminée part au bout de `Hub:Analysis:RunRetention`, {RUN_DAYS} jours ; d'ici là, un run "
           "expiré peut être relancé à l'identique.")
# English label -> French label; `code` spans are never translated.
FR = {
    "waiting for a worker,": "attend un worker,",
    L_PENDING: f"{PER_WORKER} par worker au plus, puis `503`",
    L_RUNNING: f"exécuté par l'un des `Workers` ({WORKERS}),",
    L_TIMEOUT: f"le tout sous `Timeout`, {TIMEOUT_S} s",
    "the report html exists,": "le html du rapport existe,",
    L_KEPT: f"gardé `ReportRetention`, {REPORT_H} h",
    "the html was deleted,": "le html a été supprimé,",
    "the row and its parameters stay": "la ligne et ses paramètres restent",
    "eleven codes, stderr stays in the log": "onze codes, le stderr reste dans le journal",
    L_INTR: "arrêt du Hub pendant que le\nrun attendait ou tournait ;\nmarqué au démarrage suivant,\njamais repris",
    "oldest first, claimed atomically": "le plus ancien d'abord, pris de façon atomique",
    "report rendered": "rapport rendu",
    "swept every minute": "balayage chaque minute",
    "fails": "échec",
    "restart": "redémarrage",
}


def draw(theme, prefix, lang="en"):
    f = Fig(theme, prefix, lang, FR)
    mx, mw = 368, 256
    cx = mx + mw / 2
    lx, lw = 32, 232
    rx, rw = 672, 336

    # Start: the submission (ApiEndpoints.Analysis.cs SubmitAnalysisAsync, 202 with Location).
    f.raw(f'<circle cx="{cx}" cy="36" r="6" fill="{f.c("ink")}"/>', layer="nodes")
    pend = f.node(mx, 88, mw, [("name", "`pending`"), ("body", "waiting for a worker,"), ("body", L_PENDING)])
    f.wire([(cx, 42), (cx, pend[1])])
    f.label(cx + 10, 65, "`POST /api/analyses`, `202`", anchor="start")

    # Claimed by DrainAsync through TryClaimNextRunAsync.
    run = f.node(mx, pend[1] + pend[3] + 72, mw, [("name", "`running`"), ("body", L_RUNNING), ("body", L_TIMEOUT)])
    f.wire([(cx, pend[1] + pend[3]), (cx, run[1])])
    gap1 = (pend[1] + pend[3] + run[1]) / 2
    f.label(cx + 10, gap1 - 9, "`TryClaimNextRunAsync`", anchor="start")
    f.label(cx + 10, gap1 + 11, "oldest first, claimed atomically", anchor="start", style="body")

    ok = f.node(mx, run[1] + run[3] + 72, mw, [("name", "`succeeded`"), ("body", "the report html exists,"),
                                               ("body", L_KEPT)], kind="focal")
    f.wire([(cx, run[1] + run[3]), (cx, ok[1])])
    f.label(cx + 10, (run[1] + run[3] + ok[1]) / 2, "report rendered", anchor="start")

    # SweepExpiredReportsAsync, every minute, through ExpireRunsAsync.
    exp = f.node(mx, ok[1] + ok[3] + 72, mw, [("name", "`expired`"), ("body", "the html was deleted,"),
                                              ("body", "the row and its parameters stay")])
    f.wire([(cx, ok[1] + ok[3]), (cx, exp[1])])
    gap3 = (ok[1] + ok[3] + exp[1]) / 2
    f.label(cx + 10, gap3 - 9, "`ReportRetention`", anchor="start")
    f.label(cx + 10, gap3 + 11, "swept every minute", anchor="start", style="body")

    # Failed: ExecuteRunAsync (invalid_request when the source is gone or changed) and RunAsync.
    rows = [("mono", ", ".join(f"`{c}`" for c in CODES[i:i + 2])) for i in range(0, len(CODES), 2)]
    fail = f.node(rx, run[1], rw, [("name", "`failed`"), ("body", "eleven codes, stderr stays in the log"),
                                   ("gap", 2), *rows])
    rm = run[1] + 28
    f.wire([(mx + mw, rm), (rx, rm)])
    f.label((mx + mw + rx) / 2, rm - 12, "fails")

    # Interrupted: InterruptRunningRunsAsync in StartAsync, pending and running alike.
    intr = f.node(lx, run[1], lw, [("name", "`interrupted`"), ("body", L_INTR)])
    f.wire([(mx, rm), (lx + lw, rm)])
    f.label((mx + lx + lw) / 2, rm - 12, "restart")
    pm = pend[1] + pend[3] / 2
    icx = lx + lw / 2
    f.wire([(mx, pm), (icx, pm), (icx, intr[1])])
    f.label(icx + 10, (pm + intr[1]) / 2 + 4, "restart", anchor="start", bg="paper")

    ny = max(exp[1] + exp[3], fail[1] + fail[3]) + 40
    f.text_lines(lx, ny, NOTE if lang == "en" else NOTE_FR, "note")
    fig_h = ny + 20 + 24
    return f.svg(W, fig_h, *((TITLE, DESC) if lang == "en" else (TITLE_FR, DESC_FR)))
