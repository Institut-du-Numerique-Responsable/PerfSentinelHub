# The launcher

The Hub serves a browser interface at `/`, from the same origin as the reports it opens.
Plain HTML, CSS and JavaScript. No framework, no build step, no network fetch: the two
typefaces are base64 in `wwwroot/fonts.css` and every icon is inline SVG.

Six screens: start an analysis, follow one run, list recent runs, read fleet health, read
the incidents the daemons recorded, follow the correlations they pushed. With `Hub:Access` on, the identity chip at the top
right opens [Your access](#your-access), and an administrator gets a seventh tab,
[Coverage](#the-coverage-screen). A Disclosures tab shows when `/api/status` says
`disclosures`, that is while disclosures are on and the caller reads them, see
[The disclosures screen](#the-disclosures-screen). Another screen has no tab and is reached
by link only, see [The ack page](#the-ack-page).

Every route change names the screen in the browser tab and moves the focus to its
heading, so a screen reader announces where the reader landed. Below 1400px the tab icons
and the theme's label give way so the bar stays on one row, and below 760px the tabs take
a row of their own that scrolls sideways instead of the page.

## The form follows the source

The form adapts to the selected source's `kind` rather than offering an independent
live-or-historical switch. A switch would let an operator compose impossible states, such
as a three-hour window against a daemon that keeps ten minutes.

A link from the incidents screen arrives here with the form filled in: the incident's
service, and its window as an absolute range with its end held at now. A banner above the
parameters names the incident, as `ns/service` when it carried a namespace, and says that
an analysis takes a service and no namespace, so the run covers that service in every one
of them. The link names the daemon it came from, and the form opens on a trace backend,
since a daemon takes no window, by the rule given under The incidents screen. Where the Hub
has no trace backend the selection stays, and under a daemon the banner says so and asks for
one.

A Tempo source adds a Simultaneous reads block under Max traces: how many trace bodies the
engine reads from Tempo at once, passed to it as `--fetch-concurrency`. It is a field, a chip
and a slider from 1 to the Hub's maximum, green up to its threshold and red above, and it
starts at the engine's own 16, lowered to the threshold or the maximum when either is lower.
Above the threshold the field and the chip turn red and an alert says that Tempo spends memory
on every read in flight and that an undersized querier can stop in the middle of the analysis.
Run analysis stays off until its box is ticked, and the box clears when the count drops back.
Above the maximum there is no box and the button stays off. The threshold and the maximum
are `Hub:Analysis:FetchConcurrencyWarn` and `Hub:Analysis:FetchConcurrencyMax`, see
[CONFIGURATION.md](CONFIGURATION.md), and the Hub refuses a count past the maximum whatever
the screen did. The block is absent for a Jaeger source, a daemon, a trace ID, and an engine
older than 0.43.0, which has no such flag. On that engine, with a maximum under 16, a Tempo
run cannot be held to the maximum, so the button stays off and says so. The run's summary
carries the count, and the printed command too unless it is the engine's 16, which the engine
takes anyway.

A failed run names its code and gives one sentence on what to do next. Two concern Tempo
reads and the engine's memory. `fetches_failed` says Tempo could not serve most of the traces
its search found and asks for fewer simultaneous reads, the block above.
`engine_out_of_memory` says the engine reached its memory cap and asks for fewer traces or a
higher `Hub:Analysis:EngineMemoryLimitMiB`, the cap in MiB being the
`limits.engine_memory_limit_mib` of `/api/status`. Where the Hub reports no cap, or reports it
off, the sentence shows `?` in its place.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="https://raw.githubusercontent.com/Institut-du-Numerique-Responsable/PerfSentinelHub/main/docs/img/hub/launcher-sources-dark.png">
  <img alt="The fleet health screen with a daemon row unfolded" src="https://raw.githubusercontent.com/Institut-du-Numerique-Responsable/PerfSentinelHub/main/docs/img/hub/launcher-sources.png">
</picture>

## Gauges

A gauge is toned once it is close to a cap it published. Red from 90 %, the engine's own
advisor line and the same one that turns a row's verdict to near capacity. Amber from
75 %, the Hub's own step ahead of it. The findings ring is never toned and never turns a
verdict: it fills on any daemon that runs long enough, and the Hub keeps what it evicts.
When a poll finds that some left the ring before it could read them, the hints say so.

Each read shows what moved since the one before, rising off the figure it belongs to and
fading out: red for a rise, green for a fall. Every one of these counts toward a cap, so
up is the direction that costs something. Uptime is neither toned nor tracked, having no
cap and only one direction to go in.

## What the browser remembers

Which folds a reader has opened, in that browser's `localStorage`, under one key and as
open folds only. A row, its terminal block, its settings and the groups inside them come
back the way they were left, and a row left open reads its daemon again on the next visit
without being clicked.

Nothing but those names is stored. A browser that refuses storage simply starts everything
folded.

The guide's I am… remembers the role last chosen, see [the guide](#the-guide).

The theme is tri-state: system, light, dark. Only the resolved light or dark ever reaches
the DOM, so stylesheets see two values and never three. The position is stored under
`perf-sentinel:theme` in both `localStorage` and `sessionStorage`, the second because the
rendered dashboard reads that exact key from this origin. That handoff is why the launcher
and the reports must share an origin.

## The language

The launcher reads in English or in French. The FR/EN button in the top bar shows the language on
screen and, on hover, slides to the other one, the one a click switches to. The switch redraws the
screen in place: the route, the filters and a form half filled stay as they were. A first visit
follows the browser, the first French or English variant in its language list, else English. A
click stores the choice under `perf-sentinel:lang` in `localStorage`, and from then on the stored
choice wins over the browser. A browser that refuses storage keeps the choice while the page is open.

Numbers, dates and durations follow the language: `1,937,000`, `3.1%` and `2026-10-29 14:05` read
`1 937 000`, `3,1 %` and `29/10/2026 14:05` in French. What the engine writes stays in English: the
daemon's recommendations, a run's warnings, a finding's suggested fix, a disclosure's limits and the
reason an application was left out of it. Each such text carries `lang="en"`, so a screen reader
reads it in English, and in French a small EN tag before it. The
analysis report is the engine's own page and stays in English too. Every printed command keeps the
engine's syntax in both languages, so a copied command runs the same.

## Printed commands

Every printed command carries a tab per shell, because the difference is not cosmetic. A
POSIX shell continues a line with a backslash and escapes a quote by closing and
reopening. PowerShell continues with a backtick and doubles the quote, and its bare-word
set is narrower since a comma is its array operator.

The tab a first visit opens on follows the platform, Windows getting PowerShell. The
reader's own choice is remembered from then on and applies to every command on the page at
once.

Neither command carries a placeholder. The endpoint is the source's own configured
`PublicUrl`, or its `BaseUrl` when it declares none, and the monitor command carries the re-read interval the reader picked on that
row, so a copied line is runnable as it stands and does not contradict the screen it came
from. The one thing an operator still types is the service name, which is theirs to choose
and is shown empty rather than guessed.

Both commands say where to get the engine, since neither runs through the Hub. The note
links the release of the exact version this Hub runs, which is the version the flags are
spelled for. Without a probed version the link falls back to the release list rather than
inventing a tag.

### The run as a command line

The launcher prints the run as an engine command line, so an operator can take it to a
terminal instead. It is built from the very object the form posts, never from the form, so
the printed command and the submitted run cannot drift. The endpoint is the one deliberate
difference: a source that declares a `PublicUrl` prints it, while the Hub runs against its
`BaseUrl`.

It is one command and not the two the Hub runs: the JSON output and the render step exist
so the Hub can build a dashboard, and a terminal needs neither.

Values are quoted for a POSIX shell with single quotes, the only form that holds for a
service name carrying `$` or a quote. An authenticated source prints `--auth-header-env`
rather than its token, which the Hub holds and never discloses. The header it names is the
source's `PublicAuthHeaderName` when it declares one, see [CONFIGURATION.md](CONFIGURATION.md).

Detection overrides have no command-line flag, so a run that changed one carries
`-c perf-sentinel.toml`, and the file is printed beside the command, ready to copy or to
download. The name is undotted because the engine only discovers the dotted
`.perf-sentinel.toml`, which a download may not preserve, so the command names the file
rather than relying on that discovery.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="https://raw.githubusercontent.com/Institut-du-Numerique-Responsable/PerfSentinelHub/main/docs/img/hub/launcher-report-dark.png">
  <img alt="A rendered report opened inside the launcher" src="https://raw.githubusercontent.com/Institut-du-Numerique-Responsable/PerfSentinelHub/main/docs/img/hub/launcher-report.png">
</picture>

## Live reports

A report rendered from a daemon source that has an ack credential goes live through this
Hub: the render passes `--hub-relay` (engine 0.31.0 or later), and the dashboard's Ack and
Revoke controls call the [ack relay](API.md#ack-relay) at the Hub's own origin, in the
reader's name and under their rights. No daemon key reaches the browser, the daemon needs
no CORS entry, and the viewer never reaches it. This holds with access control on or off.

Otherwise, with access control off, a report goes live straight at the daemon when the daemon's `PublicUrl`, or its
`BaseUrl` when it declares none, is a bare origin. The render passes `--daemon-url`, and the dashboard's own Refresh and
acknowledgment controls then talk to that daemon from the viewer's browser.

Two conditions sit outside the Hub: the daemon's `[daemon.cors] allowed_origins` must
carry the origin this Hub serves reports from, and the viewer must be able to reach the
daemon directly. A Hub that polls its daemon by a Service name needs a `PublicUrl` for
this, see [CONFIGURATION.md](CONFIGURATION.md).

A daemon behind a path-based ingress gets a static report instead, because the engine's
flag takes an origin and nothing else. So does every daemon source when the configured
binary does not take `--daemon-url` at all: the engine declares it inside its `daemon`
feature, so a binary built without that feature refuses the argument rather than ignoring
it, and a run passing it would render nothing. The Hub asks the binary once at startup,
through `report --help`, and renders static when the answer is no or unreadable.

Report links share within network reach of the Hub and die with the retention window.

## The fleet health row

A row's health reads `reachable`, `not yet observed` before the first poll, or
`unreachable` with how long. `Hub database full` replaces the latter when the poll failed
on the Hub's own volume rather than on the daemon, and a daemon that keeps minting new
signatures reads its count for the last hour in the warning tone while it still answers.

A daemon's row unfolds into the gauges it reports against their caps and the hints it
writes about its own tuning, neither of which `/metrics` carries.

The row re-reads on an interval the reader picks, the same knob `query monitor --refresh`
carries plus an off position. A read replaces only the gauges and the hints: settings do
not change without a restart, so rebuilding them would throw away open groups for nothing.
Folding the row stops the reads.

The settings themselves are one click further in, grouped and folded, each group showing
how many of its values depart from the engine's own defaults. The row ends with the
`perf-sentinel query monitor` command for the same view in a terminal. When the header
published for that daemon, `PublicAuthHeaderName` or else `AuthHeaderName`, is `X-API-Key`,
a line under the command says to set `PERF_SENTINEL_DAEMON_API_KEY` to the daemon's read
key first, since the monitor sends that variable as `X-API-Key` and as nothing else. The
engine reads the key from the environment, so the command itself stays the same in every
shell. Any other header, an Ingress's own for one, is named instead, as one `query monitor`
cannot send.

## The incidents screen

Each row is an incident a daemon recorded when the operator's alerting posted it, in the
order the daemon's own monitor prints the columns: started, namespace, service, kind,
ended, findings, capture, source. The namespace is the alert label the daemon read beside
the service, empty when the alert carried none. The daemon is the author and the Hub copies
its record, so the screen reads what the daemon froze and re-derives nothing.

Opening the screen reads every daemon before it draws, so the rows are what the fleet holds
now rather than what the last poll left behind: an operator paged about an OOM kill would
otherwise wait out an hourly poll in front of an empty table. A button repeats that read on
demand and goes dead while one is in flight. Neither can storm the fleet, since a daemon
read in the last ten seconds is skipped and its stored copy served instead.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="https://raw.githubusercontent.com/Institut-du-Numerique-Responsable/PerfSentinelHub/main/docs/img/hub/launcher-incidents-dark.png">
  <img alt="The incidents screen with a row unfolded on its frozen findings" src="https://raw.githubusercontent.com/Institut-du-Numerique-Responsable/PerfSentinelHub/main/docs/img/hub/launcher-incidents.png">
</picture>

A row unfolds into the findings the daemon froze for that incident, each placed before
the incident or after it from its own stamp against the incident's; "after" names the
restart, the deploy or the incident itself by its kind. The capture
column carries the daemon's reading of how far back its ring still reached: complete,
partial, or empty. Times are relative, never dates, and the exact stamp sits in the
tooltip. Each finding shows the normalized query it was raised on, whole and wrapped,
since one endpoint often carries several, and its estimated impact, the findings
dashboard's avoidable I/O operations: traces seen times extra operations per trace, a dash
when the daemon has green scoring off. The findings open worst
first, then most seen, a click or a keypress on a column head sorts them by that column,
the same with Shift adds it as the next sort, its rank shown beside the arrow, and a field
above the table narrows them by endpoint or template. A Link column gives each
finding a level, strong, medium or weak, with its reasons in the tooltip and for screen readers,
or says it is being assessed: it shows how suspect a finding is, not a proven cause. The findings
open by that level, and a select beside the field keeps one level. When the daemon sent a
saturation reading, the note above the table gives it. Five selects narrow the list. Kind and service stay
in sight, and namespace, environment and daemon fold behind More filters, which says how
many of them are set. The namespace one appears once a row has carried one. The Hub applies them, so the older
rows a button loads next, a hundred at a time from the store rather than from the daemons,
follow the same filter. Under the table, one line per daemon says when its copy was read,
or that it was never read, so a quiet fleet never reads as a stale copy. A daemon that
refused the Hub's key on that route gets a banner naming the setting to fix, and its
findings stay collected.

An unfolded row carries an Analyse this window button under the note describing the
window, which opens New analysis on the incident's service and window, described under The
form follows the source. It opens on a trace backend, because a daemon takes no window and
the incident's own daemon would run its in-memory snapshot rather than the window. The pick
is the selected source if it is a trace backend of the incident's environment, otherwise the
first one of that environment, otherwise the selected source if it is a trace backend,
otherwise the first of the list. The correlations screen's links follow the same rule. The
link carries the incident's daemon as `source=<id>`, and an older link without it reads as
an unknown environment. The pick is never saved, so the source the operator chose stays what
the next visit opens on, and a Hub with no trace backend keeps the selection under a banner
saying a daemon takes no window. The link keeps its parameters, so it can be shared or
reloaded, and the New tab itself carries none. When a source in the Hub holds an ack credential, each finding of the
unfolded row ends with an Ack link, which opens [The ack page](#the-ack-page) on that
finding with the incident's daemon checked. Without one, a line under the table says the
findings are acknowledged in each daemon instead.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="https://raw.githubusercontent.com/Institut-du-Numerique-Responsable/PerfSentinelHub/main/docs/img/hub/launcher-handoff-dark.png">
  <img alt="New analysis opened on an incident's window, under the banner naming it" src="https://raw.githubusercontent.com/Institut-du-Numerique-Responsable/PerfSentinelHub/main/docs/img/hub/launcher-handoff.png">
</picture>

## The correlations screen

Each row is a pair of findings that kept following each other, one firing within seconds after the
other, as the daemons with `[daemon.correlation]` and `[daemon.hub_export]` on pushed it: the side
that fires first, the one that follows it, how many episodes the pair had in the range, the last
one, marked active while it runs, its peak trigger rate, its peak lift and its lowest q-value, the
median lag between the two and the daemon. A pair from a daemon older than perf-sentinel 0.52.0 has
no lift and no q-value, and shows a dash. A lift also shows a dash when the daemon expected no
co-occurrence for the pair. The rows are built in the browser from the episodes of the
range, a thousand at most, and a line under the table says when the read stopped there. A range, the last 24 hours by default, a
service matched on either side, a daemon and an "active now only" switch narrow the list.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="https://raw.githubusercontent.com/Institut-du-Numerique-Responsable/PerfSentinelHub/main/docs/img/hub/launcher-correlations-dark.png">
  <img alt="The correlations screen with a pair unfolded on its strip and its episodes" src="https://raw.githubusercontent.com/Institut-du-Numerique-Responsable/PerfSentinelHub/main/docs/img/hub/launcher-correlations.png">
</picture>

A row unfolds into a strip of the range, each episode in green above the incidents of the pair's two services,
coloured by kind as the incident chips are (an OOM kill red, a memory saturation orange, a restart
or a deploy blue, any other grey), a legend under it naming the kinds shown and each bar giving its span on hover. The strip starts at the pair's earliest
episode, a little before, rather than at the range's start, so a week of episodes in 180 days is
not crushed into its last pixels, even when one of its services had an older incident in the range: the
strip only shows the incidents it reaches, and up to four dated marks sit between
its ends. Then comes the list of its episodes: span, duration, peak trigger rate, peak lift, lowest q-value,
peak co-occurrences and the incidents each one overlaps, which open the incidents screen on that
incident. A ≈ after an episode's q-value says the latest test of the pair was approximate. Analyse
this window opens New analysis on the
episode's window, a minute wider on each side, and on the service of the side that fires first, as
the incidents screen does. Explain the last pair, shown when the Hub has a trace backend, opens New
analysis on the trace of one finding of the pair's last co-occurrence, with the other trace one
click away in the banner.

An unfolded incident lists the correlations active during it: the episodes of its daemon that
overlap the incident's window, up to its end once it has one, and that involve its service on
either side, in its namespace when the incident names one (a side grouped on no `k8s.namespace.name` stays),
each with a link to every episode of
its pair. That link, `#/correlations?pair_key=<key>`, is the one the Grafana correlations table
uses too: the screen opens on that pair over 180 days, unfolded, with a Show every pair button
to leave it. A daemon that pushed no correlation at all says so, so an empty block never reads as
a quiet one. On a phone the tables scroll sideways inside their frame, as the incident tables do, and
the page does not.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="https://raw.githubusercontent.com/Institut-du-Numerique-Responsable/PerfSentinelHub/main/docs/img/hub/launcher-incident-correlations-dark.png">
  <img alt="An unfolded incident listing the correlations active during it" src="https://raw.githubusercontent.com/Institut-du-Numerique-Responsable/PerfSentinelHub/main/docs/img/hub/launcher-incident-correlations.png">
</picture>

## The recap screen

The recap is the support for a team review: what wastes the most, and what moved since the previous
period of the same length. No language model writes it: every sentence is fixed copy and every figure
comes from the daemons' detection ledgers. It reads `GET /api/recap` ([the API](API.md#recap)), so its scope, its
filters and its detection volume are the ones of the findings list. A period (day, week or month, the
week by default), any day inside it, an environment, services, namespaces and an Engineering or
Management switch narrow it, and each choice is written in the address, `#/recap?period=day&view=pilotage`,
so a view can be sent as a link. The period is counted in UTC days and says so, while every timestamp
on the page, the moment an action was taken or finished included, shows in your own time with its zone
(`2026-10-29 14:32 CET`), the UTC moment on hover.

On a large database the recap takes minutes, so the screen asks the Hub to compute it as a job
([the API](API.md#recap-jobs)) and shows where it is: a bar of the share of the work done, the ten
steps each ticked off with its duration, marked running, or not needed that day, and the time since the
computation started. You can leave the page: the Hub goes on, and coming back picks up the same job, or
shows the result at once if it finished. Once computed, a line says when, and until when the Hub reuses
it (10 minutes for a period in progress or with a day still being counted, a day for a closed one), with Recompute beside it. Switching
between Engineering and Management, or opening every move of a group, reads the same computed recap
again; changing a filter starts another one and stops the one nobody follows any more. A write that
changes the recap, an action, a name or an acknowledgment, from this screen or anywhere else, computes it
again at the next visit. A Hub without jobs is read the way it was before,
in one request, with a banner that says leaving restarts it.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="https://raw.githubusercontent.com/Institut-du-Numerique-Responsable/PerfSentinelHub/main/docs/img/hub/launcher-recap-dark.png">
  <img alt="The recap screen: the period, four tiles, then the findings to fix first with their trend and their action" src="https://raw.githubusercontent.com/Institut-du-Numerique-Responsable/PerfSentinelHub/main/docs/img/hub/launcher-recap.png">
</picture>

Services and namespaces are checkbox lists. A button reads All services, or the first name ticked
and +N for the others, and opens a list with a search field, a box per name, the number ticked and
Clear all. Ticking several services keeps the findings of any of them, and a service with a
namespace keeps what matches both. The names are those of the period and the environment on screen,
read from `GET /api/recap/filters` ([the API](API.md#recap-filters)) the first time a list opens,
within the same scope as the recap and without a count. The recap is computed once, when the list
closes (Escape, a click outside or the button), not at every tick. A name ticked but absent from the
period stays in the list, marked not in this period, so it can be unticked, and a list shows every name the Hub returns but lets at most
50 be ticked. The address repeats the key, `#/recap?service=cart&service=checkout`, and a link written
with one value keeps filtering on it. When the Hub does not return the names, the list says so and
offers Try again, and what is ticked is kept.

The page reads like an agenda. Under the period line, the notes (sampled traces, traces shed under
memory pressure) and, when a daemon restarted or a day is not sealed yet, a banner saying the
comparison is not exact. Four tiles follow: the avoidable I/O, the carbon estimate (the share
attributed to the avoidable I/O in proportion to its count, an order of magnitude, "at least" when a
source sends no coefficient, never a ranking key), the active findings with the acknowledged ones
counted apart, and the actions with what the engine confirmed. While the period is in progress the
first two say so. Trends compare detections per trace, today included, with as many first days of the
previous period, and fall back to the closed days alone when no traffic figure exists. In the engineering
view, the title of a trend gives its rate ratio and its 95 % interval. In both views, the avoidable I/O
tile of a period in progress adds the volume of the closed days, comparable with the previous period's
figure. Seven "?" explain the period, the tiles, the ranking and what moved.

What to fix first lists the unacknowledged findings, those with avoidable I/O first by volume, the
others by severity below a separator, ten at first and every one behind Show all. A card carries the
type, the service, the endpoint, the suggestion, a magnitude bar relative to the first row and the
trend. Folded under it, open on the first card: the query or call, the suggested fix with its
framework and its reference link (only an http or https address becomes a link), the place in the
code, the confidence, the signature and the history of the action. A SQL template is laid out for reading: each clause
(`select`, `from`, every `join`, `where`, `group by`, `having`, `order by`, `limit`, `union`) starts a
line, and the columns stay grouped and wrap with the block. Keywords, tables, parameters and columns
take four theme colors, each at AA contrast in light and dark. Only blanks move, no token changes, so
what is copied is the same query. A statement over 600 characters is colored but not cut into lines,
and a route or a topic prints as it is. Take declares the action in the
name the Hub knows you by, the select beside it moves it between to do, in progress and done, and
the engine's verdict on a done action (confirmed, still detected, came back, or not
enough evidence yet) appears beside it. Beside the owner, Take over hands the action to you and keeps its status,
Unassign me or Unassign clears the owner, and Assign… opens a field that sets it to anyone, offering
the people the recap's actions already name (the Hub keeps no directory); on a finding with no action,
Assign… declares one to do. Acknowledge opens the ack page. Name this, or Rename, gives the endpoint a
business name that titles the row, in Management too. An action's owner reads as a name: the one the
sign-in gave, else one made from the identity (`alice.martin@acme.com` reads Alice Martin), with the
identity on hover. A refusal, no identity or no permission, shows the Hub's own sentence in the card.

Incidents follows, when the period had any: a tile with their count, once per incident whichever
source saw it, the previous period's count under the same cut as the other tiles, and the count per
kind. Under it, Recurring suspects lists the findings linked strongly or moderately to
those incidents, the most often strong first: the type, the service, the endpoint when the view
shows it, where it was strong by kind and how often medium, and a link to the Incidents screen. A
link level says how suspect a finding is, not a proven cause. The Engineering view keeps ten
suspects, the Management view three, each saying how many it leaves out.

What moved lists new, gone, up, down, came back and done but still detected findings, the groups that
hold something only. Gone is a presumption, not proof that the fix shipped. On the first day of a
period nothing is compared, and the page says so rather than claiming nothing moved.

The Management view reads the same ranking in plain words: the top five problems as a fixed sentence per
type, the label of the endpoint when someone named it (else the endpoint under the service), the
figure as unnecessary operations, the trend and the action, read only. It carries no technical
word, and its seven help texts do not either.

### Observed detector precision

In the Engineering view only, under What moved, a table gives per detector how many of its findings
were acknowledged, then the false positive share and the effective one, which adds the intentional
acks, each among the acks that carry a kind, from `GET /api/detectors/precision`
([the API](API.md#detector-precision)). The two figures after a share, `21% [8, 48]`, are its Wilson
95% interval, wide when few acks carry a kind; a screen reader hears it in words. A detector with
fewer than five acks with a kind shows a dash in both share columns, which a screen reader hears as
not shown, and a note under the table explains the dash when a row has one. The table follows the
period and the environment, not the service or namespace filters, and says so when one of those is
set. A note counts the daemons left out because the Hub could not read all of their acks. Four
sentences under it give the limits of these shares: most findings are never acknowledged, the
acknowledged ones are not a random sample, a false positive label is the developer's word, and
intentional is no detector error, see
[LIMITATIONS.md](LIMITATIONS.md#what-the-detector-precision-claims). The Management view neither
shows nor reads it.

### Reports

Under What moved, Reports lists the frozen copies of closed periods, newest first, from
`GET /api/recap/reports` ([the API](API.md#recap-reports)). The section is absent for a caller the Hub
does not let read them: it needs `recaps.read`, or `findings.read` for the reports one generated. A row
names the period and where the report came from, `Week 2026-10-19 to 2026-10-25 · weekly-shop` for a
subscription, `Day 2026-10-28 · on demand by alice` for one somebody asked for, with `· incomplete`
when a day was not sealed or a daemon restarted. Under it come the moment it was written, in your own
time, and what became of it: one pill per delivery (`webhook ops-chat: delivered`,
`email pm@example.test: failed (550), 1 try`, `webhook ops: pending (500), 3 tries`), green once
delivered, red once failed, grey while the Hub still retries. A report that went nowhere says why:
`Archived, not sent: nothing moved` (a period where nothing moved is archived and never delivered),
`Archived, no destination` for a subscription that lists no webhook or address, and
`On demand, not sent` for a report somebody generated, which is never delivered.

Management and Engineering download the frozen page of each view, one self-contained file that opens
offline, in light and dark, with no script but the two that set the theme and the times. A report
carries only the views it was frozen with.

Generate a report freezes the period and the filters the screen shows, in your name, from the
copies you can read: with no date chosen it is the last closed period, and a day inside a period that
has not ended is refused with the Hub's sentence in the section. It also refuses when the Hub does not
know who is asking, which is the case of a browser behind no sign-in or identity proxy, and when your
access holds no `findings.read`. A success adds the row at once.

A report keeps one language: the language on screen for a report generated here, the subscription's
`Language` for a scheduled one. Its two downloads open in that language. A mailed report reaches each
address in that address's own language, see [the configuration](CONFIGURATION.md).

## Share cards

Under the reports, when the Hub signs cards (`Hub:Cards:Organisation` is set and you may create cards),
Share a result turns the result of a closed period into an image or a carousel to post. As in the recap, no
language model writes a card: the Hub computes every figure and the engine prints fixed wording. It
reads and writes
`/api/cards/*` ([the API](API.md#share-cards)). The section stays closed behind Create a card. When
the Hub's engine has no `card` subcommand, a banner says so in place of the section.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="https://raw.githubusercontent.com/Institut-du-Numerique-Responsable/PerfSentinelHub/main/docs/img/hub/launcher-card-dark.png">
  <img alt="The card section: what to tell, the closed period and what it holds, your words, the card's language and format, then the preview with the attachment check" src="https://raw.githubusercontent.com/Institut-du-Numerique-Responsable/PerfSentinelHub/main/docs/img/hub/launcher-card.png">
</picture>

The form reads in the order one decides. What to tell is a story (one confirmed fix, in everyday
words), a curve (how much of the work was avoidable, period after period) or a collective (how many
fixes were confirmed by observation, and where). The period is a week, month, quarter, half-year or year,
picked with arrows that stop at the last closed one, so a period still running cannot be chosen. It
starts on the recap filter's period when that one is closed. Under it the screen says what the period
holds before anything is signed: the days recorded and the sources, the days with a restart, the share
of traffic the figures cover, and the environment, taken from the recap filter. A card covers every
service of that environment: the service and namespace filters do not apply. A period the card cannot
cover shows the Hub's reason and disables Preview and Download; a curve whose previous period is not
whole offers a story or a collective card instead.

A story lists the fixes confirmed by observation in the period, the one with the largest volume before
the fix picked first, beyond five behind Show all. Its everyday name is pre-filled from the name
remembered for the endpoint, and a box remembers a new one for everybody, when your access holds
`labels.write`; otherwise the box is disabled and a sentence says why, and the card still prints the
name. The title and the team (48 characters each) and the everyday name (80) print as typed, in either
card language. A character the card's font cannot draw, an emoji for one, is flagged under its field
as you type, and the engine's own refusal lands there too.

The card downloads as an image (PNG), an image to print or scale (SVG), which stays sharp at any
size, a smaller image to archive (JPEG XL), or a carousel (PDF). The JPEG XL holds the PNG's pixels,
losslessly: keep it to archive or send, and post the PNG, since social networks do not accept
JPEG XL. Preview
renders the card: the image in a light frame, whatever the Hub's theme, the PNG for a JPEG XL
choice, the carousel in the browser's own PDF viewer. A choice changed after a preview dims it and
says so, except a move between PNG and JPEG XL, which shows the same image; Download always makes
the card from the form as it stands. Under the preview, the line the check page will print, and
Verify attachment, which renders the card once more and has the engine check its key under the
organisation's domain, through `cloudflare-dns.com` and the domain itself, the only call of the
section that leaves the Hub. When one of the two places that publish the key, the DNS line and the
`.well-known` file, does not answer, the check reads "Could not check", never attached. A revoked
key, a key other than the one published, or a card dated outside its key's period reads as that
verdict, not as a failed check. The check also says whether the card file is the one signed, and lists the figures as signed, exact, to
compare with the preview, which rounds them down. Without
`Hub:Cards:Domain`, a sentence says the check page shows the
Hub's cards as "Signer not verified". The card language, English or French, is remembered in this
browser. Country of the equivalences picks the table the card's everyday equivalent comes from:
France, United Kingdom or United States, starting from `Hub:Cards:Country`, France when it is unset.
Another country sends France and says so under the choice, since Perf Sentinel has no table for other
countries yet. The country is not remembered: a reload starts again from the Hub's.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="https://raw.githubusercontent.com/Institut-du-Numerique-Responsable/PerfSentinelHub/main/docs/diagrams/svg/share-card_dark.svg">
  <img alt="A share card prepared by the Hub, signed by the engine, its key published and the card checked" src="https://raw.githubusercontent.com/Institut-du-Numerique-Responsable/PerfSentinelHub/main/docs/diagrams/svg/share-card.svg">
</picture>

Administrators also get Signing key and organisation, folded and reachable while the section is
closed: the record name and each key's DNS line, the `.well-known` file indented for reading and
copied as served, Rotate key, and per key a Revoke that asks inline for the first day it may have
leaked, with no default date, and says what the revocation changes before it is confirmed.

## The disclosures screen

The periodic disclosures a scheduled job published, see [API.md](API.md#disclosures). A rail of
the last twelve quarters at most, up to the current one, opens the screen: each cell reads the
integrity level of the quarter's disclosure, internal, withdrawn, "not published", or how many
days the current quarter has left. A legend under it tells the two kinds of mark apart. A dashed
level is what the report declares about itself. A solid mark is what this Hub recomputed when
the report arrived, the content hash and an attestation that names it. The signature is checked
on the reader's machine, never here.

One card per disclosure follows, newest period first: the period and its dates, its chips, its
headline figures, when it was published and when a signed copy replaced it, whether the PDF
rendered here, and buttons to download the PDF and each file. A banner says when a disclosure
was withdrawn, by whom and why, when an official one carries no signature, and when the Hub has
not rendered it, with the reason. The screen ends on the commands a CI job runs to produce,
sign and publish the next one.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="https://raw.githubusercontent.com/Institut-du-Numerique-Responsable/PerfSentinelHub/main/docs/img/hub/launcher-disclosures-dark.png">
  <img alt="The disclosures screen: the rail of quarters, then one card per disclosure, one of them withdrawn" src="https://raw.githubusercontent.com/Institut-du-Numerique-Responsable/PerfSentinelHub/main/docs/img/hub/launcher-disclosures.png">
</picture>

A card opens the disclosure's own screen:

- **Integrity**, who checked what: the content hash and the binding, checked by this Hub and
  its engine version, the signature, for the reader to check with `verify-hash` against the
  expected signer, and the audit, only ever declared. Then the `content_hash`, the
  `report_uuid`, the expected signer and the verify command to copy.
- **Files**, each one downloadable, with `SHA256SUMS` for `sha256sum -c`.
- **Share links**, with their state, author, expiry and download count. A new link is shown
  once, with its PDF address and the `report.json` beside it, which `verify-hash --url` reads.
- **Deliveries**, each webhook event by the webhook's name, its state, attempts and last
  status.
- **Applications**, and **Method and limits** with the disclaimers, read from `report.json` as
  the report states them. A v1.8 report whose total holds database or broker host energy adds
  a `Database hosts` or `Broker hosts` row, which no application carries. Each share is taken
  over the report's `total_energy_kwh`, as in the PDF. A host row says `in K of N windows`
  when the totals held it for part of the period only.

A holder of `disclosures.manage` the Hub can name, through a session or the trusted identity
header, also gets New share link, Render again on a disclosure not rendered, Retry on a
delivery that has not gone through, and Withdraw, which asks for a reason and says the step is
final. On a Hub without access control, that is whoever the Hub can name. An internal or
withdrawn disclosure offers no share link.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="https://raw.githubusercontent.com/Institut-du-Numerique-Responsable/PerfSentinelHub/main/docs/img/hub/launcher-disclosure-dark.png">
  <img alt="One disclosure: its figures, applications, who checked what, its files and its share link" src="https://raw.githubusercontent.com/Institut-du-Numerique-Responsable/PerfSentinelHub/main/docs/img/hub/launcher-disclosure.png">
</picture>

## The ack page

One screen acknowledges or revokes a single finding, and no tab leads to it. Acks are made
from the Grafana findings dashboard, the HTML report, the TUI or the CLI, and this page is
where a Grafana link lands.

Three ways in:

- `/?ack=<signature>&environment=<environment>&source_id=<id>`, each value percent-encoded
  and the last two optional. A query and not a hash, because a hash is lost when the
  identity provider asks for a password on the way in. On load the launcher turns it into
  the route below, and the query leaves the address bar.
- `#/ack?signature=<signature>&environment=<environment>&source_id=<id>`, the route itself.
  `environment` and `source_id` are optional and only decide which rows start checked. A
  blank one reads as absent, which is what Grafana sends for the All choice of a variable.
  An environment past 256 characters or carrying a control character makes the link
  incomplete.
- The Ack link on each finding of an unfolded incident, which names the incident's daemon.

The page reads the finding from `/api/findings` by its exact signature and shows its type,
severity, service, endpoint, operation template, first and last seen, and status. A link
with no signature, or with one past the Hub's bounds, says that it is incomplete, and a
signature the Hub holds no finding for says so. Neither falls back to another screen.

A second read of the same route, windowed over the last 7 UTC days, today included, from
the start of the UTC day six days back to now on the browser's clock, adds the detections
to the card. The facts gain
`Detections (7 days)`, the count over every source, and `Avoidable I/O (7 days)` when the
daemons counted the extra I/O. A count that falls short, a day still open for one, reads
as a lower bound with a ≥ sign, and as `?` when no day of the window is known. Under the
facts, one line per source gives its count, its avoidable I/O and, in parentheses, why it
falls short, in words. The reasons are listed under [What the Hub adds to a
finding](API.md#what-the-hub-adds-to-a-finding). A window with no detection the Hub knows
reads "No detection known in the last 7 days". Any failure of this second read, a refused
request or an answer that is not a list, leaves the card and the form as they are and adds
the one line "The Hub could not read the detections of the last 7 days."

Below it sits one form: a required reason, a required kind, an optional expiry, and one row
per source that carries the finding. The kind says what the ack says about the detector, and
it has no default: False positive (the pattern is not there, the detector is wrong),
Intentional (the pattern is real and kept on purpose) or Other (deferred, duplicate, out of
scope). Acknowledge stays disabled until one is picked, and the group is flagged invalid,
with its message, once the reader has left the reason they typed or the group itself. A
revoke takes no kind: while only revokes are ticked, the group is disabled and says so. A daemon
older than perf-sentinel 0.52.0 ignores the kind, and the ack reads back without one. The expiry is
a day, sent as the last second of that day in UTC, and an empty one is a permanent ack. When no
source carrying the finding can take an ack from the Hub, the page prints the daemon's own
`perf-sentinel ack` command for it instead. A line under the field reads the expiry back in UTC,
"Holds until 2026-11-30 23:59:59 UTC.", beside the date the browser shows in its own locale.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="https://raw.githubusercontent.com/Institut-du-Numerique-Responsable/PerfSentinelHub/main/docs/img/hub/launcher-ack-dark.png">
  <img alt="The ack page on a finding four daemons carry, one row per case" src="https://raw.githubusercontent.com/Institut-du-Numerique-Responsable/PerfSentinelHub/main/docs/img/hub/launcher-ack.png">
</picture>

An ack hides a finding, so the link's context decides which rows start checked, among the
rows something can be done on. When the link names a source, that row alone is checked.
Otherwise, when it names an environment, the rows of that environment are. With no context
at all, a row starts checked only when it is the one row something can be done on. Every
other row stays visible and can be ticked by hand, so a link opened from production never
writes to staging or to a CI daemon unless the reader asks for it.

| The source                                        | Its row offers                               |
|---------------------------------------------------|----------------------------------------------|
| relays, and the Hub mirrors no ack from it        | Acknowledge                                  |
| relays, and holds an ack taken at runtime         | Revoke, beside who took it, when and why     |
| relays, and holds an ack of the CI baseline       | nothing                                      |
| relays, and its ack state is unknown              | both buttons, and the row names `acks_state` |
| has no ack credential, or is no longer configured | nothing, and the row says which              |

A source relays when `ack_relay` is true on `/api/sources`. An ack read is conclusive at
`ok` and `truncated`, the two states the Hub mirrors acks from. Anywhere else the ack state
is unknown: the Hub cannot tell an unacknowledged finding from one already acked, which is
the case of every daemon below 0.24.0 and of any daemon whose last ack read failed. The
relay would still answer, so such a row stays actionable and both buttons apply to it when
it is checked. The daemon refuses the one that does not apply, an ack of a finding already
acked or a revoke of one that is not, and its answer shows in that source's result line. A
row whose ack the Hub already mirrors keeps Revoke, or nothing for a baseline ack, whatever
the state reads.

A baseline ack cannot be revoked here because it cannot be revoked anywhere at runtime: the
daemon's own API answers `404` to it, and the baseline changes by editing its file under
review, through a pull request. See [LIMITATIONS.md](LIMITATIONS.md).

One submit acknowledges on every checked source, because acks live in each daemon's own
store and nothing fans one out. The launcher sends one relay request per source, one after
the other, then prints one line per source, with the Hub's own reason on a refusal, and
reads the finding again so the rows show the new state. One source refusing costs the
others nothing. A row the reader unticked stays unticked through that read, so a second
submit never reaches a source they left out.

Who may use it is the relay's rule, not the page's: a `Hub:Auth` session, or the identity
a proxy sets once `Hub:AckRelay:TrustIdentityHeader` is on. Anybody else gets the relay's
`403` on submit, and the ack is taken in the name the Hub knows the caller by. See
[API.md](API.md#ack-relay) and [AUTHENTICATION.md](AUTHENTICATION.md#how-it-works).

### Pull requests only in an environment

A team that acknowledges through pull requests only in one environment, a CI daemon for
instance, gives that source no ack credential: `AckHeaderName` and `AckHeaderValue` stay
unset on it, see [CONFIGURATION.md](CONFIGURATION.md#the-ack-credential). Its row then
offers nothing, and the Hub has no write path to that daemon. The acks of its baseline are
still mirrored and shown on the row, with `source` reading `toml` in `acks` on
`/api/findings`, and they can only be changed in the file.

Do not set `[daemon.ack] enabled = false` on that daemon to close runtime acks, because the
daemon then stops loading the TOML baseline too, see the engine's
[ACK-WORKFLOW.md](https://github.com/Institut-du-Numerique-Responsable/perf-sentinel/blob/main/docs/ACK-WORKFLOW.md).

## When no grant reaches you

With `Hub:Access` on, `/api/status` answers `403` to a signed-in caller no grant reaches.
The Hub is up, so the launcher does not show its unreachable banner. Every route shows
[Your access](#your-access) under the banner "No grant on this Hub reaches you. An
administrator grants access in the Hub's configuration." The tabs and the version chip are
gone, since each tab would lead to the same refusal, and the identity chip still names the
caller. In place of an empty reach, a block to copy holds what an administrator needs: the
name, the id they list in `Admins` or `Members`, and the groups a grant can name. Any
other failure of `/api/status` keeps the unreachable banner. See
[ACCESS-CONTROL.md](ACCESS-CONTROL.md).

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="https://raw.githubusercontent.com/Institut-du-Numerique-Responsable/PerfSentinelHub/main/docs/img/hub/launcher-no-grant-dark.png">
  <img alt="The no-grant banner above the caller's access, with the request to send an administrator" src="https://raw.githubusercontent.com/Institut-du-Numerique-Responsable/PerfSentinelHub/main/docs/img/hub/launcher-no-grant.png">
</picture>

With access on, each source in `/api/sources` carries the caller's `permissions` there. The
New analysis form offers only the sources whose list holds `analyses.run` and says how many
it leaves out, as "2 of 4 configured · 2 need analyses.run". A daemon row on the Sources
screen unfolds only where the list holds `sources.read`, which its view needs, and says
"details need sources.read" under its name otherwise. Without a list, as with access off,
nothing is withheld.

## Your access

The identity chip links to `#/access` when `GET /api/access` answers, which is with
`Hub:Access` on; a `404` leaves the chip plain text, and a `#/access` link then opens a page
saying there is no access page on this Hub, as any unknown route says it has no screen. The page changes no right, since rights are declared in the
Hub's configuration (Helm values `hub.access`) and nowhere else. Its one action revokes a
terminal token. It shows:

1. **Signed in as.** The identity, how (browser session, terminal token or machine token)
   and until when, that a group change at the provider applies at the next sign-in, and
   "Your id, for an administrator", the subject as selectable text.
2. **Your groups.** Chips marked provider or internal.
3. **What you reach.** Project, group, role and permissions per grant. A grant on `*`
   reads "Everything, including records no project covers".
4. **Your terminal tokens**, from `GET /api/tokens`: the ones `perf-sentinel login` got for
   this caller, with the address the login was requested from, creation, expiry and last
   use ("never" until the first). **Revoke** asks once more, as **Confirm revoke**, and
   leaving the button or pressing Escape puts it back. The confirmed click sends
   `DELETE /api/tokens/{id}`, says in the card what happened (the terminal gets a `401` on
   its next request, or the token was already gone, or it is still valid and why) and moves
   the focus to the card. See [AUTHENTICATION.md](AUTHENTICATION.md#terminal-sign-in).
5. **Projects you reach**, for a member: each project those grants name, with its patterns
   written as `source lab-daemon · service checkout-* · attribute team=shop`. An
   administrator gets a link to Coverage instead.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="https://raw.githubusercontent.com/Institut-du-Numerique-Responsable/PerfSentinelHub/main/docs/img/hub/launcher-access-dark.png">
  <img alt="The access of a member of two team groups, with their terminal token" src="https://raw.githubusercontent.com/Institut-du-Numerique-Responsable/PerfSentinelHub/main/docs/img/hub/launcher-access.png">
</picture>

## The coverage screen

The Coverage tab appears for an administrator alone; a member who follows a `#/coverage`
link lands on their own access. The screen starts with what asks for a change:

1. **Needs attention.** The services, attribute values and sources no project covers, with
   their finding counts and the sources each was seen at by name. Findings no project
   covers are read only through grants on `*`. Each list stops at its first 200 entries
   and says so.
2. **Patterns to paste.** One YAML line per uncovered service, attribute and source, with
   a Copy button, ready to go under the `patterns` of a project in `hub.access.projects`.
   Values are quoted, so a `*` or a `=` keeps its meaning.
3. **Deployments that disagree on a project attribute.** The finding copies a project's
   attribute pattern reads but cannot write, because the copy carries two values of the
   key or was also seen under a grouping without it. An attribute grant reads them but
   cannot acknowledge them, see
   [ACCESS-CONTROL.md](ACCESS-CONTROL.md#reading-conflicts).
4. **Terminal tokens, everyone's**, with the same Revoke.
5. **Configuration**, as the Hub loaded it at its last start, one fold per part with its
   count: projects, roles (built-in ones marked), grants, internal groups and their
   members, admins by id and by group, machine tokens with their expiry as "expired", "in
   less than a day" or "in N days", never their value, and local accounts by name, never
   their hash. An empty part says "None declared."

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="https://raw.githubusercontent.com/Institut-du-Numerique-Responsable/PerfSentinelHub/main/docs/img/hub/launcher-coverage-dark.png">
  <img alt="The coverage screen of an admin: what no project covers, the patterns to paste, the conflicts, every terminal token and the configuration with the grants unfolded" src="https://raw.githubusercontent.com/Institut-du-Numerique-Responsable/PerfSentinelHub/main/docs/img/hub/launcher-coverage.png">
</picture>

The terminal sign-in page, `/device`, is not a launcher screen: the Hub serves it on its
own, with a policy that allows no framing and no inline script, for a browser approving a
`perf-sentinel login`. The code field takes the focus and accepts the code in any case,
with or without its dash. Once the code is verified, the focus moves to where and when it
was requested. A code from another network turns **Approve** into **Approve anyway**,
which the page announces, and the outcome is announced and takes the focus once the
buttons are gone.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="https://raw.githubusercontent.com/Institut-du-Numerique-Responsable/PerfSentinelHub/main/docs/img/hub/hub-device-dark.png">
  <img alt="The terminal approval page with a pending code entered, before Approve or Deny" src="https://raw.githubusercontent.com/Institut-du-Numerique-Responsable/PerfSentinelHub/main/docs/img/hub/hub-device.png">
</picture>

## The sign-in page

With a [local account](AUTHENTICATION.md#local-accounts) declared, a browser without a
session lands on the Hub's own sign-in page, `/auth/sign-in`, instead of the provider's.
It is not a launcher screen either: one self-contained page with its styles inline and no
script, since the launcher's files sit behind the sign-in. It carries the launcher's logo,
inline, its typeface, DM Sans written into the stylesheet as `data:` fonts, and its
palette, light or dark after the system. **Sign in with single sign-on** comes first and leads to the provider; **Sign in
with a local account** is folded below it, with the note that it is for when single
sign-on is unavailable and that every local sign-in is logged. After a refused attempt the
fold opens with the reason, never with what was typed. Either way the browser comes back to
the page it asked for. The launcher itself is unchanged: on a `401` it reloads, and the
reload is what reaches this page. A page that renders whether or not the provider answers
is the point: the launcher never sends a browser straight to a provider that is down.

The server writes this page and the terminal approval page in English or French: `?lang=en` or
`?lang=fr` first, else the language last picked with the launcher's button (the
`perf-sentinel-lang` cookie it writes), else the browser's `Accept-Language`, else English. So a
lapsed session's reload comes back to the language the reader chose. Each carries the launcher's
FR/EN button as a link to the same page in the other language, and a refused sign-in answers in the
language of the form it came from. A language picked on these pages is not stored.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="https://raw.githubusercontent.com/Institut-du-Numerique-Responsable/PerfSentinelHub/main/docs/img/hub/hub-sign-in-dark.png">
  <img alt="The Hub's own sign-in page, with the local account fold opened" src="https://raw.githubusercontent.com/Institut-du-Numerique-Responsable/PerfSentinelHub/main/docs/img/hub/hub-sign-in.png">
</picture>

## The guide

Guide, in the top bar and a "?" alone on a phone, opens a menu of two choices: Understand this
screen walks the screen on show, and I am… chains the screens of a role. The page a caller no grant
reaches offers only the first, since every screen of a path would show the same refusal.

Every screen has its guide: New analysis, Recent, a run and its report, Sources, Incidents,
Correlations, both views of the recap, Disclosures and one disclosure, Your access and Coverage. The
ack page and an unknown address have none, and the button is absent there. When the Hub's status
cannot be read, every address draws the same page, and the button is absent too, except on the page
a signed-in caller no grant reaches: its guide is the one of Your access, and walks who you are,
your groups and your terminal tokens under the banner.

A cutout lights one part of the page at a time and dims the rest, and a card says what that part
means, with `4 of 11`, Previous, Next and Quit. A step can put numbered marks on its parts, and the
card names them under the same numbers. A part the page does not show, such as Reports for a caller
who cannot read them or a field the chosen source does not take, is skipped and left out of the
count. The last card says what you can now do.

A detail behind a fold is read only if you unfolded it before opening the guide: an incident's
frozen findings, a pair's episodes, a daemon's gauges. Left folded, it has no step, and on Incidents
and Correlations the row's step asks you to unfold a row and open the guide again. A detail still
loading when the guide opens adds its step when it arrives.

I am… lists five roles, each with its question and what its path brings:

- Dev, the Engineering recap: the finding that costs the most, the query at fault and the
  suggested fix.
- Tech lead, the Engineering recap then New analysis: what the team takes on this week, then an
  analysis run without overloading the trace backend.
- Architect, Correlations, Incidents then Sources: which pairs of findings keep coming back, which
  incidents the daemons recorded, and which sources no longer answer.
- Project manager, the Management recap: the table to present in the meeting, and the figure to
  quote.
- CTO, the Management recap then Disclosures: whether it is getting better, which figure to quote,
  and how to read the list of public reports.

A path moves from screen to screen itself, with `screen 1 of 2` beside the step count and Next
screen on a screen's last card. A screen that does not show for you, such as Disclosures for a
caller without that tab, is skipped and named on the last card. A screen that shows an error or a
refusal says so and offers Next screen, or Close on the path's last screen. Quit stays where you
are. The browser remembers the role
last chosen, under `perf-sentinel:guide-role` in `localStorage`, so the menu ticks it next time. It
is kept nowhere else, and a browser that refuses storage ticks nothing.

While the guide is open, the page behind it takes no click and no key, but it still scrolls: no view,
action or report can change behind the guide. Escape quits, the left and right arrows move from step
to step, Tab stays in the card, and the focus goes back to the button on exit. In the menu, the up
and down arrows, Home and End move, and Escape or a click outside closes it. Another screen or the
other view, reached by the browser's back button too, closes the guide, except the next screen of a
path. With reduced motion set, the page jumps to each part instead of scrolling to it.

The guide reads only what the screen already loaded and starts no computation. Opened while a screen
loads, it says so and starts when the data arrives; when the screen could not be read, it says so
and only offers to close. It sends no request, changes nothing on the Hub and unfolds nothing. A
path only moves the address, and each screen then reads what it reads when you open it yourself: a
path that enters the recap computes it as the tab would, and the guide itself never starts a
computation.
The figures the guide quotes are written by the same functions as the screen's, so they read the
same.

## Safety

Nothing from the server is ever written with `innerHTML`. Every displayed string is a text
node.
