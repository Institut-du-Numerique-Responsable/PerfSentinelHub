# Configuration

Les variables d'environnement suivent la forme .NET `Hub__...`. Helm expose les mêmes
réglages sous `hub` et `sources`.

[`examples/appsettings.reference.json`](../../examples/appsettings.reference.json) fixe
chaque réglage à la valeur que le Hub utilise déjà, annotée, sauf les entrées de `Sources`, les
listes sous `Access` et le bloc `Jira`, qui sont des exemples. Copier le reste entièrement ne
change rien, c'est l'inventaire plutôt qu'un point de départ. Le bloc `Jira` est l'exception à
manier avec soin : il active le lien, et avec son `Token` à null le Hub refuse de démarrer.
Prenez les clés dont vous avez besoin, voir [Lien Jira](#lien-jira). Un test maintient le
fichier exhaustif, ce qui compte ici parce que .NET ignore en silence une clé de configuration
qu'il ne reconnaît pas : un nom mal orthographié ne produit aucune erreur et se lit comme
un bug du Hub plutôt que comme une faute de frappe dans votre fichier.

## Réglages

| Réglage                             | Défaut                                                                         | Validation                                                                                              |
|-------------------------------------|--------------------------------------------------------------------------------|---------------------------------------------------------------------------------------------------------|
| `Hub:DatabasePath`                  | `/data/hub.db`                                                                 | Chemin absolu                                                                                           |
| `Hub:PollInterval`                  | `01:00:00`                                                                     | Durée positive                                                                                          |
| `Hub:HttpTimeout`                   | `00:00:10`                                                                     | Durée positive                                                                                          |
| `Hub:MaxConcurrentPolls`            | `4`                                                                            | 1 à 32                                                                                                  |
| `Hub:Retention`                     | `180.00:00:00` (180 jours)                                                     | Durée positive                                                                                          |
| `Hub:DetectionRetention`            | `1100.00:00:00` (1 100 jours)                                                  | Positive ; plus courte que `Retention`, elle vaut `Retention`. Comptes, jours et registres de détections : une carte lit l'année d'avant |
| `Hub:ResolutionGrace`               | `7.00:00:00` (7 jours)                                                         | Positive, inférieure à `Retention`                                                                      |
| `Hub:NewSignaturesPerHourWarning`   | `1000`                                                                         | 0 ou plus, 0 le désactive. Un daemon au-delà est signalé sur `/api/sources` et journalisé               |
| `Hub:DefaultReadLimit`              | `1000`                                                                         | 1 à `MaxReadLimit`                                                                                      |
| `Hub:MaxReadLimit`                  | `10000`                                                                        | 1 à 10000                                                                                               |
| `Hub:Recaps:MovementThreshold`      | aucun                                                                          | Dépréciée et ignorée : la tendance d'un finding lit un test de rapport de taux. Une valeur encore posée est journalisée une fois au démarrage |
| `Hub:MetricsPort`                   | aucun                                                                          | 1 à 65535. Le seul port où répond `/metrics`, voir [OPERATIONS-FR.md](OPERATIONS-FR.md#métriques)        |
| `Hub:Analysis:EngineBinaryPath`     | aucun                                                                          | Optionnel, chemin absolu vers le binaire perf-sentinel. Absent, les runs d'analyse sont indisponibles   |
| `Hub:Analysis:ReportDirectory`      | `/data/reports`                                                                | Absolu, accessible en écriture. Les rapports rendus vivent ici                                          |
| `Hub:Analysis:IdentityHeader`       | `X-Forwarded-User`                                                             | En-tête qu'un reverse proxy renseigne avec l'identité du demandeur, ignoré sous `Hub:Auth`              |
| `Hub:Analysis:Workers`              | `2`                                                                            | 1 à 16                                                                                                  |
| `Hub:Analysis:MaxTracesCap`         | `2000`                                                                         | 1 à 10000, la limite propre du moteur sur `--max-traces`                                                |
| `Hub:Analysis:FetchConcurrencyWarn` | `16`                                                                           | 1 à `FetchConcurrencyMax`. Au-delà, le lanceur demande confirmation. Moteur 0.43.0 ou plus              |
| `Hub:Analysis:FetchConcurrencyMax`  | `64`                                                                           | 1 à 64, la limite propre du moteur sur `--fetch-concurrency`. Au-delà, le Hub refuse                    |
| `Hub:Analysis:MaxTracesEmbedded`    | `50`                                                                           | 0 à 10000. Arbres de spans embarqués dans le rapport. Le poser fait sortir le sink du ciblage de taille |
| `Hub:Analysis:Timeout`              | `00:05:00`                                                                     | Positive, une heure au plus                                                                             |
| `Hub:Analysis:MinFreeMemoryMiB`     | `256`                                                                          | 0 à 65536, 0 le désactive. Mémoire libre qu'il faut au conteneur pour qu'un run lance le moteur         |
| `Hub:Analysis:EngineMemoryLimitMiB` | `0`                                                                            | 0 le désactive, sinon 64 à 1048576. Espace d'adressage par run, en Mio. Moteur 0.43.2 ou plus           |
| `Hub:Analysis:ReportRetention`      | `1.00:00:00` (24 heures)                                                       | Durée positive                                                                                          |
| `Hub:Analysis:RunRetention`         | `30.00:00:00` (30 jours)                                                       | Positive, plus longue que `ReportRetention`. Quand la ligne d'un run terminé est supprimée              |
| `Hub:UpdateCheck:Enabled`           | `true`                                                                         | Si le Hub demande à GitHub la release publiée la plus récente                                           |
| `Hub:UpdateCheck:Interval`          | `1.00:00:00` (1 jour)                                                          | Au moins 15 minutes                                                                                     |
| `Hub:UpdateCheck:EngineEndpoint`    | API des releases GitHub de `Institut-du-Numerique-Responsable/perf-sentinel`   | HTTPS absolue, sans identifiants, ni query, ni fragment                                                 |
| `Hub:UpdateCheck:HubEndpoint`       | API des releases GitHub de `Institut-du-Numerique-Responsable/PerfSentinelHub` | HTTPS absolue, sans identifiants, ni query, ni fragment                                                 |
| `Hub:Auth:*`                        | désactivé                                                                      | Connexion OAuth2 du navigateur, limitable par groupe, voir [AUTHENTICATION-FR.md](AUTHENTICATION-FR.md) |
| `Hub:AckRelay:TrustIdentityHeader`  | `false`                                                                        | Laisse le relais d'acquittement lire son appelant dans `Analysis:IdentityHeader`, voir plus bas         |
| `Hub:Access:*`                      | désactivé                                                                      | Contrôle d'accès, voir plus bas et [ACCESS-CONTROL-FR.md](ACCESS-CONTROL-FR.md)                          |
| `Hub:Disclosures:*`                 | désactivé                                                                      | Divulgations périodiques qu'une tâche planifiée publie, voir [plus bas](#divulgations)                   |
| `Hub:Jira:*`                        | désactivé                                                                      | Le ticket Jira des actions du récap, voir [plus bas](#lien-jira)                                         |
| `Hub:Sources`                       | aucune                                                                         | Au moins une source                                                                                     |

## Réglages par source

| Réglage                          | Défaut   | Validation                                                                                                                         |
|----------------------------------|----------|------------------------------------------------------------------------------------------------------------------------------------|
| `Sources[].Id`                   | aucun    | Unique, 1 à 64 caractères ASCII alphanumériques, `.`, `_` ou `-`                                                                   |
| `Sources[].Name`                 | aucun    | Non vide                                                                                                                           |
| `Sources[].Environment`          | aucun    | Non vide                                                                                                                           |
| `Sources[].Kind`                 | `daemon` | L'un de `daemon`, `tempo`, `jaeger_query`. Seul un daemon est pollé, et seul un daemon peut porter une clé d'import                |
| `Sources[].RetentionHours`       | aucun    | Backends de traces seulement, d'une heure à dix ans                                                                                |
| `Sources[].BaseUrl`              | aucune   | Obligatoire. HTTP(S) absolue, sans identifiants, query ni fragment                                                                 |
| `Sources[].PublicUrl`            | aucune   | Optionnelle, même forme que `BaseUrl`. Cible des commandes affichées et des rapports live                                          |
| `Sources[].AuthHeaderName/Value` | aucun    | Les deux absents ou les deux présents, sans saut de ligne. Le `[daemon] read_api_key` d'un daemon va ici en `X-API-Key`            |
| `Sources[].PublicAuthHeaderName` | aucun    | Exige `PublicUrl`, sans espace ni caractère de contrôle. L'en-tête nommé par les commandes affichées à la place d'`AuthHeaderName` |
| `Sources[].AckHeaderName/Value`  | aucun    | Daemons seulement, les deux ou aucun. Le `[daemon.ack] api_key` du daemon, envoyé sur les seuls acquittements relayés              |
| `Sources[].ImportApiKey`         | aucune   | Identifiant de push optionnel, au moins 32 caractères, fourni via un Secret                                                        |
| `Sources[].PgStat`, `MySqlStat`  | aucun    | Un Prometheus que le moteur interroge pour les onglets `pg_stat` et `mysql_stat` d'un rapport, voir plus bas                       |

`Hub:DatabasePath` et `Hub:Analysis:ReportDirectory` valent par défaut `/data/hub.db` et
`/data/reports`, qui sont les chemins du conteneur. Tous deux sont validés par
`Path.IsPathFullyQualified`, qui refuse une barre oblique initiale sans lettre de lecteur sur
Windows, donc un hôte Windows ou macOS doit poser les deux sous peine de voir le Hub refuser
de démarrer en nommant la clé fautive.

`RetentionHours` est déclaré et non mesuré, aucune API de backend ne l'exposant. Il porte
la même réserve que `Environment` : il garde une affirmation périmée jusqu'à ce que
quelqu'un l'édite.

`BaseUrl` conserve un préfixe de chemin, donc `https://gw/perf-sentinel/` polle
`https://gw/perf-sentinel/api/status`.

`BaseUrl` est l'adresse où le Hub joint une source. Un Hub dans le cluster lit un nom de
Service que rien hors du cluster ne résout : une commande affichée depuis ce Hub ne
tournerait pas sur un poste, et un rapport live y enverrait le navigateur du lecteur.
`PublicUrl` est l'adresse vue de l'extérieur : un hôte d'Ingress, ou
`http://localhost:14318` pour des lecteurs qui font eux-mêmes le port-forward. Les
commandes affichées et les rapports live l'utilisent. Les polls, lectures et runs du Hub
gardent `BaseUrl` et restent sur le réseau du cluster. Sans `PublicUrl`, les deux
utilisent `BaseUrl`.

Les commandes affichées nomment l'en-tête d'`AuthHeaderName`, ce qui convient à un
port-forward : il joint le même daemon. Un Ingress qui authentifie à sa façon prend
`PublicAuthHeaderName` à la place. C'est un nom sans valeur, puisque le Hub n'appelle
jamais la route publique et que le lecteur fournit son propre identifiant.

Un Hub servi en HTTPS a besoin d'un `PublicUrl` en HTTPS pour que ses rapports soient
live : les navigateurs bloquent les appels HTTP depuis une page HTTPS, sauf vers
`localhost` pour la plupart d'entre eux.

## Statistiques de base de données

Les onglets `pg_stat` et `mysql_stat` d'un rapport classent les requêtes sur lesquelles une
base a passé son temps, et les relient aux findings. Le Hub les remplit quand une source
porte `PgStat` ou `MySqlStat` : au rendu, le moteur interroge ce Prometheus, avec les clés
passées comme les options de `report` du même nom (`--pg-stat-prometheus`,
`--pg-stat-metric`, etc.).

| Clé             | Option du moteur                               | Notes                                                       |
|-----------------|------------------------------------------------|-------------------------------------------------------------|
| `Prometheus`    | `--pg-stat-prometheus`, `--mysql-stat-prometheus` | Obligatoire, une URL HTTP(S)                             |
| `Metric`        | `-metric`                                      | La série de temps, quand l'exporteur nomme la sienne        |
| `QueryLabel`    | `-query-label`                                 | Le label qui porte le texte de la requête                   |
| `CallsMetric`   | `-calls-metric`                                | La série du compteur d'appels, vide pour la sauter          |
| `Unit`          | `-unit`                                        | `seconds`, `milliseconds`, et `picoseconds` pour MySQL      |
| `Selector`      | `-selector`                                    | Des matchers de labels, moteur 0.31.0 ou plus récent        |
| `Top`           | `-top`                                         | De 1 à 1000 lignes par classement                           |
| `AuthHeaderName/Value` | aucune                                  | Les deux ou aucun, pour un Prometheus authentifié          |

`Selector` garde un seul tenant, ou le primaire seul, quand l'exporteur en sert plusieurs :
`namespace="shop",db_role="primary"`. Sans lui, leurs requêtes sont classées ensemble.
L'en-tête d'authentification arrive au moteur dans `PERF_SENTINEL_PGSTAT_AUTH_HEADER` ou
`PERF_SENTINEL_MYSQLSTAT_AUTH_HEADER`, jamais sur sa ligne de commande, et sa valeur va dans
un Secret : sous Helm, `pgStat.authSecretName` et `pgStat.authSecretKey`.

Le moteur fait échouer tout le rendu quand il ne peut pas interroger Prometheus, donc le Hub
rend alors le rapport une seconde fois sans l'onglet et journalise l'événement 1603 : un
Prometheus en panne coûte l'onglet, pas l'analyse. Les compteurs sont cumulés depuis le
dernier `pg_stat_statements_reset()`, donc le classement couvre cette durée et non la
fenêtre de l'analyse.

## L'identifiant d'acquittement

`AckHeaderName` et `AckHeaderValue` forment un second identifiant, distinct de la paire de
lecture. Le Hub ne l'envoie que sur un seul type de requête, l'acquittement ou la révocation
qu'il relaie vers ce daemon, et garde la paire de lecture pour tout le reste. C'est le
`[daemon.ack] api_key` du daemon, envoyé en `X-API-Key`, ou en `Authorization` avec une
valeur `Bearer`. Sans lui le Hub n'écrit jamais sur ce daemon, et `/api/sources` rapporte
`ack_relay: false` pour la source. Ne renseigner ni l'un ni l'autre est la façon de tenir
une source à l'écart de la page d'acquittement, où sa ligne ne propose alors rien, un
daemon de CI dont les acquittements ne changent que par pull request par exemple, voir
[LAUNCHER-FR.md](LAUNCHER-FR.md#pull-requests-uniquement-dans-un-environnement). Comme
`AuthHeaderValue`, la valeur va dans un Secret : sous Helm ce sont `ackSecretName` et
`ackSecretKey`, et seul le nom de l'en-tête atteint la ConfigMap.

Le Hub refuse de démarrer quand la paire est posée sur un backend de traces, qui n'a pas de
route d'acquittement, ou quand elle porte la même clé que l'`AuthHeaderValue` de la source,
un schéma `Bearer` étant ignoré de part et d'autre. Le daemon refuse un `read_api_key` égal
à sa clé d'acquittement pour la même raison : une clé de lecture qui peut écrire est une
clé d'écriture. Un Hub qui lit un daemon avec sa clé d'acquittement a donc besoin d'un
`[daemon] read_api_key` sur ce daemon avant de pouvoir relayer.

Le relais doit savoir qui acquitte. Une session `Hub:Auth` le dit toujours. L'en-tête posé
par un reverse proxy, `Hub:Analysis:IdentityHeader`, est une affirmation que le Hub ne peut
pas vérifier, il ne nomme donc l'appelant qu'une fois `Hub:AckRelay:TrustIdentityHeader` à
`true`, `hub.ackRelay.trustIdentityHeader` sous Helm. Ne le posez que derrière un proxy qui
écrit lui-même l'en-tête et retire celui qu'un client aurait envoyé. Sans l'un ni l'autre,
le relais ne peut identifier personne et refuse tous les appelants, et le Hub journalise un
avertissement au démarrage, qui nomme les sources dont l'identifiant ne sera jamais envoyé.

## Contrôle d'accès

`Hub:Access` dit qui atteint quels findings, quelles sources et quels runs : projets, rôles,
attributions, groupes internes, administrateurs et jetons machine. Tout cela est de la
configuration, la base ne stocke ni utilisateur ni appartenance, et sous Helm le bloc entier
est `hub.access`, transmis tel quel au Hub. Comment il s'applique à chaque route, les jetons
machine et les sessions sont dans [ACCESS-CONTROL-FR.md](ACCESS-CONTROL-FR.md). Désactivé,
le défaut, rien sous `Hub:Access` n'est validé ni utilisé et le Hub répond exactement comme
avant, mais les valeurs sont tout de même liées, donc `ExpiresAt` doit déjà être une date
ISO 8601 comme `2027-06-30T00:00:00Z`, sans quoi le Hub ne démarre pas. Chaque liste est
vide par défaut. Avec `Enabled` activé, chaque règle ci-dessous est contrôlée au démarrage,
chaque message nomme sa clé et son indice et ne reprend jamais un jeton ; le schéma du chart
contrôle les règles entre clés au `helm upgrade`, avant que `Recreate` n'arrête le pod en
service.

| Réglage                      | Validation                                                                                                                                                                      |
|------------------------------|---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|
| `Hub:Access:Enabled`         | `false` par défaut. Exige `Hub:Auth:Enabled`, `Hub:MetricsPort`, une entrée dans `Admins` ou `AdminGroups`, et `Hub:AckRelay:TrustIdentityHeader` désactivé                   |
| `Hub:Auth:SubjectClaim`      | `sub` par défaut, lu seulement avec `Enabled` : `sub`, `oid`, `uuid` ou `account_id`, des identifiants qu'un fournisseur ne réattribue jamais                                   |
| `Hub:Auth:TrustedProxyNetworks` | Vide par défaut. Réseaux CIDR dont `X-Forwarded-For` et `X-Forwarded-Proto` sont crus, sur un saut ; chaque entrée doit s'analyser. La connexion du terminal (`perf-sentinel login`) n'est offerte que s'il est renseigné, voir [AUTHENTICATION-FR.md](AUTHENTICATION-FR.md#connexion-du-terminal), et `LocalAccounts` l'exige |
| `Hub:Access:Admins`          | Sujets qui tiennent le rôle intégré `admin` sur `*` : 1 à 256 caractères, sans caractère de contrôle, sans préfixe `machine:`, et `local:<nom>` seulement pour un compte local déclaré. Pas vide avec `AdminGroups` |
| `Hub:Access:AdminGroups`     | Références de groupe qui tiennent `admin` sur `*` : `internal:<nom>` ou un groupe du fournisseur, voir plus bas                                                                 |
| `Hub:Access:Groups[]`        | `{ Name, Members[] }`, référencé comme `internal:<Name>`. Nom de 1 à 64 lettres ASCII, chiffres, `.`, `_` ou `-`, unique sans tenir compte de la casse ; membres comme `Admins` |
| `Hub:Access:Projects[]`      | `{ Name, Patterns[] }`, nommé comme un groupe, avec au moins un motif `{ Source, Service, Attribute }` qui pose une partie ou plus                                              |
| `Hub:Access:Roles[]`         | `{ Name, Permissions[] }`, nommé comme un groupe mais ni `reader`, ni `member`, ni `admin`, casse ignorée ; permissions ci-dessous, chacune une fois, jamais `access.admin`     |
| `Hub:Access:Grants[]`        | `{ Group, Project, Role }`, les trois posés. `Project` est un projet déclaré ou `*`, `Role` intégré ou déclaré, et `admin` ne s'attribue que sur `*`                            |
| `Hub:Access:MachineTokens[]` | `{ Name, Group, Token, ExpiresAt }`, voir plus bas                                                                                                                              |
| `Hub:Access:LocalAccounts[]` | `{ Name, PasswordHash }`, voir plus bas                                                                                                                                         |

**Permissions et rôles.** Les permissions sont `findings.read`, `traces.read`,
`sources.read`, `analyses.run`, `acks.write`, `actions.write`, `labels.write`, `cards.write`,
`disclosures.read`, `disclosures.manage` et `recaps.read`, plus `access.admin`, que seul le rôle intégré
`admin` porte. Les deux permissions de divulgation et `recaps.read` valent pour le Hub
entier, donc un rôle qui porte l'une d'elles s'attribue sur `*` seulement. Les rôles
intégrés sont `reader` (`findings.read`, `traces.read`, `analyses.run`), `member`
(`reader`, `acks.write`, `actions.write`, `labels.write` et `cards.write`) et `admin` (les douze, sur `*` seulement).
`reader` n'est pas en lecture seule : il lance des analyses. Un rôle en lecture
seule est un rôle configuré, comme `auditor` avec `findings.read` et `traces.read`.

**Motifs.** Un enregistrement est dans un projet quand l'un de ses motifs correspond. Une
partie est exacte, ou un préfixe : au moins un caractère, puis un seul `*` à la fin. Un `*`
seul est refusé dans chaque partie : `*` n'existe que comme projet d'une attribution, qui
couvre aussi les enregistrements qu'aucun projet ne prend. `Source` prend les caractères
d'un identifiant de source et doit nommer, ou préfixer, une source configurée. `Service`
fait 1 à 256 caractères sans caractère de contrôle. `Attribute` s'écrit `clé=valeur`, coupé
au premier `=`, donc `team=a=b` a la clé `team` : la clé est exacte, de 1 à 256 caractères
sans `*`, et la valeur une partie de 1 à 256. Une clé d'attribut ne correspond que sur les
daemons qui la captent dans `[detection] grouping_attributes`, voir
[DEPLOYMENT-FR.md](DEPLOYMENT-FR.md#les-attributs-de-regroupement-se-choisissent-sur-chaque-daemon).
Chaque comparaison est ordinale : la casse compte, et `%` ou `_` ne veulent rien dire.

**Références de groupe.** `internal:<nom>`, préfixe en minuscules, nomme un groupe interne
déclaré. Tout le reste est un groupe du fournisseur, écrit comme le champ userinfo
`Hub:Auth:GroupsClaim` l'envoie, qui doit alors nommer un champ. Une référence au
fournisseur est refusée quand elle vaut `*`, est vide, dépasse 256 caractères, contient un
caractère de contrôle, ou commence par `internal:` dans une autre casse.

**Les groupes du fournisseur dans `AdminGroups` et dans les attributions** doivent être des
noms que seule l'organisation peut créer : le chemin complet du groupe sur Keycloak
(`/teams/shop-admin`, « Full group path » activé dans le mapper), le chemin complet sous le
groupe propre à l'organisation sur GitLab (`acme/hub-admins`), jamais un nom de premier
niveau seul. `Hub:Auth:GroupsClaim` doit nommer un champ que le fournisseur gère et que
l'utilisateur ne peut pas modifier. Là où les utilisateurs créent des groupes de n'importe
quel nom, gitlab.com et GitLab auto-hébergé par défaut, quiconque le fournisseur connecte
peut créer un `platform-admins` de premier niveau et le retrouver dans sa revendication de
groupes : un groupe administrateur du fournisseur n'y est sûr que si
`Hub:Auth:RequiredGroups` limite aussi la connexion aux membres de l'organisation, voir
[AUTHENTICATION-FR.md](AUTHENTICATION-FR.md). `Admins`, par sujet, reste la voie de secours
quand un groupe administrateur du fournisseur est mal configuré.

**Les jetons machine** sont des identifiants pour les jobs de CI et les tableaux de bord,
et tiennent au plus `findings.read`. `Name` suit `^[a-z0-9][a-z0-9._-]{0,63}$` et est
unique. `Group` est un groupe `internal:` sans membre, puisque ses attributions sont taillées
pour une machine et qu'une personne ajoutée plus tard les gagnerait en silence. `Token` fait
32 à 512 caractères de l'alphabet `b64token` de la RFC 6750, `A-Z`, `a-z`, `0-9`, `-`, `.`,
`_`, `~`, `+` et `/` avec des `=` finaux permis, ne commence pas par `pshub_`, diffère de
tout autre jeton machine et de toute clé d'import, et est rogné comme une clé d'import.
`ExpiresAt` est posé, à 365 jours au plus ; un jeton déjà expiré n'empêche pas le Hub de
démarrer. Sous Helm, un élément est `{ name, group, expiresAt, secretName, secretKey }` :
le jeton n'est jamais dans les values, et avec `enabled` le chart le lit dans ce Secret pour
`Hub__Access__MachineTokens__<index>__Token`. Le chart refuse un nom dupliqué ou mal formé,
une référence de Secret manquante et un `expiresAt` qui n'est pas une date et heure
ISO 8601. Aucun message ne reprend jamais un jeton. Une entrée expirée est journalisée au
démarrage (événement `2001`) et refusée à chaque requête.

**Les comptes locaux** sont des comptes de secours pour les pannes du fournisseur,
connectés sur la page du Hub en tant que `local:<nom>`, voir
[AUTHENTICATION-FR.md](AUTHENTICATION-FR.md#comptes-locaux). `Name` suit
`^[a-z0-9][a-z0-9._-]{0,63}$` et est unique. `PasswordHash` est la ligne qu'affiche
`PerfSentinelHub hash-password`, `$pbkdf2-sha256$i=600000$<sel>$<clé>`, rognée comme un
jeton ; toute autre forme ou tout autre nombre d'itérations est refusé. `Admins` ou les
`Members` d'un groupe doivent lister `local:<nom>`, et `Hub:Auth:TrustedProxyNetworks` ne
doit pas être vide. Sous Helm, un élément est `{ name, secretName, secretKey }` : avec
`enabled` le chart lit le hash dans ce Secret pour
`Hub__Access__LocalAccounts__<index>__PasswordHash`, et refuse un nom dupliqué ou mal
formé et une référence de Secret manquante ; le schéma refuse des comptes locaux sans
`auth.trustedProxyNetworks`. Aucun message ne reprend jamais un hash.

## Divulgations

`Hub:Disclosures` active les divulgations périodiques qu'une tâche planifiée publie, voir
[API-FR.md](API-FR.md#divulgations). Elles sont actives quand `ImportKey` est posé.
Désactivées, le défaut, chaque route de divulgation répond `404`, le lanceur n'affiche pas
d'onglet Disclosures, et aucun webhook n'est appelé. Chaque règle ci-dessous est contrôlée au
démarrage et son message nomme la clé.

| Réglage                                  | Défaut  | Validation                                                                                                                          |
|------------------------------------------|---------|-------------------------------------------------------------------------------------------------------------------------------------|
| `Hub:Disclosures:ImportKey`              | aucun   | Au moins 32 caractères sans caractère de contrôle, distincte de chaque `ImportApiKey` de source et de chaque jeton machine. Rognée, fournie par un Secret |
| `Hub:Disclosures:AllowInternal`          | `false` | Accepte les rapports dont la confidentialité vaut `internal`. Exige `Hub:Access:Enabled`                                            |
| `Hub:Disclosures:ExpectedIdentity`       | aucun   | Avec `ExpectedIssuer`, les deux ou aucun. Le signataire transmis au moteur et imprimé dans la commande de vérification             |
| `Hub:Disclosures:ExpectedIssuer`         | aucun   | Avec `ExpectedIdentity`                                                                                                             |
| `Hub:Disclosures:ShareLinkDays`          | `7`     | De 1 à 30. La durée d'un lien de partage quand son auteur n'en donne pas                                                            |
| `Hub:Disclosures:PublicUrl`              | aucun   | URL HTTP(S) absolue, sans chemin. L'adresse du Hub telle qu'un destinataire de webhook l'atteint. Exigée par un webhook avec `IncludeShareLink` |
| `Hub:Disclosures:Webhooks[]`             | aucun   | `{ Name, Url, Secret, Confidentiality, IncludeShareLink, ShareLinkDays }`, voir plus bas                                            |

**La clé d'import** n'ouvre qu'une porte. Une clé égale à la clé d'import d'une source ou à un
jeton machine fuirait par l'un ou l'autre, donc le Hub la refuse. Une CI l'envoie en
`X-API-Key`.

**Un rapport interne** porte un détail réservé à l'organisation. Avec `AllowInternal`, le Hub
le garde pour les détenteurs de `disclosures.read`, et ne le partage jamais ni ne l'envoie à
un webhook. Sans contrôle d'accès, un rapport interne serait ouvert à quiconque atteint le Hub,
donc le Hub y refuse le réglage. Désactivé, l'import répond `422 internal_refused`.

**Le signataire attendu.** `ExpectedIdentity` et `ExpectedIssuer` sont l'identité et
l'émetteur qu'un lecteur passe à `perf-sentinel verify-hash`. Le Hub les transmet à
`disclose-pdf`, qui les imprime dans la commande de vérification du PDF, et le lanceur les
imprime dans la sienne. Le Hub ne vérifie jamais une signature.

**Webhooks.** `Name` compte de 1 à 64 lettres ASCII, chiffres, `.`, `_` ou `-`, est unique,
et c'est tout ce que le Hub affiche ou journalise d'un webhook. `Url` est une URL `https`
absolue, ou `http` vers une adresse de bouclage, sans identifiants ni fragment, et n'est
jamais stockée ni affichée, puisque l'URL d'un webhook de messagerie porte son propre secret.
`Secret` compte au moins 32 caractères sans caractère de contrôle, la clé HMAC que vérifie le
destinataire. `Confidentiality` vaut `public`, la seule valeur acceptée : un rapport interne
ne quitte jamais le Hub. `IncludeShareLink` ajoute un lien de partage à chaque événement
`published`, valable `ShareLinkDays`, de 1 à 30, 7 par défaut, et exige
`Hub:Disclosures:PublicUrl`, puisque le lien doit nommer le Hub. Le corps et les relances sont
dans [API-FR.md](API-FR.md#webhooks).

Sous Helm le bloc est `hub.disclosures` : `importSecretName` et `importSecretKey` nomment le
Secret qui tient la clé d'import, et le chart n'écrit le reste de la section qu'une fois
celui-ci posé. `allowInternal`, `expectedIdentity`, `expectedIssuer`, `shareLinkDays` et
`publicUrl` suivent les réglages ci-dessus. Un webhook vaut `{ name, secretName, urlKey,
secretKey, includeShareLink, shareLinkDays }` : son URL et son secret viennent tous deux de ce
Secret.

## Rapports de récap

Le récap d'une période close peut être figé en rapport stocké, servi en HTML autonome dans une
version de pilotage et une version technique, et livré par webhook signé et par e-mail. Rien ici
n'est actif par défaut : un Hub sans `Hub:Recaps:Subscriptions` ne génère aucun rapport de lui-même
et n'envoie rien. Chaque règle ci-dessous est contrôlée au démarrage et son message nomme la clé.
`Hub:Recaps` porte aussi `MovementThreshold`, dépréciée et ignorée, dans le tableau des réglages plus haut.

| Réglage                      | Défaut                       | Validation                                                                                                                                     |
|------------------------------|------------------------------|------------------------------------------------------------------------------------------------------------------------------------------------|
| `Hub:Recaps:Retention`       | `365.00:00:00`               | Au moins 32 jours, pour que le rapport d'un mois survive à son mois comme dernier mois clos. La durée de conservation d'un rapport stocké et de ses livraisons |
| `Hub:Recaps:OnDemandRetention` | `30.00:00:00`              | Au moins 1 jour et au plus `Hub:Recaps:Retention`. La durée de conservation d'un rapport généré à la demande : il est figé dans le périmètre de son créateur au jour de sa création |
| `Hub:Recaps:MaxDelay`        | `06:00:00`                   | Au-dessus de zéro, au plus 7 jours. Le temps qu'un rapport attend que les registres scellent son dernier jour                                  |
| `Hub:Recaps:PublicUrl`       | `Hub:Disclosures:PublicUrl`  | Comme celle-ci : une URL HTTP(S) absolue sans chemin. L'adresse que nomme le lien technique                                                    |
| `Hub:Recaps:Webhooks[]`      | aucun                        | `{ Name, Url, Secret, Confidentiality, IncludeShareLink, ShareLinkDays }`, la forme des divulgations, voir plus bas                             |
| `Hub:Recaps:Smtp:*`          | désactivé                    | `Host`, `Port`, `StartTls`, `UserName`, `Password`, `From`, voir plus bas                                                                      |
| `Hub:Recaps:Subscriptions[]` | aucun                        | Au plus 100, voir plus bas                                                                                                                     |

**Les webhooks** suivent les règles des [webhooks de divulgation](#divulgations) : `Name`, `Url`,
`Secret` et `Confidentiality` ont le même sens, et la signature est la même. `IncludeShareLink` et
`ShareLinkDays` ne valent que pour les divulgations, et le Hub refuse un webhook de récap qui
pose `IncludeShareLink`. Un webhook de récap ne porte que l'instantané de pilotage.

**Le relais SMTP.** `Host` active l'e-mail, et avec lui `From`, qui est obligatoire. Le Hub remet
chaque message à ce relais et ne cherche jamais le serveur de messagerie d'un destinataire, donc il
n'a besoin d'aucun enregistrement DNS propre. Prenez un `From` pour lequel le relais envoie déjà,
dont le SPF et le DKIM couvrent alors le courrier du Hub. `Port` vaut 587 avec `StartTls` actif, le
défaut : le Hub parle STARTTLS, jamais TLS implicite, donc 465 est refusé. `UserName` et `Password`
vont ensemble, s'authentifient en `AUTH LOGIN`, et exigent `StartTls` sauf si le relais est sur la
boucle locale, puisqu'un mot de passe ne circule jamais en clair. Un compte Microsoft 365 ou Gmail
restreint à OAuth n'offre pas `AUTH LOGIN` : pointez plutôt le Hub vers le relais de
l'organisation. `From` est une seule adresse sans nom d'affichage. Le mot de passe passe par un
Secret (`Hub__Recaps__Smtp__Password`).

**Les abonnements.** Chacun vaut `{ Name, Cadences, Views, Environment, SourceId, Service,
Services, ExcludedServices, Grouping, Webhooks, Emails, Language, Recipients, DeliverAt, TimeZone }`. `Name` compte de 1 à 64 lettres ASCII, chiffres, `.`, `_` ou `-`,
et est unique. `Cadences` liste `day`, `week` ou `month`, chacune une fois, au moins une. `Views`
liste `pilotage`, `tech` ou les deux, chacune une fois. `Environment` et `SourceId` doivent
correspondre à une source déclarée, et un `SourceId` doit appartenir à l'`Environment` quand les
deux sont posés. `Service` et `Grouping` comptent de 1 à 256 caractères sans caractère de
contrôle. `Services`, `Service` compris, et `ExcludedServices` comptent au plus 50 noms de la
même forme. Un rapport lit les findings de `Service` et `Services` ensemble, ou, quand les deux
sont vides, de tous les services moins ceux de `ExcludedServices`, refusé à côté de l'un ou de
l'autre. Sa ligne de périmètre nomme ce qu'il garde ou laisse de côté. Un abonnement par projet, chacun avec ses services et ses destinations, est la façon
d'envoyer à chaque équipe d'une même flotte son propre récap. `Webhooks` nomme des entrées de `Hub:Recaps:Webhooks`, et `Emails` compte au plus 50
adresses distinctes sans nom d'affichage, ce qui exige `Hub:Recaps:Smtp:Host`. Un abonnement sans
destination est valide : il archive ses rapports et n'en livre aucun.

**Les langues.** `Language` vaut `en` (par défaut) ou `fr`. Les rapports figés de l'abonnement, les
phrases `plain` de son webhook et le mail de chaque adresse de `Emails` sont dans cette langue.
`Recipients` liste des `{ Address, Language }` pour une adresse qui lit son mail dans sa propre
langue, elle aussi via `Hub:Recaps:Smtp:Host` : `Address` est une adresse sans nom d'affichage, et
`Language`, `en` ou `fr`, reprend celle de l'abonnement quand elle manque. L'objet, le corps et la
page Pilotage jointe d'un mail sont dans la langue de son adresse, et son lien vers la vue
Technique porte `?lang=` quand cette langue n'est pas celle du rapport. Une adresse ne figure que
dans une liste, sans tenir compte de la casse, et `Emails` et `Recipients` comptent au plus 50
adresses à eux deux. Les clés JSON d'un webhook et ses autres valeurs restent les mêmes dans les
deux langues.

**L'heure d'envoi.** Un rapport est figé une fois sa période close, souvent la nuit, et ses
livraisons partent aussitôt. `DeliverAt`, `HH:mm` de `00:00` à `23:59`, les retient jusqu'à la
première de ces heures à partir du moment où le rapport est figé, lue dans `TimeZone` : un fuseau
IANA comme `Europe/Paris`, `UTC` en son absence, et refusé sans `DeliverAt`. Un rapport hebdomadaire
figé le lundi à 01:30 à Paris avec `DeliverAt: "09:00"` part à 09:00 ce lundi ; un rapport figé à
09:30 part à 09:00 le lendemain, pour qu'un lecteur le reçoive à l'heure qu'il attend. Une heure
qu'un changement d'heure saute avance d'une heure, et une heure que le retour à l'heure d'hiver fait
vivre deux fois part à sa première occurrence. Le rapport lui-même est rangé et lisible sur le
Hub dès qu'il est figé ; seuls ses webhooks et ses e-mails attendent, et un redémarrage entre-temps
les laisse attendre.

Sous Helm le bloc est `hub.recaps`. `retention`, `maxDelay` et `publicUrl` suivent les
réglages ci-dessus. `movementThreshold` reste accepté pour qu'un fichier de valeurs existant
valide, mais le chart ne le transmet plus au Hub. `subscriptions` transmet ses éléments tels quels,
clés en camel case : `{ name, cadences, views, environment, sourceId, service, services,
excludedServices, grouping, webhooks, emails, language, recipients, deliverAt, timeZone }`, un destinataire valant `{ address, language }`. Un webhook vaut `{ name, secretName, urlKey, secretKey }` : son URL et son
secret viennent tous deux de ce Secret. `smtp` prend `host`, `port`, `startTls`, `userName` et
`from`, et le chart ne l'écrit qu'une fois `host` posé. `passwordSecretName` et
`passwordSecretKey` nomment le Secret qui tient le mot de passe, qui arrive dans le pod en
`Hub__Recaps__Smtp__Password`. Le chart refuse un nom d'abonnement ou de webhook en double et un
abonnement qui nomme un webhook non déclaré. Le schéma refuse `emails` ou `recipients` sans `smtp.host`, un `language` autre que `en` ou
`fr`, un destinataire sans `address`, le port
465, et un `userName` sans `startTls` vers un relais hors boucle locale. Un `environment` ou un
`sourceId` faux reste au contrôle de démarrage du Hub.

## Cartes à partager

Une carte à partager est une image des chiffres que le Hub a comptés ou estimés sur une période
close, signée au nom d'une organisation. Les cartes sont désactivées par défaut.
`Hub:Cards:Organisation` les active pour les appelants qui détiennent `cards.write`, dès que le
moteur qu'exécute le Hub a `card`. Chaque règle ci-dessous est contrôlée au démarrage et son message
nomme la clé.

| Réglage                  | Défaut | Validation                                                                                                                         |
|--------------------------|--------|------------------------------------------------------------------------------------------------------------------------------------|
| `Hub:Cards:Organisation` | aucun  | 1 à 60 caractères sans caractère de contrôle ni caractère caché. Le nom qui signe chaque carte                                     |
| `Hub:Cards:Domain`       | aucun  | Exige `Organisation`. Un nom DNS en minuscules comme `example.com`, sans schéma, port ni point final. Ce que rattache la ligne DNS d'une carte |
| `Hub:Cards:Country` | aucun | `fr`, `gb` ou `us`, contrôlé même cartes désactivées. Le pays des équivalences dont part l'écran de carte et que l'API prend quand une requête n'en nomme pas ; aucun vaut France |
| `Hub:Cards:MaxConcurrentRenders` | `2` | 1 à 16, contrôlé même cartes désactivées. Combien de cartes le moteur dessine en même temps ; une de plus reçoit `503` avec `Retry-After: 5` |

Une carte se vérifie sans le domaine. Avec lui, la ligne DNS de la carte nomme un enregistrement
sous ce domaine, que l'organisation publie pour y rattacher ses cartes. Les deux valeurs sont
rognées à la liaison.

Un rendu occupe un processus du moteur, une image de 1080 sur 1350 et son encodeur jusqu'à 45
secondes, et une vérification de rattachement ajoute jusqu'à 20 secondes de vérification en ligne.
Augmentez `MaxConcurrentRenders` sur un hôte qui a du CPU et de la mémoire en réserve quand l'écran
des cartes fait souvent attendre son tour.

Sous Helm le bloc est `hub.cards`, avec `organisation`, `domain` et `maxConcurrentRenders`. Le chart n'écrit la section
qu'une fois `organisation` posé, et son schéma refuse un `domain` qui n'est pas un nom DNS en
minuscules.

## Lien Jira

Les actions du récap peuvent suivre un ticket Jira, sur Jira Cloud ou sur Jira Data Center 8.14 ou
plus récent. Le lien est désactivé par défaut : sans section `Hub:Jira`, le Hub ne tient aucun
client Jira, n'appelle jamais Jira, et chaque route et chaque écran répondent comme avant. Avec
elle, "Prendre" et "Affecter" ouvrent un ticket dans le projet du service du finding, une action
liée suit le statut du ticket, et le Hub commente sur le ticket le verdict du moteur. Un ticket
n'est créé que par le clic de quelqu'un, jamais par un récap, une détection ou un verdict, et le
Hub ne déplace, ne ferme ni ne rouvre jamais un ticket. Chaque règle ci-dessous est contrôlée au
démarrage et son message nomme la clé.

| Réglage                   | Défaut          | Validation                                                                                                                                                                                                   |
|---------------------------|-----------------|--------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|
| `Hub:Jira:Flavor`         | aucun           | Obligatoire. `Cloud` ou `DataCenter`, jamais détecté                                                                                                                                                         |
| `Hub:Jira:BaseUrl`        | aucun           | Obligatoire, dans tous les modes. Une URL HTTP(S) absolue sans identifiants, requête ni fragment. Le site, comme `https://example.atlassian.net`, ou sur Data Center la racine d'installation avec son chemin de contexte. Construit les liens des tickets, `{BaseUrl}/browse/{key}` |
| `Hub:Jira:CloudId`        | aucun           | Cloud seulement, refusé sur Data Center. 1 à 64 lettres, chiffres ou `-`. Envoie chaque appel par `https://api.atlassian.com/ex/jira/{CloudId}/` au lieu de `BaseUrl`                                          |
| `Hub:Jira:User`           | aucun           | Obligatoire sur Cloud, refusé sur Data Center. L'e-mail du compte. Sans `CloudId`, le jeton est envoyé avec lui en identifiants Basic                                                                        |
| `Hub:Jira:Token`          | aucun           | Obligatoire, par un Secret (`Hub__Jira__Token`). Rogné au chargement. Envoyé en Bearer sur Data Center et, avec un `CloudId`, sur Cloud                                                                       |
| `Hub:Jira:DefaultProject` | aucun           | Une clé de projet Jira, `^[A-Z][A-Z0-9_]{0,19}$`. Le projet d'un service sans route                                                                                                                          |
| `Hub:Jira:IssueType`      | `Task`          | Le type de chaque ticket                                                                                                                                                                                     |
| `Hub:Jira:Labels`         | `perf-sentinel` | Les étiquettes de chaque ticket. Vide garde le défaut, et une liste le remplace                                                                                                                              |
| `Hub:Jira:ExtraFields`    | aucun           | Un objet JSON copié tel quel dans les `fields` de chaque ticket, comme `{"customfield_10100": "value"}`. Jamais `project`, `issuetype`, `summary`, `description`, `labels` ni `assignee`, que le Hub remplit. Vide se lit comme absent |
| `Hub:Jira:Projects`       | aucun           | Par clé de projet, `{ IssueType, Labels, ExtraFields }`. Un champ qu'un projet pose remplace le défaut ci-dessus pour ce projet, les autres le gardent                                                       |
| `Hub:Jira:PollInterval`   | `00:05:00`      | 1 minute à 1 heure                                                                                                                                                                                           |
| `Hub:Jira:GraceDays`      | `2`             | 0 à 14. Les jours après le passage d'un ticket à terminé avant que le verdict du moteur ne compte                                                                                                            |
| `Hub:Jira:Language`       | `en`            | `en` ou `fr`. La langue des tickets et des commentaires, puisque le Hub n'a pas de langue globale                                                                                                            |

**Désactivé veut dire absent.** Toute clé `Hub:Jira`, même vide, active le lien et le tient aux
règles ci-dessus : un `Flavor` vide arrête le Hub au démarrage au lieu de laisser Jira désactivé.
Pour désactiver le lien, retirez les clés.

**Où partent les appels.** `BaseUrl` est obligatoire même avec un `CloudId` : les appels passent
alors par la passerelle, mais le lien sur lequel une personne clique reste `{BaseUrl}/browse/{key}`.
Ce sont les seules destinations, le Hub ne suit aucune redirection, et chaque appel est borné par
`Hub:HttpTimeout`. Un Data Center derrière une CA privée est approuvé comme une source, voir
[Une source https avec une CA privée](#une-source-https-avec-une-ca-privée).

**Le compte.** Sur Cloud, un compte de service est le choix du moindre privilège. Il ne détient que
des jetons d'API à portée, et ceux-ci ne fonctionnent pas sur l'adresse du site elle-même : posez
`CloudId` à l'identifiant cloud de votre site. Le jeton d'API classique d'une personne fonctionne
par `BaseUrl` sans `CloudId`, mais il porte tous les droits de cette personne. Un jeton d'API Cloud
expire au bout d'un an au plus, voir [OPERATIONS-FR.md](OPERATIONS-FR.md#lien-jira). Sur Data
Center, le Hub prend un jeton d'accès personnel, envoyé en Bearer, et aucun mot de passe. Quel que
soit le compte, il doit pouvoir parcourir, créer des tickets, commenter, affecter et lier sur chaque
projet où un ticket peut s'ouvrir : celui par défaut, ceux des routes et ceux de `Projects`.

**Le projet d'un ticket.** C'est, dans l'ordre, celui que la personne saisit dans la boîte de
dialogue, celui routé vers le service du finding, puis `DefaultProject`. Sans aucun des trois, le
Hub répond `400` et ne crée rien. Un service se route vers un projet depuis l'écran du récap, à
côté du nom du service, par qui détient `labels.write`, ou avec `PUT /api/jira/routes`, voir
[API-FR.md](API-FR.md#le-lien-jira).

**Un projet qui exige des champs personnalisés.** Un projet qui refuse un ticket sans ses propres
champs obligatoires répond `422`, `jira_rejected`, avec l'explication de Jira. Donnez ces champs
dans `ExtraFields`, pour le projet dans `Projects` quand ils diffèrent d'un projet à l'autre, ou
ouvrez le ticket à la main et rattachez-le avec "Lier à Jira". Le Hub ne connaît pas le type d'un
champ : il envoie la valeur telle que vous l'avez écrite et le refus de Jira est ce que vous lisez.

```
Hub__Jira__Flavor=Cloud
Hub__Jira__BaseUrl=https://example.atlassian.net
Hub__Jira__User=robot@example.com
Hub__Jira__DefaultProject=OPS
Hub__Jira__Projects__SHOP__IssueType=Bug
Hub__Jira__Projects__SHOP__ExtraFields={"customfield_10100":"team-a"}
```

Le jeton est la seule valeur qui ne va jamais dans un fichier : `Hub__Jira__Token` vient d'un Secret.
Le Hub ne journalise pas sa configuration, et l'explication qu'un refus de Jira donne est nettoyée
du jeton, de tout en-tête et de toute URL avant d'atteindre un journal, une réponse d'API ou un
écran.

**Le fichier de référence.** Le bloc `Jira` de
[`examples/appsettings.reference.json`](../../examples/appsettings.reference.json) est un exemple,
cité parmi les clés qui ne portent pas le défaut en tête de ce fichier. Copié entièrement, il
arrête le Hub au démarrage, puisque son `Token` est à null. Prenez les clés dont vous avez besoin
et fournissez le jeton par l'environnement.

Sous Helm le bloc est `hub.jira`, désactivé tant que `enabled` vaut `false`, et le chart n'écrit
alors aucune variable `Hub__Jira__`. Avec `enabled` posé, il prend `flavor`, `baseUrl`, `user`
(Cloud), `cloudId`, `defaultProject`, `issueType`, `labels`, `extraFields`, `projects`,
`pollInterval`, `graceDays` et `language`. `extraFields`, seul et dans un projet, est une table que
le chart écrit en objet JSON, et `projects` est une table d'une clé de projet vers
`{ issueType, labels, extraFields }`. Chaque valeur arrive dans le pod comme variable
d'environnement `Hub__Jira__...`, et une clé laissée vide ou non posée n'est pas transmise, donc le
Hub garde son propre défaut. Le jeton n'est jamais dans les valeurs : `tokenSecretName` et
`tokenSecretKey` nomment le Secret qui le tient, qui arrive dans le pod en `Hub__Jira__Token`,
comme le mot de passe SMTP. Le schéma refuse `enabled` sans `flavor`, sans `baseUrl` ni les deux
clés du jeton, un `flavor` Cloud sans `user`, un `user` ou un `cloudId` sur Data Center, une clé de
projet avec un double tiret bas ou un tiret bas final, qu'un nom de variable d'environnement ne peut
pas porter, un `language` autre que `en` ou `fr`, et `graceDays` hors de 0 à 14. Le contrôle de
démarrage du Hub lit le reste. Le pod ne redémarre pas quand seul le Secret change : après avoir
renouvelé le jeton, redémarrez-le, voir [OPERATIONS-FR.md](OPERATIONS-FR.md#lien-jira).

## Ce qu'est une source, et ce qui est mesuré

La liste est de la configuration, jamais une découverte. Rien n'est détecté
automatiquement, le lanceur ne peut pas ajouter de source, et le Hub refuse de démarrer
sans aucune.

Cela coupe chaque ligne de l'écran de flotte en deux. `Id`, `Name`, `Environment`, `Kind`,
`BaseUrl`, `PublicUrl` et `RetentionHours` sont déclarés : repris de ce fichier tels quels et jamais
confrontés à quoi que ce soit. `reachable`, `last_success`, `unreachable_since`,
`producer_version` et `last_error` sont observés, écrits par le poll. Un contour en
pointillé marque la moitié déclarée dans le lanceur, et c'est pourquoi un déploiement mal
configuré peut étiqueter de la production en staging sans que rien ne le contredise.

Seul un daemon est interrogé. Son `api/status` fournit `producer_version`, et son
`api/findings` est le filet derrière le push.

Où cela se déclare : `Hub:Sources` dans `appsettings.json`, les variables d'environnement
`Hub__Sources__N__*`, ou `sources[]` dans les valeurs Helm. Les trois sont le même
réglage, et `Kind` décide dans quelle moitié de l'écran une ligne atterrit.

```yaml
sources:
  - id: checkout-prod
    name: Checkout production
    environment: production
    kind: daemon
    baseUrl: http://perf-sentinel.observability:4318
    importSecretName: hub-import-keys    # le secret de push, jamais en clair
    importSecretKey: checkout-prod
    ackHeaderName: X-API-Key             # optionnel, laisse le Hub relayer les acquittements vers ce daemon
    ackSecretName: hub-ack-keys          # le [daemon.ack] api_key du daemon, jamais en clair
    ackSecretKey: checkout-prod
  - id: victoria-eu
    name: Victoria Traces EU
    environment: staging
    kind: jaeger_query                   # Victoria Traces parle l'API de requêtage Jaeger
    baseUrl: http://victoria-traces.observability:10428
    retentionHours: 72
```

La même paire en variables d'environnement, un indice par source :

```bash
Hub__Sources__0__Id=checkout-prod
Hub__Sources__0__Kind=daemon
Hub__Sources__0__BaseUrl=http://perf-sentinel.observability:4318
Hub__Sources__0__AckHeaderName=X-API-Key
Hub__Sources__0__AckHeaderValue="$ACK_API_KEY"   # depuis votre coffre à secrets, jamais en clair
Hub__Sources__1__Id=victoria-eu
Hub__Sources__1__Kind=jaeger_query
Hub__Sources__1__BaseUrl=http://victoria-traces.observability:10428
Hub__Sources__1__RetentionHours=72
```

Un backend de traces n'est jamais contacté tant que personne ne lance d'analyse : aucune
route du Hub ne lit un Tempo. Le Hub ne fait que lancer le moteur contre lui, avec la
sous-commande qu'implique son type, `tempo` pour `tempo` et `jaeger-query` sinon. C'est
pourquoi une telle source n'affiche ni version de producteur ni dernier succès, et ce
n'est pas un défaut.

## Où le Hub se connecte

Chaque requête sortante va vers un `Sources[].BaseUrl` configuré, avec une exception active par défaut. Une
fois par jour, le Hub demande à l'API des releases GitHub la version publiée la plus
récente du moteur et de lui-même, pour que la pastille de version puisse dire que ce que
vous faites tourner n'est plus le plus récent. C'est un GET non authentifié, qui ne porte
aucun identifiant de votre déploiement.

Pour un déploiement sans sortie réseau, réglez `Hub:UpdateCheck:Enabled` à `false`. La
pastille n'affiche alors rien plutôt que d'affirmer que vous êtes à jour, ce qu'elle
affiche aussi quand la requête échoue.

Les rapports de récap ajoutent deux destinations, toutes deux déclarées par vous et inactives
tant que vous ne les déclarez pas : chaque `Hub:Recaps:Webhooks[].Url` reçoit l'événement signé du
rapport, et `Hub:Recaps:Smtp:Host` reçoit chaque e-mail. Le Hub n'atteint aucun autre serveur de
messagerie.

Le lien Jira ajoute une destination, déclarée par vous et inactive tant que vous ne la déclarez pas :
`Hub:Jira:BaseUrl`, ou, sur Cloud avec un `Hub:Jira:CloudId`,
`https://api.atlassian.com/ex/jira/{CloudId}/`. Le Hub n'atteint aucune autre adresse pour cela, et
ne suit aucune redirection.

Les cartes à partager n'atteignent le réseau que quand quelqu'un appuie sur « Vérifier le rattachement »
(`POST /api/cards/attachment`) : le moteur demande à `https://cloudflare-dns.com/dns-query` l'enregistrement TXT
sous `_perf-sentinel.<domain>`, puis lit `https://<domain>/.well-known/perf-sentinel-key`, où `<domain>` est le
`Hub:Cards:Domain` que vous avez posé, jamais une valeur de la requête. Dessiner, télécharger et gérer la clé
n'atteignent rien.

## Une source https avec une CA privée

Le Hub valide le certificat d'une source contre le magasin de confiance du conteneur. Un
daemon en cluster portant un certificat auto-signé ou émis en interne est refusé avec
`PartialChain` tant que sa CA n'y est pas.

L'image d'exécution est chiselée et n'a pas de shell, donc `update-ca-certificates` n'y
est pas exécutable. Pointez plutôt `SSL_CERT_FILE` vers un bundle monté depuis une
ConfigMap :

```yaml
env:
  - name: SSL_CERT_FILE
    value: /etc/perf-sentinel-hub/certs/bundle.crt
```

Le bundle doit être les racines publiques et votre CA concaténées, dans cet ordre, et non
la CA seule. La variable remplace le fichier par défaut au lieu de s'y ajouter, et un Hub
qui ne fait confiance qu'à votre CA ne peut rien joindre sur l'internet public.

Vérifié contre l'exécution sur laquelle cette image est bâtie : sans la variable le
certificat privé est refusé et le TLS public fonctionne, avec le bundle concaténé les deux
fonctionnent.

Le moteur d'analyse que démarre le lanceur hérite de cette variable. Depuis perf-sentinel
0.25.5, il fait confiance aux certificats de `SSL_CERT_FILE` en plus de ses propres racines
embarquées, donc le même bundle permet au lanceur d'analyser une source Tempo ou Jaeger
servie avec un certificat privé. Le moteur lit aussi `HTTPS_PROXY`, `ALL_PROXY` et
`NO_PROXY` pour ses appels `https://` : un Hub qui porte `HTTPS_PROXY` les fait passer par
ce proxy, donc une source `https://` du cluster doit figurer dans `NO_PROXY`.
