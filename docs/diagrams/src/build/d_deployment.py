"""deployment-shapes: the three ways to place the Hub, and which flows cross the cluster's edge.

Drawn from the code, checked against PerfSentinelHub/Api/ApiEndpoints.cs (the import routes and their
X-API-Key), Collection/DaemonClient.cs (the poll's reads: api/status, api/findings, api/incidents,
api/acks, api/detections; api/export/report for a run), Collection/SourcePoller.cs and
Storage/HubDatabase.cs (only the poll sets and clears source_state.unreachable_since_ms),
Api/AckRelay.cs (the relay writes to the daemon), Api/ApiEndpoints.Daemon.cs (a daemon row unfolded reads
the daemon), Analysis/AnalysisRunner.cs (the engine reads a trace backend during a run only),
Storage/HubDatabase.Recaps.cs (ReadActionEvidenceAsync: a sealed day counts only at a source whose
unreachable_since_ms is null) and Storage/HubDatabase.cs (StatusCase: likely_resolved needs a reachable
source's heartbeat). The shapes themselves are docs/DEPLOYMENT.md's.
"""
from lib import Fig

SLUG = "deployment-shapes"
TITLE = "Three places for the Hub, and what crosses the cluster's edge"
DESC = ("A Hub in each cluster reaches its daemons and trace backends inside it and opens no firewall rule, at the "
        "cost of one address per environment. A central Hub open both ways needs the daemons' push in and the "
        "Hub's poll out of each cluster, and a third flow to analyse a trace backend from the Hub. A central Hub "
        "that only receives the push opens one flow; its poll fails and marks the source unreachable, so it loses "
        "likely_resolved, a fix confirmed by observation, unfolding a daemon row, runs on a daemon source, the ack relay and "
        "the findings that went quiet.")
W = 1040

# Code constants the figure draws, checked against the C# sources by build.py.
POLL_H = 1
CS_INPUTS = {"PerfSentinelHub/Configuration/HubOptions.cs": {"HubOptions.PollInterval": POLL_H * 3600}}
NOTE = ("Push: findings, incidents, correlations and the detection ledger, to `POST /api/import/*` with the "
        "source's `X-API-Key`.",
        f"Poll: every `Hub:PollInterval` ({POLL_H} h), status, `api/config`, findings, incidents, acks and ledger; a daemon run "
        "reads `api/export/report`, and an ack goes through the relay.",
        "A trace backend is read by the engine during a run, never otherwise; one the Hub cannot reach stays "
        "analysable from a terminal.")
NOTE_FR = ("Push : findings, incidents, corrélations et registre de détections, vers `POST /api/import/*` avec la "
           "`X-API-Key` de la source.",
           f"Poll : à chaque `Hub:PollInterval` ({POLL_H} h), statut, `api/config`, findings, incidents, acks et registre ; un "
           "run sur daemon lit `api/export/report`, et un acquittement passe par le relais.",
           "Le moteur ne lit un backend de traces que pendant un run ; un backend que le Hub ne joint pas reste "
           "analysable depuis un terminal.")

TITLE_FR = "Trois places pour le Hub, et ce qui franchit la frontière du cluster"
DESC_FR = ("Un Hub dans chaque cluster y joint ses daemons et ses backends de traces et n'ouvre aucune règle de "
           "pare-feu, au prix d'une adresse par environnement. Un Hub central ouvert dans les deux sens demande le "
           "push des daemons en entrée et le poll du Hub en sortie de chaque cluster, et un troisième flux pour "
           "analyser un backend de traces depuis le Hub. Un Hub central qui ne reçoit que le push ouvre un seul "
           "flux ; son poll échoue et marque la source injoignable, d'où la perte de likely_resolved, de la "
           "correction confirmée par l'observation, du dépliage d'une rangée daemon, des runs sur une source "
           "daemon, du relais d'acquittement et des findings devenus silencieux.")
# A label the drawing and the French table share.
L_WORKS = "everything works;"
# English label -> French label; `code` spans are never translated.
FR = {
    "One Hub per cluster": "Un Hub par cluster",
    "Central Hub, both ways": "Hub central, deux sens",
    "Central Hub, push only": "Hub central, push seul",
    "opens nothing": "n'ouvre rien",
    "two flows per cluster": "deux flux par cluster",
    "one flow per cluster": "un flux par cluster",
    "PerfSentinelHub": "PerfSentinelHub",
    "cluster": "cluster",
    "daemon": "daemon",
    "trace backend": "backend de\ntraces",
    "push": "push",
    "poll": "poll",
    "run": "run",
    "closed": "fermé",
    L_WORKS: "tout fonctionne ;",
    "one address per environment for\nmachine clients, and no screen\nshows the whole fleet":
        "une adresse par environnement\npour les clients machine, et aucun\nécran ne montre toute la flotte",
    "one address, one fleet screen;": "une adresse, un écran de flotte ;",
    "a third flow, dashed, to analyse\na trace backend from the Hub":
        "un troisième flux, en pointillé,\npour analyser un backend de\ntraces depuis le Hub",
    "what is pushed arrives; the poll\nfails and marks the source\nunreachable; lost:":
        "ce qui est poussé arrive ; le\npoll échoue et marque la source\ninjoignable ; perdus :",
    "`likely_resolved` and a fix\nconfirmed by observation; a daemon\nrow unfolded; a run on a daemon\n"
    "source; the ack relay; a finding\nthat went quiet":
        "`likely_resolved` et la correction\nconfirmée par l'observation ; le\ndépliage d'une rangée daemon ; un\n"
        "run sur une source daemon ; le\nrelais d'acquittement ; un\nfinding devenu silencieux",
}

PANEL_W = 312
PANELS = (32, 364, 696)
TEXT_ROOM = PANEL_W - 40
HUB_Y, HUB_H = 104, 44
LOW_Y = HUB_Y + HUB_H + 112  # 112 between the Hub and the daemons, where the flows are drawn
LOW_H = 52
SHAPES = [
    ("One Hub per cluster", "opens nothing", "inside",
     [L_WORKS, "one address per environment for\nmachine clients, and no screen\nshows the whole fleet"]),
    ("Central Hub, both ways", "two flows per cluster", "both",
     [L_WORKS, "one address, one fleet screen;",
      "a third flow, dashed, to analyse\na trace backend from the Hub"]),
    ("Central Hub, push only", "one flow per cluster", "push",
     ["what is pushed arrives; the poll\nfails and marks the source\nunreachable; lost:",
      "`likely_resolved` and a fix\nconfirmed by observation; a daemon\nrow unfolded; a run on a daemon\n"
      "source; the ack relay; a finding\nthat went quiet"]),
]


def panel(f, px, mode):
    """One shape's cluster: the Hub, a daemon, a trace backend and the flows between them."""
    ix = px + 20
    f.node(ix, HUB_Y, PANEL_W - 40, [("name", "PerfSentinelHub")], kind="focal", h=HUB_H, align="middle")
    f.node(ix, LOW_Y, 124, [("bodyink", "daemon")], h=LOW_H, align="middle", pad=8)
    back = f.node(ix + 148, LOW_Y, 124, [("bodyink", "trace backend")], h=LOW_H, align="middle",
                  pad=8)
    # The cluster's edge: around everything for a Hub inside it, below the Hub otherwise.
    top = HUB_Y - 16 if mode == "inside" else LOW_Y - 32
    edge_b = LOW_Y + LOW_H + 16
    f.raw(f'<rect x="{px + 8}" y="{top}" width="{PANEL_W - 16}" height="{edge_b - top}" rx="6" '
          f'fill="none" stroke="{f.c("node_stroke")}" stroke-width="1" stroke-dasharray="6,4"/>', layer="under")
    f.label(px + PANEL_W - 52, edge_b, "cluster", bg="zone")
    hb = HUB_Y + HUB_H
    push_x, poll_x, run_x = ix + 36, ix + 92, ix + 210
    lab_y = hb + 36
    f.wire([(push_x, LOW_Y), (push_x, hb)], color="accent")
    f.label(push_x, lab_y, "push", bg="zone")
    if mode == "push":
        # Nothing leaves the Hub toward the cluster: the poll and the runs stop at its edge.
        for x, word in ((poll_x, "poll"), (run_x, "run")):
            f.wire([(x, hb), (x, top - 8)], dashed=True, arrow=False)
            f.raw(f'<line x1="{x - 7}" y1="{top - 8}" x2="{x + 7}" y2="{top - 8}" stroke="{f.c("conn")}" '
                  f'stroke-width="1.6"/>')
            f.label(x, lab_y, word, bg="zone")
        f.label((poll_x + run_x) / 2, top - 20, "closed", bg="zone")
    else:
        f.wire([(poll_x, hb), (poll_x, LOW_Y)])
        f.label(poll_x, lab_y, "poll", bg="zone")
        f.wire([(run_x, hb), (run_x, back[1])], dashed=mode == "both")
        f.label(run_x, lab_y, "run", bg="zone")


def verdict(f, px, lines, y):
    """A panel's verdict under its cluster, from y; returns the y after it."""
    for i, block in enumerate(lines):
        style = "body" if i else "bodyink"
        parts = f.t(block).split("\n")
        for part in parts:
            f.fits(part, style, TEXT_ROOM, f"panel at {px}")
        y = f.text_lines(px + 20, y, parts, style) + 16 + 4
    return y


def draw(theme, prefix, lang="en"):
    f = Fig(theme, prefix, lang, FR)
    for px, (_, _, mode, _) in zip(PANELS, SHAPES):
        panel(f, px, mode)

    # Each panel's verdict under its cluster, the panels sharing one height.
    text_y = LOW_Y + LOW_H + 56
    zb = max(verdict(f, px, lines, text_y) for px, (_, _, _, lines) in zip(PANELS, SHAPES)) + 4
    for px, (title, sub, _, _) in zip(PANELS, SHAPES):
        f.zone(px, 24, PANEL_W, zb - 24, title, sub)

    ny = zb + 36
    f.text_lines(32, ny, NOTE if lang == "en" else NOTE_FR, "note")
    fig_h = ny + 16 * (len(NOTE) - 1) + 28
    return f.svg(W, fig_h, *((TITLE, DESC) if lang == "en" else (TITLE_FR, DESC_FR)))
