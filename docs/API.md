# HTTP API

Four surfaces, and they do not overlap. A daemon pushes into the import API. An IDE
plugin or a CI job reads the read API. The browser uses the analysis API and the ack relay,
reads `/api/incidents` for its incidents screen, and reads `/api/findings` only on the ack
page, by signature, once without a window and once over the last 7 days for the detection
volume. Periodic disclosures sit apart from all four: a scheduled job publishes them to a
route of their own, and the launcher, a share link or a webhook carries them on, see
[Disclosures](#disclosures).

## Import API

`POST /api/import/findings?source_id=<id>` accepts the daemon's envelope
`{"producer_version":"…","findings":[…]}` with `X-API-Key`. A request carries 1 to 100
findings and at most 2 MiB. The response is sent only after the idempotent signature
upsert commits. A body that repeats a property name within one object is a `400`, as the
Hub reads a finding with two parsers that would keep different copies of it.

`POST /api/import/incidents?source_id=<id>` accepts a daemon's incidents, pushed by perf-sentinel
0.29.0 and later beside its findings: `{"producer_version":"…","incidents":[…]}`, each incident in
the shape `GET /api/incidents` serves on the daemon. It takes the same key, the same four-slot gate
and the same five-second write wait, at most 10 incidents and 4 MiB per request, since one incident
carries up to a thousand frozen findings. A pushed incident is merged as a polled one is: the copy
with more frozen findings wins and an end is kept once seen, so push and poll converge in any
order. Refusals count on `perf_sentinel_hub_incident_import_rejected_total`.

`POST /api/import/correlations?source_id=<id>` accepts the correlation episodes a daemon on
perf-sentinel 0.30.0 or later pushes when `[daemon.correlation]` is on beside
`[daemon.hub_export]`: `{"producer_version":"…","episodes":[…]}`, each episode one period during
which a pair of findings kept following each other. It takes the same key, the same four-slot gate
and the same five-second write wait, 1 to 100 episodes and at most 1 MiB per request. Each episode
is checked on its own: a 32-character hex `id` and `pair_key`, a known finding type on both sides,
`started_at_ms` no later than `last_seen_ms`, an `ended_at_ms` absent or no earlier than the start,
confidences between 0 and 1, a positive `gap_ms`, co-occurrence counts of 0 or more, and sample trace
ids of at most 64 characters when present. The five lift and q-value fields (see Correlations below)
are optional, and one that is present must be a lift of 0 or more, a q-value between 0 and 1, or a
boolean. An invalid one is counted in `rejected` while the others land, and a
batch with none valid is a `400`. Copies of one episode merge in any order: the earliest start, the
latest `last_seen_ms`, the highest peaks and the lowest `min_q_value` win, an absent figure never
replaces a known peak or minimum, the rolling values come from the newer copy, and an end is kept
once seen. Refusals count on `perf_sentinel_hub_correlation_import_rejected_total`.

`POST /api/import/detections?source_id=<id>` accepts the detection ledger a daemon on
perf-sentinel 0.37.0 or later pushes beside its findings, one page in the shape
`GET /api/detections` serves on the daemon: `ledger_id`, `counts` and `days`. It takes the same
key, the same four-slot gate and the same five-second write wait, and at most 8 MiB per request.
The page is checked whole, with the bounds the poll applies: a GUID `ledger_id`, days from 400
before the Hub's day to 2 after it, signatures of at most 1,024 characters with no control
character, integers from 0 to 2^53, a sampling rate from 0 to 1. One value out of bounds is a
`400`, and more than 5,000 count rows or 31 days a `413`. A page with no count row is accepted,
since the daemon seals a day by pushing its day object alone. A day pushed `sealed` stays
sealed, and every value merges by its maximum, a sampling rate by its minimum, so a push, a poll
and a replay land on the same rows in any order. The push writes neither reachability nor the
time of the source's last findings push. Each day object may also carry `avoidable_gco2` and
`avoidable_gco2_low` (grams of CO2eq, from 0 to 2^53), `avoidable_io_ops` and `total_io_ops`
(integers), which a daemon that scores carbon sends together. They merge by maximum, an absent
value never lowering a stored one, and are absent on engines before the recap release. From the
card release, a count row may carry `below_threshold_passes` (an integer), the passes below the
threshold of a signature the Hub asks the daemon to watch, and such a row may carry `detections: 0`,
which no read counts as a detection. A day object may carry `thresholds`, an object with the
integer keys `slow_query_threshold_ms`, `slow_http_threshold_ms`, `max_fanout`, `chatty_threshold`,
`pool_saturation_threshold` and `serialized_min_calls`, the thresholds the daemon applied that
day; a key the Hub does not know is ignored. Both are optional and merge by maximum, an absent
value never lowering a stored one. From perf-sentinel 0.51.0, a day object may also carry
`avoidable_gco2_high` (the high bound in grams of CO2eq, from 0 to 2^53), `energy_models` (at most
16 labels matching `[a-z0-9_.+-]{1,64}`), `traces_analyzed` (an integer) and `traces_by_service`
(an object of at most 1,025 services, each name of at most 256 characters with no control
character, mapped to the integer count of traces it appears in), and `thresholds` the integer keys
`n_plus_one_threshold` and `n_plus_one_window_ms`. The high bound, the analyzed traces, each
service's traces and the two thresholds merge by maximum, an absent value never lowering a stored
one; the longer list of energy models wins, since the engine never drops a model from a day under
way. The length is that of the comma-joined text, and of two lists of the same length the one that
sorts last byte by byte wins, so the merge does not depend on the order pages arrive in. They are
absent on engines before 0.51.0. Refusals count on
`perf_sentinel_hub_detection_import_rejected_total`.

A stored page answers `{"accepted":…,"rejected":0,"watch":[…]}`, `accepted` the number of count
rows. `watch` lists the signatures the Hub asks that daemon to count passes below the threshold
for: those whose action is `done`, whose type (the signature's prefix before the first `:`) is
`slow_sql`, `slow_http`, `slow_messaging`, `excessive_fanout`, `chatty_service`, `pool_saturation`
or `serialized_calls`, that this source detected at least once, and that this source has not yet
confirmed fixed. A day confirms once it is sealed after the day the action was done, with passes
below the threshold and no detection of the signature at this source, whatever its ledger. The
newest done come first, at most 10,000. The list is always sent, `[]` when empty, so the daemon
replaces its own on every answer. Only a push gets it: a polled daemon never does.

A daemon that can split the ledger by grouping sends a page with `"split": "grouping"`, each count
row then carrying a `grouping` (an empty string is the unnamed one), to
`POST /api/import/detections/by-grouping`, with the same key, gate, bounds and reply. That route
answers `400` for a page that is not split, and `/api/import/detections` answers `400` for a split
one; a daemon falls back to the old route when the new one answers `404` or `405`. The poll asks
`GET /api/detections?split=grouping` and walks a page's `next_after` and `next_after_grouping`
back as `after` and `after_grouping`; a page from an older daemon has no `split` and is stored
unsplit. A ledger is stored in one form only, set by the first page that brings it counts or a
split: once its counts are stored unsplit, the poll asks it without `split` and a split page adds
no count to it, and once it is split, an unsplit page adds none. Such a page still merges its day
rows, without sealing them, a push counts its rows out of `accepted` (not in `rejected`) and is
logged as a warning with its source and ledger, and a poll pass stops there unsealed: the next
pass reads the ledger in its own form and brings those counts. A ledger stored unsplit before
the Hub's upgrade thus stays so until its daemon restarts, and the next ledger is split from its
first page. Both import routes add `ledger_form` to their reply, `"split"` or `"unsplit"`, the
form the ledger is stored in after the request, absent while no page has set it. A daemon whose
page came in the other form pushes in that form from then on and sends its retained days again
whole, so a reply lost after the Hub stored a page cannot leave it pushing counts the Hub leaves
out.

Four imports run at a time, which bounds request memory independently of how many daemons
there are, and one source holds at most one of them: a second import from a source whose
first is still running, of any kind, gets `503 Retry-After: 1`. A body still arriving after
60 seconds is cut with a `408`, so a trickled upload gives its slot back. Writes are serialized against the poll and retention paths. An import that
cannot take the write lock within five seconds gets `503 Retry-After: 1`, and daemon
exporters retain and retry their coalesced batches. Retention purges in bounded chunks, so
a long purge does not reject imports for its whole duration. Every other write a request makes (a disclosure,
a share link, a card key) waits the same five seconds, then answers `503 Retry-After: 1` with
no body and writes nothing. A frozen report is the exception: it waits for the lock as long as
it takes, since giving up would throw away a computation that can last minutes.

A push updates findings, incidents, detection ledgers and per-source observations only. It
never clears the poll path's `unreachable_since_ms`. A source the Hub cannot reach still
reports `unreachable_since` while its daemon pushes successfully, and that is correct:
reachability is a fact about the Hub's route to the daemon, which a push does not exercise.

## Read API

| Endpoint                             | Returns                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                            |
|--------------------------------------|----------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|
| `GET /api/status`                    | The Hub's version, the engine version it would run (`engine_version`, null when none is configured), and what a run costs: worker count, queue depth, trace cap, timeout, report retention, and in `limits` the engine memory cap (`engine_memory_limit_mib`, 0 when off) with whether this engine reads it (`engine_memory_limit_supported`). `disclosures: true` only while disclosures are on and the caller reads them. `cards`: `true` when the caller may make cards, `false` when the engine has no `card` subcommand, absent while cards are off or the caller holds `cards.write` nowhere. With `Hub:Jira` only, `jira` and `email`, see [The Jira link](#the-jira-link) |
| `GET /api/sources`                   | Every configured source with its kind and last known collection state                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                              |
| `GET /api/findings`                  | Findings, filtered by `service`, `finding_type`, `severity`, `status`, `signature`, `grouping`, `environment`, `source_id`, `from`, `to`, `offset`, `limit`, `include_acked`                                                                                                                                                                                                                                                                                                                                                                                                                       |
| `GET /api/findings/{traceId}`        | Findings for a sample trace, narrowed by `environment` and `source_id` as a listing is                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                             |
| `GET /api/sources/{sourceId}/daemon` | One daemon's applied settings and its own account of its state. See below                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                          |
| `GET /api/incidents`                 | The incidents the polled daemons recorded, newest first, filtered by `service`, `kind`, `namespace`, `environment`, `source_id`, `from`, `to`, `offset`, `limit`. Without their findings, see below                                                                                                                                                                                                                                                                                                                                                                                                |
| `GET /api/incidents/{id}`            | One incident whole, the frozen findings included                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                   |
| `POST /api/incidents/refresh`        | Reads every daemon's incidents ring now, then answers exactly as `GET /api/incidents`. Same parameters. See below                                                                                                                                                                                                                                                                                                                                                                                                                                                                                  |
| `GET /api/correlations`              | The correlation episodes the daemons pushed, newest first, filtered by `service`, `source_id`, `environment`, `pair_key`, `from`, `to` and `active`. See below                                                                                                                                                                                                                                                                                                                                                                                                                                     |
| `GET /api/detectors/precision`       | Per finding type, the findings observed in a window at the daemons whose acks the Hub reads in full, how many are acknowledged and with which kind, and the shares of the typed acks, filtered by `environment`, `source_id`, `from`, `to`. See [Detector precision](#detector-precision)                                                                                                                                                                                                                                                                                                          |
| `GET /api/access`                    | With `Hub:Access:Enabled` only: who the caller is and what they reach, plus the configuration for an admin. See [below](#get-apiaccess)                                                                                                                                                                                                                                                                                                                                                                                                                                                            |
| `GET /metrics`                       | Prometheus text format, see [OPERATIONS.md](OPERATIONS.md#metrics)                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                 |
| `GET /health/live`                   | Whether the process is up                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                          |
| `GET /health/ready`                  | Successful after SQLite initialization                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                             |

On `/api/sources`, timestamps are null for a source never observed, which a reader must
not confuse with the epoch. `producer_version` is null for a trace backend, because a
backend stores traces and detects nothing.

`new_signatures_last_hour` counts the signatures a daemon first saw in the last hour,
null while the Hub has not judged it: before the first check, five minutes at most after
startup, and while every finding it holds dates from that hour, as on a first contact.
`signature_rate_warning` is true past `Hub:NewSignaturesPerHourWarning`, see
[OPERATIONS.md](OPERATIONS.md#metrics). `last_error_code` reads `database_full` when the
Hub's own volume is full: the daemon answered and the Hub could not store what it read.

`acks_state` and `acks_read_ms` say what the last read of a daemon's acknowledgments came to
and when it was taken, both null when none has run. The states are those of
`incidents_state`, where `absent` also covers a daemon below 0.24.0, which is never asked,
plus `truncated`: the listing reached the daemon's cap of a thousand acks, so its tail may
be missing.

`ack_relay` is true when the Hub holds a credential to write acks to that daemon, see
[CONFIGURATION.md](CONFIGURATION.md#the-ack-credential). Neither its header nor its value is
ever published.

On `/api/findings`, `include_acked` defaults to `true`. Set to `false`, it lists a finding
only while at least one source in scope holds it un-acknowledged, every source counting when
the read has no scope, see
[How `include_acked` judges a finding](#how-include_acked-judges-a-finding). `signature` is
an exact match. The Hub bounds it and leaves its shape to the daemon: past 1,024 characters,
or with a control character, it is a `400`. A `service`, `finding_type`, `severity`,
`status`, `signature` or `grouping` given empty or as whitespace only reads as absent, which
is what a dashboard sends for its "All" choice. The rows come in a total order, `last_seen` descending
then `signature`, and `offset` skips that many of them before `limit` applies. `offset` runs
from 0 to 1,000,000, and a value outside that range is a `400` rather than a clamped page.

`grouping` is the daemon's own filter of that name, an exact match on a finding's effective
grouping value, the first `[detection] grouping_attributes` its spans carried, by default
`k8s.namespace.name`. A free string like `service`, so an unknown one is an empty page. The
signature is grouping-blind, so one finding can be seen in several namespaces while its
envelope names only the last: the Hub keeps every grouping a source reported it in, and the
filter matches any of them, from a source in scope. A daemon's push coalesces a signature
across groupings, while its listing has one row per grouping, so the poll is what records
each of them. It does not narrow `from` and `to`: a
windowed read lists a finding seen in the window and seen in that grouping, not necessarily
both at once.

`environment` and `source_id` scope the read, to the sources of one environment or to one
source. Both are closed sets, the Hub's configured sources, and a value outside them is a
`400` rather than an empty page, because a typo must not read as "no findings". Given empty
or as whitespace only, either reads as absent like the filters above, so it is neither a
`400` nor an empty page. `environment` resolves to every source configured with it. Given
together with `source_id` the two intersect, so a source outside the named environment
lists nothing, the answer a pair of filters that exclude each other has. Without either, the
read covers the whole fleet as it always has. A scoped answer describes its scope rather
than the fleet, see [What the Hub adds to a finding](#what-the-hub-adds-to-a-finding).

`from` and `to` bound the read to an observation window, in epoch milliseconds, each
optional and both inclusive. A finding is listed when a source in scope observed it inside
the window, or counted it there (see the detection volume below), so the window honours
`environment` and `source_id`. It selects rows and does
not rewrite them: `first_seen`, `last_seen` and `status` still describe the finding as it
stands now. A value that is not a plain non-negative integer, a sign included, is a `400`,
and so is a `from` greater than `to`. Given empty or as whitespace only, either reads as
absent and leaves its side open.

The window has the granularity of a day. The Hub records the days each source observed a
finding, whole UTC days on its own clock, so a bound that falls inside a day takes that
whole day. Before the first day the Hub recorded for a source, that source is assumed to
have carried the finding from its `first_seen` to the start of that day, and up to its
`last_seen` when no day was ever recorded, which is the case of a database written before
the record existed. [LIMITATIONS.md](LIMITATIONS.md) says what that assumption costs.

### The daemon view

`GET /api/sources/{sourceId}/daemon` reads on demand rather than from the poll. Settings
never change without a restart the Hub has no signal for, and the gauges are the point of
the view.

**Failure is an observation, not a fault.** An unknown source answers `404` and a trace
backend `400`, since it runs no daemon. A daemon that does not answer is reported as
`state: "unreachable"` with an error code, never as a `502`: the Hub relays a source's
health, it does not fail itself.

**What it relays verbatim.** `config` is the daemon's `[daemon]` section. It is null with
`config_unavailable_reason: "api_disabled"` when that daemon serves no query API, which is
a configuration statement rather than a fault. `detection_config`, `scoring_config` and
`energy_model` come from the daemon's export, where `/api/config` does not carry them.
`warnings` is the daemon's own tuning advisor: the Hub relays those sentences and writes
none of its own.

**What it bounds.** A hint past two thousand characters is cut with a visible ellipsis.
Anything past a hundred hints is counted in `warnings_dropped` rather than silently gone.
A failed export read is named in `hints_unavailable_reason` instead of reading as a clean
bill.

**What it derives.** Two things. `state`, from whether a gauge crossed 90 % of its cap,
the same line the daemon's own monitor draws. And `energy_source`, where the snapshot's
energy figure comes from, worded as the engine words it since 0.26.0 (`source scaphandre_rapl
on 1 of 2 services · rest modeled from I/O counts`, null when no energy was computed). It
reads per-service coverage, never `energy_model`, which names the carbon intensity source or
tier rather than an energy backend. Since 0.32.0 a database or broker host figure that the
daemon counts inside its totals adds its own model (`· plus database hosts,
database_specpower`), and a figure beside the totals adds nothing. It also carries `daemon_defaults`,
`detection_defaults` and `defaults_engine_version`, so a reader can mark what a daemon
actually changed. Those defaults belong to the binary this Hub embeds, so the version is
named rather than assumed and a daemon on another minor is flagged rather than judged.

**How often it reads.** An open row re-reads on the interval its reader picks.
`?refresh=status` makes that tick a single status read instead of the three a full view
takes, because the export is the heavy one and runs at most once a minute. A row whose
read failed re-reads with that same cheap request, and the first one that answers is
followed straight away by a full read, so a row left open recovers by itself.

This polling cannot starve the daemon. The engine's 32-concurrent-request cap is scoped to
its OTLP ingest route precisely so `/api` and `/health` stay responsive, status ticks take
no Hub read slot, and full reads are bounded at two at a time over pooled connections. The
daemon's query surface is HTTP(S) only by design, its gRPC port being OTLP ingest, so the
Hub speaks no RPC to it.

### Incidents

A perf-sentinel daemon from 0.20.0 with `[daemon.incidents]` enabled records an incident
when the operator's alerting posts one, and freezes the findings of the minutes before
it. The Hub copies that record on every poll of the daemon and re-derives nothing: the
findings inside an incident are the daemon's, frozen at capture and settled once, and the
Hub's own finding of the same signature may since have moved on. The copy outlives the
daemon's ring, which dies with the daemon. A copy is one daemon's capture, keyed on the
incident's `id` and the `source_id` together: the id hashes the service, the kind and the
alerting's stamp and nothing of the daemon, so two daemons fed the same alert list the same
id and each keeps its own frozen findings. Of two captures of the same incident by one
daemon the richer one is kept, since Alertmanager repeats a firing alert and a daemon
restarted in between freezes a window its ring no longer reaches. Copies expire with the
findings retention, on the Hub's own clock and never on the alerting's `at_ms`.

The poll reads the daemon's ring a page at a time under a 4 MiB body cap. A page that
overflows it is re-read at half the size from the same offset, down to a single incident,
since the daemon embeds up to a thousand findings per incident and a full page of a busy
daemon never fits while one incident always does. An incident that overflows the cap on
its own is filed as `response_too_large`, and a page that is not a JSON array as
`invalid_incidents`.

The poll reads the route with the source's `AuthHeaderName` and `AuthHeaderValue`, so a
read key is `AuthHeaderName=X-API-Key` with the daemon's `[daemon] read_api_key` as the
value. What the read came to is `incidents_state` on `/api/sources`: `ok`, `absent` (a
daemon before 0.20.0 answers 404 and one with the store disabled 503, neither a failure),
`unauthorized`, `error`, or null when no poll has run yet. None of these touches the
source's reachability: the findings were collected on the same poll, and a refused key
must not demote every finding that daemon reported.

`GET /api/incidents` lists the copies newest first, one row per `(id, source_id)`, without
their findings, which can run to a thousand per incident and are never read for the
listing. Each carries the daemon's own fields plus `source_id`, `source_name`,
`environment`, `first_seen`, `last_seen` (Hub clock), `finding_count` and `capture`:
`complete` when `oldest_finding_ms` is at or below `window_from_ms`, `partial` when the
ring had already evicted part of the window, `empty` when it held nothing. Among the
daemon's fields, `namespace` is the alert label a 0.20.0 daemon carries when the alert
named one, relayed as the daemon wrote it and absent when it did not: a tag for reading
and filtering, never a key.

The listing filters on `service`, `kind`, `namespace`, `environment` and `source_id`, and
pages with `offset` and `limit`. `service` and `namespace` are free strings matched
exactly, and an unknown one is an empty page. `kind`, `environment` and `source_id` are
closed sets, the daemon's five kinds and the Hub's configured sources, and a value outside
them is a `400` rather than an empty page, because a typo must not read as "no incidents".
Any of these five filters given empty or as whitespace only reads as absent, closed sets
included, so it is neither a `400` nor an empty page. `environment` resolves to every
source configured with it. Given together with `source_id` the two intersect, so a source
outside the named environment lists nothing, the answer a pair of filters that exclude
each other has. `from` and `to`, epoch milliseconds, keep the incidents whose span overlaps them,
bounds included: the span runs from `window_from_ms` to `ended_at_ms`, or to `window_to_ms` while
the alerting has sent no end. A value the route cannot read is a `400`, and the pair panel of the
correlations screen pages a service's incidents with `from` alone.

`GET /api/incidents/{id}` returns one incident whole, findings included, the richest copy
when several sources hold the id. A finding whose `first_seen_ms` is past `at_ms` fired
only after the restart. The daemon's `saturation`
(0 to 1, when it sent one) rides in the relayed document and is read by the link rules.

The single read also carries `links`, written after `findings` and absent until the Hub has
assessed the incident, which a background worker does some time after the copy is stored.
It maps each frozen finding's signature to `{"level", "reasons", "rules_version"}`: `level`
is `strong`, `medium` or `weak`, `reasons` lists the facts behind it as `{"code"}` plus,
when the reason has them, `ratio`, `k`, `n`, `usual_share` and `value` (a field with no
value is omitted), and `rules_version` is the version of the rules that computed it, 6 today. Every
incident assessed by an older version is assessed again once, so all links read version 6. The `intensity_unknown` reason also stands when
a frozen row of the finding has no `seen_count`, or one that is not a positive integer: rules
before version 6 counted it as 1. The finding then weighs in neither total, and
`LIMITATIONS.md` says what an intensity compares. A `recurrence` reason counts incidents across every source of the incident's environment, so
its `k`, `n` and `usual_share` are omitted for a caller whose access does not hold each of
those sources whole (a service or attribute pattern does not): the code stays. The
listing never carries `links`, and a `links` field in a daemon's own document is not relayed.
Like `/api/findings`, the listing and the single read both
answer whoever reaches the Hub's port: a daemon's read key protects the daemon, and the
Hub re-exposes the frozen findings behind whatever fronts the Hub.

`POST /api/incidents/refresh` reads the fleet on demand, the way the daemon view does, and
the incidents screen calls it every time it is opened. The poll is the floor rather than
the only path: an operator paged about an OOM kill opens the screen within the minute and
`Hub:PollInterval` is an hour, so a poll-only screen would show nothing until the next one.
A POST because it writes to the store, and because a GET would be cached and prefetched,
which a fleet read must never be. It fans out over every source of kind `daemon`, bounded
by `Hub:MaxConcurrentPolls` exactly as the poll worker is, and answers the same body as
`GET /api/incidents` with the same parameters, validated identically, so a screen needs
one round trip. The filters narrow the answer, never the read: the fan-out covers the
whole fleet whatever the query asks for. It shares the poll's failure isolation: a
401, a 404, a 503 or an oversized page files its own `incidents_state` and never touches
the source's reachability, and one refusing daemon costs the others nothing. Like an ack, a
refresh comes from the Hub's own page or from no browser at all: a `Sec-Fetch-Site` other
than `same-origin` is a `403` and a content type that is not JSON a `415`, so the launcher
posts it with no body and `Content-Type: application/json`.

What it guarantees the daemons: a source whose last read is younger than ten seconds is
skipped and its stored copy served instead, so a reload loop, or five people watching the
same screen, cannot storm the fleet. That floor is a constant and not a setting, because it
protects the daemons from this Hub rather than expressing a preference. A second guarantee
sits in front of it, a gate of two concurrent refreshes, which answers `503` with
`Retry-After: 1` past that, since each refresh buffers a page per daemon under the 4 MiB
body cap. `incidents_read_ms` on `/api/sources` carries when each copy was taken, null
alongside a null `incidents_state` when none ever was: without it a quiet fleet and a stale
copy read the same.

### Correlations

A perf-sentinel daemon from 0.30.0 with `[daemon.correlation]` on and `[daemon.hub_export]` set
pushes each period during which a pair of findings keeps following each other as an episode, and
closes it once the pair has not co-occurred for its gap, `min(window, 30 min)` and 10 minutes by
default. The daemon cuts the episodes and the Hub stores them as pushed, keyed on the episode `id`
and the `source_id`. Nothing is polled: a daemon without `[daemon.hub_export]` leaves no
correlation history in the Hub.

`GET /api/correlations` answers a JSON array of episodes, newest first by `started_at_ms`, in the
shape the daemon pushes them: `id`, `pair_key`, `source` and `target` (each with `finding_type`,
`service`, `template`, `grouping_key` and `grouping_value`, the last two null for a finding with
no grouping), `started_at_ms`, `last_seen_ms`, `ended_at_ms`, `gap_ms`, the peaks
`peak_confidence` and `peak_co_occurrences`, the latest `last_confidence`, `last_co_occurrences`
and `median_lag_ms`, and the two sample traces `source_sample_trace_id` and `sample_trace_id`.
A daemon on perf-sentinel 0.52.0 or later adds five values: `peak_lift` and `last_lift`, how many
times more often than chance the second finding followed the first, `min_q_value` and
`last_q_value`, the false discovery rate at which the pair would be published, and
`last_approximate`, true when the latest test was approximate. `peak_lift` is the highest the Hub
has seen over the pushes of the episode and `min_q_value` the lowest, and a push without a lift or
a q-value never erases the stored peak or minimum. `last_lift`, `last_q_value` and
`last_approximate` follow the most recent copy, so a newer copy without figures sets them to
`null`. The five keys are always there, `null` when the daemon sent none: a daemon older than
0.52.0, or, for the lift, a pair whose expected count was 0 (the daemon then marks the test
approximate). The Hub adds `source_id`, `source_name`, `ended_by`, and `first_seen_ms` and
`last_seen_hub_ms` on its own clock. `ended_at_ms` is null while the episode runs. An open episode whose
`last_seen_ms` is older than its `gap_ms` plus 15 minutes is served as ended at its
`last_seen_ms` with `ended_by` set to `stale`, most likely a daemon stopped before it could close
it, and `ended_by` is null on every other episode. The stored row keeps no end, so a late close
still lands. The same pair seen under two groupings has two `pair_key` values.

The listing filters on `service`, matched on either side, `pair_key`, `source_id`,
`environment`, `from` and `to`, which keep the episodes whose activity overlaps the span, bounds
included and a running episode included, and `active=true`, which keeps the running ones. A
filter given empty or as whitespace only is no filter, which is what a Grafana variable set to
All sends. It pages with `offset` and `limit`, 200 by default and 1000 at most. `source_id` and
`environment` are closed sets as on `/api/incidents`, and `from` and `to` are epoch
milliseconds, so a value the route cannot read is a `400`. The route asks for `findings.read`: with access control on,
an episode is listed only when the caller reads both its services at its source.

### What the Hub adds to a finding

Each daemon finding is preserved as an opaque, additive JSON document. The Hub adds
`first_seen`, `last_seen`, `max_confidence`, `status`, an optional `lineage`, `sources`, one
entry per source that reported the finding, and an optional `acks`. An entry of `sources`
carries the source's `id`, the one `/api/sources` lists and `source_id` filters on, its
`name`, `environment` and `producer_version`, and how fresh its observation is. IDE clients
should ignore unknown fields, as they do with the daemon API.

`acks` lists the active acknowledgments the Hub mirrored from the daemons, one entry per
source of `sources` whose daemon holds one on this signature, in the same order. It is
absent when no source holds any, so a finding nobody acknowledged reads as it always has. An
entry carries the `source_id`, the `source` of the ack, `daemon` for one taken at runtime
and `toml` for one of the CI baseline, then `by`, `reason` when the daemon gave one, `at`,
and `expires_at` when the ack expires. `at` and `expires_at` are the daemon's text, relayed
as it came. An ack is active while it has no expiry or its expiry is still ahead on the
Hub's clock, and only a source whose last ack read came to `ok` or `truncated` is listed,
since the rows a failed read leaves behind prove nothing. The name is reserved like the
Hub's other fields: an `acks` property a daemon sends is dropped, and the daemon's own
`acknowledged_by` is relayed verbatim beside the Hub's list.

`first_seen` comes from the daemon envelope (`first_seen_ms`), clamped to the Hub's
observation time and to a Unix-ms sanity floor. Neither a daemon clock running ahead nor a
seconds-unit bug can distort it, and it falls back to the observation time when a producer
omits the field.

`last_seen` is the source daemon's last detection (`stored_at_ms`), clamped to the Hub's
observation time, and the observation time when a producer omits the field. A finding the
daemon still holds but no longer detects keeps its `last_seen` across polls and ages into
`not_observed` or `likely_resolved`. The clamp keeps a daemon clock running ahead from
holding a finding fresh, so retention, ordering and freshness comparisons never see a
time past the Hub's own. The observation day and the endpoint heartbeat follow the same
time.

Read with `environment` or `source_id`, an envelope describes that scope and not the fleet.
The daemon's document is the copy of the source in scope that saw the finding last, so
`severity` judges that copy, and so do the `service`, `finding_type` and trace filters, the
status heartbeats and the counts by type: another source pushing the same signature with
other values moves none of them. `first_seen` is the earliest and `last_seen` the latest over
the sources in scope, `status` is derived from that `last_seen` and from the heartbeats of
those sources alone, and `sources` and `acks` list only them. `max_confidence` stays
fleet-wide on purpose, the highest confidence any source ever reported. A source's own copy
starts at its first observation after the upgrade that records it. Until then its row
serves the copy the fleet shares, the freshest one from any source. A copy stored before
schema version 23 has no type, endpoint or trace of its own: the boot after the upgrade
reads the fleet's for it, and the Hub fills them from the copy's envelope once it answers,
a chunk at a time.

A read with `from` or `to` also serves how many times the daemons detected the finding in
the window, from the detection ledgers the Hub polls or receives. A read with neither carries
none of these fields. The finding and each entry of `sources` get five fields:

- `detections`: the count, an integer or null.
- `detections_complete`: true when no reason below applies, null with `detections`.
- `avoidable_io_ops`: the extra I/O operations of those detections, null when a counted day
  was read with green scoring off.
- `detections_gaps`: the sorted reasons the count falls short, empty when it is complete.
- `detections_sampling_rate`: the lowest sampling rate of the counted days. The Hub never
  extrapolates, a consumer that does should say so.

The finding also gets `detections_from` and `detections_to`, the UTC days counted, as
`YYYY-MM-DD`. They run from the day of `from`, never before the day the retention purge
keeps, to the day of `to`, never after the Hub's current day. A window wholly ahead of the
Hub's day counts nothing, and its `detections_from` is then the day after `detections_to`.
A window wholly before the retention cutoff serves null counts, and its `detections_from`
is likewise after its `detections_to`.

A count reads in one of three states:

- null when no day of the window is known for the source, whatever the ledger. This is the
  case of a daemon older than 0.37.0, of a disabled ledger and of history before the
  upgrade.
- complete, `detections_complete: true`, when every day of the window is known and no
  reason applies.
- incomplete, `detections_complete: false`, the sum of the known days with its reasons in
  `detections_gaps`. A known day with no row for the signature counts 0.

The reasons form a closed set:

- `uncovered_days`: a day of the window the source has no row for.
- `open_day`: a day not yet sealed, the Hub's current day included, or a day a ledger's
  counts reached the Hub before that ledger's own row for the day. Those counts wait for it.
- `restart`: a day the daemon restarted on.
- `sampling`: a day read at a sampling rate below 1.
- `shed`: a day the daemon shed traces under memory pressure.
- `ingest_rejected`: a day the daemon rejected ingest.
- `overflow`: a day a ledger overflowed its signature cap while this signature has no row
  in that same ledger that day. Another pod's row for it does not count.
- `multi_instance`: two polled ledgers of the source alive on the same window day, several
  pods behind one Service that a poll cannot all read. Ledgers the Hub only received by push
  add up without it.

At the finding level, `detections` and `avoidable_io_ops` are the sums over the sources
that are not null, and null only when every source is. `detections_complete` is true only
when every source is known and complete, `detections_gaps` is the union of the reasons, and
`detections_sampling_rate` the lowest rate of the known sources.

A source that counted the finding in the window without holding a copy of it joins
`sources`, named as the configuration names it. Its `producer_version` and `age_seconds`
are null, since both describe a copy. With access patterns, such a source is listed only
to a caller who reads the whole source. A finding the daemons counted in the window is
listed even when no poll observed it there, the ring having turned between two polls, as
long as the Hub already holds its body. A source that is no longer in `Hub:Sources`, a
retired daemon, has no name to serve: it is left out of `sources` and of the totals. A
scoped read, by `environment`, `source_id` or access patterns, only reaches findings with
at least one copy in scope. The seven names are reserved like the Hub's other fields: a
daemon property of the same name is dropped.

### How `include_acked` judges a finding

`include_acked=false` judges each source in scope that carries the finding, by whichever of
its two views the Hub read last. When the last read of that source's acks came to `ok` and
is no older than the source's last observation of the finding, the mirror decides: the
finding is acknowledged there when the mirror holds an active ack on its signature.
Otherwise the source's own copy of the envelope decides, by a non-null `acknowledged_by`,
which is all the Hub judged before it mirrored acks. A source whose acks were never read, a
failed read and a `truncated` listing all fall to the envelope, and a source with no copy of
its own yet is judged on the copy the fleet shares, in a scoped read too. The finding is
listed while at least one such source holds it un-acknowledged, so a finding acknowledged in
production stays listed for staging, and for the fleet that includes staging. The filter
applies before the page limit.

### How `status` is derived

Derived at read time, never stored, from data the Hub already keeps:

| Value             | Meaning                                                               |
|-------------------|-----------------------------------------------------------------------|
| `active`          | Seen within `Hub:ResolutionGrace`, 7 days by default                  |
| `likely_resolved` | Gone quiet, but its endpoint still heartbeats from a reachable source |
| `not_observed`    | Nothing proves anything: a silent endpoint, or an unreachable fleet   |

It is a presumption, not a verdict. A finding leaving by retention still leaves silently,
but a reader can now tell "the endpoint runs without the finding" apart from "nobody is
looking". `?status=<value>` filters, and the filter applies before the page limit. In a
scoped read the status is the scope's own: a finding production still reports can be
`not_observed` for staging, and only a heartbeat from a source in scope makes it
`likely_resolved` there.

### Lineage

`first_seen` is per signature, so a finding whose normalized template changes gets a new
signature and a new `first_seen`. Since schema v2 the Hub links such a mutation to its
predecessor at import time, when exactly one stored finding:

- shares the service, detector and endpoint,
- has a different template hash,
- was seen within the last 30 days and strictly before the incoming batch,
- is not a finding of the incoming batch, whose findings are all current problems,
- and is not itself already superseded.

A signature also changes when the **endpoint** changes, and that path is not linked. The
rule above holds the endpoint fixed and looks for a moved template, so the reverse, a
stable template on a renamed endpoint, finds no candidate and the successor carries no
`lineage` block. An engine upgrade that teaches the daemon to resolve an endpoint it used
to report as `unknown` is the case that produces this.

Ambiguity records nothing, because naming one of several candidates would be a guess.

A linked envelope carries a `lineage` object with `original_first_seen`, the earliest birth
along the chain, and `predecessors`, the chain length. Both are denormalized onto the newest
link, so a finding's full lineage survives the retention purge of every earlier hop. The
heuristic is conservative and non-destructive: the two rows stay separate findings, and the
predecessor ages out through normal retention.

## Ack relay

Two routes write at the daemon behind one source, with that daemon's own ack key. Both are
a `POST` with a JSON body, and neither is ever open: under `Hub:Auth` they need a session.

| Endpoint                                   | Body                                                         | Does                                    |
|--------------------------------------------|--------------------------------------------------------------|-----------------------------------------|
| `POST /api/sources/{sourceId}/acks`        | `{"signature":"…","reason":"…","expires_at":"…","kind":"…"}` | Acknowledges the finding at that daemon |
| `POST /api/sources/{sourceId}/acks/revoke` | `{"signature":"…"}`                                          | Revokes the ack that daemon holds       |

`expires_at` is optional, and an ack without one is permanent. `kind` is optional too:
`false_positive`, `intentional` or `other`, why the ack is taken, and the CLI's
`false-positive` is forwarded as `false_positive`. A `kind` of `null` reads as no kind. Any
other `kind`, an empty one included, is refused with a `400`, and a revoke ignores it. A daemon older than perf-sentinel `0.52.0`
ignores `kind`, and the ack reads back without one. A `by` in the body is ignored: the Hub
names the caller itself.

`GET /api/sources/{sourceId}/acks` lists the daemon acks the Hub mirrors at that source,
in the shape the daemon's own `GET /api/acks` lists them
(`[{"signature","by","reason","at","expires_at","kind"}]`), unexpired, without the CI baseline,
and 1000 at most. `kind` is `false_positive`, `intentional` or `other`, why the ack was taken,
and the key is absent for an ack with none: one taken without it, or listed by a daemon older
than perf-sentinel `0.52.0`. A kind the Hub does not know, from a newer daemon, is dropped and
the ack is mirrored without one. The hyphenated `false-positive` comes from hand-written or CLI
input, the daemon's own listing always writes `false_positive`, and the Hub serves it as
`false_positive`. A report the Hub renders with `--hub-relay` reads its acknowledgments there,
and the mirror is read again after each write the relay makes, so the list follows at
once. The source is judged as for a write, the same `404` included. With access control
on, an ack shows when the caller reads its finding at that source, or reads the source as a
whole when the Hub no longer holds the finding, the rule a revoke of it follows.

The Hub judges a request in this order, and a request it refuses never reaches the daemon.
With access control on, steps of its own join these, see
[With access control](#with-access-control).

1. **The caller.** The signed-in user under `Hub:Auth`. Otherwise the value of
   `Hub:Analysis:IdentityHeader`, and only when `Hub:AckRelay:TrustIdentityHeader` is set,
   see [AUTHENTICATION.md](AUTHENTICATION.md#how-it-works). With nobody to name, a `403`.
   It comes first so that an unnamed caller learns nothing about the sources.
2. **The source.** An unknown id, a trace backend and a daemon with no ack credential all
   answer the same `404`. `ack_relay` on `/api/sources` says which sources relay.
3. **Where the request comes from.** A `Sec-Fetch-Site` header that is present and is not
   `same-origin` is a `403`, and a content type the framework does not read as JSON
   (`application/json` and the `+json` suffixed types) is a `415`.
   The Hub has no antiforgery token and no CORS policy, so these two are its defence
   against a page on another origin: a browser sets the first by itself, and the second
   cannot be sent across origins without a preflight nothing here answers.
4. **Room.** Two relays run at a time, and one more gets `503` with `Retry-After: 1`. A
   body over 8 KiB is a `413`.
5. **The body.** `signature` is required, at most 1,024 characters, free of control
   characters, and neither `.` nor `..`, which would leave the daemon's ack path. Its shape
   stays the daemon's rule. `reason` is required on an ack, not blank, and held to the same
   bounds. `expires_at` is an RFC 3339 time in the future. `kind`, when it is given, is
   `false_positive`, `intentional` or `other`. Anything else is a `400`.
6. **The pair.** The Hub must hold that finding at that source. A revoke passes on that
   too, and also on an ack of it the Hub mirrors from that source, which can outlive the
   finding. Otherwise a `404`. A daemon acknowledges any canonical signature, so this is
   what bounds the relay to findings the Hub knows.

The Hub then writes the daemon's request itself, and nothing the caller sent travels as
bytes. It is a `POST`, or a `DELETE` for a revoke, on `api/findings/{signature}/ack`, the
signature percent-encoded so that one holding a slash stays one path segment. It carries the
source's ack credential and never the read one. The body of an ack is
`{"by":"…","reason":"…","expires_at":"…","kind":"…"}`, `expires_at` written back in UTC to the
second. The last two are left out when the caller gave none.
The caller travels as `by` on an ack and as `X-User-Id` on a revoke, unchanged when it is
printable ASCII with no space at either end, percent-encoded otherwise, and in the same
form on both so the two compare equal at the daemon. The whole exchange has three times
`Hub:HttpTimeout`.

| The daemon answers | The Hub answers                                                             |
|--------------------|-----------------------------------------------------------------------------|
| any `2xx`          | `204`                                                                       |
| `400`              | `400`, the daemon refused the signature as not canonical                    |
| `401`              | `502`, the daemon refused the Hub's ack credential                          |
| `404` on a revoke  | `404`, not acked at this daemon, or only by its CI baseline                 |
| `409`              | `409`, already acked at the daemon or by its CI baseline                    |
| `503`              | `503`, acknowledgments are disabled on this daemon                          |
| `507`              | `507`, the daemon's ack store is full                                       |
| nothing in time    | `504`                                                                       |
| anything else      | `502`, a `404` on an ack included, which means the daemon has no such route |

A `401` from the daemon is never relayed as one. It says the key the Hub holds is wrong,
which no sign-in mends, and the launcher answers a `401` by reloading into the sign-in.
Every refusal the Hub words itself carries `{"detail":"…"}`. The `413`, the `415` and the
`503` of a full gate have no body.

After a `2xx` the Hub reads that daemon's ack listing again, so `acks[]` and
`include_acked=false` follow at once instead of at the next poll. It does so for a source
the poll has reached, since the read is decided by the daemon's version, and a failure of
that read never turns the `204` into an error: the daemon took the write. Each relay logs
one line, event `1310` when the daemon answered and `1311` when it did not, with the
source, the action, the caller and the status. The reason and the credential are never
logged.

## Detector precision

`GET /api/detectors/precision` answers, for each finding type, how many findings the daemons
observed in a window and what their acknowledgments say about them: how many were acked, and
why when the ack carries a kind: the observed detector precision. The route reads what the
Hub already holds and asks no daemon.

| Parameter                  | Meaning                                                                                      |
|----------------------------|----------------------------------------------------------------------------------------------|
| `from`, `to`               | The window in epoch milliseconds, each optional and both inclusive, an absent side left open |
| `environment`, `source_id` | The sources counted, closed sets as on `/api/findings`                                       |

Each parameter comes at most once. A value the route cannot read, an unknown environment or
source, and a `from` greater than `to` are a `400` with the code `invalid_request`. Given empty
or as whitespace only, a parameter reads as absent. The route asks for `findings.read` and is
never open: under `Hub:Auth` it needs a session or a token. With access control on, it counts
only the copies the caller reads, as `/api/findings` does, and a caller who holds
`findings.read` nowhere gets the `403` `no_findings_read`.

Only daemons are counted, and only those whose last ack read came to `ok`. A daemon never
read, or whose last read came to `truncated`, `absent`, `unauthorized` or `error` (see
`acks_state` on [`GET /api/sources`](#read-api)), counts in `sources_skipped`, and its findings
are left out: its mirror is not its whole list of acks. The window is the observation window
of `/api/findings`, whole UTC days on the Hub clock, without the detection volume: a finding
counts when a counted source observed it in the window, not when it was only counted there.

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

The interval bounds are shortened to four decimals here; the Hub sends them unrounded.

| Field                                    | Meaning                                                                                                                                                                              |
|------------------------------------------|--------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|
| `from`, `to`                             | The window as asked, `null` for an open side                                                                                                                                         |
| `sources_counted`                        | The daemons in scope whose acks were counted                                                                                                                                         |
| `sources_skipped`                        | The daemons in scope left out because their last ack read was not `ok`                                                                                                               |
| `detectors`                              | One row per finding type with a finding in the window, sorted by `finding_type`                                                                                                      |
| `findings_total`                         | The findings of that type observed in the window at the counted sources. A finding several sources hold counts once                                                                  |
| `acked`                                  | Those with an ack at one of those sources at least, typed or not, the daemon's CI baseline included. An ack past its `expires_at`, or no longer listed by its daemon, does not count |
| `untyped`                                | The part of `acked` whose acks carry no kind                                                                                                                                         |
| `false_positive`, `intentional`, `other` | The typed acks, one kind per finding. When the sources of one finding disagree, `false_positive` comes first, then `intentional`, then `other`                                       |
| `fp_rate`                                | `false_positive` over the typed acks, `false_positive + intentional + other`                                                                                                         |
| `effective_rate`                         | `false_positive + intentional` over the typed acks: the findings the developers chose to leave alone                                                                                 |
| `*_ci_low`, `*_ci_high`                  | The 95 % Wilson score interval of each share                                                                                                                                         |
| `shown`                                  | `false` while fewer than 5 acks carry a kind. The six share fields are then `null`                                                                                                   |

`untyped` and the three kinds add up to `acked`. The shares are taken over the typed acks only,
never over `findings_total`. [LIMITATIONS.md](LIMITATIONS.md#what-the-detector-precision-claims)
says what they can and cannot be read as.

## Recap

`GET /api/recap` answers a review recap of one period: the findings worth a look first, what
moved since the period before, what the teams did about them, and the carbon attributed to
the avoidable I/O in proportion to its count. It is computed from the same reads as
`/api/findings`, so the scope, the filters, access control and the detection volume are the
ones of that list. It is never open: under `Hub:Auth` it needs a session or a token, and a
caller with `findings.read` nowhere gets the `403` the findings list gives.

It is computed while the request waits, and so are `GET /api/recap/filters` and
`POST /api/recap/reports`. At most four of these three run at once, two of them for one signed-in
caller: one more is a `503` with `Retry-After: 1` and the code `recap_busy`.

| Parameter                   | Default           | Does                                                             |
|-----------------------------|-------------------|------------------------------------------------------------------|
| `period`                    | `week`            | `day`, `week` (ISO, Monday to Sunday, UTC) or `month` (calendar) |
| `at`                        | today, UTC        | Any day of the period, `yyyy-MM-dd`, from 1900 to today, else a `400` |
| `view`                      | `tech`            | `tech` (Engineering) or `pilotage` (Management)                  |
| `environment`, `source_id`  | the whole fleet   | As on `/api/findings`                                            |
| `service`, `grouping`       | none              | One value as on `/api/findings`, or the key repeated for several |
| `moves`                     | cut at 50         | `all` lists every move the Hub keeps of each group               |

`service=a&service=b` keeps the findings of `a` or `b`, and a service and a grouping together keep
the findings that match both. A value that is blank is ignored, as it is on `/api/findings`. A list
holds at most 50 values of 256 characters, with no control character, a single value included: more
is a `400` with the code `invalid_recap_query`. A repeated parameter other than `service` and
`grouping`, a value the list does not know or invalid UTF-8 is a `400` too. The same values in
another order, or repeated, are the same recap. The full 50 by 256 cannot be sent on a `GET`: that
is 12,800 characters before any percent-encoding, and Kestrel stops a request line at 8 KB with a
`414` before the Hub reads it. A query carries fewer, and only a body, `POST /api/recap/reports`,
reaches the cap.

The answer is a snapshot, `schema_version` `1`, with `view`, `generated_at_ms`, `period` and
`previous` (each `kind`, `from`, `to`, `in_progress`, `incomplete[]`, `notes[]`,
`sampling_rate`, `truncated_to_days`), `filters`, `comparison_exact`, `tiles`,
`priorities[]`, `more_priorities`, `movements`, `nothing_moved`, `sources_without_volume[]`,
`truncated`, `late_sources[]`, `incidents` and `trend_rule` (`"rate"` when the trends are the rate
test, absent from a report frozen before it).

- **Filters.** `filters` echoes the request: `environment`, `source_id`, `service`, `grouping` and
  `service_label`. With one service, `service` is that string, as it always was, and likewise
  `grouping`. With several, `service` is `null` and `services[]` lists them, sorted and without
  repeats, and likewise `grouping` and `groupings[]`. The two list keys are absent, not `null`,
  while one value or none is chosen, so a script that reads `filters` and a report stored before
  the lists read exactly as they did. A subscription's frozen report also carries
  `excluded_services[]`, sorted, the services its `ExcludedServices` leaves out, absent when none is.
- **Comparing.** A trend compares detections, never the avoidable I/O, which the tiles and the
  ranking still show as context. The detections are a rate over an exposure: the traces the
  finding's service appeared in, at its sources and on the same days (`exposure: "service"`).
  Failing that, the exposure is all the traces analyzed (`exposure: "total"`), and failing that,
  the sources covered on each closed day (`exposure: "days"`, `normalized: false`). With traffic,
  a period in progress counts today on one side and as many first days of the previous period on
  the other, so a partial day is set against a rate, not read as a drop. Without traffic, it
  compares its closed days, `FromDay` to yesterday, against the same number of first days of the
  previous period, reported in `previous.truncated_to_days`. A ledger day that sent detections to
  its overflow is left out of every trend, counts and exposure alike. On the first day of a period
  every trend is `unknown`, the `new`, `gone`, `up` and `down` lists are empty, the previous
  period is not read and `truncated_to_days` is `0`. The tiles and the ranking keep today's
  partial volume and are labelled in progress by `period.in_progress`; the I/O tile adds a line
  with `closed_avoidable_io_ops`, the volume of the closed days it can be compared with.
- **Ranking.** Unacknowledged findings only. First those with avoidable I/O on the period,
  by that volume, then the others by severity (critical, warning, info); ties go to the
  finding detected more often, then to the signature. `rank` starts at `1`. The `tech` view
  lists the ranked findings up to the cap below, `pilotage` the first five; `more_priorities`
  counts the rest in either view.
- **Trends.** Each ranked finding is `new` (absent from the previous period), `up`, `down`,
  `flat`, `not_enough_data`, `not_comparable` or `unknown`. Given the detections of both
  periods, the current count is binomial, and the Hub runs the exact conditional test
  (Przyborowski & Wilenski 1940): the central p-value, and the Clopper-Pearson interval mapped
  back to a rate ratio, at 95 % (Fay 2010). The finding reads `up` when the whole interval lies
  above 1, `down` when it lies below 1, and `flat` otherwise. Under a floor of detections the
  test could never reach 5 %, and the finding reads `not_enough_data`: the floor is the smallest
  total `n` with `max(θ, 1 − θ)^n` under 2.5 %, `θ` being the current period's share of the
  exposure, so 6 at equal exposures. Days more scattered than a Poisson count widen the interval
  on the log scale by `√φ`, `φ` being the Pearson chi-square of the daily counts against each
  period's own rate, per degree of freedom, never below 1. A finding reads `not_comparable` when
  its own detector's threshold changed over the days compared: `n_plus_one_threshold` or
  `n_plus_one_window_ms` for `n_plus_one_*`, the slow, fanout, chatty, pool or serialized
  threshold for the matching type, none for `redundant_*`. One with no detection on either side,
  or without an exposure the data can give, reads `unknown`, never `up` or `down`. `rate_ratio`,
  `ci_low`, `ci_high`, `p_value`, `normalized` and `exposure` carry the test for `up`, `down`,
  `flat` and `not_enough_data`, and are absent otherwise. `rate_ratio` is absent when nothing was
  detected before, and `ci_high` when the interval has no upper end. `p_value` is the exact
  p-value, not adjusted by `φ`. `change` is `rate_ratio − 1`. The `pilotage` view and its webhook
  omit the six test keys; `trend` and `change` stay.
- **Movements.** `new`, `up` and `down` follow the trends, in ranking order. `gone` lists the
  unacknowledged findings of the previous period that the current period does not hold at
  all, an acknowledged finding not being gone, in their previous ranking, with the trend
  `gone` and no change; `gone_with_confirmed_action`
  counts those whose fix was confirmed. `came_back` and `done_still_detected` list the
  findings of the period whose `done` action came back or was contradicted.
  `nothing_moved` is true when none of those lists holds anything and no finding of ranks 1
  to 10 went `up` or `down`. Each of the six lists stops at its first 50, and
  `movements.counts` (`new`, `gone`, `up`, `down`, `came_back`, `done_still_detected`)
  gives its whole length; `moves=all` lifts the cut. A frozen report and its webhook keep
  every move the Hub keeps, and carry `counts` only when a list passed the cap below.
- **Incomplete and notes.** `incomplete` names what forbids an exact comparison:
  `uncovered_days`, `open_day` (a past day not sealed), `restart` (a daemon restart
  interrupted its counts) and `overflow`. `notes` names what is worth a line and leaves the
  comparison standing: `sampling` (with `sampling_rate`, the lowest over the period), `shed`,
  `ingest_rejected` and `multi_instance`. `comparison_exact` is true when neither period is
  incomplete. Today alone never makes a period incomplete.
- **Sources without volume.** `sources_without_volume` names the sources holding a finding of
  either period and no detection ledger (a daemon that predates the ledger, or one that
  sends no day). Their findings are ranked by severity and carry `volume_known: false`.
- **Late sources.** `late_sources` names the sources whose daemon recorded nothing until after
  the period ended: a daemon added later, or one stopped for the whole period. They are left out
  of both periods rather than read as uncovered. A source that started during the period stays,
  and leaves the period before uncovered. Absent from a report frozen before the field existed.
- **Tiles.** `avoidable_io_ops` is the sum over the ranked findings, `null` when none has a
  known volume, next to `previous_avoidable_io_ops`, `null` when the previous period was
  not read. `closed_avoidable_io_ops` is the same sum over the closed days alone, the days
  `previous_avoidable_io_ops` is cut to. It is present only on a period in progress past its
  first day, and absent when none of those findings has a known volume or from a report frozen
  before it. `active_findings` counts the ranked findings, `acked_findings` the
  acknowledged ones of the period, and `actions` counts the actions of the period's
  findings by status (`todo`, `in_progress`, `done`) and, among the `done` ones, the
  confirmations `confirmed`, `contradicted` and `came_back`.
- **Carbon.** `co2_grams` is context, never a sort key: an estimate, rounded to one
  significant figure, of the extra I/O priced at each day's own grams per avoidable I/O, as the
  engine sent them with its ledger days. It is a partial minimum when some sources send
  no coefficient: `co2_sources_without_coefficient` counts them, `co2_days_without_coefficient`
  the distinct days of the period they leave unpriced (absent on a report frozen before 0.21.0),
  and the figure is never extrapolated. A day of the period is priced whatever its coverage: a
  gap, a restart or an overflow leaves its detections counted, and only a missing coefficient
  leaves them out. A period in progress covers the days up to today. With none, `co2_grams` is `null` and `co2_missing_reason` is
  `no_coefficient`, or `no_avoidable_io` when there is nothing to price. A priority carries
  its own `co2_grams` and `co2_partial`.
  `co2_low_grams` and `co2_high_grams` give the range, each bound rounded to one significant
  figure, over the same priced days as `co2_grams`: a partial figure keeps a partial range. They
  are present only when every priced day carries both bounds (perf-sentinel 0.51.0 and later).
  `co2_basis` is `proxy` when every priced day comes from the uncalibrated I/O proxy, whose
  uncertainty is ×/÷10, `mixed` when the days combine energy models, and `null` otherwise or
  when unknown. `co2_trend` compares the range of the closed days with the previous period's,
  each bound rounded as the tile rounds it: `up` when the low bound lies above the previous
  high bound, `down` when the high bound lies under the previous low bound, `flat` when the two
  ranges overlap. `co2_change` is the relative change of the unrounded central totals. Both are
  `null` unless both totals are whole and carry a range: when either period has a source
  without a coefficient, or a priced day without bounds. `previous_co2_low_grams`
  and `previous_co2_high_grams` give the previous period's range. All seven are absent from a
  report frozen before them.
- **Actions and confirmation.** A priority carries its `action` (status, owner, `owner_display`,
  times and, in `tech`, the `events`). A `done` action is judged on the days after the one it was
  marked done, against the 7 days before that one. `contradicted` means it is detected after the
  done day before any clean sealed day, `came_back` that it is detected after one. With no
  detection since, the detections of the days sealed at a reachable source of the finding in the
  7 days before are compared with the sealed days after, as a rate ratio over the traces the
  finding's service appeared in, else over the traces analyzed, else over the sealed sources: the
  first one every compared day knows, the order a trend follows. The service's traffic is unknown
  on a day it has no count of its own beside an `_other` bucket and once the Hub no longer holds the
  finding, the total on a day
  without a trace count. When that traffic is zero on either side, the action reads `awaiting`, and
  so it does when the threshold of the finding's detector differs between the compared days. `confirmed`
  needs the upper end of the ratio's 95 % interval below 1. `awaiting` covers the rest: no
  sealed day in the 7 days before the action, none after it yet, or not enough evidence yet. A
  source that is unreachable never confirms. `rate_tested: true` marks a confirmation from this
  test; it is absent from a report frozen before it, whose `confirmed` meant one clean sealed day
  and which keeps that label. The judgment stays within the filters of the request. With
  `Hub:Jira`, an action that follows a ticket also carries `jira`, the ticket as last read (see
  [The Jira link](#the-jira-link)), and its days count from the done day plus `Hub:Jira:GraceDays`,
  over its own signature and its members'. A finding that is a member shows that action, with
  `member: true`, and the screen offers no control of it on that row: the finding follows its twin's
  action, whose ticket it shows when there is one. With `Hub:Jira`, the `tech` views add
  `member_of: {finding_type, reason}` to that action, the finding type of the action it follows and
  `twin` or `lineage`, so the row says which finding it follows without naming its signature. `pilotage`
  and the frozen management view leave it out.
- **Labels.** A priority and every movement item carry `label`, the business name someone gave
  to the endpoint they come from (see [Endpoint labels](#endpoint-labels)), or `null`, and
  `service_label`, the business name of their service, or `null`. Both keys are always there,
  in every view, and `service` stays beside `service_label`, so a receiver can still group by
  the technical service. `filters.service_label` is the name of the service filter, or `null`,
  and `null` too when the caller reads no finding of that service in either period: a typed
  filter never reveals the name of a service outside the caller's scope. It is `null` as well
  when several services are chosen, since a name belongs to one service.
- **Two views.** `pilotage` is the `tech` snapshot with `view: "pilotage"`, the top five
  priorities, a fixed plain-language sentence per finding type in `plain`, and none of the
  technical keys: `signature`, `template`, `suggestion`, `suggested_fix`, `code_location`,
  `confidence`, the trend test's `rate_ratio`, `ci_low`, `ci_high`, `p_value`, `normalized` and
  `exposure`, and the action `events` are absent, not `null`. The action's `rate_tested` stays, in the webhook too, since
  a frozen management report needs it to word its confirmation. So does `trend_rule: "rate"`, which
  both views carry at the top of the snapshot when the trends are the rate test: a frozen report
  without it predates that test and keeps the period and priorities help and the hint it had then. So is `endpoint`, except on a
  priority or a movement item whose `label` is `null`: two rows of the same type stay apart
  by the one technical value left. A frozen report and a recap webhook drop `endpoint` on those
  rows too (see [Recap reports](#recap-reports)).
- **Incidents.** `incidents` counts the period's incidents once each across sources, with
  `count`, `previous_count` (the previous period cut to the same length, as the tiles are),
  `by_kind` (`oom_kill`, `memory_saturation`, `restart`, `deploy`, `other`) and `suspects`: the
  signatures linked `strong`, then `medium`, to those incidents, the most often first. A suspect
  carries `rank`, `signature` (absent in the `pilotage` view), `finding_type`, `service`, `endpoint`, `strong` and `medium` (the
  numbers of incidents), `strong_by_kind`, and `latest_incident_id` with `latest_source_id`, the
  most recent incident it was linked to. The `tech` view keeps the 10 first suspects, `pilotage`
  the 3 first, `more_suspects` counting the rest; a frozen report and a recap webhook drop
  `endpoint` there too. The key is absent on a report frozen before it existed. A `grouping`
  filter keeps the incidents whose alert carried that namespace: an incident has no grouping
  value of its own, so on daemons whose first `grouping_attributes` is not
  `k8s.namespace.name` a grouped recap counts no incident. A link is a suspicion to check,
  never a proven cause.
- **Cap.** `priorities` and each movement list keep their 5,000 first, in ranking order; the
  tiles still count every finding read, `more_priorities` the priorities past the cap and
  `movements.counts` each list's whole length. A read of more than 50,000 findings keeps the first
  50,000 and sets `truncated: true`; narrow the request with a filter.

### Recap filters

`GET /api/recap/filters` lists the names a reader may filter the recap on, for one period. It takes
`period`, `at`, `environment` and `source_id` as `GET /api/recap` does, with the same `400`, and it
is never open: a caller with `findings.read` nowhere gets the same `403`. A `service` or a `grouping`
in the query does not narrow the list, so a choice already made leaves it whole. It is still checked
against the caps above, since a value past them is a `400` here as on `GET /api/recap`.

```json
{"services":["cart","checkout"],"groupings":["shop-eu","shop-us"]}
```

- **Names.** Those of the finding copies present in the period, acknowledged ones included, each list
  sorted by name. A copy absent from the period offers nothing, even when another copy of the same
  finding is present. A copy that is present offers no namespace it was last seen in before the period.
  A name the recap would refuse is left out: blank, over 256 characters or with a control character.
- **No count.** A name carries no volume. Adding up a service's avoidable I/O takes the findings read
  of the recap, which takes seconds under a narrowed scope, and a namespace could not carry one anyway:
  volumes are stored per finding, and a finding seen in two namespaces would count whole in both.
- **Scope.** No name outside the caller's `findings.read` scope, see
  [ACCESS-CONTROL.md](ACCESS-CONTROL.md#projects).

### Recap jobs

On a large database the recap takes minutes, longer than a browser should hold one request open.
The launcher asks the Hub to compute it as a job instead, follows its progress, then reads the
result. `GET /api/recap` stays as it is for scripts and CI. Every route below is never open, as
`GET /api/recap` is, and refuses a caller with `findings.read` nowhere with the same `403`.

| Route                                          | Does                                                                                     |
|------------------------------------------------|------------------------------------------------------------------------------------------|
| `POST /api/recap/jobs?{query}[&refresh=true]`  | Starts the job for the query, or joins the one running or kept for it. `202` and the job |
| `GET /api/recap/jobs/{id}`                     | The job: status, stages and progress                                                     |
| `GET /api/recap/jobs/{id}/result?view=&moves=` | The recap, as `GET /api/recap` answers it in that view and with that cut                 |
| `DELETE /api/recap/jobs/{id}`                  | Lets go of the job for the caller, `204`: a running one stops once nobody who started or joined it follows it |

The query is the one of `GET /api/recap`, `view` and `moves` aside: one job computes the whole
recap, and each view and cut is read from it. The same services and groupings in another order
or repeated join the same job. `POST` and `DELETE` are refused from another site
(`403`) and without a JSON content type (`415`), as an acknowledgment is.

- **The job.** `status` is `running`, `succeeded`, `failed` (with `error_code`) or `cancelled`.
  `stages` lists the ten steps of a computation in order, `findings_period`, `findings_open`,
  `findings_closed`, `findings_previous`, `coverage`, `carbon`, `actions`, `labels`, `incidents`
  and `assemble`, each `pending`, `running`, `done` (with `ms`) or `skipped` when that day has nothing
  to read for it, and `stage` names the one running. `progress`, from `0` to `1`, is the share of
  the expected work behind the job: each stage weighs what it took on average in the Hub's past
  computations, the findings reads most until there is one. It moves when a stage ends, never
  inside one, and is `1` once the job succeeded. `elapsed_ms` is how long it has run, or ran, on
  the Hub's own clock, so a client whose clock differs can still count from it.
- **Reuse.** A finished recap is kept for its audience and query: 24 hours for a closed period, 10
  minutes for one in progress or with a day still being counted (`open_day`), until
  `expires_at_ms`. Meanwhile a `POST` for the same query answers the same job, already
  `succeeded`, so another view, the whole list of a group or a return to the screen computes
  nothing, as long as nothing the recap reads besides the findings has been written since it
  started: an action, an endpoint or service name, or a change in a source's acknowledgments,
  from any screen, the IDE or the API, makes the next `POST` compute again. A running job is not
  joined either then, since it may have read before the write. `refresh=true` always computes it again, even over a job still running,
  which may have read before the write that asked for it: the launcher sends it after a write from
  the recap screen or on Recompute. The job it replaces still answers by its id to whoever follows
  it, and no request joins it any more. A job is in memory only: a restart forgets it.
- **Audience.** A caller whose `findings.read` scope is narrowed reads only the jobs they started.
  Callers with a whole scope who see the same sources share their jobs. Any other caller reads a
  job as unknown, `404`, the same answer as an id the Hub never gave.
- **Bounds.** The Hub runs 2 jobs at once, and a signed-in caller follows at most one running job
  they started or joined: a `POST` that would start another is a `503` with `Retry-After: 5` and
  the code `recap_busy`, until they let it go or stop reading it, whichever of their screens
  follows it. A follow counts for 30 seconds
  after the caller last read the job with `GET /api/recap/jobs/{id}`, so a tab closed or reloaded
  without letting go stops holding its caller then, while the job runs on to its end. A refresh moves the caller's follow from the job it
  replaces, as a signed-in caller's `POST` over a running job a write made stale does, so it never finds
  them busy with that one. A caller with no identity, on a Hub without
  sign-in, is held by the 2 alone. It holds 32 jobs in all, and drops the oldest finished one past
  that. A failed job stays readable for a minute. A job let go reads as unknown at once, yet holds
  its place among the 2 until its computation stops; a finished one stays kept.
- **Letting go.** A client names its screen in the `X-Recap-Screen` header, a token of up to 64
  letters, digits or dashes the launcher draws once per page load, on `POST`, `GET` and `DELETE`. A
  screen follows a job once, however often it joins it, and a `DELETE` ends that screen's follow
  alone: two tabs of one person, or two people on a Hub without sign-in, follow a job apart. A
  client that names no screen follows once per signed-in caller, and once per start or join without
  an identity. A follower that does not follow the job changes nothing, so nobody stops a
  computation another screen waits on. A running job stops when its last follower lets it go.
- **Result.** `GET …/result` while the job runs is a `409` with the code `recap_not_ready`, and for
  a job that failed or stopped with the Hub a `409` with the code `recap_failed`: it will never come,
  start the job again. Leaving the screen does not stop a job: the launcher lets go only of one whose
  filters it changed or that a refresh replaced.

### Recap webhooks

Each webhook named by a subscription, declared in `Hub:Recaps:Webhooks`, receives a `POST` with a JSON
body when the subscription's report of a closed period is frozen. A period in which nothing moved is
archived and sent nowhere. The body carries the management view only: the `recap` object is the
`pilotage` snapshot described above, so it holds none of the engineering keys, and no `endpoint` at
all: a row that has no label keeps its `null` `label` and its `service`, nothing more. An action has
a `null` `owner` and carries the owner's name only, in `owner_display`, as the attached page shows it:
no e-mail or account reaches a receiver. An action that follows a Jira ticket carries `jira` as
`{"issue_key": "OPS-12", "category": "indeterminate"}` and nothing more: the key names a project and a
number a reader finds in their own Jira, with neither the Jira site, the ticket's page, its link state
nor the person Jira assigned it to. The engineering view reaches a receiver as a link, never as
content. The `plain` sentences of `recap` are in the subscription's `Language`. Every key and every
other value is the same in both languages.

```json
{"event":"recap","report_id":"…","subscription":"weekly-shop",
 "period":{"kind":"week","from":"2026-10-19","to":"2026-10-25"},"complete":true,
 "pilotage_url":"https://hub.example/recaps/<id>/pilotage.html","tech_url":null,
 "recap":{"schema_version":1,"view":"pilotage"}}
```

`pilotage_url` and `tech_url` name the frozen page when the report holds that view and
`Hub:Recaps:PublicUrl` (or `Hub:Disclosures:PublicUrl` when unset) is set, and are `null`
otherwise. `recap` is shortened above. The signature headers, the retries and the 8 attempts are those of
[disclosure webhooks](#webhooks): `X-PerfSentinel-Timestamp`, `X-PerfSentinel-Signature` under the
webhook's `Secret`, no redirect followed, a `2xx` settles a delivery, anything else is tried again
after 30 seconds then a doubling wait capped at one hour. A recap webhook with `IncludeShareLink`
set is rejected at startup. `Confidentiality` (which must stay `public`) and `ShareLinkDays` (1 to 30)
are validated but unused here.

Deliveries run every 15 seconds from the `recap_deliveries` table, so a restart resumes them. A
subscription with `DeliverAt` holds its deliveries until that time, see
[CONFIGURATION.md](CONFIGURATION.md#recap-reports). A
delivery to a webhook no longer configured, or whose report was purged meanwhile, fails without a
request. So does one, webhook or e-mail, whose target the report's subscription no longer lists in
the configuration in force when it is sent: taking an address or a webhook off a subscription
stops the deliveries still queued for it at the next restart.

## Recap reports

A recap report is the recap of one closed period, frozen: the tech snapshot exactly as it was computed,
stored once, with the deliveries that carried it out. A subscription in `Hub:Recaps:Subscriptions`
produces one per cadence and period; a caller can also ask for one. Reading a report never recomputes
it, so a link keeps showing what the team was told on the day.

| Route                                   | Does                                                                    |
|-----------------------------------------|-------------------------------------------------------------------------|
| `GET /api/recap/reports`                | The newest 200 reports, without snapshots, each with its deliveries     |
| `POST /api/recap/reports`               | Generates a report on demand, `201` with the same item                  |
| `GET /api/recap/reports/{id}`           | `{"report": …, "snapshot": …}`, the snapshot served as it was stored    |
| `GET /recaps/{id}/{view}.html`          | The frozen page of one view, `pilotage` or `tech`                       |

A report item holds `id` (32 lowercase hex), `subscription` (`null` for an on-demand report),
`period` (`kind`, `from`, `to`), `views[]`, `complete` (no `incomplete` reason in the snapshot),
`nothing_moved`, `created_by` (`null` for a subscription report), `generated_at_ms`, `language` (`en` or
`fr`, the subscription's `Language` or the `lang` it was generated with) and `deliveries[]`: `channel`
(`webhook` or `email`), `target`, `state` (`pending`, `delivered` or
`failed`), `attempts`, `last_attempt_ms`, `next_attempt_ms` and `last_status`. The HTML page lives
outside `/api`, so a browser that follows a mailed link and holds no session is sent to sign in.

**On demand.** The body is a JSON object, at most 32 KiB, with the same-origin rule and the
JSON content type of the other writes:

| Field                       | Does                                                                                   |
|-----------------------------|----------------------------------------------------------------------------------------|
| `period`                    | Required: `day`, `week` or `month`                                                     |
| `at`                        | Any day of the period, `yyyy-MM-dd`, from 1900; default: the last closed period        |
| `environment`, `source_id`  | As on `/api/recap`; an unknown one is `400 Unknown environment or source_id.`          |
| `service`, `grouping`       | One value, a string, as on `/api/recap`                                                |
| `services`, `groupings`     | Several values, an array of strings, at most 50                                        |
| `lang`                      | `en` (default) or `fr`, the language of the report's pages; else `400 lang must be en or fr.` |

Each string is 1 to 256 characters with no control character. Give a filter in one form or the
other: `service` beside `services`, or `grouping` beside `groupings`, is a `400`, and so is an
array that holds anything but strings or more than 50 of them. Absent and `null` mean no filter.
The report's `filters` then read as `GET /api/recap` echoes them. A period that has not ended before
today is `400 A report covers a closed period; pick a date in an earlier one.` The report is built
from the copies the caller reads under `findings.read`, as `GET /api/recap` is, stored in the
caller's name with both views and no delivery. A caller the Hub cannot name gets `403`, a
cross-site request `403`, a wrong content type `415`, a body over 32 KiB `413`. A creator keeps at
most 20 on-demand reports: generating one more removes their oldest, and each is purged
`Hub:Recaps:OnDemandRetention` (30 days by default) after it was generated. While every
place of the recap computations is taken, the request is the `503` described under [Recap](#recap).

**Who reads what.** A holder of `recaps.read` reads every report. Anyone else with `findings.read`
reads the reports they generated, matched on the account's immutable subject
(`Hub:Auth:SubjectClaim`), never on the name shown in `created_by`, and nothing else; a caller
without a subject owns none, and a subscription report has no creator, so no one matches it. A report the caller may not read
answers the `404` an unknown id gets, with the same body, on the three routes that name one; the
list answers `403 {"detail":"You may not read recap reports."}` to a caller holding neither
permission, and only the caller's own reports otherwise.

**The page.** `Content-Type: text/html; charset=utf-8`,
`Content-Disposition: inline; filename="perf-sentinel-recap-<from>-<view>.html"`,
`Cache-Control: no-store`, `X-Content-Type-Options: nosniff` and a `Content-Security-Policy` that
allows nothing but the two inline scripts of the page, by hash. The page is in the report's `language`.
`?lang=en` or `?lang=fr` renders it in the other one instead, since the text is written when the page is
served, and any other value is ignored. `pilotage` is the management
projection of the stored snapshot, made when the page is served, with two cuts the live screen does
not make. A row with no label shows no endpoint: its title reads "An unnamed step in" and the
service, with "Name it in the Hub to see it here." under it. Wherever a management row names its
service, it uses the service's business name when someone gave one (`An unnamed step in Payment`,
`in Payment`, and `Scope: Payment` for a service filter). An action owner is the name a person reads
(`Alice Martin` for `alice.martin@acme.com` or `Alice.Martin@Acme.com`, `Alice` for
`Alice <alice@acme.com>`), and the identity behind it (an e-mail, a `local:` name, a subject) is in
neither the text, a `title` nor the data island. An owner that leaves no name once the e-mail is
gone shows no owner. Neither page has a Jira ticket's assignee as an identity. `pilotage` reduces
`jira` to `issue_key` and `category`, as the webhook does, and says it as text beside the action, with
no link: `Tracked in Jira: OPS-12, in progress`. `tech` keeps the ticket's `issue_key`, `url`, `state`
and `category`, with the assignee as the name a person reads, the way an owner reads in `pilotage`.
The `tech` page keeps an owner's identity on hover. An id that is not 32 lowercase
hex, an unknown id and a view the report does not hold are all `404`. Reports are purged after
`Hub:Recaps:Retention`.

## Share cards

A share card is an image (PNG, SVG or JPEG XL) or a PDF of a closed period's results that the
engine draws and signs, for a reader outside the Hub to check. This section starts with the signing key; see
[OPERATIONS.md](OPERATIONS.md#share-card-keys) for where it lives and how to publish it. The routes
exist only while `Hub:Cards:Organisation` is set: otherwise every one answers `404`.

| Route                            | Does                                                                 |
|----------------------------------|----------------------------------------------------------------------|
| `GET /api/cards/keys`            | Every signing key, oldest first, and the lines to publish            |
| `POST /api/cards/keys/rotate`    | Retires the current key and has the engine make a new one            |
| `POST /api/cards/keys/revoke`    | Revokes a key from the first day it may have leaked                  |

The three routes answer the same object:

```json
{"record_name": "_perf-sentinel.example.com",
 "keys": [{"fingerprint": "ps1:…", "public_key": "…", "from": "2026-10-30", "to": null,
           "revoked": null, "current": true, "dns": "v=ps1; k=ps1:…; from=2026-10-30"}],
 "well_known": "{\n  \"keys\": [\n …"}
```

`from` is the UTC day the key was made, `to` the day it was retired (`null` while current),
`revoked` the day given at revocation. `dns` is the TXT record of that key under `record_name`,
which is `null` when `Hub:Cards:Domain` is not set. `well_known` is the whole
`/.well-known/perf-sentinel-key` file, indented with `\n` line ends, to serve as it is. Reading the
keys never makes one: an empty `keys` says the first card makes it.

`POST /api/cards/keys/revoke` takes `{"fingerprint": "ps1:…", "revoked": "yyyy-MM-dd"}`, at most
1 KiB. `revoked` has no default: give the first day the key may have leaked, published with the
key as `revoked`. Every card the key signed then reads as revoked, whatever its day. Missing or
not a `yyyy-MM-dd` day, it is
`400 Give the first day the key may have leaked.`; a day before the key was made or after today
(UTC) is `400 The revocation date must lie between the key's creation and today.`; an unknown
fingerprint is `404`. A retired key can be revoked, and keeps its `to`.

The Hub judges a request in this order: cards off `404`; a caller the Hub cannot name `403`; on
the two `POST`s, the same-origin rule and the JSON content type of the other writes (`403`,
`415`); a caller without `access.admin` `403 You may not manage the card signing key.`. A rotation
with an engine that has no `card` subcommand is `503 This Hub's engine cannot make cards yet.`, and
one whose engine answers out of contract or past 30 seconds is `502`. A rotation shares the card
renders' limit and may answer the busy `503` described under [Making a card](#making-a-card).

### Making a card

| Route                            | Does                                                                 |
|----------------------------------|----------------------------------------------------------------------|
| `GET /api/cards/options`         | What the screen shows before anyone signs: the period's refusal, the signed scope, the fixes |
| `POST /api/cards/render`         | Computes the figures, has the engine sign and draw the card, answers the file |
| `POST /api/cards/attachment`     | Renders the card as a PNG and checks its DNS attachment              |

**Options.** The query takes `period` (required: `week`, `month`, `quarter`, `semester` or `year`),
`at` (any day of the period, `yyyy-MM-dd`, default the last closed period), `environment` and
`source_id`. A period still running is read, not refused: the answer carries its refusal so the
screen says why before anyone asks for a card. An invalid query is `400`. The answer:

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

`refusal` is the period's own reason (below) and `refusal_text` its sentence, the one a render
would answer. `sources` is the signed scope: the sources asked for that recorded something in the
period. `previous_complete` is `false` when a collective card leaves out its comparison with the
period before, and `previous_whole` says why: `false` when that period is not whole, `true` when one
of its fixes was marked done before the Hub kept fix details. `confirmed_fixes_count` is the
number a collective card counts. `fixes` are the confirmed fixes a story can tell, those whose names
the card can print, with the endpoint's label when one is set. `equivalence_country` is the Hub's default country, `Hub:Cards:Country` or `fr`, the one the screen starts from.

**Render and attachment.** The body is a JSON object, at most 4 KiB, with the same-origin rule and
the JSON content type of the other writes:

| Field                       | Does                                                                                   |
|-----------------------------|----------------------------------------------------------------------------------------|
| `angle`                     | Required: `story`, `curve` or `collective`                                             |
| `period`                    | Required: `week`, `month`, `quarter`, `semester` or `year`                             |
| `at`                        | Any day of the period, `yyyy-MM-dd`, from 1900; default: the last closed period        |
| `environment`, `source_id`  | The scope; an unknown one is `400 Unknown environment or source_id.`                   |
| `signature`                 | Story only: the fix to tell; default the fix with the largest volume before            |
| `title`, `team`             | Free text, 1 to 48 characters                                                          |
| `label`                     | Story only, free text, 1 to 80 characters                                              |
| `lang`                      | `en` (default) or `fr`                                                                 |
| `equivalence_country`       | `fr`, `gb` or `us`, the country of the card's equivalence; default `Hub:Cards:Country`, else `fr`. Else `400 equivalence_country must be fr, gb or us.` |
| `format`                    | `png` (default), `svg`, `jxl` or `pdf` (the carousel); the attachment check always renders a PNG |

Free fields are trimmed, and a blank one is left out. One longer than its bound, or holding a
control or format character (a direction override, a zero-width space), is `400`. One holding
`{"content_sig":"`, the text the card file keeps for its signature, is
`400 <name> cannot contain {"content_sig":", the text the card file keeps for its signature.`, the
same rule the service, endpoint, environment and source names follow. Any other key,
`figures`, `org`, `scope` or `generated_at_ms` for instance, is
`400 Only angle, period, at, environment, source_id, signature, title, team, label, lang, equivalence_country and format may be sent: the figures come from the Hub.`
A period that has not ended before today is `400 A card covers a closed period. Pick an earlier one.`,
`signature` or `label` on another angle `400 signature and label belong to a story card.`

**Refusals.** A card the figures cannot support is `422` with a sentence as `detail`, the same one
the options carry as `refusal_text`. The reasons: `open_period`, `uncovered_days`, `open_day`,
`overflow` (the period is not whole), `previous_uncovered_days`, `previous_open_day`,
`previous_overflow` (a curve whose period before is not whole), `no_confirmed_fix`, `unknown_fix`,
`unprintable_fix` (a story whose service or endpoint name the card cannot print), `no_total_io`
(no total activity to draw the curve from), `curve_needs_whole_sources` (the caller reads only
part of a source), `unprintable_scope` (a source or environment name the card cannot print),
`scope_too_long` (the environment and source names, joined with `", "`, take more than 120
characters, the engine's bound on the scope line) and `unkept_fixes` (a collective whose period
holds a fix marked done before the Hub kept fix details, which its count would leave out).
The engine can still refuse what the Hub sent:

| Engine reason                                 | Answer                                                                                                                        |
|-----------------------------------------------|-------------------------------------------------------------------------------------------------------------------------------|
| `unsupported_characters` on a free field      | `422 The card's font cannot draw a character of this field. Remove it, or write it another way.` with `"field": "title"`, `"team"` or `"label"` |
| `unsupported_characters` on the organisation  | `422 The card's font cannot draw a character of the organisation's name. Ask an administrator to change Hub:Cards:Organisation.` |
| `compact_too_large`                           | `422 The card's QR code cannot hold this organisation's domain. Ask an administrator for a shorter Hub:Cards:Domain.`        |
| `unsupported_language`                        | `422 This Hub's engine cannot print cards in this language yet.`                                                              |
| anything else, a line out of contract, 45 s   | `502 The engine could not render this card.`                                                                                  |

**The file.** `200` with `Content-Type: image/png`, `image/svg+xml`, `image/jxl` or `application/pdf`,
`Content-Disposition: attachment; filename=perf-sentinel-card-<kind>-<from>.<format>`,
`Cache-Control: no-store` and `X-Content-Type-Options: nosniff`. An SVG also carries
`Content-Security-Policy: default-src 'none'; sandbox`, so opened straight from its URL it runs no
script and fetches nothing. The first card makes the signing
key. The Hub writes `card.json` and a copy of the private key in a private temporary directory,
deleted afterwards, and the key never appears on a command line.

**Attachment.** `409 Set Hub:Cards:Domain to check an attachment.` without a domain. Otherwise the
Hub renders the card as a PNG and runs `verify-card --online`, which reads the TXT record through
`cloudflare-dns.com` and `https://<domain>/.well-known/perf-sentinel-key`. The answer is the
engine's verdict, the card's big figures as signed and what the check reached:

```json
{"integrity": "ok", "content": "intact", "level": 2, "domain": "acme.example", "key": "current",
 "reason": null,
 "figures": {"angle": "curve", "period": {"kind": "month", "from": "2026-09-01", "to": "2026-09-30"},
             "before_fix_period": null, "cited_ops": null, "cited_ms": null, "before_fix_ops": null,
             "threshold_ops": null, "threshold_ms": null, "last_waste_permille": 83,
             "previous_waste_permille": 200, "confirmed_fixes_count": null, "services_count": null},
 "contacted": ["cloudflare-dns.com", "acme.example"]}
```

`content` says whether the file is the one signed: `intact`, or `modified` with the reason
`content_modified` and `figures` null. `figures` carries the engine's names, exact, `null` where the
angle has none: `period`, `before_fix_period`, `cited_ops` or `cited_ms`, `before_fix_ops`,
`threshold_ops` or `threshold_ms`, `last_waste_permille`, `previous_waste_permille`,
`confirmed_fixes_count`, `services_count`. A verdict line out of contract (one of its keys missing,
a `content` other than `intact`, `modified` or `not_checked`, figures without their angle or
period), or none within 20 seconds, is `502`.

**Who may.** The Hub judges these three routes in this order: cards off `404`; a caller the Hub
cannot name `403 The Hub does not know who is asking, and a card is made in somebody's name.`; on
the two `POST`s, the same-origin rule and the JSON content type (`403`, `415`); no `cards.write`
anywhere `403 You may not create cards.`; no `findings.read` anywhere `403`; an engine without the
`card` subcommand
`503 This Hub's engine cannot render cards: it needs a perf-sentinel release with the card subcommand.`
Then the scope: the sources asked for that both permissions reach, or
`403 You may not create cards for these sources.` when none is left. A fix on a service the caller
cannot read is left out, and the curve, drawn from daemon-wide totals, keeps only the sources both
permissions hold whole.

**Busy.** At most `Hub:Cards:MaxConcurrentRenders` cards run the engine at once (default 2). Once
every check above has passed, a render, an attachment check or a key rotation that finds them all
running is
`503 Another card is being made. Try again in a few seconds.` with `Retry-After: 5`, never queued.
The engine-off `503` carries no `Retry-After`, which is how a client tells the two apart.

## Actions

An action says who works on a finding and where it stands. The Hub keeps it itself: nothing
is written at a daemon. It is global to the signature, as an ack is, so a finding seen at
two sources carries one action. Two routes write it, with a JSON body, and neither is ever
open: under `Hub:Auth` they need a session.

| Endpoint             | Body                                                            | Does                                  |
|----------------------|-----------------------------------------------------------------|---------------------------------------|
| `POST /api/actions`  | `{"signature":"…","take":true}` or `{"signature":"…","status":"…","owner":"…"}` | Declares the action on a finding      |
| `PATCH /api/actions` | `{"signature":"…","take":true}` or `{"signature":"…","status":"…","owner":"…"}` | Changes the status or the owner of it |

- `status` is `todo`, `in_progress` or `done`. Nothing defaults to `todo`.
- `owner` is a string of 1 to 256 characters with no control character. `null` on a `PATCH`
  clears it.
- `take: true` names the caller as owner. On a `POST` it stands for `status: "in_progress"`
  too; on a `PATCH` it takes the action over from whoever held it and keeps its status. It
  cannot be combined with `status` or `owner`.
- A `POST` needs `take: true` or a `status`, and an `owner` alone is not enough:
  `400 {"detail":"An action needs a status or take."}`. A `PATCH` needs a `status`, an
  `owner` or `take`. A `by` in the body is ignored: the Hub names the caller itself.
- Anyone who may write the action may change its owner: take it over, clear it, theirs or
  someone else's, or set it to another person. Each change is an event naming who made it.

The Hub judges a request in this order, and a request it refuses writes nothing.

1. **The caller.** As for an ack, the signed-in user, or the proxy header when
   `Hub:AckRelay:TrustIdentityHeader` is set. With nobody to name, a `403`.
2. **Where the request comes from.** The same `403` and `415` as an ack.
3. **The permission.** With access control on, a caller holding `actions.write` nowhere gets
   `403 {"detail":"You may not act on findings."}` before the body is read. A body over
   8 KiB is a `413`.
4. **The body.** One `400` per rule above, the signature held to the bounds of an ack's.
5. **The finding.** The Hub must hold it, and with access control on the caller must read a
   copy of it, otherwise `404 {"detail":"The Hub holds no such finding."}`, the very answer
   a finding the caller may not read gets. A readable one the caller may not write is a
   `403`, see [With access control](#with-access-control).
6. **The write.** A `POST` on a signature that has an action is a `409`, and a `PATCH` on one
   that has none a `404`. A write the store could not take in time is a `503` with
   `Retry-After: 1`.

A `POST` answers `201` and a `PATCH` `200` with the action as it now stands:

```json
{"signature": "n_plus_one_sql:order-svc:…", "status": "done", "owner": "ada@example.com",
 "owner_display": "Ada Lovelace", "created_by": "ada@example.com", "created_at_ms": 1760000000000,
 "updated_at_ms": 1760003600000, "done_at_ms": 1760003600000}
```

`owner_display` is the name the identity provider gave the caller who took the finding, or
`null`: a proxy-header or token caller has none, and an `owner` set from the body is typed by
hand, so it clears it. A status change or the same owner keeps it. Events carry it too. It is
shown, never judged. `done_at_ms` is stamped when the action enters `done` and cleared when it leaves it. Every
change of the status or the owner appends an event, with the status it left, the one it
reached, the owner, the caller and the time. The events are never rewritten, and neither the
action nor its events are purged with the finding: an action outlives the retention of the
finding it was declared on, so a recap can still tell whether the fix held. An action that
enters `done` also keeps the finding as it stood then, from the newest copy the caller reads,
for the share card. It is never served, survives the finding's purge and is dropped when the
action leaves `done`. A `PATCH` that
changes nothing appends nothing. Every refusal the Hub words itself carries
`{"detail":"…"}`.

### The Jira link

With `Hub:Jira` set, an action can follow a Jira ticket, see
[CONFIGURATION.md](CONFIGURATION.md#jira-link). Without it the routes below do not exist and
`/api/status` says nothing of Jira. `POST /api/actions` is unchanged and still files an action with
no ticket, but for a finding that is a member of another action (see `join` below), which has none of
its own: `409 action_exists`. `PATCH /api/actions` is unchanged too, except on an action that follows
a ticket or whose ticket is being created. Once the caller, the body and the finding are checked, so
that a `400` or a `404` comes first, that `PATCH` is `409` with the code `action_linked` and
`This action follows its Jira ticket; change it in Jira.`, since Jira carries its status, or
`409 jira_link_pending` while the ticket is being created.

**`GET /api/status`** gains `jira` and `email`:

```json
{"jira": {"enabled": true, "base_url": "https://example.atlassian.net/", "last_error": null,
          "last_success_at_ms": 1760003600000},
 "email": "ada@example.com"}
```

`base_url` is the site the ticket links open. `last_error` is the problem code of the failure that
stands, `jira_unauthorized`, `jira_forbidden`, `jira_unreachable` or `jira_rate_limited`, and `null` since Jira last
answered the sync. `last_success_at_ms` is when it did, `null` before the first time. While a
failure stands, the actions keep their last known status. `email` is the caller's e-mail, from the
session's e-mail claim or, when `Hub:Auth:IdentityClaim` is `email`, the identity itself, and is
absent when the Hub has none. The dialog of "Take" searches Jira by it.

**`POST /api/actions/jira`** opens, links, resumes or joins a ticket. The body is JSON:

| Field              | Needed by | Is                                                                                                      |
|--------------------|-----------|---------------------------------------------------------------------------------------------------------|
| `signature`        | every mode | The finding's signature, as `/api/findings` gives it                                                    |
| `mode`             | every mode | `take`, `assign`, `link`, `resume` or `join`                                                            |
| `project`          | optional  | A Jira project key. Else the route of the finding's service, else `Hub:Jira:DefaultProject`             |
| `assignee_id`      | optional  | The person the new ticket goes to: the `id` of an entry of `GET /api/jira/assignable`, 256 characters at most |
| `issue_key`        | `link`    | The key of a ticket, such as `OPS-12`                                                                   |
| `action_signature` | `join`    | The signature of the twin whose action the finding joins                                                |
| `create_anyway`    | optional  | `true` to open a new ticket although a twin of the finding has one. `false` by default                  |

- **`take`** opens a ticket for the finding and files its action in progress, owned by the caller.
  A finding whose own action has no ticket, or a broken link, gets one without a change of status:
  the caller becomes its owner.
- **`assign`** does the same without naming the caller as owner. The action is filed to do, and the
  ticket goes to the person `assignee_id` names, if any. Jira then carries who works on it.
- **`link`** ties the finding to a ticket someone opened by hand. The Hub asks Jira for it first,
  and the action takes the ticket's status at once rather than at the next read. A finding with no
  action gets one. A done action is refused, but for one the engine contradicts or that came back,
  judged as `resume` judges it: that is how a ticket a `resume` made without Jira answering is tied
  to the action, which then goes back to do with an event, as a `resume` leaves it.
- **`resume`** opens a new ticket for a done action that the engine contradicts or that came back,
  over every source and judged as the recap judges it: from the done day plus `Hub:Jira:GraceDays`
  while it follows a ticket, from the done day itself otherwise. It relates the new ticket to the old one with a Jira link of the type `Relates`, and the action
  goes back to do and follows the new ticket. The old key stays in the action's events. A fix done
  in the Hub before Jira, or whose ticket broke, has no old ticket: the new one says when it was
  done instead.
- **`join`** makes the finding a member of its twin's action, so that it follows that ticket. Two
  signatures are twins when they share the service, the endpoint and the template hash and differ
  by the finding type only, otherwise `400`. The twin's action must follow a ticket.

The Hub also grows an action by itself. At each read of Jira, a twin or a lineage successor that the
Hub first saw after the link was made (by the finding's `first_seen_ms`) and that has no action of
its own becomes a member of the action, and no ticket is created. A twin already there at the link
is left as it is: a `take` on it answers `409 jira_twin_linked`, then `join` or `create_anyway`.
The engine's verdict is then judged over the signatures of all its members.

An answer is `201` when a ticket was created (`take`, `assign`, `resume`) and `200` otherwise, with
the action as `POST /api/actions` answers it, plus `jira` once it follows a ticket:

```json
{"signature": "n_plus_one_sql:order-svc:…", "status": "in_progress", "owner": "ada@example.com",
 "owner_display": "Ada Lovelace", "created_by": "ada@example.com", "created_at_ms": 1760000000000,
 "updated_at_ms": 1760000000000, "done_at_ms": null,
 "jira": {"issue_key": "OPS-12", "url": "https://example.atlassian.net/browse/OPS-12",
          "state": "linked", "category": null}}
```

`state` is `linked`, or `broken` once Jira no longer shows the ticket, which makes the action
manual again with its last status. `category` is the ticket's status category as Jira gives it:
`new` reads to do, `indeterminate` in progress and `done` done, and the Hub compares that key,
never the status's name. `category` is `null` until the first read, every `Hub:Jira:PollInterval`, and
`read_at_ms`, the time of that read, is absent until then, as is `assignee_display` while the ticket
has no assignee. The key and the page are those of the ticket as last read: a
ticket moved to another project is followed under its new key. `jira` is absent for an action with
no ticket, and `GET /api/recap` carries it on each `action` the same way. There, and in the result of a
recap job, `jira` is read when the answer is sent, while the rest of a kept recap stays as it was
computed: a read of the ticket that found it unchanged moves `read_at_ms` without computing the recap
again. A frozen report keeps the ticket as it was frozen.

The Hub judges a request in the order of an action and before it asks Jira anything: the caller
(`403 unknown_caller`), where it comes from (`403`, `415`), `actions.write` (`403
actions_forbidden`), the body (`400`, `413` over 8 KiB), then the finding (`404 unknown_finding`,
`403 action_read_only`). It then refuses with:

| Answer                           | When                                                                                                                                                     |
|----------------------------------|----------------------------------------------------------------------------------------------------------------------------------------------------------|
| `400 invalid_request`            | A body rule. No project is given, routed or defaulted: `project is required: the service has no Jira route and Hub:Jira:DefaultProject is unset.`. A `join` of signatures that are not twins |
| `404 no_action`                  | `resume`, or `join` onto a finding that has no action                                                                                                     |
| `409 action_exists`              | The finding already belongs to an action other than the one asked for, as a member of another one, or got an action of its own while its `join` ran. The second of two simultaneous takes gets this or `409 jira_link_pending`, before Jira is called, so one ticket is created |
| `409 action_done`                | `take`, `assign` or `link` on a done action. It keeps its verdict, and `resume` is offered if the engine contradicts it or it comes back, as is `link` then |
| `409 action_linked`              | The action already follows a ticket                                                                                                                       |
| `409 jira_link_pending`          | A ticket is being created for the action, or a `resume` of it is running; a `link` that resumes it answers the same meanwhile. Try again in a moment                                                           |
| `409 jira_twin_linked`           | `take` or `assign` on a finding with no action, whose twin follows a ticket. The body adds `issue_key` and `action_signature`: `join` it, or repeat with `create_anyway: true` |
| `409 action_not_resumable`       | `resume` of an action that is not done, that the engine neither contradicts nor sees come back, whose ticket is being created, or whose ticket the Hub has not read since it was linked |
| `409 action_not_linked`          | `join` onto an action that follows no ticket                                                                                                               |
| `422 jira_issue_not_found`       | `link`: Jira knows no such ticket, or the Hub's account cannot see it                                                                                      |
| `422 jira_rejected`              | Jira refused the request, such as a required field the ticket lacks. `detail` is Jira's own explanation, 500 characters at most, with no URL, header or token |
| `502 jira_unauthorized`          | Jira refused the Hub's token, which may have expired                                                                                                      |
| `502 jira_forbidden`             | The Hub's Jira account may not do this                                                                                                                    |
| `502 jira_unreachable`           | Jira did not answer within `Hub:HttpTimeout`, or answered `5xx`                                                                                           |
| `503 jira_rate_limited`          | Jira answered `429`: it processed nothing. `Retry-After` carries Jira's own, in seconds and 300 at most, when it sent one. Try again then                  |

A refusal writes nothing, but for the `502 jira_unreachable` of a `take` or an `assign`. The ticket
may exist then, so the Hub keeps the action reserved: another `take` answers `409
jira_link_pending` for at least 10 minutes. The first sync pass after that turns the action manual
again, with its status and without a link, and `link` attaches the ticket if Jira made it. A `resume`
reserves nothing: after a `502 jira_unreachable`, look in Jira before trying again, and tie a ticket it
made with `link`. The screen says so in both cases, the ticket may have been created.

**`GET /api/jira/assignable?project=OPS&query=ada`** lists the people a ticket of the project can go
to, for a caller the Hub can name who holds `actions.write` somewhere. `project` is a Jira project
key and `query` is 1 to 64 characters with no control character, otherwise `400 invalid_request`.
The answer is `[{"id": "…", "display": "Ada Lovelace"}]`, `id` being the account ID on Cloud and
the user name on Data Center, and what `assignee_id` takes. Jira's own refusals are those of the
table above.

**`GET /api/jira/routes`** answers `{"default_project": "OPS", "routes": [{"service":
"checkout-api", "project": "SHOP"}]}`, the project each service's tickets open in, by service name,
and `Hub:Jira:DefaultProject` (`null` when unset), which a service without a route falls back on. It
needs `labels.write` somewhere, or `403 jira_routes_forbidden`. A caller with access control lists
the services it may route, as for a service's name.

**`PUT /api/jira/routes`** takes `{"service": "checkout-api", "project": "SHOP"}`, and `null` as the
project to go back to the default. A body without `project` is a `400`. It answers `204`, and is
judged as a service's name is, on every copy of every finding of the service: `404 unknown_service`
when the caller reads none, `403 jira_route_read_only` when it reads one it may not route, and
before that `403 unknown_caller`, the `403` and `415` of an origin, `403 jira_routes_forbidden`,
`400` and `413`.

## Endpoint labels

A label is what a person calls an endpoint in business words (`Showing a cart` for
`checkout-api` `GET /api/cart/{id}`). It belongs to one `(service, endpoint)` pair for the
whole Hub, whichever source holds the findings, and the recap shows it as the title of a row.
A service name does the same for a whole service (`Payment` for `checkout-api`), once for every
step of it, and the recap shows it wherever a row names its service. Two routes write them,
each with a JSON body, and neither is open: under `Hub:Auth` both need a session.

| Endpoint                   | Body                                                      | Does                         |
|----------------------------|-----------------------------------------------------------|------------------------------|
| `PUT /api/labels`          | `{"service":"…","endpoint":"…","label":"Showing a cart"}` | Sets, replaces or removes it |
| `PUT /api/labels/services` | `{"service":"…","label":"Payment"}`                       | Sets, replaces or removes it |

- `service` and `endpoint` are the finding's own, 1 to 1024 characters with no control
  character, as they read in `/api/findings` (`endpoint` is its `source_endpoint`).
- `label` is trimmed, then 1 to 80 characters with no control character and no format
  character (a direction override such as U+202E, a zero-width one). `null`, or a label with
  nothing left once trimmed, removes it. A body without a `label` is a
  `400 {"detail":"A label needs a label value; send null to remove it."}`.
- `PUT /api/labels/services` names a whole service, once for every step of it: the recap's
  Management rows say `in Payment` rather than `in checkout-api`, and an unnamed step reads
  `An unnamed step in Payment`. It takes `service` and `label` under the same rules, and is
  judged on every copy of every finding of that service: `404 {"detail":"The Hub holds no
  finding of this service."}` when the caller reads none.
- The Hub judges the request like an action: the caller first (nobody to name is a `403`),
  then where it comes from (`403`, `415`), the permission, the body (`400`, or `413` over 8 KiB),
  the endpoint (`404` when the Hub holds no finding there that the caller reads, `403` when it
  reads one it may not name), then the write (`503` with `Retry-After: 1` when the store could
  not take it in time). A request it refuses writes nothing.

It answers `204` with no body.

## Analysis API

An analysis is a run of the perf-sentinel binary against one configured source, producing
the self-contained HTML dashboard the engine renders.

| Endpoint                 | Does                                                                          |
|--------------------------|-------------------------------------------------------------------------------|
| `POST /api/analyses`     | Takes `{"source_id": "...", "request": {...}}`, answers `202` with the run id |
| `GET /api/analyses`      | Lists recent runs, newest first                                               |
| `GET /api/analyses/{id}` | Returns one run                                                               |
| `GET /reports/{id}.html` | Serves a succeeded run's report, from the same origin as the rest             |

The request shape follows the source's kind: `{}` for a daemon, which takes no parameters
at all, `{service, lookback | from_ms + to_ms, max_traces, fetch_concurrency}` for a trace backend, or
`{trace_id}`. The engine's own exclusions are enforced before anything is queued, so an
impossible pair is refused rather than discovered as a failed run three minutes later.
A `service` is 1 to 256 characters with no whitespace, no control character and none of
`"`, `=` and `\`: a `service.name` never needs them, and a trace backend's tag search would
read them as syntax, so one is a `400`. It may not start with `-` either, which the engine
would read as an option.
`fetch_concurrency` is how many trace bodies the engine fetches at once after a Tempo search,
passed to it as `--fetch-concurrency`. It is a whole number from 1 to
`Hub:Analysis:FetchConcurrencyMax`, and a `400` on a Jaeger source, on a daemon, in trace ID
mode, outside that range, or when it is a decimal or a string. A Tempo request that names none
is given `min(16, FetchConcurrencyMax)` when the engine is 0.43.0 or later, and the stored
request carries it, since the worker replays that request without knowing the engine's version.
An older engine refuses the flag, so a value is a `400` (`fetch_concurrency_unsupported`)
naming both versions. So is a Tempo request without one when `FetchConcurrencyMax` is under 16,
because that engine would read 16 at once whatever the limit. At 16 and above it is queued as
before and nothing is stored.
A run starts work in the caller's name, so before the body is read a submission is held to
the rule an ack is: a `Sec-Fetch-Site` other than `same-origin` is a `403` and a content type
that is not JSON a `415`.

A submission is at most 64 KiB, past which it is a `413`. The run stores the request rebuilt
from the fields above and the `detection` knobs, so a property the Hub does not read is
dropped rather than kept, and `GET /api/analyses` returns that stored form. At most four runs
per `Hub:Analysis:Workers` wait at once (eight by default): past that a submission is a `503`
with `Retry-After: 30`, since the queue drains at the engine's pace. A `503` with
`Retry-After: 1` still means the write gate was busy. Runs stored before this rule keep the
request they were submitted with.

### Two invocations, not one

The query subcommands emit text, JSON or SARIF, and only `report` writes HTML. So the
source is read into a report JSON, and that JSON is then rendered. A daemon source skips
the first step, since its own `/api/export/report` already returns one.

Both invocations run from `Hub:Analysis:ReportDirectory`. The engine looks for
`.perf-sentinel.toml` relative to its own working directory, so leaving this unset would
let a stray file beside whatever directory launched the Hub decide detection thresholds
for every run.

### Detection overrides

A request may carry a `detection` object overriding the engine's thresholds:
`n_plus_one_min_occurrences`, `window_duration_ms`, `slow_query_threshold_ms`,
`slow_query_min_occurrences`, `max_fanout`, `chatty_service_min_calls`,
`pool_saturation_concurrent_threshold`, `serialized_min_sequential`,
`sanitizer_aware_classification` (one of `auto`, `strict`, `always`, `never`) and, from
engine 0.18.0, `sanitizer_aware_min_cv` (a decimal from `0.01` to `10`).

Bounds mirror the engine's own validator, and `GET /api/status` publishes them with each
default under `detection_knobs`. Each entry names its `kind`: `integer` and `decimal`
carry `min`, `max` and a numeric `default`, `choice` carries its `choices` and a string
`default`. A knob the probed engine's `[detection]` does not read is withheld from the list
and refused on submission with a 400 that names both versions, rather than written to the
run config and refused by the engine at run time, so `sanitizer_aware_min_cv` appears only
once the embedded binary is 0.18.0 or later. A value equal to the default is dropped rather than
recorded, so a run carries only what departs from the standard configuration. The
overrides are written to a per-run TOML handed to both invocations through `-c`, and
deleted when the run ends.

These thresholds decide what counts as a problem, not how the report is written. Raising
one does not make a run lighter, it stops the detector from reporting the smaller cases.
That is why counts from runs with different thresholds are not comparable, and why the
launcher says so. A daemon source takes none: it detects with its own configuration, and
the Hub only reads what it already found.

### Report size

Not a knob. The sink's 5 MiB target is a private constant with no flag, no environment
variable and no config key. A report built from a backend query tops out around 4 MB,
because the share of that budget reserved for embedded span trees is never spent: a
backend query returns findings, not spans. When the sink does drop findings to fit, the
run records how many survived, read back from the rendered file, and the result panel says
so above the link.

### Failure and expiry

Every failure is one of eleven codes: `source_unreachable`, `source_auth_failed`,
`source_rejected_request`, `timeout`, `output_too_large`, `binary_failed`,
`fetches_failed`, `engine_out_of_memory`, `invalid_request`, `hub_memory_low`, `internal`.

`fetches_failed` is a Tempo run whose search found traces but whose reads mostly failed,
usually a querier short of memory: lower the simultaneous reads and run it again. A run
where only some reads fail still succeeds, and its summary carries a `partial_fetch`
warning.

`engine_out_of_memory` is the engine reaching `Hub:Analysis:EngineMemoryLimitMiB`: it
stopped on a refused allocation and the Hub carried on. Ask for fewer traces, or raise the
cap.

`hub_memory_low` is the Hub's own refusal. The engine runs inside the Hub's container, so
before each of its two runs the Hub reads what its cgroup can still give, the reclaimable
page cache counted as free, and fails the run when that is under
`Hub:Analysis:MinFreeMemoryMiB`. An engine that does not fit would get the whole Hub
OOM-killed, every request in flight with it. A container without a memory limit, or
outside cgroup v2, is not checked. The same code names a report that did not fit the
Hub's own heap, past `DOTNET_GCHeapHardLimit`, see
[OPERATIONS.md](OPERATIONS.md#memory).

Raw stderr is never returned: no response and no screen carries it. It is read to name an
owner, since "the backend refused us" and "the binary broke" have different owners, and that
classification is a heuristic on a bounded set of markers rather than a contract. The last
4096 characters of a failed run's stderr go to the Hub's log, where whoever operates the Hub
can read them.

Reports are deleted `Hub:Analysis:ReportRetention` after they succeed, and the run is
marked expired while keeping its parameters. The row itself then survives until
`Hub:Analysis:RunRetention`, thirty days by default, after which it is deleted and
`GET /api/analyses/{id}` answers `404`. This is not an audit trail, and a link shared
yesterday is already dead. A run still pending or running is never removed, however old
its row looks.

A run still running when the service stops comes back `interrupted` and is never replayed
on its own. A silent retry would fire a second heavy query at a backend nobody asked to
query twice.

## Disclosures

A periodic disclosure is the report `perf-sentinel disclose` builds for one period from the
production daemons' archives, signed or not. A scheduled job publishes it to the Hub, in
practice a CI workflow, since keyless signing needs the OIDC identity the CI gives it. The Hub
checks and renders it with its embedded engine's `disclose-pdf`, keeps the files exactly as they
arrived, serves them to the holders of `disclosures.read` and shares them through expiring
links. Every route below answers `404` while `Hub:Disclosures:ImportKey` is unset, see
[CONFIGURATION.md](CONFIGURATION.md#disclosures).

### Publishing

`POST /api/import/disclosures` takes `X-API-Key` with `Hub:Disclosures:ImportKey`, never a
session, and a `multipart/form-data` body of at most 8 MiB. Its parts are `report`, required,
then `attestation` and `bundle`, each sent once and never empty. Any other part refuses the
whole body. One publication runs at a time, and the request has 60 seconds, the engine 45 of
them.

```sh
curl --fail -H "X-API-Key: $HUB_DISCLOSURES_KEY" \
  -F report=@report.json \
  -F attestation=@attestation.intoto.jsonl \
  -F bundle=@bundle.sig \
  https://hub.example.com/api/import/disclosures
```

The Hub reads the report's identity, period and confidentiality, then runs the engine on the
three files. Nothing is stored before the engine answers, and a refusal stores nothing.

| Answer                      | When                                                                                                   |
|-----------------------------|--------------------------------------------------------------------------------------------------------|
| `201`                       | A new disclosure, stored                                                                               |
| `200`                       | The same bytes again, or a signed copy of a report stored unsigned, which replaces it. No second event |
| `401`                       | A missing or wrong key                                                                                 |
| `404`                       | Disclosures are off                                                                                    |
| `408`                       | Past 60 seconds                                                                                        |
| `409 {"reason":"conflict"}` | Another report under a `report_uuid` already published. A new report takes a new uuid                 |
| `413`                       | A body over 8 MiB                                                                                      |
| `415`                       | Not `multipart/form-data` with a boundary                                                              |
| `422 {"reason":"…"}`        | Refused, see below                                                                                     |
| `503`                       | Another publication is running, with `Retry-After: 1`                                                  |

A signed copy keeps each signature file already stored, byte for byte, and adds one it lacks:
the attestation `disclose --emit-attestation` writes with the report, then the bundle cosign
signs. It replaces the stored report, its `integrity_level` included, which the hash leaves
out. A copy that changes or drops a stored file is a `409`, and so is one whose organisation,
period, intent, confidentiality or figures differ from the stored ones, rendered or not.

The `422` reasons are `content_hash_mismatch`, the hash does not recompute, `binding_mismatch`,
the attestation names another report, `malformed_report`, a body, a part or a report the Hub or
the engine cannot read, a confidentiality other than `public` or `internal` among them, or a
period date that is not `YYYY-MM-DD`, `file_too_large`, `missing_file`, `internal_refused`, an
internal report while `Hub:Disclosures:AllowInternal` is off, and `engine_contract`, an engine
answer outside its contract.

A taken publication answers
`{"id":"…","pdf":"rendered","reason":null,"content_hash_checked":true,"binding_checked":true}`.
`binding_checked` is null without an attestation. An engine that cannot draw the report (its
exit 5, a timeout) or that has no `disclose-pdf` stores it all the same, with `pdf` reading
`not_checked`, both checks false or null, and `reason` naming why: the engine's reason, or
`unsupported_engine`. The render route below tries again once the engine can.

### Reading

| Endpoint                                 | Returns                                                                 |
|------------------------------------------|-------------------------------------------------------------------------|
| `GET /api/disclosures`                   | Every disclosure, newest period first, withdrawn ones marked. No file   |
| `GET /api/disclosures/{id}`              | One disclosure with its checks, its share links and its deliveries      |
| `GET /api/disclosures/{id}/files/{name}` | One of its files, as an attachment, with `X-Content-Type-Options: nosniff` |

They need `disclosures.read`, otherwise `403 {"detail":"You may not read disclosures."}`.

A listed disclosure carries `id`, `report_uuid`, `organisation`, `period` (`type`, `from`,
`to`), `intent`, `confidentiality`, `content_hash`, `integrity_level`, `figures`, the few
totals a card shows, read from the report, `files` (`report`, `attestation`, `bundle` and `pdf`
as booleans), `pdf` (`rendered` or `not_checked`), `render_reason`, `published_at_ms`,
`signature_added_at_ms` and `withdrawn` (`at_ms`, `reason`, `by`, or null).

The detail adds `checks`, which says who checked what. `content_hash` is `checked` when the
engine recomputed it here, `not_checked` otherwise. `binding` is `checked`, `not_checked` or
`no_attestation`. `signature` is only ever `declared` or `absent`: what the report's
`integrity_level` says of itself, since the Hub never checks a signature. `engine_version` is
the engine that rendered it. `share_links` lists each link without its token: `id`, `state`
(`active`, `expired`, `revoked`, or `withdrawn` once its disclosure is), `created_by`,
`created_at_ms`, `expires_at_ms`, `revoked_at_ms`, `revoked_by`, `downloads` and
`last_used_at_ms`. `deliveries` lists each
webhook event by the webhook's name, never its URL: `id`, `webhook`, `event`, `state`
(`pending`, `delivered` or `failed`), `attempts`, `last_attempt_ms`, `next_attempt_ms` and
`last_status`. `expected_identity` and `expected_issuer` are the configured signer, for the
verify command. `can_manage` says whether this caller may take the actions below: it holds
`disclosures.manage` and the Hub can name it.

The file names are `report.json`, `attestation.intoto.jsonl`, `bundle.sig`, `report.pdf` and
`SHA256SUMS`, computed on each request in the format `sha256sum -c` reads. Any other name, or
a file the disclosure lacks, is a `404`.

### Sharing and withdrawing

These routes need `disclosures.manage` and somebody to name, as the
[ack relay](#ack-relay) does: a `Hub:Auth` session, or the identity header once
`Hub:AckRelay:TrustIdentityHeader` is set. They hold to its same-origin rule as well: a
`Sec-Fetch-Site` that is present and not `same-origin` is a `403`, and a content type that is
not JSON is a `415`, a `DELETE` included.

| Endpoint                                                   | Body                 | Answers                                                          |
|------------------------------------------------------------|----------------------|------------------------------------------------------------------|
| `POST /api/disclosures/{id}/share-links`                   | `{"days":n}` or `{}` | `201` with the token, once                                       |
| `DELETE /api/disclosures/{id}/share-links/{linkId}`        | none                 | `204`, or `404` for an unknown or already revoked link           |
| `POST /api/disclosures/{id}/withdraw`                      | `{"reason":"…"}`     | `204`, or `409` when already withdrawn                           |
| `POST /api/disclosures/{id}/deliveries/{deliveryId}/retry` | `{}`                 | `204`, or `409` for a delivery that went through                 |
| `POST /api/disclosures/{id}/render`                        | `{}`                 | `200` with the publication answer, `422` with a reason, or `503` |

A share link lasts `days`, 1 to 30, `Hub:Disclosures:ShareLinkDays` when the body leaves it
out. The answer, `{"id":"…","token":"pshare_…","path":"/share/pshare_…/","expires_at_ms":…}`, is
the only place the token appears: the Hub stores its SHA-256. Only a public disclosure is
shared (`422 {"reason":"internal_not_shareable"}` otherwise), and a withdrawn one never (`409`).

A withdrawal is final. Its `reason`, 1 to 500 characters with no control character, is kept
with the caller's name. The files stay and stay readable, every share link stops answering,
and a `withdrawn` event goes to each webhook the `published` event was addressed to. A wrong
disclosure is replaced by a new one under a new uuid.

A retry puts a delivery that waits or gave up back in the queue, due at the next pass. It
starts a fresh run of attempts, so a delivery that had given up gets the whole backoff again.
A render runs the engine again on the stored files, for a disclosure stored before it could
render. It waits for no publication: one running answers `503` with `Retry-After: 1`. A
refusal stays on the disclosure, `pdf` reading `not_checked` and `render_reason` naming it, so
a report the engine finds altered says so.

### Share links

`GET /share/{token}/{name}` serves the five names above under a live token, anonymously: not
revoked, not expired, and of a disclosure not withdrawn. Everything else under `/share/`,
whatever the reason, gets one identical `404` with no body. Every answer carries
`Referrer-Policy: no-referrer`, `Cache-Control: no-store`, `X-Content-Type-Options: nosniff` and
`X-Robots-Tag: noindex`. The route stands outside sign-in and access control, and the token is
the whole credential. Four downloads run at once at most, each holding its file in memory: a
fifth answers `503` with `Retry-After: 1`. With disclosures off, the route is not there at all.

A link counts its downloads in memory and writes them once a minute and at shutdown, so a
crash loses a minute of counts at most. The client address is recorded with the count only
when `Hub:Auth:TrustedProxyNetworks` is set, since the Hub cannot otherwise tell a client from
its proxy, and no route serves it.

The engine verifies a shared disclosure from its link, fetching the attestation and the bundle
beside it:

```sh
perf-sentinel verify-hash --url https://hub.example.com/share/pshare_…/report.json \
  --expected-identity release@example.com --expected-issuer https://accounts.google.com
```

### Webhooks

Each webhook in `Hub:Disclosures:Webhooks` receives a `POST` with a JSON body when a public
disclosure is published, and when it is withdrawn if the publication was addressed to it. An
internal disclosure is never sent.

```json
{"event":"published","disclosure_id":"…","organisation":"…",
 "period":{"type":"calendar-quarter","from":"2026-07-01","to":"2026-09-30"},
 "content_hash":"…","intent":"official","integrity_level":"signed-with-attestation",
 "share_url":null}
```

`X-PerfSentinel-Timestamp` carries the Unix time in seconds, and `X-PerfSentinel-Signature`
`sha256=` followed by the lowercase hex HMAC-SHA256 of `<timestamp>.<body>` under the
webhook's `Secret`. A receiver recomputes it over the raw body, compares in constant time, and
refuses a timestamp older than it accepts. With `IncludeShareLink`, a `published` event carries
in `share_url` a link of its own, issued for that attempt for the webhook's `ShareLinkDays`,
named `webhook:<name>` in `created_by`, to `report.pdf` when rendered and `report.json`
otherwise. An attempt that fails revokes its link.

Deliveries run every 15 seconds from the `disclosure_deliveries` table, so a restart resumes
them. A `2xx` settles one. Any other status, a redirect included, which is never followed, or
no answer within `Hub:HttpTimeout` is tried again after 30 seconds, then a doubling wait capped
at one hour, 8 attempts in all, after which the delivery is `failed`. A delivery to a webhook
no longer configured fails without a request, and so does a `published` event still waiting
when its disclosure is withdrawn: the receiver never hears of it after the `withdrawn` one. A
retry taken during an attempt wins over that attempt's outcome.

## With access control

With `Hub:Access:Enabled` every route but the imports, `/share/`, `/health`, `/metrics` (anonymous,
on `Hub:MetricsPort` only) and the CLI's `POST /auth/device`, `POST /auth/device/token`
and `POST /auth/revoke` ([Terminal sign-in](#terminal-sign-in)), and the sign-in page
routes ([Local sign-in](#local-sign-in)), needs a session, a terminal
token or a machine token, and each answer covers what the caller's grants cover. The model is in
[ACCESS-CONTROL.md](ACCESS-CONTROL.md); what changes on the wire:

- **Credentials.** A browser session, or `Authorization: Bearer` with a terminal token
  (`pshub_…`, [Terminal sign-in](#terminal-sign-in)) or a machine token. A request
  carrying a bearer is judged on it alone. An unknown or expired token gets `401`, even
  next to a valid cookie, with
  `WWW-Authenticate: Bearer error="invalid_token"`. A machine token only reads: any other
  method gets `403 {"detail":"A machine token only reads."}`. A browser write without
  `Sec-Fetch-Site: same-origin` gets `403 {"detail":"A request from another site is refused."}`.
- **`/api/status` and `/api/sources`** answer `403 {"detail":"No grant on this Hub reaches
  you."}` to a caller holding no permission anywhere. `/api/sources` lists only the sources
  where the caller holds something, each with `permissions`: `findings.read`,
  `sources.read`, `analyses.run` and `acks.write` for a daemon, `traces.read` and
  `analyses.run` for a trace backend. The field is absent with access off.
- **Both findings routes** are filtered by `findings.read`: a finding is listed when one
  of its copies is in scope, and its `sources[]`, `acks[]`, status, first and last seen,
  and the `include_acked`, `grouping` and window filters are judged on the in-scope copies
  alone. Pages are slices of that one list. A `source_id` or an `environment` outside the
  caller's `/api/sources` answers the same `400` as an unknown one. A caller holding
  `findings.read` nowhere gets `403` rather than `[]`, so a CI gate whose token has no
  grant fails.
- **Incidents** follow `findings.read` the same way; `/api/incidents/{id}` serves the
  richest copy in scope, and `404` when none is. A refresh reads only the daemons where
  the caller reads something.
- **The daemon view** needs `sources.read` at that source as a whole, and answers `404`
  like an unknown source otherwise, before the trace-backend `400`.
- **Acks**, in the order above: the source must be in the caller's `/api/sources`, or the
  same `404`; then, before a relay slot is taken or the body read, the caller must hold
  `acks.write` somewhere at that source, or `403 {"detail":"You may not acknowledge
  findings at this source."}`; then, on the finding held at that source, a copy the caller
  cannot read answers the very `404` an unknown one does, and one it reads but may not
  write `403`. A revoke of a mirrored ack whose finding the Hub no longer holds needs the
  source as a whole. `expires_at` stays the caller's choice: no expiry is forced.
- **The recap** follows `findings.read` the same way: it is built from the copies the
  caller reads, as `/api/findings` is, and a caller holding `findings.read` nowhere gets the
  same `403`. A `source_id` or an `environment` outside the caller's `/api/sources` is the
  `400` of an unknown one.
- **Recap reports** are read through `recaps.read` (Hub level, no machine token holds it) or, for
  a report a caller generated on demand, through `findings.read` and the identity that generated
  it. A subscription report needs `recaps.read`. A report the caller may not read answers the `404`
  an unknown one gets. Generating needs a caller the Hub can name and `findings.read`, and the
  report is built from the copies that caller reads.
- **Actions** need a caller the Hub can name, then `actions.write` somewhere, or
  `403 {"detail":"You may not act on findings."}`, before the body is read. An action is
  global to the signature, so it is judged on the copies of the finding the caller reads, at
  any source: none answers the `404` an unknown finding gets, and when none of them is
  writable under `actions.write` the answer is
  `403 {"detail":"You can read this finding but not act on it."}`. A machine token holds
  neither permission.
- **Labels** follow the same order as actions: a caller the Hub can name, then `labels.write`
  somewhere, or `403 {"detail":"You may not name endpoints."}`, before the body is read. A label
  is global to the `(service, endpoint)` pair, so it is judged on every copy of every finding
  there that the caller reads: none answers `404 {"detail":"The Hub holds no finding at this
  endpoint."}`, the answer an unknown endpoint gets, and when none of them is writable under
  `labels.write` the answer is `403 {"detail":"You can read this endpoint but not name it."}`. A
  service name follows the same order on the copies of every finding of the service:
  `403 {"detail":"You may not name services."}`, then `404 {"detail":"The Hub holds no finding
  of this service."}` or `403 {"detail":"You can read this service but not name it."}`. A
  machine token holds neither permission.
- **Jira** (with `Hub:Jira` only). `POST /api/actions/jira` follows the order of actions, on the
  copies of the finding the caller reads. `GET /api/jira/assignable` needs a caller the Hub can
  name and `actions.write` somewhere. `GET` and `PUT /api/jira/routes` follow the order of a
  service's name, with `labels.write`: `403 {"detail":"You may not choose the Jira project of
  services."}`, then `404 {"detail":"The Hub holds no finding of this service."}` or
  `403 {"detail":"You can read this service but not choose its Jira project."}`. A machine token
  holds none of these permissions.
- **Analyses.** One rule decides who sees a run's row and opens its report: a daemon run
  needs `findings.read` and `sources.read` at the daemon as a whole; a trace-backend run
  needs `traces.read` on the requested service, or at the backend as a whole for a trace
  ID. Starting a run needs that and `analyses.run`, otherwise
  `403 {"detail":"You may not start this analysis."}`; a source outside the caller's list
  is the `400` of an unknown `source_id`. `GET /api/analyses` lists only visible runs, never
  `403`; a hidden run and its report answer `404`. The run JSON is unchanged. **A trace
  report shows every service its traces cross**, `result` counts included. A daemon
  report goes live through the ack relay (`--hub-relay`) when the source has an ack
  credential, under the checks above. The others render static: no `--daemon-url`.
- **Disclosures** need `disclosures.read` or `disclosures.manage` on `*`, which no machine
  token holds. A caller without it gets `403`, never a filtered list, since a disclosure
  belongs to no source. The import keeps its own key and `/share/` its token, both outside
  access control.

From CI:

```sh
curl -fsS -H "Authorization: Bearer $HUB_TOKEN" \
  "https://hub.example.com/api/findings?environment=production&status=active&severity=critical"
```

### `GET /api/access`

Mapped only with `Hub:Access:Enabled`: with access off it answers `404`, and the launcher
then keeps its identity chip plain text and hides the Coverage tab. Any caller reads it, including one no grant reaches,
since it is how that caller finds the id an administrator asks for. It never writes and
never lists a machine token's value or fingerprint.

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

- `identity` is the display name `/api/status` returns; `subject` is the authorization key
  that `Admins` and internal-group `Members` list. `caller` is `session`,
  `terminal_token` or `machine_token`. `expires_at_ms` is the session's end, the terminal
  token's (the approving session's end), or the machine token's configured expiry. A
  terminal token is never `admin`.
- `groups` are the caller's effective groups: the provider groups the configuration names,
  kept at sign-in, and the internal groups listing the subject, named without `internal:`.
- `reach` holds the caller's grants with what each gives them: a machine token keeps
  `findings.read`, and `access.admin` appears only in an admin's session. An `Admins` or
  `AdminGroups` entry reads as the `admin` role on `*`, with `group` null for `Admins`.
  `projects` are the projects `reach` names.
- **For an admin only**, the three last fields are filled:
  - `configuration`: `projects`, `roles` (`built_in` marks `reader`, `member` and
    `admin`), `grants`, `internal_groups` with their `members`, `admins`, `admin_groups`,
    `machine_tokens` as `{name, group, expires_at_ms, active}`, `active` meaning not
    expired, and `local_accounts`, the declared local accounts by name, never their hash.
  - `unmatched`: the finding copies seen within `Hub:Retention` that no pattern of any
    project reads, as `services` (`{service, source_ids, findings}`), `attributes`
    (`{key, value, findings}`) and `sources`, every configured source no pattern names in
    its source part (`{source_id, findings}`, `findings` null for a trace backend).
    `findings` counts copies, one per signature and source. Each list is ordered by count,
    then name, and stops at 200 entries; `truncated` is true when one was cut.
  - `conflicts`: `{copies, truncated}`, the copies on which a key some project pattern uses
    carries two values, or is missing from one of the groupings the copy was seen under,
    as `{signature, source_id, service, key, values, identities_without_key}`, ordered by
    source then signature, at most 200. These are the copies where an attribute grant reads
    but cannot acknowledge, see [ACCESS-CONTROL.md](ACCESS-CONTROL.md#reading-conflicts).

### Terminal sign-in

Mapped only with `Hub:Access:Enabled`. The device-flow routes, the first five below, are
mapped only when `Hub:Auth:TrustedProxyNetworks` is set as well; otherwise they answer as
any unmapped route does (`302` to the provider, `401` under `/api`), and a client reads a
`3xx`, `401` or `404` on `POST /auth/device` as "no terminal sign-in here". See
[AUTHENTICATION.md](AUTHENTICATION.md#terminal-sign-in) for the flow.

| Route | Who | Answers |
|---|---|---|
| `POST /auth/device` | anonymous (the CLI) | `200` below; `400` `invalid_request` or `invalid_client`; `403` with `Sec-Fetch-Site`; `413` over 4 KiB; `429` `temporarily_unavailable` with `Retry-After: 60` |
| `POST /auth/device/token` | anonymous (the CLI) | `200` token; `400` with `authorization_pending`, `slow_down`, `access_denied`, `expired_token`, `invalid_grant`, `unsupported_grant_type`, `invalid_request` or `invalid_client`; `403`; `413` |
| `GET /device` | browser session | the approval page, in `?lang=` (`en` or `fr`), else the `perf-sentinel-lang` cookie, else `Accept-Language`, else English; or the sign-in when no session or less than 1 h is left |
| `POST /api/device/verify` | browser session only | `200` below; `400` malformed code; `401`; `403`; `404` no such pending code; `415`; `429` |
| `POST /api/device/approve` | browser session only | `204`; `400`; `401`; `403`; `404`; `409` the session ends within the hour; `415`; `429` |
| `POST /auth/revoke` | anonymous, by possession | RFC 7009: `200` whether or not the token existed; `400 invalid_request`; `403`; `413`; `503` with `Retry-After: 1` |
| `GET /api/tokens` | browser session only | `200` list; `401` |
| `DELETE /api/tokens/{id}` | browser session only | `204`; `401`; `403`; `404`; `415`; `503` with `Retry-After: 1` |

**The CLI routes** (`/auth/device`, `/auth/device/token`, `/auth/revoke`) take an
`application/x-www-form-urlencoded` body with each parameter once, answer
`Cache-Control: no-store`, and give their errors as `{"error":"<code>"}` (RFC 6749 §5.2). A
request carrying `Sec-Fetch-Site` comes from a browser and gets `403`. `client_id` must be
`perf-sentinel`.

```sh
curl -fsS -d client_id=perf-sentinel https://hub.example.com/auth/device
```

```json
{"device_code": "x4Kd…", "user_code": "BCDF-GHJK", "verification_uri": "https://hub.example.com/device",
 "expires_in": 600, "interval": 5}
```

There is no `verification_uri_complete`: the code is always typed on the page. Poll with
`grant_type=urn:ietf:params:oauth:grant-type:device_code`, `device_code` and `client_id`,
no faster than `interval` seconds (each early poll answers `slow_down` and adds 5). Once
approved:

```json
{"access_token": "pshub_…", "token_type": "Bearer", "expires_in": 28512}
```

`expires_in` runs to the end of the approving session; there is no refresh token. Revoke
with `token=<token>` on `/auth/revoke`; `token_type_hint` is ignored.

**The browser routes** read the session cookie alone: a terminal token, even a valid one,
gets `401 {"detail":"Approving a sign-in or managing tokens needs a browser session."}`.
A machine token gets that `401` on `GET /api/tokens` and the `403` every machine-token
write gets on the three others (`{"detail":"A machine token only reads."}`). Their
writes need `Content-Type: application/json` (else `415`) and `Sec-Fetch-Site: same-origin`
(else `403`), the DELETE included. `verify` takes `{"user_code":"BCDF-GHJK"}` (case,
`-` and spaces ignored) and answers:

```json
{"user_code": "BCDF-GHJK", "client_address": "203.0.113.7", "same_network": false,
 "requested_at_ms": 1760040000000, "identity": "ada@example.com", "token_expires_at_ms": 1760068800000}
```

`client_address` is the requesting client's address, an IPv6 one cut to its /64;
`same_network` compares it with the address of this request. `approve` takes
`{"user_code":"…","approve":true}` or `false` to deny; a code is decided once. Ten
malformed, unknown or expired codes in 10 minutes answer `429` with `Retry-After` until
the window ends.

`GET /api/tokens` lists the caller's live terminal tokens, newest first, or every live one
for an admin (at most `Hub:MaxReadLimit`); never the token nor its hash:

```json
[{"id": "0f1e2d3c4b5a69788796a5b4c3d2e1f0", "identity": "ada@example.com", "subject": "2f6d0c1e-…",
  "client_address": "203.0.113.7", "created_at_ms": 1760040000000, "expires_at_ms": 1760068800000,
  "last_used_at_ms": 1760043600000}]
```

`last_used_at_ms` moves at most once every 5 minutes. `DELETE /api/tokens/{id}` revokes
the caller's own token, or anyone's for an admin; another user's token answers the `404`
of a missing one.

### Local sign-in

Mapped only with `Hub:Access:Enabled` and at least one entry in `Hub:Access:LocalAccounts`;
otherwise these answer as any unmapped route does. Every answer carries
`Cache-Control: no-store`, `X-Content-Type-Options: nosniff`,
`Referrer-Policy: same-origin` and
`Content-Security-Policy: default-src 'none'; font-src data:; style-src 'sha256-<hash of the page's inline stylesheet>'; form-action 'self'; frame-ancestors 'none'; base-uri 'none'`.
See [AUTHENTICATION.md](AUTHENTICATION.md#local-accounts) for the model.

| Route | Who | Answers |
|---|---|---|
| `GET /auth/sign-in?return_url=` | anonymous | `200` and the page, signed in or not, in `?lang=` (`en` or `fr`), else the `perf-sentinel-lang` cookie, else `Accept-Language`, else English |
| `GET /auth/sign-in/sso?return_url=` | anonymous | `302` to the provider, back to `return_url` after sign-in |
| `POST /auth/sign-in/local` | anonymous, from the page | `302` to `return_url` with the session cookie; `403` and the page on a wrong name or password; `403` plain text from another site; `413`; `415`; `429` or `503` and the page, with `Retry-After` |

`return_url` is a path on the Hub; anything else, `//host`, `/\host` or an absolute URL,
becomes `/`. With a local account declared, a page request without a session is
redirected to `/auth/sign-in?return_url=<path and query>` instead of the provider; `/api`,
and a report inside the launcher's frame, still answer `401`.

The POST takes `application/x-www-form-urlencoded` (else `415`) of at most 4 KiB with a
`Content-Length` (else `413`): `name`, `password` and `return_url`. A `Sec-Fetch-Site`
other than `same-origin`, or an `Origin` other than the Hub's own, gets `403`. The name is
compared in lower case. A wrong password, an unknown name and an empty field answer the
same `403` page, byte for byte. A client address and name past five consecutive failures,
or an address past 5 attempts in its minute, get `429` and `Retry-After` in seconds; a
request that waits more than 10 seconds for the hashing slot, or finds 8 already waiting,
gets `503` and `Retry-After: 1`.

## Problem codes

A refusal the Hub words itself carries `code` beside `detail`, as in
`{"detail":"This source relays no acknowledgments.","code":"acks_not_relayed"}`. The `detail`
stays the English sentence it always was, and `code` is a stable `snake_case` name for the
refusal, never renamed, that the launcher translates. A code names the refusal, not the route,
so one code serves every route that refuses for the same reason. A client that does not know a
code shows `detail`. A card field refusal also carries `field`, and a disclosure refusal keeps
its `{"reason":"…"}` with no `detail`. A response with no body (`413`, `415`, a full gate's
`503`) has no code either. The codes:

- The request itself: `invalid_json`, `invalid_request`, `unknown_source`, `unknown_scope`.
- Who asks, and from where: `unknown_caller`, `foreign_origin`, `machine_token_read_only`, `no_grant`, `no_findings_read`.
- Analyses: `analysis_engine_missing`, `detection_knob_unsupported`, `fetch_concurrency_unsupported`, `analysis_forbidden`.
- Terminal sign-in and tokens: `browser_session_required`, `browser_not_allowed`, `unknown_token`, `session_ending`, `invalid_user_code`, `no_pending_sign_in`, `too_many_user_codes`.
- Findings, actions and labels: `actions_forbidden`, `action_read_only`, `unknown_finding`, `action_exists`, `no_action`, `endpoint_labels_forbidden`, `service_labels_forbidden`, `unknown_endpoint`, `unknown_service`, `endpoint_label_read_only`, `service_label_read_only`.
- Jira tickets of the actions: `action_done`, `action_linked`, `action_not_resumable`, `action_not_linked`, `jira_twin_linked`, `jira_link_pending`, `jira_unauthorized`, `jira_forbidden`, `jira_unreachable`, `jira_rate_limited`, `jira_rejected`, `jira_issue_not_found`, `jira_routes_forbidden`, `jira_route_read_only`.
- Acknowledgments and their relay to a daemon: `acks_not_relayed`, `acks_forbidden`, `ack_read_only`, `unknown_finding_at_source`, `unknown_ack_at_source`, `daemon_unreachable`, `daemon_timeout`, `daemon_refused_signature`, `daemon_refused_credential`, `daemon_ack_not_found`, `daemon_already_acked`, `daemon_acks_disabled`, `daemon_ack_store_full`, `daemon_unexpected_answer`, `not_a_daemon`.
- Recaps: `invalid_recap_query`, `recap_reports_forbidden`.
- Cards: `invalid_card_query`, `cards_forbidden`, `card_sources_forbidden`, `card_engine_missing`, `cards_busy`, `card_not_rendered`, `card_field_undrawable`, `card_organisation_undrawable`, `card_domain_too_long`, `card_language_unsupported`, `card_country_unsupported`, `card_domain_missing`, `card_attachment_unchecked`, `card_key_forbidden`, `card_key_failed`, `unknown_card_key`, `invalid_revocation_date`.
- Disclosures: `disclosures_read_forbidden`, `disclosures_manage_forbidden`, `withdrawn_not_shared`, `invalid_share_days`, `invalid_withdraw_reason`, `already_withdrawn`, `delivery_done`, `disclosure_busy`.
- Card refusals (`422`), the reason from `CardRules.Reasons`: `open_period`, `uncovered_days`, `open_day`, `overflow`, `previous_uncovered_days`, `previous_open_day`, `previous_overflow`, `no_confirmed_fix`, `unknown_fix`, `unprintable_fix`, `no_total_io`, `curve_needs_whole_sources`, `unprintable_scope`, `scope_too_long`, `unkept_fixes`.
