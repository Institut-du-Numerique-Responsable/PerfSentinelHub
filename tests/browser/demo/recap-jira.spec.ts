import {expect, Page, Route, test} from "@playwright/test";

// The Jira link of the recap, on the demo Hub. That Hub runs without Jira, so its status, its routes and
// the recap's first action are dressed as a Hub with Jira sends them, and the Jira routes answered here.
// Assertions, not captures: nothing here writes to docs/img, and `npm run demo` does not run it.

const RECAP = "/#/recap?view=tech";
const TICKET = "https://jira.example.com/browse/PERF-42";

/** The recap snapshot as the Hub sent it, with `dress` applied first. */
async function dressRecap(page: Page, dress: (snapshot: any) => void): Promise<void> {
    await page.route((url) => /^\/api\/recap\/jobs\/[^/]+\/result$/.test(url.pathname) || url.pathname === "/api/recap",
        async (route: Route) => {
            const response = await route.fetch();
            const snapshot = await response.json();
            dress(snapshot);
            await route.fulfill({response, json: snapshot});
        });
}

// The failure the dressed status says stands, read at each request so a test can change it.
let jiraError: string | null = "jira_unauthorized";
// The next status answer, once, held back 1.5 s with the failure it names: an old answer a newer one overtakes.
let slowError: string | undefined;

/** The Hub's status with Jira on, failing to read it since an hour, and the caller's e-mail. */
async function withJira(page: Page): Promise<void> {
    // The Hub's own status is read once, at the first load: each recap load reads the status again, and one
    // still out when a test ends would find its page closed.
    let hub: any = null;
    await page.route((url) => url.pathname === "/api/status", async (route: Route) => {
        hub ??= await (await route.fetch()).json();
        const slow = slowError;
        slowError = undefined;
        const jira = {
            enabled: true, base_url: "https://jira.example.com/", last_error: slow ?? jiraError,
            last_success_at_ms: Date.now() - 3_600_000
        };
        if (slow !== undefined) await new Promise((resolve) => setTimeout(resolve, 1_500));
        await route.fulfill({json: {...hub, jira, email: "alice@example.com"}});
    });
    await page.route((url) => url.pathname === "/api/jira/routes",
        (route) => route.fulfill({json: {default_project: "PERF", routes: []}}));
    await page.route((url) => url.pathname === "/api/jira/assignable",
        (route) => route.fulfill({json: [{id: "acc-1", display: "Alice Martin"}]}));
}

/** The first ranked finding follows PERF-42, the others have no action, so Take is on the second row. */
function linkFirst(snapshot: any): void {
    const now = Date.now();
    snapshot.priorities.forEach((priority: any, index: number) => {
        priority.action = index > 0 ? null : {
            status: "in_progress", owner: null, owner_display: null, updated_at_ms: now, done_at_ms: null,
            confirmation: null,
            jira: {
                issue_key: "PERF-42", url: TICKET, state: "linked", category: "indeterminate",
                assignee_display: "Alice Martin", read_at_ms: now - 120_000
            }
        };
    });
}

const rows = (page: Page) => page.locator(".recap-row");

test.beforeEach(async ({page}) => {
    jiraError = "jira_unauthorized";
    slowError = undefined;
    await withJira(page);
    await dressRecap(page, linkFirst);
    await page.goto(RECAP);
    await expect(rows(page).nth(1)).toBeVisible({timeout: 60_000});
});

test("a linked action reads its ticket and opens it in Jira, with no status of its own", async ({page}) => {
    const linked = rows(page).first();
    const open = linked.getByRole("link", {name: "Open in Jira"});
    await expect(open).toHaveAttribute("href", TICKET);
    await expect(open).toHaveAttribute("target", "_blank");
    await expect(open).toHaveAttribute("rel", /noopener/);
    await expect(linked.getByRole("link", {name: "PERF-42"})).toHaveAttribute("href", TICKET);
    await expect(linked.locator(".recap-action")).toContainText("Alice Martin");
    await expect(linked.locator(".recap-action")).toContainText("read 2 min ago");
    await expect(linked.locator(".recap-action select")).toHaveCount(0);
    await expect(page.locator(".banner[data-tone='warn']"))
        .toContainText("The Hub can no longer read Jira (token refused, perhaps expired) since");
});

test("the banner follows the Hub's last read of Jira at each recap load, with no page reload", async ({page}) => {
    const banner = page.getByText(/The Hub can no longer read Jira/);
    await expect(banner).toBeVisible();

    jiraError = null;
    await page.evaluate(() => { location.hash = "#/recap?view=tech&period=day"; });
    await expect(banner).toHaveCount(0);

    jiraError = "jira_rate_limited";
    await page.evaluate(() => { location.hash = "#/recap?view=tech&period=week"; });
    await expect(banner).toContainText("The Hub can no longer read Jira (too many requests) since");
});

test("a slow status answer overtaken by a newer one leaves the banner as the newer says", async ({page}) => {
    const banner = page.getByText(/The Hub can no longer read Jira/);
    await expect(banner).toBeVisible();

    // The first load's status still says the token is refused, and lands after the second's.
    jiraError = null;
    slowError = "jira_unauthorized";
    const slow = page.waitForRequest((request) => new URL(request.url()).pathname === "/api/status");
    await page.evaluate(() => { location.hash = "#/recap?view=tech&period=day"; });
    await slow;
    await page.evaluate(() => { location.hash = "#/recap?view=tech&period=week"; });
    await expect(banner).toHaveCount(0);
    await page.waitForTimeout(2_000);
    await expect(banner).toHaveCount(0);
});

test("Take opens the dialog with the project and the caller filled in", async ({page}) => {
    const row = rows(page).nth(1);
    await row.locator(".recap-action").getByRole("button", {name: "Take", exact: true}).click();
    await expect(row.getByRole("button", {name: "Create the ticket"})).toBeVisible();
    await expect(row.locator(".recap-jira-project")).toHaveValue("PERF");
    // The search by the session's e-mail found one person, who is picked.
    await expect(row.locator(".recap-jira-person")).toHaveValue("Alice Martin");
    await expect(row.locator(".recap-jira-person")).toBeFocused();
});

test("a linked twin is offered first, another ticket second", async ({page}) => {
    const sent: any[] = [];
    await page.route((url) => url.pathname === "/api/actions/jira", async (route: Route) => {
        const body = route.request().postDataJSON();
        sent.push(body);
        if (body.mode === "join") {
            await route.fulfill({status: 200, json: {signature: body.action_signature, status: "todo"}});
            return;
        }
        await route.fulfill({
            status: 409, contentType: "application/problem+json",
            json: {code: "jira_twin_linked", detail: "A twin.", issue_key: "PERF-7", action_signature: "twin-sig"}
        });
    });
    const row = rows(page).nth(1);
    await row.locator(".recap-action").getByRole("button", {name: "Take", exact: true}).click();
    await row.getByRole("button", {name: "Create the ticket"}).click();
    const join = row.getByRole("button", {name: "Link to PERF-7"});
    await expect(join).toBeFocused();
    await expect(row.getByRole("button", {name: "Create another ticket"})).toBeVisible();
    expect(sent[0]).toMatchObject({mode: "take", project: "PERF", assignee_id: "acc-1"});
    await join.click();
    await expect.poll(() => sent.length).toBe(2);
    expect(sent[1]).toMatchObject({mode: "join", action_signature: "twin-sig"});
});

test("an action with no ticket links one opened by hand, or gets one created", async ({page}) => {
    await page.unrouteAll({behavior: "ignoreErrors"});
    await withJira(page);
    await dressRecap(page, (snapshot) => {
        linkFirst(snapshot);
        snapshot.priorities[1].action = {
            status: "todo", owner: null, owner_display: null, updated_at_ms: Date.now(), done_at_ms: null,
            confirmation: null
        };
    });
    const sent: any[] = [];
    await page.route((url) => url.pathname === "/api/actions/jira", async (route: Route) => {
        sent.push(route.request().postDataJSON());
        await route.fulfill({status: 200, json: {signature: "s", status: "todo"}});
    });
    await page.reload();
    const row = rows(page).nth(1);
    await row.locator(".recap-action button", {hasText: "Link to Jira"}).click();
    // Both ways in one dialog: create first, the key of a ticket opened by hand beside it.
    await expect(row.locator(".recap-jira-person")).toBeFocused();
    await expect(row.locator(".recap-jira-project")).toHaveValue("PERF");
    const key = row.locator(".recap-jira-key");
    await key.fill("PERF-9");
    await key.press("Enter");
    await expect.poll(() => sent.length).toBe(1);
    expect(sent[0]).toMatchObject({mode: "link", issue_key: "PERF-9"});

    await page.reload();
    await rows(page).nth(1).locator(".recap-action button", {hasText: "Link to Jira"}).click();
    await rows(page).nth(1).getByRole("button", {name: "Create the ticket"}).click();
    await expect.poll(() => sent.length).toBe(2);
    // Created as an assign, which keeps the action's owner.
    expect(sent[1]).toEqual({signature: sent[0].signature, mode: "assign", project: "PERF"});
});

test("a fix that came back is resumed from What moved", async ({page}) => {
    await page.unrouteAll({behavior: "ignoreErrors"});
    await withJira(page);
    await dressRecap(page, (snapshot) => {
        linkFirst(snapshot);
        snapshot.movements.came_back = [{
            finding_type: "n_plus_one_sql", service: "order-svc", plain: "The same query runs once per item.",
            trend: "came_back", change: null, label: null, service_label: null, signature: "back-sig",
            endpoint: "GET /orders"
        }];
        if (snapshot.movements.counts) snapshot.movements.counts.came_back = 1;
    });
    const sent: any[] = [];
    await page.route((url) => url.pathname === "/api/actions/jira", async (route: Route) => {
        sent.push(route.request().postDataJSON());
        await route.fulfill({status: 201, json: {signature: "back-sig", status: "todo"}});
    });
    await page.reload();
    const line = page.locator("[data-moves-group='came_back'] li").first();
    await line.locator("button", {hasText: "Resume"}).click();
    // The same dialog as a take, under the line: nothing is sent before the ticket is described.
    const person = line.locator(".recap-jira-person");
    await expect(person).toBeFocused();
    expect(sent).toHaveLength(0);
    await expect(line.locator(".recap-jira-project")).toHaveValue("PERF");
    await expect(line.locator(".recap-jira-key")).toHaveCount(0);
    await person.fill("Alice Martin");
    await expect(line.locator("#recap-jira-people option")).toHaveCount(1);
    await line.getByRole("button", {name: "Create the ticket"}).click();
    await expect.poll(() => sent.length).toBe(1);
    expect(sent[0]).toEqual({signature: "back-sig", mode: "resume", project: "PERF", assignee_id: "acc-1"});
});

test("the first card of a service routes its tickets to a project", async ({page}) => {
    await page.unrouteAll({behavior: "ignoreErrors"});
    await withJira(page);
    await dressRecap(page, linkFirst);
    const sent: any[] = [];
    await page.route((url) => url.pathname === "/api/jira/routes", async (route: Route) => {
        if (route.request().method() === "PUT") {
            sent.push(route.request().postDataJSON());
            await route.fulfill({status: 204});
            return;
        }
        await route.fulfill({json: {default_project: "PERF", routes: []}});
    });
    await page.reload();
    const row = rows(page).first();
    await row.locator(".facts button", {hasText: "Jira project"}).click();
    const input = row.locator(".recap-name-input");
    await expect(input).toBeFocused();
    await expect(input).toHaveAttribute("placeholder", "PERF");
    await input.fill("SHOP");
    await input.press("Enter");
    await expect.poll(() => sent.length).toBe(1);
    expect(sent[0]).toMatchObject({project: "SHOP"});
    expect(typeof sent[0].service).toBe("string");
});

test("a member row shows its twin's ticket or says it follows it, and changes nothing", async ({page}) => {
    await page.unrouteAll({behavior: "ignoreErrors"});
    await withJira(page);
    await dressRecap(page, (snapshot) => {
        linkFirst(snapshot);
        snapshot.priorities[1].action = {
            ...snapshot.priorities[0].action, member: true, member_of: {finding_type: "n_plus_one_sql", reason: "twin"}
        };
        snapshot.priorities[2].action = {
            status: "todo", owner: null, owner_display: null, updated_at_ms: Date.now(), done_at_ms: null,
            confirmation: null, member: true, member_of: {finding_type: "redundant_sql", reason: "twin"}
        };
        snapshot.priorities[3].action = {
            status: "todo", owner: null, owner_display: null, updated_at_ms: Date.now(), done_at_ms: null,
            confirmation: null, member: true, member_of: {finding_type: "slow_sql", reason: "lineage"}
        };
    });
    await page.reload();
    const linked = rows(page).nth(1).locator(".recap-action");
    const unlinked = rows(page).nth(2).locator(".recap-action");
    const lineage = rows(page).nth(3).locator(".recap-action");
    await expect(linked.getByRole("link", {name: "PERF-42"})).toHaveAttribute("href", TICKET);
    await expect(linked).toContainText("This finding is followed by the action opened on the N+1 SQL of the same query.");
    await expect(unlinked).toContainText(
        "This finding is followed by the action opened on the Redundant SQL of the same query.");
    await expect(lineage).toContainText(
        "This finding is followed by the action opened on the earlier version of this query.");
    for (const action of [linked, unlinked, lineage]) {
        await expect(action.locator("select")).toHaveCount(0);
        for (const name of ["Take", "Assign", "Link to Jira", "Release", "Unassign"]) {
            await expect(action.getByRole("button", {name, exact: true})).toHaveCount(0);
        }
    }
});

test("a resume Jira did not answer may have made its ticket, which the contradicted fix links by hand", async ({page}) => {
    await page.unrouteAll({behavior: "ignoreErrors"});
    await withJira(page);
    let signature = "";
    await dressRecap(page, (snapshot) => {
        linkFirst(snapshot);
        const first = snapshot.priorities[0];
        signature = first.signature;
        first.action = {
            ...first.action, status: "done", done_at_ms: Date.now() - 5 * 86_400_000, confirmation: "contradicted",
            jira: {...first.action.jira, category: "done"}
        };
        snapshot.movements.done_still_detected = [{
            finding_type: first.finding_type, service: first.service, plain: first.plain, trend: "up",
            change: null, label: null, service_label: null, signature: first.signature, endpoint: first.endpoint
        }];
        if (snapshot.movements.counts) snapshot.movements.counts.done_still_detected = 1;
    });
    const sent: any[] = [];
    await page.route((url) => url.pathname === "/api/actions/jira", async (route: Route) => {
        const body = route.request().postDataJSON();
        sent.push(body);
        if (sent.length === 1) {
            await route.fulfill({
                status: 502, contentType: "application/problem+json",
                json: {code: "jira_unreachable", detail: "Jira could not be reached."}
            });
            return;
        }
        await route.fulfill({status: 200, json: {signature: body.signature, status: "todo"}});
    });
    await page.reload();
    const line = page.locator("[data-moves-group='done_still_detected'] li").first();
    await line.locator("button", {hasText: "Resume"}).click();
    await line.getByRole("button", {name: "Create the ticket"}).click();
    await expect(line).toContainText("Jira did not answer, so the ticket may have been created.");
    expect(sent[0]).toMatchObject({signature, mode: "resume"});

    const row = rows(page).first();
    await row.locator(".recap-action button", {hasText: "Link to Jira"}).click();
    const key = row.locator(".recap-jira-key");
    await key.fill("PERF-77");
    await key.press("Enter");
    await expect.poll(() => sent.length).toBe(2);
    expect(sent[1]).toEqual({signature, mode: "link", issue_key: "PERF-77"});

    // Created from the same dialog, it is a resume: an assign is refused on a done action.
    await rows(page).first().locator(".recap-action button", {hasText: "Link to Jira"}).click();
    await rows(page).first().getByRole("button", {name: "Create the ticket"}).click();
    await expect.poll(() => sent.length).toBe(3);
    expect(sent[2]).toMatchObject({signature, mode: "resume"});
});
