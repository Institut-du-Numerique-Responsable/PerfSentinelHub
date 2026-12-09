// Replays a real daemon's reads so the launcher has something to draw, and
// answers the two routes an ack is relayed to.
//
// The bodies in fixtures/ are captures from a real 0.24.0 daemon, not
// hand-written shapes: the findings come from `analyze --format json` on the
// engine's own demo fixture, and the config is that daemon's `api/config`
// verbatim. Only the gauge values in the status files are chosen, because an
// idle daemon reports zeros and a screenshot of zeros teaches nothing. The
// incidents body is a daemon's `api/incidents` after five Alertmanager
// deliveries, read with its read key, and its stamps are slid forward to the
// present as it is served: the screen prints every time as an age, so a body
// captured last quarter would otherwise put "3 months ago" on an OOM kill and
// read as a broken screen. One delta over every millisecond field, so the
// windows, the frozen findings and the before-or-after-the-restart reading all
// keep the distances the daemon measured.
//
// The findings body is slid the same way, and for the same reason. The Hub
// takes `first_seen` and `last_seen` from the envelope's `first_seen_ms` and
// `stored_at_ms`, so a fixed stamp would print every finding as months old and
// no longer active.
//
// The ack listings are captures too, one from a daemon that took an ack at
// runtime and one from a daemon that loaded a CI baseline holding the same
// signature, which no single daemon does: it refuses an ack of its own on a
// signature its baseline already carries. Their stamps are served as captured,
// because the page prints them as the daemon wrote them. The runtime one also
// holds typed acks on findings of its own, from analyze on traces the capture
// script writes, which is what the recap's detector precision has to read.
//
// Usage: node fake-daemon.js <port> <busy|calm|acked|baseline>
const http = require("node:http");
const {existsSync, readFileSync} = require("node:fs");
const {join} = require("node:path");
const {reachLastClosedWeek} = require("./seen-window.js");

const [port, variant = "busy"] = process.argv.slice(2);
if (!port) {
    console.error("usage: node fake-daemon.js <port> <busy|calm|acked|baseline>");
    process.exit(2);
}

const fixturePath = (name) => join(__dirname, "fixtures", `${name}.json`);
const fixture = (name) => readFileSync(fixturePath(name), "utf8");
/** A body for a daemon that has one, null for a daemon the fixture leaves out. */
const optional = (name) => (existsSync(fixturePath(name)) ? fixture(name) : null);

/**
 * Every epoch-millisecond field of a captured listing, shifted by one delta so
 * the newest row reads as two minutes old whenever the harness runs.
 */
const MS_FIELDS = new Set([
    "at_ms", "ended_at_ms", "window_from_ms", "window_to_ms", "oldest_finding_ms",
    "stored_at_ms", "first_seen_ms",
]);

/**
 * @param {string} body @param {string} anchor the field the newest row is newest by
 * @param {boolean} [reachWeek] move old first sightings into the last closed week, see seen-window.js
 */
function slideToNow(body, anchor, reachWeek = false) {
    const rows = JSON.parse(body);
    if (rows.length === 0) return body;
    const newest = Math.max(...rows.map((row) => row[anchor]));
    const delta = Date.now() - 120_000 - newest;
    const shift = (key, value) => {
        const moved = value + delta;
        return reachWeek && key === "first_seen_ms" ? reachLastClosedWeek(moved) : moved;
    };
    const slide = (node) => {
        if (Array.isArray(node)) return node.map(slide);
        if (node === null || typeof node !== "object") return node;
        return Object.fromEntries(Object.entries(node).map(
            ([key, value]) => [key, MS_FIELDS.has(key) && typeof value === "number" ? shift(key, value) : slide(value)]));
    };
    return JSON.stringify(rows.map(slide));
}

// One report fixture, one version per daemon. A run takes its producer from the
// report it was given, the fleet screen takes it from the daemon's status, so a
// daemon left answering the captured version on one route and its own on the
// other prints itself at two versions across two screens.
const status = JSON.parse(fixture(`daemon-status-${variant}`));
const report = {...JSON.parse(fixture("daemon-report")), binary_version: status.version};

const routes = {
    "/api/status": fixture(`daemon-status-${variant}`),
    "/api/config": fixture("daemon-config"),
    "/api/export/report": JSON.stringify(report),
    // The shared findings, then the daemon's own where it has a fixture of them: the Orders daemon's
    // carry the typed acks the recap's detector precision reads.
    "/api/findings": slideToNow(JSON.stringify([
        ...JSON.parse(fixture("daemon-findings")), ...JSON.parse(optional(`daemon-findings-${variant}`) ?? "[]"),
    ]), "stored_at_ms", true),
    // A daemon with no incidents fixture has its alerting unwired, and answers
    // the empty listing a daemon with nothing recorded answers, not a 404.
    "/api/incidents": slideToNow(optional(`daemon-incidents-${variant}`) ?? "[]", "at_ms"),
};
// A daemon with no acks fixture has no such route at all, which is what a
// daemon below 0.24.0 is, and what leaves the Hub's ack state on it unknown.
const acks = optional(`daemon-acks-${variant}`);
if (acks !== null) routes["/api/acks"] = acks;

// The detection ledger is a capture too, its days slid by whole days so the captured
// day is today. A status that carries a ledger names this one, because the Hub reads
// a ledger only under the id the status gives. A status without one, the daemon a
// minor behind, has no such route, as a daemon below 0.37.0 has none.
//
// The capture's daemon started that day, and so does this one: its ledger holds today
// alone, restart included, and today is an open day no view judges. The days before are
// the Hub's own history of the source, which global-setup.ts pushes as the earlier
// ledgers of a daemon that has since restarted: every day sealed, none restarted, so the
// recap's weeks and the card's months read whole. A daemon retains 31 days at most, so
// serving that history from here would not be a daemon the Hub accepts.
const DAY_MS = 86_400_000;
const ledger = optional("daemon-detections");
if (ledger !== null && status.detection_ledger) {
    const page = JSON.parse(ledger);
    const shift = Math.floor(Date.now() / DAY_MS) - page.current_day;
    const day = (value) => (value === null ? null : value + shift);
    const header = {
        ledger_id: page.ledger_id, started_ms: page.started_ms + shift * DAY_MS,
        current_day: day(page.current_day), oldest_day: day(page.oldest_day), sealed_through: day(page.sealed_through),
    };
    routes["/api/detections"] = JSON.stringify({
        ...page, ...header, next_after: null,
        counts: page.counts.map((row) => ({...row, day: day(row.day)})),
        days: page.days.map((row) => ({...row, day: day(row.day)})),
    });
    routes["/api/status"] = JSON.stringify({...status, detection_ledger: {...status.detection_ledger, ...header}});
}

/** Where the Hub relays an ack, POST, or a revoke, DELETE. */
const ACK_WRITE = /^\/api\/findings\/[^/]+\/ack$/;
const ACK_WRITE_STATUS = {POST: 201, DELETE: 204};

http
    .createServer((req, res) => {
        // Drained rather than read: nothing here is stored, and a relayed body left
        // unread can reset the connection the Hub is waiting on.
        req.resume();
        const path = req.url.split("?")[0].replace(/\/$/, "");
        // Answered, not recorded. The listing above is a capture, and a daemon that
        // took its own writes would drift away from it mid-demo.
        if (ACK_WRITE.test(path)) {
            res.writeHead(ACK_WRITE_STATUS[req.method] ?? 405);
            res.end();
            return;
        }
        const body = routes[path];
        if (body === undefined) {
            res.writeHead(404, {"content-type": "application/json"});
            res.end('{"error":"not found"}');
            return;
        }
        res.writeHead(200, {"content-type": "application/json"});
        res.end(body);
    })
    .listen(Number(port), "127.0.0.1", () =>
        console.log(`fake daemon (${variant}) on http://127.0.0.1:${port}`),
    );
