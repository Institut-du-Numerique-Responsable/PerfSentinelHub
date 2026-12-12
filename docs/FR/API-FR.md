# API HTTP

Quatre surfaces, et elles ne se recouvrent pas. Un daemon pousse vers l'API d'import. Un
greffon d'IDE ou un job de CI lit l'API de lecture. Le navigateur utilise l'API d'analyse et
le relais d'acquittement, lit `/api/incidents` pour son écran d'incidents, et ne lit
`/api/findings` que sur la page d'acquittement, par signature, une fois sans fenêtre et une
fois sur les 7 derniers jours pour le volume de détections. Les divulgations périodiques se
tiennent à part des quatre : une tâche planifiée les publie sur une route qui leur est propre,
et le lanceur, un lien de partage ou un webhook les transmet, voir
[Divulgations](#divulgations).

## API d'import

`POST /api/import/findings?source_id=<id>` accepte l'enveloppe du daemon
`{"producer_version":"…","findings":[…]}` avec `X-API-Key`. Une requête porte de 1 à 100
findings et 2 Mio au plus. La réponse n'est envoyée qu'une fois l'upsert idempotent par
signature commité. Un corps qui répète un nom de propriété dans un même objet est un `400`,
car le Hub lit un finding avec deux parseurs qui en garderaient des copies différentes.

`POST /api/import/incidents?source_id=<id>` accepte les incidents d'un daemon, poussés par
perf-sentinel 0.29.0 et suivants à côté de ses findings : `{"producer_version":"…","incidents":[…]}`,
chaque incident sous la forme que sert `GET /api/incidents` sur le daemon. Il prend la même clé, la
même porte à quatre places et la même attente d'écriture de cinq secondes, au plus 10 incidents et
4 Mio par requête, puisqu'un incident porte jusqu'à mille findings gelés. Un incident poussé est
fusionné comme un incident lu : la copie qui porte le plus de findings gelés l'emporte et une fin
est gardée une fois vue, donc push et poll convergent dans n'importe quel ordre. Les refus se
comptent sur `perf_sentinel_hub_incident_import_rejected_total`.

`POST /api/import/correlations?source_id=<id>` accepte les épisodes de corrélation qu'un daemon en
perf-sentinel 0.30.0 ou suivant pousse quand `[daemon.correlation]` est actif à côté de
`[daemon.hub_export]` : `{"producer_version":"…","episodes":[…]}`, chaque épisode étant une période
pendant laquelle une paire de findings n'a pas cessé de se suivre. Il prend la même clé, la même
porte à quatre places et la même attente d'écriture de cinq secondes, de 1 à 100 épisodes et 1 Mio
au plus par requête. Chaque épisode est vérifié seul : un `id` et une `pair_key` de 32 caractères
hexadécimaux, un type de finding connu des deux côtés, un `started_at_ms` au plus égal à
`last_seen_ms`, un `ended_at_ms` absent ou au moins égal au début, des confiances entre 0 et 1, un
`gap_ms` positif, des nombres de co-occurrences d'au moins 0, et des identifiants de trace d'exemple
de 64 caractères au plus quand ils sont présents. Les cinq champs de lift et de q-value (voir
Corrélations plus bas) sont facultatifs, et un champ présent doit être un lift d'au moins 0, une
q-value entre 0 et 1, ou un booléen. Un épisode invalide est compté dans `rejected` pendant que les autres sont enregistrés, et un lot sans
aucun épisode valide est un `400`. Les copies d'un même épisode fusionnent dans n'importe quel
ordre : le début le plus ancien, le `last_seen_ms` le plus récent, les pics les plus hauts et le
`min_q_value` le plus bas l'emportent, un chiffre absent ne remplace jamais un pic ou un minimum
connu, les valeurs glissantes viennent de la copie la plus récente, et une fin est gardée une fois
vue. Les refus se comptent sur `perf_sentinel_hub_correlation_import_rejected_total`.

`POST /api/import/detections?source_id=<id>` accepte le registre de détections qu'un daemon en
perf-sentinel 0.37.0 ou suivant pousse à côté de ses findings, une page sous la forme que sert
`GET /api/detections` sur le daemon : `ledger_id`, `counts` et `days`. Il prend la même clé, la
même porte à quatre places et la même attente d'écriture de cinq secondes, et 8 Mio au plus par
requête. La page est vérifiée en entier, avec les bornes qu'applique le poll : un `ledger_id` GUID,
des jours de 400 avant le jour du Hub à 2 après, des signatures de 1 024 caractères au plus sans
caractère de contrôle, des entiers de 0 à 2^53, un taux d'échantillonnage de 0 à 1. Une valeur
hors bornes est un `400`, et plus de 5 000 lignes de comptes ou de 31 jours un `413`. Une page sans
ligne de compte est acceptée, puisque le daemon scelle un jour en poussant son objet jour seul. Un
jour poussé `sealed` reste scellé, et chaque valeur fusionne par son maximum, un taux
d'échantillonnage par son minimum, donc un push, un poll et un renvoi aboutissent aux mêmes lignes
dans n'importe quel ordre. Le push n'écrit ni l'accessibilité ni l'heure du dernier push de
findings de la source. Chaque objet jour peut aussi porter `avoidable_gco2` et `avoidable_gco2_low`
(grammes de CO2eq, de 0 à 2^53), `avoidable_io_ops` et `total_io_ops` (entiers), qu'envoie ensemble
un daemon qui calcule le carbone. Ils fusionnent par maximum, une valeur absente n'abaissant
jamais une valeur stockée, et sont absents des moteurs antérieurs à la version du récapitulatif.
Depuis la version de la carte, une ligne de compte peut porter `below_threshold_passes` (un
entier), les passages sous le seuil d'une signature que le Hub demande au daemon de surveiller, et
une telle ligne peut porter `detections: 0`, qu'aucune lecture ne compte comme une détection. Un
objet jour peut porter `thresholds`, un objet aux clés entières `slow_query_threshold_ms`,
`slow_http_threshold_ms`, `max_fanout`, `chatty_threshold`, `pool_saturation_threshold` et
`serialized_min_calls`, les seuils que le daemon a appliqués ce jour-là ; une clé que le Hub ne
connaît pas est ignorée. Les deux sont facultatifs et fusionnent par maximum, une valeur absente
n'abaissant jamais une valeur stockée. Depuis perf-sentinel 0.51.0, un objet jour peut aussi
porter `avoidable_gco2_high` (la borne haute en grammes de CO2eq, de 0 à 2^53), `energy_models`
(16 libellés au plus, au format `[a-z0-9_.+-]{1,64}`), `traces_analyzed` (un entier) et
`traces_by_service` (un objet de 1 025 services au plus, chaque nom de 256 caractères au plus sans
caractère de contrôle, associé au nombre entier de traces où il apparaît), et `thresholds` les
clés entières `n_plus_one_threshold` et `n_plus_one_window_ms`. La borne haute, les traces
analysées, les traces de chaque service et les deux seuils fusionnent par maximum, une valeur
absente n'abaissant jamais une valeur stockée ; la liste de modèles d'énergie la plus longue
l'emporte, puisque le moteur ne retire jamais un modèle d'un jour en cours. La longueur est celle
du texte joint par des virgules, et de deux listes de même longueur l'emporte celle qui se classe
la dernière octet par octet : la fusion ne dépend pas de l'ordre d'arrivée des pages. Ils sont
absents des moteurs antérieurs à 0.51.0. Les refus se comptent sur
`perf_sentinel_hub_detection_import_rejected_total`.

Une page enregistrée répond `{"accepted":…,"rejected":0,"watch":[…]}`, `accepted` étant le nombre
de lignes de comptes. `watch` liste les signatures dont le Hub demande à ce daemon de compter les
passages sous le seuil : celles dont l'action est `done`, dont le type (le préfixe de la signature
avant le premier `:`) est `slow_sql`, `slow_http`, `slow_messaging`, `excessive_fanout`,
`chatty_service`, `pool_saturation` ou `serialized_calls`, que cette source a détectées au moins
une fois, et que cette source n'a pas encore confirmées corrigées. Un jour confirme une fois scellé
après le jour où l'action est passée à done, avec des passages sous le seuil et aucune détection de
la signature à cette source, quel que soit son registre. Les plus récemment passées à done viennent
en premier, 10 000 au plus. La liste est toujours envoyée, `[]` quand elle est vide, donc le daemon
remplace la sienne à chaque réponse. Seul un push la reçoit : un daemon interrogé par le poll ne la
reçoit jamais.

Un daemon qui sait découper le registre par regroupement envoie une page avec
`"split": "grouping"`, chaque ligne de comptes portant alors un `grouping` (une chaîne vide est le
regroupement sans nom), à `POST /api/import/detections/by-grouping`, avec la même clé, la même
porte, les mêmes bornes et la même réponse. Cette route répond `400` à une page non découpée, et
`/api/import/detections` répond `400` à une page découpée ; un daemon retombe sur l'ancienne route
quand la nouvelle répond `404` ou `405`. Le poll demande `GET /api/detections?split=grouping` et
renvoie le `next_after` et le `next_after_grouping` d'une page en `after` et `after_grouping` ; la
page d'un daemon plus ancien n'a pas de `split` et est stockée non découpée. Un registre n'est
stocké que sous une forme, fixée par la première page qui lui apporte des comptes ou un découpage :
une fois ses comptes stockés non découpés, le poll le demande sans `split` et une page découpée ne
lui ajoute aucun compte, et une fois qu'il est découpé, une page non découpée n'en ajoute aucun.
Une telle page fusionne quand même ses lignes de jours, sans les sceller, un push retire ses lignes
de `accepted` (sans les mettre dans `rejected`) et est journalisé en avertissement avec sa source et
son registre, et un passage de poll s'y arrête sans sceller : le passage suivant lit le registre
sous sa propre forme et apporte ces comptes. Un registre stocké non découpé avant la mise à jour du
Hub le reste donc jusqu'au redémarrage de son daemon, et le registre suivant est découpé dès sa
première page. Les deux routes d'import ajoutent `ledger_form` à leur réponse, `"split"` ou
`"unsplit"`, la forme sous laquelle le registre est stocké après la requête, absente tant qu'aucune
page ne l'a fixée. Un daemon dont la page est arrivée sous l'autre forme pousse sous celle-ci à
partir de là et renvoie en entier les jours qu'il conserve, donc une réponse perdue après que le
Hub a stocké une page ne peut pas le laisser pousser des comptes que le Hub écarte.

Quatre imports tournent à la fois, ce qui borne la mémoire des requêtes indépendamment du
nombre de daemons, et une source en tient au plus un : un second import d'une source dont le
premier tourne encore, de quelque type qu'il soit, reçoit `503 Retry-After: 1`. Un corps qui
arrive encore au bout de 60 secondes est coupé par un `408`, pour qu'un envoi au compte-gouttes
rende sa place. Les écritures sont sérialisées face aux chemins de poll et de
rétention. Un import qui ne peut pas prendre le verrou d'écriture en cinq secondes reçoit
`503 Retry-After: 1`, et les exportateurs des daemons conservent puis rejouent leurs lots
fusionnés. La rétention purge par tranches bornées, pour qu'une purge longue ne rejette
pas les imports pendant toute sa durée. Toute autre écriture faite par une requête (publication,
lien de partage, clé de carte) attend les mêmes cinq secondes, puis répond `503 Retry-After: 1`
sans corps, sans rien écrire. Un rapport figé fait exception : il attend le verrou aussi longtemps
qu'il le faut, car abandonner jetterait un calcul qui peut durer plusieurs minutes.

Un push met à jour les findings, les incidents, les registres de détections et les
observations par source, rien d'autre. Il n'efface jamais le `unreachable_since_ms` du
chemin de poll. Une source que le Hub ne peut pas joindre continue de rapporter
`unreachable_since` alors que son daemon pousse avec succès, et c'est juste : la
joignabilité est un fait sur la route du Hub vers le daemon, qu'un push n'exerce pas.

## API de lecture

| Endpoint                             | Renvoie                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                 |
|--------------------------------------|-------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|
| `GET /api/status`                    | La version du Hub, celle du moteur qu'il lancerait (`engine_version`, null quand aucun n'est configuré), et ce que coûte un run : workers, profondeur de file, plafond de traces, timeout, rétention de rapport, et dans `limits` le plafond mémoire du moteur (`engine_memory_limit_mib`, 0 quand il est désactivé) avec la lecture ou non de ce plafond par ce moteur (`engine_memory_limit_supported`). `disclosures: true` seulement tant que les divulgations sont actives et que l'appelant les lit. `cards` : `true` quand l'appelant peut faire des cartes, `false` quand le moteur n'a pas de sous-commande `card`, absent tant que les cartes sont désactivées ou que l'appelant n'a `cards.write` nulle part. Avec `Hub:Jira` seulement, `jira` et `email`, voir [Le lien Jira](#le-lien-jira) |
| `GET /api/sources`                   | Chaque source configurée avec son kind et son dernier état de collecte connu                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                            |
| `GET /api/findings`                  | Les findings, filtrés par `service`, `finding_type`, `severity`, `status`, `signature`, `grouping`, `environment`, `source_id`, `from`, `to`, `offset`, `limit`, `include_acked`                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                        |
| `GET /api/findings/{traceId}`        | Les findings d'une trace d'exemple, resserrés par `environment` et `source_id` comme une liste                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                          |
| `GET /api/sources/{sourceId}/daemon` | Les réglages appliqués d'un daemon et son propre compte rendu. Voir plus bas                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                            |
| `GET /api/incidents`                 | Les incidents enregistrés par les daemons interrogés, du plus récent au plus ancien, filtrés par `service`, `kind`, `namespace`, `environment`, `source_id`, `from`, `to`, `offset`, `limit`. Sans leurs findings, voir plus bas                                                                                                                                                                                                                                                                                                                                                                                                                                                                                        |
| `GET /api/incidents/{id}`            | Un incident entier, findings figés compris                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                              |
| `POST /api/incidents/refresh`        | Lit maintenant l'anneau d'incidents de chaque daemon, puis répond exactement comme `GET /api/incidents`. Mêmes paramètres. Voir plus bas                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                |
| `GET /api/correlations`              | Les épisodes de corrélation poussés par les daemons, du plus récent au plus ancien, filtrés par `service`, `source_id`, `environment`, `pair_key`, `from`, `to` et `active`. Voir plus bas                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                              |
| `GET /api/detectors/precision`       | Par type de finding, les findings observés dans une fenêtre aux daemons dont le Hub lit les acquittements en entier, combien sont acquittés et avec quel type, et les parts des acquittements typés, filtrés par `environment`, `source_id`, `from`, `to`. Voir [Précision des détecteurs](#précision-des-détecteurs)                                                                                                                                                                                                                                                                                                                                                                                                   |
| `GET /api/access`                    | Avec `Hub:Access:Enabled` seulement : qui est l'appelant et ce qu'il atteint, plus la configuration pour un admin. Voir [plus bas](#get-apiaccess)                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                      |
| `GET /metrics`                       | Format texte Prometheus, voir [OPERATIONS-FR.md](OPERATIONS-FR.md#métriques)                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                            |
| `GET /health/live`                   | Si le process est debout                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                |
| `GET /health/ready`                  | Positif après l'initialisation de SQLite                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                |

Sur `/api/sources`, les horodatages sont null pour une source jamais observée, ce qu'un
lecteur ne doit pas confondre avec l'epoch. `producer_version` est null pour un backend de
traces, parce qu'un backend stocke des traces et ne détecte rien.

`new_signatures_last_hour` compte les signatures qu'un daemon a vues pour la première
fois dans la dernière heure, null tant que le Hub ne l'a pas jugé : avant le premier
contrôle, cinq minutes au plus après le démarrage, et tant que tous les findings qu'il
détient datent de cette heure, comme lors d'un premier contact. `signature_rate_warning`
vaut true au-delà de `Hub:NewSignaturesPerHourWarning`, voir
[OPERATIONS-FR.md](OPERATIONS-FR.md#métriques). `last_error_code` vaut `database_full`
quand le volume du Hub lui-même est plein : le daemon a répondu et le Hub n'a pas pu
stocker ce qu'il a lu.

`acks_state` et `acks_read_ms` disent ce qu'a donné la dernière lecture des acquittements
d'un daemon et quand elle a été prise, null tous les deux quand aucune n'a eu lieu. Les
états sont ceux d'`incidents_state`, où `absent` couvre aussi un daemon antérieur à 0.24.0,
qui n'est jamais interrogé, plus `truncated` : la liste a atteint le plafond du daemon,
mille acquittements, donc sa fin peut manquer.

`ack_relay` vaut true quand le Hub détient un identifiant pour écrire des acquittements sur
ce daemon, voir [CONFIGURATION-FR.md](CONFIGURATION-FR.md#lidentifiant-dacquittement). Ni son
en-tête ni sa valeur ne sont jamais publiés.

Sur `/api/findings`, `include_acked` vaut `true` par défaut. À `false`, il ne liste un
finding que tant qu'au moins une source du périmètre le porte non acquitté, toutes les
sources comptant quand la lecture n'a pas de périmètre, voir
[Comment `include_acked` juge un finding](#comment-include_acked-juge-un-finding).
`signature` est une correspondance exacte. Le Hub la borne et laisse sa forme au daemon :
au-delà de 1 024 caractères, ou avec un caractère de contrôle, elle répond `400`. Un
`service`, `finding_type`, `severity`, `status`, `signature` ou `grouping` donné vide ou
composé seulement de blancs se lit comme absent, ce qu'un tableau de bord envoie pour son
choix "All". Les lignes suivent un ordre total, `last_seen` décroissant puis `signature`, et
`offset` en saute autant avant que `limit` ne s'applique. `offset` va de 0 à 1 000 000, et
une valeur hors de cette plage est un `400` plutôt qu'une page ramenée dans les bornes.

`grouping` est le filtre du même nom du daemon, une correspondance exacte sur la valeur de
regroupement effective d'un finding, le premier `[detection] grouping_attributes` porté par
ses spans, par défaut `k8s.namespace.name`. C'est une chaîne libre comme `service`, donc une
valeur inconnue donne une page vide. La signature ignore le regroupement, donc un même
finding peut être vu dans plusieurs namespaces alors que son enveloppe ne nomme que le
dernier : le Hub garde chaque regroupement dans lequel une source l'a remonté, et le filtre
retient n'importe lequel d'entre eux, remonté par une source du périmètre. Le push d'un
daemon fusionne une signature entre regroupements, alors que sa liste a une ligne par
regroupement, donc c'est la collecte qui enregistre chacun d'eux. Il ne restreint pas `from` et
`to` : une lecture fenêtrée liste un finding vu dans la fenêtre et vu dans ce regroupement,
pas forcément les deux à la fois.

`environment` et `source_id` donnent un périmètre à la lecture, les sources d'un
environnement ou une seule source. Ce sont des ensembles fermés, les sources configurées du
Hub, et une valeur hors de ces ensembles répond `400` plutôt qu'une page vide, parce qu'une
faute de frappe ne doit pas se lire "aucun finding". Donné vide ou composé seulement de
blancs, chacun se lit comme absent, comme les filtres ci-dessus, donc il ne répond ni `400`
ni une page vide. `environment` se résout en chaque source configurée avec lui. Donné avec
`source_id`, les deux s'intersectent, donc une source hors de l'environnement nommé ne liste
rien, la réponse d'une paire de filtres qui s'excluent. Sans l'un ni l'autre, la lecture
couvre toute la flotte, comme elle l'a toujours fait. Une réponse avec périmètre décrit ce
périmètre et non la flotte, voir
[Ce que le Hub ajoute à un finding](#ce-que-le-hub-ajoute-à-un-finding).

`from` et `to` bornent la lecture à une fenêtre d'observation, en millisecondes depuis
l'epoch, chacun facultatif et tous deux inclus. Un finding est listé quand une source du
périmètre l'a observé dans la fenêtre, ou l'y a compté (voir le volume de détections plus
bas), donc la fenêtre respecte `environment` et `source_id`. Elle choisit des lignes et ne les réécrit pas : `first_seen`, `last_seen` et
`status` décrivent toujours le finding tel qu'il est maintenant. Une valeur qui n'est pas
un entier positif ou nul sans fioriture, signe compris, répond `400`, et un `from` supérieur
à `to` aussi. Donné vide ou composé seulement de blancs, chacun se lit comme absent et
laisse son côté ouvert.

La fenêtre a la granularité du jour. Le Hub relève les jours où chaque source a observé un
finding, des jours UTC entiers sur sa propre horloge, donc une borne qui tombe dans un jour
prend ce jour entier. Avant le premier jour que le Hub a relevé pour une source, cette
source est supposée avoir porté le finding de son `first_seen` au début de ce jour, et
jusqu'à son `last_seen` quand aucun jour n'a jamais été relevé, ce qui est le cas d'une base
écrite avant que le relevé n'existe. [LIMITATIONS-FR.md](LIMITATIONS-FR.md) dit ce que
coûte cette supposition.

### La vue daemon

`GET /api/sources/{sourceId}/daemon` lit à la demande plutôt que depuis le poll. Les
réglages ne changent jamais sans un redémarrage dont le Hub n'a aucun signal, et ce sont
les jauges qui font l'intérêt de la vue.

**Un échec est une observation, pas une panne.** Une source inconnue répond `404` et un
backend de traces `400`, puisqu'il ne fait tourner aucun daemon. Un daemon qui ne répond
pas est rapporté `state: "unreachable"` avec un code d'erreur, jamais en `502` : le Hub
relaie la santé d'une source, il n'échoue pas lui-même.

**Ce qu'il relaie verbatim.** `config` est la section `[daemon]` du daemon. Elle vaut null
avec `config_unavailable_reason: "api_disabled"` quand ce daemon ne sert aucune API de
query, ce qui est une affirmation de configuration et non une panne. `detection_config`,
`scoring_config` et `energy_model` viennent de l'export du daemon, là où `/api/config` ne
les porte pas. `warnings` est le conseiller de tuning du daemon lui-même : le Hub relaie
ces phrases et n'en écrit aucune.

**Ce qu'il borne.** Un conseil au-delà de deux mille caractères est coupé avec une ellipse
visible. Tout ce qui dépasse la centaine de conseils est compté dans `warnings_dropped`
plutôt que disparu en silence. Une lecture d'export ratée est nommée dans
`hints_unavailable_reason` au lieu de se lire comme un bulletin de santé vierge.

**Ce qu'il dérive.** Deux choses. `state`, selon qu'une jauge a franchi 90 % de son
plafond, la même ligne que trace le monitor du daemon. Et `energy_source`, la provenance du
chiffre d'énergie de l'instantané, formulée comme le moteur la formule depuis la 0.26.0
(`source scaphandre_rapl on 1 of 2 services · rest modeled from I/O counts`, null quand
aucune énergie n'a été calculée). Il lit la couverture par service, jamais `energy_model`,
qui nomme la source ou le niveau d'intensité carbone et non un backend d'énergie. Depuis la
0.32.0, un chiffre d'hôtes de base de données ou de broker que le daemon compte dans ses
totaux ajoute son propre modèle (`· plus database hosts, database_specpower`), et un
chiffre resté à côté des totaux n'ajoute rien. Il porte aussi `daemon_defaults`,
`detection_defaults` et `defaults_engine_version`, pour qu'un lecteur puisse marquer ce
qu'un daemon a réellement changé. Ces défauts sont ceux du binaire que ce Hub embarque,
donc la version est nommée plutôt que supposée, et un daemon sur une autre mineure est
signalé plutôt que jugé.

**À quelle fréquence il lit.** Une ligne ouverte relit à l'intervalle que choisit son
lecteur. `?refresh=status` fait de ce tic une simple lecture de statut au lieu des trois
que prend la vue complète, l'export étant la lourde et ne tournant au plus qu'une fois par
minute. Une ligne dont la lecture a échoué relit avec cette même requête bon marché, et la
première qui répond est suivie aussitôt d'une lecture complète, de sorte qu'une ligne
laissée ouverte se rétablit d'elle-même.

Ce rythme ne peut pas affamer le daemon. Le plafond de 32 requêtes concurrentes du moteur
est cantonné à sa route d'ingestion OTLP précisément pour que `/api` et `/health` restent
réactifs, les tics de statut ne prennent aucune place de lecture au Hub, et les lectures
complètes sont bornées à deux à la fois sur des connexions mutualisées. La surface de
query du daemon est HTTP(S) seulement par conception, son port gRPC étant l'ingestion
OTLP, donc le Hub ne lui parle aucun RPC.

### Incidents

Un daemon perf-sentinel à partir de 0.20.0 avec `[daemon.incidents]` activé enregistre un
incident quand l'alerte de l'exploitant le lui poste, et gèle les findings des minutes qui
précèdent. Le Hub copie cet enregistrement à chaque poll du daemon et ne redérive rien :
les findings d'un incident sont ceux du daemon, gelés à la capture et consolidés une fois,
et le finding du Hub de même signature peut avoir évolué depuis. La copie survit à
l'anneau du daemon, qui meurt avec lui. Une copie est la capture d'un daemon, à la clé
de l'`id` de l'incident et du `source_id` ensemble : l'id hache le service, le genre et
l'horodatage de l'alerte et rien du daemon, donc deux daemons nourris de la même alerte
listent le même id et chacun garde ses propres findings gelés. De deux captures du même
incident par un même daemon la plus riche est gardée, puisqu'Alertmanager répète une
alerte active et qu'un daemon redémarré entre temps gèle une fenêtre que son anneau
n'atteint plus. Les copies expirent avec la rétention des findings, sur l'horloge du Hub
et jamais sur le `at_ms` de l'alerte.

Le poll lit l'anneau du daemon page par page sous un plafond de corps de 4 Mio. Une page
qui le dépasse est relue à la moitié de sa taille depuis le même décalage, jusqu'à un seul
incident, puisque le daemon embarque jusqu'à mille findings par incident et qu'une page
pleine d'un daemon chargé ne tient jamais alors qu'un incident seul tient toujours. Un
incident qui dépasse le plafond à lui seul est classé `response_too_large`, et une page
qui n'est pas un tableau JSON `invalid_incidents`.

Le poll lit la route avec `AuthHeaderName` et `AuthHeaderValue` de la source, donc une clé
de lecture s'écrit `AuthHeaderName=X-API-Key` avec le `[daemon] read_api_key` du daemon en
valeur. Le résultat de la lecture est `incidents_state` sur `/api/sources` : `ok`, `absent`
(un daemon antérieur à 0.20.0 répond 404 et un daemon au magasin désactivé 503, aucun des
deux n'est une panne), `unauthorized`, `error`, ou null tant qu'aucun poll n'a tourné.
Aucun de ces états ne touche la joignabilité de la source : les findings ont été collectés
au même poll, et une clé refusée ne doit pas rétrograder chaque finding rapporté par ce
daemon.

`GET /api/incidents` liste les copies du plus récent au plus ancien, une ligne par
`(id, source_id)`, sans leurs findings, qui peuvent atteindre le millier par incident et
ne sont jamais lus pour la liste. Chacune porte les champs du daemon plus `source_id`,
`source_name`, `environment`, `first_seen`, `last_seen` (horloge du Hub), `finding_count`
et `capture` : `complete` quand `oldest_finding_ms` est au plus égal à `window_from_ms`,
`partial` quand l'anneau avait déjà évincé une partie de la fenêtre, `empty` quand il ne
tenait rien. Parmi les champs du daemon, `namespace` est le label de l'alerte qu'un daemon
0.20.0 porte quand l'alerte en nommait un, relayé tel que le daemon l'a écrit et absent
sinon : une étiquette pour la lecture et le filtrage, jamais une clé.

La liste filtre sur `service`, `kind`, `namespace`, `environment` et `source_id`, et
pagine avec `offset` et `limit`. `service` et `namespace` sont des chaînes libres comparées
à l'identique, et une valeur inconnue donne une page vide. `kind`, `environment` et
`source_id` sont des ensembles fermés, les cinq genres du daemon et les sources configurées
du Hub, et une valeur hors de ces ensembles répond `400` plutôt qu'une page vide, parce
qu'une faute de frappe ne doit pas se lire "aucun incident". Chacun de ces cinq filtres,
donné vide ou composé seulement de blancs, se lit comme absent, ensembles fermés compris,
donc il ne répond ni `400` ni une page vide. `environment` se résout en chaque source
configurée avec lui. Donné avec `source_id`, les deux s'intersectent, donc une source hors
de l'environnement nommé ne liste rien, la réponse d'une paire de filtres qui s'excluent.
`from` et `to`, en millisecondes epoch, gardent les incidents dont l'étendue les recouvre,
bornes comprises : l'étendue va de `window_from_ms` à `ended_at_ms`, ou à `window_to_ms` tant que
l'alerting n'a envoyé aucune fin. Une valeur que la route ne sait pas lire répond `400`, et le panneau
d'une paire de l'écran des corrélations pagine les incidents d'un service avec `from` seul.

`GET /api/incidents/{id}` renvoie un incident entier, findings compris, la
copie la plus riche quand plusieurs sources tiennent l'id. Un finding dont `first_seen_ms`
dépasse `at_ms` n'a démarré qu'après le redémarrage. Le `saturation` du daemon
(de 0 à 1, quand il en a envoyé un) voyage dans le document relayé et sert aux règles de lien.

La lecture unitaire porte aussi `links`, écrit après `findings` et absent tant que le Hub n'a
pas évalué l'incident, ce qu'un worker en arrière-plan fait quelque temps après l'enregistrement
de la copie. Il associe la signature de chaque finding figé à `{"level", "reasons",
"rules_version"}` : `level` vaut `strong`, `medium` ou `weak`, `reasons` liste les faits qui
la justifient sous la forme `{"code"}` plus, quand la raison les a, `ratio`, `k`, `n`,
`usual_share` et `value` (un champ sans valeur est omis), et `rules_version` est la version
des règles qui l'ont calculé, 6 aujourd'hui. Chaque incident
évalué par une version antérieure est évalué de nouveau une fois : tous les liens se lisent en
version 6. La raison `intensity_unknown` vaut aussi quand une ligne figée du finding n'a pas de
`seen_count`, ou en a un qui n'est pas un entier positif : les règles d'avant la version 6 le
comptaient pour 1. Le finding ne pèse alors dans aucun des deux totaux, et `LIMITATIONS-FR.md`
dit ce que compare une intensité. Une raison `recurrence` compte les incidents de toutes les sources
de l'environnement de l'incident : ses `k`, `n` et `usual_share` sont donc omis pour un
appelant dont l'accès ne tient pas chacune de ces sources entière (un motif de service ou
d'attribut ne suffit pas), le code reste. La liste ne porte jamais `links`, et un champ `links`
du document propre à un daemon n'est pas relayé. Comme `/api/findings`, la liste et la lecture
unitaire répondent toutes deux à quiconque atteint le port du Hub :
la clé de lecture d'un daemon protège le daemon, et le Hub réexpose les findings gelés
derrière ce qui protège le Hub.

`POST /api/incidents/refresh` lit la flotte à la demande, comme le fait la vue daemon, et
l'écran des incidents l'appelle à chaque ouverture. Le poll est le plancher plutôt que
l'unique chemin : un exploitant alerté d'un OOM kill ouvre l'écran dans la minute et
`Hub:PollInterval` vaut une heure, donc un écran nourri du seul poll n'afficherait rien
jusqu'au suivant. Un POST parce que la route écrit dans le magasin, et parce qu'un GET
serait mis en cache et préchargé, ce qu'une lecture de flotte ne doit jamais être. Elle
s'étale sur chaque source de kind `daemon`, bornée par `Hub:MaxConcurrentPolls` exactement
comme le worker de poll, et répond le même corps que `GET /api/incidents` avec les mêmes
paramètres, validés à l'identique, de sorte qu'un écran n'a besoin que d'un aller-retour.
Les filtres resserrent la réponse, jamais la lecture : l'éventail couvre toute la flotte
quoi que demande la requête. Elle partage l'isolation des pannes du poll : un 401, un
404, un 503 ou une page trop grosse classe son propre `incidents_state` et ne touche jamais
la joignabilité de la source, et un daemon qui refuse ne coûte rien aux autres. Comme un
acquittement, un rafraîchissement vient de la page du Hub ou d'aucun navigateur : un
`Sec-Fetch-Site` autre que `same-origin` vaut un `403` et un type de contenu qui n'est pas
JSON un `415`, donc le lanceur le poste sans corps avec `Content-Type: application/json`.

Ce qu'elle garantit aux daemons : une source dont la dernière lecture a moins de dix
secondes est sautée et sa copie stockée est servie à la place, pour qu'une boucle de
rechargement, ou cinq personnes devant le même écran, ne puissent pas prendre la flotte
d'assaut. Ce plancher est une constante et non un réglage, parce qu'il protège les daemons
de ce Hub plutôt qu'il n'exprime une préférence. Une seconde garantie le précède, une
barrière de deux rafraîchissements simultanés, qui répond `503` avec `Retry-After: 1`
au-delà, chaque rafraîchissement tamponnant une page par daemon sous le plafond de corps
de 4 Mio. `incidents_read_ms` sur `/api/sources` porte la date de chaque copie, null aux
côtés d'un `incidents_state` null quand aucune n'a jamais été prise : sans elle, une flotte
calme et une copie périmée se lisent pareil.

### Corrélations

Un daemon perf-sentinel à partir de 0.30.0, avec `[daemon.correlation]` actif et
`[daemon.hub_export]` configuré, pousse comme un épisode chaque période pendant laquelle une paire
de findings se suit, et le ferme une fois que la paire n'a plus coïncidé pendant son écart,
`min(fenêtre, 30 min)` et 10 minutes par défaut. Le daemon découpe les épisodes et le Hub les
garde tels qu'ils sont poussés, sous la clé de l'`id` de l'épisode et du `source_id`. Rien n'est lu
par poll : un daemon sans `[daemon.hub_export]` ne laisse aucun historique de corrélation dans le
Hub.

`GET /api/correlations` répond un tableau JSON d'épisodes, du plus récent au plus ancien selon
`started_at_ms`, sous la forme où le daemon les pousse : `id`, `pair_key`, `source` et `target`
(chacun avec `finding_type`, `service`, `template`, `grouping_key` et `grouping_value`, ces deux
derniers à null pour un finding sans regroupement), `started_at_ms`, `last_seen_ms`,
`ended_at_ms`, `gap_ms`, les pics `peak_confidence` et `peak_co_occurrences`, les dernières
valeurs `last_confidence`, `last_co_occurrences` et `median_lag_ms`, et les deux traces d'exemple
`source_sample_trace_id` et `sample_trace_id`. Un daemon en perf-sentinel 0.52.0 ou suivant ajoute
cinq valeurs : `peak_lift` et `last_lift`, combien de fois plus souvent que le hasard le second
finding a suivi le premier, `min_q_value` et `last_q_value`, le taux de fausses découvertes auquel
la paire serait publiée, et `last_approximate`, vrai quand le dernier test était approximatif.
`peak_lift` est le plus haut que le Hub ait vu sur les envois de l'épisode et `min_q_value` le plus
bas, et un envoi sans lift ni q-value n'efface jamais le pic ou le minimum enregistré. `last_lift`,
`last_q_value` et `last_approximate` suivent la copie la plus récente, si bien qu'une copie plus
récente sans chiffres les met à null. Les cinq clés sont toujours présentes, à null quand le daemon
n'en a pas envoyé : un daemon antérieur à 0.52.0, ou, pour le lift, une paire dont le nombre attendu
valait 0 (le test est alors marqué approximatif). Le Hub ajoute `source_id`, `source_name`,
`ended_by`, et `first_seen_ms` et `last_seen_hub_ms` sur sa propre horloge. `ended_at_ms` vaut
null tant que l'épisode dure. Un épisode ouvert dont le `last_seen_ms` est plus vieux que son
`gap_ms` plus 15 minutes est servi comme terminé à son `last_seen_ms`, avec `ended_by` à `stale`,
le plus souvent un daemon arrêté avant d'avoir pu le fermer, et `ended_by` vaut null sur tous les
autres épisodes. La ligne stockée ne garde aucune fin, donc une fermeture tardive arrive quand
même. Une même paire vue sous deux regroupements a deux `pair_key`.

La liste se filtre sur `service`, cherché des deux côtés, `pair_key`, `source_id`,
`environment`, `from` et `to`, qui gardent les épisodes dont l'activité recouvre l'intervalle,
bornes comprises et épisode en cours compris, et `active=true`, qui garde ceux en cours. Un filtre
vide ou fait d'espaces n'est pas un filtre, ce qu'envoie une variable Grafana réglée sur All. Elle
se pagine avec `offset` et `limit`, 200 par défaut et 1000 au plus. `source_id` et `environment`
sont des ensembles fermés comme sur `/api/incidents`, et `from` et `to` sont des millisecondes
depuis l'epoch, donc une valeur que la route ne sait pas lire est un `400`. La route demande
`findings.read` : avec le contrôle d'accès actif, un épisode n'est listé que si l'appelant lit ses
deux services à sa source.

### Ce que le Hub ajoute à un finding

Chaque finding du daemon est conservé comme un document JSON opaque et additif. Le Hub y
ajoute `first_seen`, `last_seen`, `max_confidence`, `status`, un `lineage` optionnel,
`sources`, une entrée par source ayant rapporté le finding, et un `acks` optionnel. Une
entrée de `sources` porte l'`id` de la source, celui que liste `/api/sources` et sur lequel
filtre `source_id`, son `name`, son `environment` et sa `producer_version`, et la fraîcheur
de son observation. Les clients d'IDE doivent ignorer les champs inconnus, comme ils le font
avec l'API du daemon.

`acks` liste les acquittements actifs que le Hub a reflétés depuis les daemons, une entrée
par source de `sources` dont le daemon en tient un sur cette signature, dans le même ordre.
Il est absent quand aucune source n'en tient, donc un finding que personne n'a acquitté se
lit comme il s'est toujours lu. Une entrée porte le `source_id`, la `source` de
l'acquittement, `daemon` pour un acquittement pris à l'exécution et `toml` pour un
acquittement de la baseline de CI, puis `by`, `reason` quand le daemon en a donné une, `at`,
et `expires_at` quand l'acquittement expire. `at` et `expires_at` sont le texte du daemon,
relayé tel qu'il est venu. Un acquittement est actif tant qu'il n'a pas d'expiration ou que
son expiration est encore à venir sur l'horloge du Hub, et seule une source dont la dernière
lecture des acquittements a donné `ok` ou `truncated` est listée, puisque les lignes que
laisse une lecture échouée ne prouvent rien. Le nom est réservé comme les autres champs du
Hub : une propriété `acks` envoyée par un daemon est écartée, et l'`acknowledged_by` du
daemon est relayé tel quel à côté de la liste du Hub.

`first_seen` vient de l'enveloppe du daemon (`first_seen_ms`), borné à l'heure
d'observation du Hub et à un plancher de bon sens en millisecondes Unix. Ni une horloge de
daemon en avance ni un bug d'unité en secondes ne peuvent le fausser, et il retombe sur
l'heure d'observation quand un producteur omet le champ.

`last_seen` est la dernière détection du daemon source (`stored_at_ms`), bornée par l'heure
d'observation du Hub, et l'heure d'observation quand un producteur omet le champ. Un finding
que le daemon garde mais ne détecte plus conserve son `last_seen` d'un poll à l'autre et
vieillit jusqu'à `not_observed` ou `likely_resolved`. La borne empêche une horloge de daemon
en avance de garder un finding frais, donc la rétention, l'ordonnancement et les
comparaisons de fraîcheur ne voient jamais une heure postérieure à celle du Hub. Le jour
d'observation et le battement de l'endpoint suivent la même heure.

Lue avec `environment` ou `source_id`, une enveloppe décrit ce périmètre et non la flotte.
Le document du daemon est la copie de la source du périmètre qui a vu le finding en dernier,
donc `severity` juge cette copie, comme les filtres `service`, `finding_type` et de trace, les
battements du statut et les comptes par type : une autre source qui pousse la même signature
avec d'autres valeurs n'en déplace aucun. `first_seen` est le plus ancien et `last_seen` le plus
récent sur les sources du périmètre, `status` est dérivé de ce `last_seen` et des battements
de ces seules sources, et `sources` et `acks` ne listent qu'elles. `max_confidence` reste à
l'échelle de la flotte, délibérément, la plus haute confiance qu'une source ait jamais
rapportée. La copie propre à une source commence à sa première observation après la mise à
niveau qui l'enregistre. Jusque-là, sa ligne sert la copie que la flotte partage, la plus
fraîche toutes sources confondues. Une copie stockée avant la version 23 du schéma n'a ni
type, ni endpoint, ni trace à elle : le démarrage qui suit la mise à niveau lit ceux de la
flotte pour elle, et le Hub les remplit depuis l'enveloppe de la copie une fois qu'il répond,
par tranches.

Une lecture avec `from` ou `to` sert aussi combien de fois les daemons ont détecté le
finding dans la fenêtre, d'après les registres de détections que le Hub lit par poll ou
reçoit par push. Une lecture sans l'un ni l'autre ne porte aucun de ces champs. Le finding
et chaque entrée de `sources` reçoivent cinq champs :

- `detections` : le compte, un entier ou null.
- `detections_complete` : true quand aucune des raisons ci-dessous ne s'applique, null avec
  `detections`.
- `avoidable_io_ops` : les opérations d'I/O en trop de ces détections, null quand un jour
  compté a été lu avec le scoring green coupé.
- `detections_gaps` : la liste triée des raisons pour lesquelles le compte est incomplet,
  vide quand il est complet.
- `detections_sampling_rate` : le plus petit taux d'échantillonnage des jours comptés. Le
  Hub n'extrapole jamais, un consommateur qui le fait doit le dire.

Le finding reçoit aussi `detections_from` et `detections_to`, les jours UTC comptés, au
format `YYYY-MM-DD`. Ils vont du jour de `from`, jamais avant le jour que la purge de
rétention garde, au jour de `to`, jamais après le jour courant du Hub. Une fenêtre tout
entière après le jour du Hub ne compte rien, et son `detections_from` est alors le lendemain
de `detections_to`. Une fenêtre tout entière avant la limite de rétention sert des comptes
null, et son `detections_from` est de même après son `detections_to`.

Un compte se lit dans l'un de trois états :

- null quand aucun jour de la fenêtre n'est connu pour la source, tous registres
  confondus. C'est le cas d'un daemon antérieur à 0.37.0, d'un registre coupé et de
  l'historique d'avant la mise à jour.
- complet, `detections_complete: true`, quand chaque jour de la fenêtre est connu et
  qu'aucune raison ne s'applique.
- incomplet, `detections_complete: false`, la somme des jours connus avec ses raisons dans
  `detections_gaps`. Un jour connu sans ligne pour la signature compte 0.

Les raisons forment un ensemble fermé :

- `uncovered_days` : un jour de la fenêtre sans ligne pour la source.
- `open_day` : un jour pas encore scellé, y compris le jour courant du Hub, ou un jour dont
  les comptes d'un registre ont atteint le Hub avant la ligne de ce registre pour ce jour.
  Ces comptes l'attendent.
- `restart` : un jour où le daemon a redémarré.
- `sampling` : un jour lu avec un taux d'échantillonnage inférieur à 1.
- `shed` : un jour où le daemon a délesté des traces sous pression mémoire.
- `ingest_rejected` : un jour où le daemon a refusé de l'ingestion.
- `overflow` : un jour où un registre a dépassé son plafond de signatures alors que cette
  signature n'a pas de ligne dans ce même registre ce jour-là. La ligne d'un autre pod ne
  compte pas.
- `multi_instance` : deux registres de la source lus par poll et vivants le même jour de
  la fenêtre, plusieurs pods derrière un Service que le poll ne peut pas tous lire. Les
  registres que le Hub reçoit seulement par push s'additionnent sans cette raison.

Au niveau du finding, `detections` et `avoidable_io_ops` sont les sommes sur les sources
non nulles, et null seulement quand toutes le sont. `detections_complete` vaut true
seulement quand chaque source est connue et complète, `detections_gaps` est l'union des
raisons, et `detections_sampling_rate` le plus petit taux des sources connues.

Une source qui a compté le finding dans la fenêtre sans en tenir de copie rejoint `sources`,
nommée comme la configuration la nomme. Sa `producer_version` et son `age_seconds` valent
null, puisque les deux décrivent une copie. Avec des motifs d'accès, une telle source n'est
listée qu'à un appelant qui lit la source entière. Un finding que les daemons ont compté
dans la fenêtre est listé même quand aucun poll ne l'y a observé, l'anneau ayant tourné
entre deux polls, pourvu que le Hub en tienne déjà le corps. Une source qui n'est plus dans
`Hub:Sources`, un daemon retiré, n'a pas de nom à servir : elle est écartée de `sources` et
des totaux. Une lecture restreinte, par `environment`, `source_id` ou motifs d'accès,
n'atteint que les findings qui ont au moins une copie dans son périmètre. Les sept noms sont
réservés comme les autres champs du Hub : une propriété du daemon du même nom est
abandonnée.

### Comment `include_acked` juge un finding

`include_acked=false` juge chaque source du périmètre qui porte le finding, d'après celle de
ses deux vues que le Hub a lue en dernier. Quand la dernière lecture des acquittements de
cette source a donné `ok` et n'est pas plus ancienne que la dernière observation du finding
par la source, le miroir décide : le finding y est acquitté quand le miroir tient un
acquittement actif sur sa signature. Sinon c'est la copie de l'enveloppe propre à la source
qui décide, par un `acknowledged_by` non null, ce qui est tout ce que le Hub jugeait avant
de refléter les acquittements. Une source dont les acquittements n'ont jamais été lus, une
lecture échouée et une liste `truncated` retombent toutes sur l'enveloppe, et une source qui
n'a pas encore de copie propre est jugée sur la copie que la flotte partage, dans une
lecture à périmètre aussi. Le finding est listé tant qu'au moins une de ces sources le porte
non acquitté, donc un finding acquitté en production reste listé pour la recette, et pour la
flotte qui comprend la recette. Le filtre s'applique avant la limite de page.

### Comment `status` est dérivé

Dérivé à la lecture, jamais stocké, depuis des données que le Hub garde déjà :

| Valeur            | Sens                                                                    |
|-------------------|-------------------------------------------------------------------------|
| `active`          | Vu dans le délai `Hub:ResolutionGrace`, 7 jours par défaut              |
| `likely_resolved` | S'est tu, mais son endpoint bat encore depuis une source joignable      |
| `not_observed`    | Rien ne prouve rien : un endpoint silencieux, ou une flotte injoignable |

C'est une présomption et non un verdict. Un finding qui part par rétention part toujours
en silence, mais un lecteur peut désormais distinguer "l'endpoint tourne sans le finding"
de "personne ne regarde". `?status=<valeur>` filtre, et le filtre s'applique avant la
limite de page. Dans une lecture avec périmètre, le statut est celui du périmètre : un
finding que la production rapporte encore peut être `not_observed` pour la recette, et seul
un battement venu d'une source du périmètre l'y rend `likely_resolved`.

### Filiation

`first_seen` vaut par signature, donc un finding dont le template normalisé change reçoit
une nouvelle signature et un nouveau `first_seen`. Depuis le schéma v2, le Hub relie une
telle mutation à son prédécesseur à l'import, quand exactement un finding stocké :

- partage le service, le détecteur et l'endpoint,
- porte un hash de template différent,
- a été vu dans les 30 derniers jours et strictement avant le lot entrant,
- n'est pas un finding du lot entrant, dont tous les findings sont des problèmes courants,
- et n'est pas lui-même déjà supplanté.

Une signature change aussi quand l'**endpoint** change, et ce chemin-là n'est pas relié.
La règle ci-dessus fige l'endpoint et cherche un template qui a bougé, donc l'inverse, un
template stable sur un endpoint renommé, ne trouve aucun candidat et le successeur ne
porte pas de bloc `lineage`. Une montée de version du moteur qui lui apprend à résoudre un
endpoint qu'il rendait jusque-là en `unknown` produit exactement ce cas.

L'ambiguïté n'enregistre rien, nommer l'un de plusieurs candidats serait une supposition.

Une enveloppe reliée porte un objet `lineage` avec `original_first_seen`, la naissance la
plus ancienne de la chaîne, et `predecessors`, sa longueur. Les deux sont dénormalisés sur
le maillon le plus récent, de sorte que la filiation complète survit à la purge par
rétention de chaque étape antérieure. L'heuristique est conservatrice et non destructive :
les deux lignes restent des findings distincts, et le prédécesseur vieillit par la
rétention ordinaire.

## Relais d'acquittement

Deux routes écrivent sur le daemon derrière une source, avec la clé d'acquittement de ce
daemon. Toutes deux sont un `POST` à corps JSON, et aucune n'est jamais ouverte : sous
`Hub:Auth` elles demandent une session.

| Endpoint                                   | Corps                                                        | Effet                                      |
|--------------------------------------------|--------------------------------------------------------------|--------------------------------------------|
| `POST /api/sources/{sourceId}/acks`        | `{"signature":"…","reason":"…","expires_at":"…","kind":"…"}` | Acquitte le finding sur ce daemon          |
| `POST /api/sources/{sourceId}/acks/revoke` | `{"signature":"…"}`                                          | Révoque l'acquittement que tient ce daemon |

`expires_at` est optionnel, et un acquittement qui n'en porte pas est permanent. `kind` l'est
aussi : `false_positive`, `intentional` ou `other`, pourquoi l'acquittement est pris, et le
`false-positive` de la CLI est transmis en `false_positive`. Un `kind` à `null` se lit comme
aucun type. Tout autre `kind`, même vide, est refusé en `400`, et une révocation l'ignore. Un daemon antérieur à perf-sentinel `0.52.0`
ignore `kind`, et l'acquittement se relit alors sans type. Un `by` dans le corps est ignoré :
le Hub nomme lui-même l'appelant.

`GET /api/sources/{sourceId}/acks` liste les acquittements de daemon que le Hub copie pour
cette source, sous la forme que donne le `GET /api/acks` du daemon lui-même
(`[{"signature","by","reason","at","expires_at","kind"}]`), non expirés, sans la baseline de CI,
et 1000 au plus. `kind` vaut `false_positive`, `intentional` ou `other`, pourquoi
l'acquittement a été pris, et la clé est absente pour un acquittement qui n'en a pas : pris sans
`kind`, ou listé par un daemon antérieur à perf-sentinel `0.52.0`. Un `kind` que le Hub ne
connaît pas, venu d'un daemon plus récent, est écarté et l'acquittement est copié sans type.
L'orthographe `false-positive` vient d'une saisie à la main ou de la CLI, le listing du daemon
écrit toujours `false_positive`, et le Hub la sert en `false_positive`. Un rapport que le Hub
rend avec `--hub-relay` y lit ses acquittements, et la copie est relue après chaque écriture du
relais, donc la liste suit aussitôt. La source
est jugée comme pour une écriture, même `404` compris. Avec le contrôle d'accès, un
acquittement apparaît quand l'appelant lit son finding sur cette source, ou lit la source
entière quand le Hub ne détient plus le finding, la règle que suit sa révocation.

Le Hub juge une requête dans cet ordre, et une requête qu'il refuse n'atteint jamais le
daemon. Avec le contrôle d'accès, des étapes propres s'y ajoutent, voir
[Avec le contrôle d'accès](#avec-le-contrôle-daccès) :

1. **L'appelant.** L'utilisateur connecté sous `Hub:Auth`. Sinon la valeur de
   `Hub:Analysis:IdentityHeader`, et seulement quand `Hub:AckRelay:TrustIdentityHeader` est
   posé, voir [AUTHENTICATION-FR.md](AUTHENTICATION-FR.md#comment-ça-marche). Sans personne
   à nommer, un `403`. Il vient en premier pour qu'un appelant sans nom n'apprenne rien des
   sources.
2. **La source.** Un id inconnu, un backend de traces et un daemon sans identifiant
   d'acquittement répondent tous le même `404`. `ack_relay` sur `/api/sources` dit quelles
   sources relaient.
3. **D'où vient la requête.** Un en-tête `Sec-Fetch-Site` présent et différent de
   `same-origin` est un `403`, et un type de contenu que le cadriciel ne lit pas comme du
   JSON (`application/json` et les types suffixés `+json`) est un
   `415`. Le Hub n'a ni jeton antiforgery ni politique CORS, ces deux contrôles sont donc sa
   défense contre une page d'une autre origine : un navigateur pose le premier de lui-même,
   et le second ne traverse pas les origines sans un preflight auquel rien ici ne répond.
4. **La place.** Deux relais tournent à la fois, et un de plus reçoit `503` avec
   `Retry-After: 1`. Un corps de plus de 8 Kio est un `413`.
5. **Le corps.** `signature` est obligatoire, de 1 024 caractères au plus, sans caractère
   de contrôle, et ni `.` ni `..`, qui sortiraient du chemin d'acquittement du daemon. Sa
   forme reste la règle du daemon. `reason` est obligatoire sur un acquittement, non blanc,
   et tenu aux mêmes bornes. `expires_at` est un instant RFC 3339 dans le futur. `kind`, quand il
   est donné, vaut `false_positive`, `intentional` ou `other`. Tout le reste est un `400`.
6. **La paire.** Le Hub doit détenir ce finding sur cette source. Une révocation passe
   elle aussi à ce titre, et également sur un acquittement de ce finding que le Hub reflète
   depuis cette source, qui peut survivre au finding. Sinon un `404`. Un daemon acquitte
   n'importe quelle signature canonique, c'est donc ce qui borne le relais aux findings que
   le Hub connaît.

Le Hub écrit alors lui-même la requête du daemon, et rien de ce que l'appelant a envoyé ne
voyage en octets. C'est un `POST`, ou un `DELETE` pour une révocation, sur
`api/findings/{signature}/ack`, la signature encodée en pourcent pour qu'une signature qui
contient une barre oblique reste un seul segment de chemin. Elle porte l'identifiant
d'acquittement de la source et jamais celui de lecture. Le corps d'un acquittement est
`{"by":"…","reason":"…","expires_at":"…","kind":"…"}`, `expires_at` réécrit en UTC à la
seconde. Les deux derniers manquent quand l'appelant n'en a donné aucun.
L'appelant voyage en `by` sur un acquittement et en `X-User-Id` sur une révocation, inchangé
quand il est en ASCII imprimable sans espace à ses extrémités, encodé en pourcent sinon, et
sous la même forme des deux côtés pour que les deux se comparent égaux sur le daemon.
L'échange entier dispose de trois fois `Hub:HttpTimeout`.

| Le daemon répond      | Le Hub répond                                                                                |
|-----------------------|----------------------------------------------------------------------------------------------|
| un `2xx`              | `204`                                                                                        |
| `400`                 | `400`, le daemon a refusé la signature comme non canonique                                   |
| `401`                 | `502`, le daemon a refusé l'identifiant d'acquittement du Hub                                |
| `404` à la révocation | `404`, pas acquitté sur ce daemon, ou seulement par sa baseline de CI                        |
| `409`                 | `409`, déjà acquitté sur le daemon ou par sa baseline de CI                                  |
| `503`                 | `503`, les acquittements sont désactivés sur ce daemon                                       |
| `507`                 | `507`, le store d'acquittements du daemon est plein                                          |
| rien à temps          | `504`                                                                                        |
| autre chose           | `502`, un `404` sur un acquittement compris, qui veut dire que le daemon n'a pas cette route |

Un `401` du daemon n'est jamais relayé tel quel. Il dit que la clé détenue par le Hub est
fausse, ce qu'aucune connexion ne répare, et le lanceur répond à un `401` en se rechargeant
vers la connexion. Chaque refus que le Hub formule lui-même porte `{"detail":"…"}`. Le
`413`, le `415` et le `503` d'une porte pleine n'ont pas de corps.

Après un `2xx` le Hub relit la liste d'acquittements de ce daemon, de sorte que `acks[]` et
`include_acked=false` suivent aussitôt au lieu d'attendre le poll suivant. Il le fait pour
une source que le poll a déjà jointe, puisque cette lecture se décide sur la version du
daemon, et un échec de cette lecture ne change jamais le `204` en erreur : le daemon a pris
l'écriture. Chaque relais journalise une ligne, l'événement `1310` quand le daemon a
répondu et `1311` sinon, avec la source, l'action, l'appelant et le statut. La raison et
l'identifiant ne sont jamais journalisés.

## Précision des détecteurs

`GET /api/detectors/precision` répond, pour chaque type de finding, combien de findings les
daemons ont observés dans une fenêtre et ce qu'en disent leurs acquittements : combien sont
acquittés, et pourquoi quand l'acquittement porte un type. C'est la précision observée des
détecteurs. La route lit ce que le Hub détient déjà et n'interroge aucun daemon.

| Paramètre                  | Sens                                                                                                           |
|----------------------------|----------------------------------------------------------------------------------------------------------------|
| `from`, `to`               | La fenêtre en millisecondes depuis l'epoch, chacun facultatif et tous deux inclus, un côté absent reste ouvert |
| `environment`, `source_id` | Les sources comptées, des ensembles fermés comme sur `/api/findings`                                           |

Chaque paramètre vient au plus une fois. Une valeur que la route ne sait pas lire, un
environnement ou une source inconnus, et un `from` supérieur à `to` répondent `400` avec le code
`invalid_request`. Donné vide ou composé seulement de blancs, un paramètre se lit comme absent.
La route demande `findings.read` et n'est jamais ouverte : sous `Hub:Auth` elle demande une
session ou un jeton. Avec le contrôle d'accès actif, elle ne compte que les copies que
l'appelant lit, comme `/api/findings`, et un appelant qui ne détient `findings.read` nulle
part reçoit le `403` `no_findings_read`.

Seuls les daemons sont comptés, et seulement ceux dont la dernière lecture des acquittements a
donné `ok`. Un daemon jamais lu, ou dont la dernière lecture a donné `truncated`, `absent`,
`unauthorized` ou `error` (voir `acks_state` sur [`GET /api/sources`](#api-de-lecture)), compte
dans `sources_skipped`, et ses findings sont écartés : sa copie n'est pas toute la liste de ses
acquittements. La fenêtre est la fenêtre d'observation de `/api/findings`, des jours UTC entiers
sur l'horloge du Hub, sans le volume de détections : un finding compte quand une source comptée
l'a observé dans la fenêtre, pas quand elle l'y a seulement compté.

```json
{
  "from": 1796083200000,
  "to": 1798761599999,
  "sources_counted": 2,
  "sources_skipped": 1,
  "detectors": [
    {
      "finding_type": "n_plus_one_sql",
      "findings_total": 40,
      "acked": 12,
      "untyped": 2,
      "false_positive": 6,
      "intentional": 3,
      "other": 1,
      "fp_rate": 0.6,
      "fp_ci_low": 0.3127,
      "fp_ci_high": 0.8318,
      "effective_rate": 0.9,
      "effective_ci_low": 0.5958,
      "effective_ci_high": 0.9821,
      "shown": true
    },
    {
      "finding_type": "slow_sql",
      "findings_total": 7,
      "acked": 1,
      "untyped": 0,
      "false_positive": 1,
      "intentional": 0,
      "other": 0,
      "fp_rate": null,
      "fp_ci_low": null,
      "fp_ci_high": null,
      "effective_rate": null,
      "effective_ci_low": null,
      "effective_ci_high": null,
      "shown": false
    }
  ]
}
```

Les bornes des intervalles sont raccourcies à quatre décimales ici ; le Hub les envoie sans
arrondi.

| Champ                                    | Sens                                                                                                                                                                                                    |
|------------------------------------------|---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|
| `from`, `to`                             | La fenêtre telle que demandée, `null` pour un côté ouvert                                                                                                                                               |
| `sources_counted`                        | Les daemons du périmètre dont les acquittements ont été comptés                                                                                                                                         |
| `sources_skipped`                        | Les daemons du périmètre écartés parce que leur dernière lecture des acquittements n'a pas donné `ok`                                                                                                   |
| `detectors`                              | Une ligne par type de finding qui a un finding dans la fenêtre, triée par `finding_type`                                                                                                                |
| `findings_total`                         | Les findings de ce type observés dans la fenêtre aux sources comptées. Un finding que plusieurs sources détiennent compte une fois                                                                      |
| `acked`                                  | Ceux qui ont un acquittement sur au moins une de ces sources, typé ou non, la baseline de CI du daemon comprise. Un acquittement passé son `expires_at`, ou que son daemon ne liste plus, ne compte pas |
| `untyped`                                | La part d'`acked` dont les acquittements ne portent aucun type                                                                                                                                          |
| `false_positive`, `intentional`, `other` | Les acquittements typés, un type par finding. Quand les sources d'un même finding divergent, `false_positive` passe en premier, puis `intentional`, puis `other`                                        |
| `fp_rate`                                | `false_positive` sur les acquittements typés, `false_positive + intentional + other`                                                                                                                    |
| `effective_rate`                         | `false_positive + intentional` sur les acquittements typés : les findings que les développeurs ont choisi de laisser tels quels                                                                         |
| `*_ci_low`, `*_ci_high`                  | L'intervalle de score de Wilson à 95 % de chaque part                                                                                                                                                   |
| `shown`                                  | `false` tant que moins de 5 acquittements portent un type. Les six champs de part valent alors `null`                                                                                                   |

`untyped` et les trois types font `acked` à eux quatre. Les parts se calculent sur les seuls
acquittements typés, jamais sur `findings_total`.
[LIMITATIONS-FR.md](LIMITATIONS-FR.md#ce-quaffirme-la-précision-des-détecteurs) dit comment les
lire et comment ne pas les lire.

## Recap

`GET /api/recap` répond par un recap de revue d'une période : les findings à regarder en
premier, ce qui a bougé depuis la période précédente, ce que les équipes en ont fait, et le
carbone attribué aux I/O évitables au prorata de leur nombre. Il est calculé avec les mêmes
lectures que `/api/findings`, donc le périmètre, les filtres, le contrôle d'accès et le
volume de détection sont ceux de cette liste. Il n'est jamais ouvert : sous `Hub:Auth` il
demande une session ou un jeton, et un appelant sans `findings.read` nulle part reçoit le
`403` de la liste des findings.

Il est calculé pendant que la requête attend, comme `GET /api/recap/filters` et
`POST /api/recap/reports`. Ces trois routes calculent au plus quatre recaps à la fois, dont deux
pour un même appelant connecté : un de plus reçoit un `503` avec `Retry-After: 1` et le code `recap_busy`.

| Paramètre                   | Défaut            | Effet                                                             |
|-----------------------------|-------------------|-------------------------------------------------------------------|
| `period`                    | `week`            | `day`, `week` (ISO, du lundi au dimanche, UTC) ou `month` (civil) |
| `at`                        | aujourd'hui, UTC  | N'importe quel jour de la période, `yyyy-MM-dd`, de 1900 à aujourd'hui, sinon un `400` |
| `view`                      | `tech`            | `tech` (Engineering) ou `pilotage` (Management)                   |
| `environment`, `source_id`  | toute la flotte   | Comme sur `/api/findings`                                         |
| `service`, `grouping`       | aucun             | Une valeur comme sur `/api/findings`, ou la clé répétée pour plusieurs |
| `moves`                     | coupé à 50        | `all` liste tous les mouvements que le Hub garde de chaque groupe |

`service=a&service=b` garde les findings de `a` ou de `b`, et un service avec un grouping gardent
les findings qui correspondent aux deux. Une valeur vide est ignorée, comme sur `/api/findings`. Une
liste compte au plus 50 valeurs de 256 caractères, sans caractère de contrôle, une valeur unique
comprise : au-delà, c'est un `400` de code `invalid_recap_query`. Un paramètre répété autre que
`service` et `grouping`, une valeur que la liste ne connaît pas ou de l'UTF-8 invalide est aussi un
`400`. Les mêmes valeurs dans un autre ordre, ou répétées, donnent le même récap. Les 50 fois 256 au
complet ne tiennent pas dans un `GET` : cela fait 12 800 caractères avant tout encodage, et Kestrel
arrête une ligne de requête à 8 Ko avec un `414` avant que le Hub la lise. Une requête en porte moins,
et seul un corps, `POST /api/recap/reports`, atteint le plafond.

La réponse est un instantané, `schema_version` `1`, avec `view`, `generated_at_ms`, `period`
et `previous` (chacun `kind`, `from`, `to`, `in_progress`, `incomplete[]`, `notes[]`,
`sampling_rate`, `truncated_to_days`), `filters`, `comparison_exact`,
`tiles`, `priorities[]`, `more_priorities`, `movements`, `nothing_moved`,
`sources_without_volume[]`, `truncated`, `late_sources[]`, `incidents` et `trend_rule` (`"rate"`
quand les tendances sont le test de taux, absent d'un rapport figé avant lui).

- **Filtres.** `filters` reprend la requête : `environment`, `source_id`, `service`, `grouping` et
  `service_label`. Avec un seul service, `service` est cette chaîne, comme avant, et de même
  `grouping`. Avec plusieurs, `service` vaut `null` et `services[]` les liste, triés et sans
  doublon, et de même `grouping` et `groupings[]`. Les deux clés de liste sont absentes, pas
  `null`, tant qu'une valeur ou aucune n'est choisie : un script qui lit `filters` et un rapport
  stocké avant les listes se lisent exactement comme avant. Le rapport figé d'un abonnement porte
  aussi `excluded_services[]`, trié, les services que son `ExcludedServices` laisse de côté, absent
  quand il n'y en a aucun.
- **Comparer.** Une tendance compare des détections, jamais l'I/O évitable, que les tuiles et le
  classement montrent toujours comme contexte. Les détections sont un taux rapporté à une
  exposition : les traces où apparaît le service du finding, sur ses sources et sur les mêmes jours
  (`exposure: "service"`). À défaut, l'exposition est le trafic total analysé
  (`exposure: "total"`), et à défaut encore, les sources couvertes chaque jour clos
  (`exposure: "days"`, `normalized: false`). Avec du trafic, une période en cours compte le jour
  en cours d'un côté et autant de premiers jours de la période précédente de l'autre : un jour
  partiel est rapporté à un taux, il ne se lit pas comme une baisse. Sans trafic, elle compare ses
  jours clos, du premier jour à hier, au même nombre de premiers jours de la période précédente,
  indiqué dans `previous.truncated_to_days`. Un jour de registre qui a envoyé des détections à son
  débordement sort de toutes les tendances, comptes et exposition compris. Le premier jour d'une
  période, toutes les tendances valent `unknown`, les listes `new`, `gone`, `up` et `down` sont
  vides, la période précédente n'est pas lue et `truncated_to_days` vaut `0`. Les tuiles et le
  classement gardent le volume partiel d'aujourd'hui et sont signalés en cours par
  `period.in_progress` ; la tuile d'I/O ajoute une ligne avec `closed_avoidable_io_ops`, le volume
  des jours clos auquel on peut la comparer.
- **Classement.** Les findings non acquittés seulement. D'abord ceux qui ont des I/O
  évitables sur la période, par ce volume, puis les autres par sévérité (critical, warning,
  info) ; à égalité, le finding le plus souvent détecté, puis la signature. `rank` commence à
  `1`. La vue `tech` liste les findings classés jusqu'au plafond ci-dessous, `pilotage` les cinq
  premiers ; `more_priorities` compte le reste dans l'une et l'autre vue.
- **Tendances.** Chaque finding classé est `new` (absent de la période précédente), `up`, `down`,
  `flat`, `not_enough_data`, `not_comparable` ou `unknown`. Sachant les détections des deux
  périodes, le compte courant suit une loi binomiale, et le Hub applique le test conditionnel exact
  (Przyborowski & Wilenski 1940) : la p-value centrale, et l'intervalle de Clopper-Pearson ramené à
  un rapport de taux, à 95 % (Fay 2010). Le finding vaut `up` quand tout l'intervalle est au-dessus
  de 1, `down` quand il est en dessous, et `flat` sinon. Sous un plancher de détections, le test ne
  pourrait jamais atteindre 5 %, et le finding vaut `not_enough_data` : le plancher est le plus
  petit total `n` tel que `max(θ, 1 − θ)^n` passe sous 2,5 %, `θ` étant la part de l'exposition
  qui revient à la période courante, soit 6 à exposition égale. Des jours plus dispersés qu'un
  compte de Poisson élargissent l'intervalle en échelle logarithmique de `√φ`, `φ` étant le
  chi-deux de Pearson des comptes quotidiens face au taux de chaque période, par degré de liberté,
  jamais sous 1. Un finding vaut `not_comparable` quand le seuil de son propre détecteur a changé
  sur les jours comparés : `n_plus_one_threshold` ou `n_plus_one_window_ms` pour `n_plus_one_*`,
  le seuil lent, fanout, chatty, pool ou serialized pour le type qui lui correspond, aucun pour
  `redundant_*`. Un finding sans détection d'un côté comme de l'autre, ou sans exposition que les
  données puissent donner, vaut `unknown`, jamais `up` ni `down`. `rate_ratio`, `ci_low`,
  `ci_high`, `p_value`, `normalized` et `exposure` portent le test pour `up`, `down`, `flat` et
  `not_enough_data`, et sont absents sinon. `rate_ratio` est absent quand rien n'a été détecté
  avant, et `ci_high` quand l'intervalle n'a pas de borne haute. `p_value` est la p-value exacte,
  non ajustée par `φ`. `change` vaut `rate_ratio − 1`. La vue `pilotage` et son webhook omettent
  les six clés du test ; `trend` et `change` restent.
- **Mouvements.** `new`, `up` et `down` suivent les tendances, dans l'ordre du classement.
  `gone` liste les findings non acquittés de la période précédente que la courante ne
  contient plus du tout, un finding acquitté n'étant pas parti, dans leur classement précédent,
  avec la tendance `gone` et sans écart ;
  `gone_with_confirmed_action` compte ceux dont le correctif a été confirmé. `came_back` et
  `done_still_detected` listent les findings de la période dont l'action `done` est revenue
  ou a été contredite. `nothing_moved` est vrai quand aucune de ces listes ne contient rien et
  qu'aucun finding des rangs 1 à 10 n'est passé `up` ou `down`. Chacune des six listes
  s'arrête à ses 50 premiers, et `movements.counts` (`new`, `gone`, `up`, `down`,
  `came_back`, `done_still_detected`) donne sa longueur entière ; `moves=all` lève la
  coupe. Un rapport figé et son webhook gardent tous les mouvements que le Hub garde, et ne
  portent `counts` que lorsqu'une liste dépasse le plafond ci-dessous.
- **Incomplet et notes.** `incomplete` nomme ce qui interdit une comparaison exacte :
  `uncovered_days`, `open_day` (un jour passé non scellé), `restart` (un redémarrage du
  daemon a interrompu ses comptes) et `overflow`. `notes` nomme ce qui mérite une ligne et
  laisse la comparaison debout : `sampling` (avec `sampling_rate`, le plus bas de la période),
  `shed`, `ingest_rejected` et `multi_instance`. `comparison_exact` est vrai quand aucune des
  deux périodes n'est incomplète. Aujourd'hui seul ne rend jamais une période incomplète.
- **Sources sans volume.** `sources_without_volume` nomme les sources qui portent un finding de
  l'une des périodes et n'ont aucun registre de détections (un daemon d'avant le registre,
  ou un daemon qui n'envoie aucun jour). Leurs findings sont classés par sévérité et portent
  `volume_known: false`.
- **Sources arrivées après.** `late_sources` nomme les sources dont le daemon n'a rien enregistré
  avant la fin de la période : un daemon ajouté plus tard, ou arrêté toute la période. Elles sont
  écartées des deux périodes plutôt que lues comme non couvertes. Une source arrivée pendant la
  période reste, et laisse la période d'avant non couverte. Absent d'un rapport figé avant ce champ.
- **Tuiles.** `avoidable_io_ops` est la somme des findings classés, `null` quand aucun n'a de
  volume connu, à côté de `previous_avoidable_io_ops`, `null` quand la période précédente n'a
  pas été lue. `closed_avoidable_io_ops` est la même somme sur les seuls jours clos, ceux
  auxquels `previous_avoidable_io_ops` est tronquée. Il n'est présent que sur une période en
  cours passé son premier jour, et absent quand aucun de ces findings n'a de volume connu ou d'un
  rapport figé avant lui. `active_findings` compte les findings classés, `acked_findings` les
  acquittés de la période, et `actions` compte les actions des findings de la période par statut (`todo`,
  `in_progress`, `done`) et, parmi les `done`, les confirmations `confirmed`, `contradicted`
  et `came_back`.
- **Carbone.** `co2_grams` est un contexte, jamais une clé de tri : une estimation, arrondie à
  un chiffre significatif, des I/O en trop valorisées au coefficient du jour (grammes par I/O
  évitable) tel que le moteur l'a envoyé avec ses jours de registre. C'est un minimum partiel
  quand certaines sources n'envoient aucun coefficient : `co2_sources_without_coefficient` les
  compte, `co2_days_without_coefficient` les jours distincts de la période qu'elles laissent sans
  prix (absent d'un rapport figé avant 0.21.0), et le chiffre n'est jamais extrapolé. Un jour de
  la période est chiffré quelle que soit sa couverture : un trou, un redémarrage ou un débordement
  laisse ses détections comptées, et seule l'absence de coefficient les écarte. Une période en
  cours couvre les jours jusqu'à aujourd'hui. Sans aucun coefficient, `co2_grams` vaut `null`
  et `co2_missing_reason` vaut `no_coefficient`, ou `no_avoidable_io` quand il n'y a rien à
  valoriser. Une priorité porte son propre `co2_grams` et `co2_partial`.
  `co2_low_grams` et `co2_high_grams` donnent la plage, chaque borne arrondie à un chiffre
  significatif, sur les mêmes jours chiffrés que `co2_grams` : un chiffre partiel garde une plage
  partielle. Elles ne figurent que si chaque jour chiffré porte ses deux bornes (perf-sentinel
  0.51.0 et au-delà). `co2_basis` vaut `proxy` quand tous les jours chiffrés viennent du proxy
  d'E/S non calibré, d'incertitude ×/÷10, `mixed` quand les jours mêlent des modèles d'énergie,
  et `null` sinon ou si on l'ignore. `co2_trend` compare la plage des jours clos à celle de la
  période précédente, chaque borne arrondie comme la tuile l'arrondit : `up` quand la borne basse
  passe au-dessus de la borne haute précédente, `down` quand la borne haute passe sous la borne
  basse précédente, `flat` quand les deux plages se recouvrent. `co2_change` est l'écart relatif
  des totaux centraux non arrondis. Les deux valent `null` sauf entre deux totaux complets qui
  portent une plage : dès qu'une des périodes a une source sans coefficient, ou un jour chiffré
  sans bornes. `previous_co2_low_grams` et `previous_co2_high_grams` donnent la plage de la
  période précédente. Les sept champs sont absents d'un rapport figé avant eux.
- **Actions et confirmation.** Une priorité porte son `action` (statut, responsable, `owner_display`,
  dates et, en `tech`, les `events`). Une action `done` est jugée sur les jours après celui où elle a
  été marquée faite, par rapport aux 7 jours qui le précèdent. `contradicted` signifie qu'il est
  détecté après ce jour avant tout jour scellé propre, `came_back` qu'il l'est après un. Sans
  détection depuis, les détections des jours scellés dans une source joignable du finding pendant
  les 7 jours d'avant sont comparées aux jours scellés d'après, en rapport de taux sur les traces
  où le service du finding est apparu, sinon sur les traces analysées, sinon sur les sources
  scellées : la première que chaque jour comparé connaît, l'ordre que suit une tendance. Le trafic
  du service est inconnu un jour où il n'a pas de compte à lui à côté d'un compartiment `_other`
  et une fois que le Hub ne garde plus le finding, le total un jour sans nombre de traces. Quand ce trafic est nul d'un des deux
  côtés, l'action se lit `awaiting`, et de même quand le seuil du détecteur du finding diffère
  entre les jours comparés. `confirmed` exige que la limite haute de l'intervalle à 95 % du rapport soit
  inférieure à 1. `awaiting` couvre le reste : aucun jour scellé dans les 7 jours qui précèdent
  l'action, aucun encore après, ou pas encore assez de preuves. Une source injoignable ne
  confirme jamais. `rate_tested: true` marque une confirmation issue de ce test ; il est absent
  d'un rapport figé avant lui, dont le `confirmed` voulait dire un jour scellé propre et qui
  garde ce libellé. Le jugement reste dans les filtres de la requête. Avec `Hub:Jira`, une action
  qui suit un ticket porte aussi `jira`, le ticket tel que lu en dernier (voir [Le lien
  Jira](#le-lien-jira)), et ses jours comptent à partir du jour où elle est passée à terminé plus
  `Hub:Jira:GraceDays`, sur sa propre signature et sur celles de ses membres. Un finding
  qui en est membre montre cette action, avec `member: true`, et l'écran n'en offre aucune commande
  sur cette ligne : le finding suit l'action de son jumeau, dont il montre le ticket quand il y en a
  un. Avec `Hub:Jira`, les vues `tech` ajoutent à cette action `member_of: {finding_type, reason}`, le
  type de finding de l'action suivie et `twin` ou `lineage`, pour que la ligne dise quel finding elle suit
  sans en nommer la signature. `pilotage` et la vue de gestion figée l'omettent.
- **Libellés.** Une priorité et chaque élément de mouvement portent `label`, le nom métier que
  quelqu'un a donné à l'endpoint dont ils viennent (voir [Libellés d'endpoint](#libellés-dendpoint)),
  ou `null`, et `service_label`, le nom métier de leur service, ou `null`. Les deux clés sont
  toujours là, dans chaque vue, et `service` reste à côté de `service_label` : un destinataire
  peut toujours regrouper par service technique. `filters.service_label` est le nom du filtre de
  service, ou `null`, et `null` aussi quand l'appelant ne lit aucun finding de ce service sur
  l'une ou l'autre période : un filtre saisi ne révèle jamais le nom d'un service hors de son
  périmètre. Il vaut aussi `null` quand plusieurs services sont choisis, puisqu'un nom appartient
  à un seul service.
- **Deux vues.** `pilotage` est l'instantané `tech` avec `view: "pilotage"`, les cinq premières
  priorités, une phrase en langage courant fixe par type de finding dans `plain`, et aucune
  clé technique : `signature`, `template`, `suggestion`, `suggested_fix`, `code_location`,
  `confidence`, `rate_ratio`, `ci_low`, `ci_high`, `p_value`, `normalized` et `exposure` du test de
  tendance, et les `events` de l'action sont absentes, pas `null`. Le `rate_tested` de l'action
  reste, dans le webhook aussi, puisqu'un rapport de gestion figé en a besoin pour formuler sa
  confirmation. De même pour `trend_rule: "rate"`, que les deux vues portent en tête de l'instantané
  quand les tendances sont le test de taux : un rapport figé qui ne le porte pas précède ce test et
  garde l'aide de la période et des priorités et l'indication qu'il avait alors. `endpoint` l'est aussi,
  sauf sur une priorité ou un élément de mouvement dont le `label` est `null` : deux lignes du
  même type restent distinguées par la seule valeur technique qui reste. Un rapport figé et un
  webhook du récap retirent aussi `endpoint` de ces lignes (voir [Rapports de récap](#rapports-de-récap)).
- **Incidents.** `incidents` compte les incidents de la période une seule fois chacun, toutes
  sources confondues, avec `count`, `previous_count` (la période précédente coupée à la même
  longueur, comme les tuiles), `by_kind` (`oom_kill`, `memory_saturation`, `restart`, `deploy`,
  `other`) et `suspects` : les signatures liées `strong`, puis `medium`, à ces incidents, les plus
  fréquentes d'abord. Un suspect porte `rank`, `signature` (absente de la vue `pilotage`), `finding_type`, `service`,
  `endpoint`, `strong` et `medium` (des nombres d'incidents), `strong_by_kind`, et
  `latest_incident_id` avec `latest_source_id`, l'incident le plus récent auquel il a été lié. La
  vue `tech` garde les 10 premiers suspects, `pilotage` les 3 premiers, `more_suspects` comptant
  les autres ; un rapport figé et un webhook du récap retirent aussi `endpoint` ici. La clé est
  absente d'un rapport figé avant son existence. Un filtre `grouping` garde les incidents dont
  l'alerte portait ce namespace : un incident n'a pas de valeur de regroupement à lui, donc sur
  des daemons dont le premier `grouping_attributes` n'est pas `k8s.namespace.name` un récap
  regroupé ne compte aucun incident. Un lien est un soupçon à vérifier, jamais une cause prouvée.
- **Plafond.** `priorities` et chaque liste de mouvements gardent leurs 5 000 premiers, dans
  l'ordre du classement ; les tuiles comptent toujours tous les findings lus, `more_priorities`
  les priorités au-delà du plafond et `movements.counts` la longueur entière de chaque liste.
  Une lecture de plus de 50 000 findings garde les 50 000 premiers et pose `truncated: true` ;
  resserrez la requête avec un filtre.

### Filtres du récap

`GET /api/recap/filters` liste les noms sur lesquels un lecteur peut filtrer le récap, pour une
période. La route prend `period`, `at`, `environment` et `source_id` comme `GET /api/recap`, avec le
même `400`, et n'est jamais ouverte : un appelant sans `findings.read` reçoit le même `403`. Un
`service` ou un `grouping` dans la requête ne réduit pas la liste, de sorte qu'un choix déjà fait la
laisse entière. Il est quand même contrôlé par les plafonds ci-dessus, car une valeur qui les dépasse
donne ici un `400`, comme sur `GET /api/recap`.

```json
{"services":["cart","checkout"],"groupings":["shop-eu","shop-us"]}
```

- **Noms.** Ceux des copies de findings présentes dans la période, acquittées comprises, chaque liste
  triée par nom. Une copie absente de la période ne propose rien, même si une autre copie du même
  finding est présente. Une copie présente ne propose aucun namespace où elle a été vue pour la dernière
  fois avant la période. Un nom que le récap refuserait est écarté : vide, de plus de 256 caractères ou
  avec un caractère de contrôle.
- **Aucun compte.** Un nom ne porte aucun volume. Additionner les I/O évitables d'un service demande la
  lecture des findings du récap, qui prend plusieurs secondes sous un périmètre réduit, et un namespace
  ne pourrait de toute façon pas en porter : les volumes sont stockés par finding, et un finding vu dans
  deux namespaces compterait en entier dans les deux.
- **Périmètre.** Aucun nom hors du périmètre `findings.read` de l'appelant, voir
  [ACCESS-CONTROL-FR.md](ACCESS-CONTROL-FR.md#projets).

### Calcul du récap en tâche

Sur une grosse base, le récap prend plusieurs minutes, plus longtemps qu'un navigateur ne devrait
garder une requête ouverte. Le launcher demande donc au Hub de le calculer en tâche, suit sa
progression, puis lit le résultat. `GET /api/recap` reste tel quel pour les scripts et la CI.
Aucune des routes ci-dessous n'est ouverte, comme `GET /api/recap`, et un appelant sans
`findings.read` nulle part reçoit le même `403`.

| Route                                          | Rôle                                                                                       |
|------------------------------------------------|--------------------------------------------------------------------------------------------|
| `POST /api/recap/jobs?{query}[&refresh=true]`  | Lance la tâche de la requête, ou rejoint celle qui tourne ou est gardée pour elle. `202` et la tâche |
| `GET /api/recap/jobs/{id}`                     | La tâche : statut, étapes et progression                                                   |
| `GET /api/recap/jobs/{id}/result?view=&moves=` | Le récap, tel que `GET /api/recap` le renvoie dans cette vue et avec cette coupe           |
| `DELETE /api/recap/jobs/{id}`                  | Lâche la tâche pour l'appelant, `204` : une tâche en cours s'arrête quand plus personne qui l'a lancée ou rejointe ne la suit |

La requête est celle de `GET /api/recap`, sans `view` ni `moves` : une tâche calcule tout le récap,
et chaque vue et chaque coupe s'y lit. Les mêmes services et groupings dans un autre ordre, ou
répétés, rejoignent la même tâche. `POST` et `DELETE` sont refusés depuis un autre site (`403`)
et sans type de contenu JSON (`415`), comme un acquittement.

- **La tâche.** `status` vaut `running`, `succeeded`, `failed` (avec `error_code`) ou `cancelled`.
  `stages` liste dans l'ordre les dix étapes d'un calcul, `findings_period`, `findings_open`,
  `findings_closed`, `findings_previous`, `coverage`, `carbon`, `actions`, `labels`, `incidents`
  et `assemble`, chacune `pending`, `running`, `done` (avec `ms`) ou `skipped` quand ce jour-là n'a rien
  à lire pour elle, et `stage` nomme celle qui tourne. `progress`, de `0` à `1`, est la part du
  travail attendu déjà faite : chaque étape pèse ce qu'elle a pris en moyenne dans les calculs
  précédents du Hub, les lectures de findings le plus tant qu'il n'y en a pas eu. Elle avance quand
  une étape se termine, jamais au milieu d'une étape, et vaut `1` une fois la tâche réussie.
  `elapsed_ms` est la durée du calcul, en cours ou terminé, sur l'horloge du Hub, pour qu'un client
  dont l'horloge diffère puisse compter à partir de là.
- **Réutilisation.** Un récap calculé est gardé pour son audience et sa requête : 24 heures pour une
  période close, 10 minutes pour une période en cours ou dont un jour est encore compté (`open_day`),
  jusqu'à `expires_at_ms`. Entre-temps, un `POST` pour la même requête renvoie la même tâche, déjà
  `succeeded` : une autre vue, la liste entière d'un groupe ou un retour sur l'écran ne recalculent
  rien, tant que rien de ce que le récap lit en plus des findings n'a été écrit depuis son lancement :
  une action, un nom d'endpoint ou de service, ou un changement des acquittements d'une source,
  depuis n'importe quel écran, l'IDE ou l'API, fait recalculer au `POST` suivant. Une tâche en cours
  n'est pas rejointe non plus dans ce cas, car elle a pu lire avant l'écriture. `refresh=true` recalcule toujours,
  même par-dessus une tâche encore en cours, qui a pu lire avant l'écriture qui le demande : le
  launcher l'envoie après une écriture depuis l'écran du récap ou sur Recalculer. La tâche remplacée
  répond encore par son id à qui la suit, et plus aucune requête ne la rejoint. Une tâche ne vit
  qu'en mémoire : un redémarrage l'oublie.
- **Audience.** Un appelant dont la portée `findings.read` est restreinte ne lit que les tâches qu'il
  a lancées. Les appelants à portée entière qui voient les mêmes sources partagent leurs tâches. Tout
  autre appelant lit une tâche comme inconnue, `404`, la même réponse qu'un id que le Hub n'a jamais
  donné.
- **Limites.** Le Hub mène 2 tâches de front, et un appelant connecté suit au plus une tâche en
  cours qu'il a lancée ou rejointe : un `POST` qui en lancerait une autre est un `503` avec
  `Retry-After: 5` et le code `recap_busy`, jusqu'à ce qu'il la lâche ou cesse de la lire, quel
  que soit celui de ses écrans qui la suit. Un suivi
  compte 30 secondes après la dernière lecture de la tâche par l'appelant avec
  `GET /api/recap/jobs/{id}`, si bien qu'un onglet fermé ou rechargé sans lâcher cesse alors de
  bloquer son appelant, tandis que la tâche va jusqu'au bout. Un recalcul déplace le suivi
  de l'appelant depuis la tâche qu'il remplace, comme le `POST` d'un appelant connecté par-dessus une
  tâche en cours qu'une écriture a rendue périmée, si bien qu'il ne le trouve jamais occupé par
  celle-ci. Un appelant sans identité, sur un Hub sans connexion, n'est tenu que par les 2. Le Hub
  garde 32 tâches en tout, et oublie la plus ancienne terminée au-delà. Une tâche échouée reste
  lisible une minute. Une tâche lâchée se lit aussitôt comme inconnue, mais garde sa place parmi les
  2 jusqu'à ce que son calcul s'arrête ; une tâche terminée reste gardée.
- **Lâcher.** Un client nomme son écran dans l'en-tête `X-Recap-Screen`, un jeton d'au plus 64
  lettres, chiffres ou tirets que le launcher tire une fois par chargement de page, sur `POST`, `GET`
  et `DELETE`. Un écran suit une tâche une seule fois, quel que soit le nombre de ralliements, et un
  `DELETE` ne met fin qu'au suivi de cet écran : deux onglets d'une même personne, ou deux personnes
  sur un Hub sans connexion, suivent une tâche séparément. Un client qui ne nomme pas d'écran suit une
  fois par appelant connecté, et une fois par lancement ou ralliement sans identité. Un suiveur qui
  ne suit pas la tâche ne change rien, si bien que personne n'arrête un calcul qu'un autre écran
  attend. Une tâche en cours s'arrête quand son dernier suiveur la lâche.
- **Résultat.** `GET …/result` pendant que la tâche tourne est un `409` avec le code
  `recap_not_ready`, et pour une tâche échouée ou arrêtée avec le Hub un `409` avec le code
  `recap_failed` : il ne viendra jamais, relancez la tâche. Quitter l'écran n'arrête pas une tâche :
  le launcher ne lâche que celle dont il a changé les filtres ou qu'un recalcul a remplacée.

### Webhooks du récap

Chaque webhook nommé par un abonnement, déclaré dans `Hub:Recaps:Webhooks`, reçoit un `POST` à corps
JSON quand le rapport de l'abonnement pour une période close est figé. Une période où rien n'a
bougé est archivée et envoyée nulle part. Le corps ne porte que la vue de pilotage : l'objet `recap`
est le snapshot `pilotage` décrit plus haut, il ne contient donc aucune clé d'ingénierie, et aucun
`endpoint` : une ligne sans libellé garde son `label` à `null` et son `service`, rien de plus. Une
action a un `owner` à `null` et ne porte que le nom du responsable, dans `owner_display`, comme la
page jointe le montre : aucun e-mail ni compte n'arrive chez le destinataire. Une action qui suit un
ticket Jira porte `jira` sous la forme `{"issue_key": "OPS-12", "category": "indeterminate"}`, et
rien de plus : la clé nomme un projet et un numéro qu'un lecteur retrouve dans son propre Jira, sans
le site Jira, ni la page du ticket, ni l'état du lien, ni la personne à qui Jira l'a affecté. La vue
d'ingénierie arrive chez le destinataire sous forme de lien, jamais de contenu. Les phrases `plain` de `recap` sont
dans le `Language` de l'abonnement. Toutes les clés et toutes les autres valeurs sont les mêmes dans
les deux langues.

```json
{"event":"recap","report_id":"…","subscription":"weekly-shop",
 "period":{"kind":"week","from":"2026-10-19","to":"2026-10-25"},"complete":true,
 "pilotage_url":"https://hub.example/recaps/<id>/pilotage.html","tech_url":null,
 "recap":{"schema_version":1,"view":"pilotage"}}
```

`pilotage_url` et `tech_url` nomment la page figée quand le rapport contient cette vue et que
`Hub:Recaps:PublicUrl` (ou `Hub:Disclosures:PublicUrl` à défaut) est renseigné, et valent `null`
sinon. `recap` est abrégé ci-dessus. Les en-têtes de signature, les relances et les 8 tentatives sont ceux des
[webhooks de divulgation](#webhooks) : `X-PerfSentinel-Timestamp`, `X-PerfSentinel-Signature` sous
le `Secret` du webhook, aucune redirection suivie, un `2xx` règle une livraison, tout autre statut
est retenté après 30 secondes, puis après une attente qui double, plafonnée à une heure.
Un webhook de récap dont `IncludeShareLink` est activé est refusé au démarrage. `Confidentiality`
(qui doit rester `public`) et `ShareLinkDays` (de 1 à 30) sont validés mais sans effet ici.

Les livraisons tournent toutes les 15 secondes depuis la table `recap_deliveries`, si bien qu'un
redémarrage les reprend. Un abonnement avec `DeliverAt` retient ses livraisons jusqu'à cette heure, voir
[CONFIGURATION-FR.md](CONFIGURATION-FR.md#rapports-de-récap). Une livraison vers un webhook qui n'est plus configuré, ou dont le rapport a
été purgé entre-temps, échoue sans requête. De même pour une livraison, webhook ou e-mail, dont la
souscription du rapport ne liste plus la cible dans la configuration en vigueur à l'envoi : retirer
une adresse ou un webhook d'une souscription arrête dès le redémarrage suivant les livraisons
encore en file pour elle.

## Rapports de récap

Un rapport de récap est le récap d'une période close, figé : le snapshot tech tel qu'il a été
calculé, stocké une fois, avec les livraisons qui l'ont porté. Un abonnement de
`Hub:Recaps:Subscriptions` en produit un par cadence et par période ; un appelant peut aussi en
demander un. Lire un rapport ne le recalcule jamais : un lien continue de montrer ce que l'équipe a
reçu le jour même.

| Route                                   | Fait                                                                    |
|-----------------------------------------|-------------------------------------------------------------------------|
| `GET /api/recap/reports`                | Les 200 rapports les plus récents, sans snapshot, chacun avec ses livraisons |
| `POST /api/recap/reports`               | Génère un rapport à la demande, `201` avec le même élément              |
| `GET /api/recap/reports/{id}`           | `{"report": …, "snapshot": …}`, le snapshot servi tel que stocké        |
| `GET /recaps/{id}/{view}.html`          | La page figée d'une vue, `pilotage` ou `tech`                           |

Un élément de rapport porte `id` (32 caractères hexadécimaux minuscules), `subscription` (`null` pour
un rapport à la demande), `period` (`kind`, `from`, `to`), `views[]`, `complete` (aucune raison
`incomplete` dans le snapshot), `nothing_moved`, `created_by` (`null` pour un rapport d'abonnement),
`generated_at_ms`, `language` (`en` ou `fr`, le `Language` de l'abonnement ou le `lang` avec lequel il a
été généré) et `deliveries[]` : `channel` (`webhook` ou `email`), `target`, `state` (`pending`,
`delivered` ou `failed`), `attempts`, `last_attempt_ms`, `next_attempt_ms` et `last_status`. La page
HTML est hors de `/api` : un navigateur qui suit un lien reçu par e-mail sans session est envoyé se
connecter.

**À la demande.** Le corps est un objet JSON de 32 Kio au plus, avec la règle de même origine et le
type de contenu JSON des autres écritures :

| Champ                       | Fait                                                                                   |
|-----------------------------|----------------------------------------------------------------------------------------|
| `period`                    | Obligatoire : `day`, `week` ou `month`                                                 |
| `at`                        | Un jour quelconque de la période, `yyyy-MM-dd`, à partir de 1900 ; par défaut la dernière période close |
| `environment`, `source_id`  | Comme sur `/api/recap` ; un inconnu est `400 Unknown environment or source_id.`        |
| `service`, `grouping`       | Une valeur, une chaîne, comme sur `/api/recap`                                         |
| `services`, `groupings`     | Plusieurs valeurs, un tableau de chaînes, 50 au plus                                   |
| `lang`                      | `en` (par défaut) ou `fr`, la langue des pages du rapport ; sinon `400 lang must be en or fr.` |

Chaque chaîne fait de 1 à 256 caractères sans caractère de contrôle. Un filtre se donne sous une
seule forme : `service` à côté de `services`, ou `grouping` à côté de `groupings`, est un `400`, tout
comme un tableau qui contient autre chose que des chaînes ou plus de 50 valeurs. Absent et `null`
veulent dire aucun filtre. Les `filters` du rapport se lisent alors comme `GET /api/recap` les
renvoie. Une période qui n'est pas terminée avant aujourd'hui est `400 A report covers a closed period; pick a date in an earlier one.`
Le rapport est construit avec les copies que l'appelant lit sous `findings.read`, comme
`GET /api/recap`, et stocké au nom de l'appelant avec les deux vues et sans livraison. Un appelant que
le Hub ne sait pas nommer reçoit `403`, une requête d'un autre site `403`, un mauvais type de
contenu `415`, un corps de plus de 32 Kio `413`. Un créateur garde au plus 20 rapports à la
demande : en générer un de plus retire son plus ancien, et chacun est purgé
`Hub:Recaps:OnDemandRetention` (30 jours par défaut) après sa génération. Tant que toutes les places
de calcul du récap sont prises, la requête reçoit le `503` décrit sous [Recap](#recap).

**Qui lit quoi.** Un détenteur de `recaps.read` lit tous les rapports. Tout autre appelant avec
`findings.read` lit ceux qu'il a générés, reconnus au sujet immuable du compte
(`Hub:Auth:SubjectClaim`), jamais au nom affiché dans `created_by`, et rien d'autre ; un appelant
sans sujet n'en possède aucun, et un rapport d'abonnement n'a pas de créateur, donc personne ne le
reconnaît. Un rapport que l'appelant
ne peut pas lire reçoit le `404` d'un id inconnu, avec le même corps, sur les trois routes qui en
nomment un ; la liste répond `403 {"detail":"You may not read recap reports."}` à un appelant qui ne
détient aucune des deux permissions, et seulement ses propres rapports sinon.

**La page.** `Content-Type: text/html; charset=utf-8`,
`Content-Disposition: inline; filename="perf-sentinel-recap-<from>-<view>.html"`,
`Cache-Control: no-store`, `X-Content-Type-Options: nosniff` et une `Content-Security-Policy` qui
n'autorise que les deux scripts en ligne de la page, par empreinte. La page est dans la `language` du
rapport. `?lang=en` ou `?lang=fr` la rend dans l'autre, puisque le texte s'écrit au moment de servir la
page, et toute autre valeur est ignorée. `pilotage` est la projection de
pilotage du snapshot stocké, faite au moment de servir la page, avec deux coupes que l'écran en
direct ne fait pas. Une ligne sans libellé ne montre aucun endpoint : son titre se lit « An unnamed
step in » suivi du service, avec « Name it in the Hub to see it here. » dessous. Partout où une
ligne de pilotage nomme son service, elle prend le nom métier du service quand quelqu'un en a donné
un (`An unnamed step in Payment`, `in Payment`, et `Scope: Payment` pour un filtre de service). Le
responsable d'une action est le nom qu'une personne lit (`Alice Martin` pour `alice.martin@acme.com`
ou `Alice.Martin@Acme.com`, `Alice` pour `Alice <alice@acme.com>`), et l'identité derrière (un
e-mail, un nom `local:`, un sujet) n'est ni dans le texte, ni dans un `title`, ni dans l'îlot de
données. Un responsable dont il ne reste aucun nom une fois l'e-mail retiré n'apparaît pas. Aucune
des deux pages n'a le responsable d'un ticket Jira comme identité. `pilotage` réduit `jira` à
`issue_key` et `category`, comme le webhook, et le dit en texte à côté de l'action, sans lien :
`Suivi dans Jira : OPS-12, en cours`. `tech` garde `issue_key`, `url`, `state` et `category` du
ticket, avec le responsable comme le nom qu'une personne lit, de la façon dont un responsable d'action
se lit dans `pilotage`. La page `tech` garde l'identité d'un responsable d'action au survol. Un id qui n'est pas 32 caractères hexadécimaux minuscules, un
id inconnu et une vue que le rapport ne contient pas sont tous `404`. Les rapports sont purgés après
`Hub:Recaps:Retention`.

## Cartes à partager

Une carte à partager est une image (PNG, SVG ou JPEG XL) ou un PDF des résultats d'une période
close, que le moteur dessine et signe, pour qu'un lecteur hors du Hub puisse la vérifier. Cette section commence par
la clé de signature ; voir [OPERATIONS-FR.md](OPERATIONS-FR.md#clés-des-cartes-à-partager) pour
l'endroit où elle vit et la façon de la publier. Les routes n'existent que lorsque
`Hub:Cards:Organisation` est posé : sinon chacune répond `404`.

| Route                            | Fait                                                                 |
|----------------------------------|----------------------------------------------------------------------|
| `GET /api/cards/keys`            | Toutes les clés, la plus ancienne d'abord, et les lignes à publier   |
| `POST /api/cards/keys/rotate`    | Retire la clé courante et fait fabriquer une nouvelle par le moteur  |
| `POST /api/cards/keys/revoke`    | Révoque une clé à partir du premier jour où elle a pu fuiter         |

Les trois routes répondent le même objet :

```json
{"record_name": "_perf-sentinel.example.com",
 "keys": [{"fingerprint": "ps1:…", "public_key": "…", "from": "2026-10-30", "to": null,
           "revoked": null, "current": true, "dns": "v=ps1; k=ps1:…; from=2026-10-30"}],
 "well_known": "{\n  \"keys\": [\n …"}
```

`from` est le jour UTC où la clé a été fabriquée, `to` celui où elle a été retirée (`null` tant
qu'elle est courante), `revoked` le jour donné à la révocation. `dns` est l'enregistrement TXT de
cette clé sous `record_name`, qui vaut `null` quand `Hub:Cards:Domain` n'est pas posé.
`well_known` est le fichier `/.well-known/perf-sentinel-key` entier, indenté avec des fins de
ligne `\n`, à servir tel quel. Lire les clés n'en fabrique jamais : une liste `keys` vide dit que
la première carte la fabrique.

`POST /api/cards/keys/revoke` prend `{"fingerprint": "ps1:…", "revoked": "yyyy-MM-dd"}`, 1 Kio au
plus. `revoked` n'a pas de valeur par défaut : donnez le premier jour où la clé a pu fuiter,
publié avec la clé comme `revoked`. Chaque carte que la clé a signée se lit alors révoquée, quel
que soit son jour. Absent ou pas un jour `yyyy-MM-dd`,
c'est `400 Give the first day the key may have leaked.` ; un jour antérieur à la fabrication de la
clé ou postérieur à aujourd'hui (UTC) donne
`400 The revocation date must lie between the key's creation and today.` ; une empreinte inconnue
donne `404`. Une clé retirée peut être révoquée, et garde son `to`.

Le Hub juge une requête dans cet ordre : cartes désactivées `404` ; un appelant que le Hub ne sait
pas nommer `403` ; sur les deux `POST`, la règle de même origine et le type de contenu JSON des
autres écritures (`403`, `415`) ; un appelant sans `access.admin`
`403 You may not manage the card signing key.`. Une rotation avec un moteur sans sous-commande
`card` donne `503 This Hub's engine cannot make cards yet.`, et une dont le moteur répond hors
contrat ou au-delà de 30 secondes donne `502`. Une rotation partage la limite des rendus de cartes
et peut répondre le `503` d'occupation décrit sous [Faire une carte](#faire-une-carte).

### Faire une carte

| Route                            | Fait                                                                 |
|----------------------------------|----------------------------------------------------------------------|
| `GET /api/cards/options`         | Ce que l'écran montre avant toute signature : le refus de la période, le périmètre signé, les corrections |
| `POST /api/cards/render`         | Calcule les chiffres, fait signer et dessiner la carte par le moteur, répond le fichier |
| `POST /api/cards/attachment`     | Dessine la carte en PNG et vérifie son rattachement DNS              |

**Options.** La requête prend `period` (obligatoire : `week`, `month`, `quarter`, `semester` ou
`year`), `at` (un jour quelconque de la période, `yyyy-MM-dd`, par défaut la dernière période
close), `environment` et `source_id`. Une période encore en cours est lue, pas refusée : la réponse
porte son refus, pour que l'écran dise pourquoi avant qu'on demande une carte. Une requête invalide
donne `400`. La réponse :

```json
{"period": {"kind": "month", "from": "2026-10-01", "to": "2026-10-31"}, "period_name": "October 2026",
 "refusal": null, "refusal_text": null, "restart_days": 0, "sampled_permille": 1000,
 "environment": "prod", "sources": ["prod-eu"], "previous_complete": true,
 "previous_whole": true, "confirmed_fixes_count": 1,
 "fixes": [{"signature": "…", "finding_type": "n_plus_one_sql", "service": "order-svc",
            "endpoint": "GET /orders", "plain": "…", "done_at_ms": 1792058400000,
            "before_fix_ops": 1900, "before_period_name": "September 2026", "label": "Order list"}],
 "default_signature": "…", "org": {"name": "Acme", "domain": "acme.example"},
 "equivalence_country": "fr"}
```

`refusal` est la raison propre à la période (ci-dessous) et `refusal_text` sa phrase, celle que
répondrait un rendu. `sources` est le périmètre signé : les sources demandées qui ont enregistré
quelque chose sur la période. `previous_complete` vaut `false` quand une carte collective laisse
de côté sa comparaison avec la période d'avant, et `previous_whole` dit pourquoi : `false` quand
cette période n'est pas entière, `true` quand l'une de ses corrections est passée à done avant que
le Hub garde le détail des corrections. `confirmed_fixes_count` est le nombre que compte une carte
collective. `fixes` sont les corrections confirmées qu'une histoire peut raconter, celles dont la
carte peut imprimer les noms, avec le libellé de l'endpoint quand il en a un. `equivalence_country` est le pays par défaut du Hub, `Hub:Cards:Country` ou `fr`, celui dont part l'écran.

**Rendu et rattachement.** Le corps est un objet JSON, 4 Kio au plus, avec la règle de même
origine et le type de contenu JSON des autres écritures :

| Champ                       | Fait                                                                                   |
|-----------------------------|----------------------------------------------------------------------------------------|
| `angle`                     | Obligatoire : `story`, `curve` ou `collective`                                         |
| `period`                    | Obligatoire : `week`, `month`, `quarter`, `semester` ou `year`                         |
| `at`                        | Un jour quelconque de la période, `yyyy-MM-dd`, depuis 1900 ; par défaut la dernière période close |
| `environment`, `source_id`  | Le périmètre ; un inconnu donne `400 Unknown environment or source_id.`                |
| `signature`                 | Histoire seulement : la correction à raconter ; par défaut celle au plus gros volume d'avant |
| `title`, `team`             | Texte libre, 1 à 48 caractères                                                         |
| `label`                     | Histoire seulement, texte libre, 1 à 80 caractères                                     |
| `lang`                      | `en` (par défaut) ou `fr`                                                              |
| `equivalence_country`       | `fr`, `gb` ou `us`, le pays de l'équivalence de la carte ; par défaut `Hub:Cards:Country`, sinon `fr`. Sinon `400 equivalence_country must be fr, gb or us.` |
| `format`                    | `png` (par défaut), `svg`, `jxl` ou `pdf` (le carrousel) ; la vérification du rattachement dessine toujours un PNG |

Les champs libres sont rognés, et un champ vide est laissé de côté. Un champ plus long que sa
borne, ou qui porte un caractère de contrôle ou de format (un forçage de direction, une espace de
largeur nulle), donne `400`. Un champ qui contient `{"content_sig":"`, le texte que le fichier de la
carte garde pour sa signature, donne
`400 <name> cannot contain {"content_sig":", the text the card file keeps for its signature.`, la
règle que suivent aussi les noms de service, d'endpoint, d'environnement et de source. Toute autre
clé, `figures`, `org`, `scope` ou `generated_at_ms` par
exemple, donne
`400 Only angle, period, at, environment, source_id, signature, title, team, label, lang, equivalence_country and format may be sent: the figures come from the Hub.`
Une période qui ne s'est pas terminée avant aujourd'hui donne
`400 A card covers a closed period. Pick an earlier one.`, `signature` ou `label` sur un autre
angle `400 signature and label belong to a story card.`

**Refus.** Une carte que les chiffres ne permettent pas donne `422` avec une phrase en `detail`, la
même que les options portent en `refusal_text`. Les raisons : `open_period`, `uncovered_days`,
`open_day`, `overflow` (la période n'est pas entière), `previous_uncovered_days`,
`previous_open_day`, `previous_overflow` (une courbe dont la période d'avant n'est pas entière),
`no_confirmed_fix`, `unknown_fix`, `unprintable_fix` (une histoire dont le nom de service ou
d'endpoint ne peut pas s'imprimer sur la carte), `no_total_io` (pas d'activité totale pour tracer
la courbe), `curve_needs_whole_sources` (l'appelant ne lit qu'une partie d'une source),
`unprintable_scope` (un nom de source ou d'environnement que la carte ne peut pas imprimer),
`scope_too_long` (les noms d'environnement et de sources, joints par `", "`, dépassent 120
caractères, la borne du moteur sur la ligne de périmètre) et `unkept_fixes` (une collective dont
la période compte une correction passée à done avant que le Hub garde le détail des corrections,
que son total laisserait de côté). Le moteur peut encore refuser ce que le
Hub a envoyé :

| Raison du moteur                              | Réponse                                                                                                                       |
|-----------------------------------------------|-------------------------------------------------------------------------------------------------------------------------------|
| `unsupported_characters` sur un champ libre   | `422 The card's font cannot draw a character of this field. Remove it, or write it another way.` avec `"field": "title"`, `"team"` ou `"label"` |
| `unsupported_characters` sur l'organisation   | `422 The card's font cannot draw a character of the organisation's name. Ask an administrator to change Hub:Cards:Organisation.` |
| `compact_too_large`                           | `422 The card's QR code cannot hold this organisation's domain. Ask an administrator for a shorter Hub:Cards:Domain.`        |
| `unsupported_language`                        | `422 This Hub's engine cannot print cards in this language yet.`                                                              |
| tout le reste, une ligne hors contrat, 45 s   | `502 The engine could not render this card.`                                                                                  |

**Le fichier.** `200` avec `Content-Type: image/png`, `image/svg+xml`, `image/jxl` ou `application/pdf`,
`Content-Disposition: attachment; filename=perf-sentinel-card-<kind>-<from>.<format>`,
`Cache-Control: no-store` et `X-Content-Type-Options: nosniff`. Un SVG porte aussi
`Content-Security-Policy: default-src 'none'; sandbox` : ouvert directement depuis son URL, il
n'exécute aucun script et ne charge rien. La première carte fabrique la clé
de signature. Le Hub écrit `card.json` et une copie de la clé privée dans un répertoire temporaire
privé, supprimé ensuite, et la clé n'apparaît jamais sur une ligne de commande.

**Rattachement.** `409 Set Hub:Cards:Domain to check an attachment.` sans domaine. Sinon le Hub
dessine la carte en PNG et lance `verify-card --online`, qui lit l'enregistrement TXT via
`cloudflare-dns.com` et `https://<domain>/.well-known/perf-sentinel-key`. La réponse est le verdict
du moteur, les grands chiffres de la carte tels que signés et ce que la vérification a joint :

```json
{"integrity": "ok", "content": "intact", "level": 2, "domain": "acme.example", "key": "current",
 "reason": null,
 "figures": {"angle": "curve", "period": {"kind": "month", "from": "2026-09-01", "to": "2026-09-30"},
             "before_fix_period": null, "cited_ops": null, "cited_ms": null, "before_fix_ops": null,
             "threshold_ops": null, "threshold_ms": null, "last_waste_permille": 83,
             "previous_waste_permille": 200, "confirmed_fixes_count": null, "services_count": null},
 "contacted": ["cloudflare-dns.com", "acme.example"]}
```

`content` dit si le fichier est celui qui a été signé : `intact`, ou `modified` avec la raison
`content_modified` et `figures` à null. `figures` porte les noms du moteur, valeurs exactes, `null`
quand l'angle n'en a pas : `period`, `before_fix_period`, `cited_ops` ou `cited_ms`,
`before_fix_ops`, `threshold_ops` ou `threshold_ms`, `last_waste_permille`,
`previous_waste_permille`, `confirmed_fixes_count`, `services_count`. Une ligne de verdict hors
contrat (une de ses clés absente, un `content` autre que `intact`, `modified` ou `not_checked`, des
chiffres sans leur angle ou leur période), ou aucune en 20 secondes, donne `502`.

**Qui peut.** Le Hub juge ces trois routes dans cet ordre : cartes désactivées `404` ; un appelant
que le Hub ne sait pas nommer
`403 The Hub does not know who is asking, and a card is made in somebody's name.` ; sur les deux
`POST`, la règle de même origine et le type de contenu JSON (`403`, `415`) ; aucun `cards.write`
nulle part `403 You may not create cards.` ; aucun `findings.read` nulle part `403` ; un moteur
sans la sous-commande `card`
`503 This Hub's engine cannot render cards: it needs a perf-sentinel release with the card subcommand.`
Puis le périmètre : les sources demandées que les deux permissions atteignent, ou
`403 You may not create cards for these sources.` quand il n'en reste aucune. Une correction sur un
service que l'appelant ne lit pas est laissée de côté, et la courbe, tracée sur des totaux de tout
le démon, ne garde que les sources que les deux permissions tiennent entières.

**Occupé.** Au plus `Hub:Cards:MaxConcurrentRenders` cartes font tourner le moteur en même temps
(2 par défaut). Une fois tous les contrôles ci-dessus passés, un rendu, une vérification de
rattachement ou une rotation de clé qui les trouve toutes en cours donne
`503 Another card is being made. Try again in a few seconds.` avec `Retry-After: 5`, sans file
d'attente. Le `503` du moteur sans `card` ne porte pas de `Retry-After`, c'est ainsi qu'un client
distingue les deux.

## Actions

Une action dit qui travaille sur un finding et où il en est. Le Hub la tient lui-même :
rien n'est écrit sur un daemon. Elle est globale à la signature, comme un acquittement, donc
un finding vu dans deux sources porte une seule action. Deux routes l'écrivent, avec un
corps JSON, et aucune n'est jamais ouverte : sous `Hub:Auth` elles demandent une session.

| Endpoint             | Corps                                                           | Effet                                       |
|----------------------|-----------------------------------------------------------------|---------------------------------------------|
| `POST /api/actions`  | `{"signature":"…","take":true}` ou `{"signature":"…","status":"…","owner":"…"}` | Déclare l'action sur un finding             |
| `PATCH /api/actions` | `{"signature":"…","take":true}` ou `{"signature":"…","status":"…","owner":"…"}` | Change le statut ou le responsable de celle-ci |

- `status` vaut `todo`, `in_progress` ou `done`. Rien n'est mis à `todo` par défaut.
- `owner` est une chaîne de 1 à 256 caractères sans caractère de contrôle. `null` sur un
  `PATCH` l'efface.
- `take: true` fait de l'appelant le responsable. Sur un `POST`, il tient aussi lieu de
  `status: "in_progress"` ; sur un `PATCH`, il reprend l'action à qui la tenait et garde son
  statut. Il ne se combine ni avec `status` ni avec `owner`.
- Un `POST` exige `take: true` ou un `status`, et un `owner` seul ne suffit pas :
  `400 {"detail":"An action needs a status or take."}`. Un `PATCH` exige un `status`, un
  `owner` ou `take`. Un `by` dans le corps est ignoré : le Hub nomme lui-même l'appelant.
- Quiconque peut écrire l'action peut en changer le responsable : la reprendre, l'effacer,
  le sien ou celui d'un autre, ou y mettre une autre personne. Chaque changement est un
  événement qui nomme son auteur.

Le Hub juge une requête dans cet ordre, et une requête qu'il refuse n'écrit rien.

1. **L'appelant.** Comme pour un acquittement, l'utilisateur connecté, ou l'en-tête du proxy
   quand `Hub:AckRelay:TrustIdentityHeader` est posé. Sans personne à nommer, un `403`.
2. **L'origine de la requête.** Les mêmes `403` et `415` qu'un acquittement.
3. **La permission.** Avec le contrôle d'accès, un appelant qui ne détient `actions.write`
   nulle part reçoit `403 {"detail":"You may not act on findings."}` avant que le corps soit
   lu. Un corps de plus de 8 Kio est un `413`.
4. **Le corps.** Un `400` par règle ci-dessus, la signature tenue aux bornes de celle d'un
   acquittement.
5. **Le finding.** Le Hub doit le détenir, et avec le contrôle d'accès l'appelant doit en lire
   une copie, sinon `404 {"detail":"The Hub holds no such finding."}`, exactement la réponse
   d'un finding que l'appelant ne peut pas lire. Un finding lisible que l'appelant ne peut
   pas écrire reçoit un `403`, voir [Avec le contrôle d'accès](#avec-le-contrôle-daccès).
6. **L'écriture.** Un `POST` sur une signature qui a une action est un `409`, et un `PATCH`
   sur une signature qui n'en a pas un `404`. Une écriture que le stockage n'a pas pu prendre
   à temps est un `503` avec `Retry-After: 1`.

Un `POST` répond `201` et un `PATCH` `200`, avec l'action telle qu'elle est désormais :

```json
{"signature": "n_plus_one_sql:order-svc:…", "status": "done", "owner": "ada@example.com",
 "owner_display": "Ada Lovelace", "created_by": "ada@example.com", "created_at_ms": 1760000000000,
 "updated_at_ms": 1760003600000, "done_at_ms": 1760003600000}
```

`owner_display` est le nom que le fournisseur d'identité donne à l'appelant qui a pris le
finding, ou `null` : un appelant par en-tête de proxy ou par jeton n'en a pas, et un `owner`
posé par le corps est saisi à la main, il l'efface. Un changement de statut ou le même
responsable le garde. Les événements le portent aussi. Il est affiché, jamais jugé.
`done_at_ms` est posé quand l'action entre dans `done` et effacé quand elle en sort. Chaque
changement de statut ou de responsable ajoute un événement, avec le statut quitté, celui
atteint, le responsable, l'appelant et l'heure. Les événements ne sont jamais réécrits, et ni
l'action ni ses événements ne sont purgés avec le finding : une action survit à la rétention
du finding sur lequel elle a été déclarée, pour qu'un récapitulatif puisse encore dire si le
correctif a tenu. Une action qui entre dans `done` garde aussi le finding tel qu'il était à ce
moment, depuis la copie la plus récente que l'appelant lit, pour la carte à partager. Il n'est
jamais servi, survit à la purge du finding et disparaît quand l'action sort de `done`. Un
`PATCH` qui ne change rien n'ajoute rien. Chaque refus que le Hub
formule lui-même porte `{"detail":"…"}`.

### Le lien Jira

Avec `Hub:Jira` posé, une action peut suivre un ticket Jira, voir
[CONFIGURATION-FR.md](CONFIGURATION-FR.md#lien-jira). Sans lui, les routes ci-dessous n'existent pas
et `/api/status` ne dit rien de Jira. `POST /api/actions` est inchangé et dépose toujours une action
sans ticket, sauf pour un finding membre d'une autre action (voir `join` plus bas), qui n'en a pas à
lui : `409 action_exists`. `PATCH /api/actions` est inchangé aussi, sauf sur une action qui suit un
ticket ou dont le ticket est en cours de création. Une fois l'appelant, le corps et le finding
vérifiés, de sorte qu'un `400` ou un `404` passe avant, ce `PATCH` est un `409` avec le code
`action_linked` et `This action follows its Jira ticket; change it in Jira.`, puisque Jira porte son
statut, ou `409 jira_link_pending` tant que le ticket est en cours de création.

**`GET /api/status`** gagne `jira` et `email` :

```json
{"jira": {"enabled": true, "base_url": "https://example.atlassian.net/", "last_error": null,
          "last_success_at_ms": 1760003600000},
 "email": "ada@example.com"}
```

`base_url` est le site que les liens des tickets ouvrent. `last_error` est le code de problème de
l'échec qui dure, `jira_unauthorized`, `jira_forbidden`, `jira_unreachable` ou `jira_rate_limited`, et `null` depuis que
Jira a répondu à la synchronisation. `last_success_at_ms` dit quand il l'a fait, `null` avant la
première fois. Tant qu'un échec dure, les actions gardent leur dernier statut connu. `email` est
l'e-mail de l'appelant, tiré de la revendication d'e-mail de la session ou, quand
`Hub:Auth:IdentityClaim` vaut `email`, de l'identité elle-même, et il est absent quand le Hub n'en a
pas. La boîte de dialogue de "Prendre" cherche dans Jira avec lui.

**`POST /api/actions/jira`** ouvre, lie, reprend ou rejoint un ticket. Le corps est du JSON :

| Champ              | Requis par  | Est                                                                                                       |
|--------------------|-------------|-----------------------------------------------------------------------------------------------------------|
| `signature`        | tout mode   | La signature du finding, telle que `/api/findings` la donne                                               |
| `mode`             | tout mode   | `take`, `assign`, `link`, `resume` ou `join`                                                              |
| `project`          | facultatif  | Une clé de projet Jira. Sinon la route du service du finding, sinon `Hub:Jira:DefaultProject`             |
| `assignee_id`      | facultatif  | La personne à qui va le nouveau ticket : le `id` d'une entrée de `GET /api/jira/assignable`, 256 caractères au plus |
| `issue_key`        | `link`      | La clé d'un ticket, comme `OPS-12`                                                                        |
| `action_signature` | `join`      | La signature du jumeau dont l'action est rejointe par le finding                                          |
| `create_anyway`    | facultatif  | `true` pour ouvrir un nouveau ticket bien qu'un jumeau du finding en ait un. `false` par défaut           |

- **`take`** ouvre un ticket pour le finding et dépose son action en cours, avec l'appelant pour
  responsable. Un finding dont l'action n'a pas de ticket, ou a un lien rompu, en reçoit un sans
  changement de statut : l'appelant en devient le responsable.
- **`assign`** fait de même sans nommer l'appelant responsable. L'action est déposée à faire, et le
  ticket va à la personne que `assignee_id` nomme, s'il y en a une. Jira porte alors qui y travaille.
- **`link`** relie le finding à un ticket que quelqu'un a ouvert à la main. Le Hub le demande
  d'abord à Jira, et l'action prend le statut du ticket tout de suite plutôt qu'à la prochaine
  lecture. Un finding sans action en reçoit une. Une action terminée est refusée, sauf celle que le
  moteur contredit ou qui est revenue, jugée comme `resume` la juge : c'est ainsi qu'un ticket créé
  par un `resume` sans réponse de Jira est rattaché à l'action, qui repasse alors à faire avec un
  événement, comme un `resume` la laisse.
- **`resume`** ouvre un nouveau ticket pour une action terminée que le moteur contredit ou qui est
  revenue, sur toutes les sources et jugée comme le récap la juge : à partir du jour terminé plus
  `Hub:Jira:GraceDays` tant qu'elle suit un ticket, du jour terminé lui-même sinon. Il relie le nouveau ticket à l'ancien par un lien Jira de type `Relates`, et l'action
  repasse à faire et suit le nouveau ticket. L'ancienne clé reste dans les événements de l'action.
  Une correction faite dans le Hub avant Jira, ou dont le ticket est rompu, n'a pas d'ancien
  ticket : le nouveau dit plutôt quand elle a été faite.
- **`join`** fait du finding un membre de l'action de son jumeau, pour qu'il suive ce ticket. Deux
  signatures sont jumelles quand elles partagent le service, l'endpoint et le hash du gabarit et ne
  diffèrent que par le type du finding, sinon `400`. L'action du jumeau doit suivre un ticket.

Le Hub fait aussi grandir une action de lui-même. À chaque lecture de Jira, un jumeau ou un
successeur de filiation que le Hub a vu pour la première fois après la pose du lien (selon le
`first_seen_ms` du finding) et sans action propre devient membre de l'action, et aucun ticket n'est
créé. Un jumeau déjà là au moment du lien reste tel quel : un `take` sur lui répond `409
jira_twin_linked`, puis `join` ou `create_anyway`. Le verdict du moteur est alors jugé sur les signatures de tous ses membres.

Une réponse est `201` quand un ticket a été créé (`take`, `assign`, `resume`) et `200` sinon, avec
l'action telle que `POST /api/actions` la répond, plus `jira` dès qu'elle suit un ticket :

```json
{"signature": "n_plus_one_sql:order-svc:…", "status": "in_progress", "owner": "ada@example.com",
 "owner_display": "Ada Lovelace", "created_by": "ada@example.com", "created_at_ms": 1760000000000,
 "updated_at_ms": 1760000000000, "done_at_ms": null,
 "jira": {"issue_key": "OPS-12", "url": "https://example.atlassian.net/browse/OPS-12",
          "state": "linked", "category": null}}
```

`state` vaut `linked`, ou `broken` quand Jira ne montre plus le ticket, ce qui rend l'action de
nouveau manuelle avec son dernier statut. `category` est la catégorie de statut du ticket telle que
Jira la donne : `new` se lit à faire, `indeterminate` en cours et `done` terminé, et le Hub compare
cette clé, jamais le nom du statut. `category` vaut `null` jusqu'à la première lecture, toutes les
`Hub:Jira:PollInterval`, et `read_at_ms`, l'heure de cette lecture, est absent jusque-là, comme
`assignee_display` tant que le ticket n'a pas de responsable. La clé et la page sont celles du
ticket tel que lu en dernier : un ticket déplacé vers un autre projet est suivi sous sa nouvelle clé.
`jira` est absent pour une action sans ticket, et `GET /api/recap` le porte sur chaque `action` de la
même façon. Là, et dans le résultat d'une tâche de récap, `jira` est lu à l'envoi de la réponse, tandis
que le reste d'un récap gardé reste tel qu'il a été calculé : une lecture du ticket qui l'a trouvé
inchangé déplace `read_at_ms` sans recalculer le récap. Un rapport figé garde le ticket tel qu'il a
été figé.

Le Hub juge une requête dans l'ordre d'une action et avant de rien demander à Jira : l'appelant
(`403 unknown_caller`), l'origine de la requête (`403`, `415`), `actions.write` (`403
actions_forbidden`), le corps (`400`, `413` au-delà de 8 Kio), puis le finding (`404
unknown_finding`, `403 action_read_only`). Il refuse ensuite avec :

| Réponse                          | Quand                                                                                                                                                    |
|----------------------------------|----------------------------------------------------------------------------------------------------------------------------------------------------------|
| `400 invalid_request`            | Une règle du corps. Aucun projet donné, routé ni par défaut : `project is required: the service has no Jira route and Hub:Jira:DefaultProject is unset.`. Un `join` de signatures qui ne sont pas jumelles |
| `404 no_action`                  | `resume`, ou `join` vers un finding qui n'a pas d'action                                                                                                  |
| `409 action_exists`              | Le finding appartient déjà à une action autre que celle demandée, comme membre d'une autre, ou a reçu une action propre pendant son `join`. Le second de deux `take` simultanés reçoit ce code ou `409 jira_link_pending`, avant tout appel à Jira, donc un seul ticket est créé |
| `409 action_done`                | `take`, `assign` ou `link` sur une action terminée. Elle garde son verdict, et `resume` s'offre si le moteur la contredit ou si elle est revenue, `link` aussi alors |
| `409 action_linked`              | L'action suit déjà un ticket                                                                                                                              |
| `409 jira_link_pending`          | Un ticket est en cours de création pour l'action, ou un `resume` la concernant tourne ; un `link` qui la reprend répond de même alors. Réessayez dans un instant                                           |
| `409 jira_twin_linked`           | `take` ou `assign` sur un finding sans action dont le jumeau suit un ticket. Le corps ajoute `issue_key` et `action_signature` : rejoignez-le avec `join`, ou répétez avec `create_anyway: true` |
| `409 action_not_resumable`       | `resume` d'une action qui n'est pas terminée, que le moteur ne contredit pas et qu'il ne voit pas revenir, dont le ticket est en cours de création, ou dont le Hub n'a pas lu le ticket depuis qu'il est lié |
| `409 action_not_linked`          | `join` vers une action qui ne suit aucun ticket                                                                                                            |
| `422 jira_issue_not_found`       | `link` : Jira ne connaît pas ce ticket, ou le compte du Hub ne le voit pas                                                                                 |
| `422 jira_rejected`              | Jira a refusé la requête, par exemple un champ obligatoire absent du ticket. `detail` est l'explication de Jira elle-même, 500 caractères au plus, sans URL, en-tête ni jeton |
| `502 jira_unauthorized`          | Jira a refusé le jeton du Hub, qui a peut-être expiré                                                                                                       |
| `502 jira_forbidden`             | Le compte Jira du Hub n'a pas le droit de faire cela                                                                                                        |
| `502 jira_unreachable`           | Jira n'a pas répondu dans `Hub:HttpTimeout`, ou a répondu `5xx`                                                                                             |
| `503 jira_rate_limited`          | Jira a répondu `429` : il n'a rien traité. `Retry-After` reprend le sien, en secondes et 300 au plus, quand il en a envoyé un. Réessayez alors               |

Un refus n'écrit rien, sauf le `502 jira_unreachable` d'un `take` ou d'un `assign`. Le ticket peut
alors exister, donc le Hub garde l'action réservée : un autre `take` répond `409 jira_link_pending`
pendant au moins 10 minutes. Le premier passage de synchronisation après cela rend l'action de
nouveau manuelle, avec son statut et sans lien, et `link` rattache le ticket si Jira l'a créé. Un
`resume` ne réserve rien : après un `502 jira_unreachable`, regardez dans Jira avant de réessayer, et
rattachez avec `link` un ticket qu'il a créé. L'écran le dit dans les deux cas, le ticket a peut-être
été créé.

**`GET /api/jira/assignable?project=OPS&query=ada`** liste les personnes à qui un ticket du projet
peut aller, pour un appelant que le Hub sait nommer et qui détient `actions.write` quelque part.
`project` est une clé de projet Jira et `query` compte de 1 à 64 caractères sans caractère de
contrôle, sinon `400 invalid_request`. La réponse est `[{"id": "…", "display": "Ada Lovelace"}]`,
`id` étant l'identifiant de compte sur Cloud et le nom d'utilisateur sur Data Center, et ce que
`assignee_id` prend. Les refus de Jira eux-mêmes sont ceux du tableau ci-dessus.

**`GET /api/jira/routes`** répond `{"default_project": "OPS", "routes": [{"service": "checkout-api",
"project": "SHOP"}]}` : le projet où s'ouvrent les tickets de chaque service, par nom de service, et
`Hub:Jira:DefaultProject` (`null` s'il n'est pas posé), sur lequel retombe un service sans route.
Il exige `labels.write` quelque part, sinon `403 jira_routes_forbidden`. Avec le contrôle d'accès,
un appelant liste les services qu'il peut router, comme pour le nom d'un service.

**`PUT /api/jira/routes`** prend `{"service": "checkout-api", "project": "SHOP"}`, et `null` comme
projet pour revenir au défaut. Un corps sans `project` est un `400`. Il répond `204`, et se juge
comme le nom d'un service, sur chaque copie de chaque finding du service : `404 unknown_service`
quand l'appelant n'en lit aucune, `403 jira_route_read_only` quand il en lit une qu'il ne peut pas
router, et avant cela `403 unknown_caller`, les `403` et `415` d'une origine, `403
jira_routes_forbidden`, `400` et `413`.

## Libellés d'endpoint

Un libellé est ce qu'une personne appelle un endpoint, en mots du métier (`Showing a cart` pour
`checkout-api` `GET /api/cart/{id}`). Il appartient à un couple `(service, endpoint)` pour tout
le Hub, quelle que soit la source qui détient les findings, et le recap l'affiche comme titre
d'une ligne. Le nom d'un service fait de même pour un service entier (`Payment` pour
`checkout-api`), une fois pour toutes ses étapes, et le recap l'affiche partout où une ligne
nomme son service. Deux routes les écrivent, chacune avec un corps JSON, et aucune n'est
ouverte : sous `Hub:Auth` les deux demandent une session.

| Endpoint                   | Corps                                                     | Effet                            |
|----------------------------|-----------------------------------------------------------|----------------------------------|
| `PUT /api/labels`          | `{"service":"…","endpoint":"…","label":"Showing a cart"}` | Le pose, le remplace ou l'efface |
| `PUT /api/labels/services` | `{"service":"…","label":"Payment"}`                       | Le pose, le remplace ou l'efface |

- `service` et `endpoint` sont ceux du finding, de 1 à 1024 caractères sans caractère de
  contrôle, tels qu'ils se lisent dans `/api/findings` (`endpoint` est son `source_endpoint`).
- `label` est rogné, puis de 1 à 80 caractères sans caractère de contrôle ni caractère de
  format (un forçage de sens comme U+202E, un caractère sans chasse). `null`, ou un libellé qui
  ne contient plus rien une fois rogné, l'efface. Un corps sans `label` est un
  `400 {"detail":"A label needs a label value; send null to remove it."}`.
- `PUT /api/labels/services` nomme un service entier, une fois pour toutes ses étapes : les
  lignes de pilotage du récap disent `in Payment` plutôt que `in checkout-api`, et une étape sans
  nom se lit `An unnamed step in Payment`. Elle prend `service` et `label` sous les mêmes règles,
  et se juge sur chaque copie de chaque finding de ce service : `404 {"detail":"The Hub holds no
  finding of this service."}` quand l'appelant n'en lit aucune.
- Le Hub juge la requête comme une action : l'appelant d'abord (personne à nommer, un `403`),
  puis l'origine (`403`, `415`), la permission, le corps (`400`, ou `413` au-delà de 8 Kio),
  l'endpoint (`404` quand le Hub ne détient aucun finding là que l'appelant lit, `403` quand il
  en lit un qu'il ne peut pas nommer), puis l'écriture (`503` avec `Retry-After: 1` quand le
  stockage n'a pas pu la prendre à temps). Une requête qu'il refuse n'écrit rien.

Il répond `204`, sans corps.

## API d'analyse

Une analyse est un run du binaire perf-sentinel contre une source configurée, produisant
le dashboard HTML autonome que rend le moteur.

| Endpoint                 | Fait                                                                                   |
|--------------------------|----------------------------------------------------------------------------------------|
| `POST /api/analyses`     | Prend `{"source_id": "...", "request": {...}}`, répond `202` avec l'identifiant du run |
| `GET /api/analyses`      | Liste les runs récents, le plus récent d'abord                                         |
| `GET /api/analyses/{id}` | Renvoie un run                                                                         |
| `GET /reports/{id}.html` | Sert le rapport d'un run réussi, depuis la même origine que le reste                   |

La forme de la requête suit le kind de la source : `{}` pour un daemon, qui ne prend aucun
paramètre, `{service, lookback | from_ms + to_ms, max_traces, fetch_concurrency}` pour un backend de traces,
ou `{trace_id}`. Les exclusions propres au moteur sont appliquées avant toute mise en
file, donc une combinaison impossible est refusée plutôt que découverte trois minutes plus
tard sous la forme d'un run échoué. Un `service` fait 1 à 256 caractères sans espace, sans
caractère de contrôle et sans `"`, `=` ni `\` : un `service.name` n'en a jamais besoin, et la
recherche par tags d'un backend de traces les lirait comme de la syntaxe, donc un tel nom vaut
un `400`. Il ne peut pas non plus commencer par `-`, que le moteur lirait comme une option.
`fetch_concurrency` est le nombre de corps de traces que le moteur lit en même temps après une
recherche Tempo, transmis sous la forme `--fetch-concurrency`. C'est un entier de 1 à
`Hub:Analysis:FetchConcurrencyMax`, et un `400` sur une source Jaeger, sur un daemon, en mode ID
de trace, hors de cet intervalle, ou quand c'est un décimal ou une chaîne. Une requête Tempo qui
n'en nomme aucun reçoit `min(16, FetchConcurrencyMax)` quand le moteur est en 0.43.0 ou plus
récent, et la requête stockée le porte, puisque le worker la rejoue sans connaître la version du
moteur. Un moteur plus ancien refuse le drapeau, donc une valeur vaut un `400`
(`fetch_concurrency_unsupported`) qui nomme les deux versions. Une requête Tempo sans valeur en
vaut un aussi quand `FetchConcurrencyMax` est sous 16, parce que ce moteur lirait 16 à la fois
quelle que soit la limite. À partir de 16 elle est mise en file comme avant et rien n'est stocké.
Un run lance du travail au nom de l'appelant, donc
avant la lecture du corps une soumission est tenue à la règle d'un acquittement : un
`Sec-Fetch-Site` autre que `same-origin` vaut un `403` et un type de contenu qui n'est pas
JSON un `415`.

Une soumission fait au plus 64 Kio, au-delà c'est un `413`. Le run stocke la requête
reconstruite à partir des champs ci-dessus et des réglages `detection`, donc une propriété
que le Hub ne lit pas est écartée plutôt que gardée, et `GET /api/analyses` renvoie cette
forme stockée. Au plus quatre runs par `Hub:Analysis:Workers` attendent à la fois (huit par
défaut) : au-delà, une soumission reçoit un `503` avec `Retry-After: 30`, puisque la file se
vide au rythme du moteur. Un `503` avec `Retry-After: 1` signifie toujours que le verrou
d'écriture était pris. Les runs stockés avant cette règle gardent la requête avec laquelle
ils ont été soumis.

### Deux invocations, pas une

Les sous-commandes de query émettent du texte, du JSON ou du SARIF, et seule `report`
écrit du HTML. La source est donc lue vers un JSON de rapport, puis ce JSON est rendu. Une
source daemon saute la première étape, son propre `/api/export/report` en renvoyant déjà
un.

Les deux invocations tournent depuis `Hub:Analysis:ReportDirectory`. Le moteur cherche un
`.perf-sentinel.toml` relatif à son propre répertoire de travail, donc le laisser non
réglé permettrait à un fichier égaré, posé à côté du répertoire depuis lequel le Hub a été
lancé, de décider des seuils de détection de tous les runs.

### Surcharges de détection

Une requête peut porter un objet `detection` qui surcharge les seuils du moteur :
`n_plus_one_min_occurrences`, `window_duration_ms`, `slow_query_threshold_ms`,
`slow_query_min_occurrences`, `max_fanout`, `chatty_service_min_calls`,
`pool_saturation_concurrent_threshold`, `serialized_min_sequential`,
`sanitizer_aware_classification` (une valeur parmi `auto`, `strict`, `always`, `never`)
et, à partir du moteur 0.18.0, `sanitizer_aware_min_cv` (un décimal de `0.01` à `10`).

Les bornes reflètent le validateur du moteur, et `GET /api/status` les publie avec chaque
défaut sous `detection_knobs`. Chaque entrée nomme son `kind` : `integer` et `decimal`
portent `min`, `max` et un `default` numérique, `choice` porte ses `choices` et un
`default` chaîne. Un réglage que la section `[detection]` du moteur sondé ne lit pas est
retiré de la liste et refusé à la soumission par un 400 qui nomme les deux versions,
plutôt qu'écrit dans la configuration du run et refusé par le moteur à l'exécution, si
bien que `sanitizer_aware_min_cv` n'apparaît qu'une fois le binaire embarqué en 0.18.0 ou
plus. Une valeur égale au défaut est écartée plutôt
qu'enregistrée, de sorte qu'un run ne porte que ce qui s'écarte de la configuration
standard. Les surcharges sont écrites dans un TOML propre au run, remis aux deux
invocations via `-c`, et supprimé à la fin du run.

Ces seuils décident de ce qui compte comme un problème, pas de la façon dont le rapport
est écrit. En relever un n'allège pas un run, cela empêche le détecteur de rapporter les
cas les plus petits. C'est pourquoi les comptes de runs aux seuils différents ne sont pas
comparables, et pourquoi le lanceur le dit. Une source daemon n'en prend aucun : elle
détecte avec sa propre configuration, et le Hub ne fait que lire ce qu'elle a trouvé.

### Taille du rapport

Ce n'est pas un réglage. La cible de 5 Mio du sink est une constante privée, sans flag,
sans variable d'environnement et sans clé de configuration. Un rapport bâti depuis une
requête de backend plafonne autour de 4 Mo, parce que la part de ce budget réservée aux
arbres de spans embarqués n'est jamais dépensée : une requête de backend renvoie des
findings, pas des spans. Quand le sink écarte effectivement des findings pour tenir, le
run enregistre combien ont survécu, relu depuis le fichier rendu, et le panneau de
résultat le dit au-dessus du lien.

### Échec et expiration

Chaque échec est l'un de onze codes : `source_unreachable`, `source_auth_failed`,
`source_rejected_request`, `timeout`, `output_too_large`, `binary_failed`,
`fetches_failed`, `engine_out_of_memory`, `invalid_request`, `hub_memory_low`, `internal`.

`fetches_failed` est un run Tempo dont la recherche a trouvé des traces mais dont la plupart
des lectures ont échoué, le plus souvent un querier à court de mémoire : baissez les lectures
simultanées et relancez. Un run où quelques lectures seulement échouent réussit quand même,
et son résumé porte un avertissement `partial_fetch`.

`engine_out_of_memory` est le moteur qui atteint `Hub:Analysis:EngineMemoryLimitMiB` : il
s'est arrêté sur une allocation refusée et le Hub a continué. Demandez moins de traces, ou
relevez le plafond.

`hub_memory_low` est un refus du Hub lui-même. Le moteur tourne dans le conteneur du Hub :
avant chacune de ses deux exécutions, le Hub lit ce que sa cgroup peut encore donner, le
cache de pages récupérable compté comme libre, et fait échouer le run quand c'est sous
`Hub:Analysis:MinFreeMemoryMiB`. Un moteur qui ne tient pas ferait tuer tout le Hub pour
manque de mémoire, avec toutes ses requêtes en cours. Un conteneur sans limite de
mémoire, ou hors cgroup v2, n'est pas vérifié. Le même code nomme un rapport qui n'a
pas tenu dans le tas du Hub lui-même, au-delà de `DOTNET_GCHeapHardLimit`, voir
[OPERATIONS-FR.md](OPERATIONS-FR.md#mémoire).

La sortie d'erreur brute n'est jamais renvoyée : aucune réponse et aucun écran ne la porte.
Elle est lue pour nommer un responsable, puisque "le backend nous a refusés" et "le binaire
a cassé" n'ont pas le même responsable, et cette classification est une heuristique sur un
ensemble borné de marqueurs plutôt qu'un contrat. Les 4096 derniers caractères de celle d'un
run en échec vont dans le journal du Hub, où la personne qui l'exploite peut les lire.

Les rapports sont supprimés `Hub:Analysis:ReportRetention` après leur succès, et le run
est marqué expiré en gardant ses paramètres. La ligne elle-même survit ensuite jusqu'à
`Hub:Analysis:RunRetention`, trente jours par défaut, après quoi elle est supprimée et
`GET /api/analyses/{id}` répond `404`. Ce n'est pas une piste d'audit, et un lien partagé
hier est déjà mort. Un run encore en attente ou en cours n'est jamais supprimé, quel que
soit l'âge apparent de sa ligne.

Un run encore en cours à l'arrêt du service revient `interrupted` et n'est jamais rejoué
de lui-même. Une reprise silencieuse lancerait une seconde requête lourde vers un backend
que personne n'a demandé d'interroger deux fois.

## Divulgations

Une divulgation périodique est le rapport que `perf-sentinel disclose` construit pour une
période à partir des archives des daemons de production, signé ou non. Une tâche planifiée
le publie sur le Hub, en pratique un workflow de CI, car la signature sans clé a besoin de
l'identité OIDC que la CI lui donne. Le Hub le vérifie et le rend avec le
`disclose-pdf` de son moteur embarqué, garde les fichiers tels qu'ils sont arrivés, les sert
aux détenteurs de `disclosures.read` et les partage par des liens qui expirent. Chaque route
ci-dessous répond `404` tant que `Hub:Disclosures:ImportKey` n'est pas posé, voir
[CONFIGURATION-FR.md](CONFIGURATION-FR.md#divulgations).

### Publier

`POST /api/import/disclosures` prend `X-API-Key` avec `Hub:Disclosures:ImportKey`, jamais une
session, et un corps `multipart/form-data` de 8 Mio au plus. Ses parties sont `report`,
obligatoire, puis `attestation` et `bundle`, chacune envoyée une fois et jamais vide. Toute
autre partie refuse le corps entier. Une seule publication tourne à la fois, et la requête a
60 secondes, dont 45 pour le moteur.

```sh
curl --fail -H "X-API-Key: $HUB_DISCLOSURES_KEY" \
  -F report=@report.json \
  -F attestation=@attestation.intoto.jsonl \
  -F bundle=@bundle.sig \
  https://hub.example.com/api/import/disclosures
```

Le Hub lit l'identité du rapport, sa période et sa confidentialité, puis lance le moteur sur
les trois fichiers. Rien n'est stocké avant la réponse du moteur, et un refus ne stocke rien.

| Réponse                     | Quand                                                                                                         |
|-----------------------------|---------------------------------------------------------------------------------------------------------------|
| `201`                       | Une nouvelle divulgation, stockée                                                                             |
| `200`                       | Les mêmes octets à nouveau, ou la copie signée d'un rapport stocké sans signature, qui le remplace. Pas de second événement |
| `401`                       | Une clé absente ou fausse                                                                                     |
| `404`                       | Les divulgations sont coupées                                                                                 |
| `408`                       | Au-delà de 60 secondes                                                                                        |
| `409 {"reason":"conflict"}` | Un autre rapport sous un `report_uuid` déjà publié. Un nouveau rapport prend un nouvel uuid                    |
| `413`                       | Un corps de plus de 8 Mio                                                                                     |
| `415`                       | Pas du `multipart/form-data` avec une frontière                                                               |
| `422 {"reason":"…"}`        | Refusé, voir plus bas                                                                                         |
| `503`                       | Une autre publication est en cours, avec `Retry-After: 1`                                                     |

Une copie signée garde, octet pour octet, chaque fichier de signature déjà stocké et en ajoute
un qui manquait : l'attestation que `disclose --emit-attestation` écrit avec le rapport, puis
le bundle que cosign signe. Elle remplace le rapport stocké, son `integrity_level` compris,
que l'empreinte laisse de côté. Une copie qui change ou retire un fichier stocké est un `409`,
comme celle dont l'organisation, la période, l'intention, la confidentialité ou les chiffres
diffèrent de ceux stockés, rendue ou non.

Les raisons du `422` sont `content_hash_mismatch`, l'empreinte ne se recalcule pas,
`binding_mismatch`, l'attestation nomme un autre rapport, `malformed_report`, un corps, une
partie ou un rapport que le Hub ou le moteur ne sait pas lire, dont une confidentialité autre
que `public` ou `internal` et une date de période qui n'est pas au format `YYYY-MM-DD`,
`file_too_large`,
`missing_file`, `internal_refused`, un rapport interne alors que
`Hub:Disclosures:AllowInternal` est coupé, et `engine_contract`, une réponse du moteur hors de
son contrat.

Une publication prise répond
`{"id":"…","pdf":"rendered","reason":null,"content_hash_checked":true,"binding_checked":true}`.
`binding_checked` vaut null sans attestation. Un moteur qui ne sait pas dessiner le rapport
(sa sortie 5, un dépassement de délai) ou qui n'a pas `disclose-pdf` le stocke quand même,
`pdf` à `not_checked`, les deux contrôles à faux ou null, et `reason` dit pourquoi : la raison
du moteur, ou `unsupported_engine`. La route de rendu plus bas réessaie une fois que le moteur
le peut.

### Lire

| Endpoint                                 | Renvoie                                                                          |
|------------------------------------------|----------------------------------------------------------------------------------|
| `GET /api/disclosures`                   | Chaque divulgation, période la plus récente d'abord, les retirées marquées. Aucun fichier |
| `GET /api/disclosures/{id}`              | Une divulgation avec ses contrôles, ses liens de partage et ses livraisons       |
| `GET /api/disclosures/{id}/files/{name}` | Un de ses fichiers, en pièce jointe, avec `X-Content-Type-Options: nosniff`      |

Elles exigent `disclosures.read`, sinon `403 {"detail":"You may not read disclosures."}`.

Une divulgation listée porte `id`, `report_uuid`, `organisation`, `period` (`type`, `from`,
`to`), `intent`, `confidentiality`, `content_hash`, `integrity_level`, `figures`, les quelques
totaux qu'une carte affiche, lus dans le rapport, `files` (`report`, `attestation`, `bundle`
et `pdf` en booléens), `pdf` (`rendered` ou `not_checked`), `render_reason`,
`published_at_ms`, `signature_added_at_ms` et `withdrawn` (`at_ms`, `reason`, `by`, ou null).

Le détail ajoute `checks`, qui dit qui a vérifié quoi. `content_hash` vaut `checked` quand le
moteur l'a recalculée ici, `not_checked` sinon. `binding` vaut `checked`, `not_checked` ou
`no_attestation`. `signature` ne vaut jamais que `declared` ou `absent` : ce que le
`integrity_level` du rapport dit de lui-même, puisque le Hub ne vérifie jamais une signature.
`engine_version` est le moteur qui l'a rendu. `share_links` liste chaque lien sans son jeton :
`id`, `state` (`active`, `expired`, `revoked`, ou `withdrawn` une fois sa divulgation
retirée), `created_by`, `created_at_ms`,
`expires_at_ms`, `revoked_at_ms`, `revoked_by`, `downloads` et `last_used_at_ms`.
`deliveries` liste chaque événement de webhook par le nom du webhook, jamais son URL : `id`,
`webhook`, `event`, `state` (`pending`, `delivered` ou `failed`), `attempts`,
`last_attempt_ms`, `next_attempt_ms` et `last_status`. `expected_identity` et
`expected_issuer` sont le signataire configuré, pour la commande de vérification.
`can_manage` dit si cet appelant peut mener les actions ci-dessous : il détient
`disclosures.manage` et le Hub sait le nommer.

Les noms de fichier sont `report.json`, `attestation.intoto.jsonl`, `bundle.sig`,
`report.pdf` et `SHA256SUMS`, calculé à chaque requête au format que lit `sha256sum -c`. Tout
autre nom, ou un fichier que la divulgation n'a pas, est un `404`.

### Partager et retirer

Ces routes exigent `disclosures.manage` et quelqu'un à nommer, comme le
[relais d'acquittement](#relais-dacquittement) : une session `Hub:Auth`, ou l'en-tête
d'identité une fois `Hub:AckRelay:TrustIdentityHeader` posé. Elles suivent aussi sa règle de
même origine : un `Sec-Fetch-Site` présent qui ne vaut pas `same-origin` est un `403`, et un
type de contenu qui n'est pas du JSON un `415`, un `DELETE` compris.

| Endpoint                                                   | Corps                | Réponses                                                                 |
|------------------------------------------------------------|----------------------|--------------------------------------------------------------------------|
| `POST /api/disclosures/{id}/share-links`                   | `{"days":n}` ou `{}` | `201` avec le jeton, une seule fois                                      |
| `DELETE /api/disclosures/{id}/share-links/{linkId}`        | aucun                | `204`, ou `404` pour un lien inconnu ou déjà révoqué                     |
| `POST /api/disclosures/{id}/withdraw`                      | `{"reason":"…"}`     | `204`, ou `409` si elle est déjà retirée                                 |
| `POST /api/disclosures/{id}/deliveries/{deliveryId}/retry` | `{}`                 | `204`, ou `409` pour une livraison déjà passée                           |
| `POST /api/disclosures/{id}/render`                        | `{}`                 | `200` avec la réponse d'une publication, `422` avec une raison, ou `503` |

Un lien de partage dure `days`, de 1 à 30, `Hub:Disclosures:ShareLinkDays` quand le corps
l'omet. La réponse,
`{"id":"…","token":"pshare_…","path":"/share/pshare_…/","expires_at_ms":…}`, est le seul
endroit où le jeton apparaît : le Hub en stocke le SHA-256. Seule une divulgation publique
est partagée (`422 {"reason":"internal_not_shareable"}` sinon), et une divulgation retirée
jamais (`409`).

Un retrait est définitif. Sa raison, de 1 à 500 caractères sans caractère de contrôle, est
gardée avec le nom de l'appelant. Les fichiers restent et restent lisibles, chaque lien de
partage cesse de répondre, et un événement `withdrawn` part vers chaque webhook à qui
l'événement `published` était adressé. Une divulgation fausse est remplacée par une nouvelle,
sous un nouvel uuid.

Une relance remet dans la file une livraison qui attend ou qui a abandonné, due au passage
suivant. Elle repart d'un compte de tentatives à zéro, si bien qu'une livraison qui avait
abandonné retrouve tout le délai de reprise. Un rendu relance le moteur sur les fichiers
stockés, pour une divulgation stockée avant de pouvoir être rendue. Il n'attend aucune
publication : s'il y en a une en cours, il répond `503` avec `Retry-After: 1`. Un refus reste
sur la divulgation, `pdf` valant `not_checked` et `render_reason` le nommant, si bien qu'un
rapport que le moteur trouve altéré le dit.

### Liens de partage

`GET /share/{token}/{name}` sert les cinq noms ci-dessus sous un jeton valide, sans
authentification : ni révoqué, ni expiré, et d'une divulgation non retirée. Tout le reste sous
`/share/`, quelle qu'en soit la raison, reçoit un même `404` sans corps. Chaque réponse porte
`Referrer-Policy: no-referrer`, `Cache-Control: no-store`, `X-Content-Type-Options: nosniff` et
`X-Robots-Tag: noindex`. La route se tient hors de la connexion et du contrôle d'accès, et le
jeton est tout l'identifiant. Quatre téléchargements au plus tournent à la fois, chacun avec
son fichier en mémoire : un cinquième reçoit `503` avec `Retry-After: 1`. Divulgations
coupées, la route n'existe pas du tout.

Un lien compte ses téléchargements en mémoire et les écrit une fois par minute et à l'arrêt,
si bien qu'un plantage perd au plus une minute de comptes. L'adresse du client n'est
enregistrée avec le compte que lorsque `Hub:Auth:TrustedProxyNetworks` est posé, puisque le
Hub ne sait pas sinon distinguer un client de son proxy, et aucune route ne la sert.

Le moteur vérifie une divulgation partagée depuis son lien, en allant chercher l'attestation
et le bundle à côté :

```sh
perf-sentinel verify-hash --url https://hub.example.com/share/pshare_…/report.json \
  --expected-identity release@example.com --expected-issuer https://accounts.google.com
```

### Webhooks

Chaque webhook de `Hub:Disclosures:Webhooks` reçoit un `POST` à corps JSON quand une
divulgation publique est publiée, et quand elle est retirée si la publication lui était
adressée. Une divulgation interne n'est jamais envoyée.

```json
{"event":"published","disclosure_id":"…","organisation":"…",
 "period":{"type":"calendar-quarter","from":"2026-07-01","to":"2026-09-30"},
 "content_hash":"…","intent":"official","integrity_level":"signed-with-attestation",
 "share_url":null}
```

`X-PerfSentinel-Timestamp` porte l'heure Unix en secondes, et `X-PerfSentinel-Signature`
`sha256=` suivi du HMAC-SHA256 en hexadécimal minuscule de `<timestamp>.<body>` sous le
`Secret` du webhook. Un destinataire le recalcule sur le corps brut, compare en temps
constant, et refuse un horodatage plus ancien que ce qu'il accepte. Avec `IncludeShareLink`,
un événement `published` porte dans `share_url` un lien qui lui est propre, émis pour cette
tentative pour les `ShareLinkDays` du webhook, nommé `webhook:<name>` dans `created_by`, vers
`report.pdf` une fois rendu et `report.json` sinon. Une tentative qui échoue révoque son lien.

Les livraisons tournent toutes les 15 secondes depuis la table `disclosure_deliveries`, si
bien qu'un redémarrage les reprend. Un `2xx` en règle une. Tout autre statut, une redirection
comprise, jamais suivie, ou aucune réponse dans `Hub:HttpTimeout` est retenté après 30
secondes, puis après une attente qui double, plafonnée à une heure, 8 tentatives en tout,
après quoi la livraison est `failed`. Une livraison vers un webhook qui n'est plus configuré
échoue sans requête, tout comme un événement `published` qui attend encore quand sa
divulgation est retirée : le destinataire n'en entend jamais parler après l'événement
`withdrawn`. Une relance demandée pendant une tentative l'emporte sur l'issue de celle-ci.

## Avec le contrôle d'accès

Avec `Hub:Access:Enabled`, chaque route sauf les imports, `/share/`, `/health`, `/metrics` (anonyme,
sur `Hub:MetricsPort` seulement) et les `POST /auth/device`, `POST /auth/device/token` et
`POST /auth/revoke` de la CLI ([Connexion du terminal](#connexion-du-terminal)), et les
routes de la page de connexion ([Connexion locale](#connexion-locale)), exige une
session, un jeton de terminal ou un jeton machine, et chaque réponse couvre ce que couvrent
les autorisations de l'appelant. Le modèle
est dans [ACCESS-CONTROL-FR.md](ACCESS-CONTROL-FR.md) ; ce qui change sur le fil :

- **Identifiants.** Une session du navigateur, ou `Authorization: Bearer` avec un jeton de
  terminal (`pshub_…`, [Connexion du terminal](#connexion-du-terminal)) ou un jeton machine.
  Une requête qui porte un bearer est jugée sur lui seul. Un jeton inconnu ou expiré reçoit `401`, même
  à côté d'un cookie valide, avec
  `WWW-Authenticate: Bearer error="invalid_token"`. Un jeton machine ne fait que lire :
  toute autre méthode reçoit `403 {"detail":"A machine token only reads."}`. Une écriture
  du navigateur sans `Sec-Fetch-Site: same-origin` reçoit
  `403 {"detail":"A request from another site is refused."}`.
- **`/api/status` et `/api/sources`** répondent `403 {"detail":"No grant on this Hub
  reaches you."}` à un appelant qui ne détient aucune permission nulle part.
  `/api/sources` ne liste que les sources où l'appelant détient quelque chose, chacune avec
  `permissions` : `findings.read`, `sources.read`, `analyses.run` et `acks.write` pour un
  démon, `traces.read` et `analyses.run` pour un backend de traces. Le champ est absent sans
  contrôle d'accès.
- **Les deux routes de findings** sont filtrées par `findings.read` : un finding est listé
  quand l'une de ses copies est dans le périmètre, et ses `sources[]`, `acks[]`, son
  statut, ses première et dernière observations, et les filtres `include_acked`, `grouping`
  et de fenêtre sont jugés sur les seules copies dans le périmètre. Les pages sont des
  tranches de cette liste unique. Un `source_id` ou un `environment` hors du `/api/sources`
  de l'appelant reçoit le même `400` qu'un inconnu. Un appelant qui ne détient
  `findings.read` nulle part reçoit `403` plutôt que `[]` : une porte de CI dont le jeton
  n'a aucune autorisation échoue.
- **Les incidents** suivent `findings.read` de la même façon ; `/api/incidents/{id}` sert
  la copie la plus riche dans le périmètre, et `404` s'il n'y en a aucune. Un
  rafraîchissement ne lit que les démons où l'appelant lit quelque chose.
- **La vue d'un démon** exige `sources.read` sur cette source entière, et répond sinon
  `404` comme une source inconnue, avant le `400` d'un backend de traces.
- **Les acks**, dans l'ordre plus haut : la source doit être dans le `/api/sources` de
  l'appelant, sinon le même `404` ; puis, avant de prendre une place du relais ou de lire le
  corps, l'appelant doit détenir `acks.write` quelque part sur cette source, sinon
  `403 {"detail":"You may not acknowledge findings at this source."}` ; puis, sur le
  finding détenu dans cette source, une copie que l'appelant ne peut pas lire reçoit
  exactement le `404` d'un inconnu, et une copie qu'il lit sans pouvoir l'écrire `403`. La
  révocation d'un ack reflété dont le Hub ne détient plus le finding exige la source
  entière. `expires_at` reste au choix de l'appelant : aucune expiration n'est imposée.
- **Le recap** suit `findings.read` de la même façon : il est construit avec les copies que
  l'appelant lit, comme `/api/findings`, et un appelant sans `findings.read` nulle part reçoit
  le même `403`. Un `source_id` ou un `environment` hors de `/api/sources` de l'appelant est
  le `400` d'un inconnu.
- **Les rapports de récap** se lisent par `recaps.read` (niveau Hub, aucun jeton machine ne la
  détient) ou, pour un rapport qu'un appelant a généré à la demande, par `findings.read` et
  l'identité qui l'a généré. Un rapport d'abonnement exige `recaps.read`. Un rapport que l'appelant
  ne peut pas lire reçoit le `404` d'un inconnu. Générer exige un appelant que le Hub sait nommer et
  `findings.read`, et le rapport est construit avec les copies que cet appelant lit.
- **Les actions** exigent un appelant que le Hub sait nommer, puis `actions.write` quelque
  part, sinon `403 {"detail":"You may not act on findings."}`, avant que le corps soit lu.
  Une action est globale à la signature, elle est donc jugée sur les copies du finding que
  l'appelant lit, dans n'importe quelle source : aucune ne reçoit le `404` d'un finding
  inconnu, et quand aucune n'est inscriptible sous `actions.write` la réponse est
  `403 {"detail":"You can read this finding but not act on it."}`. Un jeton machine ne détient
  ni l'une ni l'autre des permissions.
- **Les libellés** suivent l'ordre des actions : un appelant que le Hub sait nommer, puis
  `labels.write` quelque part, sinon `403 {"detail":"You may not name endpoints."}`, avant que
  le corps soit lu. Un libellé est global au couple `(service, endpoint)`, il est donc jugé sur
  chaque copie de chaque finding de cet endpoint que l'appelant lit : aucune reçoit
  `404 {"detail":"The Hub holds no finding at this endpoint."}`, la réponse d'un endpoint
  inconnu, et quand aucune n'est inscriptible sous `labels.write` la réponse est
  `403 {"detail":"You can read this endpoint but not name it."}`. Le nom d'un service suit le
  même ordre sur les copies de chaque finding du service :
  `403 {"detail":"You may not name services."}`, puis `404 {"detail":"The Hub holds no finding
  of this service."}` ou `403 {"detail":"You can read this service but not name it."}`. Un jeton
  machine ne détient ni l'une ni l'autre des permissions.
- **Jira** (avec `Hub:Jira` seulement). `POST /api/actions/jira` suit l'ordre des actions, sur les
  copies du finding que l'appelant lit. `GET /api/jira/assignable` exige un appelant que le Hub sait
  nommer et `actions.write` quelque part. `GET` et `PUT /api/jira/routes` suivent l'ordre du nom
  d'un service, avec `labels.write` : `403 {"detail":"You may not choose the Jira project of
  services."}`, puis `404 {"detail":"The Hub holds no finding of this service."}` ou
  `403 {"detail":"You can read this service but not choose its Jira project."}`. Un jeton machine
  ne détient aucune de ces permissions.
- **Les analyses.** Une seule règle décide qui voit la ligne d'un run et ouvre son
  rapport : un run de démon exige `findings.read` et `sources.read` sur le démon entier ;
  un run sur un backend de traces exige `traces.read` sur le service demandé, ou sur le
  backend entier pour un trace ID. Lancer un run exige cela et `analyses.run`, sinon
  `403 {"detail":"You may not start this analysis."}` ; une source hors de la liste de
  l'appelant est le `400` d'un `source_id` inconnu. `GET /api/analyses` ne liste que les
  runs visibles, jamais `403` ; un run caché et son rapport répondent `404`. Le JSON d'un
  run est inchangé. **Un rapport de traces montre chaque service que ses traces
  traversent**, comptes de `result` compris. Un rapport de daemon devient live à travers le
  relais d'acquittement (`--hub-relay`) quand la source a un identifiant d'acquittement,
  sous les contrôles ci-dessus. Les autres sont rendus statiques : pas de `--daemon-url`.
- **Les divulgations** exigent `disclosures.read` ou `disclosures.manage` sur `*`, qu'aucun
  jeton machine ne détient. Un appelant qui ne l'a pas reçoit `403`, jamais une liste
  filtrée, puisqu'une divulgation n'appartient à aucune source. L'import garde sa propre clé
  et `/share/` son jeton, tous deux hors du contrôle d'accès.

Depuis la CI :

```sh
curl -fsS -H "Authorization: Bearer $HUB_TOKEN" \
  "https://hub.example.com/api/findings?environment=production&status=active&severity=critical"
```

### `GET /api/access`

Montée seulement avec `Hub:Access:Enabled` : sans contrôle d'accès elle répond `404`, et le
lanceur garde alors sa pastille d'identité en simple texte et masque l'onglet Coverage. Tout appelant la lit, y compris celui
qu'aucune autorisation n'atteint, car c'est ainsi qu'il trouve l'identifiant qu'un administrateur
lui demande. Elle n'écrit jamais et ne liste jamais la valeur ni l'empreinte d'un jeton
machine.

```json
{
  "identity": "ada@example.com",
  "subject": "2f6d0c1e-8a4b-4e2f-9c71-0d3b5a6e7f81",
  "caller": "session",
  "expires_at_ms": 1760040000000,
  "admin": false,
  "groups": [{"name": "/teams/shop", "origin": "provider"}, {"name": "oncall", "origin": "internal"}],
  "reach": [{"group": "/teams/shop", "project": "shop", "role": "member",
             "permissions": ["findings.read", "traces.read", "analyses.run", "acks.write",
                              "actions.write"]}],
  "projects": [{"name": "shop", "patterns": [{"source": null, "service": null, "attribute": "team=shop"}]}],
  "configuration": null,
  "unmatched": null,
  "conflicts": null
}
```

- `identity` est le nom affiché que renvoie `/api/status` ; `subject` est la clé
  d'autorisation que listent `Admins` et les `Members` d'un groupe interne. `caller` vaut
  `session`, `terminal_token` ou `machine_token`. `expires_at_ms` est la fin de la session,
  celle du jeton de terminal (la fin de la session qui l'a approuvé), ou l'expiration
  configurée du jeton machine. Un jeton de terminal n'est jamais `admin`.
- `groups` sont les groupes effectifs de l'appelant : les groupes du fournisseur que la
  configuration nomme, gardés à la connexion, et les groupes internes qui listent le sujet,
  nommés sans `internal:`.
- `reach` porte les autorisations de l'appelant avec ce que chacun lui donne : un jeton machine
  garde `findings.read`, et `access.admin` n'apparaît que dans la session d'un admin. Une
  entrée `Admins` ou `AdminGroups` se lit comme le rôle `admin` sur `*`, avec `group` nul
  pour `Admins`. `projects` sont les projets que `reach` nomme.
- **Pour un admin seulement**, les trois derniers champs sont remplis :
  - `configuration` : `projects`, `roles` (`built_in` marque `reader`, `member` et
    `admin`), `grants`, `internal_groups` avec leurs `members`, `admins`, `admin_groups`,
    `machine_tokens` sous la forme `{name, group, expires_at_ms, active}`, `active`
    signifiant non expiré, et `local_accounts`, les comptes locaux déclarés par nom, jamais
    leur hash.
  - `unmatched` : les copies de findings vues dans `Hub:Retention` qu'aucun motif d'aucun
    projet ne lit, en `services` (`{service, source_ids, findings}`), `attributes`
    (`{key, value, findings}`) et `sources`, chaque source configurée qu'aucun motif ne
    nomme dans sa partie source (`{source_id, findings}`, `findings` nul pour un backend de
    traces). `findings` compte des copies, une par signature et source. Chaque liste est
    triée par compte, puis par nom, et s'arrête à 200 entrées ; `truncated` vaut vrai
    quand l'une a été coupée.
  - `conflicts` : `{copies, truncated}`, les copies sur lesquelles une clé qu'utilise un
    motif de projet porte deux valeurs, ou manque à l'un des groupements sous lesquels la
    copie a été vue, sous la forme `{signature, source_id, service, key, values,
    identities_without_key}`, triées par source puis signature, 200 au plus. Ce sont les
    copies où une autorisation d'attribut lit sans pouvoir acquitter, voir
    [ACCESS-CONTROL-FR.md](ACCESS-CONTROL-FR.md#lire-les-conflits).

### Connexion du terminal

Mappée seulement avec `Hub:Access:Enabled`. Les routes du flux d'appareil, les cinq
premières ci-dessous, ne sont mappées que si `Hub:Auth:TrustedProxyNetworks` est aussi
renseigné ; sinon elles répondent comme toute route non mappée (`302` vers le fournisseur,
`401` sous `/api`), et un client lit un `3xx`, `401` ou `404` sur `POST /auth/device`
comme « pas de connexion du terminal ici ». Le flux est décrit dans
[AUTHENTICATION-FR.md](AUTHENTICATION-FR.md#connexion-du-terminal).

| Route | Qui | Réponses |
|---|---|---|
| `POST /auth/device` | anonyme (la CLI) | `200` ci-dessous ; `400` `invalid_request` ou `invalid_client` ; `403` avec `Sec-Fetch-Site` ; `413` au-delà de 4 Kio ; `429` `temporarily_unavailable` avec `Retry-After: 60` |
| `POST /auth/device/token` | anonyme (la CLI) | `200` jeton ; `400` avec `authorization_pending`, `slow_down`, `access_denied`, `expired_token`, `invalid_grant`, `unsupported_grant_type`, `invalid_request` ou `invalid_client` ; `403` ; `413` |
| `GET /device` | session du navigateur | la page d'approbation, dans `?lang=` (`en` ou `fr`), sinon le cookie `perf-sentinel-lang`, sinon `Accept-Language`, sinon l'anglais ; ou la connexion sans session ou s'il reste moins d'1 h |
| `POST /api/device/verify` | session du navigateur seule | `200` ci-dessous ; `400` code mal formé ; `401` ; `403` ; `404` aucun code en attente ; `415` ; `429` |
| `POST /api/device/approve` | session du navigateur seule | `204` ; `400` ; `401` ; `403` ; `404` ; `409` la session finit dans l'heure ; `415` ; `429` |
| `POST /auth/revoke` | anonyme, par possession | RFC 7009 : `200` que le jeton ait existé ou non ; `400 invalid_request` ; `403` ; `413` ; `503` avec `Retry-After: 1` |
| `GET /api/tokens` | session du navigateur seule | `200` liste ; `401` |
| `DELETE /api/tokens/{id}` | session du navigateur seule | `204` ; `401` ; `403` ; `404` ; `415` ; `503` avec `Retry-After: 1` |

**Les routes de la CLI** (`/auth/device`, `/auth/device/token`, `/auth/revoke`) prennent un
corps `application/x-www-form-urlencoded` où chaque paramètre figure une fois, répondent
`Cache-Control: no-store`, et donnent leurs erreurs sous la forme `{"error":"<code>"}`
(RFC 6749 §5.2). Une requête qui porte `Sec-Fetch-Site` vient d'un navigateur et reçoit
`403`. `client_id` doit valoir `perf-sentinel`.

```sh
curl -fsS -d client_id=perf-sentinel https://hub.example.com/auth/device
```

```json
{"device_code": "x4Kd…", "user_code": "BCDF-GHJK", "verification_uri": "https://hub.example.com/device",
 "expires_in": 600, "interval": 5}
```

Il n'y a pas de `verification_uri_complete` : le code est toujours tapé sur la page.
Consultez avec `grant_type=urn:ietf:params:oauth:grant-type:device_code`, `device_code` et
`client_id`, pas plus vite que `interval` secondes (chaque consultation trop tôt répond
`slow_down` et en ajoute 5). Une fois approuvé :

```json
{"access_token": "pshub_…", "token_type": "Bearer", "expires_in": 28512}
```

`expires_in` court jusqu'à la fin de la session qui approuve ; il n'y a pas de jeton de
rafraîchissement. Révoquez avec `token=<jeton>` sur `/auth/revoke` ; `token_type_hint` est
ignoré.

**Les routes du navigateur** lisent le seul cookie de session : un jeton de terminal,
même valide, reçoit `401 {"detail":"Approving a sign-in or managing tokens needs a browser session."}`.
Un jeton machine reçoit ce `401` sur `GET /api/tokens` et, sur les trois autres, le `403`
de toute écriture par jeton machine (`{"detail":"A machine token only reads."}`).
Leurs écritures exigent `Content-Type: application/json` (sinon `415`) et
`Sec-Fetch-Site: same-origin` (sinon `403`), le DELETE compris. `verify` prend
`{"user_code":"BCDF-GHJK"}` (casse, `-` et espaces ignorés) et répond :

```json
{"user_code": "BCDF-GHJK", "client_address": "203.0.113.7", "same_network": false,
 "requested_at_ms": 1760040000000, "identity": "ada@example.com", "token_expires_at_ms": 1760068800000}
```

`client_address` est l'adresse du client qui a demandé le code, une adresse IPv6 coupée à
son /64 ; `same_network` la compare à l'adresse de cette requête. `approve` prend
`{"user_code":"…","approve":true}`, ou `false` pour refuser ; un code est tranché une fois.
Dix codes mal formés, inconnus ou expirés en 10 minutes répondent `429` avec `Retry-After`
jusqu'à la fin de la fenêtre.

`GET /api/tokens` liste les jetons de terminal vivants de l'appelant, du plus récent au plus
ancien, ou chaque jeton vivant pour un admin (au plus `Hub:MaxReadLimit`) ; jamais le jeton
ni son empreinte :

```json
[{"id": "0f1e2d3c4b5a69788796a5b4c3d2e1f0", "identity": "ada@example.com", "subject": "2f6d0c1e-…",
  "client_address": "203.0.113.7", "created_at_ms": 1760040000000, "expires_at_ms": 1760068800000,
  "last_used_at_ms": 1760043600000}]
```

`last_used_at_ms` avance au plus une fois toutes les 5 minutes. `DELETE /api/tokens/{id}`
révoque le jeton de l'appelant, ou celui de n'importe qui pour un admin ; le jeton d'un
autre utilisateur répond le `404` d'un jeton absent.

### Connexion locale

Mappées seulement avec `Hub:Access:Enabled` et au moins une entrée dans
`Hub:Access:LocalAccounts` ; sinon elles répondent comme toute route non mappée. Chaque
réponse porte `Cache-Control: no-store`, `X-Content-Type-Options: nosniff`,
`Referrer-Policy: same-origin` et
`Content-Security-Policy: default-src 'none'; font-src data:; style-src 'sha256-<empreinte de la feuille de style intégrée à la page>'; form-action 'self'; frame-ancestors 'none'; base-uri 'none'`.
Voir [AUTHENTICATION-FR.md](AUTHENTICATION-FR.md#comptes-locaux) pour le modèle.

| Route | Qui | Réponses |
|---|---|---|
| `GET /auth/sign-in?return_url=` | anonyme | `200` et la page, connecté ou non, dans `?lang=` (`en` ou `fr`), sinon le cookie `perf-sentinel-lang`, sinon `Accept-Language`, sinon l'anglais |
| `GET /auth/sign-in/sso?return_url=` | anonyme | `302` vers le fournisseur, retour sur `return_url` après la connexion |
| `POST /auth/sign-in/local` | anonyme, depuis la page | `302` vers `return_url` avec le cookie de session ; `403` et la page sur un nom ou un mot de passe faux ; `403` en texte brut depuis un autre site ; `413` ; `415` ; `429` ou `503` et la page, avec `Retry-After` |

`return_url` est un chemin du Hub ; tout le reste, `//hôte`, `/\hôte` ou une URL absolue,
devient `/`. Avec un compte local déclaré, une requête de page sans session est redirigée
vers `/auth/sign-in?return_url=<chemin et requête>` au lieu du fournisseur ; `/api`, et un
rapport dans le cadre du lanceur, répondent toujours `401`.

Le POST prend du `application/x-www-form-urlencoded` (sinon `415`) de 4 Kio au plus avec
un `Content-Length` (sinon `413`) : `name`, `password` et `return_url`. Un
`Sec-Fetch-Site` autre que `same-origin`, ou une `Origin` autre que celle du Hub, reçoit
`403`. Le nom est comparé en minuscules. Un mot de passe faux, un nom inconnu et un champ
vide répondent la même page `403`, octet pour octet. Une adresse cliente et un nom au-delà
de cinq échecs consécutifs, ou une adresse au-delà de 5 tentatives dans sa minute,
reçoivent `429` et `Retry-After` en secondes ; une requête qui attend plus de 10 secondes
la place de hachage, ou en trouve déjà 8 en attente, reçoit `503` et `Retry-After: 1`.

## Codes de problème

Un refus que le Hub formule lui-même porte `code` à côté de `detail`, comme dans
`{"detail":"This source relays no acknowledgments.","code":"acks_not_relayed"}`. Le `detail`
reste la phrase anglaise qu'il a toujours été, et `code` est un nom stable en `snake_case`
pour le refus, jamais renommé, que le lanceur traduit. Un code nomme le refus, pas la route :
un même code sert toutes les routes qui refusent pour la même raison. Un client qui ne connaît
pas un code affiche `detail`. Un refus de champ de carte porte aussi `field`, et un refus de
divulgation garde son `{"reason":"…"}` sans `detail`. Une réponse sans corps (`413`, `415`, le
`503` d'une porte pleine) n'a pas non plus de code. Les codes :

- La requête elle-même : `invalid_json`, `invalid_request`, `unknown_source`, `unknown_scope`.
- Qui demande, et d'où : `unknown_caller`, `foreign_origin`, `machine_token_read_only`, `no_grant`, `no_findings_read`.
- Analyses : `analysis_engine_missing`, `detection_knob_unsupported`, `fetch_concurrency_unsupported`, `analysis_forbidden`.
- Connexion du terminal et jetons : `browser_session_required`, `browser_not_allowed`, `unknown_token`, `session_ending`, `invalid_user_code`, `no_pending_sign_in`, `too_many_user_codes`.
- Findings, actions et libellés : `actions_forbidden`, `action_read_only`, `unknown_finding`, `action_exists`, `no_action`, `endpoint_labels_forbidden`, `service_labels_forbidden`, `unknown_endpoint`, `unknown_service`, `endpoint_label_read_only`, `service_label_read_only`.
- Tickets Jira des actions : `action_done`, `action_linked`, `action_not_resumable`, `action_not_linked`, `jira_twin_linked`, `jira_link_pending`, `jira_unauthorized`, `jira_forbidden`, `jira_unreachable`, `jira_rate_limited`, `jira_rejected`, `jira_issue_not_found`, `jira_routes_forbidden`, `jira_route_read_only`.
- Acquittements et leur relais vers un daemon : `acks_not_relayed`, `acks_forbidden`, `ack_read_only`, `unknown_finding_at_source`, `unknown_ack_at_source`, `daemon_unreachable`, `daemon_timeout`, `daemon_refused_signature`, `daemon_refused_credential`, `daemon_ack_not_found`, `daemon_already_acked`, `daemon_acks_disabled`, `daemon_ack_store_full`, `daemon_unexpected_answer`, `not_a_daemon`.
- Récaps : `invalid_recap_query`, `recap_reports_forbidden`.
- Cartes : `invalid_card_query`, `cards_forbidden`, `card_sources_forbidden`, `card_engine_missing`, `cards_busy`, `card_not_rendered`, `card_field_undrawable`, `card_organisation_undrawable`, `card_domain_too_long`, `card_language_unsupported`, `card_country_unsupported`, `card_domain_missing`, `card_attachment_unchecked`, `card_key_forbidden`, `card_key_failed`, `unknown_card_key`, `invalid_revocation_date`.
- Divulgations : `disclosures_read_forbidden`, `disclosures_manage_forbidden`, `withdrawn_not_shared`, `invalid_share_days`, `invalid_withdraw_reason`, `already_withdrawn`, `delivery_done`, `disclosure_busy`.
- Refus de carte (`422`), la raison de `CardRules.Reasons` : `open_period`, `uncovered_days`, `open_day`, `overflow`, `previous_uncovered_days`, `previous_open_day`, `previous_overflow`, `no_confirmed_fix`, `unknown_fix`, `unprintable_fix`, `no_total_io`, `curve_needs_whole_sources`, `unprintable_scope`, `scope_too_long`, `unkept_fixes`.
