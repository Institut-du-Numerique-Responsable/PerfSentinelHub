# Limitations

Everything here is stated somewhere else in these documents, next to the feature
it constrains. This page gathers it so you can read the boundaries in one pass
before deploying, rather than discovering one at a time.

## What the Hub declares rather than measures

`Environment` and `RetentionHours` are taken from configuration as written and
never checked against anything. A misconfigured deployment can label production
as staging, and nothing contradicts it. The launcher marks the declared half of
a row with a dashed outline. See [CONFIGURATION.md](CONFIGURATION.md).

A trace backend is never polled. Only a daemon is, so a Tempo or Jaeger query
source shows no producer version and no last success. That is the design, not a
fault.

## What a poll can and cannot tell you

The perf-sentinel 0.11.x daemon caps `/api/findings` at 1,000 rows. The Hub uses
that exact cap and warns when it is reached, because the snapshot may be
incomplete, unless the daemon pushes to the Hub and a findings push landed in the last
two hours (see DEPLOYMENT.md). High-volume coverage needs the bounded push exporter, not the poll.

A poll that omits a finding does not resolve it. The daemon's ring buffer may
have evicted it, so missing is not the same as gone. Only retention removes a
row.

The Hub records which days each source observed a finding, and that record
starts the day the version that writes it is deployed. Nothing is backfilled:
for an earlier day the Hub holds only a finding's `first_seen` and `last_seen`,
not the days in between. A source's own copy of a finding starts the same way,
at its first observation after the upgrade.

A `from` and `to` window on `/api/findings` matches whole days, cut at midnight
UTC on the Hub's clock, so a window narrower than a day still lists whatever a
source observed at any hour of that day. Presence is assumed where nothing was
recorded: between a source's `first_seen` of a finding and the first day the Hub
recorded for it, and up to its `last_seen` for a pair with no recorded day at
all, which is every pair of a database that predates the record. Without that
rule an upgraded Hub would read as empty over its whole past. With it, a finding
that went away and came back before its first recorded day reads as continuous.

Retention (`Hub:Retention`) removes a recorded day while the finding itself can
stay, and the first recorded day does not move. A window that falls wholly on
removed days after that first one therefore lists nothing, even for a finding
present all along.

The Hub mirrors each daemon's active acknowledgments and never owns them. The
mirror is as fresh as the last poll of that daemon, unless an ack relayed
through the Hub refreshed it since, so an ack taken or revoked at the daemon
itself shows at the next poll. A daemon below 0.24.0 is never asked, because it
cannot list its CI baseline, and its findings are judged on their envelope
alone, as before.

A daemon listing 1,000 acks or more has reached its own cap, and the Hub files
that read `truncated`. The acks it did list appear in `acks`, but a listing with
a missing tail cannot say a finding is not acknowledged, so it does not decide
`include_acked=false` and that source falls back to the envelope.

The ack relay writes a runtime ack at one daemon, the one behind the source
named in the route. A finding three sources carry takes three acks, and nothing
fans one out. An ack held by a daemon's CI baseline cannot be revoked through
the relay, nor through the daemon's own API: the daemon answers `404`, and the
baseline changes by editing its file under review. A revoke is relayed for a
finding the Hub holds at that source, or for an ack it mirrors from it. Once
retention has removed the finding, its ack can be revoked from the Hub only
after a poll has listed it, which never happens with a daemon below 0.24.0. See
[API.md](API.md#ack-relay).

Reachability is one-directional. A daemon pushing successfully proves it can
reach the Hub, not that the Hub can reach it, and only a successful poll clears
`unreachable_since_ms`. A source whose push arrives while its poll fails still
reports `unreachable_since`. See [OPERATIONS.md](OPERATIONS.md).

## What a correlation claims

A correlation is a repeated co-occurrence, not a cause: two findings that keep
firing within the daemon's configured lag of each other, which does not say
that one provokes the other.

Since perf-sentinel 0.52.0 a daemon publishes a pair only when its q-value is at most its
`fdr_alpha`, 0.05 by default, and the pair co-occurred at least `min_co_occurrences` times, 5 by
default (a `min_confidence` above 0, deprecated, still adds a floor on the trigger rate). A pair
from an older daemon was published on a floor on its trigger rate, 0.7 by default, and carries no
lift and no q-value, which the screen shows as a dash. A lift is also missing when the daemon
expected no co-occurrence for the pair, and it then marks the test approximate. The Hub shows three
figures:

- the trigger rate (`confidence`) is the share of the first finding's occurrences that the second
  one followed within the lag. Since perf-sentinel 0.52.0 a burst, occurrences of the first finding
  less than the lag apart, counts once, so this is a rate per burst and not per occurrence;
- the lift is the number of co-occurrences seen divided by the number the daemon expects if the two
  findings fired independently within each 30 s stratum, so 1 is what chance gives and 4 is four
  times more;
- the q-value is the false discovery rate at which the pair would be published: at 0.05, no more
  than about one pair in twenty among those published at that level is expected to be a
  coincidence, within one snapshot of the daemon's window and under the conditions the engine's
  limitations give, linked below.

An episode keeps the highest lift and the lowest q-value of its pushes, and the correlations screen
shows a pair's highest and lowest over its episodes. A ≈ after the q-value of an episode says the
latest test of the pair was approximate. Four limits follow:

- the q-value depends on the number of pairs the daemon tests, which moves as findings enter and
  leave its window, so a pair close to `fdr_alpha` can disappear and come back with no change in its
  own counts. The rule that closes an episode after its gap with no co-occurrence turns each return
  into one episode or several, and an absence does not show that the coupling stopped;
- two findings that both rise at the same traffic peak can coincide with no coupling between them.
  The daemon tests each 30 s stratum of its window apart, which reduces this and does not remove
  it, and a coupling confined to a single burst cannot be told from a shared one. The
  [engine's limitations](https://github.com/Institut-du-Numerique-Responsable/perf-sentinel/blob/main/docs/LIMITATIONS.md#cross-trace-correlation) describe this blind spot;
- the q-value bounds the expected share of false pairs only while the daemon's p-values do not come
  out too small. Four cases do not guarantee that, with perf-sentinel 0.58.3 too: a first finding
  locked on the end of its 30 s strata, one with more than 200 counted occurrences, findings
  stamped in the future, and periodic findings. Two unrelated jobs with the same period coincide
  every time when their phases fall within the lag;
- a daemon older than perf-sentinel 0.58.3 can publish unrelated pairs when the first finding fires
  in bursts, or steadily with less than the lag between two occurrences: it counted too many of
  them, and the p-value came out too small. After the upgrade the counts of such findings go down
  and those pairs are no longer published, but the episodes already pushed stay in the Hub with
  their figures until retention removes them.

## What an incident link level claims

A link level is a suspicion to check, not a cause. Its intensity signal compares a finding's
share of the incident's frozen findings in the window with its share of those same findings
over the covered days before, so a busy hour, which raises every count alike, does not read as
a spike. Three things follow:

- the share is taken among the incident's own known findings: the only known finding of an
  incident has no share to compare (`intensity_alone`), and a finding that usually makes up most
  of them can only rise so far, at most the inverse of its usual share;
- when the usual large findings are quiet in the window, the others weigh more and can read as
  more intense than their own counts would;
- since the detection ledger is counted per grouping, a frozen finding is compared with its own
  grouping's history: a narrowed incident, whose alert names a namespace, reads its findings
  against that namespace's past, not the whole source's. Below-threshold passes stay counted per
  signature.

The intensity is a ratio of two shares, not a test, and each share comes from one collector: the
window's from the findings the daemon froze on the incident, the usual one from the detection
ledger. The two scales cancel, which is why a busy hour does not move it. Where the window's share
cannot be told, the intensity reads unknown (`intensity_unknown`) and the finding weighs in
neither total: a frozen row whose `seen_count` is absent, not an integer or not positive does
that, as does any signature of the incident with such a row. A finding new to the ledger still
reads `intensity_new` whatever its `seen_count`. Rules before version 6 counted such a
row as seen once, so every incident they assessed is assessed again, once.

The cut-offs are ranking heuristics the product chose, not results of a test. An intensity of at
least 1.5 times the usual share reads medium and of at least 3 times high (`MediumIntensityRatio`,
`HighIntensityRatio`); with a compatible mechanism, a saturation of 0.9 or more lifts a medium
signal to high (`SaturationBoost`). A recurrence reads high from 2 earlier incidents
(`RecurrenceMinEarlier`), with the finding in half of them or more (`RecurrenceHighShare`) and
in at least twice the share of covered days it is usually seen on (`RecurrenceHighFactor`).
None of them claims more than an order in which to look.

The move to counts per grouping takes a few days to settle, and the daemon's upgrade is the one
that counts:

- while none of an incident's covered days was sent split, every finding of the incident reads
  its signature's sum over every covered day, as before the split, so a source whose daemon does
  not split yet keeps its usual shares. Once one of them was, as soon as one frozen finding
  carries a grouping, the whole incident reads only the split days, its findings without a
  grouping too: on a grouped fleet that is every incident, not only the narrowed ones, and the
  per-grouping comparison then improves day by day up to the 7-day baseline;
- an incident assessed before the upgrade is assessed again once under version 6, split day or
  not. One whose seven covered days all predate the first day its daemon sent split reads the
  same baseline as before, so its levels move only where a `seen_count` was unknown;
- the intended order is the Hub first, then the daemon. A daemon upgraded before the Hub finds
  no per-grouping route, falls back to the older one and keeps pushing per-signature totals
  until it restarts, even once the Hub is upgraded: restart the daemon after upgrading the Hub.
  Until then the Hub keeps that ledger per signature, its poll included, so its totals stay
  whole;
- a ledger is never stored in both forms: one whose counts came per signature first reads per
  signature to its end, and one that came split reads split. A page of the other form adds no
  count, and the poll brings those counts in the ledger's form while the daemon still holds the
  day.

## What `status` and `lineage` claim

`status` is a presumption, not a verdict. It is derived at read time from data
the Hub already holds, and `likely_resolved` means the endpoint still heartbeats
without the finding, not that someone fixed it.

Lineage links a mutated signature to its predecessor only when exactly one
stored finding matches. Ambiguity records nothing, because naming one of several
candidates would be a guess. See [API.md](API.md).

`last_seen` is the source daemon's last detection, cut to the Hub's clock when the
daemon's runs ahead. A daemon clock running behind is not corrected, so its findings
age early by the same amount. A producer that omits `stored_at_ms` is dated by the
poll that read it, which keeps such a finding `active` for as long as its ring holds
it.

## What a detection count claims

A read of `/api/findings` with `from` or `to` serves how many times the daemons
detected each finding, from the detection ledgers of perf-sentinel 0.37.0 and later.
The count is exact only when `detections_complete` is true. Otherwise it is a lower
bound, the sum of what is known, with its reasons in `detections_gaps`. Null means
nothing is known, never zero. See
[API.md](API.md#what-the-hub-adds-to-a-finding).

A detection is a finding the daemon emits, counted before its ring, its acks or its
push see it. An acknowledged finding still counts, as its waste still counts in
`io_waste_ratio`. One trace can yield several findings of one signature, a redundant
call with different parameters, a fan-out or serialized group per parent, several
grouping values, and each counts. Slow findings across traces count with 0 avoidable
I/O. A trace fragment analyzed again after its window evicted it counts as the
detector emitted it. `seen_count` keeps its meaning, the detections the daemon's ring
still retains, and is not a volume.

A daemon keeps its ledger in memory only, so every stop, clean or not, is a gap: the
day a ledger starts and the last day of a stopped one read `restart`. The Hub adds a
source's successive ledgers up. A daemon read by poll alone loses what it counted
between the Hub's last read and its stop. A daemon that pushes sends a last round as
it drains.

Nothing is extrapolated. Under sampling or shedding the count is what the daemon
analyzed, and the Hub serves the lowest sampling rate of the counted days as
`detections_sampling_rate`. A consumer that extrapolates from it should say so. Some
losses have no signal at the daemon: an ingest refused with a `413`, an oversized
gRPC message, the JSON socket and the per-trace truncation. A day can therefore read
complete while traces never reached the detector. Spans that an SDK or an exporter
drops under load never reach the daemon either, so even a complete count is a lower
bound of what the application did.

From perf-sentinel 0.51.0, each day also carries the traces the daemon analyzed, the
traces of each service, the N+1 threshold and window it applied, the energy models
that priced its carbon and the high bound of that carbon. The engine keeps at most 256
service names apart per day and adds the traces of the others, and of names it cannot
track, under `_other`. A trace counts once for each service it crosses, so the
per-service counts can add up to more than `traces_analyzed`. The Hub refuses a page
with a day of more than 1,025 service keys, its own defence ceiling above the engine's
257. Successive pages of a day merge by keeping the maximum, and of two lists of energy
models the one whose labels, joined, make the longer string is kept, the one that sorts
last when they are the same length. The energy models and the high bound feed the
recap's range and basis, below. The Hub stores the trace counts, the per-service counts and the
N+1 threshold and window, and reads a count against them: the recap's trends and the
confirmation of done actions divide detections by that traffic and set aside a comparison whose
threshold moved (see [What a trend claims](#what-a-trend-claims)).

A poll reaches one pod per request, so several pods behind one Service cannot all be
read. Two polled ledgers of one source alive at once read `multi_instance`, and that
source is never complete. Give each pod its own source, or let each pod push: pushed
ledgers add up without the reason. The overlap compares the daemon's `started_ms`
with the Hub's read time, so a daemon clock running behind the Hub's can make a
restart read as `multi_instance`.

The window counts whole UTC days on the Hub's clock, from the day of `from`, never
before the day retention keeps, to the day of `to`, never after the Hub's day. Days
before the upgrade have no row and read as unknown. With access patterns, a source
that counted a finding without holding a copy of it is listed only to a caller who
reads that whole source, and a scoped read reaches only findings with at least one
copy in scope. A source removed from `Hub:Sources` drops out of the count, since the
Hub has no name to serve for it.

## What a recap claims

The avoidable volume of the recap is counted from traces, not modelled: it adds up the
extra I/O the ledgers counted for each ranked finding. It is a lower bound when traces are
sampled, shed or lost on the way, as above. It is also a sum over findings that can
overlap, since one call can count in an N+1 finding and in a redundant one. The findings'
`extra_io_ops` are not deduplicated the way a window's `avoidable_io_ops` is, so the volume
can exceed what the windows counted.

The carbon figure of the recap is an order of magnitude, never a measurement. It prices
that extra I/O at each day's own grams per avoidable I/O, and that coefficient comes from
the operational tier of the daemon's carbon model. The day's coefficient also prices the
I/O of the batches whose region the daemon could not resolve. The figure is rounded to one
significant figure for that reason, and a source that sends no coefficient leaves it a
partial minimum, never extrapolated. Like the engine's avoidable figures, it is a share of the
operational carbon attributed to the avoidable operations in proportion to their count, not a forecast of what
a fix saves (see the [engine's methodology](https://github.com/Institut-du-Numerique-Responsable/perf-sentinel/blob/main/docs/METHODOLOGY.md#avoidable-energy-is-an-attributional-share)).

From perf-sentinel 0.51.0 the daemon also sends a low and a high grams per avoidable I/O
for each day, which its uncertainty model derives term by term: `ghg_lognormal_bounds_v1` up to
perf-sentinel 0.54.0, `ghg_lognormal_bounds_v2` from 0.55.0, whose high bound on a RAPL reading also
covers the wall energy the counters miss, and `ghg_lognormal_bounds_v3` from 0.58.0, which leaves
these two figures as they were (see the
[engine's methodology](https://github.com/Institut-du-Numerique-Responsable/perf-sentinel/blob/main/docs/METHODOLOGY.md#carbon-bounds), and its [sources registry](https://github.com/Institut-du-Numerique-Responsable/perf-sentinel/blob/main/docs/SOURCES.md) for what the factors rest
on). The recap prices the same extra I/O at those two coefficients, adds them up over the
days and rounds each bound to one significant figure, which gives the low to high range. A
bound under a gram reads `< 1 g`, and a range whose two bounds print alike reads as one
approximate figure, `~X`. The range is all or nothing: when one priced day lacks a bound,
a day from an engine before 0.51.0 for instance, the whole period shows no range. Days
without a coefficient are left out of the range as they are of the figure, so the range
of a partial period covers its priced days only. The recap then says "at least" before it,
or "partial estimate" when the figure starts with `< 1 g`, where "at least" would
contradict it. The Hub adds no uncertainty of its own to the bounds and computes no
confidence interval.

The basis shows beside a range, never without one. It reads "from the I/O proxy,
uncertainty ×/÷10" when every priced day was priced by an uncalibrated I/O proxy
(`io_proxy_*` without `+cal`), whatever its version, and "energy from mixed sources" when,
outside that case, those days name two or more energy models between them. A single measured or
calibrated model shows no basis, and neither does a period with a day that names no model.
These are the engineering view's words, which the management view puts in plain terms.
The ×/÷10 names the proxy's energy factor. The range already carries it, combined with the
other factors of the daemon's model. The CO2 tile reads up or down only when the
range of the closed days lies wholly above or wholly under the previous period's range, and
stable while the two overlap; the percentage beside it is the change of the unrounded central
figures. It compares only two complete totals that both carry a range: when either period has
a day without a coefficient or without bounds, the previous figure shows without a trend.
With `co2_basis: proxy` each range spans at least the proxy's ×/÷10 around its figure, so two
ranges stop overlapping only past a change of about a hundredfold, and the tile almost always
reads stable. The tile is an absolute total, where a finding's trend is a rate per trace: more
traffic can read CO2 up while every finding reads stable.

`gone` is a presumption, like `likely_resolved`: a finding the period no longer holds may
have been fixed, or the traffic that produced it may have stopped. `gone_with_confirmed_action`
counts the ones backed by a done action the Hub confirmed from the sealed ledger days the
engine sends (see [API.md](API.md#recap), Actions and confirmation), which is the only
evidence the recap holds.

A period reads incomplete, and its comparison is not exact, for four reasons:
`uncovered_days` (days the ledgers do not cover), `open_day` (a past day not sealed),
`restart` (a daemon restart interrupted its counts, as above) and `overflow`. Four notes
leave the comparison standing: `sampling` and `shed` (the count is what the daemon
analyzed), `ingest_rejected` (the daemon refused part of the ingest) and `multi_instance`
(two polled ledgers of one source alive at once). See
[API.md](API.md#recap). A trend compares rates, not volumes: a finding's detections over the
traces its service appeared in, else over all the traces analyzed, else over the sources
covered on each closed day, so a month of 31 days and one of 28 compare on what each one saw.
The CO2 tile does not: it compares totals as they are, 31 days against 28, so its monthly trend
is a ratio of totals, not of daily rates.
With traffic, a period in progress counts today against as many first days of the previous
period. Without traffic, it compares its closed days with the same number of first days of
the previous period, and today counts in the tiles and the ranking only. On the first day of
a period nothing is compared, which the recap says instead of reading nothing moved.

Several rules of the recap are product choices. A finding the previous period does not hold
reads new. One with no detection on either side, or without an exposure the data can give,
gets the trend `unknown` and shows none, never up, and one that rose from zero shows no
percentage, since its ratio has no value. The priorities rank the
findings with avoidable I/O first, by that volume, then the others by severity, then by
detections, and carbon never enters the ranking. "Nothing moved" looks at the first ten
priorities only, together with the findings that appeared, left, came back or were detected
after their action was done.

### What a trend claims

A trend is a test on two rates (see [API.md](API.md#recap), Trends), and the test rests on
assumptions the ledgers do not check. It treats each detection as independent of the others,
a Poisson count, while detections come in bursts: one deployment, one slow night, one client
retrying. The dispersion `φ` widens the interval to take those bursts in, but it is estimated
on the days of at most two periods, a week holding seven, so it is noisy itself: a calm
previous period can understate it and let one burst read as a move.

The overdispersion is modelled as a factor on the variance, the quasi-Poisson way.
An additive model, here a random effect between days, appears to have a stronger conceptual foundation
(Spiegelhalter 2005), but it needs more days to estimate than a recap holds. The exact conditional
test keeps its 5 % and is conservative, more so on small counts: it reads `flat` or
`not_enough_data` longer than an approximate test would, so a real move needs more detections
to show (Gu et al. 2008). `p_value` is the exact test's and ignores `φ`, while the interval
is widened by `√φ`: a finding can show a p-value under 0.05 and still read `flat` when the
dispersion takes the change in. The trend follows the interval.

The 95 % level is per finding. A recap tests every finding it can compare, with no correction
for testing many at once, so about 5 in 100 findings with no real change still read `up` or `down`:
fewer when the test is conservative, more when a burst the dispersion missed reads as a move.

Sampling leaves the rate as it is, since the daemon counts the detections and the traces after
it samples. The `days` exposure (`normalized: false`) is a rate per source and covered day: it
assumes each covered day carried the same traffic, which a weekend, a holiday or a release
breaks. A day a ledger overflowed its signature cap can hide a finding's detections: a
signature first seen after the table filled lands wholly in the overflow, not under its own
name, and nothing says which one it was. The trend leaves such a day out for every finding, its
counts and its exposure alike, so it compares fewer days and never reads a move from the gap.
The period still reads incomplete with `overflow`.

A trend and the confirmation of a done action can disagree on one row: a trend compares two
whole periods, the confirmation the 7 days before the done day against the days after it. A
finding can read `flat` beside a confirmed action, or `down` beside one still `awaiting`.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="https://raw.githubusercontent.com/Institut-du-Numerique-Responsable/PerfSentinelHub/main/docs/diagrams/svg/action-confirmation_dark.svg">
  <img alt="When a fix marked done reads confirmed, still detected, came back or waiting, with and without a Jira ticket" src="https://raw.githubusercontent.com/Institut-du-Numerique-Responsable/PerfSentinelHub/main/docs/diagrams/svg/action-confirmation.svg">
</picture>

An action is global to the signature, as an ack is, whichever source holds the finding.
Its confirmation is judged within the request's filters, so the same action can read
differently in a filtered and in an unfiltered recap. It is confirmed when the sealed days
after the done day (plus `GraceDays` when a Jira ticket tracks the action) hold no detection
and the drop against the 7 days before the done day is clear: the upper end of the 95 %
interval of the rate ratio is below 1. A finding detected three times a day needs two clean
sealed days. A finding seen once or twice in the week before can take weeks or months of
clean sealed days to confirm, and reads `awaiting` until then: that is intended. The rate is
taken over the traces the finding's service appeared in, else over all the traces analyzed,
else over the sealed sources, the order a trend follows: the service's traffic is unknown on a
day it has no count of its own beside an `_other` bucket, since it may sit in that bucket, and on
every day once the Hub no longer holds the finding, and the total is unknown on a day without a trace count. A service that ran no
traffic after the fix stays `awaiting` too, a retired one included, even while its source stays
busy, but only when the service's own traffic is known on every compared day. The comparison
falls back to the total traffic on a day the service is folded into `_other` (every day on a
fleet of more than 256 services), for a finding purged by retention, and when the signatures name
more than one service, and a retired service on a busy source can then confirm. An action whose
finding's threshold differs between the week before and the days
after stays `awaiting` as well, since a raised threshold silences detections as surely as a fix. The recap, the share cards and the
Jira comment apply this one rule. Any detection after that day contradicts it (it reads
`came_back` if a clean sealed day came first), a straggling trace or a slow deployment
included, so mark it done again once the fix has actually shipped. Actions and their events
are never purged, not with their finding and not by retention, so the tables only grow.
Labels are Hub-wide as well, and are not purged either: an endpoint's name and a service's
name both outlive the findings they named.

The live recap, the share cards and the Jira sync judge every done action again under this
rule, so an action that read confirmed after one clean sealed day can now read `awaiting`, for
example when the finding is rare, when only one or two clean days follow the action, or when
the week before it is missing (a source or a ledger added that week, or days already past the
retention purge). A report frozen before this rule keeps the label its confirmation had then,
and the actions line of its glossary. A report frozen before the rate test of trends, one without
`trend_rule`, also keeps the period and priorities lines of its glossary and its closed days hint;
its other glossary lines read as today's.

A day a ledger overflowed its signature cap counts in the confirmation, while trends leave it
out. A detection hidden in that overflow after a fix is not seen, so it can let the fix
confirm. A threshold change, by contrast, keeps the action `awaiting`: when the week before the
done day and the days after it carry two settings of the finding's detector, the confirmation
does not compare them, as a trend reads `not_comparable`. A day that did not send its threshold
changes nothing.

A recap reads the findings in up to four reads: the period with its acknowledged findings,
the period without them, the closed days of a period in progress, and the previous window.
The priorities and each movement list keep their first 5,000 in ranking order, and say how many
they left out; the tiles count every finding read. Each read stops at 50,000 findings and keeps the first 50,000; any read that overflows sets
`truncated`, and the figures built on it cover those alone. Narrow the request with a filter.

A report is frozen when it is generated and never follows later data: a finding detected or
acknowledged afterwards, an action marked done or a label renamed changes the screen and leaves
the report as it was. A report generated past `Hub:Recaps:MaxDelay` says which days were still
open, and those days stay open in it. Periods missed while the Hub was down are not generated
afterwards, except the last closed one. An on-demand report reflects its creator's scope at the
moment it was made, and beyond `recaps.read` holders only its creator reads it, until
`Hub:Recaps:OnDemandRetention` (30 days by default) purges it.

The HTML uses the system fonts, so it opens offline and looks a little different on each machine.
A frozen report carries no ack link: it outlives the routes it would call, and acks are taken on
the Hub's screen. E-mail goes through a relay that offers STARTTLS and, when credentials are set,
`AUTH LOGIN`. The Hub does not speak implicit TLS and does not do OAuth, so an account restricted
to OAuth needs the organisation's relay in front of it.

## What the detector precision claims

The observed detector precision, served by `GET /api/detectors/precision` (see
[API.md](API.md#detector-precision)) and shown as the "Observed detector precision" panel, is a
count of what developers said about the findings they acknowledged. It is not a measured error rate
of the detectors.

It covers, for each finding type, the findings observed in the window at the daemons whose last ack
read came to `ok`. A daemon whose acks were not read in full is left out with its findings, since
its mirror cannot say which of them are acked. The window is the observed days, without the
detection counts, unlike `/api/findings`, which also lists a finding that was only counted in the
window.

The acks counted are those of the mirror as it stands now, not those held during the period. An ack
revoked or expired since leaves the count, even for a window in the past, and an ack taken after the
window counts for it.

An ack without a kind counts in `acked` and `untyped`, and stays out of the shares. An ack taken by
a daemon older than perf-sentinel 0.52.0 has no kind, nor has one whose kind this Hub does not know.

A finding acknowledged on several sources with different kinds counts under one of them, in this
order: `false_positive`, then `intentional`, then `other`. A finding one team marks `intentional`
and another `false_positive` reads as a false positive.

`fp_rate` and `effective_rate` are shares among the typed acks, each with a 95 % Wilson score
interval. The interval follows
[Wilson 1927](https://github.com/Institut-du-Numerique-Responsable/perf-sentinel/blob/main/docs/SOURCES.md#wilson-1927)
(pp. 209-210), and
[Brown, Cai and DasGupta 2001](https://github.com/Institut-du-Numerique-Responsable/perf-sentinel/blob/main/docs/SOURCES.md#brown-cai-dasgupta-2001)
(section 5, p. 115) recommend the Wilson or the equal-tailed Jeffreys prior interval for n ≤ 40.
The panel hides the shares under 5 typed acks, and the interval stays wide on few acks: with 6 false
positives among 10 typed acks it runs from 31 % to 83 %. It treats the counted acks as binomial
trials, which a voluntary, self-selected set of acks is not.

`effective_rate` follows the effective false positive of Tricorder
([Sadowski et al. 2015](https://github.com/Institut-du-Numerique-Responsable/perf-sentinel/blob/main/docs/SOURCES.md#sadowski-et-al-2015),
section III.A): a report the developer chooses not to act on, whatever its technical correctness.
`effective_rate` leaves `other` out of its count: deferred, duplicate or out of scope says nothing
about the finding. That choice is Perf Sentinel's, not Tricorder's definition.
The split between `false_positive` and `intentional` follows Coverity's triage labels as
[Imtiaz et al. 2019](https://github.com/Institut-du-Numerique-Responsable/perf-sentinel/blob/main/docs/SOURCES.md#imtiaz-et-al-2019)
report them (section III.A): "False Positive", an alert wrong through a tool limitation, and
"Intentional", a correct alert on code written that way on purpose.

The shares carry four biases.

- Non-response: most findings are never acknowledged. Across five open-source projects, Imtiaz et
  al. found 15.2 % to 56.5 % of Coverity alerts triaged at all (section III.C). The shares say
  nothing of the findings nobody acknowledged.
- Selection: what gets acknowledged is not drawn at random. A developer acknowledges the findings
  they looked at and had a view on, so the typed acks are not a sample of the findings.
- Labelling: by the account of
  [Bessey et al. 2010](https://github.com/Institut-du-Numerique-Responsable/perf-sentinel/blob/main/docs/SOURCES.md#bessey-et-al-2010)
  (section "False Positives"), users label an error they do not understand as false, so a
  `false_positive` can hide a real problem.
- `intentional` is not a detector error: the finding is right and the code stays as it is on
  purpose. `effective_rate` counts it, because the finding led to no change, and `fp_rate` leaves it
  out.

It is not a recall: what the detectors missed leaves no finding and no ack, so these counts cannot
show false negatives.

The engine's
[sources registry](https://github.com/Institut-du-Numerique-Responsable/perf-sentinel/blob/main/docs/SOURCES.md)
says what each of these works was read for and what it does not support.

## What the Jira link claims

With `Hub:Jira` set, Jira carries an action's status and the Hub carries what Jira cannot say,
whether the engine confirms the fix. It claims less than that sentence may suggest. Data Center
before 8.14 has no personal access token, and is not supported. Atlassian ends Data Center on
28 March 2029, and the Hub's support for it ends with it.

**Jira is read, not heard.** The Hub takes no webhook. It reads the tickets every
`Hub:Jira:PollInterval`, five minutes by default, so a status changed in Jira reaches the recap up
to one interval later. While Jira or the token fails, the actions keep the last status read, and
`/api/status` says why, see [OPERATIONS.md](OPERATIONS.md#jira-link).

**The Hub never moves a ticket.** It creates one when someone clicks, comments on it, and relates a
new ticket to an old one. It does not move, close, reopen, edit or delete a ticket, and never
rewrites a ticket's text after creating it: the ticket says what the finding was when it was
opened. Whether a ticket is done is Jira's word, and the engine's verdict is a comment beside it,
not a status. The Hub makes no ticket without a person's click, so a finding nobody takes has none.

**A ticket done for more than 30 days is no longer read.** The Hub reads a ticket until it has been
done for 30 days, so that one reopened in Jira reopens its action. Past that it stops: a reopening
is no longer seen, and no more comments are posted on the ticket. A defect that comes back after that is handled
with "Resume", which asks only for the engine's verdict, contradicted or came back, and opens a new
ticket related to the old one. The Hub never does it by itself.

**The date a ticket went done.** The Hub asks Jira for `statuscategorychangedate` and uses it when
Jira answers it. Atlassian's REST reference for Data Center, 9.12, does not document that field, so
without it the Hub falls back to the ticket's `resolutiondate`, and then to the time of the first
read that saw it done, which can be late by one `PollInterval`, or more while the Hub was down. A
verdict counts in days, so an error of minutes rarely moves it, but one across midnight UTC does.

**The verdict and its grace.** A fix is often done in Jira before it reaches production, so the done
day and the `GraceDays` after it, two by default, do not count: a detection within them does not
contradict. A fix that takes longer to deploy than the grace still reads contradicted, and
the comment says it. The verdict an action's ticket gets is judged over every source its findings
were seen at and none of a recap's filters, since the action and its ticket are global, so the
recap on a filtered view can read differently.

**A comment arrives at least once.** The Hub posts a verdict once per change, and remembers it. A
comment Jira did not answer is posted again at the next pass, and when the timeout came after Jira
had taken it, the ticket holds the same comment twice.

**A required custom field stops a ticket.** A project that requires its own fields refuses a ticket
created without them, with a `422` and Jira's explanation. Give them in `ExtraFields`, in
`Projects` when they differ from one project to the next, or open the ticket by hand and attach it
with "Link to Jira". The Hub does not know a field's type and sends the value as written.

**A timeout may hide a ticket.** When Jira does not answer a "Take" or an "Assign" in time, the
ticket may exist. The action stays reserved for at least 10 minutes, then turns manual again, and
"Link to Jira" attaches the ticket if Jira made it. A "Resume" that times out reserves nothing: look
in Jira before trying again, or a second ticket opens, and tie a ticket it made with "Link to Jira",
which the row of a contradicted fix offers. While the sync has not read a resumed action's new ticket
yet, "Resume" is refused, so a resume whose return to do was delayed cannot open a third.

**No match of people.** The Hub keeps no correspondence between its identities and Jira's accounts.
"Take" pre-selects the caller only when a search in Jira by the session's e-mail, or by the
identity's name without one, finds exactly one assignable person, since Cloud often hides e-mails.
Otherwise the person chooses, and the Hub assigns nobody on an ambiguous match. The assignee a
linked action shows is the display name Jira gave at the last read, not a Hub identity.

**Twins and successors.** Two findings of the same service, endpoint and template that differ by
their type only are twins, and one whose diagnosis switched keeps its ticket instead of opening a
second one. A twin or a lineage successor the Hub first sees after the link joins the action at the
next pass, and the verdict covers all of them. One that was already there when the ticket was linked
does not join by itself: whoever takes it is offered that ticket first, and may still open one of its
own. The Hub dates a finding by the first detection its daemons reported, so a twin detected just
before the link but stored just after it counts as already there.

**The text of a ticket on Data Center.** What the engine and the labels say goes into a ticket
escaped, so that an endpoint or a template cannot start a macro, a link or a mention. On Data Center,
where the text is Jira's wiki markup, that escaping has not been checked against a real instance
yet, and a stray backslash can show in a ticket. On Cloud the text travels as a structured document
with no markup to escape.

**The carbon line is the recap's.** A ticket prices the finding's extra I/O over the seven UTC days
up to its creation day, that day still open, with the recap's rules and wording: the range and its
basis when those days have them, "at least" and the sources without a coefficient when some lack
one, "partial estimate" under a gram. The line is left out when the estimate is zero or unknown. It
is frozen at creation with the rest of the ticket, so it follows neither later days nor a range that
later data would give.

## What a disclosure's carbon bounds claim

A disclosure shows the carbon bounds its report publishes and draws none of its own. A report on
schema v1.9 or later can carry a low and a high bound, which the engine's uncertainty model derives,
with its factor table. The report names that model (`ghg_lognormal_bounds_v1` up to perf-sentinel
0.54.0, `ghg_lognormal_bounds_v2` from 0.55.0, `ghg_lognormal_bounds_v3` from 0.58.0). Under v3 the
total of an operator who keeps the default embodied carbon value has much wider bounds, because that
value assumes a request rate. The Hub shows them when both are numbers that frame the
figure, rounding the low bound down and the high bound up, and lists the model and its factors
under method and limits. A report without bounds shows none and says why: it predates schema v1.9,
or the engine omitted them because some of its windows could not be summed, which the report's
disclaimer states. A v1.9 report that a Hub filed before it read the bounds gets them at the next
start, from the report the Hub stores. The bounds frame the coefficients of the engine's model,
see the
[engine's methodology](https://github.com/Institut-du-Numerique-Responsable/perf-sentinel/blob/main/docs/METHODOLOGY.md#carbon-bounds): they are not a confidence interval, and the Hub
neither narrows nor widens them.

## What a share card claims

A card proves its figures, not who made them. At level 1 the check page says the figures are
intact since their signature, by a key whose holder nobody has verified. Only level 2, a key the
organisation's domain publishes in its DNS TXT record and its `/.well-known` file, names a domain,
and even then it names the domain that published the key, not the people who used it.

The signing date on a card is written by whoever holds the key, and no third-party timestamp
backs it. So revoking a key makes every card it signed read as revoked, honest ones included,
since nothing tells a card signed before the leak from one dated back after it. A key that is
only rotated out keeps vouching for the cards dated inside its window, a window a stolen key
could also date a card into.

An original file the Hub downloaded is checked byte for byte, so any edit reads as modified.
Social networks strip a file's metadata when it is posted, an editor that saves an SVG again usually drops its
`<metadata>`, and a converter that re-saves a JPEG XL usually drops its `pscd` box, so a reposted
or edited image keeps only its QR code. The QR code proves the figures, not the pixels around it:
the check page shows those figures, to compare with the image. Social networks do not accept
JPEG XL, so the PNG is the file to post.

The figures are as the Hub held them. A story cites the last sample the Hub held before the
action was marked done, the newest copy winning. Its fanout counts calls, not systems, its slow
figure is the p99 of the calls above the threshold, and its pool figure is a peak of simultaneous
calls. The before-fix period a card prints is the period its volume was summed over, or, for a
threshold story, the period of the trace it cites. The volume before covers N+1 and redundant
findings only. A card prints its CO2 as a range from the low to the high bound of the estimate, and
only when every day of that volume carries both bounds: with a day short of one, the card prints no
CO2, since a partial minimum beside a high bound would read as a range. The curve and the collective
card follow the same rule. An engine older than 0.51.0 does not know the high bound: the Hub sends
it neither bound, and its card prints no CO2, since a minimum alone is not a range.

"No longer triggers the alert, set at X" needs a daemon that pushes and a readable trace date. The
daemon learns which signatures to watch from the answer to its push: it loses that list on a
restart until its next push, a polled-only daemon never gets one, and a fanout signature matches
only part of its parents. A fix is confirmed as of the card's generation, and a later detection
does not change a card already made. As in the recap, only a source the Hub's poll reaches
confirms a fix: a push-only daemon behind an address the Hub cannot reach leaves the fix list
empty and a story card refused with `no_confirmed_fix`. Actions marked done before this release have no frozen
finding, so no card tells them, and a collective card for a period holding one is refused
(`unkept_fixes`) rather than signing a count short of it.

The curve is daemon-wide: only the environment and the source narrow it, and acknowledged
findings count in it. A daemon restart in the period is tolerated and printed on the card. The
signed scope lists only the sources that recorded a ledger in the period, so a daemon added after
it is left out. A collective card prints no comparison with a period holding a fix marked done
before this release, since its fixes could not all be counted, nor with an incomplete one, which also drops its
volume before the fixes. Detection days are kept 1,100 days by default (`Hub:DetectionRetention`),
so a year card can compare with the whole year before. A lower setting refuses year cards with
`previous_uncovered_days` for most of the year, and one below `Hub:Retention` reads as
`Hub:Retention`.

## What a finding is attributed to

The engine files an N+1 or redundant-call group that spans several services
under the service and the grouping of its first span. A second calling service
appears only in `pattern.occurrences_by_service`. The Hub keeps that
attribution: `/api/findings?service=` matches the first service only, and the
grouping attributes it records for the finding are the first span's. Fan-out and
serialized calls are attributed to the parent span.

The Hub records every grouping attribute a source captured on a finding, and the
service that source reported, per source. A source's copy written by an earlier
version without its own envelope gets neither until that source reports the
finding again.

Adding an attribute to a daemon's `[detection] grouping_attributes` changes more
than what the Hub records. On spans that carry none of the earlier attributes,
the new one becomes the grouping identity: a detection group splits into one per
value, and each can fall below its threshold. See
[DEPLOYMENT.md](DEPLOYMENT.md).

## What a run does not promise

Reports are deleted after `Hub:Analysis:ReportRetention`, 24 hours by default.
This is not an audit trail, and a link shared yesterday is already dead. The run
keeps its parameters, so it can be launched again as it stands.

A run still going when the service stops comes back `interrupted` and is never
replayed on its own. A silent retry would fire a second heavy query at a backend
nobody asked to query twice.

Report size is not a knob. The sink's 5 MiB target is a private constant with no
flag, no environment variable and no config key. When it drops findings to fit,
the run records how many survived, read back from the rendered file.

The eleven failure codes come from a heuristic on a bounded set of markers in the
engine's stderr, not from a contract. Raw stderr is never returned, but the last
4096 characters of a failed run's go to the Hub's log.

The memory sum the Hub checks at startup is an approximation. Share cards and
disclosure PDFs run the engine under the same cap, but outside the analysis
workers: they were not measured and are not in the sum. Every figure in
[OPERATIONS.md](OPERATIONS.md#memory) was measured on arm64 only, and the outcome
near a cap changes from one run to the next.

Counts from runs with different detection thresholds are not comparable. Raising
a threshold does not make a run lighter, it stops the detector from reporting
the smaller cases.

## What the Hub does not authenticate

This section describes the Hub with `Hub:Auth:Enabled` off, the default. On, the
Hub signs browser users in itself and only the machine routes stay open, see
[AUTHENTICATION.md](AUTHENTICATION.md). With `Hub:Access` on as well, those routes need a
machine token too and every read is trimmed to the caller's grants, see
[ACCESS-CONTROL.md](ACCESS-CONTROL.md) and
[What access control does not cover](#what-access-control-does-not-cover).

Six endpoints ask for a credential, `POST /api/import/findings`, `POST /api/import/incidents`,
`POST /api/import/correlations`, `POST /api/import/detections`,
`POST /api/import/detections/by-grouping` and `POST /api/import/disclosures`, whose `X-API-Key`
is compared by fingerprint, and `/share/` serves a disclosure's files to whoever holds a live
token. Every other one asks for nothing: `/api/status`, `/api/sources`, `/api/findings`,
`/api/correlations`, `/api/analyses` for both the listing and the request that starts a run,
`/reports/`, `/metrics`, and the launcher itself. Whoever reaches the port reads every finding
of every tenant, SQL query shapes and endpoint names included.

The `by` and `reason` of a mirrored ack are readable on the open read route,
`/api/findings`, which stays open to machines with `Hub:Auth` on unless `Hub:Access` is
on as well. That is who
acknowledged a finding and why, in the words typed at the daemon, as
`acknowledged_by` already was.

The identity header attributes, it does not authenticate.
`Hub:Analysis:IdentityHeader` is recorded on a run as a claim some proxy made,
and the Hub verifies nothing about it. That is the right behaviour behind an
authenticating proxy and no defence at all without one. If the network is not
the boundary, put that proxy in front or turn on `Hub:Auth`. See
[DEPLOYMENT.md](DEPLOYMENT.md).

Unless `Hub:Access` is on, the ack relay knows who asks and has no roles. Any caller the Hub can name, a
signed-in user or, once `Hub:AckRelay:TrustIdentityHeader` is set, whoever the
proxy header names, may ack or revoke on every source that carries an ack
credential. The daemon has no per-user roles either: its ack key is one key, and
the Hub holds it. Restrict who signs in, on the provider side or with
`Hub:Auth:RequiredGroups`, and leave the credential off a source nobody should
ack from the Hub. The name sent along feeds the daemon's audit trail and
authorizes nothing there. The daemon keeps 256 bytes of it, so a long name that
had to be percent-encoded may be cut.

The relay has no antiforgery token and no CORS policy, so it reads
`Sec-Fetch-Site` and refuses every value but `same-origin`, `cross-site` and
`same-site` and the `none` a typed address carries alike. A caller that sends no
such header at all passes, since curl, a CI job and an IDE plugin do not set it.
What defends that case is the content type alone: the Hub takes a JSON content
type and nothing else, which a cross-origin form cannot produce and a
cross-origin fetch cannot send without a preflight the Hub never answers. That
is a floor and not a boundary, and `POST /api/analyses` and
`POST /api/incidents/refresh` stand on the same one. A Hub reachable from a browser session therefore belongs
behind a proxy that does not forward arbitrary origins.

## What access control does not cover

With `Hub:Access` on, a caller reads and writes only what a grant gives it, see
[ACCESS-CONTROL.md](ACCESS-CONTROL.md). These are the limits of that model.

Who a finding is attributed to:

- An N+1 or redundant group spanning several services is listed under the first span's
  service and grouping. A second calling service appears only in
  `pattern.occurrences_by_service`, so its project does not see the finding. Fan-out and
  serialized calls are attributed to the parent span.
- One signature folds every grouping. A project that matches one grouping of a copy reads
  the copy's newest envelope, which may describe another grouping of the same service and
  endpoint.
- A copy keeps every grouping it was seen in, and `grouping` on `GET /api/findings` and
  `GET /api/recap` asks whether a copy was seen in it, not whether the caller's scope covers
  it. A reader limited to `namespace=x` who passes `grouping=y` gets a row back when a copy
  they read was also seen under `y`, which confirms that `y` exists. The recap takes up to 50
  values of `grouping` per read, so a read tests up to 50 guesses where it tested one, and no
  name becomes learnable that one guess at a time was not. `GET /api/recap/filters` adds no
  disclosure: it offers a namespace only when the scope covers it, see
  [ACCESS-CONTROL.md](ACCESS-CONTROL.md#projects).
- An attribute or a service name is set by whoever deploys the application, by anyone who
  can send OTLP to a daemon, and by whoever holds a source's import key, for that source
  only. Matching is per copy, so a planted value exposes only copies at the source it was
  planted on. Within that source:
  - spans under another team's service and endpoint with `team=evil` let evil's project
    read that copy's newest envelope, which may be the other team's;
  - the same spans with no grouping attribute, or another value, deny the owning team's
    attribute grant: `403` on every ack and revoke of that finding at that source, and on
    a trace-backend run of that service, for as long as the spans keep coming plus
    `Hub:Retention`;
  - an ack is keyed on the grouping-blind signature. One written through an attribute
    grant also silences groupings of that signature the Hub has not seen at that daemon,
    and any that appear later, so it may silence the same finding for another team's
    deployment there. The Hub forces no expiry on it.

  Where several teams can emit the same service name, give the owning team a source or
  service grant for `acks.write` and `analyses.run`.
- Starting a run at a trace backend needs every copy of the service in the backend's
  environment to agree. Name a trace backend's environment like the daemons that report
  its services. An attribute pattern covers such a run only when it also names the service:
  a team reports copies of any service name it likes, so copies alone never make a service
  the team's. A trace run needs a service or a source pattern.
- A copy recorded before schema version 9 matches no attribute pattern and no service part
  until its source reports it again.
- Adding a grouping attribute changes the identity of spans that carried none of the
  earlier ones.

A trace-backend report shows every service its traces cross. A report is read on its
run's subject, `traces.read` on the requested service or at the backend as a whole for a
trace ID, and the Hub does not filter the HTML the engine wrote. Whoever holds
`traces.read` on a service reads, in its reports, the spans, findings and counts of every
other team's service those traces reach. That is intended, a problem often starts
elsewhere. Give `traces.read` only to those who may see cross-team traces: the built-in
`reader` and `member` roles carry it, a role with `findings.read` alone does not.

`max_confidence` and `lineage` in an envelope are not trimmed to the caller's copies, and
a source row written before the per-source copy existed serves the shared envelope until
that source reports the finding again.

An incident finding's link level and its recurrence numbers are computed over every source of
the incident's environment. The numbers are hidden from a caller that does not hold each of
those sources whole: it sees the recurrence code alone. Only the level stays
environment-wide, so such a caller can see a level influenced by incidents on sources it
cannot read.

How fresh a decision is:

- provider groups are read at sign-in, so they are at most 8 hours old, and a terminal
  token keeps those of the session that approved it, for no longer than that session;
- `Hub:Auth:RequiredGroups`, internal groups, admins, grants and machine tokens apply at
  the restart that deploys them;
- a rotated machine token needs a rollout restart, a removed one goes with the ConfigMap
  change that rolls the pod.
- a revoked terminal token is refused from its next request;
- a local account's new hash needs a rollout restart, which ends that account's browser
  sessions; the terminal tokens it approved live until their expiry, 8 hours at most,
  unless an admin revokes them.

Terminal sign-in is not offered while `Hub:Auth:TrustedProxyNetworks` is empty. Behind a
proxy listed there, the address the approval page shows and the per-address limits count
are the client's own, as the proxy reports it: a proxy that forwards a client-supplied
`X-Forwarded-For` unchanged lets a client choose the address it shows.

Local accounts:

- The throttle lives in memory, and a restart clears it.
- There is no sign-out, for a local session as for any other.
- One address hashes at most 5 times a minute, and one hash at a time runs. An attacker
  with many addresses, two dozen IPv4 addresses or IPv6 /64s at a few hundred milliseconds
  per 600,000-iteration hash, can still keep the hashing slot busy: the operator then
  waits up to 10 seconds for it, and gets `503` beyond that. An ingress rate limit on
  `/auth/sign-in/local` raises that bar.
- Online guessing is bounded by that slot, the per-address budget, the backoff and the
  15-character minimum, not stopped. Pick a long random password.

Outside the model:

- A daemon's own `/metrics` stays open. With per-service or per-grouping labels it names
  services and groupings, though it carries no finding.
- A dashboard reading a daemon or a trace backend with its own credential shows whatever
  that credential reads, to whoever the tool lets in. So does a machine token in a shared
  tool: a Grafana datasource serves the token's whole scope to every Grafana user, and a
  token in developers' IDEs is a shared credential that survives offboarding. One token per
  team, granted only that team's projects, limits both.
- The identity shown in `requested_by` and an ack's `by` is whatever the provider's
  `Hub:Auth:IdentityClaim` holds. A user who can rename themselves there changes that
  label, never their rights, which follow `Hub:Auth:SubjectClaim`.
- A proxy in front of the Hub that injects or forwards `Authorization` breaks every browser
  request once access is on: the Hub judges the bearer before the cookie.
- Roles combine the Hub's permissions only. A new kind of action needs a new permission in
  the Hub.

## What sits outside the Hub

A daemon source with an ack credential needs none of what follows: with engine 0.31.0 or
later its report acks through the Hub. Otherwise, a live report needs two things the Hub
does not control: the daemon's
`[daemon.cors] allowed_origins` must carry the origin the Hub serves reports
from, and the viewer must be able to reach that daemon directly, at its `PublicUrl`
when the Hub reads it by a name only the cluster resolves. A daemon behind
a path-based ingress gets a static report instead, because the engine's
`--daemon-url` takes an origin and nothing else. See [LAUNCHER.md](LAUNCHER.md).

The Hub has the cousin of that constraint and must itself be served at the root
of an origin. The launcher calls `/api/status`, `/api/sources`, `/api/analyses`
and `/reports/` as absolute paths, nothing rewrites them, and a path-based
ingress leaves the browser asking for a prefix the Hub never answers. See
[DEPLOYMENT.md](DEPLOYMENT.md).

## Scale and observability

One replica, and not a knob. SQLite has a single writer and the volume is
`ReadWriteOnce`, so the chart sets `replicas: 1`.

`GET /metrics` covers reachability, the analysis queue, run counts and the
stored findings of each environment, and nothing else. Findings are counted per
environment, type, severity and status, never per service or per endpoint, and
the counts are up to 15 seconds old. There is no series for retention purge
duration or for import throughput, so an alert on those, or on one service's
findings, has to read `/api/findings` or the logs. See
[OPERATIONS.md](OPERATIONS.md#metrics).
