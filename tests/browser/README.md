# Browser demo suite

Captures the launcher screens that `docs/` and the README show, and the Hub's
own sign-in and terminal approval pages. It produces
artefacts, not assertions: nothing here gates CI, and `make verify-fast` does
not run it.

```bash
npm install
npx playwright install chromium
npm run demo
```

Output lands in `docs/img/hub/`: eight screens as `<name>.png` (light) and
`<name>-dark.png` (dark), plus `launcher-handoff.png`, New analysis as an incident
link fills it, and `launcher_light.gif` and `launcher_dark.gif`. The seventh is
`launcher-ack.png`, the ack page opened the way a Grafana link opens it, and the eighth
`launcher-recap.png`, the recap of the week in progress. `launcher-card.png` is the recap's
card section with a curve card previewed. It needs an engine with the `card` subcommand,
named by `HUB_ENGINE_BINARY`: on an engine without it the recap shows no card section and
the still is skipped. `global-setup.ts` turns cards on (`Hub__Cards__Organisation` and
`Hub__Cards__Domain`) and pushes a ledger from the month before last up to today, every closed
day sealed with its avoidable and total operations, which is what a curve compares. Its carbon is
priced at the rate and with the bounds of the day `daemon-detections.json` captured, and today
carries that capture's signatures scaled to the day's volume, so the recap's CO2 tile prints a range. The GIFs
walk the four screens with a tab, plus the run and the report opened from them,
and end on the handoff. The ack page is left out of the tour: it is reached by a
link from outside the launcher, and the incidents table's own Ack link has no
finding to land on in these fixtures, because the incidents daemon is seeded
with its own endpoints while the fleet's findings come from the engine's demo
trace file.

Five more screens exist only with sign-in and access control on, and are
captured the same way, light and dark, from a second Hub (`demo/access.spec.ts`):

- `launcher-access.png`, Your access for a member of two team groups, with
  their terminal token;
- `launcher-coverage.png`, the Coverage screen of an admin: what no project
  covers, the patterns to paste, the conflicts, everyone's terminal tokens and
  the configuration with its Grants part unfolded;
- `launcher-no-grant.png`, the banner a signed-in caller no grant reaches gets,
  above their access and the request to send an administrator;
- `hub-sign-in.png`, the Hub's own sign-in page, its local account fold opened;
- `hub-device.png`, the terminal approval page with a pending code entered and
  verified, before Approve or Deny.

## The guide's walk

`demo/guide.spec.ts` and `demo/guide-access.spec.ts` are the specs here that assert rather than capture.
The second walks the Access and Coverage guides on the access-on Hub, as a member, an admin and a
caller no grant reaches, in the `guide-access-*` projects. The first walks the guide of every other
screen, the menu and the role paths on the Hub global-setup stands up, at 1280 and 390 px, light and
dark, and on the Management recap: every step and the focus on exit, a redraw during a step, the wait card while the recap job is
held running (and no request added), the failed card, a row taller than the window, the browser's
back button, the page behind left inert, the figures of the titles against the tiles in English and
French, the entry on the same row as the theme and language buttons, no sideways scroll
and reduced motion. Both specs also open every screen that has a table or a block of code, its folds
unfolded, and check that each box scrolling sideways is a named tab stop and that a table frame that
fits is none, the first in English and French. It writes nothing to `docs/img/`, and `npm run demo`
leaves it out, since it runs the capture projects only. Run it by its projects:

```bash
npx playwright test -c playwright.demo.config.ts --project 'guide-*'
```

The setup is the whole demo's, engine binary included. Like the stills, it refreshes
`demo/fixtures/hub-embed.json` on the way, so restore that file afterwards unless the capture was
meant.

`demo/ack-kind.spec.ts` asserts the ack form's kind field in the `ack-kind` project: a fresh form
stays calm, the group is flagged once the reason is left, it is disabled and says why while only
revokes are ticked, and the bodies sent carry the kind for an ack and none for a revoke. It needs the same
setup, and the embed fixture it rewrites is restored afterwards.

## What global-setup has to build first

The Hub has no seeder, no fixture loader and no demo mode. Its validation
refuses to start without a source, and a daemon view is read live rather than
from storage. A populated screenshot therefore needs a Hub that is really
running against daemons that really answer, so `global-setup.ts` stands up:

- four fake daemons (`demo/fake-daemon.js`) replaying the captures in
  `demo/fixtures/`,
- the Hub, built from this checkout and run from its own binary,
- four analysis runs submitted through the API, chosen for the states they end
  in: two succeed, one hits an unreachable source, one is refused before it is
  queued because the window outruns what the backend keeps,
- a second Hub from the same build with `Hub:Auth` and `Hub:Access` on: a fake
  OAuth provider (`demo/fake-provider.js`) whose account chooser signs in Ada (an admin group), Sam (two team groups) or
  Noor (a group no grant names), a
  local account, which puts the Hub's own sign-in page in front, three projects,
  their grants, a machine token, `TrustedProxyNetworks` for terminal sign-in and
  a `MetricsPort` bound beside the main port. It polls two of the fake daemons.
  The token tables are filled by the device flow itself, once per person and
  run: the spec starts a `perf-sentinel login` the way the CLI does, approves
  it on `/device` and collects the token.

## The fixtures are captures, not inventions

`demo/fixtures/` holds what a real daemon answered. `daemon-config.json` is its
`api/config` verbatim. The findings come from
`perf-sentinel analyze --format json` on the engine's own demo trace file, so
every detector, severity and service in the screenshots is one the engine really
produced.

`demo/capture-fixtures.sh <engine>` refreshes all of it against a live daemon.
Run it when the engine version moves, so the screenshots keep showing what the
engine currently answers.

Only the gauge values in `daemon-status-*.json` are chosen: an idle daemon
reports zeros, and a screenshot of zeros teaches nothing. One daemon sits near
its cap so the toning shows, the other is comfortable.

The acks are captured the same way, from two more daemon runs, because one
daemon cannot hold both kinds of ack on one signature: it refuses an ack of its
own on a signature its CI baseline already carries. One run takes the ack at
runtime, the other loads a baseline holding it, and the three listings that come
out give the ack page a row per case on a single finding: a daemon that relays
and holds no ack, one that holds its own, one whose baseline holds it. The
fourth row is the daemon carrying no ack credential, which is configuration and
not a capture.

Only the ack on a finding the page does not show carries an expiry. The Hub
serves a mirrored ack while its expiry is ahead and drops it afterwards, so a
dated one on the page's own finding would empty that row a few months after the
capture and the screen would read as if nobody had ever acknowledged anything.

The run that takes the ack at runtime also takes typed acks (intentional, false positive, other) on
findings the Orders daemon alone carries. The recap's detector precision shows a share only once five
findings of one type carry a typed ack, and the demo trace file holds one finding per detector. So
`daemon-findings-acked.json` comes from `analyze` on traces the script writes, one pattern per
endpoint: enough typed acks on the n+1 queries and the repeated reads for their shares to show, too
few on the slow queries, which keep the dash.

The stamps of the finding itself are held to the same rule the other way round.
`first_seen_ms` is pinned in `daemon-findings.json`, while the Hub dates a
finding's `last_seen` by its own clock, so the fake daemon slides the findings
listing forward to the present as it serves it. Left alone, the ack page would
print a finding first seen a year before it was last seen.

The incidents are captured the same way, from a daemon fed five Alertmanager
deliveries carrying three `namespace` labels and one alert without, so the
column shows both a value and the empty cell, and the fake daemon slides their
stamps forward to the present as it serves them. The screen prints every time as an age, so a body captured last
quarter would put "3 months ago" on an OOM kill and read as a broken screen.
One delta over every millisecond field, so the windows, the frozen findings and
the before-or-after-the-restart reading keep the distances the daemon measured.

## The groupings on the access Hub are written, not captured

The admin's Coverage screen lists attribute values no project covers and the
conflicts, and both need findings carrying grouping attributes. The engine's
demo trace file has none, so no capture does. The access Hub therefore gets a
third daemon source nothing listens for, and the setup pushes captured findings
to it through `POST /api/import/findings` with a `team` grouping added: most
under `team=shop`, the rest under `team=payments`, then one signature again
under `team=payments` and another under no grouping, which is what makes two
conflicts. Only the grouping is invented; every finding is a captured one. The
source shows as unreachable on the Sources tab, since its findings are pushed,
never polled.

## The disclosures are published, not seeded

The disclosures screens read what a scheduled job publishes.
`demo/fixtures/disclosure-report.json` is the engine's own official example report, from its
`docs/schemas/examples/`. Setup varies its uuid, period, requests, energy and carbon over three quarters,
has the engine bake each hash with `hash-bake`, and publishes them through `POST
/api/import/disclosures`, two of them with the attestation `disclose --emit-attestation` would
write, which names the report by that hash. The Hub then runs the real `disclose-pdf` on each,
so every PDF, hash check and binding check on the screens is the engine's own. The oldest is
withdrawn and the newest shared, in the name the identity header gives, which the stills of the
detail send too so its actions show.

## Two things it needs from outside

**A perf-sentinel binary.** Without one the Hub answers `503` to
`POST /api/analyses` and three of the eight screens are dead. The setup looks
for a sibling `perf-sentinel` checkout with a release build, or takes
`HUB_ENGINE_BINARY`.

**The pinned SDK.** `global.json` pins 10.0.405 with `rollForward: disable`,
which is usually not the `dotnet` on `PATH`. The setup runs the pinned
`dotnet` by name, `$DOTNET_ROOT/dotnet` when that variable is set and
`/usr/local/share/dotnet/dotnet` otherwise, rather than putting either
directory in front of `PATH`: search order is a poor way to decide which
toolchain builds the thing you are about to photograph. Set `DOTNET_ROOT` when
the system-wide install has fallen behind the pin.

`ffmpeg` is needed for the GIFs only. `build-gif.sh` exits non-zero when it
finds no recording, so a no-op cannot pass for a success and ship the previous
run's files.
