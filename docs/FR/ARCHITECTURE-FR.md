# Comment le Hub s'articule

Cinq schémas, chacun répondant à une question que le README énonce en prose mais ne
dessine pas. Un build Python les dessine, dans [`../diagrams/src/build/`](../diagrams/src/build), et les SVG
rendus sont dans [`../diagrams/svg/`](../diagrams/svg). Modifier un schéma veut dire modifier
son module et relancer le build, jamais retoucher le SVG à la main.

## L'ensemble d'un seul coup d'œil

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="https://raw.githubusercontent.com/Institut-du-Numerique-Responsable/PerfSentinelHub/main/docs/diagrams/svg/hub-integration_fr_dark.svg">
  <img alt="Comment le Hub, la flotte, le navigateur et le moteur s'articulent" src="https://raw.githubusercontent.com/Institut-du-Numerique-Responsable/PerfSentinelHub/main/docs/diagrams/svg/hub-integration_fr.svg">
</picture>

Un seul Hub sert deux publics qui ne se recouvrent jamais. Le navigateur reçoit le
lanceur et rien d'autre. Un greffon d'IDE ou un job de CI reçoit `/api/findings` et
n'ouvre jamais un écran. Ce partage n'est imposé par aucune authentification, il est
simplement ce que chaque client demande, et il vaut mieux le savoir avant de lire l'une
ou l'autre surface. `Hub:Auth` place le côté navigateur derrière une connexion et laisse
`/api/findings` ouvert, voir [AUTHENTICATION-FR.md](AUTHENTICATION-FR.md).
`Hub:Access` le ferme aussi : une machine envoie alors un jeton machine en bearer, et le
terminal d'un développeur, connecté par `perf-sentinel login`, un jeton de terminal, voir
[Le contrôle d'accès](#le-contrôle-daccès).

Le moteur apparaît deux fois sur ce tableau et c'est le même binaire les deux fois :
une fois comme sous-processus que le Hub lance pour produire un rapport, une fois comme
daemon dont il collecte. Rien du Hub ne réside dans le moteur, et rien du moteur ne
réside dans le Hub.

## Push et poll, et lequel des deux possède la joignabilité

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="https://raw.githubusercontent.com/Institut-du-Numerique-Responsable/PerfSentinelHub/main/docs/diagrams/svg/push-and-poll_fr_dark.svg">
  <img alt="Le chemin de push, le chemin de poll, et le fait qu'un seul possède" src="https://raw.githubusercontent.com/Institut-du-Numerique-Responsable/PerfSentinelHub/main/docs/diagrams/svg/push-and-poll_fr.svg">
</picture>

Les deux chemins écrivent des findings. Un seul écrit la joignabilité.

Les incidents suivent le même partage depuis perf-sentinel 0.29.0 : le daemon pousse chacun quand
il est enregistré, fermé ou complété, et le poll horaire les lit toujours comme filet de sécurité.
Les deux écrivent par une même règle de fusion, donc aucun chemin ne peut défaire l'autre.

Les épisodes de corrélation ne passent que par le push depuis perf-sentinel 0.30.0 : le daemon
découpe chaque épisode et le pousse quand il s'ouvre, quand un pic monte, quand sa dernière
co-occurrence avance d'une minute et quand il se ferme. Rien ne les lit par poll, donc un daemon
qui ne pousse pas laisse le Hub sans eux.

Les registres de détections passent par les deux chemins depuis perf-sentinel 0.37.0 : le daemon
pousse les lignes qui ont changé depuis son dernier push accepté, et le poll lit le registre que
nomme le statut du daemon. Les deux écrivent des valeurs absolues par jour UTC, fusionnées par leur
maximum, donc les deux chemins, un renvoi et un chevauchement aboutissent aux mêmes lignes. Chaque
démarrage du daemon ouvre un nouveau registre, et le Hub additionne les registres d'une source au
lieu de laisser le suivant remplacer le précédent. La réponse à un push de registre est la seule
réponse qui renvoie des données à un daemon : `watch`, les findings corrigés d'un type à seuil que
cette source n'a pas encore confirmés corrigés, dont le daemon compte ensuite les passages sous le
seuil. Un daemon interrogé par le poll ne la reçoit jamais.

Un daemon qui pousse avec succès prouve qu'il peut joindre le Hub. Il ne prouve rien
sur la capacité du Hub à le joindre, qui est une autre route à travers un autre jeu de
pare-feux, et c'est cette direction dont un opérateur a besoin quand une source se tait.
Le gestionnaire d'import ne touche donc aucune colonne de joignabilité : il peut
rafraîchir le `producer_version` d'une ligne existante et rien de plus. Une source dont
le push arrive alors que son poll échoue continue de rapporter `unreachable_since`, et
c'est juste plutôt que périmé.

Les deux chemins diffèrent aussi de contre-pression, délibérément. Le poll bloque sur le
verrou d'écriture parce qu'il est le travail programmé du Hub lui-même et qu'il peut
attendre. Un import abandonne au bout de cinq secondes avec `503 Retry-After: 1`, parce
qu'un téléverseur lent ne doit pas pouvoir bloquer la collecte de toute la flotte.

Un poll lit jusqu'à cinq choses d'un daemon, dans l'ordre : son statut, ses findings,
ses incidents, ses acquittements actifs et son registre de détections. Seuls les deux
premiers décident de la joignabilité. Les trois autres sont consignés à part, dans
`incident_reads`, dans `ack_reads` et sur `perf_sentinel_hub_detection_reads_total`, parce
qu'une clé refusée ou une route absente sur l'un d'eux ne dit rien de la capacité du
daemon à répondre.

La lecture des acquittements reflète et n'écrit jamais sur le daemon. Elle demande
`GET /api/acks?include_toml=true` avec l'identifiant de lecture de la source et remplace
les lignes de cette source dans `source_acks` par la réponse, en une transaction, de
sorte qu'un acquittement révoqué sur le daemon part au poll suivant. Chaque ligne garde
d'où vient l'acquittement, `daemon` pour un acquittement pris à l'exécution et `toml`
pour un acquittement de la baseline de CI. Quand une signature porte les deux, c'est la
ligne de la baseline qui est gardée, comme le fait la recherche du daemon lui-même. Un
daemon antérieur à 0.24.0 n'est jamais interrogé : il ignore le paramètre et ne liste que
ses acquittements d'exécution, une réponse qu'on ne peut pas distinguer de celle d'un
daemon sans baseline, donc sa lecture est consignée `absent`. Une liste qui atteint le
plafond du daemon, mille lignes, est reflétée et consignée `truncated`, puisque sa fin,
là où se trouve la baseline, peut manquer.

La lecture du registre part de son curseur, ou de son jour le plus ancien la première fois, et
pagine jusqu'au bout, 128 pages au plus. Un passage qui lit toutes les pages scelle les jours
qu'il a lus, du plus tardif entre le curseur et le jour le plus ancien du daemon jusqu'au
`sealed_through` de sa première page, et avance le curseur au-delà, donc un jour que le daemon
a scellé pendant le passage est relu en entier par le suivant. Un jour en deçà, purgé par le
daemon après une lecture partielle, reste ouvert. Un passage qui s'arrête avant, au plafond de
pages, parce que le daemon a ouvert un nouveau registre entre-temps, ou parce qu'un push a
stocké le registre sous l'autre forme que celle demandée par le passage, garde ce qu'il a
fusionné et ne scelle rien. Au plafond de pages, il garde aussi la ligne où il s'est arrêté :
le passage suivant reprend de là au lieu de relire les premières pages, et le parcours scelle
une fois arrivé à la dernière page, jusqu'au `sealed_through` de sa toute première page. Le
passage demande le registre découpé par regroupement, sauf si
ses comptes sont stockés par signature. Un daemon dont le statut ne nomme aucun registre, antérieur à
0.37.0 ou dont le registre est coupé, n'est jamais interrogé.

## Ce que fait réellement une analyse lancée

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="https://raw.githubusercontent.com/Institut-du-Numerique-Responsable/PerfSentinelHub/main/docs/diagrams/svg/analysis-run_fr_dark.svg">
  <img alt="Un run, de la soumission au rapport embarqué" src="https://raw.githubusercontent.com/Institut-du-Numerique-Responsable/PerfSentinelHub/main/docs/diagrams/svg/analysis-run_fr.svg">
</picture>

Deux choses de cette séquence se manquent facilement.

La première est que la validation a lieu **avant** la mise en file. Une combinaison
impossible, une fenêtre de trois heures contre un daemon qui en garde dix minutes, est
refusée pendant que l'opérateur regarde encore le formulaire, et non découverte trois
minutes plus tard sous la forme d'un run échoué.

La seconde est qu'un run vaut deux lancements du moteur, et non un. Les sous-commandes
de query émettent du texte, du JSON ou du SARIF, et seule `report` écrit du HTML, donc
la source est lue vers un JSON de rapport, puis ce JSON est rendu. Une source daemon
saute entièrement le premier lancement, puisque son propre `/api/export/report` renvoie
déjà exactement ce JSON.

## Trois horloges de rétention

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="https://raw.githubusercontent.com/Institut-du-Numerique-Responsable/PerfSentinelHub/main/docs/diagrams/svg/retention-clocks_fr_dark.svg">
  <img alt="Findings, fenêtre de statut et rapports rendus expirent chacun sur son horloge" src="https://raw.githubusercontent.com/Institut-du-Numerique-Responsable/PerfSentinelHub/main/docs/diagrams/svg/retention-clocks_fr.svg">
</picture>

Aucune des trois ne se déduit des autres, et elles sont appliquées par trois mécanismes
différents. Le worker quotidien, le premier d'entre eux, tient plusieurs durées, une par
sorte de ligne.

Les findings expirent sur un worker qui tourne une fois par jour et purge par tranches,
de sorte qu'une purge longue ne puisse pas rejeter les imports pendant toute sa durée. Les
incidents copiés depuis un daemon suivent cette même horloge, purgés sur le `last_seen_ms`
du Hub et jamais sur le `at_ms` de l'alerte.
Les épisodes de corrélation la suivent aussi, purgés sur leur propre `last_seen_ms`, l'horodatage
que le daemon donne à la dernière co-occurrence de la paire : un épisode devient de l'histoire une
fois fermé, et l'horloge du Hub ne dit que le moment où une copie est arrivée.
Les jours d'observation, le relevé des jours où chaque source a vu un finding, la suivent
aussi, sur l'horloge du Hub et par jour entier : un jour part une fois qu'il se trouve
tout entier avant la date limite, donc le jour où tombe cette limite est gardé. Ils ne
portent aucune clé étrangère, parce qu'une cascade depuis une tranche de purge tiendrait
le verrou d'écriture bien plus longtemps que la tranche elle-même, donc un finding purgé
peut laisser une ligne d'observation derrière lui. Cette orpheline est invisible, une
lecture n'atteint une observation qu'à travers la ligne de sa source, et elle part avec
son jour. Les regroupements où chaque source a vu un finding suivent la même horloge, sur
leur propre `last_seen_ms`, sans clé étrangère pour la même raison, et une orpheline y est
tout aussi invisible : une lecture n'en atteint une qu'à travers un finding. Les attributs
de regroupement que chaque source a captés sur un finding la suivent de la même façon, sur
leur propre `last_seen_ms`. Les paires que partagent les findings gelés d'un incident partent
avec leur incident.

Les comptes et les jours de détections suivent le worker quotidien sur une horloge à eux,
`Hub:DetectionRetention`, 1 100 jours par défaut, par jour UTC entier comme les jours
d'observation, et la ligne d'un registre part avec eux, sur la dernière fois que le Hub l'a lu.
Une carte annuelle compare une année avec toute l'année d'avant, ce que les 180 jours d'un
finding ne peuvent pas tenir, et la purge ne fait jamais tourner cette horloge plus court que
`Hub:Retention`, puisque le récap lit les jours de détections de chaque finding qu'il tient. Le
renvoi d'un jour purgé est sans effet néfaste, puisque chaque valeur est absolue, et un daemon
ne garde de toute façon que 31 jours au plus.

Le miroir des acquittements suit aussi cette horloge, sur `read_at_ms`, l'heure de la
lecture qui a écrit la ligne. Elle ne fait pas vieillir un acquittement : chaque lecture
réussie réécrit les lignes de sa source, donc une ligne ne vieillit qu'une fois que le
Hub a cessé de refléter cette source, parce qu'elle a été retirée ou parce que sa liste
a échoué pendant toute la rétention. `ack_reads` et `incident_reads` tiennent une ligne
par source et ne sont jamais purgés.

Les rapports de récap suivent aussi le worker quotidien, sur une horloge à eux : `generated_at_ms`
contre `Hub:Recaps:Retention`, comme les runs terminés suivent `Hub:Analysis:RunRetention`. Un
rapport et ses livraisons partent ensemble, dans un même passage de ce worker.

La fenêtre de statut n'est pas un worker du tout, c'est un `CASE` évalué à la lecture,
ce qui explique que le statut d'un finding puisse changer sans que rien n'ait été écrit.
Les rapports rendus expirent sur un balayage qui tourne toutes les soixante secondes,
plus fin que la durée qu'il applique, pour que le compte à rebours que voit un lecteur
ne survive jamais au fichier qu'il décompte.

Le piège que ce schéma existe pour éviter : un poll qui omet un finding ne le résout
pas. Le tampon circulaire du daemon peut simplement l'avoir évincé, et absent n'est pas
la même chose que résolu. Seule la rétention retire une ligne.

## Ce que contient la base

Chaque table est créée dans `Storage/Schema.cs`. Un finding y est tenu deux fois : une
fois pour toute la flotte, sous sa signature aveugle au regroupement, et une fois par source
qui l'a remonté, parce que la ligne de flotte garde l'enveloppe la plus récente, quelle que
soit la source, et rien d'autre. Une copie porte ses propres service, type, endpoint, trace
d'exemple et sévérité, sur lesquels toute lecture limitée à une source, un environnement ou
une autorisation filtre, compte et juge le statut.

| Table                          | Une ligne par                                                        | Part                                       |
|--------------------------------|----------------------------------------------------------------------|--------------------------------------------|
| `findings`                     | signature, avec l'enveloppe la plus récente de toutes les sources    | rétention, sur `last_seen_ms`              |
| `finding_sources`              | signature et source, avec les colonnes propres à la copie            | rétention, sur `last_seen_ms`              |
| `finding_envelopes`            | signature, l'enveloppe de la ligne `findings`                        | avec sa ligne `findings`                   |
| `finding_source_envelopes`     | signature et source, l'enveloppe de la ligne `finding_sources`       | avec sa ligne `finding_sources`            |
| `finding_observations`         | signature, source et jour                                            | rétention, par jour entier                 |
| `finding_groupings`            | signature, source et valeur de regroupement effective                | rétention, sur `last_seen_ms`              |
| `finding_attributes`           | signature, source, identité de regroupement et paire captée          | rétention, sur `last_seen_ms`              |
| `finding_lineage`              | signature successeur et prédécesseur                                 | avec son successeur                        |
| `detection_ledgers`            | source et registre du daemon, avec son départ et le curseur du poll  | rétention, sur `last_read_ms`              |
| `detection_days`               | source, registre et jour UTC, avec ce que le jour dit de lui-même et les seuils appliqués | rétention, par jour entier                 |
| `detection_day_services`       | source, registre, jour UTC et service, avec les traces où le service apparaît | rétention, par jour entier                 |
| `detection_counts`             | signature, source, registre et jour UTC, avec ses détections et passages sous le seuil | rétention, par jour entier                 |
| `endpoint_heartbeats`          | source, service et endpoint                                          | rétention, sur `last_seen_any_ms`          |
| `source_state`                 | source, la joignabilité vue par le poll                              | rétention, sur `last_attempt_ms`           |
| `source_imports`               | source, son dernier push                                             | jamais                                     |
| `source_finding_imports`       | source, son dernier push de findings                                 | jamais                                     |
| `incidents`                    | incident et source                                                   | rétention, sur `last_seen_ms`              |
| `incident_attributes`          | incident, source et paire que porte chaque finding gelé              | avec son incident                          |
| `incident_finding_links`       | incident, source et signature gelée, avec son niveau de lien         | avec son incident                          |
| `incident_signatures`          | incident, source et signature gelée, tenus par des triggers          | avec son incident, par trigger             |
| `correlation_episodes`         | épisode et source                                                    | rétention, sur `last_seen_ms`              |
| `source_acks`                  | source et signature                                                  | rétention, sur `read_at_ms`                |
| `finding_actions`              | signature, avec son statut, son responsable et l'enveloppe du finding une fois `done` | jamais                    |
| `finding_action_events`        | changement de statut ou de responsable d'une action                  | jamais                                     |
| `endpoint_labels`              | service et endpoint, avec son nom métier                             | jamais                                     |
| `service_labels`               | service, avec son nom métier                                         | jamais                                     |
| `incident_reads`, `ack_reads`  | source                                                               | jamais                                     |
| `analysis_runs`                | run                                                                  | `Hub:Analysis:RunRetention`                |
| `terminal_tokens`              | jeton de terminal, par le SHA-256 de sa valeur                       | révocation, ou rétention passé `expires_at_ms` |
| `disclosures`                  | divulgation publiée, ses fichiers en BLOB                            | jamais, un retrait la garde                    |
| `disclosure_share_links`       | lien de partage, par le SHA-256 de son jeton                         | jamais, révocation et expiration le marquent seulement |
| `disclosure_deliveries`        | événement de webhook d'une divulgation                               | jamais                                         |
| `recap_reports`                | récap figé d'une période, généré ou à la demande                     | `Hub:Recaps:Retention`, sur `generated_at_ms` ; `Hub:Recaps:OnDemandRetention` pour un rapport à la demande |
| `recap_deliveries`             | livraison d'un rapport par webhook ou par e-mail                     | avec son rapport                               |
| `card_keys`                    | moitié publique et dates d'une clé de signature                      | jamais                                         |

`card_keys` ne tient que des clés publiques : chaque clé privée est un fichier de `card-keys/` à
côté de la base, hors de SQLite et donc hors de `backup` (voir
[OPERATIONS-FR.md](OPERATIONS-FR.md#clés-des-cartes-à-partager)).

`finding_attributes` garde chaque attribut de regroupement qu'un daemon a capté, jusqu'aux
huit du moteur, chacun sous l'identité de regroupement avec laquelle il est arrivé : la
première paire de cette observation, ou quatre chaînes vides quand l'observation n'a pas de
première paire bien formée, auquel cas aucune autre paire n'est enregistrée.
`finding_sources.service` est le service que cette source a remonté, ce que
`findings.service` n'est plus dès que deux sources divergent. `incident_attributes` tient
les paires communes à tous les findings gelés de la copie d'un incident par une source, ou
deux chaînes vides quand ils n'en partagent aucune, dérivées de la copie stockée chaque fois
qu'une lecture la change. Une lecture qui laisse la copie telle quelle, mêmes findings ou
recapture plus pauvre, ne fait que dater ses lignes du nouveau `last_seen_ms` de la copie.
Rien ne lit encore ces trois-là. Elles sont enregistrées avant le contrôle d'accès, qui y
fera correspondre les projets, pour que l'activer ne parte pas d'un historique vide.

Les trois tables de détections, ajoutées par le schéma V15, tiennent les registres des daemons
tels que lus. Une ligne de `detection_days` porte ce que ce jour dit de sa propre complétude :
scellé ou encore ouvert, un redémarrage, son taux d'échantillonnage, des traces délestées, des
ingestions rejetées et les détections au-delà du plafond de signatures du registre. Quand le daemon calcule le carbone, la ligne porte aussi les
grammes évitables du jour (médian et bas), les E/S évitables et les E/S totales, et les seuils
qu'il a appliqués. Une ligne de `detection_counts` peut porter les passages sous le seuil d'une
signature surveillée avec zéro détection, qu'aucune lecture ne compte. Une lecture
fenêtrée de `/api/findings` les replie, par source, en un compte servi et les raisons qui le
rendent incomplet, voir [API-FR.md](API-FR.md#ce-que-le-hub-ajoute-à-un-finding). Rien n'est
rétro-rempli : un jour antérieur à la mise à jour n'a pas de ligne et se lit inconnu.

Le récap, `GET /api/recap`, n'écrit rien. `RecapService` fait jusqu'à
quatre lectures fenêtrées des findings, chacune plafonnée à 50 000 (l'instantané garde les 5 000 priorités les plus coûteuses) : la période avec ses findings
acquittés, la période sans eux, les jours clos d'une période en cours, et la fenêtre précédente,
sautée le premier jour d'une période. Il fait ensuite une lecture de couverture des jours des sources et une lecture
carbone de leurs grammes évitables, joint les actions et les libellés, lit les incidents, et lit en dernier les jours
de registre pour les tendances (leurs traces par service, seuils, débordement et détections, du début de la période
précédente à la fin de la période ou à aujourd'hui), sautée elle aussi le premier jour d'une période. Le calcul
est pur et vit dans `Recaps/` : la période, le classement, les tendances (un test de rapport de taux, `RateRatio`), les mouvements, le
jugement de couverture, la valorisation carbone et la phrase par type. Les cartes à partager
ajoutent le trimestre, le semestre et l'année, et l'API du récap ne prend toujours qu'un jour,
une semaine ou un mois. Le service est une classe simple à dessein : les rapports qu'envoie un
abonnement le réutilisent tel quel.
`RecapGenerator` fige la dernière période close de chaque abonnement dans `recap_reports` une
fois ses ledgers scellés, `RecapReportRenderer` écrit le HTML autonome d'un instantané stocké,
`RecapDeliveryWorker` envoie les lignes dues de `recap_deliveries` aux webhooks et, par
`RecapMailer`, au relais SMTP, et `RecapLoop` fait tourner le générateur et le worker toutes les
15 secondes. `RecapJobs` mène le même calcul pour l'écran en dehors de la requête, sur un fil à lui, prévenu de
chaque étape à mesure que `RecapService` y entre, et garde en mémoire chaque récap calculé pour son
audience et sa requête, une journée pour une période close et 10 minutes pour une période en cours ou
dont un jour est encore compté, au plus 2 en cours et 32 en tout. Un redémarrage les oublie tous.

Chaque démarrage complète ce qu'un build plus ancien a laissé de côté : les lignes
d'attributs d'une copie dont l'observation la plus récente n'en a aucune, le service d'une
copie qui n'en a pas, tous deux depuis l'enveloppe propre à cette copie, et les paires de
chaque copie d'incident sans ligne ou datée d'autre chose que son `last_seen_ms`, ce que
seule l'écriture d'un build plus ancien laisse. Une image ramenée sous cette version puis
remontée est donc couverte au démarrage suivant. Une copie écrite avant l'existence de
l'enveloppe par source n'a ni l'un ni l'autre tant que sa source ne la remonte pas de
nouveau. Le coût de ce démarrage est mesuré dans
[BENCHMARKS-FR.md](BENCHMARKS-FR.md#démarrer-sur-une-base-remplie).

## Le contrôle d'accès

`Hub:Access` est compilé une fois, à la première demande, en `AccessPolicy`
(`Access/AccessPolicy.cs`) : les motifs de chaque projet, les permissions de chaque rôle, les
attributions, les groupes internes par sujet membre, les ensembles d'administrateurs, et
l'empreinte SHA-256 de chaque jeton machine, jamais le jeton. `Program.cs` l'enregistre quel
que soit le réglage, parce qu'un handler partagé par les deux modes le prend comme service,
et que le Request Delegate Generator lirait un type absent du conteneur comme un corps JSON,
qu'un `GET` refuse. Contrôle d'accès désactivé, il ne construit rien et chaque portée qu'il
calcule est illimitée : chaque handler garde le SQL d'aujourd'hui.

Pour un appelant et une permission, `AccessPolicy.Scope` rend un `AccessScope`
(`Access/AccessScope.cs`) : illimité, rien, ou l'union des motifs des projets attribués. Un
`AccessPattern` reconnaît une copie de finding, une signature à une source, sur trois
choses : la source, le service propre à la copie dans `finding_sources.service`, jamais le
`findings.service` de la flotte qu'un import réécrit, et les lignes de la copie dans
`finding_attributes`. Une lecture demande qu'une ligne corresponde, quel que soit le
regroupement avec lequel elle est arrivée ; une écriture, pour `acks.write`,
`actions.write` et `analyses.run`, demande que chaque identité de regroupement de la copie,
marqueur sans regroupement compris, porte la clé et que chacune de ses valeurs corresponde. Un run de
traces sur un service est jugé sur les copies de ce service que le Hub tient dans
l'environnement du backend, et chacune doit correspondre en écriture ; `CoversSubject`
évalue les copies qu'on lui passe, et l'appelant qu'ajoutera l'application les choisit par
environnement. Les copies d'incident correspondent sur leurs paires dans
`incident_attributes`.

`Storage/HubDatabase.Access.cs` tient la même correspondance de lecture en SQL, pour les
lectures filtrées. Une requête s'ouvre sur la CTE `ap`, qui décode une
seule fois l'unique paramètre lié `$access_patterns` au lieu d'une fois par ligne et par
motif, puis teste `visible`, les copies dans la portée, ou `IncidentAccess`. Les parties se
comparent avec `=` ou `substr`, jamais `LIKE` ni `GLOB`, qui ignorent la casse et donnent un
sens à `%` et `_`. `AccessScopeParityTests` fait passer une même table de motifs par les deux
sur les lignes qu'écrit le rattrapage de H1 lui-même, et un test explicite mesure la CTE,
voir [BENCHMARKS-FR.md](BENCHMARKS-FR.md#portée-daccès-sur-100-000-copies).

**Qui appelle.** Avec l'accès activé, `HubAuthentication` enregistre un schéma de
politique, `hub`, qui renvoie une requête portant `Authorization: Bearer` vers
`HubTokenHandler` (`Access/HubTokenHandler.cs`) et toute autre vers le schéma du cookie, dont
le challenge va toujours au fournisseur. Le handler de jetons compare l'empreinte du bearer
à celle de chaque jeton machine par `AccessPolicy.MachineTokenName`, et une correspondance
devient un principal dont le sujet est `machine:<nom>`. La connexion chez le fournisseur
ajoute au cookie le sujet, les groupes du fournisseur qu'une autorisation nomme, `hub:access` et
`hub:caller`. `AccessCaller.Of` lit ces claims une fois par requête. Après l'autorisation,
une porte refuse l'écriture d'une machine et une écriture du navigateur sans
`Sec-Fetch-Site: same-origin`. Un premier middleware, qui tourne dès que la connexion est
active, accès actif ou non, pose `frame-ancestors 'self'` sur chaque réponse.

**Connexion du terminal.** `ApiEndpoints.MapTerminalAccess` (`Api/ApiEndpoints.Terminal.cs`)
ne déclare le flux d'appareil qu'avec `Hub:Auth:TrustedProxyNetworks` renseigné, puisque
l'adresse cliente qu'il enregistre est celle que `ForwardedHeaders` prend de ces seuls
réseaux, normalisée par `ClientAddress` (un client IPv6 par son /64).
`DeviceAuthorizations` (`Access/DeviceAuthorizations.cs`) garde en mémoire les codes en
attente, avec leurs plafonds, l'intervalle d'interrogation et les codes ratés de chaque
personne. Les routes d'approbation lisent le ticket du cookie, jamais `HttpContext.User`,
donc un bearer n'approuve rien. Une approbation récupérée devient une ligne de
`terminal_tokens` par `HubDatabase.Tokens.cs`, qui garde le SHA-256 du jeton, le sujet qui
l'a approuvé et les groupes du fournisseur qu'il avait. `HubTokenHandler.TerminalAsync`
relit un bearer `pshub_` en un principal de type `terminal_token`, avec ces groupes figés,
le contrôle `RequiredGroups` de l'étape 1, et jamais admin.

**Où la portée s'applique.** `FindingQuery.Access` et `IncidentQuery.Access` portent la
portée `findings.read` jusqu'au SQL : avec des motifs, la lecture des findings prend
toujours sa branche bornée et chaque endroit qui testait une source teste la paire
`(signature, source_id)` contre `visible`, avant la pagination. Le relais d'acquittement lit
la copie de cette source avec `ReadAckTargetAsync` et la compare en C#. La visibilité d'un
run, `RunRule` dans `ApiEndpoints.Analysis.cs`, lit les copies du service demandé dans
l'environnement du run par `ReadServiceCopiesAsync`, une fois par environnement et par
service pour une requête, et le listing parcourt `analysis_runs` du plus récent au plus
ancien jusqu'à sa limite.

## Les divulgations

Une divulgation périodique est produite et signée hors du Hub : une tâche planifiée, en pratique
un workflow de CI, passe `perf-sentinel disclose` sur les archives des daemons de production et
cosign sur sa sortie, puis la publie sur le Hub. Le Hub n'y ajoute aucun chiffre. Son code vit
dans `Disclosures/` et dans trois fichiers de routes d'`Api/`.

**Publication.** `ApiEndpoints.Disclosures.cs` admet une requête sur la clé d'import, sa
taille, son type de média et une porte à une place, lit les trois parties, et fait lire à
`DisclosureEnvelope` l'identité du rapport, sa période, sa confidentialité et ses chiffres
principaux. `DisclosureRenderer` écrit les fichiers dans un répertoire temporaire privé et y
lance le `disclose-pdf` du moteur embarqué, dont il ne lit que le code de sortie et l'unique
ligne de raison, jamais la sortie d'erreur. La sortie 0 stocke le PDF, l'empreinte vérifiée et
le lien aussi quand une attestation est venue. Les sorties 1 et 3 refusent la publication et
ne stockent rien, sauf `output_unwritable`, un ennui du Hub lui-même. Celle-ci, la sortie 5, un
dépassement de délai et un moteur sans `disclose-pdf` stockent les fichiers sans PDF. Les
événements `published` de la publication sont mis en file dans la même requête.

**Stockage.** Le schéma V13 (`Storage/Schema.cs`) ajoute les trois tables ci-dessus. Les
fichiers sont dans des colonnes BLOB tels que reçus, si bien que le `VACUUM INTO` de la
sauvegarde les emporte, et une liste ne sélectionne jamais ces colonnes. Un lien de partage
est stocké comme le SHA-256 de son jeton. Une ligne de livraison garde le nom du webhook,
jamais son URL.

**Lecture et partage.** `ApiEndpoints.DisclosureReads.cs` sert la liste, le détail, les
fichiers et les actions de gestion derrière `disclosures.read` et `disclosures.manage`.
`DisclosureDownloads` nomme les cinq fichiers que lui et `ApiEndpoints.Share.cs` servent, et
calcule `SHA256SUMS`. `/share/` se tient hors de la politique d'accès et répond un même `404`
nu pour tout ce qu'il ne sert pas. `ShareDownloadCounter` compte les téléchargements en
mémoire, si bien qu'une requête anonyme n'écrit jamais dans SQLite, et
`ShareDownloadFlusher` les ajoute aux liens une fois par minute.

**Webhooks.** `DeliveryLoop` lance `DeliveryWorker` toutes les 15 secondes sur les lignes dues
de `disclosure_deliveries`. `WebhookDelivery` écrit le corps et son HMAC. Le worker poste par
un client HTTP nommé qui lui est propre, qui ne suit aucune redirection, ne garde aucun cookie
et ne journalise rien, si bien qu'une URL de webhook n'atteint jamais une ligne de journal.

## Les cartes à partager

Une carte à partager porte les chiffres du Hub pour une période close, signés et dessinés par le
moteur embarqué. Le Hub calcule chaque chiffre et chaque donnée des phrases, le moteur signe et
dessine, et personne d'autre n'écrit sur la carte que les trois champs libres. Son code vit dans
`Cards/` et dans `Api/ApiEndpoints.Cards.cs` avec `Api/CardRequest.cs`, qui lit le corps.

**Les lectures.** `CardService` juge d'abord la période sur les registres de détections, par
`ReadRecapCoverageAsync` et `RecapCoverage.Judge` du récap, en ne gardant que les sources dont le
registre a commencé avant la fin de la période. Ces sources forment le périmètre signé. Il lit
ensuite les actions terminées avec le finding figé à leur passage en `done`
(`frozen_finding_json`), les sources qui ont compté chacune, et ce qui confirme une correction :
les jours scellés d'une source joignable, à partir de la semaine qui précède l'action, avec leurs traces,
leurs seuils et leur trafic par service et les détections des signatures de l'action, que `ActionVerdict` juge comme le récap, les 7 jours d'avant l'action contre les jours d'après. Une histoire y ajoute
les jours de carbone avant la correction et les jours de signal après
(`below_threshold_passes` avec les seuils du jour), une courbe les totaux par jour de six
périodes au plus. `CardRules` porte les refus et leurs phrases, `CardFigures` le calcul,
`CardEnvelope` et `CardTypes` ce que portent un finding figé et son type.

**Le moteur.** `CardRenderer` écrit `card.json` et une copie de la clé privée dans un répertoire
temporaire privé, lance `card render`, ne lit que son code de sortie et sa ligne de résultat, et
supprime le répertoire. La vérification du rattachement est un second lancement, sur le PNG qu'il
vient de produire, `verify-card --online`, seul chemin des cartes qui touche le réseau : le
service DNS sur HTTPS et le domaine de l'organisation. Chaque lancement occupe une place de
`CardRenderGate` (`Hub:Cards:MaxConcurrentRenders`, 2 par défaut), et une requête qui n'en trouve
aucune libre reçoit `503 Retry-After: 5`.

**La clé.** `CardKeys` fait produire la clé de signature par le moteur à la première carte
(`card keygen`). Son fichier privé est dans `card-keys/` à côté de la base, hors de SQLite et donc
hors de la sauvegarde. Sa moitié publique et ses dates sont dans `card_keys` (schéma V20), jamais
purgée, pour qu'une carte signée par une clé retirée reste vérifiable. Remplacer ou révoquer une
clé supprime son fichier privé. `CardKeyLines` écrit les enregistrements DNS TXT et le fichier
`/.well-known/perf-sentinel-key` qu'un administrateur publie.

## Un run atteint toujours un état terminal

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="https://raw.githubusercontent.com/Institut-du-Numerique-Responsable/PerfSentinelHub/main/docs/diagrams/svg/run-states_fr_dark.svg">
  <img alt="Les états que traverse un run et qui déplace chaque arête" src="https://raw.githubusercontent.com/Institut-du-Numerique-Responsable/PerfSentinelHub/main/docs/diagrams/svg/run-states_fr.svg">
</picture>

Quoi qu'il arrive, une ligne ne reste pas en `running`. Un process qui meurt en cours de
run laisse une ligne orpheline, et le démarrage suivant la marque `interrupted` plutôt
que de la laisser à l'état de question.

Rien n'est rejoué. Une reprise silencieuse lancerait une seconde requête lourde vers un
backend que personne n'a demandé d'interroger deux fois, donc un run interrompu attend
qu'un humain décide. `expired` n'est pas un échec non plus : le rapport a été supprimé à
l'heure prévue et le run garde ses paramètres, donc il peut être relancé tel quel.

## Modifier un schéma

Chaque figure est un module Python de [`../diagrams/src/build/`](../diagrams/src/build), copie
adaptée du build du moteur : les figures du Hub en partagent la palette, la typographie et les
puces de code. Un module dessine sa figure en clair et en sombre, en anglais et en français, et
le build exporte les quatre SVG en passant par les contrôles de la skill `diagram-design`. Son
[README](../diagrams/src/build/README.md) donne la commande et la version épinglée de la skill.

Les figures dessinent des valeurs du code : horloges de rétention, backoff du poll, plafonds
d'import, nombre de workers, statuts des runs et codes d'échec. Chaque module les nomme avec le
fichier C# d'où elles viennent, et `build.py --check-constants` échoue quand l'une d'elles a
changé dans le code sans changer dans la figure. Le workflow `Diagram constants` lance ce
contrôle sur chaque pull request qui touche le build ou un fichier C#.

Les deux fichiers d'une paire doivent exister, dans chaque langue. Un schéma livré avec la
seule variante claire est une dalle blanche pour tout lecteur en thème sombre. Le build écrit
les quatre d'un coup, et un second build réécrit les mêmes octets.

## Chaque flèche, confrontée au code

Le premier schéma affirme une topologie. C'est ici qu'elle se vérifie : chaque flèche
correspond à un appel réel. Désigné par symbole plutôt que par ligne, un numéro de ligne
étant faux dès la première édition au-dessus de lui.

| Flèche                                            | Où elle vit                                                                                                    |
|---------------------------------------------------|----------------------------------------------------------------------------------------------------------------|
| Navigateur vers le Hub, le lanceur lit            | `Api/ApiEndpoints.Analysis.cs`, les quatre routes qu'il déclare                                                |
| Greffon ou CI vers le Hub                         | `Api/ApiEndpoints.cs`, `GetFindingsAsync`                                                                      |
| Daemon vers le Hub, le push                       | `Api/ApiEndpoints.cs`, `ImportFindingsAsync`, qui range par `TryUpsertBatchAsync`                              |
| Hub vers le daemon, le poll                       | `Collection/DaemonClient.cs`, `FetchStatusAsync` et `FetchFindingsAsync`                                       |
| Hub vers le daemon, l'export d'un run             | `Collection/DaemonClient.cs`, `FetchReportSnapshotAsync`                                                       |
| Hub vers le daemon, la config d'une ligne dépliée | `Collection/DaemonClient.cs`, `FetchConfigAsync`                                                               |
| Hub vers le daemon, les incidents                 | `Collection/DaemonClient.cs`, `FetchIncidentsPageAsync`, paginé par `SourcePoller` vers `UpsertIncidentsAsync` |
| Hub vers le daemon, les acquittements             | `Collection/DaemonClient.cs`, `FetchAcksAsync`, reflété par `AckReader` vers `ReplaceSourceAcksAsync`          |
| Hub vers le daemon, le registre de détections     | `Collection/DaemonClient.cs`, `FetchDetectionsPageAsync`, paginé par `DetectionReader`                         |
| Daemon vers le Hub, le push de détections         | `Api/ApiEndpoints.cs`, `ImportDetectionsAsync`, qui range par `TryMergeDetectionPageAsync`                     |
| Hub vers le daemon, le relais d'acquittement      | `Api/ApiEndpoints.Acks.cs`, `RelayAckAsync`, écrit par `AckRelay` via `SendAckAsync`                           |
| La joignabilité, posée et effacée                 | `Collection/SourcePoller.cs`, les deux appels `MarkSource` et `UpsertBatchAsync`                               |
| Hub vers SQLite                                   | `Storage/Schema.cs`                                                                                            |
| Le Hub lance le moteur pour un run                | `Analysis/AnalysisRunner.cs`, une fois pour un run sur daemon, deux pour un backend de traces                  |
| Un rendu relancé sans les onglets de base         | `Analysis/AnalysisRunner.cs`, `RenderWithDbStatAsync`, quand `pg-stat` ou `mysql-stat` le fait échouer         |
| Le Hub lance le moteur pour cartes et PDF         | `Cards/CardKeys.cs`, `Cards/CardRenderer.cs`, `Disclosures/DisclosureRenderer.cs`                              |
| Le Hub sonde le moteur au démarrage               | `Analysis/EngineProbe.cs`, `--version` et trois `--help`                                                       |
| Le moteur écrit le rapport                        | `Analysis/AnalysisRunner.cs`                                                                                   |
| Le rapport servi dans l'iframe                    | `Api/ApiEndpoints.Analysis.cs`, `GetReportAsync`                                                               |
| Hub vers api.github.com                           | `Collection/UpdateChecker.cs`, `ReadAsync`, seul appel sortant actif par défaut qui ne vise pas une source     |
| Hub vers Jira                                     | `Jira/JiraClient.cs`, seulement avec `Hub:Jira`                                                                |
| Hub vers le relais SMTP                           | `Recaps/RecapMailer.cs`, `SendAsync`, seulement avec `Hub:Recaps:Smtp`                                         |
| Hub vers les récepteurs de webhooks               | `Disclosures/WebhookDelivery.cs`, `PostAsync`, pour les récaps et les divulgations                             |
| Moteur vers cloudflare-dns.com                    | `Cards/CardRenderer.cs`, `VerifyAsync`, `verify-card --online`, vérification du rattachement d'une carte       |
| CLI vers le Hub, la connexion du terminal         | `Api/ApiEndpoints.Terminal.cs`, `StartDeviceAsync`, `PollDeviceAsync`, `RevokeTokenAsync`                      |
| Navigateur vers le Hub, l'approbation             | `Api/ApiEndpoints.Terminal.cs`, `DevicePageAsync`, `VerifyDeviceAsync`, `ApproveDeviceAsync`                   |
| CLI vers le Hub, avec un jeton de terminal        | `Access/HubTokenHandler.cs`, `TerminalAsync`, sur `FindTerminalTokenAsync`                                     |
