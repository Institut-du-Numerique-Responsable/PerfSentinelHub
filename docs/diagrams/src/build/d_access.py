"""access-decision: how a request with Hub:Access on gets, or does not get, what it asks for.

Drawn from the code, checked against PerfSentinelHub/Access/HubAuthentication.cs (the policy scheme that
picks the bearer handler or the cookie, AnswerChallenge: 401 on /api, the sign-in page otherwise),
Access/HubTokenHandler.cs (a bearer is judged alone; pshub_ goes to the terminal token table by SHA-256,
anything else to the machine tokens by fingerprint), Access/LocalSignIn.cs (local:<name>, the stamp of the
password hash), Access/AccessCaller.cs (session, terminal_token, machine_token, machine:<name>),
Access/AccessPolicy.cs (Scope, EffectiveGroups, IsAdmin: a browser session only; MachineTokenPermissions;
grants on '*' or on a project's patterns), Configuration/HubOptions.cs (AccessPermissions) and the
handlers' answers in Api/ApiEndpoints.Actions.cs and Api/ApiEndpoints.Correlations.cs (403 when the
permission is held nowhere, 404 for a record outside the read scope, 403 for one read but not writable).
MachineTokenPermissions is a list of member names, a form --check-constants does not read.
"""
from lib import Fig

SLUG = "access-decision"
TITLE = "How a request gets what it asks for, with access control on"
DESC = ("A bearer token is judged alone: a pshub_ token is a terminal token, any other a machine token, and an "
        "unknown or expired one gets 401. Otherwise the session cookie names a provider sign-in or a local account; "
        "with neither, an API route gets 401 and a page the sign-in. The caller's subject and groups decide: a "
        "browser session that is an admin holds everything; otherwise each grant to one of its groups whose role "
        "carries the permission adds everything, on '*', or a project's records. A permission held nowhere is a "
        "403, a record outside the scope a 404, a record read but not writable a 403.")
W = 1040

# Code constants the figure draws, checked against the C# sources by build.py.
CS_INPUTS = {
    "PerfSentinelHub/Access/Models/TerminalAccess.cs": {"TerminalAccess.TokenPrefix": "pshub_"},
    "PerfSentinelHub/Access/AccessCaller.cs": {
        "AccessCaller.MachinePrefix": "machine:",
        "AccessCaller.Session": "session",
        "AccessCaller.TerminalToken": "terminal_token",
        "AccessCaller.MachineToken": "machine_token",
    },
    "PerfSentinelHub/Access/LocalSignIn.cs": {"LocalSignIn.SubjectPrefix": "local:"},
    "PerfSentinelHub/Configuration/HubOptions.cs": {
        "AccessPermissions.FindingsRead": "findings.read",
        "AccessPermissions.AccessAdmin": "access.admin",
        "AccessPermissions.AdminRole": "admin",
    },
}

TITLE_FR = "Comment une requête obtient ce qu'elle demande, contrôle d'accès actif"
DESC_FR = ("Un jeton bearer est jugé seul : un jeton pshub_ est un jeton de terminal, tout autre un jeton machine, et "
           "un jeton inconnu ou expiré reçoit 401. Sinon le cookie de session désigne une connexion par le "
           "fournisseur ou un compte local ; sans l'un ni l'autre, une route d'API reçoit 401 et une page la "
           "connexion. Le sujet et les groupes de l'appelant décident : une session de navigateur admin détient "
           "tout ; sinon chaque autorisation d'un de ses groupes dont le rôle porte la permission ajoute tout, sur '*', "
           "ou les enregistrements d'un projet. Une permission détenue nulle part donne 403, un enregistrement hors "
           "portée 404, un enregistrement lu mais pas modifiable 403.")
# English label -> French label; `code` spans are never translated.
FR = {
    "The credential": "Le justificatif",
    "with `Hub:Access` on, the browser's side and the API alike":
        "avec `Hub:Access` actif, côté navigateur comme côté API",
    "`/metrics`, the imports\nand `/health` keep their\nown rules": "`/metrics`, les imports et\n`/health` gardent leurs\npropres règles",
    "A session cookie": "Un cookie de session",
    "a sign-in through the provider,\nthe subject from\n`Hub:Auth:SubjectClaim`;":
        "une connexion par le fournisseur,\nle sujet tiré de\n`Hub:Auth:SubjectClaim` ;",
    "or a local account, `local:<name>`,\nwhile its password hash is\nunchanged":
        "ou un compte local, `local:<name>`,\ntant que son hash de mot de\npasse ne change pas",
    "A bearer token": "Un jeton bearer",
    "judged alone, even beside a\nvalid cookie;": "jugé seul, même à côté d'un\ncookie valide ;",
    "`pshub_`: a terminal token, by\nits SHA-256; any other: a\nmachine token, by fingerprint;":
        "`pshub_` : un jeton de terminal,\npar son SHA-256 ; tout autre :\nun jeton machine, par empreinte ;",
    "unknown or expired: `401`": "inconnu ou expiré : `401`",
    "No credential": "Aucun justificatif",
    "an API route: `401`;": "une route d'API : `401` ;",
    "a page: the sign-in": "une page : la connexion",
    "Who is asking": "Qui demande",
    "a subject, the authorization key, and groups; the identity is only a label":
        "un sujet, la clé d'autorisation, et des groupes ; l'identité n'est qu'une étiquette",
    "Browser session": "Session de navigateur",
    "provider groups frozen at sign-in,\nplus the internal groups that\nlist the subject, read live":
        "groupes du fournisseur figés à la\nconnexion, plus les groupes\ninternes qui listent le sujet,\nlus à chaque requête",
    "Terminal token": "Jeton de terminal",
    "the approving session's subject\nand frozen provider groups,\nplus the internal groups;":
        "le sujet et les groupes figés de\nla session qui l'a approuvé,\nplus les groupes internes ;",
    "never admin": "jamais admin",
    "Machine token": "Jeton machine",
    "`machine:<name>`, its configured\ngroup alone;": "`machine:<name>`, son seul\ngroupe configuré ;",
    "`findings.read` and nothing else": "`findings.read` et rien d'autre",
    "What it may do": "Ce qu'il peut faire",
    "the permission a route asks for, and on which records": "la permission que demande une route, et sur quels enregistrements",
    "Admin": "Admin",
    "a browser session whose subject\nis in `Admins`, or that holds a\ngroup of `AdminGroups` or one\ngranted `admin` on `*`:":
        "une session de navigateur dont le\nsujet figure dans `Admins`, ou qui\ndétient un groupe de `AdminGroups`\nou un groupe qui a `admin` sur `*` :",
    "every permission, on everything": "toutes les permissions, partout",
    "Grants": "Autorisations",
    "each grant to one of the caller's groups whose role carries the permission:":
        "chaque autorisation d'un des groupes de l'appelant dont le rôle porte la permission :",
    "on `*`, every record; on a project, the records one of its patterns matches":
        "sur `*`, tous les enregistrements ; sur un projet, ceux qu'un de ses motifs couvre",
    "by `source`, `service` or a `key=value` attribute; `access.admin` stays an admin's":
        "par `source`, `service` ou un attribut `key=value` ; `access.admin` reste à l'admin",
    "a machine token in a group of `AdminGroups`: `findings.read` on everything":
        "un jeton machine dans un groupe de `AdminGroups` : `findings.read` partout",
    "The answer": "La réponse",
    "the route's permission, judged on the record it reads or writes":
        "la permission de la route, jugée sur l'enregistrement lu ou écrit",
    "Held nowhere": "Détenue nulle part",
    "the permission is held on\nno record; a listing says\nso rather than answer empty":
        "la permission ne porte sur\naucun enregistrement ; une\nliste le dit au lieu de\nrépondre vide",
    "Outside the scope": "Hors portée",
    "the body of a missing\nrecord, read or write": "le corps d'un enregistrement\nabsent, en lecture comme\nen écriture",
    "Read, not writable": "Lu, pas modifiable",
    "the caller sees the record\nbut may not change it": "l'appelant voit\nl'enregistrement mais ne\npeut pas le modifier",
    "Inside the scope": "Dans la portée",
    "answered, a list filtered\nto the records in scope": "réponse donnée, une liste\nfiltrée sur la portée",
    "answered": "réponse",
    "`pshub_`": "`pshub_`",
    "other": "autre",
}


def draw(theme, prefix, lang="en"):
    f = Fig(theme, prefix, lang, FR)
    xs = (52, 372, 692)

    # The credential (HubAuthentication's policy scheme, HubTokenHandler, LocalSignIn, AnswerChallenge).
    creds = [
        [("name", "A session cookie"), ("mono", "`hub_session`"),
         ("body", "a sign-in through the provider,\nthe subject from\n`Hub:Auth:SubjectClaim`;"),
         ("body", "or a local account, `local:<name>`,\nwhile its password hash is\nunchanged")],
        [("name", "A bearer token"), ("mono", "`Authorization: Bearer`"),
         ("body", "judged alone, even beside a\nvalid cookie;"),
         ("bodyink", "`pshub_`: a terminal token, by\nits SHA-256; any other: a\nmachine token, by fingerprint;"),
         ("bodyink", "unknown or expired: `401`")],
        [("name", "No credential"), ("bodyink", "an API route: `401`;"), ("bodyink", "a page: the sign-in"),
         ("gap", 6), ("body", "`/metrics`, the imports\nand `/health` keep their\nown rules")],
    ]
    ch = max(f.height(lines) for lines in creds)
    for x, lines in zip(xs, creds):
        f.node(x, 88, 296, lines, h=ch, kind="soft" if x == xs[2] else "step", valign="top")
    z1b = 88 + ch + 24
    f.zone(32, 24, 976, z1b - 24, "The credential",
           "with `Hub:Access` on, the browser's side and the API alike")

    # Who is asking (AccessCaller, AccessPolicy.EffectiveGroups, IsAdmin, HubTokenHandler.TerminalAsync).
    z2 = z1b + 48
    wy = z2 + 64
    callers = [
        [("name", "Browser session"), ("mono", "`session`"),
         ("body", "provider groups frozen at sign-in,\nplus the internal groups that\nlist the subject, read live")],
        [("name", "Terminal token"), ("mono", "`terminal_token`"),
         ("body", "the approving session's subject\nand frozen provider groups,\nplus the internal groups;"),
         ("bodyink", "never admin")],
        [("name", "Machine token"), ("mono", "`machine_token`"),
         ("body", "`machine:<name>`, its configured\ngroup alone;"), ("bodyink", "`findings.read` and nothing else")],
    ]
    wh = max(f.height(lines) for lines in callers)
    for x, lines in zip(xs, callers):
        f.node(x, wy, 296, lines, h=wh, valign="top")
    z2b = wy + wh + 24
    f.zone(32, z2, 976, z2b - z2, "Who is asking",
           "a subject, the authorization key, and groups; the identity is only a label")
    # Cookie to session, bearer to its two kinds, labelled by the token's prefix.
    f.wire([(200, z1b), (200, z2)])
    f.wire([(500, z1b), (500, z2)])
    f.label(490, (z1b + z2) / 2, "`pshub_`", anchor="end")
    f.wire([(540, z1b), (540, (z1b + z2) / 2), (840, (z1b + z2) / 2), (840, z2)])
    f.label(690, (z1b + z2) / 2, "other")

    # What it may do (AccessPolicy.Scope).
    z3 = z2b + 48
    gy = z3 + 64
    adm = f.node(52, gy, 296, [
        ("name", "Admin"),
        ("body", "a browser session whose subject\nis in `Admins`, or that holds a\ngroup of `AdminGroups` or one\n"
                 "granted `admin` on `*`:"),
        ("bodyink", "every permission, on everything")], kind="focal", valign="top")
    grants = [
        ("name", "Grants"),
        ("body", "each grant to one of the caller's groups whose role carries the permission:"),
        ("bodyink", "on `*`, every record; on a project, the records one of its patterns matches"),
        ("body", "by `source`, `service` or a `key=value` attribute; `access.admin` stays an admin's"),
        ("gap", 4),
        ("body", "a machine token in a group of `AdminGroups`: `findings.read` on everything"),
    ]
    gh = max(adm[3], f.height(grants))
    f.node(372, gy, 616, grants, h=gh, valign="top")
    z3b = gy + max(adm[3], gh) + 24
    f.zone(32, z3, 976, z3b - z3, "What it may do", "the permission a route asks for, and on which records")
    for x in (200, 520, 840):
        f.wire([(x, z2b), (x, z3)])

    # The answer (the endpoints' scope checks; ACCESS-CONTROL.md, Status codes).
    z4 = z3b + 48
    ay = z4 + 64
    answers = [
        ([("name", "Held nowhere"), ("mono", "`403`"), ("body", "the permission is held on\nno record; a listing says\nso rather than answer empty")],
         "step"),
        ([("name", "Outside the scope"), ("mono", "`404`"), ("body", "the body of a missing\nrecord, read or write")],
         "step"),
        ([("name", "Read, not writable"), ("mono", "`403`"), ("body", "the caller sees the record\nbut may not change it")],
         "step"),
        ([("name", "Inside the scope"), ("mono", "`2xx`"), ("body", "answered, a list filtered\nto the records in scope")],
         "focal"),
    ]
    ah = max(f.height(lines) for lines, _ in answers)
    for x, (lines, kind) in zip((52, 292, 532, 772), answers):
        f.node(x, ay, 216, lines, kind=kind, h=ah, valign="top")
    z4b = ay + ah + 24
    f.zone(32, z4, 976, z4b - z4, "The answer", "the route's permission, judged on the record it reads or writes")
    f.wire([(520, z3b), (520, z4)])

    fig_h = z4b + 24
    return f.svg(W, fig_h, *((TITLE, DESC) if lang == "en" else (TITLE_FR, DESC_FR)))
