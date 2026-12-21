# Operations

## Freshness and recovery

Push is primary. Each source is also polled independently, as a safety net.

A successful poll updates observations. It does not delete a finding merely because a
later daemon response omits it: the daemon's ring buffer may have evicted it, so missing
does **not** mean resolved. Only retention removes findings, when their last observation
is older than the configured period.

The perf-sentinel 0.11.x daemon caps `/api/findings` at 1,000 rows. The Hub uses that
exact cap and warns when it is reached, because the safety-net snapshot may be
incomplete, unless the daemon pushes to the Hub and a findings push landed in the last two hours
(see DEPLOYMENT.md). High-volume coverage therefore requires the bounded push exporter.

Failures keep previously stored findings readable. The affected source is marked
unreachable and retried with bounded exponential backoff, and a later success clears that
state. Poll bodies are limited to 16 MiB, requests have a timeout, imports are
transactional, and logs identify only the source ID and a stable error code.

The same poll copies the daemon's incidents, from 0.20.0 with `[daemon.incidents]`
enabled, and the copy survives the daemon's own ring. What that read came to is
`incidents_state` on `/api/sources`, kept apart from reachability: a daemon answering 404
or 503 on that route publishes no incidents, one refusing the key is `unauthorized`, and
neither marks the source unreachable, since its findings were just collected. Incidents
are read on the same hourly poll as the findings. A daemon on perf-sentinel 0.29.0 or
later with `[daemon.hub_export]` on also pushes them as they are recorded, closed or
completed, so an incident its ring evicts between two polls still arrives. Without that
push, one captured minutes before a daemon restart can be lost between two polls, which
the daemon's own NDJSON archive covers.

That poll is the floor for incidents, not the only path. `POST /api/incidents/refresh`
reads every daemon on demand, and the launcher's incidents screen calls it on every open,
so an operator paged about an OOM kill sees what the fleet holds now instead of waiting out
the interval. The daemons are protected from that by a ten-second floor per source, below
which the stored copy is served untouched, and by a gate of two concurrent refreshes.
`incidents_read_ms` on `/api/sources` says when each copy was taken, which is what tells a
fleet with nothing to report from a copy nobody has refreshed.

The last read of the poll copies the daemon's acknowledgments, its CI baseline included,
from `GET /api/acks?include_toml=true` with the read credential. It comes after the incident
read, on findings already stored, and the version the status read returned decides whether
it happens at all: a daemon below 0.24.0 ignores `include_toml` and lists its runtime acks
alone, an answer nothing can tell from a daemon that holds no baseline, so it is never asked
and the read is filed `absent`. A pre-release of that floor is asked, its suffix dropped,
and a version that does not parse counts as an older daemon. That poll is the floor for the
mirror, not the only path: the relay re-reads the listing as soon as a daemon takes an ack
or a revoke, which can leave the mirror far fresher than the interval, see
[API.md](API.md#ack-relay).

`acks_state` on `/api/sources` says what that read came to and `acks_read_ms` when it was
taken. `ok` is a whole listing, mirrored as it stands, less any row the Hub refuses, which
is dropped and counted in the logs without changing the state. `truncated` is one that
reached the daemon's own cap of a thousand acks, which it does not page, so its tail may be
missing: the rows read are still mirrored and served, but a truncated listing is never
trusted to say a finding is un-acknowledged, see
[API.md](API.md#how-include_acked-judges-a-finding). `absent` also covers a route the daemon
does not serve, `unauthorized` a daemon refusing the read key, and `error` any other
failure, its stable code in the logs. A daemon whose acknowledgments are disabled is not
`absent`: it answers an empty listing, filed `ok`. No outcome of that read marks the source
unreachable or fails the poll, whose findings were collected before it ran, and a failed
read leaves the previous mirror behind with nothing saying it still holds. On the launcher's
ack page, a relaying source whose state is neither `ok` nor `truncated` has it named on its
row and keeps both buttons, while a source the Hub holds no ack credential for offers
neither, see [LAUNCHER.md](LAUNCHER.md#the-ack-page).

## Starting on a large database

Before it answers, the Hub applies the schema migrations a new version brings, in
one transaction. Most cost nothing, but one that builds an index over
`finding_sources` reads the whole table, which on a database of a gigabyte or more
takes from seconds to minutes. A kill midway rolls the migration back, so the next
start begins it again. The chart's startup probe therefore allows 5 minutes,
`probes.startup.periodSeconds` times `probes.startup.failureThreshold`: raise it
for a larger database rather than let the kubelet restart the Hub in a loop.
Liveness allows 5 seconds and 6 misses (`probes.liveness`), so only a Hub that is
really stuck restarts.

What a build older than 0.4.0 left without attribute rows is derived once the Hub
answers, not before: the first pass of the retention worker checks, read-only,
whether any copy or incident still lacks them, and takes the write lock only when
one does. Until it lands, such a copy matches no attribute scope.

## Memory

The engine runs as a subprocess inside the Hub's container, so one memory limit
covers the Hub, every run in flight (`Hub:Analysis:Workers` at a time) and the page
cache the database leaves. Without caps, a run that does not fit gets the whole
container OOM-killed, every request in flight with it. Two caps make such a run
fail on its own:

- **The engine's.** `Hub:Analysis:EngineMemoryLimitMiB` (0 in the code, 448 in the
  chart as `hub.analysis.engineMemoryLimitMiB`) is passed as `--memory-limit-mib`
  before the subcommand of every engine invocation. A run that reaches it fails
  with `engine_out_of_memory` and the Hub carries on. An engine before 0.43.2 does
  not read the flag: it then runs uncapped, and the Hub says so once at startup.
  Engines after 0.55.0 analyze on one thread under this cap, and on one per core of
  the CPU limit without it. `hub.analysis.engineThreads` (`RAYON_NUM_THREADS` outside
  the chart) sets another count: every thread counts against the cap, so raise both.
- **The Hub's.** The chart sets `DOTNET_GCHeapHardLimit` from `hub.gcHeapLimitMiB`
  (832 by default). Past it an allocation of the Hub
  throws instead of growing, and a run whose report does not fit fails with
  `hub_memory_low`. When you set the variable yourself, write bare hexadecimal
  digits, `34000000` for 832 MiB: the NativeAOT runtime ignores a value with a `0x`
  prefix, and the heap then gets the runtime's default.

Without the variable (null in the chart, or a `0x` value) the runtime still caps
the heap, at its default of 75% of the container limit: 768 MiB under 1 GiB, 1,536
MiB under 2 GiB, read on the image. That default leaves no room for the engine:
0.75 x L + 2 x 448 MiB passes L for any limit under 3,584 MiB.

The limit has to hold the sum: the heap, `Workers` runs at the engine's cap, and
`Hub:Analysis:MinFreeMemoryMiB` of margin. The chart's defaults give
832 + 2 x 448 + 256 = 1,984 MiB, under its 2Gi limit. At startup the Hub reads the
cgroup's `memory.max`, and when the heap, `Workers` engine caps and the
`MinFreeMemoryMiB` margin together pass it, it logs a warning (event 1407) with the five
numbers. It starts anyway: collection and the
read API do not depend on an analysis. Without `DOTNET_GCHeapHardLimit`, an applied
engine cap or a container limit, no sum is made: the runtime's default heap is not
summed.

What the engine needs, measured on the 0.43.2 arm64 binary against a stub Tempo
with synthetic traces, 16 reads at a time. A cap in the "stopped" column stopped
the query every time, one in the "passed" column let it through every time:

| Run               | JSON   | Query peak | Stopped under | Passed under | Render peak, 50 embedded traces |
|-------------------|--------|------------|---------------|--------------|---------------------------------|
| 500 x 200 spans   | 49 MiB | 270 MiB    | 352 MiB       | 448 MiB      | 203 MiB                         |
| 100 x 2,000 spans | 97 MiB | 440 MiB    | 512 MiB       | 576 MiB      | 519 MiB                         |
| 500 x 2,000 spans |        | 1,760 MiB  |               |              |                                 |

Between the two columns the outcome changes from one run to the next. At 448 MiB a
run of 500 medium traces passes both steps every time, and a run of 100 traces of
2,000 spans stops with `engine_out_of_memory`.

What the Hub needs, measured on its arm64 image with a stand-in engine that prints
a report, two runs at a time, in a container limited to 1,536 MiB:

| Heap cap                    | Two 49 MiB reports       | Two 97 MiB reports         |
|-----------------------------|--------------------------|----------------------------|
| runtime default, 1,152 MiB  | peak 962 MiB, all passed | peak 1,085 MiB, all passed |
| 384 MiB                     | 5 of 10 failed           |                            |
| 640 MiB                     | 1 of 10 failed           |                            |
| 704 MiB                     | 3 of 20 failed           | 3 of 6 failed              |
| 768 MiB                     | 2 of 20 failed           |                            |
| 832 MiB                     | none of 20 failed        | 4 of 10 failed             |

A peak is the container's `memory.current`, read every 100 ms. Under the default the
runtime keeps what it allocated, so the peak climbs from one pair of runs to the next: 556
MiB after the first pair of 49 MiB reports. The Hub holds a report several times
while it reads it (its read buffer, the copy it keeps, the parser's index), so one
run of a 49 MiB report takes about 400 MiB of heap. Every failure was
`hub_memory_low`, and the Hub kept answering throughout.

## Metrics

`GET /metrics` serves the Prometheus text format. It is written by hand rather
than through a library: nineteen metric families over data the Hub already holds do
not justify a dependency in a service whose only two packages are SQLite.

| Metric                                                                 | Type    | What it answers                                       |
|------------------------------------------------------------------------|---------|-------------------------------------------------------|
| `perf_sentinel_hub_build_info{version}`                                | gauge   | Which version is running                              |
| `perf_sentinel_hub_source_reachable{source}`                           | gauge   | Whether the last poll of a daemon succeeded           |
| `perf_sentinel_hub_source_unreachable_seconds`                         | gauge   | How long it has been unreachable, 0 when it answers   |
| `perf_sentinel_hub_source_last_success_seconds`                        | gauge   | Age of the last successful poll                       |
| `perf_sentinel_hub_source_last_import_seconds`                         | gauge   | When a daemon last pushed. Not a heartbeat, see below |
| `perf_sentinel_hub_source_missed_findings_total{source}`               | counter | Findings that left a polled daemon's ring unread      |
| `perf_sentinel_hub_import_rejected_total{reason}`                      | counter | Imports refused, by reason                            |
| `perf_sentinel_hub_incident_import_rejected_total{reason}`             | counter | Incident imports refused, by the findings reasons     |
| `perf_sentinel_hub_correlation_import_rejected_total{reason}`          | counter | Correlation imports refused, by the findings reasons  |
| `perf_sentinel_hub_detection_import_rejected_total{reason}`            | counter | Detection pushes refused, by the findings reasons     |
| `perf_sentinel_hub_detection_reads_total{source,outcome}`              | counter | Poll passes over a detection ledger, by outcome       |
| `perf_sentinel_hub_detection_rows_total{source}`                       | counter | Detection count rows merged from a polled ledger      |
| `perf_sentinel_hub_analysis_queue_depth`                               | gauge   | Runs accepted and not yet claimed by a worker         |
| `perf_sentinel_hub_analysis_runs{status}`                              | gauge   | Runs currently stored, per status                     |
| `perf_sentinel_hub_recap_jobs{state}`                                  | gauge   | Recap jobs `running`, and `kept` in all               |
| `perf_sentinel_hub_recap_jobs_total{outcome}`                          | counter | Recap jobs started, reused, refused as busy, and how they ended |
| `perf_sentinel_hub_findings{environment,finding_type,severity,status}` | gauge   | Distinct finding signatures stored, per environment   |
| `perf_sentinel_hub_findings_age_seconds`                               | gauge   | Age of the counts behind `findings`                   |
| `perf_sentinel_hub_database_bytes`                                     | gauge   | Size of the database file and its write-ahead log     |
| `perf_sentinel_hub_disclosure_import_rejected_total{reason}`           | counter | Disclosure publications refused, by reason            |
| `perf_sentinel_hub_disclosure_deliveries_failed_total`                 | counter | Webhook deliveries that gave up after their last attempt |

The two disclosure families appear only while disclosures are on, so a Hub without them
scrapes as it did before. `reason` takes eight constants: `unauthorized`, `gate_full`,
`too_large`, `unsupported_media_type`, `malformed_report`, `render_refused`,
`internal_refused` and `conflict`. `render_refused` is the engine's refusal, a hash that does
not recompute or an attestation that names another report. Both counters start from zero at
each start, as the findings import counter does.

`outcome` on the detection reads takes five constants, published from startup for every
polled daemon: `ok`, `aborted`, `unauthorized`, `failed` and `capped`. `aborted` is a
daemon that started a new ledger or turned it off during the pass, or a page in the other form
than a push stored its ledger in meanwhile, and `capped` a ledger
past 128 pages of 5,000 rows, 640,000 rows a pass: three retained days at
`max_signatures_per_day = 150000` plus the 10,000 watched signatures of each come to 480,000.
The next pass goes on from the row a capped one stopped on, so a larger ledger is read whole
over several polls.
A daemon older than perf-sentinel 0.37.0, or with its ledger off, is never read and stays at
zero. `detection_rows_total` counts the rows merged by each pass, not the rows of a page left
out for coming in the other form than its ledger, split by grouping or not, and
the open day is merged again on every poll, so it does not count distinct rows and its
rate is not an intake volume. A pushed ledger counts only its refusals, on
`detection_import_rejected_total`, whose reasons are the findings import's. The three
detection counters start from zero at each start.

Four things the shape is deliberate about.

Only a daemon gets a source series, and only one the Hub has actually observed.
A trace backend is never polled, and a daemon with no `source_state` row has
never been reached at all, so publishing a value for either would assert
something the Hub has not seen. That row is also what retention drops for a
source it stopped attempting, so a long forgotten source goes silent rather
than turning green.

A daemon never polled successfully gets no `last_success` series at all. Zero
would read as "succeeded just now", which is the opposite of never.

`analysis_runs` is a gauge, not a `_total` counter. A run moves between statuses,
and a finished one ages out on `Hub:Analysis:RunRetention`, so every series falls
as well as rises. A run still `pending` or `running` is never purged however old
its row looks, since a worker is about to write to it or already is. Every status
is emitted even at zero, a gauge that vanishes reading as a scrape failure rather
than as "nothing is in that state".

`findings` counts distinct signatures per environment, and the `status` it
carries is the environment's own, computed the way
`GET /api/findings?environment=` computes it: a finding still seen in staging
does not keep production's copy `active`. The series of one environment and
status therefore add up to the findings that read holds for them, across its
pages. `finding_type` and `severity` are free text a daemon sends, so a value
outside the engine's twelve types or its three severities counts under `other`
instead of opening a series of its own. Unlike `analysis_runs`, an empty
combination publishes no series. The zeros would be every environment times
every type, severity and status, nearly all of them empty for good, and the
family is read through `sum()`, where an absent series already is a zero. The
counts are kept for 15 seconds after a count ends, or nine times as long as it took when
that is longer, because the endpoint is anonymous and a count
reads every finding of its environment. A scrape inside that interval is served
the previous counts, and every other family is still computed at scrape time. A
scrape waits at most five seconds for a new count. Past that it gets the previous
counts while the count finishes for a later scrape, and
`perf_sentinel_hub_findings_age_seconds` says how old they are. A count grows with
the signatures stored, so without that bound a store of millions of them made it
outlast Prometheus' 10-second `scrape_timeout`, and every family went missing with
it. The nine-fold pause keeps a slow count from occupying the database more than a
tenth of the time: on a page cache smaller than the database, each count reads it
from disk again, and the imports compete with those reads.

`perf_sentinel_hub_database_bytes` is read from the file system, the database file
plus its write-ahead log. A full volume refuses every write but still reads, so the
scrape keeps answering with it in the case it exists for. Alert
on its growth against the volume rather than on the kubelet's volume metrics alone: a
Hub whose database fills stops storing anything, and its sources then show
`database_full` as their last error, a code about the Hub's own volume and not about
the daemon, which answered.

A daemon that first sees more than `Hub:NewSignaturesPerHourWarning` signatures in an
hour, 1000 by default, is flagged on `/api/sources` and logged once until it falls back
under. A healthy fleet settles on a stable set of signatures, so a source that keeps
minting new ones is putting something unique per trace into a signature, and the Hub
stores a row per signature it gets. The check runs every five minutes and skips a
source whose findings all date from the last hour, as on a first contact. 0 turns it
off.

Cardinality is bounded by configuration. `source` takes the ids in
`Hub:Sources`, fixed at startup and restricted to 1 to 64 ASCII letters, digits,
`.`, `_` or `-`. `environment` takes the environments of those same sources,
which are refused a control character at startup and escaped on the way out.
The run `status` takes six constants. `findings` holds at most
environments × 13 × 4 × 3 series: twelve types, three severities, an `other`
bucket on each, and three statuses. Nothing a caller sends reaches a label, and
nothing a daemon sends reaches one unfolded.

The endpoint carries no authentication and stays open under `Hub:Auth`, so the scrape
needs no session. Without `Hub:MetricsPort` it answers on the Hub's own port, which it
shares with the launcher: a proxy opened for the browser serves `/metrics` as well unless
the path is excluded. Keep it behind whatever fronts the rest of the Hub.

`Hub:MetricsPort` (Helm `hub.metricsPort`) gives it a port of its own: `/metrics` then
answers there and nowhere else, and nothing else answers there. It is judged on the port
the connection reached, never on the `Host` header. Access control requires it, see
[ACCESS-CONTROL.md](ACCESS-CONTROL.md). Setting the key does not make the Hub listen on
the port: the chart adds it to `ASPNETCORE_HTTP_PORTS` (`"8080;9464"`), to the container
and to the Service as a port named `metrics`; outside Helm, set
`ASPNETCORE_HTTP_PORTS="8080;9464"` beside `Hub__MetricsPort=9464`. Once started, the Hub
checks the port is one it listens on besides another, and otherwise logs event `2002` at
Critical and stops with exit code 1: the main port would answer and `/metrics` would be
unreachable everywhere, or, the metrics port alone, the probes and the launcher would get
`404`. The chart refuses `8080`. The Ingress keeps routing to `http` only.

The chart leaves the scrape opted into rather than assumed:

```yaml
service:
  annotations:
    prometheus.io/scrape: "true"
    prometheus.io/port: "9464"   # hub.metricsPort; "8080" without it
    prometheus.io/path: /metrics
```

An operator that selects Services (a Prometheus Operator `ServiceMonitor`, a
VictoriaMetrics `VMServiceScrape`) matches the Service on
`app.kubernetes.io/name: perf-sentinel-hub` and scrapes its port `metrics` at
`/metrics`, or `http` without `hub.metricsPort`.

### Consuming it

Four files under [`examples/`](../examples), each validated rather than sketched.

| File                                                                       | Is                                                                     |
|----------------------------------------------------------------------------|------------------------------------------------------------------------|
| [`grafana-dashboard.json`](../examples/grafana-dashboard.json)             | Twelve panels over nine of the nineteen families, importable as it stands |
| [`FR/grafana-dashboard-FR.json`](../examples/FR/grafana-dashboard-FR.json) | The same dashboard with French titles and descriptions                 |
| [`prometheus-alerts.yml`](../examples/prometheus-alerts.yml)               | One rule, checked with `promtool check rules`                          |
| [`prometheus-scrape.yml`](../examples/prometheus-scrape.yml)               | A scrape job for a deployment that names its targets                   |

The engine ships its own dashboard for its own metrics, and the two do not
overlap: no panel here reads a daemon series, and no panel there reads a Hub
one. Import both to watch a fleet and the Hub collecting it.

The two findings panels count and never list. The history of each finding in
Grafana, a table that follows the time picker, is served by the engine's
findings dashboard, `examples/grafana-findings-dashboard.json` in its
repository, rather than by a dashboard of the Hub's. From engine 0.24.0 on, that
dashboard reads `GET /api/findings` through a second Infinity datasource pointed
at the Hub, beside the one pointed at a daemon. [API.md](API.md#read-api)
describes the `environment`, `from` and `to` parameters that read takes. With access
control on, that datasource needs a machine token, sent as `Authorization: Bearer`, see
[ACCESS-CONTROL.md](ACCESS-CONTROL.md#machine-tokens).

### Why there is only one alert

The Hub sits in no production request path, and push is the primary path: a
daemon POSTs its findings and retains and retries coalesced batches. So almost
nothing the Hub can report is worth waking anyone, and an alert that fires on a
condition a reader could have seen on a panel is noise. Four rules were written
and cut:

| Cut                       | Why, and where the condition shows instead                                                                                                                                     |
|---------------------------|--------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|
| A source is unreachable   | It watches the poll safety net, not the push path, so it goes red on a fleet whose daemons are all delivering. The fleet screen and two dashboard panels already draw it        |
| A source has gone stale   | Same blindness, and by the time a day has passed the last-success panel has been drawing the climb for a day                                                                    |
| The analysis queue backs up | Human-submitted work: a depth of 20 is 20 people clicking run. `GET /api/status` shows it to the very person who queued them, and nothing is lost while they wait               |
| Runs were interrupted     | Fires on the most routine event there is, a restart that caught a queued run, and never clears since nothing deletes those rows                                                 |

What survives is the one condition no dashboard can show, because a dead Hub
publishes no series and every panel goes blank exactly like a broken scrape
config.

The import counter is new and still does not earn a rule, which is worth stating
because it looks like it should. `unauthorized` rises when a key expires and
also when anyone at all posts an unknown `source_id`, and the Hub cannot tell
those apart: the only label that would separate them is the caller's own
`source_id`, which is exactly the unbounded value that must never reach a label.
Alerting on it would hand a stranger the ability to page you, and so would
`bad_request`, whose query-string half is checked before the key is.
`gate_full` and `write_timeout` are backpressure a daemon retries through, kept
apart because they name different knobs: too many uploaders at once against a
writer held by the poll or by retention. The reachable-only-with-a-key half of
`bad_request`, like `too_large`, is fixed in the exporter's repo rather than
here. All four belong on the panel, where a
human reads them with the context that tells them apart.

Two gaps remain, worth naming rather than papering over. A push blocked before
it arrives, by a network policy for instance, produces no request and therefore
no rejection, so the counter cannot see the most common breakage, and
`source_last_import_seconds` cannot either, since a daemon with no new findings
pushes nothing and looks identical. Telling those apart needs per-finding
provenance the Hub does not store. And Prometheus holds no list of the sources
that ought to exist, so a daemon the Hub has never reached is silent rather than
alarming, which is a case for the fleet screen.

## Disclosures

With `Hub:Disclosures:ImportKey` set, the Hub takes periodic disclosures from a scheduled job,
see [API.md](API.md#disclosures). Three things change in how it runs.

**Request logs.** A share link's token travels in the request path, and ASP.NET Core's hosting
layer logs every path at Information. `appsettings.json` keeps `Microsoft.AspNetCore` at Warning
in every environment, and while disclosures are on the Hub also sets
`Microsoft.AspNetCore.Hosting` to Warning in code, so no token reaches its own logs. The ingress
controller's access log still records each path, tokens included: keep it as private as the
links, or strip `/share/` paths from it. A token is revoked from the launcher or with
`DELETE /api/disclosures/{id}/share-links/{linkId}`.

**Webhooks.** Deliveries run every 15 seconds and resume after a restart. A webhook URL never
reaches a log line, the HTTP client's own request logging included, since a chat webhook URL
carries its own secret. A delivery that gives up after 8 attempts counts on
`perf_sentinel_hub_disclosure_deliveries_failed_total` and can be sent again from the launcher.

**Log events.**

| Event  | Level       | Says                                                                       |
|--------|-------------|----------------------------------------------------------------------------|
| `2401` | Information | A disclosure was published, with its organisation, period and whether it rendered |
| `2402` | Warning     | Share-link download counts could not be written and are lost                |
| `2403` | Warning     | A webhook could not be reached, by name. The delivery is retried            |
| `2404` | Warning     | A delivery gave up after its last attempt                                   |
| `2405` | Warning     | A delivery pass failed as a whole. The next one retries                     |

## Recap reports

With `Hub:Recaps:Subscriptions` set, the Hub freezes the recap of each closed period into a stored
report and delivers it, see [CONFIGURATION.md](CONFIGURATION.md#recap-reports) for the keys and
[API.md](API.md#recap-reports) for the routes. A Hub with no subscription generates nothing and
sends nothing.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="https://raw.githubusercontent.com/Institut-du-Numerique-Responsable/PerfSentinelHub/main/docs/diagrams/svg/recap-flow_dark.svg">
  <img alt="What the recap reads, what it computes, and where it goes: the screen, a frozen report, webhooks and e-mail, Jira" src="https://raw.githubusercontent.com/Institut-du-Numerique-Responsable/PerfSentinelHub/main/docs/diagrams/svg/recap-flow.svg">
</picture>

**When a report is generated.** A pass runs every 15 seconds. For each subscription and each of
its cadences it looks at the last closed period only: yesterday, last week or last month, in UTC.
The report is due once every source that read a ledger during the period holds a sealed row for
the period's last day, which the daemon writes after its UTC midnight, or once `Hub:Recaps:MaxDelay`
(six hours by default) has passed since the period ended, whichever comes first. A report
generated past that delay says which days were still open, and reads incomplete. The table holds
one report per subscription, cadence and period, so a restart or a second tick adds nothing.
Periods missed while the Hub was down are not generated afterwards, except the last closed one.
A subscription added to the configuration gets the report of its last closed period at the next
tick that finds it due, not at the end of the current period.

**What is sent.** A report whose period moved nothing is archived and sent nowhere. A report
that moved is delivered to each webhook and each e-mail address of its subscription, once. The
webhook and the mail carry the management view only, and the engineering view is a link to the Hub,
which stays behind its sign-in. Neither names the endpoint of a row nobody labelled, and both show
each action owner by name, without the e-mail or account behind it (see
[API.md](API.md#recap-reports), The page).

**Deliveries.** They run in the same 15 second pass and resume after a restart. A 2xx settles a
webhook; any other answer, a redirect included, and silence are retried with a backoff that starts
at 30 seconds, doubles and stops at one hour, and a delivery gives up after 8 attempts. An e-mail
is settled by the relay's 250. A 5xx from the relay fails it at once, since retrying a refusal
only repeats it, and a 4xx or silence is retried like a webhook. After the first silence of a
pass the other e-mails wait for the next one, so a dead relay costs one timeout of 60 seconds
per pass, and the generator and the webhooks behind it wait that long as well. Nothing here
counts on a Prometheus metric: the events below are the signal.

**No DNS record.** The Hub hands each message to the relay set in `Hub:Recaps:Smtp:Host` and never
looks up a recipient's mail server, so it needs no MX, SPF or DKIM record of its own. Send from an
address the relay already sends for, and the relay's records cover the Hub's mail.

**What never reaches a log.** A webhook is named, never given by URL, and its secret is not
logged. An e-mail address is not logged either: a delivery that gives up says "an e-mail address".
The relay's host, user name and password stay out of the log too, and the HTTP client's own request
logging is off, as for disclosures.

**Size.** A tech snapshot holds the 5,000 costliest ranked findings of its period and at most 5,000
moves per movement list, and is stored per
subscription, cadence and period for the whole of `Hub:Recaps:Retention` (a year by default).
Size the disk accordingly: a daily subscription over a busy fleet stores a snapshot a day.
Reports leave on the daily retention worker, on `generated_at_ms`, and their deliveries leave with
them. When the last subscription is removed from the configuration, the rows still pending stay
pending until retention purges them: the delivery pass only runs while a subscription is declared.

**Log events.**

| Event  | Level       | Says                                                                                               |
|--------|-------------|----------------------------------------------------------------------------------------------------|
| `2501` | Information | A report was generated, with its subscription, period, whether it is complete and whether it moved |
| `2502` | Warning     | A recap webhook could not be reached, by name. The delivery is retried                              |
| `2503` | Warning     | The SMTP relay could not be reached. The e-mails are retried                                        |
| `2504` | Warning     | A recap delivery gave up, or the relay refused it for good                                          |
| `2505` | Warning     | A recap pass failed as a whole. The next one retries                                                |
| `2506` | Warning     | One subscription's report could not be generated. The others went on                                |
| `2507` | Information | A recap job finished, with its period, its total time and the time of each step                    |
| `2508` | Warning     | A recap job failed. The screen that follows it says so                                             |
| `2509` | Warning     | `Hub:Recaps:MovementThreshold` is still set. It is ignored: recap trends read a statistical test   |

## Jira link

With `Hub:Jira` set, see [CONFIGURATION.md](CONFIGURATION.md#jira-link) for the keys and
[API.md](API.md#the-jira-link) for the routes, the Hub reads Jira once at start and then every
`Hub:Jira:PollInterval`, five minutes by default. Jira sends it nothing, the Hub takes no
webhook, so what it knows of a ticket is what it read last. A Hub with no `Hub:Jira` runs none of
this.

**A pass.** It does, in this order:

1. It turns manual again the actions whose ticket Jira never answered for, once their reservation is
   older than 10 minutes. The action keeps its status.
2. It attaches to each linked action the twins and the lineage successors first seen after the
   link, so that a finding whose diagnosis switched stays under the same ticket.
3. It reads the tickets of the actions that follow one and are not done, plus those done for less
   than 30 days, which is what lets a ticket reopened in Jira reopen its action. It searches 50
   keys at a time. A key the search does not return is read alone: that follows a ticket moved to
   another project, which has a new key, and tells a ticket Jira no longer shows, whose link
   becomes `broken` and whose action keeps its last status and turns manual.
4. It gives each action the status of its ticket (`new` reads to do, `indeterminate` in progress,
   `done` done), appends an event by `jira:<key>` for each change, and dates a done action from
   Jira's own date for the change where Jira gives one, see
   [LIMITATIONS.md](LIMITATIONS.md#what-the-jira-link-claims).
5. It posts the engine's verdict on each done action as a comment.

**What the Hub writes to Jira.** A ticket when someone clicks, a `Relates` link when someone
resumes a fix, and the verdict comments. It never moves, edits, closes or reopens a ticket.

**Verdict comments.** One comment per change of verdict on a ticket whose action is done: confirmed,
contradicted, came back. The text is in `Hub:Jira:Language` and carries a link to the Hub when
`Hub:Recaps:PublicUrl`, or else `Hub:Disclosures:PublicUrl`, is set. The Hub records what it posted,
so a restart posts nothing again. A comment Jira did not take is forgotten and tried at the next
pass, which makes the posting at least once: a timeout on the post can leave Jira with the comment
while the Hub tries again, and the ticket then holds it twice. A ticket done for more than 30
days is no longer read, and gets no more comments. A rare finding, seen once or twice in the week
before its action, needs weeks or months of clean days to confirm (see
[LIMITATIONS.md](LIMITATIONS.md#what-a-trend-claims)), so its ticket usually gets no `confirmed`
comment.

**The token expires.** A Cloud API token expires after one year at most, and a Data Center personal
access token has the expiry it was created with. That is the ordinary end of the first year, not a
fault, so put the date in a calendar. From the first pass Jira refuses with a `401`:

- `GET /api/status` says `jira.last_error: "jira_unauthorized"`, and `jira.last_success_at_ms` when
  Jira last answered.
- The recap screen shows a banner: "The Hub can no longer read Jira (token refused, perhaps
  expired) since" the date of the last answer.
- The log holds one warning, event `2701`, for the change, not one per pass.
- "Take", "Assign" and "Resume" answer `502 jira_unauthorized`.
- No action changes status. Each keeps the last one it read.

To renew it, create the new token in Atlassian (the account's API tokens, or the personal access
token of the Data Center account), put it in the Secret under the same key, then restart the Hub
with `kubectl rollout restart deployment/perf-sentinel-hub`: the pod reads the token at start and
does not roll when only a Secret changes. The next pass clears the banner and `last_error`, and logs
event `2702`. A `jira_forbidden` is the account losing a permission on a project. A
`jira_unreachable` is the network, a proxy or a private CA the Hub does not trust: set
`SSL_CERT_FILE` as for a source, see
[An https source with a private CA](CONFIGURATION.md#an-https-source-with-a-private-ca). A
`jira_rate_limited` is Jira answering `429`: the pass stops before any write, as for the others,
and the next one tries again. "Take", "Assign", "Resume" and "Link to Jira" then answer `503
jira_rate_limited`, reserve nothing, and can be repeated after the `Retry-After` Jira sent.

**A ticket that timed out.** When Jira did not answer a "Take" or an "Assign", the ticket may exist.
The action stays reserved for at least 10 minutes. The first pass after that turns it manual again,
with its status and its owner and no link. "Link to Jira" then attaches the ticket if Jira made it,
and "Take" creates one if it did not.

**The data.** Links, routes, members of an action and the comments already posted sit in the Hub's
SQLite file, so a backup and a restore carry them. Like actions, they are not purged with the
findings they name.

**Log events.**

| Event  | Level       | Says                                                                                                     |
|--------|-------------|----------------------------------------------------------------------------------------------------------|
| `2701` | Warning     | Jira refused the sync or did not answer, with the problem code. Once per change of failure, not per pass |
| `2702` | Information | Jira answers the sync again                                                                              |
| `2703` | Error       | A sync pass failed as a whole. The next one retries                                                      |

## Share card keys

A share card is signed with a key the engine makes the first time someone creates a card
(`perf-sentinel card keygen`); see [CONFIGURATION.md](CONFIGURATION.md#share-cards) for the keys
that turn cards on and [API.md](API.md#share-cards) for the routes. Daemons before perf-sentinel
0.51.0 send no high bound: until they are upgraded, share cards over their days carry no CO2 and
the recap shows no range.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="https://raw.githubusercontent.com/Institut-du-Numerique-Responsable/PerfSentinelHub/main/docs/diagrams/svg/share-card_dark.svg">
  <img alt="A share card prepared by the Hub, signed by the engine, its key published and the card checked" src="https://raw.githubusercontent.com/Institut-du-Numerique-Responsable/PerfSentinelHub/main/docs/diagrams/svg/share-card.svg">
</picture>

**Where the key lives.** The private key is a file, `card-keys/<fingerprint>.pk8`, in the
directory that holds `Hub:DatabasePath` (`/data/card-keys/` with the chart). The directory is
readable by the Hub's user only (mode 0700) and so is each file (mode 0600). The public key and
its dates sit in the database, table `card_keys`.

**Backup does not carry it.** `backup` copies the database, so it carries the public keys and
their dates, never a private key. To keep signing with the same key after a restore, copy
`card-keys/` beside the backup and put it back beside the restored database. Without it nothing
breaks: the next card retires the old key, makes a new one and signs with it. The old public key
stays published with its end date, so every card signed before still verifies.

**Rotation and revocation.** An administrator (`access.admin`) rotates the key, which retires the
current one, deletes its private file and makes a new one. Revoking a key also retires it and
deletes its file. On the check page, every card the key signed then reads as revoked, whatever its
date, because the date on a card is written by whoever holds the key. Revoking asks for the first
day the key may have leaked. That day is published with the key as `revoked`, and tells readers
since when the key may have been exposed, not when it was withdrawn. Revoke a key that may have
leaked, and rotate one that did not, since rotation keeps the cards it signed attached. A retired
key can be revoked as well. After revoking, replace the key's DNS TXT line with the new one that
carries `revoked=`, not only the well-known file: the check page on perf-sentinel.dev reads the
DNS line only and keeps printing the card as signed until that line changes, while
`verify-card --online` reads both.

**Publishing the lines.** A card names its signer's domain (`Hub:Cards:Domain`); a reader checks
it against what the domain publishes. `GET /api/cards/keys` answers both forms, ready to copy:
one TXT record per key under `_perf-sentinel.<domain>`, and the `/.well-known/perf-sentinel-key`
file to serve at `https://<domain>/`. Publish them again after each rotation or revocation, and
keep the lines of retired keys: removing one makes the cards it signed unverifiable. Without a
domain, cards are made all the same, and `record_name` is null since there is nowhere to publish.

## Backup

`first_seen` history is the one thing the Hub stores that nothing upstream can
reconstruct. The daemon's ring buffer forgets, so losing the volume loses the timeline.

The binary ships a `backup` command that snapshots the live database with SQLite
`VACUUM INTO`, safe next to the single writer thanks to WAL. It reads `Hub:DatabasePath`
from the same configuration as the server, refuses to overwrite an existing destination,
and removes its partial file when the copy fails.

The snapshot is a full copy written onto the same volume, so keep at least the database's
own size free on the PVC before starting one. The chart default is 1Gi total. That size
grows with the observation days the Hub keeps, one row of about 300 bytes per finding,
daemon and observed day for the length of `Hub:Retention`: 2,000 signatures seen daily on
three daemons at the 180-day default come to roughly 300 MB, so size the volume for the
fleet rather than for the default. Detection rows stay longer, 1,100 days by default
(`Hub:DetectionRetention`), one row per signature, grouping, ledger and day. On a grouped
fleet a signature seen in several namespaces takes a row in each: 2.4 times as many rows as
signatures were measured on one fleet, and up to 6.4 times is possible. At about 300 bytes a
row with its index, a source with 25,000 rows a day adds about 8 MB a day, and one with 66,000
about 20 MB: over the 1,100-day default that is about 9 GB and 22 GB for each source, while
the chart's 1Gi default fills in about four months at 8 MB a day and seven weeks at 20 MB.
Size the volume for that, or shorten `Hub:DetectionRetention`. Disclosures add their
files: the report, the attestation, the bundle and the PDF are kept in the database, never
purged, so the backup carries them and grows with each one published.

```bash
kubectl exec deploy/perf-sentinel-hub -- /app/PerfSentinelHub backup /data/hub-backup-20260826.db
```

Date the filename. The overwrite guard makes a fixed path fail on the second run, and the
chiseled runtime image has no shell to delete a leftover with.

### Getting the file off the cluster

`kubectl cp` cannot pull from the Hub pod, which has no tar inside. Mount the same PVC in
a short-lived helper pod, copy from there, and remove the snapshot from that pod.

The volume is `ReadWriteOnce`, so pin the helper to the node the Hub pod runs on. Run it as
the Hub's own uid so it can read and delete the files, and give it the security context a
`restricted` namespace demands:

```bash
NODE=$(kubectl get pod -l app.kubernetes.io/name=perf-sentinel-hub -o jsonpath='{.items[0].spec.nodeName}')
kubectl apply -f - <<EOF
apiVersion: v1
kind: Pod
metadata:
  name: hub-backup-fetch
spec:
  nodeName: ${NODE}
  securityContext:
    runAsNonRoot: true
    runAsUser: 1654
    runAsGroup: 1654
    seccompProfile: { type: RuntimeDefault }
  containers:
    - name: fetch
      image: busybox:1.37
      command: ["sleep", "3600"]
      securityContext:
        allowPrivilegeEscalation: false
        capabilities: { drop: ["ALL"] }
      volumeMounts: [{ name: data, mountPath: /data }]
  volumes:
    - name: data
      persistentVolumeClaim: { claimName: perf-sentinel-hub }
EOF
kubectl cp hub-backup-fetch:/data/hub-backup-20260826.db ./hub-backup.db
kubectl exec hub-backup-fetch -- rm /data/hub-backup-20260826.db
kubectl delete pod hub-backup-fetch
```

Locally, `make backup DB=/path/to/hub.db DEST=backup.db` wraps the same command.

## Restore

Replace the database file while the Hub is fully stopped. Scale the Deployment to zero and
wait for the pod to actually terminate before touching the volume, since graceful shutdown
can take tens of seconds:

```bash
kubectl scale deploy/perf-sentinel-hub --replicas=0
kubectl wait --for=delete pod -l app.kubernetes.io/name=perf-sentinel-hub --timeout=120s
```

Then, from the helper pod, copy the backup over `/data/hub.db`, delete any stale
`hub.db-wal` and `hub.db-shm` next to it, and scale back up.

## Machine tokens

With access control on, CI jobs and dashboards read the Hub with a machine token, see
[ACCESS-CONTROL.md](ACCESS-CONTROL.md#machine-tokens). Issue one token per team, granted
only that team's projects through a findings-only role: a token in a shared tool serves
its whole scope to everyone who uses the tool.

- **Revoke** a token by removing its entry from `hub.access.machineTokens`. The ConfigMap
  checksum changes and the pod rolls, so the token stops working at once.
- **Rotate** a token by updating its Secret, then
  `kubectl rollout restart deployment/<release>`. The chart cannot hash a Secret it does
  not own, so a changed Secret alone rolls nothing. The same holds for the OAuth client
  secret and the source keys.
- An entry past its `expiresAt` is refused at every request with the `401` an unknown
  token gets, and logged at startup as a warning (event `2001`, naming the token, never
  its value). It never stops the Hub.

## Terminal tokens

Developers sign the CLI in with `perf-sentinel login`, which needs
`hub.auth.trustedProxyNetworks` set to the ingress controller's pods alone, see
[AUTHENTICATION.md](AUTHENTICATION.md#terminal-sign-in). A token is revoked from the
launcher (its holder on Your access, an admin on Coverage) or by `perf-sentinel logout`, and ends with the session that approved it
anyway. The table and the pending codes need nothing from an operator: expired tokens
leave with the daily retention pass, and pending codes live in memory, so a restart only
cancels the logins in flight. Events, at Information unless stated, never with a code or a
token:

| Event | When |
|-------|------|
| `2010` | A terminal sign-in was approved, logged at the click even if no terminal collects the token: who, their subject, the requesting address, whether it came from another network than the approving browser |
| `2011` | A terminal sign-in was denied |
| `2012` | A terminal token was revoked: by whom (its holder, through `/auth/revoke`, or a subject from the access page), its owner and id |
| `2013` | Warning: a code was refused because too many are pending, from that address (10) or in all (200) |
| `2014` | Warning, at startup with access on: terminal sign-in is off because `Hub:Auth:TrustedProxyNetworks` is empty |
| `2015` | The terminal collected the token of an approved sign-in: the token id, the requesting address, who approved it and their subject |

## Local accounts (break-glass)

A local account signs in on the Hub's own page while the provider is down, see
[AUTHENTICATION.md](AUTHENTICATION.md#local-accounts). Its password never reaches the
values, a command line or the Hub's log: the Hub holds only its hash, from a Secret.

**Creating one.**

1. Hash the password with the image. `hash-password` reads it from stdin, never from an
   argument, and prints the hash alone; the password holds 15 to 1,024 characters.

   ```bash
   printf 'Password: ' >&2; IFS= read -rs password; echo
   printf '%s\n' "$password" | docker run --rm -i ghcr.io/institut-du-numerique-responsable/perf-sentinel-hub:<version> hash-password > ops.hash
   unset password
   ```

   The first line works in bash and zsh; `IFS=` keeps leading and trailing spaces, which
   sign-in compares as typed. `printf` is a shell builtin, so the password appears in no
   process list. From a
   running Hub, `kubectl exec -i deploy/perf-sentinel-hub -- /app/PerfSentinelHub hash-password`
   reads stdin the same way. On a terminal of its own, `hash-password` asks twice without
   echoing.
2. Store it, then delete the file:
   `kubectl create secret generic perf-sentinel-hub-break-glass --from-file=ops=ops.hash`.
   The hash is not the password, but keep it as private: 600,000 iterations slow an
   offline guess, they do not stop one.
3. Declare the account and give it a group, then `helm upgrade`:

   ```yaml
   hub:
     access:
       adminGroups: ["/hub-admins", "internal:break-glass"]
       groups:
         - { name: break-glass, members: ["local:ops"] }
       localAccounts:
         - { name: ops, secretName: perf-sentinel-hub-break-glass, secretKey: ops }
   ```

Keep the password in the team's vault, and test the account once, through
`/auth/sign-in`, while the provider still works.

**After every use, rotate it.** Hash a new password, replace the Secret, then
`kubectl rollout restart deployment/<release>`: the chart cannot hash a Secret it does not
own, so a changed Secret alone rolls nothing. The restart ends every session of the
account. Terminal tokens it approved live until their expiry, 8 hours at most: revoke them
from the launcher's Coverage screen.

```bash
kubectl create secret generic perf-sentinel-hub-break-glass --from-file=ops=ops.hash \
  --dry-run=client -o yaml | kubectl apply -f -
kubectl rollout restart deployment/perf-sentinel-hub
```

**Removing one.** Delete its entry and its `local:<name>` member. The ConfigMap checksum
rolls the pod, and the account's sessions end at their next request.

**Throttled.** Five failures from one address for one name start a backoff, from 30
seconds up to 15 minutes, and one address hashes at most 5 times a minute. There is no
lock to clear: an attacker's failures slow their own address, not the operator's. The
state lives in memory, so a restart clears it.

| Event | When |
|-------|------|
| `2020` | Warning: a local account signed in, with its name and the client address |
| `2021` | Warning: a local sign-in was refused, with the account (`(unknown name)` for an undeclared one, never what was typed), the client address and the consecutive failures |

## Rolling back with access control on

Never roll the image back below the release that enforces access control while
`hub.access.enabled` is `true`. Earlier builds ignore the `Hub:Access` keys and nothing
checks for a newer configuration, so they **fail open**: `/api/findings` is anonymous
again and every session sees every record. `Hub:Auth:RequiredGroups` still holds in
those builds, back to the release that added it, so only its members sign in. Set
`hub.access.enabled: false` first, as a deliberate decision, then roll back.

Rolling back below the storage release (schema version 9) and forward again is safe for
the data: every start fills in the attributes, the per-source service and the incident
pairs an older build left out.

## Rolling back below the per-grouping detection ledger

Do not roll the image back below the release that counts detections per grouping (schema
versions 25 and 26) on the database it upgraded. An older build's detection upsert names a
conflict target, signature, source, ledger and day, that no longer matches the five-column key
of `detection_counts`, so every detection page it pushes or polls fails to store. A downgrade
needs the backup taken before the upgrade: stop the Hub, restore that backup as in
[Restore](#restore), then start the older image. What the Hub stored since the upgrade is lost.
Restart the daemons afterwards: one that had its split pages accepted keeps retrying the
per-grouping route until it restarts, then falls back to the older route and sends its
retained days again.

## Schema version 28 and rolling back to 0.25.1

Schema version 28 adds five nullable columns to `detection_days`, the day's high bound, energy
models, traces analysed and N+1 threshold and window, and creates the empty
`detection_day_services` table. Neither step reads the existing rows, so the upgrade takes the same
time on any database. Rolling back to 0.25.1 on the upgraded database is safe: that image names
the columns it writes and leaves the new ones alone. It does not know `detection_day_services`, so
the rows there outlive the retention until the next upgrade purges them. The days it stores carry
no high bound, and it keeps raising a stored day's low bound without touching the high one. The
recap and the share cards show no range over a day without a high bound or with its low bound
above its high one.
