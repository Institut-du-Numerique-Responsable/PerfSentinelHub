"""action-confirmation: how a fix marked done reads confirmed, still detected, came back or waiting.

Drawn from the code, checked against PerfSentinelHub/Recaps/ActionConfirmation.cs (PreDays, ReferenceDay,
Judge: a detection after the reference day contradicts, or came back after a clean sealed day; with none,
the sealed days of the PreDays before the done day against the sealed days after the reference day, by
RateRatio.Compare with the dispersion of RateRatio.Dispersion, over the traces of the finding's service, else
over all traces, else over sealed sources, the first every compared day knows, awaiting when the threshold
moved, confirmed when the interval's upper end is below 1),
Recaps/ActionVerdict.cs (BasesAsync, JudgementAsync, Judge: the action's members count with it, a day sums
the sources in the set that sealed it), Storage/HubDatabase.Recaps.cs (ReadActionEvidenceAsync:
detection_counts and finding_observations after the reference day; from the week before the done day,
sealed detection_days at a source whose unreachable_since_ms is null with their traces_analyzed and
thresholds, the detection_day_services of the signatures' services, and the detections of their sealed
ledgers), Recaps/RecapService.cs (ConfirmAsync, within the recap's sources),
Cards/CardService.cs (ConfirmedAsync, within the card's sources), Jira/JiraSyncPass.cs (CommentOneAsync,
linked, at every source the signatures were seen at), Configuration/JiraOptions.cs (GraceDays) and
wwwroot/text-en.js (recap.confirm.*.pilotage, the Management view's words).
The four verdict strings are literals in ActionConfirmation.Judge, so --check-constants cannot read them,
nor the 95 % level, RateRatio.Compare's default alpha.
"""
from lib import Fig

SLUG = "action-confirmation"
TITLE = "When a fix marked done reads as confirmed by observation"
DESC = ("Days count from the UTC day after the action was marked done, or GraceDays later when a Jira ticket "
        "tracks it. With no detection since, the detections on the sealed days among the 7 before the done day are compared "
        "with the sealed days after it, and the fix is confirmed once the upper end of the 95 % interval of the "
        "rate ratio is below 1: a finding seen 3 times a day needs two clean days, a rare one may take weeks or months. "
        "A detection before any clean sealed day reads still detected, one after it came back. A clean day is "
        "sealed at a source the poll reaches, with no detection of the action's signatures that day at any source "
        "judged. The recap judges within its filters, a share card within its sources, the Jira comment at every "
        "source.")
W = 1156

# Code constants the figure draws, checked against the C# sources by build.py.
GRACE = 2
PRE_DAYS = 7
CS_INPUTS = {
    "PerfSentinelHub/Configuration/JiraOptions.cs": {"JiraOptions.GraceDays": GRACE},
    "PerfSentinelHub/Recaps/ActionConfirmation.cs": {"ActionConfirmation.PreDays": PRE_DAYS},
}
L_LINKED = f"`GraceDays`, {GRACE} by default"
L_BEFORE = f"{PRE_DAYS} days before"
NOTE = (f"Compared: the detections on the sealed days among the {PRE_DAYS} before the done day, against the sealed "
        "days after it,",
        "per trace of the finding's service, else per trace analyzed, else per sealed source. Confirmed once the "
        "upper end",
        "of the 95 % interval of the rate ratio is below 1, so a rare finding can stay awaiting for weeks or months.",
        "Clean: sealed at a source the poll reaches, with no detection that day, at any source judged, of the "
        "action's signature or of its members'.",
        "Where it is judged: the recap within its filters, a share card within its sources, the Jira comment at "
        "every source.",
        "A confirmation is a clear drop in the detections on the traffic observed, not a measurement.")

TITLE_FR = "Quand une correction terminée est confirmée par l'observation"
DESC_FR = ("Les jours comptent à partir du jour UTC qui suit le passage de l'action à terminée, ou GraceDays plus "
           "tard quand un ticket Jira la suit. Sans détection depuis, les détections des jours scellés parmi les 7 qui "
           "précèdent le jour de fin sont comparées aux jours scellés d'après, et la correction est confirmée dès "
           "que la limite haute de l'intervalle à 95 % du rapport de taux est inférieure à 1 : un finding vu 3 fois "
           "par jour demande deux jours propres, un finding rare peut demander des semaines ou des mois. Une détection avant "
           "tout jour scellé propre se lit toujours détecté, une détection après se lit revenu. Un jour propre est "
           "scellé sur une source que le poll joint, sans détection ce jour-là des signatures de l'action sur "
           "aucune des sources jugées. Le récap juge dans ses filtres, une carte à partager dans ses sources, le "
           "commentaire Jira sur toutes les sources.")
NOTE_FR = (f"Comparaison : les détections des jours scellés parmi les {PRE_DAYS} qui précèdent le jour de fin, face "
           "aux jours scellés d'après,",
           "par trace du service du finding, sinon par trace analysée, sinon par source scellée. Confirmée "
           "dès que la limite haute",
           "de l'intervalle à 95 % du rapport de taux est inférieure à 1 : un finding rare peut rester en attente "
           "des semaines ou des mois.",
           "Propre : scellé sur une source que le poll joint, sans aucune détection ce jour-là, sur les sources "
           "jugées, de l'action ou de ses membres.",
           "Périmètre du jugement : le récap dans ses filtres, une carte à partager dans ses sources, le "
           "commentaire Jira sur toutes les sources.",
           "Une confirmation est une baisse nette des détections sur le trafic observé, pas une mesure.")
# Labels the drawing and the French table share.
L_CONFIRMED = "Confirmed by observation:\ndetections dropped clearly"
L_AWAITING = "Not detected since,\ntoo early to confirm"
# English label -> French label; `code` spans are never translated.
FR = {
    "The evidence": "Ce qui est observé",
    L_BEFORE: f"{PRE_DAYS} jours avant",
    "done day": "jour de fin",
    "day 1": "jour 1",
    "day 2": "jour 2",
    "day 3": "jour 3",
    "day 4": "jour 4",
    "verdict": "verdict",
    "not counted: the fix\nmay ship late that day": "non compté : la correction\npeut partir tard ce jour-là",
    "a clear drop": "une baisse nette",
    "one clean day only": "un seul jour propre",
    "a rare finding": "un finding rare",
    "a detection first": "une détection d'abord",
    "a clean day, then\na detection": "un jour propre, puis\nune détection",
    "linked to a Jira ticket": "lié à un ticket Jira",
    L_LINKED: f"`GraceDays`, {GRACE} par défaut",
    "3 a day": "3 par jour",
    "1 in 7 days": "1 en 7 jours",
    "marked done": "terminée",
    "clean": "propre",
    "detected": "détecté",
    "not sealed": "non scellé",
    "not counted": "non compté",
    L_CONFIRMED: "Confirmée par l'observation :\nles détections ont nettement baissé",
    "Still detected": "Toujours détecté",
    "Came back": "Revenu",
    L_AWAITING: "Plus détecté depuis,\ntrop tôt pour confirmer",
}

ROW_X, ROW_W = 32, 200
DAY_W = 92
DAY_PAD = 6
DAY_X = tuple(248 + 100 * i for i in range(6))
VERDICT_X, VERDICT_W = 860, 264
ROW_H = 64


def cell(f, x, y, kind):
    """One day of one case, its word always written: the colour only repeats it. A (kind, word) pair
    is the week before the done day, with how often the finding was detected over it."""
    if isinstance(kind, tuple):
        f.node(x, y, DAY_W, [("bodyink", kind[1])], kind="step", h=36, align="middle", pad=DAY_PAD)
        return
    word = {"done": "marked done", "clean": "clean", "detected": "detected", "open": "not sealed",
            "grace": "not counted"}[kind]
    if kind == "grace":
        f.raw(f'<rect x="{x}" y="{y}" width="{DAY_W}" height="36" rx="6" fill="{f.c("zone")}" '
              f'stroke="{f.c("node_stroke")}" stroke-width="1" stroke-dasharray="2,3"/>')
        f.text(x + DAY_W / 2, y + 22, word, "body", anchor="middle")
        f.fits(f.t(word), "body", DAY_W - 8, "grace cell")
        return
    node_kind = {"done": "step", "clean": "focal", "detected": "step", "open": "soft"}[kind]
    style = "bodyink" if kind in ("clean", "detected") else "body"
    f.node(x, y, DAY_W, [(style, word)], kind=node_kind, h=36, align="middle", pad=DAY_PAD)
    if kind == "detected":
        # A second, heavier outline: a detection is the one cell that decides against the fix.
        f.raw(f'<rect x="{x + 2}" y="{y + 2}" width="{DAY_W - 4}" height="32" rx="4" fill="none" '
              f'stroke="{f.c("ink")}" stroke-width="1.2"/>')


def draw(theme, prefix, lang="en"):
    f = Fig(theme, prefix, lang, FR)

    # Column heads: the week before (ActionConfirmation.PreDays), the done day (ReferenceDay) and the days after.
    for x, head in zip(DAY_X, (L_BEFORE, "done day", "day 1", "day 2", "day 3", "day 4")):
        f.text(x + DAY_W / 2, 40, head, "tag", anchor="middle")
    f.text(VERDICT_X + 16, 40, "verdict", "tag")
    f.text(ROW_X, 40, "The evidence", "tag")
    f.text_lines(DAY_X[1], 64, f.t("not counted: the fix\nmay ship late that day").split("\n"), "note")
    top = 104

    often, rare = ("before", "3 a day"), ("before", "1 in 7 days")
    cases = [
        ([("bodyink", "a clear drop")], [often, "done", "clean", "clean"], "confirmed", L_CONFIRMED),
        ([("bodyink", "one clean day only")], [often, "done", "clean", "open"], "awaiting", L_AWAITING),
        ([("bodyink", "a rare finding")], [rare, "done", "clean", "clean", "clean", "clean"], "awaiting",
         L_AWAITING),
        ([("bodyink", "a detection first")], [often, "done", "detected"], "contradicted", "Still detected"),
        ([("bodyink", "a clean day, then\na detection")], [often, "done", "clean", "detected"], "came_back",
         "Came back"),
        ([("bodyink", "linked to a Jira ticket"), ("body", L_LINKED)], [often, "done", "grace", "grace", "clean",
                                                                       "clean"], "confirmed", L_CONFIRMED),
    ]
    y = top
    for i, (head, days, code, words) in enumerate(cases):
        if i == len(cases) - 1:
            # The linked case apart: its count starts GraceDays after the done day.
            f.raw(f'<line x1="{ROW_X}" y1="{y - 12}" x2="{VERDICT_X + VERDICT_W}" y2="{y - 12}" '
                  f'stroke="{f.c("zone_stroke")}" stroke-width="1"/>', layer="under")
            y += 4
        hy = y + (ROW_H - f.content(f.lines(head))) / 2
        for ln, (extra, lh) in zip(f.lines(head), f.pitches(f.lines(head))):
            hy += extra
            f.text(ROW_X, hy + lh - 4, ln[1], ln[0], translated=True)
            f.fits(ln[1], ln[0], DAY_X[0] - ROW_X - 12, "case head")
            hy += lh
        cy = y + (ROW_H - 36) / 2
        for x, kind in zip(DAY_X, days):
            cell(f, x, cy, kind)
        f.node(VERDICT_X, y + 2, VERDICT_W, [("mono", f"`{code}`"), ("body", words)],
               kind="focal" if code == "confirmed" else "step", h=ROW_H - 4, pad=8)
        y += ROW_H + 12

    ny = y + 24
    f.text_lines(ROW_X, ny, NOTE if lang == "en" else NOTE_FR, "note")
    fig_h = ny + 16 * (len(NOTE) - 1) + 28
    return f.svg(W, fig_h, *((TITLE, DESC) if lang == "en" else (TITLE_FR, DESC_FR)))
