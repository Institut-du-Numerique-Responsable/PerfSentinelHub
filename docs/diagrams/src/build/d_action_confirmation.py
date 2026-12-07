"""action-confirmation: how a fix marked done reads confirmed, still detected, came back or waiting.

Drawn from the code, checked against PerfSentinelHub/Recaps/ActionConfirmation.cs (ReferenceDay, Judge),
Recaps/ActionVerdict.cs (BasesAsync, JudgementAsync, Judge: the action's members count with it, a clean
day is sealed at a source in the set and holds none of their detections), Storage/HubDatabase.Recaps.cs
(ReadActionEvidenceAsync: detection_counts and finding_observations after the reference day, sealed
detection_days at a source whose unreachable_since_ms is null), Recaps/RecapService.cs (ConfirmAsync,
within the recap's sources), Cards/CardService.cs (ConfirmedAsync, within the card's sources),
Jira/JiraSyncPass.cs (CommentOneAsync, linked, at every source the signatures were seen at),
Configuration/JiraOptions.cs (GraceDays) and wwwroot/text-en.js (recap.confirm.*, the screen's words).
The four verdict strings are literals in ActionConfirmation.Judge, so --check-constants cannot read them.
"""
from lib import Fig

SLUG = "action-confirmation"
TITLE = "When a fix marked done reads as confirmed by observation"
DESC = ("Days count from the UTC day after the action was marked done, or GraceDays later when a Jira ticket "
        "tracks it. A sealed day with no detection confirms the fix. A detection before any such day reads still "
        "detected, one after it came back, and with no day sealed yet the action waits. A clean day is sealed at "
        "a source the poll reaches, with no detection of the action's signatures that day at any source judged. The recap judges "
        "within its filters, a share card within its sources, the Jira comment at every source.")
W = 1040

# Code constants the figure draws, checked against the C# sources by build.py.
GRACE = 2
CS_INPUTS = {"PerfSentinelHub/Configuration/JiraOptions.cs": {"JiraOptions.GraceDays": GRACE}}
L_LINKED = f"`GraceDays`, {GRACE} by default"
NOTE = ("Clean: sealed at a source the poll reaches, with no detection that day, at any source judged, of the "
        "action's signature or of its members', the findings that follow it.",
        "Where it is judged: the recap within its filters, a share card within its sources, the Jira comment at "
        "every source.",
        "A confirmation is an absence of detection on the traffic observed, not a measurement.")

TITLE_FR = "Quand une correction terminée est confirmée par l'observation"
DESC_FR = ("Les jours comptent à partir du jour UTC qui suit le passage de l'action à terminée, ou GraceDays plus "
           "tard quand un ticket Jira la suit. Un jour scellé sans détection confirme la correction. Une détection "
           "avant un tel jour se lit toujours détecté, une détection après se lit revenu, et sans jour scellé "
           "l'action attend. Un jour propre est scellé sur une source que le poll joint, sans détection ce "
           "jour-là des signatures de l'action sur aucune des sources jugées. Le récap juge dans ses filtres, une carte à "
           "partager dans ses sources, le commentaire Jira sur toutes les sources.")
NOTE_FR = ("Propre : scellé sur une source que le poll joint, sans aucune détection ce jour-là, sur les sources "
           "jugées, de l'action ou de ses membres (les findings qui la suivent).",
           "Périmètre du jugement : le récap dans ses filtres, une carte à partager dans ses sources, le "
           "commentaire Jira sur toutes les sources.",
           "Une confirmation est une absence de détection sur le trafic observé, pas une mesure.")
# English label -> French label; `code` spans are never translated.
FR = {
    "The evidence": "Ce qui est observé",
    "done day": "jour de fin",
    "day 1": "jour 1",
    "day 2": "jour 2",
    "day 3": "jour 3",
    "verdict": "verdict",
    "not counted: the fix\nmay ship late that day": "non compté : la correction\npeut partir tard ce jour-là",
    "a clean sealed day": "un jour scellé propre",
    "a detection first": "une détection d'abord",
    "a clean day, then\na detection": "un jour propre, puis\nune détection",
    "no day sealed yet": "pas encore de jour scellé",
    "linked to a Jira ticket": "lié à un ticket Jira",
    L_LINKED: f"`GraceDays`, {GRACE} par défaut",
    "marked done": "terminée",
    "clean": "propre",
    "detected": "détecté",
    "not sealed": "non scellé",
    "not counted": "non compté",
    "Confirmed by observation": "Confirmée par l'observation",
    "Still detected": "Toujours détecté",
    "Came back": "Revenu",
    "Waiting for a sealed day": "En attente d'un jour scellé",
}

ROW_X, ROW_W = 32, 200
DAY_X = (248, 376, 504, 632)
DAY_W = 112
VERDICT_X, VERDICT_W = 776, 232


def draw(theme, prefix, lang="en"):
    f = Fig(theme, prefix, lang, FR)

    # Column heads: the done day (ActionConfirmation.ReferenceDay) and the days after it.
    for x, head in zip(DAY_X, ("done day", "day 1", "day 2", "day 3")):
        f.text(x + DAY_W / 2, 40, head, "tag", anchor="middle")
    f.text(VERDICT_X + 16, 40, "verdict", "tag")
    f.text(ROW_X, 40, "The evidence", "tag")
    f.text_lines(DAY_X[0], 64, f.t("not counted: the fix\nmay ship late that day").split("\n"), "note")
    top = 104

    def cell(x, y, kind):
        """One day of one case, its word always written: the colour only repeats it."""
        word = {"done": "marked done", "clean": "clean", "detected": "detected", "open": "not sealed",
                "grace": "not counted"}[kind]
        if kind == "grace":
            f.raw(f'<rect x="{x}" y="{y}" width="{DAY_W}" height="36" rx="6" fill="{f.c("zone")}" '
                  f'stroke="{f.c("node_stroke")}" stroke-width="1" stroke-dasharray="2,3"/>')
            f.text(x + DAY_W / 2, y + 22, word, "body", anchor="middle")
            return
        node_kind = {"done": "step", "clean": "focal", "detected": "step", "open": "soft"}[kind]
        style = "bodyink" if kind in ("clean", "detected") else "body"
        f.node(x, y, DAY_W, [(style, word)], kind=node_kind, h=36, align="middle", pad=8)
        if kind == "detected":
            # A second, heavier outline: a detection is the one cell that decides against the fix.
            f.raw(f'<rect x="{x + 2}" y="{y + 2}" width="{DAY_W - 4}" height="32" rx="4" fill="none" '
                  f'stroke="{f.c("ink")}" stroke-width="1.2"/>')

    cases = [
        ([("bodyink", "a clean sealed day")], ["done", "clean"], "confirmed", "Confirmed by observation"),
        ([("bodyink", "a detection first")], ["done", "detected"], "contradicted", "Still detected"),
        ([("bodyink", "a clean day, then\na detection")], ["done", "clean", "detected"], "came_back", "Came back"),
        ([("bodyink", "no day sealed yet")], ["done", "open"], "awaiting", "Waiting for a sealed day"),
        ([("bodyink", "linked to a Jira ticket"), ("body", L_LINKED)], ["done", "grace", "grace", "clean"],
         "confirmed", "Confirmed by observation"),
    ]
    y = top
    for i, (head, days, code, words) in enumerate(cases):
        if i == 4:
            # The linked case apart: its count starts GraceDays after the done day.
            f.raw(f'<line x1="{ROW_X}" y1="{y - 12}" x2="{VERDICT_X + VERDICT_W}" y2="{y - 12}" '
                  f'stroke="{f.c("zone_stroke")}" stroke-width="1"/>', layer="under")
            y += 4
        row_h = 52
        hy = y + (row_h - f.content(f.lines(head))) / 2
        for ln, (extra, lh) in zip(f.lines(head), f.pitches(f.lines(head))):
            hy += extra
            f.text(ROW_X, hy + lh - 4, ln[1], ln[0], translated=True)
            f.fits(ln[1], ln[0], DAY_X[0] - ROW_X - 12, "case head")
            hy += lh
        cy = y + (row_h - 36) / 2
        for x, kind in zip(DAY_X, days):
            cell(x, cy, kind)
        f.node(VERDICT_X, y + 2, VERDICT_W, [("mono", f"`{code}`"), ("body", words)],
               kind="focal" if code == "confirmed" else "step", h=row_h - 4, pad=8)
        y += row_h + 12

    ny = y + 24
    f.text_lines(ROW_X, ny, NOTE if lang == "en" else NOTE_FR, "note")
    fig_h = ny + 16 * (len(NOTE) - 1) + 28
    return f.svg(W, fig_h, *((TITLE, DESC) if lang == "en" else (TITLE_FR, DESC_FR)))
