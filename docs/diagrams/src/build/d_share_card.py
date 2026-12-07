"""share-card: what the Hub prepares, what the engine signs, what a reader checks.

Drawn from the code, checked against PerfSentinelHub/Api/ApiEndpoints.Cards.cs (PrepareCardAsync: the
version guard that drops co2_high_ug before 0.51.0, CardRefusal), Cards/CardService.cs (ConfirmedAsync,
the fixes confirmed by observation, CardFigures.Co2Pair: low and high together or neither),
Cards/CardFigures.cs, Analysis/EngineProbe.cs (CardRangeSince, SupportsCardRange), Cards/CardKeys.cs
(card keygen on first use, card-keys/ at 0700 and each file at 0600, card_keys), Cards/CardRenderer.cs
(card render in a private directory, the fingerprint check, verify-card --online --doh), Cards/CardKeyLines.cs
(the TXT record name and the .well-known file) and docs/OPERATIONS.md (the check page reads the DNS line
only, which the Hub's code cannot show). The signature scheme, Ed25519, is the engine's.
"""
from lib import Fig

SLUG = "share-card"
TITLE = "A share card: prepared by the Hub, signed by the engine, checked by anyone"
DESC = ("The Hub computes a card's figures from a closed period, the fixes confirmed by observation and the ledger, "
        "with the CO2 as a low and a high bound, both or neither; an engine before 0.51.0 gets the low bound alone "
        "and prints no range. The engine makes the signing key on first use, then signs the figures and writes the "
        "card with a QR code. An administrator publishes the key as a DNS TXT record and a .well-known file. "
        "verify-card --online reads both, through cloudflare-dns.com when the Hub runs it; the check page at "
        "perf-sentinel.dev/verifier reads the DNS line only.")
W = 1040

# Code constants the figure draws, checked against the C# sources by build.py.
DOH = "cloudflare-dns.com"
RANGE_SINCE = "0.51.0"
CS_INPUTS = {
    "PerfSentinelHub/Cards/CardRenderer.cs": {"CardRenderer.DohHost": DOH},
    "PerfSentinelHub/Analysis/EngineProbe.cs": {"EngineProbe.CardRangeSince": RANGE_SINCE},
}
L_GUARD = (f"probed at startup with `--version`;\nbefore `{RANGE_SINCE}`, `co2_high_ug` is left\nout and the card "
           "prints the low\nbound alone, never a range")
L_VERIFY = f"the Hub's Verify attachment runs it through `{DOH}`"
NOTE = ("Revoking a key makes every card it signed read as revoked: the date on a card is written by whoever holds "
        "the key.",
        "After a revocation, replace the TXT line, not only the file: the check page reads the DNS line alone.")

TITLE_FR = "Une carte à partager : préparée par le Hub, signée par le moteur, vérifiable par tous"
DESC_FR = ("Le Hub calcule les chiffres d'une carte à partir d'une période close, des corrections confirmées par "
           "l'observation et du registre, avec le CO2 en borne basse et borne haute, les deux ou aucune ; un moteur "
           "antérieur à 0.51.0 ne reçoit que la borne basse et n'imprime aucune plage. Le moteur crée la clé de "
           "signature au premier usage, puis signe les chiffres et écrit la carte avec un QR code. Un administrateur "
           "publie la clé dans un enregistrement DNS TXT et un fichier .well-known. verify-card --online lit les "
           "deux, par cloudflare-dns.com quand le Hub le lance ; la page de vérification perf-sentinel.dev/verifier ne lit "
           "que la ligne DNS.")
NOTE_FR = ("Révoquer une clé fait lire révoquée chaque carte qu'elle a signée : la date d'une carte est écrite par "
           "qui détient la clé.",
           "Après une révocation, remplacez la ligne TXT, pas seulement le fichier : la page de vérification ne "
           "lit que la ligne DNS.")
# English label -> French label; `code` spans are never translated.
FR = {
    "Prepared by the Hub": "Préparée par le Hub",
    "`Hub:Cards:Organisation` set; `cards.write` and `findings.read` on the sources asked for":
        "`Hub:Cards:Organisation` renseigné ; `cards.write` et `findings.read` sur les sources demandées",
    "The figures": "Les chiffres",
    "a closed period; the fixes\nconfirmed by observation and\nthe ledger's volume before them;":
        "une période close ; les\ncorrections confirmées par\nl'observation et le volume\ndu registre avant elles ;",
    "the CO2 as `co2_low_ug` and\n`co2_high_ug`, both or neither":
        "le CO2 en `co2_low_ug` et\n`co2_high_ug`, les deux ou aucun",
    "The engine's version": "La version du moteur",
    L_GUARD: (f"sondée au démarrage par `--version` ;\navant `{RANGE_SINCE}`, `co2_high_ug` est\nretiré et la carte "
              "n'imprime\nque la borne basse, jamais une\nplage"),
    "The signing key": "La clé de signature",
    "`card keygen` on first use; the\nprivate file in `card-keys/`,\nmode 0600, outside the database\nand its backup;":
        "`card keygen` au premier usage ;\nle fichier privé dans\n`card-keys/`, mode 0600, hors de\nla base et de "
        "sa sauvegarde ;",
    "the public half in `card_keys`": "la moitié publique dans\n`card_keys`",
    "Signed by the engine": "Signée par le moteur",
    "a subprocess, in a private directory deleted afterwards":
        "un sous-processus, dans un dossier privé supprimé ensuite",
    "`card.json` and a copy of the key; signs the figures\n(Ed25519) and writes the card: PNG, SVG, JPEG XL or\na PDF carousel;":
        "`card.json` et une copie de la clé ; signe les\nchiffres (Ed25519) et écrit la carte : PNG, SVG,\nJPEG XL ou un carrousel PDF ;",
    "the Hub checks the key's fingerprint on the result line":
        "le Hub vérifie l'empreinte de la clé sur la ligne\nde résultat",
    "The card": "La carte",
    "the signed figures in its QR code and, in an original\nfile, in its metadata;":
        "les chiffres signés dans son QR code et, dans un\nfichier original, dans ses métadonnées ;",
    "a reposted image keeps the QR code only": "une image republiée ne garde que le QR code",
    "Key published by an administrator, card checked by anyone":
        "Clé publiée par un administrateur, carte vérifiable par tous",
    "level 1: the figures are intact, by a key nobody verified; level 2: the key the domain publishes":
        "niveau 1 : chiffres intacts, par une clé que personne n'a vérifiée ; niveau 2 : la clé que le "
        "domaine publie",
    "The key, published": "La clé, publiée",
    "`GET /api/cards/keys` gives the lines to copy:": "`GET /api/cards/keys` donne les lignes à copier :",
    "a TXT record under `_perf-sentinel.<domain>`;\nthe `/.well-known/perf-sentinel-key` file;":
        "un enregistrement TXT sous\n`_perf-sentinel.<domain>` ;\nle fichier `/.well-known/perf-sentinel-key` ;",
    "keep the lines of retired keys": "gardez les lignes des clés retirées",
    "reads the DNS line and the `.well-known` file;\nchecks an original file byte for byte":
        "lit la ligne DNS et le fichier `.well-known` ;\nvérifie un fichier original octet par octet",
    L_VERIFY: f"la vérification du rattachement dans le Hub passe\npar `{DOH}`",
    "The check page": "La page de vérification",
    "on perf-sentinel.dev/verifier, opened from the\nQR code: the figures and the DNS line only":
        "sur perf-sentinel.dev/verifier, ouverte depuis le\nQR code : les chiffres et la ligne DNS seuls",
    "spawns": "lance",
    "shared": "partagée",
}


def draw(theme, prefix, lang="en"):
    f = Fig(theme, prefix, lang, FR)
    xs = (52, 372, 692)

    # What the Hub prepares (CardService, ApiEndpoints.Cards.cs PrepareCardAsync, CardKeys).
    hub = [
        ([("name", "The figures"),
          ("body", "a closed period; the fixes\nconfirmed by observation and\nthe ledger's volume before them;"),
          ("bodyink", "the CO2 as `co2_low_ug` and\n`co2_high_ug`, both or neither")], "focal"),
        ([("name", "The engine's version"), ("body", L_GUARD)], "step"),
        ([("name", "The signing key"),
          ("body", "`card keygen` on first use; the\nprivate file in `card-keys/`,\nmode 0600, outside the database\n"
                   "and its backup;"),
          ("bodyink", "the public half in `card_keys`")], "step"),
    ]
    hh = max(f.height(lines) for lines, _ in hub)
    for x, (lines, kind) in zip(xs, hub):
        f.node(x, 88, 296, lines, kind=kind, h=hh, valign="top")
    z1b = 88 + hh + 24
    f.zone(32, 24, 976, z1b - 24, "Prepared by the Hub",
           "`Hub:Cards:Organisation` set; `cards.write` and `findings.read` on the sources asked for")

    # What the engine signs (CardRenderer.RenderAsync, OutcomeAsync).
    z2 = z1b + 48
    ey = z2 + 64
    render = [("name", "`card render`"),
              ("body", "`card.json` and a copy of the key; signs the figures\n(Ed25519) and writes the card: PNG, SVG, "
                       "JPEG XL or\na PDF carousel;"),
              ("bodyink", "the Hub checks the key's fingerprint on the result line")]
    card = [("name", "The card"),
            ("body", "the signed figures in its QR code and, in an original\nfile, in its metadata;"),
            ("bodyink", "a reposted image keeps the QR code only")]
    eh = max(f.height(render), f.height(card))
    f.node(52, ey, 456, render, h=eh, valign="top")
    f.node(532, ey, 456, card, kind="focal", h=eh, valign="top")
    f.wire([(508, ey + eh / 2), (532, ey + eh / 2)])
    z2b = ey + eh + 24
    f.zone(32, z2, 976, z2b - z2, "Signed by the engine", "a subprocess, in a private directory deleted afterwards")
    f.wire([(280, z1b), (280, z2)])
    f.label(290, (z1b + z2) / 2, "spawns", anchor="start")

    # Who checks (CardKeyLines, CardRenderer.VerifyAsync; the check page per docs/OPERATIONS.md).
    z3 = z2b + 48
    py = z3 + 64
    pub = f.node(52, py, 376, [
        ("name", "The key, published"), ("body", "`GET /api/cards/keys` gives the lines to copy:"),
        ("bodyink", "a TXT record under `_perf-sentinel.<domain>`;\nthe `/.well-known/perf-sentinel-key` file;"),
        ("body", "keep the lines of retired keys"),
    ], valign="top")
    vx, vw = 500, 488
    ver = f.node(vx, py, vw, [
        ("name", "`verify-card --online`"),
        ("bodyink", "reads the DNS line and the `.well-known` file;\nchecks an original file byte for byte"),
        ("body", L_VERIFY),
    ], valign="top")
    chk = f.node(vx, ver[1] + ver[3] + 20, vw, [
        ("name", "The check page"),
        ("bodyink", "on perf-sentinel.dev/verifier, opened from the\nQR code: the figures and the DNS line only"),
    ], valign="top")
    bottom = max(pub[1] + pub[3], chk[1] + chk[3])
    z3b = bottom + 24
    f.zone(32, z3, 976, z3b - z3, "Key published by an administrator, card checked by anyone",
           "level 1: the figures are intact, by a key nobody verified; level 2: the key the domain publishes")
    # The published lines feed both checks.
    ax = 428
    f.wire([(ax, py + 40), (vx, py + 40)])
    low = py + round(pub[3] * 2 / 3)
    f.wire([(ax, low), (464, low), (464, chk[1] + 40), (vx, chk[1] + 40)])
    f.wire([(760, z2b), (760, z3)])
    f.label(770, (z2b + z3) / 2, "shared", anchor="start")

    ny = z3b + 36
    f.text_lines(32, ny, NOTE if lang == "en" else NOTE_FR, "note")
    fig_h = ny + 16 + 28
    return f.svg(W, fig_h, *((TITLE, DESC) if lang == "en" else (TITLE_FR, DESC_FR)))
