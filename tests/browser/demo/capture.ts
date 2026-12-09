// What every still spec shares: where the files land, the state global-setup left,
// and the wait for a launcher screen to be drawn.
import {expect, Page} from "@playwright/test";
import {readFileSync} from "node:fs";
import {join} from "node:path";
import {tmpdir} from "node:os";

const OUT = join(__dirname, "..", "..", "..", "docs", "img", "hub");
// Written by global-setup once the Hub is up and the runs have settled. Read at
// module scope, so a setup that died earlier would otherwise fail every test
// here with a bare ENOENT naming a temp path and nothing else.
const STATE_FILE = join(tmpdir(), "perf-sentinel-hub-demo", "state.json");
type DemoState = {
    succeeded: string, disclosure: string, manager: string, ackSignature: string, accessBaseUrl: string
};
function readState(): DemoState {
    try {
        return JSON.parse(readFileSync(STATE_FILE, "utf8")) as DemoState;
    } catch (error) {
        throw new Error(
            `No demo state at ${STATE_FILE}. global-setup did not finish: it stands up the fake ` +
            `daemons, the Hub and the analysis runs these stills need. Its own error is above. ` +
            `(${String(error)})`);
    }
}

export const state = readState();

export const nameFor = (screen: string, project: string) =>
    join(OUT, project.endsWith("-dark") ? `${screen}-dark.png` : `${screen}.png`);

// Every still fast-forwards finite CSS transitions. The fold chevron rotates
// from > to v over 150 ms, and a panel that fills faster than that lands the
// shot mid-rotation, where the two arms read as a check mark rather than a
// chevron.

// The launcher renders into #main after it has fetched, so a screenshot taken
// on load catches an empty shell.
export async function settled(page: Page, marker: string | RegExp): Promise<void> {
    await expect(page.locator("#main")).toContainText(marker, {timeout: 15_000});
    // A sticky footer lands wherever the viewport sat, so a full-page capture
    // bakes it into the middle of the page with content below it.
    await page.addStyleTag({content: ".shell-footer { position: static; }"});
    await expect
        .poll(() => page.locator(".shell-footer")
            .evaluate((node) => getComputedStyle(node).position))
        .toBe("static");
}


/** A box on view that scrolls sideways, as the keyboard and a screen reader meet it. */
export type SidewaysBox = { box: string, tabbable: boolean, viaChildren: boolean, role: string | null, name: string };

/**
 * Every box on view that scrolls sideways, and every tab stop the launcher made of a table's frame, so a
 * check can say both ways: what scrolls is a named tab stop, what does not scroll is none.
 */
export async function scrollBoxes(page: Page): Promise<{ sideways: SidewaysBox[], stillStops: string[] }> {
    return page.evaluate(() => {
        const label = (node: Element) => `${node.tagName.toLowerCase()}.${[...node.classList].join(".")}`;
        const name = (node: Element) => (node.getAttribute("aria-labelledby") ?? "").split(/\s+/)
            .map((id) => document.getElementById(id)?.textContent ?? "").join(" ").trim()
            || (node.getAttribute("aria-label") ?? "").trim();
        const tabbable = (node: Element) => (node as HTMLElement).tabIndex >= 0 && !(node as HTMLElement).hidden;
        const sideways = [...document.querySelectorAll("#main *, .shell-topbar *")].filter((node) =>
            /auto|scroll/.test(getComputedStyle(node).overflowX) && node.checkVisibility()
            && node.scrollWidth > node.clientWidth + 1);
        // The frame of a table, a tab stop while nothing in it scrolls either way.
        const stillStops = [...document.querySelectorAll("#main .sources-wrap[tabindex='0']:not(.findings-wrap)")]
            .filter((node) => node.scrollWidth <= node.clientWidth + 1 && node.scrollHeight <= node.clientHeight + 1);
        return {
            sideways: sideways.map((node) => ({
                box: label(node), tabbable: tabbable(node),
                // A row of tabs scrolls the one the keyboard lands on into view: it needs no tab stop of its own.
                viaChildren: node.children.length > 0
                    && [...node.children].filter((child) => child.checkVisibility()).every(tabbable),
                role: node.getAttribute("role"), name: name(node)
            })),
            stillStops: stillStops.map(label)
        };
    });
}
