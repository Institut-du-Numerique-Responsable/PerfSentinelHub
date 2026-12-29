# Limites

Tout ce qui suit est déjà écrit ailleurs dans ces documents, à côté de la
fonction que cela contraint. Cette page les rassemble pour qu'on puisse lire les
bornes d'un seul tenant avant de déployer, plutôt que de les découvrir une par
une.

## Ce que le Hub déclare au lieu de le mesurer

`Environment` et `RetentionHours` sont repris de la configuration tels quels et
ne sont confrontés à rien. Un déploiement mal configuré peut étiqueter de la
production en staging sans que rien ne le contredise. Le lanceur marque la
moitié déclarée d'une ligne par un contour en pointillé. Voir
[CONFIGURATION-FR.md](CONFIGURATION-FR.md).

Un backend de traces n'est jamais interrogé. Seul un daemon l'est, donc une
source Tempo ou d'API de requêtage Jaeger n'affiche ni version de producteur ni
dernier succès. C'est la conception, pas un défaut.

## Ce qu'un poll peut dire, et ce qu'il ne peut pas

Le daemon perf-sentinel 0.11.x plafonne `/api/findings` à 1 000 lignes. Le Hub
utilise exactement ce plafond et avertit quand il est atteint, parce que
l'instantané peut être incomplet, sauf si le daemon pousse vers le Hub et
qu'une poussée de findings est arrivée dans les deux dernières heures (voir DEPLOYMENT-FR.md). Une couverture à fort volume passe par
l'exportateur push borné, pas par le poll.

Un poll qui omet un finding ne le résout pas. Le tampon circulaire du daemon
peut simplement l'avoir évincé, et absent n'est pas la même chose que disparu.
Seule la rétention retire une ligne.

Le Hub relève les jours où chaque source a observé un finding, et ce relevé
commence le jour où la version qui l'écrit est déployée. Rien n'est rempli
après coup : pour un jour antérieur, le Hub ne détient que le `first_seen` et le
`last_seen` d'un finding, pas les jours entre les deux. La copie d'un finding
propre à une source commence de la même façon, à sa première observation après
la mise à niveau.

Une fenêtre `from` et `to` sur `/api/findings` retient des jours entiers, coupés
à minuit UTC sur l'horloge du Hub, donc une fenêtre plus étroite qu'un jour liste
quand même ce qu'une source a observé à n'importe quelle heure de ce jour. La
présence est supposée là où rien n'a été relevé : entre le `first_seen` d'un
finding pour une source et le premier jour que le Hub a relevé pour elle, et
jusqu'à son `last_seen` pour une paire sans aucun jour relevé, ce qui est le cas
de toutes les paires d'une base antérieure au relevé. Sans cette règle, un Hub
mis à niveau se lirait vide sur tout son passé. Avec elle, un finding disparu
puis revenu avant son premier jour relevé se lit comme continu.

La rétention (`Hub:Retention`) retire un jour relevé alors que le finding
lui-même peut rester, et le premier jour relevé ne bouge pas. Une fenêtre qui
tombe tout entière sur des jours retirés, après ce premier jour, ne liste donc
rien, même pour un finding présent tout du long.

Le Hub reflète les acquittements actifs de chaque daemon et n'en est jamais le
propriétaire. Le miroir a la fraîcheur du dernier poll de ce daemon, sauf si un
acquittement relayé par le Hub l'a rafraîchi depuis, donc un acquittement pris
ou révoqué directement sur le daemon apparaît au poll suivant. Un daemon
antérieur à 0.24.0 n'est jamais interrogé, parce qu'il ne sait pas lister sa
baseline de CI, et ses findings sont jugés sur leur seule enveloppe, comme
avant.

Un daemon qui liste 1 000 acquittements ou plus a atteint son propre plafond, et
le Hub consigne cette lecture `truncated`. Les acquittements qu'il a listés
apparaissent dans `acks`, mais une liste dont la fin manque ne peut pas dire
qu'un finding n'est pas acquitté, donc elle ne décide pas de
`include_acked=false` et cette source retombe sur l'enveloppe.

Le relais d'acquittement écrit un acquittement d'exécution sur un seul daemon,
celui qui se trouve derrière la source nommée dans la route. Un finding que
portent trois sources demande trois acquittements, et rien n'en diffuse un seul.
Un acquittement tenu par la baseline de CI d'un daemon ne peut pas être révoqué
par le relais, ni par l'API du daemon elle-même : le daemon répond `404`, et la
baseline change par l'édition de son fichier, sous revue. Une révocation est
relayée pour un finding que le Hub détient sur cette source, ou pour un
acquittement qu'il reflète depuis elle. Une fois le finding retiré par la
rétention, son acquittement ne peut être révoqué depuis le Hub qu'après qu'un
poll l'a listé, ce qui n'arrive jamais avec un daemon antérieur à 0.24.0. Voir
[API-FR.md](API-FR.md#relais-dacquittement).

La joignabilité est à sens unique. Un daemon qui pousse avec succès prouve
qu'il peut joindre le Hub, pas que le Hub peut le joindre, et seul un poll
réussi efface `unreachable_since_ms`. Une source dont le push arrive alors que
son poll échoue continue de rapporter `unreachable_since`. Voir
[OPERATIONS-FR.md](OPERATIONS-FR.md).

## Ce qu'affirme une corrélation

Une corrélation est une co-occurrence répétée, pas une cause : deux findings
qui se déclenchent sans cesse l'un après l'autre dans le délai réglé sur le
daemon, ce qui ne dit pas que l'un provoque l'autre.

Depuis perf-sentinel 0.52.0, un daemon ne publie une paire que si sa q-value vaut au plus son
`fdr_alpha`, 0,05 par défaut, et que la paire a coïncidé au moins `min_co_occurrences` fois, 5 par
défaut (un `min_confidence` au-dessus de 0, déprécié, ajoute encore un plancher au taux de
déclenchement). Une paire d'un daemon plus ancien était publiée sur un plancher de son taux de
déclenchement, 0,7 par défaut, et ne porte ni lift ni q-value, ce que l'écran affiche comme un
tiret. Un lift manque aussi quand le daemon n'attendait aucune co-occurrence pour la paire, et il
marque alors le test approximatif. Le Hub montre trois chiffres :

- le taux de déclenchement (`confidence`) est la part des occurrences du premier finding que le
  second a suivies dans le délai. Depuis perf-sentinel 0.52.0, une rafale, c'est-à-dire des
  occurrences du premier finding séparées de moins que le délai, compte pour une seule : c'est donc
  un taux par rafale et non par occurrence ;
- le lift est le nombre de co-occurrences vues divisé par le nombre que le daemon attend si les deux
  findings se déclenchaient indépendamment dans chaque strate de 30 s, donc 1 est ce que donne le
  hasard et 4 est quatre fois plus ;
- la q-value est le taux de fausses découvertes auquel la paire serait publiée : à 0,05, au plus
  environ une paire sur vingt parmi celles publiées à ce niveau est attendue comme une
  coïncidence, au sein d'un seul instantané de la fenêtre du daemon et sous les conditions que
  donnent les limites du moteur, liées plus bas.

Un épisode garde le lift le plus haut et la q-value la plus basse de ses envois, et l'écran des
corrélations montre, pour une paire, le plus haut et la plus basse de ses épisodes. Un ≈ après la
q-value d'un épisode dit que le dernier test de la paire était approximatif. Quatre limites en
découlent :

- la q-value dépend du nombre de paires que le daemon teste, qui bouge quand des findings entrent
  dans sa fenêtre et en sortent, si bien qu'une paire proche de `fdr_alpha` peut disparaître puis
  revenir sans que ses propres comptes aient changé. La règle qui ferme un épisode après son écart
  sans co-occurrence fait de chaque retour un ou plusieurs épisodes, et une absence ne montre pas
  que le couplage a cessé ;
- deux findings qui montent tous deux au même pic de trafic peuvent coïncider sans aucun couplage
  entre eux. Le daemon teste chaque strate de 30 s de sa fenêtre à part, ce qui réduit cet effet
  sans le supprimer, et un couplage limité à une seule rafale ne se distingue pas d'une rafale
  partagée. Les [limites du moteur](https://github.com/Institut-du-Numerique-Responsable/perf-sentinel/blob/main/docs/LIMITATIONS.md#cross-trace-correlation) décrivent cet angle mort ;
- la q-value ne borne la part attendue de fausses paires que si les p-values du daemon ne sortent
  pas trop petites. Quatre cas ne le garantissent pas, avec perf-sentinel 0.58.3 aussi : un premier finding
  calé sur la fin de ses strates de 30 s, un premier finding à plus de 200 occurrences
  comptées, des findings horodatés dans le futur et des findings périodiques. Deux traitements sans
  rapport mais de même période coïncident à chaque fois quand leurs phases tombent dans le délai ;
- un daemon antérieur à perf-sentinel 0.58.3 peut publier des paires sans rapport quand le premier
  finding se déclenche par rafales, ou régulièrement avec moins que le délai entre deux
  occurrences : il en comptait trop, et la p-value sortait trop petite. Après la mise à jour, les
  comptes de ces findings baissent et ces paires ne sont plus publiées, mais les épisodes déjà
  poussés restent dans le Hub avec leurs chiffres jusqu'à ce que la rétention les retire.

## Ce qu'affirme un niveau de lien d'incident

Un niveau de lien est un soupçon à vérifier, pas une cause. Son signal d'intensité compare la
part d'un finding dans les findings figés de l'incident, pendant la fenêtre, à sa part dans ces
mêmes findings sur les jours couverts d'avant : une heure chargée, qui fait monter tous les
comptes pareil, ne se lit donc pas comme un pic. Il en découle trois choses :

- la part se prend parmi les findings connus de l'incident lui-même : le seul finding connu d'un
  incident n'a pas de part à comparer (`intensity_alone`), et un finding qui en fait
  d'habitude l'essentiel ne peut monter que jusqu'à l'inverse de sa part habituelle ;
- quand les gros findings habituels se taisent pendant la fenêtre, les autres pèsent davantage
  et peuvent paraître plus intenses que leurs propres comptes ne le diraient ;
- comme le registre des détections est compté par regroupement, un finding figé est comparé à
  l'historique de son propre regroupement : un incident restreint, dont l'alerte nomme un
  namespace, lit ses findings face au passé de ce namespace, pas de toute la source. Les passages
  sous le seuil restent comptés par signature.

L'intensité est un rapport de deux parts, pas un test, et chaque part vient d'un seul collecteur :
celle de la fenêtre, des findings que le daemon a figés sur l'incident, la part habituelle, du
registre des détections. Les deux échelles s'annulent, c'est pourquoi une heure chargée ne la
fait pas bouger. Quand la part de la fenêtre ne peut pas se connaître, l'intensité se lit inconnue
(`intensity_unknown`) et le finding ne pèse dans aucun des deux totaux : c'est le cas d'une ligne
figée dont le `seen_count` est absent, n'est pas un entier ou n'est pas positif, et de toute
signature de l'incident qui a une telle ligne. Un finding nouveau pour le registre se lit
toujours `intensity_new`, quel que soit son `seen_count`. Les règles d'avant la version 6
comptaient une telle ligne pour une seule fois vue : chaque incident qu'elles ont évalué est donc
évalué de nouveau, une fois.

Les seuils sont des heuristiques de classement que le produit a choisies, pas les résultats d'un
test. Une intensité d'au moins 1,5 fois la part habituelle se lit moyenne, d'au moins 3 fois
élevée (`MediumIntensityRatio`, `HighIntensityRatio`) ; avec un mécanisme compatible, une
saturation de 0,9 ou plus remonte un signal moyen à élevé (`SaturationBoost`). Une récurrence se
lit élevée à partir de 2 incidents antérieurs (`RecurrenceMinEarlier`), avec le finding dans la
moitié d'entre eux ou plus (`RecurrenceHighShare`) et dans au moins deux fois la part des jours
couverts où il est d'ordinaire vu (`RecurrenceHighFactor`). Aucun n'affirme plus qu'un ordre dans
lequel regarder.

Le passage aux comptes par regroupement met quelques jours à se stabiliser, et c'est la mise à
jour du daemon qui compte :

- tant qu'aucun des jours couverts d'un incident n'a été envoyé découpé, chaque finding de
  l'incident lit la somme de sa signature sur tous les jours couverts, comme avant le découpage :
  une source dont le daemon ne découpe pas encore garde ses parts habituelles. Dès que l'un
  d'eux l'a été et qu'un finding figé porte un regroupement, tout l'incident ne lit que les jours
  découpés, ses findings sans regroupement compris : sur une flotte à regroupements, c'est le cas
  de chaque incident, pas seulement des incidents restreints, et la comparaison par regroupement
  s'améliore ensuite jour après jour jusqu'à la base de 7 jours ;
- un incident évalué avant la mise à jour est évalué de nouveau une fois avec la version 6, jour
  découpé ou non. Celui dont les sept jours couverts précèdent tous le premier jour que son daemon
  a envoyé découpé lit la même base qu'avant : ses niveaux ne bougent que là où un `seen_count`
  était inconnu ;
- l'ordre prévu est le Hub d'abord, puis le daemon. Un daemon mis à jour avant le Hub ne trouve
  pas la route par regroupement, se replie sur l'ancienne et continue de pousser des totaux par
  signature jusqu'à son redémarrage, même une fois le Hub mis à jour : redémarrez le daemon
  après la mise à jour du Hub. D'ici là, le Hub garde ce registre par signature, son poll
  compris, donc ses totaux restent entiers ;
- un registre n'est jamais stocké sous les deux formes : celui dont les comptes sont arrivés
  d'abord par signature se lit par signature jusqu'à sa fin, et celui arrivé découpé se lit
  découpé. Une page de l'autre forme n'ajoute aucun compte, et le poll apporte ces comptes sous
  la forme du registre tant que le daemon garde le jour.

## Ce qu'affirment `status` et `lineage`

`status` est une présomption, pas un verdict. Il est dérivé à la lecture depuis
des données que le Hub détient déjà, et `likely_resolved` signifie que
l'endpoint bat encore sans le finding, pas que quelqu'un l'a corrigé.

Le lignage relie une signature mutée à sa devancière seulement quand exactement
un finding stocké correspond. L'ambiguïté n'enregistre rien, parce que nommer
l'un de plusieurs candidats serait une supposition. Voir [API-FR.md](API-FR.md).

`last_seen` est la dernière détection du daemon source, ramenée à l'horloge du Hub
quand celle du daemon avance. Une horloge de daemon en retard n'est pas corrigée,
donc ses findings vieillissent d'autant plus tôt. Un producteur qui omet
`stored_at_ms` est daté par le poll qui l'a lu, ce qui garde un tel finding `active`
tant que son anneau le retient.

## Ce qu'affirme un compte de détections

Une lecture de `/api/findings` avec `from` ou `to` sert combien de fois les daemons
ont détecté chaque finding, d'après les registres de détections de perf-sentinel
0.37.0 et suivants. Le compte n'est exact que quand `detections_complete` vaut true.
Sinon c'est une borne basse, la somme de ce qui est connu, avec ses raisons dans
`detections_gaps`. Null signifie que rien n'est connu, jamais zéro. Voir
[API-FR.md](API-FR.md#ce-que-le-hub-ajoute-à-un-finding).

Une détection est un finding que le daemon émet, compté avant que son anneau, ses
acquittements ou son push ne le voient. Un finding acquitté compte toujours, comme
son gaspillage compte toujours dans `io_waste_ratio`. Une trace peut produire
plusieurs findings d'une même signature, un appel redondant aux paramètres
différents, un groupe fanout ou serialized par parent, plusieurs valeurs de
regroupement, et chacun compte. Les findings slow entre traces comptent avec 0 I/O
évitable. Un fragment de trace réanalysé après que sa fenêtre l'a évincé compte tel
que le détecteur l'a émis. `seen_count` garde son sens, les détections que l'anneau
du daemon retient encore, et n'est pas un volume.

Un daemon ne garde son registre qu'en mémoire, donc tout arrêt, propre ou non, est un
trou : le jour où un registre démarre et le dernier jour d'un registre arrêté se
lisent `restart`. Le Hub additionne les registres successifs d'une source. Un daemon
lu par poll seul perd ce qu'il a compté entre la dernière lecture du Hub et son
arrêt. Un daemon qui pousse envoie un dernier tour pendant son drain.

Rien n'est extrapolé. Sous échantillonnage ou délestage, le compte est ce que le
daemon a analysé, et le Hub sert le plus petit taux d'échantillonnage des jours
comptés dans `detections_sampling_rate`. Un consommateur qui extrapole à partir de lui
doit le dire. Certaines pertes n'ont aucun signal au daemon : une ingestion refusée en
`413`, un message gRPC trop gros, le socket JSON et la troncature par trace. Un jour
peut donc se lire complet alors que des traces n'ont jamais atteint le détecteur. Les
spans qu'un SDK ou un exporteur perd sous la charge n'atteignent pas non plus le daemon :
même un compte complet est une borne basse de ce qu'a fait l'application.

Depuis perf-sentinel 0.51.0, chaque jour porte aussi les traces que le daemon a
analysées, les traces de chaque service, le seuil et la fenêtre N+1 qu'il a appliqués,
les modèles d'énergie qui ont valorisé son carbone et la borne haute de ce carbone. Le
moteur garde au plus 256 noms de service à part par jour et additionne les traces des
autres, et des noms qu'il ne peut pas suivre, sous `_other`. Une trace compte une fois
pour chaque service qu'elle traverse : la somme par service peut donc dépasser
`traces_analyzed`. Le Hub refuse une page dont un jour dépasse 1 025 clés de service, un
plafond de défense qui lui est propre, au-dessus des 257 du moteur. Les pages successives
d'un jour se fusionnent en gardant le maximum, et de deux listes de modèles d'énergie le
Hub garde celle dont les libellés, mis bout à bout, forment la chaîne la plus longue, ou
celle qui se trie en dernier à longueur égale. Les modèles d'énergie et la borne haute
alimentent la plage et la base du récap, plus bas. Le Hub stocke les nombres de traces, les comptes
par service ainsi que le seuil et la fenêtre N+1, et lit un compte au regard de ces valeurs :
les tendances du récap et la confirmation des actions terminées divisent les détections par ce
trafic et écartent une comparaison dont le seuil a bougé (voir
[Ce qu'affirme une tendance](#ce-quaffirme-une-tendance)).

Un poll atteint un pod par requête, donc plusieurs pods derrière un Service ne peuvent
pas tous être lus. Deux registres d'une source lus par poll et vivants en même temps
se lisent `multi_instance`, et cette source n'est jamais complète. Donnez à chaque pod
sa propre source, ou laissez chaque pod pousser : les registres poussés
s'additionnent sans cette raison. Le chevauchement compare le `started_ms` du daemon à
l'heure de lecture du Hub, donc une horloge de daemon en retard sur celle du Hub peut
faire lire un redémarrage comme `multi_instance`.

La fenêtre compte des jours UTC entiers sur l'horloge du Hub, du jour de `from`, jamais
avant le jour que garde la rétention, au jour de `to`, jamais après le jour du Hub. Les
jours antérieurs à la mise à jour n'ont pas de ligne et se lisent inconnus. Avec des
motifs d'accès, une source qui a compté un finding sans en tenir de copie n'est listée
qu'à un appelant qui lit cette source entière, et une lecture restreinte n'atteint que
les findings qui ont au moins une copie dans sa portée. Une source retirée de
`Hub:Sources` sort du compte, puisque le Hub n'a aucun nom à servir pour elle.

## Ce qu'affirme un récap

Le volume évitable du récap est compté dans les traces, pas modélisé : il additionne les E/S
en trop que les registres ont comptées pour chaque finding classé. C'est une borne basse
quand des traces sont échantillonnées, délestées ou perdues en route, comme ci-dessus. C'est
aussi une somme sur des findings qui peuvent se recouper, puisqu'un même appel peut compter
dans un finding N+1 et dans un finding redondant. Les `extra_io_ops` des findings ne sont pas
dédupliquées comme le sont les `avoidable_io_ops` d'une fenêtre : le volume peut dépasser ce
que les fenêtres ont compté.

Le chiffre de carbone du récap est un ordre de grandeur, jamais une mesure. Il valorise ces
E/S en trop au nombre de grammes par E/S évitable propre à chaque jour, et ce coefficient
vient du palier opérationnel du modèle carbone du daemon. Le coefficient du jour valorise
aussi les E/S des lots dont le daemon n'a pas pu résoudre la région. Le chiffre est arrondi
à un chiffre significatif pour cette raison, et une source qui n'envoie aucun coefficient le
laisse en minimum partiel, jamais extrapolé. Comme les chiffres évitables du moteur, c'est une part du
carbone opérationnel attribuée aux opérations évitables au prorata de leur nombre, pas une prévision de ce
qu'une correction économise (voir la [méthodologie du moteur](https://github.com/Institut-du-Numerique-Responsable/perf-sentinel/blob/main/docs/FR/METHODOLOGY-FR.md#lénergie-évitable-est-une-part-attributionnelle)).

Depuis perf-sentinel 0.51.0, le daemon envoie aussi, pour chaque jour, un coefficient bas et
un coefficient haut en grammes par E/S évitable, que son modèle d'incertitude dérive terme à
terme : `ghg_lognormal_bounds_v1` jusqu'à perf-sentinel 0.54.0, `ghg_lognormal_bounds_v2` à partir
de 0.55.0, dont la borne haute sur une lecture RAPL couvre aussi l'énergie à la prise que les
compteurs ne voient pas, et `ghg_lognormal_bounds_v3` à partir de 0.58.0, qui laisse ces deux
chiffres inchangés (voir la [méthodologie du moteur](https://github.com/Institut-du-Numerique-Responsable/perf-sentinel/blob/main/docs/FR/METHODOLOGY-FR.md#bornes-de-carbone), et son [registre des sources](https://github.com/Institut-du-Numerique-Responsable/perf-sentinel/blob/main/docs/FR/SOURCES-FR.md) pour ce
sur quoi reposent les facteurs). Le récap valorise les mêmes E/S en trop à ces deux
coefficients, les additionne sur les jours et arrondit chaque borne à un chiffre
significatif : c'est la plage de la borne basse à la borne haute. Une borne sous le gramme
se lit `< 1 g`, et une plage dont les deux bornes s'affichent à l'identique se lit comme un seul
chiffre approché, `~X`. La plage est entière ou absente : quand un seul jour valorisé n'a
pas de borne, un jour d'un moteur antérieur à 0.51.0 par exemple, toute la période s'affiche
sans plage. Les jours sans coefficient sortent de la plage comme du chiffre, donc la plage
d'une période partielle ne couvre que ses jours valorisés. Le récap écrit alors "au moins"
devant elle, ou "estimation partielle" quand le chiffre commence par `< 1 g`, où "au moins"
le contredirait. Le Hub n'ajoute aucune incertitude aux bornes et ne calcule aucun
intervalle de confiance.

La base ne s'affiche qu'à côté d'une plage. Elle se lit "calculée au proxy d'E/S, incertitude
×/÷10" quand tous les jours valorisés l'ont été par un proxy d'E/S non calibré (`io_proxy_*`
sans `+cal`), quelle que soit sa version, et "énergie de sources mélangées" quand, hors de
ce cas, ces jours nomment ensemble deux modèles d'énergie ou plus. Un seul modèle mesuré ou
calibré n'affiche aucune base, pas plus qu'une période dont un jour ne nomme aucun modèle.
Ce sont les mots de la vue `tech`, que la vue `pilotage` dit en termes simples.
Le ×/÷10 désigne le facteur d'énergie du proxy. La plage le porte déjà, combiné aux autres
facteurs du modèle du daemon. La tuile CO2 ne se lit en hausse ou en baisse que quand la
plage des jours clos passe tout entière au-dessus ou au-dessous de celle de la période
précédente, et stable tant que les deux se recouvrent ; le pourcentage affiché à côté est
l'écart des chiffres centraux non arrondis. Elle ne compare que deux totaux complets qui portent
chacun une plage : quand l'une des deux périodes a un jour sans coefficient ou sans bornes, le
chiffre précédent s'affiche sans tendance.
Avec `co2_basis: proxy`, chaque plage couvre au moins le ×/÷10 du proxy autour de son chiffre :
deux plages ne se séparent qu'au-delà d'un écart d'environ cent fois, et la tuile se lit presque
toujours stable. La tuile est un total absolu, alors que la tendance d'un finding est un taux par
trace : davantage de trafic peut faire lire le CO2 en hausse pendant que chaque finding se lit
stable.

`gone` est une présomption, comme `likely_resolved` : un finding que la période ne porte plus
peut avoir été corrigé, ou le trafic qui l'a produit peut s'être arrêté.
`gone_with_confirmed_action` compte ceux qu'appuie une action terminée que le Hub a confirmée
à partir des jours scellés du registre qu'envoie le moteur (voir [API-FR.md](API-FR.md#recap),
Actions et confirmation), seule preuve que le récap détienne.

Une période se lit incomplète, et sa comparaison n'est pas exacte, pour quatre raisons :
`uncovered_days` (jours que les ledgers ne couvrent pas), `open_day` (un jour passé non scellé),
`restart` (un redémarrage du daemon a interrompu ses comptes, comme ci-dessus) et `overflow`.
Quatre notes laissent la comparaison tenir : `sampling` et `shed` (le compte est ce que le
daemon a analysé), `ingest_rejected` (le daemon a refusé une partie de l'ingestion) et
`multi_instance` (deux ledgers interrogés d'une même source vivants en même temps). Voir
[API-FR.md](API-FR.md#recap). Une tendance compare des taux, pas
des volumes : les détections d'un finding rapportées aux traces où apparaît son service, sinon à
toutes les traces analysées, sinon aux sources couvertes chaque jour clos, si bien qu'un mois
de 31 jours et un mois de 28 se comparent sur ce que chacun a vu. La tuile CO2, elle, compare
ses totaux tels quels, 31 jours contre 28 : sa tendance mensuelle est un rapport de totaux, pas
de débits quotidiens. Avec du trafic, une période en
cours compte le jour en cours face à autant de premiers jours de la période précédente. Sans
trafic, elle compare ses jours clos au même nombre de premiers jours de la période précédente,
et le jour en cours ne compte que dans les tuiles et le classement. Le premier jour d'une
période, rien n'est comparé, ce que le récap dit au lieu de lire que rien n'a bougé.

Plusieurs règles du récap sont des choix de produit. Un finding que la période précédente ne
porte pas se lit nouveau. Celui qui n'a de détection d'aucun côté, ou sans exposition que les
données puissent donner, reçoit la tendance `unknown` et n'en affiche aucune, jamais en hausse,
et celui qui part de zéro n'affiche aucun pourcentage, puisque son rapport n'a pas de valeur.
Les priorités classent d'abord les findings qui ont des E/S évitables, par ce
volume, puis les autres par sévérité, puis par détections, et le carbone n'entre jamais dans
le classement. "Rien n'a bougé" ne regarde que les dix premières priorités, avec les findings
apparus, disparus, revenus ou détectés après que leur action a été terminée.

### Ce qu'affirme une tendance

Une tendance est un test sur deux taux (voir [API-FR.md](API-FR.md#recap), Tendances), et ce
test repose sur des hypothèses que les registres ne vérifient pas. Il traite chaque détection
comme indépendante des autres, un compte de Poisson, alors que les détections viennent par
rafales : un déploiement, une nuit lente, un client qui réessaie. La dispersion `φ` élargit
l'intervalle pour absorber ces rafales, mais elle est estimée sur les jours d'au plus deux
périodes, sept pour une semaine, donc elle est elle-même bruitée : une période précédente calme
peut la sous-estimer et laisser une seule rafale se lire comme un mouvement.

La surdispersion est modélisée comme un facteur sur la variance, à la manière quasi-Poisson.
Un modèle additif, ici un effet aléatoire entre les jours, semble avoir un fondement conceptuel plus
solide (Spiegelhalter 2005), mais il demande plus de jours qu'un récap n'en contient. Le test
conditionnel exact tient ses 5 % et il est conservateur, davantage sur de petits comptes : il
reste `flat` ou `not_enough_data` plus longtemps qu'un test approché, si bien qu'un vrai
mouvement demande plus de détections pour apparaître (Gu et al. 2008). `p_value` est celle du
test exact et ignore `φ`, alors que l'intervalle est élargi de `√φ` : un finding peut afficher
une p-value sous 0,05 et se lire `flat` quand la dispersion absorbe l'écart. La tendance suit
l'intervalle.

Le niveau de 95 % s'applique à chaque finding. Un récap teste chaque finding qu'il peut
comparer, sans correction pour le grand nombre de tests simultanés : environ 5 findings sur 100 sans changement réel se
lisent donc quand même `up` ou `down`, moins quand le test est conservateur, plus quand une
rafale que la dispersion n'a pas vue se lit comme un mouvement.

L'échantillonnage laisse le taux tel quel, puisque le daemon compte les détections et les
traces après lui. L'exposition `days` (`normalized: false`) est un taux par source et par jour
couvert : elle suppose que chaque jour couvert a porté le même trafic, ce qu'un week-end, un
jour férié ou une mise en production démentent. Un jour où un registre a dépassé son plafond de
signatures peut cacher des détections d'un finding : une signature vue pour la première fois
après que la table s'est remplie tombe tout entière dans le débordement, pas sous son propre
nom, et rien ne dit laquelle c'était. La tendance laisse ce jour de côté pour tous les findings,
ses comptes comme son exposition : elle compare moins de jours et ne lit jamais un mouvement
dans ce trou. La période se lit toujours incomplète avec `overflow`.

Une tendance et la confirmation d'une action terminée peuvent se contredire sur une même ligne :
une tendance compare deux périodes entières, la confirmation les 7 jours qui précèdent le jour où
l'action a été terminée aux jours qui le suivent. Un finding peut se lire `flat` à côté d'une
action confirmée, ou `down` à côté d'une action encore `awaiting`.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="https://raw.githubusercontent.com/Institut-du-Numerique-Responsable/PerfSentinelHub/main/docs/diagrams/svg/action-confirmation_fr_dark.svg">
  <img alt="Quand une correction terminée se lit confirmée, toujours détectée, revenue ou en attente, avec et sans ticket Jira" src="https://raw.githubusercontent.com/Institut-du-Numerique-Responsable/PerfSentinelHub/main/docs/diagrams/svg/action-confirmation_fr.svg">
</picture>

Une action est globale à la signature, comme un acquittement, quelle que soit la source qui
porte le finding. Sa confirmation est jugée dans les filtres de la requête : une même action
peut donc se lire différemment dans un récap filtré et dans un récap non filtré. Elle est
confirmée quand les jours scellés après le jour où elle a été terminée (plus les `GraceDays`
quand un ticket Jira suit l'action) ne portent aucune détection et que la baisse par rapport
aux 7 jours qui précèdent ce jour est nette : la limite haute de l'intervalle à 95 % du
rapport de taux est inférieure à 1. Un finding détecté trois fois par jour demande deux jours
scellés propres. Un finding vu une ou deux fois dans la semaine d'avant peut demander des
semaines ou des mois de jours scellés propres avant d'être confirmé, et se lit `awaiting`
jusque-là : c'est voulu. Le taux est
pris sur les traces où le service du finding est apparu, sinon sur toutes les traces analysées,
sinon sur les sources scellées, l'ordre que suit une tendance : le trafic du service est inconnu
un jour où il n'a pas de compte à lui à côté d'un compartiment `_other`, puisqu'il peut s'y
trouver, et tous les jours une fois que le Hub ne garde plus le finding, et le total est inconnu un jour sans nombre de traces. Un service qui n'a
eu aucun trafic après la correction reste aussi `awaiting`, un service retiré compris, même si
sa source reste chargée, mais seulement quand le trafic propre du service est connu chaque jour
comparé. La comparaison retombe sur le trafic total un jour où le service est replié dans `_other`
(tous les jours sur une flotte de plus de 256 services), pour un finding purgé par la rétention et
quand les signatures nomment plus d'un service, et un service retiré sur une source chargée peut
alors être confirmé. Une action dont le seuil du finding diffère entre la
semaine d'avant et les jours d'après reste aussi `awaiting`, puisqu'un seuil relevé fait taire les détections aussi
sûrement qu'une correction. Le récap, les cartes à partager et le commentaire Jira appliquent cette même
règle. Toute détection après ce jour la contredit (elle se lit `came_back` si un jour scellé
sans détection l'a précédée), une trace retardataire ou un déploiement lent compris :
marquez-la de nouveau terminée une fois le correctif réellement livré. Les actions et leurs
événements ne sont jamais purgés, ni avec leur finding ni par la rétention, donc les tables ne
font que grossir. Les libellés sont aussi communs à tout le Hub et jamais purgés : le nom d'un
endpoint comme celui d'un service survit aux findings qu'il nommait.

Le récap en direct, les cartes à partager et la synchronisation Jira jugent de nouveau chaque
action terminée avec cette règle : une action qui se lisait confirmée après un jour scellé
propre peut maintenant se lire `awaiting`, par exemple quand le finding est rare, quand un ou
deux jours propres seulement suivent l'action, ou quand la semaine qui la précède manque (une
source ou un registre ajouté cette semaine-là, ou des jours déjà passés sous la purge de
rétention). Un rapport figé avant cette règle garde le libellé que sa confirmation avait alors,
et la ligne des actions de son glossaire. Un rapport figé avant le test de taux des tendances, sans
`trend_rule`, garde aussi les lignes de la période et des priorités de son glossaire et son
indication sur les jours clos ; ses autres lignes se lisent comme aujourd'hui.

Un jour où un registre a dépassé son plafond de signatures compte dans la confirmation, alors
que les tendances l'écartent. Une détection cachée dans ce dépassement après une correction
n'est pas vue, et peut donc laisser la correction se confirmer. Un changement de seuil, lui,
garde l'action `awaiting` : quand la semaine qui précède le jour où elle a été terminée et les
jours qui suivent portent deux réglages du détecteur du finding, la confirmation ne les compare
pas, comme une tendance se lit `not_comparable`. Un jour qui n'a pas envoyé son seuil ne change
rien.

Un récap lit les findings en quatre lectures au plus : la période avec ses findings acquittés,
la période sans eux, les jours clos d'une période en cours, et la fenêtre précédente. Les priorités
et chaque liste de mouvements gardent leurs 5 000 premiers dans l'ordre du classement, et disent
combien elles en ont laissé ; les tuiles comptent tous les findings lus. Chaque lecture s'arrête à 50 000 findings et garde les 50 000 premiers ; toute lecture qui déborde pose
`truncated`, et les chiffres bâtis sur elle ne couvrent que ceux-là. Restreignez la requête avec
un filtre.

Un rapport est figé à sa génération et ne suit jamais les données ultérieures : un finding détecté
ou acquitté après coup, une action marquée terminée ou un libellé renommé change l'écran et laisse
le rapport tel qu'il était. Un rapport généré passé `Hub:Recaps:MaxDelay` dit quels jours étaient
encore ouverts, et ces jours y restent ouverts. Les périodes manquées pendant que le Hub était
arrêté ne sont pas générées après coup, sauf la dernière période close. Un rapport à la demande
reflète le périmètre de son créateur au moment où il a été fait, et hors des détenteurs de
`recaps.read` seul son créateur le lit, jusqu'à ce que `Hub:Recaps:OnDemandRetention` (30 jours par
défaut) le purge.

Le HTML utilise les polices du système : il s'ouvre hors ligne et diffère un peu d'une machine à
l'autre. Un rapport figé ne porte aucun lien d'acquittement : il survit aux routes qu'il
appellerait, et les acquittements se prennent sur l'écran du Hub. Le courrier passe par un relais
qui offre STARTTLS et, quand des identifiants sont posés, `AUTH LOGIN`. Le Hub ne parle pas le TLS
implicite et ne fait pas d'OAuth : un compte restreint à OAuth demande le relais de l'organisation
devant lui.

## Ce qu'affirme la précision des détecteurs

La précision observée des détecteurs, servie par `GET /api/detectors/precision` (voir
[API-FR.md](API-FR.md#précision-des-détecteurs)) et affichée dans le panneau « Précision observée
des détecteurs », est un compte de ce que les développeurs ont dit des findings qu'ils ont
acquittés. Ce n'est pas un taux d'erreur mesuré des détecteurs.

Elle couvre, par type de finding, les findings observés dans la fenêtre aux daemons dont la dernière
lecture des acquittements a donné `ok`. Un daemon dont les acquittements n'ont pas été lus en entier
est écarté avec ses findings, puisque sa copie ne peut pas dire lesquels sont acquittés. La fenêtre
est celle des jours observés, sans les comptes de détection, à la différence de `/api/findings`, qui
liste aussi un finding seulement compté dans la fenêtre.

Les acquittements comptés sont ceux de la copie telle qu'elle est maintenant, pas ceux tenus pendant
la période. Un acquittement révoqué ou expiré depuis sort du compte, même pour une fenêtre passée,
et un acquittement pris après la fenêtre compte pour elle.

Un acquittement sans type compte dans `acked` et `untyped`, et reste hors des parts. Un acquittement
pris par un daemon antérieur à perf-sentinel 0.52.0 n'a pas de type, pas plus que celui dont ce Hub
ne connaît pas le type.

Un finding acquitté sur plusieurs sources avec des types différents se range sous un seul, dans cet
ordre : `false_positive`, puis `intentional`, puis `other`. Un finding qu'une équipe marque
`intentional` et une autre `false_positive` se lit comme un faux positif.

`fp_rate` et `effective_rate` sont des parts parmi les acquittements typés, chacune avec un
intervalle de score de Wilson à 95 %. L'intervalle suit
[Wilson 1927](https://github.com/Institut-du-Numerique-Responsable/perf-sentinel/blob/main/docs/FR/SOURCES-FR.md#wilson-1927)
(p. 209-210), et
[Brown, Cai et DasGupta 2001](https://github.com/Institut-du-Numerique-Responsable/perf-sentinel/blob/main/docs/FR/SOURCES-FR.md#brown-cai-dasgupta-2001)
(section 5, p. 115) recommandent l'intervalle de Wilson ou l'intervalle de Jeffreys à queues égales
pour n ≤ 40. Le panneau masque les parts sous 5 acquittements typés, et l'intervalle reste large
sur peu d'acquittements : avec 6 faux positifs parmi 10 acquittements typés, il va de 31 % à 83 %. Il
traite les acquittements comptés comme des épreuves binomiales, ce que n'est pas un ensemble
d'acquittements volontaires et autosélectionnés.

`effective_rate` suit le faux positif effectif de Tricorder
([Sadowski et al. 2015](https://github.com/Institut-du-Numerique-Responsable/perf-sentinel/blob/main/docs/FR/SOURCES-FR.md#sadowski-et-al-2015),
section III.A) : un rapport sur lequel le développeur choisit de ne pas agir, quelle que soit sa
justesse technique. `effective_rate` laisse `other` hors de son compte : reporté, doublon ou hors
périmètre ne dit rien du finding. Ce choix est celui de Perf Sentinel, pas la définition de Tricorder.
La séparation entre `false_positive` et `intentional` suit les étiquettes de tri de Coverity telles que
les rapportent
[Imtiaz et al. 2019](https://github.com/Institut-du-Numerique-Responsable/perf-sentinel/blob/main/docs/FR/SOURCES-FR.md#imtiaz-et-al-2019)
(section III.A) : « False Positive », une alerte fausse par une limite de l'outil, et
« Intentional », une alerte juste sur du code écrit ainsi exprès.

Les parts portent quatre biais.

- La non-réponse : la plupart des findings ne sont jamais acquittés. Sur cinq projets open source,
  Imtiaz et al. ont trouvé 15,2 % à 56,5 % des alertes de Coverity triées (section III.C). Les parts
  ne disent rien des findings que personne n'a acquittés.
- La sélection : ce qu'on acquitte n'est pas tiré au hasard. Un développeur acquitte les findings
  qu'il a regardés et sur lesquels il a un avis, donc les acquittements typés ne sont pas un
  échantillon des findings.
- Le libellé : selon
  [Bessey et al. 2010](https://github.com/Institut-du-Numerique-Responsable/perf-sentinel/blob/main/docs/FR/SOURCES-FR.md#bessey-et-al-2010)
  (section « False Positives »), un utilisateur étiquette fausse une erreur qu'il ne comprend pas,
  si bien qu'un `false_positive` peut cacher un vrai problème.
- `intentional` n'est pas une erreur du détecteur : le finding est juste et le code reste tel quel
  exprès. `effective_rate` le compte, parce que le finding n'a amené aucun changement, et `fp_rate`
  le laisse de côté.

Ce n'est pas un rappel : ce que les détecteurs ont manqué ne laisse ni finding ni acquittement, donc
ces comptes ne peuvent pas montrer les faux négatifs.

Le
[registre des sources](https://github.com/Institut-du-Numerique-Responsable/perf-sentinel/blob/main/docs/FR/SOURCES-FR.md)
du moteur dit pour quoi chacun de ces travaux a été lu et ce qu'il ne soutient pas.

## Ce qu'affirme le lien Jira

Avec `Hub:Jira` posé, Jira porte le statut d'une action et le Hub porte ce que Jira ne sait pas
dire, à savoir si le moteur confirme la correction. Il en affirme moins que cette phrase ne le
laisse penser. Data Center avant 8.14 n'a pas de jeton d'accès personnel, et n'est pas pris en
charge. Atlassian met fin à Data Center le 28 mars 2029, et sa prise en charge par le Hub s'arrête
à la même date.

**Jira est lu, pas entendu.** Le Hub ne prend aucun webhook. Il lit les tickets toutes les
`Hub:Jira:PollInterval`, cinq minutes par défaut : un statut changé dans Jira atteint donc le récap
avec jusqu'à un intervalle de retard. Tant que Jira ou le jeton est en échec, les actions gardent le
dernier statut lu, et `/api/status` dit pourquoi, voir [OPERATIONS-FR.md](OPERATIONS-FR.md#lien-jira).

**Le Hub ne déplace jamais un ticket.** Il en crée un quand quelqu'un clique, le commente, et relie
un nouveau ticket à un ancien. Il ne déplace, ne ferme, ne rouvre, ne modifie ni ne supprime un
ticket, et ne réécrit jamais le texte d'un ticket après l'avoir créé : le ticket dit ce qu'était le
finding quand il a été ouvert. Savoir si un ticket est terminé est la parole de Jira, et le verdict
du moteur est un commentaire à côté, pas un statut. Le Hub ne crée aucun ticket sans le clic d'une
personne : un finding que personne ne prend n'en a pas.

**Un ticket terminé depuis plus de 30 jours n'est plus lu.** Le Hub lit un ticket jusqu'à ce qu'il
soit terminé depuis 30 jours, pour qu'un ticket rouvert dans Jira rouvre son action. Au-delà, il
s'arrête : une réouverture n'est plus vue, et plus aucun commentaire n'est posté sur le ticket. Un
défaut qui revient après cela se traite avec "Reprendre", qui ne demande que le verdict du moteur,
contredit ou revenu, et ouvre un nouveau ticket relié à l'ancien. Le Hub ne le fait jamais de
lui-même.

**La date à laquelle un ticket est passé à terminé.** Le Hub demande `statuscategorychangedate` à
Jira et l'utilise quand Jira le renvoie. La référence REST d'Atlassian pour Data Center, 9.12, ne
documente pas ce champ : sans lui, le Hub se rabat sur le `resolutiondate` du ticket, puis sur
l'heure de la première lecture qui l'a vu terminé, qui peut avoir un `PollInterval` de retard, ou
plus tant que le Hub était arrêté. Un verdict compte en jours, donc une erreur de quelques minutes le
déplace rarement, mais une erreur de part et d'autre de minuit UTC le déplace.

**Le verdict et sa grâce.** Une correction est souvent terminée dans Jira avant d'atteindre la
production : le jour du passage à terminé et les `GraceDays` qui suivent, deux par défaut, ne
comptent donc pas, et une détection pendant ces jours ne contredit pas. Une correction qui met plus
longtemps à être déployée que la grâce se lit tout de même contredite, et le commentaire le dit. Le
verdict que reçoit le ticket d'une action est jugé sur chaque source où ses findings ont été vus et
sur aucun filtre d'un récap, puisque l'action et son ticket sont globaux : le récap d'une vue
filtrée peut donc se lire autrement.

**Un commentaire arrive au moins une fois.** Le Hub poste un verdict une fois par changement, et s'en
souvient. Un commentaire auquel Jira n'a pas répondu est reposté au passage suivant, et quand le
délai est tombé après que Jira l'avait pris, le ticket porte deux fois le même commentaire.

**Un champ personnalisé obligatoire arrête un ticket.** Un projet qui exige ses propres champs refuse
un ticket créé sans eux, avec un `422` et l'explication de Jira. Donnez-les dans `ExtraFields`, dans
`Projects` quand ils diffèrent d'un projet à l'autre, ou ouvrez le ticket à la main et rattachez-le
avec "Lier à Jira". Le Hub ne connaît pas le type d'un champ et envoie la valeur telle qu'écrite.

**Un délai dépassé peut cacher un ticket.** Quand Jira ne répond pas à temps à un "Prendre" ou à un
"Affecter", le ticket peut exister. L'action reste réservée au moins 10 minutes, puis redevient
manuelle, et "Lier à Jira" rattache le ticket si Jira l'a créé. Un "Reprendre" qui dépasse le délai ne
réserve rien : regardez dans Jira avant de réessayer, sinon un second ticket s'ouvre, et rattachez un
ticket qu'il a créé avec "Lier à Jira", que propose la ligne d'une correction contredite. Tant que la
synchronisation n'a pas lu le nouveau ticket d'une action reprise, "Reprendre" est refusé, pour qu'une
reprise dont le retour à faire a tardé n'en ouvre pas un troisième.

**Aucune correspondance de personnes.** Le Hub ne tient aucune correspondance entre ses identités et
les comptes de Jira. "Prendre" ne présélectionne l'appelant que quand une recherche dans Jira par
l'e-mail de la session, ou par le nom de l'identité à défaut, trouve exactement une personne
affectable, puisque Cloud masque souvent les e-mails. Sinon la personne choisit, et le Hub n'affecte
personne sur une correspondance ambiguë. Le responsable qu'affiche une action liée est le nom
d'affichage que Jira a donné à la dernière lecture, pas une identité du Hub.

**Jumeaux et successeurs.** Deux findings du même service, du même endpoint et du même gabarit qui ne
diffèrent que par leur type sont jumeaux, et celui dont le diagnostic a basculé garde son ticket au
lieu d'en ouvrir un second. Un jumeau ou un successeur de filiation que le Hub voit pour la première
fois après le lien rejoint l'action au passage suivant, et le verdict les couvre tous. Celui qui était
déjà là quand le ticket a été lié ne la rejoint pas de lui-même : la personne qui le prend se voit
d'abord proposer ce ticket, et peut tout de même en ouvrir un à elle. Le Hub date un finding par la
première détection que ses daemons ont signalée, donc un jumeau détecté juste avant le lien mais
enregistré juste après compte comme déjà là.

**Le texte d'un ticket sur Data Center.** Ce que disent le moteur et les libellés entre dans un
ticket échappé, pour qu'un endpoint ou un gabarit ne puisse pas lancer une macro, un lien ou une
mention. Sur Data Center, où le texte est du wiki markup de Jira, cet échappement n'a pas encore été
vérifié sur une instance réelle, et une barre oblique inverse perdue peut apparaître dans un ticket.
Sur Cloud, le texte voyage comme un document structuré, sans balisage à échapper.

**La ligne carbone est celle du récap.** Un ticket valorise les E/S en trop du finding sur les
sept jours UTC qui se terminent le jour de sa création, ce jour encore ouvert, avec les règles et
les mots du récap : la plage et sa base quand ces jours en ont, "au moins" et les sources sans
coefficient quand certaines en manquent, "estimation partielle" sous le gramme. La ligne disparaît
quand l'estimation est nulle ou inconnue. Elle est figée à la création avec le reste du ticket :
elle ne suit ni les jours suivants ni une plage que des données ultérieures donneraient.

## Ce qu'affirment les bornes de carbone d'une divulgation

Une divulgation affiche les bornes de carbone que publie son rapport et n'en trace aucune de son
cru. Un rapport au schéma v1.9 ou ultérieur peut porter une borne basse et une borne haute, que
dérive le modèle d'incertitude du moteur, avec sa table de facteurs. Le rapport nomme ce modèle
(`ghg_lognormal_bounds_v1` jusqu'à perf-sentinel 0.54.0, `ghg_lognormal_bounds_v2` à partir de 0.55.0,
`ghg_lognormal_bounds_v3` à partir de 0.58.0). Sous v3, le total d'un exploitant qui garde la valeur
par défaut du carbone embarqué a des bornes bien plus larges, car cette valeur suppose un débit de
requêtes. Le Hub les affiche quand ce sont deux nombres qui encadrent le chiffre, en arrondissant la borne basse vers
le bas et la borne haute vers le haut, et liste le modèle et ses facteurs sous méthode et limites.
Un rapport sans bornes n'en affiche aucune et dit pourquoi : il est antérieur au schéma v1.9, ou le
moteur les a omises parce que certaines de ses fenêtres n'ont pas pu être additionnées, ce que dit
l'avertissement du rapport. Un rapport v1.9 qu'un Hub a classé avant de lire les bornes les reçoit
au démarrage suivant, depuis le rapport que le Hub conserve. Les bornes encadrent les coefficients
du modèle du moteur, voir la
[méthodologie du moteur](https://github.com/Institut-du-Numerique-Responsable/perf-sentinel/blob/main/docs/FR/METHODOLOGY-FR.md#bornes-de-carbone) : ce n'est pas un intervalle de confiance, et le Hub ne
les resserre ni ne les élargit.

## Ce qu'affirme une carte à partager

Une carte prouve ses chiffres, pas qui les a produits. Au niveau 1, la page de vérification dit
que les chiffres sont intacts depuis leur signature, par une clé dont personne n'a vérifié le
détenteur. Seul le niveau 2, une clé que le domaine de l'organisation publie dans son
enregistrement DNS TXT et son fichier `/.well-known`, nomme un domaine, et encore nomme-t-il le
domaine qui a publié la clé, pas les personnes qui s'en sont servies.

La date de signature d'une carte est écrite par qui détient la clé, et aucun horodatage tiers ne
l'appuie. Révoquer une clé fait donc lire révoquée chaque carte qu'elle a signée, honnêtes
comprises, puisque rien ne distingue une carte signée avant la fuite d'une carte antidatée après.
Une clé seulement remplacée continue de garantir les cartes datées dans sa fenêtre, une fenêtre
dans laquelle une clé volée pourrait aussi dater une carte.

Un fichier original téléchargé depuis le Hub est vérifié octet par octet : toute retouche se lit
modifiée. Les réseaux sociaux retirent les métadonnées d'un fichier publié, un éditeur qui réenregistre un SVG en
perd en général le `<metadata>`, et un convertisseur qui réenregistre un JPEG XL en perd en
général la boîte `pscd` : une image republiée ou retouchée ne garde que son QR code. Le QR code
prouve les chiffres, pas les pixels autour : la page de vérification affiche ces chiffres, à
comparer avec l'image. Les réseaux sociaux n'acceptent pas le JPEG XL, c'est donc le PNG qu'il
faut publier.

Les chiffres sont ceux que le Hub détenait. Une histoire cite le dernier échantillon que le Hub
détenait avant que l'action soit marquée terminée, la copie la plus récente l'emportant. Son
fanout compte des appels, pas des systèmes, son chiffre de lenteur est le p99 des appels au-dessus
du seuil, et son chiffre de pool est un pic d'appels simultanés. La période avant correction
qu'imprime une carte est celle sur laquelle son volume a été sommé, ou, pour une histoire de
seuil, celle de la trace qu'elle cite. Le volume d'avant ne couvre que les findings N+1 et
redondants. Une carte imprime son CO2 sous la forme d'une plage, de la borne basse à la borne haute
de l'estimation, et seulement quand chaque jour de ce volume porte les deux bornes : si une borne
manque un jour, la carte n'imprime aucun CO2, car un minimum partiel à côté d'une borne haute se
lirait comme une plage. La courbe et la carte collective suivent la même règle. Un moteur antérieur
à 0.51.0 ne connaît pas la borne haute : le Hub ne lui envoie aucune des deux bornes, et sa carte
n'imprime aucun CO2, puisqu'un minimum seul n'est pas une plage.

« Ne déclenche plus l'alerte, réglée à X » demande un daemon qui pousse et une date de trace
lisible. Le daemon apprend quelles signatures surveiller dans la réponse à sa poussée : il perd
cette liste à un redémarrage jusqu'à sa poussée suivante, un daemon seulement interrogé ne la
reçoit jamais, et une signature de fanout ne correspond qu'à une partie de ses parents. Une
correction est confirmée à la date de génération de la carte, et une détection ultérieure ne
change pas une carte déjà faite. Comme dans le récap, seule une source que le Hub joint par
interrogation confirme une correction : un daemon qui ne fait que pousser, derrière une adresse
que le Hub ne joint pas, laisse la liste des corrections vide et une carte histoire refusée avec
`no_confirmed_fix`. Les actions marquées terminées avant cette version n'ont pas de
finding figé : aucune carte ne les raconte, et une carte collective d'une période qui en compte une
est refusée (`unkept_fixes`) plutôt que de signer un total trop court.

La courbe vaut pour tout le daemon : seuls l'environnement et la source la restreignent, et les
findings acquittés y comptent. Un redémarrage du daemon dans la période est toléré et imprimé sur
la carte. Le périmètre signé ne liste que les sources qui ont tenu un registre dans la période : un
daemon ajouté après elle en est exclu. Une carte collective n'imprime aucune comparaison avec une
période qui compte une correction marquée terminée avant cette version, puisque ses corrections ne
pouvaient pas toutes être comptées, ni
avec une période incomplète, ce qui retire aussi son volume d'avant les corrections. Les jours de
détection sont gardés 1 100 jours par défaut (`Hub:DetectionRetention`), si bien qu'une carte
annuelle peut se comparer à toute l'année précédente. Un réglage plus bas refuse les cartes
annuelles avec `previous_uncovered_days` la plus grande partie de l'année, et un réglage plus court
que `Hub:Retention` vaut `Hub:Retention`.

## À quoi un finding est attribué

Le moteur range un groupe N+1 ou d'appels redondants qui traverse plusieurs
services sous le service et le regroupement de son premier span. Un second
service appelant n'apparaît que dans `pattern.occurrences_by_service`. Le Hub
garde cette attribution : `/api/findings?service=` ne trouve que le premier
service, et les attributs de regroupement qu'il enregistre pour le finding sont
ceux du premier span. Les appels en éventail et sérialisés sont attribués au
span parent.

Le Hub enregistre, par source, chaque attribut de regroupement qu'une source a
capté sur un finding, et le service que cette source a remonté. La copie d'une
source écrite par une version antérieure sans enveloppe propre n'a ni l'un ni
l'autre tant que cette source ne remonte pas de nouveau le finding.

Ajouter un attribut au `[detection] grouping_attributes` d'un daemon change plus
que ce que le Hub enregistre. Sur les spans qui ne portent aucun des attributs
précédents, le nouveau devient l'identité de regroupement : un groupe de
détection se scinde en un par valeur, et chacun peut passer sous son seuil. Voir
[DEPLOYMENT-FR.md](DEPLOYMENT-FR.md).

## Ce qu'un run ne promet pas

Les rapports sont supprimés après `Hub:Analysis:ReportRetention`, 24 heures par
défaut. Ce n'est pas une piste d'audit, et un lien partagé hier est déjà mort.
Le run garde ses paramètres, donc il peut être relancé tel quel.

Un run encore en cours à l'arrêt du service revient en `interrupted` et n'est
jamais rejoué de lui-même. Une reprise silencieuse lancerait une seconde requête
lourde vers un backend que personne n'a demandé d'interroger deux fois.

La taille d'un rapport n'est pas un réglage. La cible de 5 Mio du sink est une
constante privée, sans option, sans variable d'environnement et sans clé de
configuration. Quand il écarte des findings pour tenir, le run enregistre
combien ont survécu, relu depuis le fichier rendu.

Les onze codes d'échec viennent d'une heuristique sur un jeu borné de marqueurs
dans la sortie d'erreur du moteur, pas d'un contrat. La sortie d'erreur brute n'est
jamais renvoyée, mais les 4096 derniers caractères de celle d'un run en échec vont
dans le journal du Hub.

La somme de mémoire que le Hub vérifie au démarrage est une approximation. Les
cartes à partager et les PDF de divulgation lancent le moteur sous le même plafond,
mais hors des workers d'analyse : ils n'ont pas été mesurés et n'entrent pas dans
la somme. Tous les chiffres de [OPERATIONS-FR.md](OPERATIONS-FR.md#mémoire) ont été
mesurés sur arm64 seulement, et l'issue près d'un plafond change d'un run à
l'autre.

Les comptes de runs aux seuils de détection différents ne sont pas comparables.
Relever un seuil n'allège pas un run, il empêche le détecteur de rapporter les
cas les plus petits.

## Ce que le Hub n'authentifie pas

Cette section décrit le Hub avec `Hub:Auth:Enabled` désactivé, le défaut. Activé,
le Hub connecte lui-même les utilisateurs du navigateur et seules les routes
machines restent ouvertes, voir [AUTHENTICATION-FR.md](AUTHENTICATION-FR.md). Avec
`Hub:Access` activé en plus, ces routes demandent elles aussi un jeton machine et chaque
lecture est réduite aux autorisations de l'appelant, voir
[ACCESS-CONTROL-FR.md](ACCESS-CONTROL-FR.md) et
[Ce que le contrôle d'accès ne couvre pas](#ce-que-le-contrôle-daccès-ne-couvre-pas).

Six endpoints réclament une preuve, `POST /api/import/findings`, `POST /api/import/incidents`,
`POST /api/import/correlations`, `POST /api/import/detections`,
`POST /api/import/detections/by-grouping` et `POST /api/import/disclosures`, dont la
`X-API-Key` est comparée par empreinte, et `/share/` sert les fichiers d'une divulgation à
quiconque détient un jeton valide. Tous les autres ne réclament rien : `/api/status`,
`/api/sources`, `/api/findings`, `/api/correlations`, `/api/analyses` aussi bien pour la liste
que pour la requête qui lance un run, `/reports/`, `/metrics`, et le lanceur lui-même. Qui
joint le port lit tous les findings de tous les tenants, modèles de requêtes SQL et noms
d'endpoints compris.

Le `by` et le `reason` d'un acquittement reflété sont lisibles sur la route de
lecture ouverte, `/api/findings`, qui reste ouverte aux machines quand
`Hub:Auth` est activé, sauf si `Hub:Access` l'est aussi. C'est qui a acquitté un finding et pourquoi, dans les
mots saisis sur le daemon, comme l'était déjà `acknowledged_by`.

L'en-tête d'identité attribue, il n'authentifie pas.
`Hub:Analysis:IdentityHeader` est enregistré sur un run comme une déclaration
faite par un proxy, et le Hub n'en vérifie rien. C'est le bon comportement
derrière un proxy authentifiant, et aucune défense sans lui. Si le réseau n'est
pas la frontière, posez ce proxy devant ou activez `Hub:Auth`. Voir
[DEPLOYMENT-FR.md](DEPLOYMENT-FR.md).

Sauf si `Hub:Access` est activé, le relais d'acquittement sait qui demande et n'a pas de rôles. Tout appelant que
le Hub peut nommer, un utilisateur connecté ou, une fois
`Hub:AckRelay:TrustIdentityHeader` posé, celui que nomme l'en-tête du proxy,
peut acquitter ou révoquer sur toutes les sources qui portent un identifiant
d'acquittement. Le daemon n'a pas non plus de rôle par utilisateur : sa clé
d'acquittement est une seule clé, et le Hub la détient. Restreignez qui se
connecte, côté fournisseur ou avec `Hub:Auth:RequiredGroups`, et ne posez pas
l'identifiant sur une source que personne ne doit acquitter depuis le Hub. Le
nom envoyé alimente la piste d'audit du daemon et n'y autorise rien. Le daemon
en garde 256 octets, donc un nom long qu'il a fallu encoder en pourcent peut
être coupé.

Le relais n'a ni jeton antiforgery ni politique CORS, il lit donc
`Sec-Fetch-Site` et refuse toute valeur autre que `same-origin`, `cross-site`
comme `same-site` comme le `none` que porte une adresse tapée à la main. Un
appelant qui n'envoie pas du tout cet en-tête passe, puisque curl, un job de CI
et un greffon d'IDE ne le posent pas. Ce qui défend ce cas, c'est le type de
contenu seul : le Hub prend un type de contenu JSON et rien d'autre, ce qu'un
formulaire d'une autre origine ne sait pas produire et qu'un fetch d'une autre
origine ne peut pas envoyer sans un preflight auquel le Hub ne répond jamais.
C'est un plancher et non une frontière, et `POST /api/analyses` comme
`POST /api/incidents/refresh` reposent sur le même. Un Hub joignable depuis une session de navigateur a
donc sa place derrière un proxy qui ne relaie pas des origines arbitraires.

## Ce que le contrôle d'accès ne couvre pas

Avec `Hub:Access` activé, un appelant ne lit et n'écrit que ce qu'une autorisation lui donne, voir
[ACCESS-CONTROL-FR.md](ACCESS-CONTROL-FR.md). Voici les limites de ce modèle.

À qui un finding est attribué :

- Un N+1 ou un groupe redondant qui traverse plusieurs services est listé sous le service
  et le regroupement du premier span. Un second service appelant n'apparaît que dans
  `pattern.occurrences_by_service`, donc son projet ne voit pas le finding. Le fan-out et
  les appels sérialisés sont attribués au span parent.
- Une signature replie tous les regroupements. Un projet qui reconnaît un regroupement
  d'une copie lit l'enveloppe la plus récente de cette copie, qui peut décrire un autre
  regroupement du même service et du même endpoint.
- Une copie garde tous les regroupements où elle a été vue, et `grouping` sur `GET /api/findings` et
  `GET /api/recap` demande si une copie y a été vue, pas si le périmètre de l'appelant le couvre. Un
  lecteur limité à `namespace=x` qui passe `grouping=y` récupère une ligne quand une copie qu'il lit a
  aussi été vue sous `y`, ce qui confirme que `y` existe. Le récap accepte jusqu'à 50 valeurs de
  `grouping` par lecture : une lecture teste donc jusqu'à 50 essais là où elle en testait un, et aucun
  nom ne devient apprenable qu'un essai à la fois n'aurait pas révélé. `GET /api/recap/filters`
  n'ajoute aucune divulgation : il ne propose un namespace que si le périmètre le couvre, voir
  [ACCESS-CONTROL-FR.md](ACCESS-CONTROL-FR.md#projets).
- Un attribut ou un nom de service est posé par qui déploie l'application, par quiconque
  peut envoyer de l'OTLP à un daemon, et par qui détient la clé d'import d'une source,
  pour cette source seulement. La comparaison se fait par copie : une valeur plantée
  n'expose que les copies de la source où elle a été plantée. Dans cette source :
  - des spans sous le service et l'endpoint d'une autre équipe avec `team=evil` font lire
    au projet d'evil l'enveloppe la plus récente de cette copie, qui peut être celle de
    l'autre équipe ;
  - les mêmes spans sans attribut de regroupement, ou avec une autre valeur, privent
    l'équipe propriétaire de son autorisation par attribut : `403` sur chaque acquittement et
    chaque révocation de ce finding à cette source, et sur un run de backend de traces de
    ce service, tant que les spans arrivent, plus `Hub:Retention` ;
  - un acquittement porte sur la signature, aveugle au regroupement. Celui qu'écrit une
    autorisation par attribut fait aussi taire les regroupements de cette signature que le Hub
    n'a pas vus sur ce daemon, et ceux qui apparaîtront, donc il peut faire taire le même
    finding pour le déploiement d'une autre équipe sur ce daemon. Le Hub ne lui impose
    aucune expiration.

  Là où plusieurs équipes peuvent émettre le même nom de service, donnez à l'équipe
  propriétaire une autorisation de source ou de service pour `acks.write` et `analyses.run`.
- Lancer un run sur un backend de traces demande que toutes les copies du service dans
  l'environnement du backend s'accordent. Nommez l'environnement d'un backend de traces
  comme les daemons qui remontent ses services. Un motif d'attribut ne couvre un tel run que
  s'il nomme aussi le service : une équipe remonte des copies sous le nom de service qu'elle
  veut, donc des copies seules ne font jamais d'un service celui de l'équipe. Un run de traces
  demande un motif de service ou de source.
- Une copie enregistrée avant la version 9 du schéma ne correspond à aucun motif
  d'attribut ni à aucune partie de service tant que sa source ne la remonte pas à nouveau.
- Ajouter un attribut de regroupement change l'identité des spans qui ne portaient aucun
  des précédents.

Un rapport de backend de traces montre tous les services que ses traces traversent. Un
rapport se lit sur le sujet de son run, `traces.read` sur le service demandé, ou sur le
backend entier pour un trace ID, et le Hub ne filtre pas le HTML écrit par le moteur. Qui
détient `traces.read` sur un service lit, dans ses rapports, les spans, findings et
compteurs de tous les services d'autres équipes que ces traces atteignent. C'est voulu, un
problème naît souvent ailleurs. Ne donnez `traces.read` qu'à qui peut voir des traces
d'autres équipes : les rôles intégrés `reader` et `member` le portent, un rôle avec
`findings.read` seul ne le porte pas.

`max_confidence` et `lineage` dans une enveloppe ne sont pas réduits aux copies de
l'appelant, et une ligne de source écrite avant l'existence de la copie par source sert
l'enveloppe partagée jusqu'à ce que cette source remonte à nouveau le finding.

Le niveau de lien d'un finding d'incident et ses chiffres de récurrence sont calculés sur
toutes les sources de l'environnement de l'incident. Les chiffres sont masqués pour un
appelant qui ne tient pas chacune de ces sources entière : il ne voit que le code de
récurrence. Seul le niveau reste calculé sur tout l'environnement, et un tel appelant peut
donc voir un niveau influencé par des incidents de sources qu'il ne peut pas lire.

La fraîcheur d'une décision :

- les groupes du fournisseur sont lus à la connexion, ils ont donc 8 heures au plus, et un
  jeton de terminal garde ceux de la session qui l'a approuvé, pas plus longtemps que
  cette session ;
- `Hub:Auth:RequiredGroups`, les groupes internes, les admins, les autorisations et les jetons
  machine s'appliquent au redémarrage qui les déploie ;
- un jeton machine renouvelé demande un rollout restart, un jeton retiré part avec la
  modification de ConfigMap qui relance le pod.
- un jeton de terminal révoqué est refusé dès sa requête suivante ;
- le nouveau hash d'un compte local demande un rollout restart, qui met fin aux sessions
  de navigateur de ce compte ; les jetons de terminal qu'il a approuvés vivent jusqu'à leur
  expiration, 8 heures au plus, sauf si un admin les révoque.

La connexion du terminal n'est pas offerte tant que `Hub:Auth:TrustedProxyNetworks` est
vide. Derrière un proxy qui y figure, l'adresse que montre la page d'approbation et que
comptent les limites par adresse est celle du client, telle que le proxy la rapporte : un
proxy qui transmet tel quel un `X-Forwarded-For` fourni par le client laisse ce client
choisir l'adresse qu'il montre.

Comptes locaux :

- Le frein vit en mémoire, et un redémarrage l'efface.
- Il n'y a pas de déconnexion, pour une session locale comme pour une autre.
- Une adresse hache au plus 5 fois par minute, et un seul hachage tourne à la fois. Un
  attaquant aux nombreuses adresses, deux douzaines d'adresses IPv4 ou de /64 IPv6 à
  quelques centaines de millisecondes par hachage de 600 000 itérations, peut encore
  garder la place de hachage occupée : l'opérateur l'attend alors jusqu'à 10 secondes, et
  reçoit `503` au-delà. Une limite de débit à l'ingress sur `/auth/sign-in/local` élève
  cette barre.
- Deviner en ligne est borné par cette place, le budget par adresse, la temporisation et
  le minimum de 15 caractères, pas empêché. Choisissez un mot de passe long et aléatoire.

Hors du modèle :

- Le `/metrics` propre d'un daemon reste ouvert. Avec des libellés par service ou par
  regroupement, il nomme des services et des regroupements, sans porter aucun finding.
- Un tableau de bord qui lit un daemon ou un backend de traces avec son propre
  identifiant montre ce que cet identifiant lit, à qui l'outil laisse entrer. Un jeton
  machine dans un outil partagé aussi : une datasource Grafana sert tout le périmètre du
  jeton à chaque utilisateur de Grafana, et un jeton dans les IDE des développeurs est un
  identifiant partagé qui survit aux départs. Un jeton par équipe, avec les seuls projets
  de cette équipe, limite les deux.
- L'identité affichée dans `requested_by` et le `by` d'un acquittement est ce que porte le
  `Hub:Auth:IdentityClaim` du fournisseur. Un utilisateur qui peut s'y renommer change ce
  libellé, jamais ses droits, qui suivent `Hub:Auth:SubjectClaim`.
- Un proxy devant le Hub qui injecte ou transmet `Authorization` casse chaque requête du
  navigateur une fois l'accès activé : le Hub juge le bearer avant le cookie.
- Les rôles combinent les seules permissions du Hub. Un nouveau type d'action demande une
  nouvelle permission dans le Hub.

## Ce qui se joue hors du Hub

Une source daemon qui a un identifiant d'acquittement n'a besoin de rien de ce qui suit :
avec un moteur 0.31.0 ou plus récent, son rapport acquitte à travers le Hub. Sinon, un
rapport vivant exige deux choses que le Hub ne contrôle pas : le
`[daemon.cors] allowed_origins` du daemon doit porter l'origine depuis laquelle
le Hub sert ses rapports, et le lecteur doit pouvoir joindre ce daemon
directement, à son `PublicUrl` quand le Hub le lit par un nom que seul le cluster
résout. Un daemon derrière un ingress à préfixe de chemin reçoit un rapport
statique à la place, parce que le `--daemon-url` du moteur prend une origine et
rien d'autre. Voir [LAUNCHER-FR.md](LAUNCHER-FR.md).

Le Hub porte la cousine de cette contrainte et doit lui-même être servi à la
racine d'une origine. Le lanceur appelle `/api/status`, `/api/sources`,
`/api/analyses` et `/reports/` en chemins absolus, rien ne les réécrit, et un
ingress à préfixe de chemin laisse le navigateur réclamer un préfixe auquel le
Hub ne répond jamais. Voir [DEPLOYMENT-FR.md](DEPLOYMENT-FR.md).

## Échelle et observabilité

Une seule réplique, et ce n'est pas un réglage. SQLite n'a qu'un écrivain et le
volume est `ReadWriteOnce`, donc le chart pose `replicas: 1`.

`GET /metrics` couvre la joignabilité, la file d'analyses, les comptes de runs
et les findings stockés de chaque environnement, et rien d'autre. Les findings
sont comptés par environnement, type, sévérité et statut, jamais par service ni
par endpoint, et les comptes ont jusqu'à 15 secondes. Aucune série ne porte la
durée d'une purge de rétention ni le débit d'import, donc une alerte sur ces
points, ou sur les findings d'un seul service, doit lire `/api/findings` ou les
journaux. Voir [OPERATIONS-FR.md](OPERATIONS-FR.md#métriques).
