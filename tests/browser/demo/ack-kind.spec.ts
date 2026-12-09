import {expect, Page, test} from "@playwright/test";
import {state} from "./capture";

// The kind field of the ack form on the demo Hub, with the finding its fake daemons carry. Assertions, not
// captures: nothing here writes to docs/img, and `npm run demo` does not run it.

const GROUP = "#ack-kind";

async function openAck(page: Page, lang: "en" | "fr" = "en"): Promise<void> {
    await page.addInitScript((value) => localStorage.setItem("perf-sentinel:lang", value), lang);
    await page.goto(`/?ack=${encodeURIComponent(state.ackSignature)}&environment=production`);
    await page.locator("#ack-reason").waitFor();
    await expect(page.locator(".ack-table tbody tr")).toHaveCount(4);
}

const checkboxOf = (page: Page, name: string) =>
    page.locator(".ack-table tbody tr", {hasText: name}).locator("input[type=checkbox]");

test("a fresh form stays calm, and a typed reason does not flag the kind until it is left", async ({page}) => {
    await openAck(page);
    const group = page.locator(GROUP);
    await expect(group).toHaveAttribute("role", "radiogroup");
    await expect(group).toHaveAccessibleName("Kind");
    await expect(group).toHaveAccessibleDescription("required, what the ack says about the detector");
    await expect(page.locator(`${GROUP} input:checked`)).toHaveCount(0);
    await expect(group).not.toHaveAttribute("aria-invalid", /.*/);

    // The reader is still typing: Acknowledge says why it waits, the group does not turn red.
    await page.locator("#ack-reason").pressSequentially("Known, the batched query ships.");
    await expect(page.locator("#ack-sentence")).toContainText("An ack needs a kind.");
    await expect(group).not.toHaveAttribute("aria-invalid", /.*/);
    await expect(page.locator("#ack-kind-error")).toBeHidden();

    // Leaving the reason is the chance to pick: now the group is flagged and described by its message.
    await page.keyboard.press("Tab");
    await expect(page.locator("#ack-kind-false_positive")).toBeFocused();
    await expect(group).toHaveAttribute("aria-invalid", "true");
    await expect(page.locator("#ack-kind-error")).toBeVisible();
    await expect(group).toHaveAccessibleDescription(/An ack needs a kind\..*required, what the ack says/);
    await expect(page.locator("#ack-submit")).toBeDisabled();
    // Both buttons are described by the sentence that says why.
    await expect(page.locator("#ack-submit")).toHaveAccessibleDescription(/An ack needs a kind\./);
    await expect(page.locator("#ack-revoke")).toHaveAttribute("aria-describedby", "ack-sentence");

    // The arrow keys pick, natively, and the flag goes.
    await page.keyboard.press("ArrowDown");
    await expect(page.locator("#ack-kind-intentional")).toBeChecked();
    await expect(group).not.toHaveAttribute("aria-invalid", /.*/);
    await expect(page.locator("#ack-kind-error")).toBeHidden();
    await expect(page.locator("#ack-submit")).toBeEnabled();
});

test("visiting the kind group and leaving it empty flags it before any reason is typed", async ({page}) => {
    await openAck(page);
    const group = page.locator(GROUP);
    await page.locator("#ack-kind-other").focus();
    await page.locator("#ack-expiry").focus();
    // No reason yet, so the reason is what blocks and nothing is flagged.
    await expect(group).not.toHaveAttribute("aria-invalid", /.*/);
    await page.locator("#ack-reason").fill("Known.");
    await expect(group).toHaveAttribute("aria-invalid", "true");
});

test("only revokes ticked: the group waits and says why, and the revoke body carries no kind", async ({page}) => {
    await openAck(page);
    const group = page.locator(GROUP);
    await page.locator("#ack-reason").fill("Known, the batched query ships.");
    await page.locator("#ack-kind-other").check();
    await checkboxOf(page, "Checkout production").uncheck();

    // Playwright reads a fieldset's own state from its controls: the radios are the ones disabled.
    await expect(page.locator("#ack-kind-other")).toBeDisabled();
    expect(await group.evaluate((node) => (node as HTMLFieldSetElement).disabled)).toBe(true);
    await expect(group).toHaveAccessibleDescription("Only revokes are ticked: a revoke takes no kind.");
    await expect(page.locator("#ack-kind .field-gloss")).toHaveText("Only revokes are ticked: a revoke takes no kind.");
    await expect(page.locator("#ack-revoke")).toBeEnabled();

    const sent: {url: string, body: Record<string, unknown>}[] = [];
    await page.route("**/api/sources/*/acks**", async (route) => {
        sent.push({url: new URL(route.request().url()).pathname, body: route.request().postDataJSON()});
        await route.fulfill({status: 204});
    });
    await page.locator("#ack-revoke").click();
    await expect.poll(() => sent.length).toBe(1);
    expect(sent[0].url).toBe("/api/sources/orders-prod/acks/revoke");
    expect(sent[0].body).toEqual({signature: state.ackSignature});

    // An ack row ticked again wakes the group, the kind picked before kept.
    await checkboxOf(page, "Checkout production").check();
    await expect(page.locator("#ack-kind-other")).toBeEnabled();
    await expect(page.locator("#ack-kind-other")).toBeChecked();
    await expect(page.locator("#ack-kind .field-gloss")).toHaveText("required, what the ack says about the detector");
});

test("an ack carries the kind picked, in French too", async ({page}) => {
    await openAck(page, "fr");
    await expect(page.locator(GROUP)).toHaveAccessibleName("Type");
    await page.locator("#ack-reason").fill("Connu, la requête groupée part avec le service des commandes.");
    await expect(page.locator("#ack-sentence")).toContainText("Un acquittement demande un type.");
    await page.locator("#ack-kind-intentional").check();
    await expect(page.locator("label.choice", {hasText: "Assumé"})).toBeVisible();

    const sent: {url: string, body: Record<string, unknown>}[] = [];
    await page.route("**/api/sources/*/acks**", async (route) => {
        sent.push({url: new URL(route.request().url()).pathname, body: route.request().postDataJSON()});
        await route.fulfill({status: 204});
    });
    await page.locator("#ack-submit").click();
    await expect.poll(() => sent.length).toBe(1);
    expect(sent[0].url).toBe("/api/sources/checkout-prod/acks");
    expect(sent[0].body).toMatchObject({signature: state.ackSignature, kind: "intentional"});
});
