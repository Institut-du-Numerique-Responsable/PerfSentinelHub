"""recap-flow: from the detection ledger to the recap, and from the recap to where it goes.

Drawn from the code, checked against PerfSentinelHub/Recaps/RecapService.cs (ComputeAsync, the ten
stages of RecapStages.cs), Storage/HubDatabase.Recaps.cs (ReadRecapCoverageAsync, ReadCarbonDaysAsync),
Recaps/RecapCo2.cs (Estimate, Bounds, BasisOf, Magnitude), Recaps/RecapRanking.cs, Recaps/RecapTrends.cs and
Recaps/RateRatio.cs (the trend of a finding), Recaps/RecapMoves.cs,
Recaps/RecapJobs.cs (OpenLifetime, ClosedLifetime), Recaps/RecapLoop.cs, Recaps/RecapGenerator.cs
(DeliveriesOf: nothing moved, nothing sent), Recaps/RecapSchedule.cs, Recaps/RecapDeliveryWorker.cs,
Recaps/RecapMail.cs and Recaps/RecapWebhook.cs (the management view only), Api/ApiEndpoints.Jira.cs
(`POST /api/actions/jira`) and Configuration/HubOptions.cs (RecapsOptions).
"""
from lib import Fig

SLUG = "recap-flow"
TITLE = "From the detection ledger to the recap, and where the recap goes"
DESC = ("The recap reads what the daemons sent: the detection counts and extra I/O per signature and day, each day's "
        "seal, notes and grams per avoidable I/O at the central, low and high tiers, the findings, and the team's "
        "actions, names, acks and incidents. It compares the period with the previous one of the same length, ranks "
        "the findings by avoidable I/O and never by carbon, and gives the CO2 as an attributed share with a range from "
        "the low to the high bound when every priced day carries both. The screen computes it as a job; a "
        "subscription or a person freezes it into a report; a report that moved is sent by webhook and e-mail in the "
        "management view, with a link to the engineering view; an action of a row can open a Jira ticket.")
W = 1040

# Code constants the figure draws, checked against the C# sources by build.py.
OPEN_MIN = 10
CLOSED_H = 24
TICK_S = 15
MAX_DELAY_H = 6
RECAP_D = 365
CS_INPUTS = {
    "PerfSentinelHub/Configuration/HubOptions.cs": {
        "RecapsOptions.MaxDelay": MAX_DELAY_H * 3600,
        "RecapsOptions.Retention": RECAP_D * 86400,
    },
    "PerfSentinelHub/Recaps/RecapJobs.cs": {
        "RecapJobs.OpenLifetime": OPEN_MIN * 60,
        "RecapJobs.ClosedLifetime": CLOSED_H * 3600,
    },
    "PerfSentinelHub/Recaps/RecapLoop.cs": {"RecapLoop.Tick": TICK_S},
}
L_MOVES = "up or down only when the 95 %\ninterval of the change in detections\nper trace excludes no change;"
L_COMPARED = "compared with the same days of\nthe previous period, as rates\nper trace;"
L_DAYS = "grams per avoidable I/O at\nthe central, low and high\ntiers; the energy models;\ntraces analysed, per service"
L_SCREEN = f"`POST /api/recap/jobs`;\nreused {OPEN_MIN} min while a day\nis open, {CLOSED_H} h once the\nperiod is closed"
L_REPORT = (f"a subscription, every {TICK_S} s,\nonce the last day is sealed\nor `MaxDelay` ({MAX_DELAY_H} h) has\n"
            f"passed; or on demand; kept\n{RECAP_D} days")

TITLE_FR = "Du registre de détections au récap, et ce que devient le récap"
DESC_FR = ("Le récap lit ce que les daemons ont envoyé : les détections et les I/O en trop par signature et par jour, "
           "le scellement de chaque jour, ses notes et ses grammes par I/O évitable aux niveaux central, bas et haut, "
           "les findings, et les actions, noms, acks et incidents de l'équipe. Il compare la période à la précédente "
           "de même longueur, classe les findings par I/O évitables et jamais par carbone, et donne le CO2 comme une "
           "part attribuée, avec une plage de la borne basse à la borne haute quand chaque jour chiffré porte les "
           "deux. L'écran le calcule comme une tâche ; un abonnement ou une personne le fige en rapport ; un rapport "
           "où quelque chose a bougé part par webhook et par e-mail, en vue pilotage avec un lien vers la vue technique ; l'action d'une ligne peut "
           "ouvrir un ticket Jira.")
# A label the drawing and the French table share.
L_WEBHOOKS = "Webhooks, e-mail"
# English label -> French label; `code` spans are never translated.
FR = {
    "What the recap reads": "Ce que lit le récap",
    "the ledger and the findings each daemon pushes or the poll reads, and what the team recorded; never a trace":
        "le registre et les findings que chaque daemon pousse ou que le poll lit, et ce que l'équipe a saisi ; "
        "jamais une trace",
    "per signature, source, day:": "par signature, source\net jour :",
    "detections and extra I/O": "détections et I/O en trop",
    "per source and day: `sealed`,\nrestarts, sampling, shed;":
        "par source et par jour :\n`sealed`, redémarrages,\néchantillonnage, délestage ;",
    L_DAYS: "grammes par I/O évitable :\ncentral, bas et haut ; les\nmodèles d'énergie ;\ntraces analysées, par service",
    "type, service, endpoint,\nseverity; the scope and the\nfilters of `GET /api/findings`":
        "type, service, endpoint,\nsévérité ; la portée et les\nfiltres de `GET /api/findings`",
    "The team's records": "Ce que l'équipe a saisi",
    "actions and their status,\nnames given to endpoints,\nacks; incidents":
        "actions et leur statut, noms\ndonnés aux endpoints, acks ;\nincidents",
    "The recap": "Le récap",
    "the period in UTC days: a day, a week or a month, and the one before it":
        "la période en jours UTC : un jour, une semaine ou un mois, et celle qui la précède",
    "What moved": "Ce qui a bougé",
    L_COMPARED: "comparé aux mêmes jours de la\npériode précédente, en taux\npar trace ;",
    L_MOVES: "en hausse ou en baisse seulement\nquand l'intervalle à 95 % de la variation\ndes détections par trace exclut\nl'absence de changement ;",
    "a past day not `sealed` marks\nthe period incomplete":
        "un jour passé non `sealed` rend\nla période incomplète",
    "What to fix first": "À corriger en premier",
    "avoidable I/O first, by volume,\nthen severity; carbon never\nenters the ranking;":
        "les I/O évitables d'abord, par\nvolume, puis la sévérité ; le\ncarbone n'entre jamais dans\nle classement ;",
    "a done action is judged on\nthe sealed days after it":
        "une action terminée est jugée\nsur les jours scellés qui suivent",
    "CO2, an attributed share": "CO2, une part attribuée",
    "each day's extra I/O priced at\nthat day's grams per avoidable\nI/O, one significant figure;":
        "les I/O en trop de chaque jour,\nchiffrées aux grammes par I/O\névitable de ce jour, à un chiffre\nsignificatif ;",
    "a range from the low to the high\nbound when every priced day\ncarries both, else no range;":
        "une plage de la borne basse à la\nborne haute quand chaque jour\nchiffré porte les deux, sinon\naucune plage ;",
    "the basis beside it: the I/O\nproxy, or mixed energy models":
        "la base à côté : le proxy d'I/O,\nou des modèles d'énergie mêlés",
    "Where the recap goes": "Ce que devient le récap",
    "dashed: only once configured": "en pointillé : seulement une fois configuré",
    "The recap screen": "L'écran du récap",
    L_SCREEN: f"`POST /api/recap/jobs` ;\nréutilisé {OPEN_MIN} min tant qu'un\njour est ouvert, {CLOSED_H} h une\nfois la période close",
    "two views: Engineering and\nManagement": "deux vues : Technique et\nPilotage",
    "A frozen report": "Un rapport figé",
    L_REPORT: (f"un abonnement, toutes les\n{TICK_S} s, une fois le dernier\njour scellé ou `MaxDelay`\n"
               f"({MAX_DELAY_H} h) passé ; ou à la\ndemande ; gardé {RECAP_D} jours"),
    L_WEBHOOKS: L_WEBHOOKS,
    "`Hub:Recaps:Subscriptions`:": "`Hub:Recaps:Subscriptions` :",
    "the Management view, with\na link to Engineering;\nnothing moved, nothing sent":
        "la vue Pilotage, avec un\nlien vers la vue Technique ;\nrien n'a bougé, rien n'est\nenvoyé",
    "Jira": "Jira",
    "`Hub:Jira`: a ticket for the\naction of a row, from\n`POST /api/actions/jira`":
        "`Hub:Jira` : un ticket pour\nl'action d'une ligne, par\n`POST /api/actions/jira`",
    "reads": "lit",
    "shown": "affiché",
    "frozen": "figé",
    "ticket": "ticket",
}


def draw(theme, prefix, lang="en"):
    f = Fig(theme, prefix, lang, FR)
    xs = (52, 292, 532, 772)

    # The ledger and the findings (HubDatabase.Recaps.cs, the findings reads of RecapService).
    inputs = [
        [("name", "`detection_counts`"), ("body", "per signature, source, day:"),
         ("bodyink", "detections and extra I/O")],
        [("name", "`detection_days`"), ("body", "per source and day: `sealed`,\nrestarts, sampling, shed;"),
         ("bodyink", L_DAYS)],
        [("name", "`findings`"), ("body", "type, service, endpoint,\nseverity; the scope and the\nfilters of `GET /api/findings`")],
        [("name", "The team's records"), ("body", "actions and their status,\nnames given to endpoints,\nacks; incidents")],
    ]
    ih = max(f.height(lines) for lines in inputs)
    for x, lines in zip(xs, inputs):
        f.node(x, 88, 216, lines, h=ih, valign="top")
    z1b = 88 + ih + 24
    f.zone(32, 24, 976, z1b - 24, "What the recap reads",
           "the ledger and the findings each daemon pushes or the poll reads, and what the team recorded; never a trace")

    # The computation (RecapService.ComputeAsync: TrendsAsync, PrioritiesOf, MovementsOf, CarbonAsync).
    z2 = z1b + 48
    my = z2 + 64
    mx = (52, 372, 692)
    middle = [
        ([("name", "What moved"), ("body", L_COMPARED),
          ("bodyink", L_MOVES), ("body", "a past day not `sealed` marks\nthe period incomplete")], "step"),
        ([("name", "What to fix first"),
          ("bodyink", "avoidable I/O first, by volume,\nthen severity; carbon never\nenters the ranking;"),
          ("body", "a done action is judged on\nthe sealed days after it")], "step"),
        ([("name", "CO2, an attributed share"), ("body", "each day's extra I/O priced at\nthat day's grams per avoidable\nI/O, one significant figure;"),
          ("bodyink", "a range from the low to the high\nbound when every priced day\ncarries both, else no range;"),
          ("body", "the basis beside it: the I/O\nproxy, or mixed energy models")], "focal"),
    ]
    mh = max(f.height(lines) for lines, _ in middle)
    for x, (lines, kind) in zip(mx, middle):
        f.node(x, my, 296, lines, kind=kind, h=mh, valign="top")
    z2b = my + mh + 24
    f.zone(32, z2, 976, z2b - z2, "The recap",
           "the period in UTC days: a day, a week or a month, and the one before it")
    f.wire([(520, z1b), (520, z2)])
    f.label(530, (z1b + z2) / 2, "reads", anchor="start")

    # Where it goes (RecapJobs, RecapGenerator, RecapDeliveryWorker, the Jira action route).
    z3 = z2b + 48
    oy = z3 + 64
    outs = [
        ([("name", "The recap screen"), ("body", L_SCREEN), ("bodyink", "two views: Engineering and\nManagement")], "step"),
        ([("name", "A frozen report"), ("body", L_REPORT)], "step"),
        ([("name", L_WEBHOOKS), ("body", "`Hub:Recaps:Subscriptions`:"),
          ("bodyink", "the Management view, with\na link to Engineering;\nnothing moved, nothing sent")], "soft"),
        ([("name", "Jira"), ("body", "`Hub:Jira`: a ticket for the\naction of a row, from\n`POST /api/actions/jira`")],
         "soft"),
    ]
    oh = max(f.height(lines) for lines, _ in outs)
    for x, (lines, kind) in zip(xs, outs):
        f.node(x, oy, 216, lines, kind=kind, h=oh, valign="top")
    z3b = oy + oh + 24
    f.zone(32, z3, 976, z3b - z3, "Where the recap goes", "dashed: only once configured")
    f.wire([(160, z2b), (160, z3)])
    f.label(170, (z2b + z3) / 2, "shown", anchor="start")
    f.wire([(400, z2b), (400, z3)])
    f.label(410, (z2b + z3) / 2, "frozen", anchor="start")
    # An action of a row opens its ticket (ApiEndpoints.Jira.cs WriteJiraActionAsync).
    f.wire([(880, z2b), (880, z3)], dashed=True)
    f.label(890, (z2b + z3) / 2, "ticket", anchor="start")
    # The report hands its deliveries to the webhooks and the relay.
    ry = oy + oh / 2
    f.wire([(xs[1] + 216, ry), (xs[2], ry)])

    fig_h = z3b + 24
    return f.svg(W, fig_h, *((TITLE, DESC) if lang == "en" else (TITLE_FR, DESC_FR)))
