"""retention-clocks: what removes a row, on which clock, by which mechanism.

Redraw of the former docs/diagrams/mmd/retention-clocks.mmd, checked against
PerfSentinelHub/Maintenance/RetentionWorker.cs, Storage/HubDatabase.cs (PurgeAsync,
PurgeChunkAsync, StatusCase), Storage/HubDatabase.RecapReports.cs,
Analysis/AnalysisWorker.cs (SweepExpiredReportsAsync) and Configuration/HubOptions.cs.
Since the Mermaid source the daily worker gained the detection clock (counts, days,
the per-service traces of detection_day_services, split days and ledgers), the run
clock and the recap clock.
"""
from lib import Fig, fr_int

SLUG = "retention-clocks"
TITLE = "Three retention mechanisms, none derivable from the others"
DESC = ("A daily worker deletes rows on four clocks, in chunks on the first three: findings and what hangs on them after 180 days, the "
        "detection ledger after 1,100 days and never sooner than the findings, finished runs after 30 days and recap "
        "reports after 365. The status window is no worker but a CASE evaluated at read time over 7 days. Rendered "
        "reports are deleted by a sweep that runs every minute, 24 hours after the run. A poll that omits a finding "
        "does not resolve it.")
W = 1040

# Code constants the figure draws, checked against the C# sources by build.py.
DAY = 86400
RETENTION_D = 180
DETECTION_D = 1100
RUN_D = 30
RECAP_D = 365
GRACE_D = 7
REPORT_H = 24
SWEEP_S = 60
CHUNK = 5000
CS_INPUTS = {
    "PerfSentinelHub/Configuration/HubOptions.cs": {
        "HubOptions.Retention": RETENTION_D * DAY,
        "HubOptions.DetectionRetention": DETECTION_D * DAY,
        "HubOptions.ResolutionGrace": GRACE_D * DAY,
        "AnalysisOptions.RunRetention": RUN_D * DAY,
        "AnalysisOptions.ReportRetention": REPORT_H * 3600,
        "RecapsOptions.Retention": RECAP_D * DAY,
    },
    "PerfSentinelHub/Storage/HubDatabase.cs": {"HubDatabase.PurgeChunkSize": CHUNK},
    "PerfSentinelHub/Analysis/AnalysisWorker.cs": {"AnalysisWorker.ExpirySweepInterval": SWEEP_S},
}
L_DAILY_SUB = (f"`RetentionWorker`, once a day; `PurgeAsync` deletes in chunks of {CHUNK:,} rows, so its long purges "
               "never hold the write lock throughout")
L_SWEEP = f"`AnalysisWorker` sweep, every {SWEEP_S} s"
NOTE = ("A poll that omits a finding does not resolve it: the daemon's ring may have evicted it, and missing is not "
        "resolved.",
        "Only retention removes a row.")

TITLE_FR = "Trois mécanismes de rétention, aucun ne se déduit des autres"
DESC_FR = ("Un worker quotidien supprime les lignes selon quatre horloges, par lots pour les trois premières : les findings et ce qui s'y rattache "
           "après 180 jours, le registre de détections après 1 100 jours et jamais avant les findings, les runs "
           "terminés après 30 jours et les récaps après 365. La fenêtre de statut n'est pas un worker mais un CASE "
           "évalué à la lecture sur 7 jours. Les rapports rendus sont supprimés par un balayage qui passe chaque "
           "minute, 24 heures après le run. Un poll qui omet un finding ne le résout pas.")
NOTE_FR = ("Un poll qui omet un finding ne le résout pas : le tampon circulaire du daemon a pu l'évincer, et absent "
           "ne veut pas dire résolu.",
           "Seule la rétention supprime une ligne.")
# English label -> French label; `code` spans are never translated.
FR = {
    "Daily worker": "Worker quotidien",
    L_DAILY_SUB: (f"`RetentionWorker`, une fois par jour ; `PurgeAsync` supprime par lots de {fr_int(CHUNK)} lignes, "
                  "et ses longues purges ne gardent jamais le verrou d'écriture d'un bout à l'autre"),
    f"{RETENTION_D} days": f"{RETENTION_D} jours",
    f"{DETECTION_D:,} days": f"{fr_int(DETECTION_D)} jours",
    f"{RUN_D} days": f"{RUN_D} jours",
    f"{RECAP_D} days": f"{RECAP_D} jours",
    "findings and their copies,\nobservation days, groupings,\nattributes, incidents,\ncorrelation episodes,\n"
    "heartbeats, `source_state`,\nthe ack mirror":
        "findings et leurs copies,\njours d'observation,\ngroupings, attributs,\nincidents, épisodes de\n"
        "corrélation, heartbeats,\n`source_state`, le miroir\ndes acks",
    "`detection_counts`,\n`detection_days`,\n`detection_day_services`,\nsplit days, by whole UTC day;\n"
    "the ledger rows on their\nlast read":
        "`detection_counts`,\n`detection_days`,\n`detection_day_services`,\njours scindés, par jour UTC\nentier ; "
        "les registres à\nleur dernière lecture",
    "never shorter than\n`Hub:Retention`": "jamais plus court que\n`Hub:Retention`",
    "finished run rows, with\ntheir parameters": "lignes des runs terminés,\navec leurs paramètres",
    "recap reports and their\ndeliveries, on the time\nthey were generated; one\nstatement, no chunks":
        "récaps et leurs envois,\nà leur date de génération ;\nune seule requête, sans lots",
    "At read time": "À la lecture",
    "`Hub:ResolutionGrace`, 7 days, a `CASE` in each read":
        "`Hub:ResolutionGrace`, 7 jours, un `CASE` à chaque lecture",
    "seen inside the window": "vu dans la fenêtre",
    "older, and its endpoint still heartbeats\nfrom a reachable source that saw it":
        "plus ancien, et son endpoint émet encore\ndes heartbeats depuis une source\njoignable qui l'a vu",
    "older, and nothing proves a fix": "plus ancien, et rien ne prouve un correctif",
    "Report sweep": "Balayage des rapports",
    f"`Hub:Analysis:ReportRetention`, {REPORT_H} hours": f"`Hub:Analysis:ReportRetention`, {REPORT_H} heures",
    L_SWEEP: f"Balayage de l'`AnalysisWorker`,\ntoutes les {SWEEP_S} s",
    "finer than the lifetime, so a countdown\nnever outlives the file it counts down to":
        "plus fin que la durée de vie : un compte\nà rebours ne survit jamais au fichier\nqu'il décompte",
    "The html is deleted": "Le html est supprimé",
    "the run row stays, marked `expired`": "la ligne du run reste, marquée `expired`",
}


def draw(theme, prefix, lang="en"):
    f = Fig(theme, prefix, lang, FR)
    xs = (52, 292, 532, 772)

    # Daily worker (RetentionWorker.ExecuteAsync, HubDatabase.PurgeChunkAsync, PurgeRecapReportsAsync).
    clocks = [
        [("name", "`Hub:Retention`"), ("value", f"{RETENTION_D} days"), ("gap", 2),
         ("body", "findings and their copies,\nobservation days, groupings,\nattributes, incidents,\n"
                  "correlation episodes,\nheartbeats, `source_state`,\nthe ack mirror")],
        [("name", "`Hub:DetectionRetention`"), ("value", f"{DETECTION_D:,} days"), ("gap", 2),
         ("body", "`detection_counts`,\n`detection_days`,\n`detection_day_services`,\nsplit days, by whole UTC day;\n"
                  "the ledger rows on their\nlast read"),
         ("gap", 4), ("bodyink", "never shorter than\n`Hub:Retention`")],
        [("name", "`Hub:Analysis:RunRetention`"), ("value", f"{RUN_D} days"), ("gap", 2),
         ("body", "finished run rows, with\ntheir parameters")],
        [("name", "`Hub:Recaps:Retention`"), ("value", f"{RECAP_D} days"), ("gap", 2),
         ("body", "recap reports and their\ndeliveries, on the time\nthey were generated; one\nstatement, no chunks")],
    ]
    ch = max(f.height(lines) for lines in clocks)
    for x, lines in zip(xs, clocks):
        f.node(x, 88, 216, lines, h=ch, kind="focal" if x == xs[1] else "step", valign="top")
    z1b = 88 + ch + 24
    f.zone(32, 24, 976, z1b - 24, "Daily worker", L_DAILY_SUB)

    # At read time (HubDatabase.StatusCase).
    z2 = z1b + 32
    gy = z2 + 64
    outs = [
        [("name", "`active`"), ("body", "seen inside the window")],
        [("name", "`likely_resolved`"), ("body", "older, and its endpoint still heartbeats\nfrom a reachable source that saw it")],
        [("name", "`not_observed`"), ("body", "older, and nothing proves a fix")],
    ]
    y = gy
    for lines in outs:
        n = f.node(52, y, 440, lines)
        y = n[1] + n[3] + 16
    z2b = y - 16 + 24

    # Report sweep (AnalysisWorker.SweepExpiredReportsAsync, ExpireRunsAsync, AnalysisRunner.DeleteReport).
    sx, sw = 548, 440
    sweep = f.node(sx, gy, sw, [("name", L_SWEEP),
                                ("body", "finer than the lifetime, so a countdown\nnever outlives the file it counts down to")])
    gone = f.node(sx, sweep[1] + sweep[3] + 32, sw, [("name", "The html is deleted"),
                                                     ("body", "the run row stays, marked `expired`")])
    f.wire([(sx + sw / 2, sweep[1] + sweep[3]), (sx + sw / 2, gone[1])])
    z2b = max(z2b, gone[1] + gone[3] + 24)
    f.zone(32, z2, 480, z2b - z2, "At read time", "`Hub:ResolutionGrace`, 7 days, a `CASE` in each read")
    f.zone(528, z2, 480, z2b - z2, "Report sweep", f"`Hub:Analysis:ReportRetention`, {REPORT_H} hours")

    ny = z2b + 36
    f.text_lines(32, ny, NOTE if lang == "en" else NOTE_FR, "note")
    fig_h = ny + 16 + 24
    return f.svg(W, fig_h, *((TITLE, DESC) if lang == "en" else (TITLE_FR, DESC_FR)))
