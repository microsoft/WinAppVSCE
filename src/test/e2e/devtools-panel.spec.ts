/**
 * E2E tests: the WinUI DevTools panel driven against a real running WinUI app, the only coverage of the
 * F5 wiring (spawn `winapp run --devtools`, connect over the named pipe, render the tree in real VS Code).
 * The launch config sets `noDebug`, so no language-debugger extension is needed, locally or in CI.
 */

import { test, expect } from '@playwright/test';
import { spawnSync } from 'child_process';
import * as fs from 'fs';
import * as path from 'path';
import {
    launchVSCode,
    getWebviewFrameWaitingFor,
    dismissLateStartupDialogs,
    runCommand,
    teardown,
    type VSCodeTestContext,
} from './helpers';
import {
    ensureFixtureAppBuilt,
    createDevToolsWorkspace,
    cliSupportsDevTools,
    readOverlayState,
    FIXTURE_APP_DIR,
    type OverlayState,
} from './devtools-fixture';
import { NO_HIGHLIGHT } from '../../devtools/overlay';
import { DevToolsClient } from '../../devtools/devtools-client';
import { RUN_EXIT_GRACE_MS } from '../../process-tree';

// One VS Code instance and one launched app shared by the whole file: starting a
// WinUI app per test would multiply the slowest part of the run.
test.describe.configure({ mode: 'serial' });

let ctx: VSCodeTestContext | undefined;
let launchFailure: string | undefined;

/** The DevTools panel's webview root; present only once the panel has rendered. */
const TREE_VIEWPORT = '#tree-viewport';

function devToolsCliPath(): string {
    const arch = process.arch === 'arm64' ? 'win-arm64' : 'win-x64';
    return path.resolve(__dirname, '..', '..', '..', 'bin', arch, 'winapp.exe');
}

function fixtureProcessId(): number {
    const result = spawnSync(
        devToolsCliPath(),
        ['devtools', 'list', '--include-available', '--json'],
        { encoding: 'utf-8', timeout: 60_000 },
    );
    expect(result.status, result.stderr).toBe(0);
    const parsed = JSON.parse(result.stdout) as {
        apps?: { processId?: number; processName?: string }[];
    };
    const app = parsed.apps?.find(candidate => candidate.processName === 'SmokeFixture');
    expect(app?.processId).toBeTruthy();
    return app!.processId!;
}

function readNativeWindowOpen(): boolean {
    const result = spawnSync(
        devToolsCliPath(),
        ['devtools', 'call', 'Window.getState', '-a', 'SmokeFixture', '--json'],
        { encoding: 'utf-8', timeout: 60_000 },
    );
    expect(result.status, result.stderr).toBe(0);
    const parsed = JSON.parse(result.stdout) as { result?: { open?: boolean }; open?: boolean };
    return parsed.result?.open ?? parsed.open ?? true;
}

function hasDotnet(): boolean {
    const probe = spawnSync('dotnet', ['--version'], { shell: true, encoding: 'utf-8' });
    return probe.status === 0;
}

test.beforeAll(async () => {
    // A cold build restores the Windows App SDK, which dominates this budget.
    test.setTimeout(20 * 60_000);

    if (!hasDotnet()) {
        launchFailure = 'the .NET SDK is not available';
        return;
    }

    // Probed before the fixture is built: without DevTools CLI support the app
    // cannot launch at all, so building it would waste several minutes.
    if (!cliSupportsDevTools()) {
        launchFailure = 'the winapp CLI in bin/ does not support "run --devtools"';
        return;
    }

    // Builds once up front so a broken fixture fails here with the compiler error.
    ensureFixtureAppBuilt();
    // Project mode, as F5 on a project runs, so the engine knows each value's authored kind.
    const workspace = createDevToolsWorkspace(path.join(FIXTURE_APP_DIR, 'SmokeFixture.csproj'));

    // The workspace holds only a launch.json — there is no manifest to open.
    ctx = await launchVSCode(workspace, { openManifest: false });

    // F5 runs the sole configuration in launch.json.
    await ctx.page.keyboard.press('F5');
});

test.afterAll(async () => {
    test.setTimeout(RUN_EXIT_GRACE_MS + 30_000);
    if (!ctx) {
        return;
    }
    // Stop the debug session first so the extension's own teardown runs.
    try {
        await ctx.page.keyboard.press('Shift+F5');
        // Keep the extension host alive until the CLI finishes unregistering.
        await ctx.page.waitForTimeout(RUN_EXIT_GRACE_MS + 1_000);
    } catch { /* window may already be gone */ }

    await teardown(ctx);

});

/**
 * Acquires the DevTools webview, failing with a useful message when the panel never appeared instead of
 * an opaque frame-not-found error. The default budget covers a cold WinUI app start plus the handshake.
 */
/** Delete asks first, in VS Code's own modal. */
async function confirmDelete(): Promise<void> {
    await ctx!.page.locator('.monaco-dialog-box').getByRole('button', { name: 'Delete', exact: true }).click();
}

async function devToolsFrame(timeout = 180_000) {
    if (launchFailure) {
        test.skip(true, `DevTools E2E skipped: ${launchFailure}`);
    }
    if (!ctx) {
        throw new Error('VS Code was not launched');
    }
    const frame = await getWebviewFrameWaitingFor(ctx.page, TREE_VIEWPORT, timeout);
    await dismissLateStartupDialogs(ctx.page);
    return frame;
}

/**
 * Polls the engine until the overlay reaches an expected state.
 *
 * The panel's overlay calls are fire-and-forget, so there is no moment at which
 * the engine is guaranteed to have caught up with a pointer move.
 */
async function waitForOverlayState(
    predicate: (state: OverlayState) => boolean,
    timeout = 30_000,
): Promise<OverlayState> {
    const deadline = Date.now() + timeout;
    let last: OverlayState | undefined;
    while (Date.now() < deadline) {
        last = readOverlayState();
        if (last && predicate(last)) {
            return last;
        }
        await new Promise(resolve => setTimeout(resolve, 500));
    }
    throw new Error(`Overlay never reached the expected state; last seen: ${JSON.stringify(last)}`);
}

test('launching with DevTools opens the panel and renders the visual tree @winui-app', async () => {
    test.setTimeout(260_000);

    const frame = await devToolsFrame();

    // The tree is populated from the live app, so any rows at all prove the
    // full chain: app launched, engine up, pipe connected, tree enumerated.
    const rows = frame.locator('.tree-row');
    await expect(rows.first()).toBeVisible({ timeout: 60_000 });
    expect(await rows.count()).toBeGreaterThan(0);
});

// Deliberately placed before any test that selects an element: highlightTarget
// falls back to the selection when the pointer leaves the tree, so a lingering
// selection from an earlier test would mask the NO_HIGHLIGHT path.
test('clearing the tree highlight leaves the app toolbar up @winui-app', async () => {
    test.setTimeout(120_000);

    const frame = await devToolsFrame();

    // Read the overlay state from the engine itself rather than from the panel.
    // The panel is the thing under test, so asking it to confirm its own effect
    // would prove nothing; the CLI is a second, independent protocol client.
    const initial = await waitForOverlayState(s => s.toolbarVisible);
    expect(initial.highlightHandle).toBe(NO_HIGHLIGHT);

    await frame.locator('#filter').fill('FixtureHeading');
    const row = frame.locator('.tree-row', { hasText: 'FixtureHeading' }).first();
    await expect(row).toBeVisible({ timeout: 30_000 });

    await row.hover();
    const highlighted = await waitForOverlayState(s => s.highlightHandle !== NO_HIGHLIGHT);
    expect(highlighted.toolbarVisible).toBe(true);

    // Leaving the tree sends Overlay.highlight with the NO_HIGHLIGHT sentinel. This pins the assumption in
    // src/devtools/overlay.ts that the engine reads it as "nothing highlighted", not a handle or a teardown.
    await frame.locator('#filter').hover();
    const cleared = await waitForOverlayState(s => s.highlightHandle === NO_HIGHLIGHT);
    expect(cleared.toolbarVisible).toBe(true);

    await frame.locator('#filter').fill('');
});

test('moving focus in the app boxes nothing while Track keyboard focus is off @winui-app', async () => {
    test.setTimeout(120_000);
    await devToolsFrame();
    await waitForOverlayState(s => s.highlightHandle === NO_HIGHLIGHT);

    // Clicking in the app moves keyboard focus, which the engine boxes while the panel follows focus.
    // FixtureButton focuses the TextBox from inside the app, since this window may be in the background.
    invokeInApp('FixtureButton');
    await new Promise(resolve => setTimeout(resolve, 2_000));
    expect(readOverlayState()?.highlightHandle).toBe(NO_HIGHLIGHT);
});

test('the tree contains the fixture app element names @winui-app', async () => {
    test.setTimeout(120_000);

    const frame = await devToolsFrame();

    // Filter rather than expand: the tree is virtualised and collapsed by
    // default, and filtering is itself part of the panel's contract.
    const filter = frame.locator('#filter');
    await filter.fill('FixtureButton');

    const named = frame.locator('.tree-row .node-name', { hasText: 'FixtureButton' });
    await expect(named.first()).toBeVisible({ timeout: 30_000 });
});

test('the tree reports the XAML file each element came from @winui-app', async () => {
    test.setTimeout(120_000);

    const frame = await devToolsFrame();

    await frame.locator('#filter').fill('FixtureHeading');
    const row = frame.locator('.tree-row', { hasText: 'FixtureHeading' }).first();
    await expect(row).toBeVisible({ timeout: 30_000 });

    // Source attribution is what makes "go to source" possible; assert the
    // element is traced back to the fixture's page, not just that it exists.
    await expect(row.locator('.node-file')).toContainText('DevToolsPage.xaml');
});

test('the tree captions each row with the element\u2019s own text @winui-app', async () => {
    test.setTimeout(120_000);

    const frame = await devToolsFrame();

    await frame.locator('#filter').fill('FixtureHeading');
    const row = frame.locator('.tree-row', { hasText: 'FixtureHeading' }).first();
    await expect(row).toBeVisible({ timeout: 30_000 });

    // Captions come from a second call (VisualTree.getPreviews) made only for
    // the rows on screen, so this also proves the lazy fetch reaches the row
    // the user is looking at. DevToolsPage.xaml sets Text="DevTools Fixture".
    await expect(row.locator('.node-preview')).toContainText('DevTools Fixture', { timeout: 30_000 });
});

test('selecting an element populates the property grid @winui-app', async () => {    test.setTimeout(120_000);

    const frame = await devToolsFrame();

    await frame.locator('#filter').fill('FixtureHeading');
    const row = frame.locator('.tree-row', { hasText: 'FixtureHeading' }).first();
    await expect(row).toBeVisible({ timeout: 30_000 });
    await row.click();

    // The header names the selected element and the grid fills with its
    // properties — an empty grid here means the properties request failed.
    await expect(frame.locator('#props-header .props-name')).toHaveText('#FixtureHeading', { timeout: 30_000 });
    await expect(frame.locator('#props-viewport')).not.toBeEmpty();
});

test('the property grid shows a value set in the fixture XAML @winui-app', async () => {
    test.setTimeout(120_000);

    const frame = await devToolsFrame();

    await frame.locator('#filter').fill('FixtureHeading');
    const row = frame.locator('.tree-row', { hasText: 'FixtureHeading' }).first();
    await expect(row).toBeVisible({ timeout: 30_000 });
    await row.click();
    await expect(frame.locator('#props-header .props-name')).toHaveText('#FixtureHeading', { timeout: 30_000 });

    // DevToolsPage.xaml sets Text="DevTools Fixture" on this element. Reading it
    // back proves real property values cross the pipe, not just property names.
    await frame.locator('#prop-filter').fill('Text');
    await expect(frame.locator('#props-viewport')).toContainText('DevTools Fixture', { timeout: 30_000 });
});

test('switching to the Comments tab shows the comments view @winui-app', async () => {
    test.setTimeout(120_000);

    const frame = await devToolsFrame();

    await frame.locator('#tab-comments').click();
    await expect(frame.locator('#comments-viewport')).toBeVisible();
    await expect(frame.locator('#comments-host')).toBeVisible();

    // Return to the tree so a retry of a later test starts from the default view.
    await frame.locator('#tab-tree').click();
    await expect(frame.locator(TREE_VIEWPORT)).toBeVisible();
});

test('a comment added from the header shows as a card and in the list, and Edit replaces it @winui-app', async () => {
    test.setTimeout(180_000);
    const frame = await devToolsFrame();
    await frame.locator('#filter').fill('FixtureHeading');
    await frame.locator('.tree-row', { hasText: 'FixtureHeading' }).last().click();
    await expect(frame.locator('#props-header .props-name')).toHaveText('#FixtureHeading');

    const note = `E2E note ${Date.now()}`;
    await frame.locator('#props-header').getByRole('button', { name: 'Add comment' }).click();
    const box = frame.locator('#props-header .comment-box-text');
    await box.fill(note);
    await box.press('Enter');
    const card = frame.locator('#props-header .comment-card');
    await expect(card.locator('.comment-card-text')).toHaveText(note, { timeout: 30_000 });

    await frame.locator('#tab-comments').click();
    const row = frame.locator('#comments-host .comment', { hasText: note });
    await expect(row.locator('.comment-dot.live')).toHaveCount(1);

    // Added outside the panel: Comment.changed brings it in, with no poll behind it.
    const outside = `CLI note ${Date.now()}`;
    const added = spawnSync(devToolsCliPath(), ['devtools', 'comments', 'add', 'FixtureButton', '-a', 'SmokeFixture', '--text', outside],
        { encoding: 'utf8', timeout: 60_000 });
    expect(added.status, added.stderr).toBe(0);
    const outsideRow = frame.locator('#comments-host .comment', { hasText: outside });
    await expect(outsideRow).toHaveCount(1, { timeout: 10_000 });
    await outsideRow.getByRole('button', { name: /^Delete:/ }).click();
    await confirmDelete();
    await expect(outsideRow).toHaveCount(0, { timeout: 10_000 });

    await card.getByRole('button', { name: 'Edit comment' }).click();
    await box.fill(note + ' (edited)');
    await box.press('Enter');
    await expect(card.locator('.comment-card-text')).toHaveText(note + ' (edited)', { timeout: 60_000 });

    await frame.locator('#comments-host .comment', { hasText: note }).getByRole('button', { name: /^Delete:/ }).click();
    await confirmDelete();
    await expect(frame.locator('#comments-host .comment', { hasText: note })).toHaveCount(0, { timeout: 30_000 });
    await frame.locator('#tab-tree').click();
});

test('cancelling a staged literal and returning to Binding preserves the live binding @winui-app', async () => {
    const frame = await devToolsFrame();
    await frame.locator('#filter').fill('FixtureBoundLabel');
    await frame.locator('.tree-row', { hasText: 'FixtureBoundLabel' }).last().click();
    await expect(frame.locator('#props-header .props-name')).toHaveText('#FixtureBoundLabel');
    await frame.locator('#prop-filter').fill('Text');
    const row = frame.locator('.prow[data-prop="Text"]');
    await row.locator('.pvalue').click();
    const kind = row.getByRole('combobox', { name: 'Kind of value for Text' });
    await kind.click();
    await row.getByRole('option', { name: 'Literal', exact: true }).click();
    await row.getByRole('textbox', { name: 'Text', exact: true }).fill('do not write');
    await row.getByRole('button', { name: 'Cancel', exact: true }).click();
    await expect(row.locator('.pvalue')).toHaveText('Bound fixture');
    await kind.click();
    await row.getByRole('option', { name: 'Literal', exact: true }).click();
    await kind.click();
    await row.getByRole('option', { name: '{Binding}', exact: true }).click();
    await expect(row.locator('.pstaged')).toHaveCount(0);
    const read = spawnSync(devToolsCliPath(), ['devtools', 'get-property', 'FixtureBoundLabel', 'Text',
        '-a', 'SmokeFixture', '--json'], { encoding: 'utf8' });
    expect(read.status, read.stderr).toBe(0);
    expect(read.stdout).toContain('Bound fixture');
    expect(read.stdout).not.toContain('do not write');
});

test('a live property change preserves all pending Margin fields @winui-app', async () => {
    const frame = await devToolsFrame();
    await frame.locator('#filter').fill('FixtureHeading');
    await frame.locator('.tree-row', { hasText: 'FixtureHeading' }).last().click();
    await expect(frame.locator('#props-header .props-name')).toHaveText('#FixtureHeading');
    await frame.locator('#prop-filter').fill('Margin');
    await frame.locator('.prow[data-prop="Margin"] .pvalue').click();
    const left = frame.getByRole('textbox', { name: 'Margin Left', exact: true });
    const top = frame.getByRole('textbox', { name: 'Margin Top', exact: true });
    await left.fill('77');
    await top.fill('88');
    const write = spawnSync(devToolsCliPath(), ['devtools', 'set-property', 'FixtureHeading', 'Text',
        'Live tick', '-a', 'SmokeFixture'], { encoding: 'utf8' });
    expect(write.status, write.stderr).toBe(0);
    await ctx!.page.waitForTimeout(2_000);
    await expect(left).toHaveValue('77');
    await expect(top).toHaveValue('88');
    await expect(top).toBeFocused();
});

test('VS Code registers as the exclusive external inspector @winui-app', async () => {
    test.setTimeout(120_000);

    const frame = await devToolsFrame();
    await expect(frame.locator(TREE_VIEWPORT)).toBeVisible();

    const client = await DevToolsClient.connect(fixtureProcessId());
    try {
        expect(client.supports('Inspector.registerExternal')).toBe(true);
        await expect(client.send('Window.open', {})).rejects.toMatchObject({
            data: { token: 'inspector-external' },
        });
    } finally {
        client.dispose();
    }
    expect(readNativeWindowOpen()).toBe(false);
});

test('a password is shown as hidden, and the panel never receives it @winui-app', async () => {
    test.setTimeout(120_000);
    const frame = await devToolsFrame();
    await selectRow(frame, 'FixturePassword');
    await frame.locator('#prop-filter').fill('Password');
    const value = frame.locator('#props-viewport .prow[data-prop="Password"] .pvalue');
    await expect(value).toHaveText('(value hidden)', { timeout: 30_000 });
    await expect(frame.locator('#props-viewport')).not.toContainText('fixture-secret');
    await frame.locator('#prop-filter').fill('');
});

/** Reads a live property through the CLI, a second client, so the panel never vouches for itself. */
function readLiveProperty(element: string, prop: string): string {
    const read = spawnSync(devToolsCliPath(), ['devtools', 'get-property', element, prop, '-a', 'SmokeFixture', '--json'],
        { encoding: 'utf8' });
    return read.stdout ?? '';
}

async function openProperty(frame: Awaited<ReturnType<typeof devToolsFrame>>, element: string, prop: string) {
    await frame.locator('#filter').fill(element);
    await frame.locator('.tree-row', { hasText: element }).last().click();
    // The element's own name, not the whole header: References can name it from the previous element.
    await expect(frame.locator('#props-header .props-name')).toHaveText('#' + element);
    await frame.locator('#prop-filter').fill(prop);
    const row = frame.locator(`.prow[data-prop="${prop}"]`);
    // The previous element's card can still be showing until this element's properties arrive and close it.
    await expect(async () => {
        if (await row.locator('.pexpand').count() === 0) { await row.locator('.pvalue').click(); }
        await expect(row.locator('.pexpand')).toBeVisible({ timeout: 1_000 });
    }).toPass({ timeout: 15_000 });
    return row;
}

async function chooseKind(row: ReturnType<Awaited<ReturnType<typeof devToolsFrame>>['locator']>, prop: string, label: string) {
    await row.getByRole('combobox', { name: `Kind of value for ${prop}` }).click();
    await row.getByRole('option', { name: label, exact: true }).click();
}

test('assigning a resource key changes the app, and Restore original puts it back @winui-app', async () => {
    const frame = await devToolsFrame();
    const row = await openProperty(frame, 'FixtureResourceLabel', 'Foreground');
    await chooseKind(row, 'Foreground', '{StaticResource}');
    const key = row.getByRole('combobox', { name: 'Foreground resource key' });
    await key.fill('FixtureAltBrush');
    await key.press('Enter');
    await expect.poll(() => readLiveProperty('FixtureResourceLabel', 'Foreground'), { timeout: 30_000 }).toContain('#FF107C10');

    await row.getByRole('button', { name: 'Restore original value of Foreground' }).click();
    await expect.poll(() => readLiveProperty('FixtureResourceLabel', 'Foreground'), { timeout: 30_000 }).toContain('#FF0078D4');
});

test('an unknown resource key is refused and leaves the value alone @winui-app', async () => {
    const frame = await devToolsFrame();
    const row = await openProperty(frame, 'FixtureResourceLabel', 'Foreground');
    await chooseKind(row, 'Foreground', '{StaticResource}');
    const key = row.getByRole('combobox', { name: 'Foreground resource key' });
    await key.fill('NoSuchFixtureKey');
    await key.press('Enter');
    await expect(ctx!.page.locator('.notification-toast', { hasText: 'NoSuchFixtureKey' })).toBeVisible({ timeout: 30_000 });
    expect(readLiveProperty('FixtureResourceLabel', 'Foreground')).toContain('#FF0078D4');
    await expect(row.getByRole('button', { name: 'Restore original value of Foreground' })).toHaveCount(0);
});

test('installing a binding over a literal, then restoring it @winui-app', async () => {
    const frame = await devToolsFrame();
    const original = JSON.parse(readLiveProperty('FixtureHeading', 'Text')).properties[0].value as string;
    const row = await openProperty(frame, 'FixtureHeading', 'Text');
    await chooseKind(row, 'Text', '{Binding}');
    await row.getByRole('textbox', { name: 'Text binding path' }).fill('Editable');
    await row.getByRole('button', { name: 'Apply binding to Text' }).click();
    await expect.poll(() => readLiveProperty('FixtureHeading', 'Text'), { timeout: 30_000 }).toContain('Editable value');

    await row.getByRole('button', { name: 'Restore original value of Text' }).click();
    await expect.poll(() => readLiveProperty('FixtureHeading', 'Text'), { timeout: 30_000 }).toContain(original);
});

test('a TwoWay binding writes a test value to its source and shows the old value instead of a Restore @winui-app', async () => {
    const frame = await devToolsFrame();
    const row = await openProperty(frame, 'FixtureTwoWayBox', 'Text');
    const testValue = row.getByRole('textbox', { name: 'Text test value' });
    await testValue.fill('Panel wrote this');
    await row.getByRole('button', { name: 'Write Text to its source' }).click();
    // A second binding on the same source property shows the write went through the source.
    await expect.poll(() => readLiveProperty('FixtureEditableEcho', 'Text'), { timeout: 30_000 }).toContain('Panel wrote this');
    await expect(row.locator('.pexpand')).toContainText('It was \u201CEditable value\u201D. There is no undo', { timeout: 30_000 });
    await expect(row.getByRole('button', { name: 'Restore original value of Text' })).toHaveCount(0);

    // Writing the old value back is how a user undoes it; it also leaves the fixture as it started.
    await testValue.fill('Editable value');
    await row.getByRole('button', { name: 'Write Text to its source' }).click();
    await expect.poll(() => readLiveProperty('FixtureEditableEcho', 'Text'), { timeout: 30_000 }).toContain('Editable value');
});

test('a binding path that reads a secret is refused, with the reason under the path @winui-app', async () => {
    const frame = await devToolsFrame();
    const original = JSON.parse(readLiveProperty('FixtureHeading', 'Text')).properties[0].value as string;
    const row = await openProperty(frame, 'FixtureHeading', 'Text');
    await chooseKind(row, 'Text', '{Binding}');
    await row.getByRole('textbox', { name: 'Text binding path' }).fill('Password');
    await row.getByRole('button', { name: 'Apply binding to Text' }).click();
    await expect(row.getByRole('alert')).toContainText(/secret|password/i, { timeout: 30_000 });
    await expect(row.getByRole('textbox', { name: 'Text binding path' })).toHaveValue('Password');
    expect(readLiveProperty('FixtureHeading', 'Text')).toContain(original);
    expect(readLiveProperty('FixtureHeading', 'Text')).not.toContain('fixture-secret');
});

test('switching an x:Bind to a {Binding}, then restoring the x:Bind @winui-app', async () => {
    const frame = await devToolsFrame();
    const row = await openProperty(frame, 'FixtureXBindLabel', 'Text');
    await row.getByRole('button', { name: 'Switch Text to a Binding' }).click();
    const path = row.getByRole('textbox', { name: 'Text binding path' });
    await expect(path).toHaveValue('Title');
    await path.fill('Editable');
    await row.getByRole('button', { name: 'Apply binding to Text' }).click();
    await expect.poll(() => readLiveProperty('FixtureXBindLabel', 'Text'), { timeout: 30_000 }).toContain('Editable value');

    await row.getByRole('button', { name: 'Restore original value of Text' }).click();
    await expect.poll(() => readLiveProperty('FixtureXBindLabel', 'Text'), { timeout: 30_000 }).toContain('Bound fixture');
});

test('the resource key box suggests keys that fit the property @winui-app', async () => {
    const frame = await devToolsFrame();
    const row = await openProperty(frame, 'FixtureResourceLabel', 'Foreground');
    await chooseKind(row, 'Foreground', '{StaticResource}');
    const options = row.locator('datalist option');
    await expect.poll(async () => (await options.evaluateAll(list => list.map(o => (o as HTMLOptionElement).value))), { timeout: 30_000 })
        .toEqual(expect.arrayContaining(['FixtureAccentBrush', 'FixtureAltBrush']));
});

test('a binding path is checked as you type, and an unresolved one warns before Apply @winui-app', async () => {
    const frame = await devToolsFrame();
    const row = await openProperty(frame, 'FixtureHeading', 'Text');
    await chooseKind(row, 'Text', '{Binding}');
    const pathBox = row.getByRole('textbox', { name: 'Text binding path' });
    await pathBox.fill('NoSuchProp');
    await expect(row.locator('.ppath-verdict')).toContainText('no NoSuchProp on', { timeout: 30_000 });
    await expect(row.getByRole('button', { name: 'Apply binding to Text' })).toHaveText('Apply anyway');
    await pathBox.fill('Password');
    await expect(row.locator('.ppath-verdict')).toContainText('reads a secret', { timeout: 30_000 });
    await pathBox.fill('Editable');
    await expect(row.locator('.ppath-verdict')).toContainText('Resolves.', { timeout: 30_000 });
    await expect(row.getByRole('button', { name: 'Apply binding to Text' })).toHaveText('Apply binding');
});
test('References lists an accessibility label link both ways @winui-app', async () => {
    const frame = await devToolsFrame();
    await openProperty(frame, 'FixtureTwoWayBox', 'Text');
    const refs = frame.locator('#props-header [aria-label="References"]');
    await expect(refs).toContainText('LabeledBy \u2192 TextBlock #FixtureHeading', { timeout: 30_000 });
    await openProperty(frame, 'FixtureHeading', 'Text');
    await expect(refs).toContainText('TextBox #FixtureTwoWayBox \u2192 this (LabeledBy)', { timeout: 30_000 });
});
/** Drives the fixture app, including the DevTools toolbar in it, through UI Automation as a user clicking would. */
function invokeInApp(automationId: string, action?: string): void {
    const result = spawnSync(devToolsCliPath(),
        ['ui', 'invoke', automationId, '-a', 'SmokeFixture', ...(action ? ['--action', action] : [])],
        { encoding: 'utf-8', timeout: 60_000 });
    expect(result.status, result.stdout + result.stderr).toBe(0);
}

async function selectRow(frame: Awaited<ReturnType<typeof devToolsFrame>>, name: string) {
    await frame.locator('#filter').fill(name);
    const row = frame.locator('.tree-row', { hasText: name }).first();
    await expect(row).toBeVisible({ timeout: 30_000 });
    await row.click();
    await expect(frame.locator('#props-header .props-name')).toHaveText('#' + name, { timeout: 30_000 });
}

function liveValue(element: string, prop: string): string | undefined {
    try {
        const parsed = JSON.parse(readLiveProperty(element, prop)) as { properties?: { value?: string }[] };
        return parsed.properties?.[0]?.value;
    } catch { return undefined; }
}

test('Clear value keeps the editor and Restore original, which puts the value back @winui-app', async () => {
    test.setTimeout(120_000);
    const frame = await devToolsFrame();
    const row = await openProperty(frame, 'FixtureButton', 'Content');
    await row.getByRole('button', { name: 'Clear value of Content' }).click();
    await expect(async () => {
        expect(liveValue('FixtureButton', 'Content')).not.toBe('Fixture Button');
    }).toPass({ timeout: 15_000 });
    await expect(row.getByRole('combobox', { name: 'Kind of value for Content' })).toBeVisible({ timeout: 15_000 });
    await row.getByRole('button', { name: 'Restore original value of Content' }).click();
    await expect(async () => {
        expect(liveValue('FixtureButton', 'Content')).toBe('Fixture Button');
    }).toPass({ timeout: 15_000 });
});

test('an invalid value is explained under the editor, without a toast @winui-app', async () => {
    test.setTimeout(120_000);
    const frame = await devToolsFrame();
    const row = await openProperty(frame, 'FixtureHeading', 'Width');
    const box = row.locator('input[aria-label="Width"]');
    await box.fill('abc');
    await box.press('Enter');
    await expect(row.locator('.perror')).toHaveText('"abc" is not a valid Double for Width.', { timeout: 15_000 });
    await expect(ctx!.page.locator('.notification-toast', { hasText: 'Could not set' })).toHaveCount(0);
});

test('Size & spacing starts collapsed and shows the box model when opened @winui-app', async () => {
    test.setTimeout(120_000);
    const frame = await devToolsFrame();
    await selectRow(frame, 'FixtureHeading');
    const head = frame.locator('#props-header .lay-head');
    await expect(head).toHaveAttribute('aria-expanded', 'false');
    await expect(frame.locator('#btn-layout')).toHaveCount(0);
    await head.click();
    await expect(frame.locator('#props-header .lay-box')).toContainText('Desired', { timeout: 30_000 });
    await head.click();
});

test('navigating away from the selected element deselects it without an error @winui-app', async () => {
    test.setTimeout(180_000);
    const frame = await devToolsFrame();
    await selectRow(frame, 'FixtureHeading');
    await frame.locator('#filter').fill('');

    invokeInApp('NavDetails');
    await expect(frame.locator('#props-viewport')).toContainText('Select an element', { timeout: 30_000 });
    await expect(frame.locator('.tree-row[aria-selected="true"]')).toHaveCount(0);
    await expect(frame.locator('#status')).not.toContainText(/not found|handle/i);
    await frame.locator('#filter').fill('DetailsHeading');
    await expect(frame.locator('.tree-row', { hasText: 'DetailsHeading' }).first()).toBeVisible({ timeout: 30_000 });

    invokeInApp('NavigationViewBackButton');
    await frame.locator('#filter').fill('FixtureHeading');
    await expect(frame.locator('.tree-row', { hasText: 'FixtureHeading' }).first()).toBeVisible({ timeout: 30_000 });
    await frame.locator('#filter').fill('');
});

test('elements the app adds appear in the tree, and removing the selected one deselects it @winui-app', async () => {
    test.setTimeout(240_000);
    const frame = await devToolsFrame();
    invokeInApp('NavDynamic');
    // Code-created elements aren't in any XAML file, so Just my XAML hides them, as in the CLI.
    const jmx = frame.locator('#btn-jmx');
    await jmx.click();
    await expect(jmx).toHaveAttribute('aria-pressed', 'false');
    try {
        invokeInApp('AddItemButton');
        invokeInApp('AddItemButton');
        await selectRow(frame, 'DynamicItem2');
        await frame.locator('#filter').fill('DynamicItem');
        await expect(frame.locator('.tree-row', { hasText: 'DynamicItem1' }).first()).toBeVisible({ timeout: 30_000 });

        invokeInApp('RemoveItemButton');
        await expect(frame.locator('.tree-row', { hasText: 'DynamicItem2' })).toHaveCount(0, { timeout: 30_000 });
        await expect(frame.locator('#props-viewport')).toContainText('Select an element', { timeout: 30_000 });
        await expect(frame.locator('.tree-row', { hasText: 'DynamicItem1' }).first()).toBeVisible();
        await expect(frame.locator('#status')).not.toContainText(/not found|handle/i);
    } finally {
        await frame.locator('#filter').fill('');
        await jmx.click();
        invokeInApp('NavInspect');
    }
});

test('the fixture app source is committed without build output @winui-app', async () => {
    // Guards the fixture's contract: the app is built on demand, so a committed bin/ would bloat the repo.
    // --cached --others --exclude-standard honours .gitignore and also covers not-yet-committed files.
    const tracked = spawnSync('git', ['ls-files', '--cached', '--others', '--exclude-standard', '.'], {
        cwd: FIXTURE_APP_DIR,
        encoding: 'utf-8',
        shell: true,
    });
    expect(tracked.status).toBe(0);

    const files = tracked.stdout.split('\n').map(f => f.trim()).filter(Boolean);
    expect(files.length).toBeGreaterThan(0);
    expect(files.filter(f => /(^|\/)(bin|obj)\//.test(f))).toEqual([]);
    expect(fs.existsSync(path.join(FIXTURE_APP_DIR, 'DevToolsPage.xaml'))).toBe(true);
});

test('Restore original of a XAML value clears the changed marker @winui-app', async () => {
    test.setTimeout(120_000);
    const frame = await devToolsFrame();
    const row = await openProperty(frame, 'FixtureHeading', 'Text');
    const box = row.locator('input[aria-label="Text"]');
    await box.fill('G11 edit');
    await box.press('Enter');
    await expect(async () => { expect(liveValue('FixtureHeading', 'Text')).toBe('G11 edit'); }).toPass({ timeout: 15_000 });
    await row.getByRole('button', { name: 'Restore original value of Text' }).click();
    await expect(async () => {
        const parsed = JSON.parse(readLiveProperty('FixtureHeading', 'Text')) as { properties?: { value?: string; valueSource?: string }[] };
        expect(parsed.properties?.[0]).toMatchObject({ value: 'DevTools Fixture', valueSource: 'Local' });
    }).toPass({ timeout: 15_000 });
    await expect(row.locator('.pdot')).toBeHidden({ timeout: 15_000 });
});

// Leaves a second window open, so it runs after the tests that read the main window.
test('the window switcher shows a second window\u2019s tree @winui-app', async () => {
    test.setTimeout(180_000);
    const frame = await devToolsFrame();
    invokeInApp('NavDynamic');
    invokeInApp('SecondWindowButton');
    const picker = frame.locator('#surface .pdrop-btn[aria-label="Window"]');
    await expect(picker).toBeVisible({ timeout: 30_000 });
    const choose = async (title: string) => {
        await picker.click();
        await frame.locator('#surface .custom-dropdown-item', { hasText: title }).click();
    };
    await choose('Fixture second window');
    // Its content is made in code, so the panel shows the full tree, collapsed; the filter finds it.
    await frame.locator('#filter').fill('#SecondWindowRoot');
    await expect(frame.locator('.tree-row', { hasText: 'SecondWindowRoot' }).first()).toBeVisible({ timeout: 30_000 });
    await frame.locator('#filter').fill('#RootFrame');
    await expect(frame.locator('.tree-row', { hasText: 'RootFrame' })).toHaveCount(0);
    await frame.locator('#filter').fill('');
    await expect(frame.locator('#status')).not.toContainText(/couldn.t switch/);
    await choose('SmokeFixture');
    await expect(frame.locator('.tree-row', { hasText: 'RootFrame' }).first()).toBeVisible({ timeout: 30_000 });
    invokeInApp('NavInspect');
});

/** The toolbar's layout adorners as the engine reports them; `placed` means they are drawn on an element. */
function readLayout(): { on?: boolean; placed?: boolean; handle?: string } {
    const result = spawnSync(devToolsCliPath(), ['devtools', 'call', 'Overlay.layout', '-a', 'SmokeFixture', '--json'],
        { encoding: 'utf-8', timeout: 60_000 });
    expect(result.status, result.stderr).toBe(0);
    const parsed = JSON.parse(result.stdout) as { result?: { on?: boolean; placed?: boolean; handle?: string } };
    return parsed.result ?? parsed as never;
}

test('the toolbar layout adorners draw on the element selected in the panel @winui-app', async () => {
    test.setTimeout(120_000);
    const frame = await devToolsFrame();
    await selectRow(frame, 'FixtureButton');
    // The engine draws them only around its own selection, so the panel's selection must be the app's.
    invokeInApp('DevToolsToolbarLayout', 'toggle-on');
    try {
        await expect.poll(() => readLayout().placed, { timeout: 30_000 }).toBe(true);
    } finally {
        invokeInApp('DevToolsToolbarLayout', 'toggle-off');
    }
});

test('after the panel is closed, the app toolbar opens it in VS Code, not the native window @winui-app', async () => {
    test.setTimeout(240_000);
    await devToolsFrame();
    const tab = ctx!.page.locator('.tabs-container .tab', { hasText: 'WinUI DevTools' });
    const closePanel = async (step: string) => {
        await tab.hover();
        await tab.locator('.tab-actions .action-label').first().click();
        await expect(tab, step).toHaveCount(0, { timeout: 30_000 });
    };

    await closePanel('first close');
    invokeInApp('DevToolsToolbarOpenWindow');
    await expect(tab).toHaveCount(1, { timeout: 60_000 });
    expect(readNativeWindowOpen()).toBe(false);

    // Reopened from the command palette, the panel still takes the toolbar's comments list.
    await closePanel('second close');
    await runCommand(ctx!.page, 'WinApp: Show DevTools Panel');
    const frame = await devToolsFrame();
    await expect(frame.locator('.tree-row').first()).toBeVisible({ timeout: 60_000 });
    invokeInApp('DevToolsToolbarComments', 'expand');
    invokeInApp('DevToolsCommentsMenuOpenList');
    await expect(frame.locator('#comments-viewport')).toBeVisible({ timeout: 30_000 });
    expect(readNativeWindowOpen()).toBe(false);
    await frame.locator('#tab-tree').click();
});

// Reload ends the debug session but not the app; the panel must come back connected to it.
test('after Reload Window the panel returns, connected to the running app @winui-app', async () => {
    test.setTimeout(300_000);
    await devToolsFrame();
    await runCommand(ctx!.page, 'Developer: Reload Window');
    await ctx!.page.waitForTimeout(5_000);
    const frame = await devToolsFrame(180_000);
    await expect(frame.locator('.tree-row').first()).toBeVisible({ timeout: 120_000 });
    expect(readNativeWindowOpen()).toBe(false);
    await expect(ctx!.page.locator('.tabs-container .tab', { hasText: 'WinUI DevTools' })).toHaveCount(1);
});

// Last: it ends the shared app.
test('closing the app closes its DevTools panel @winui-app', async () => {
    test.setTimeout(90_000);
    await devToolsFrame();
    const tab = ctx!.page.locator('.tabs-container .tab', { hasText: 'WinUI DevTools' });
    await expect(tab).toHaveCount(1);
    process.kill(fixtureProcessId());
    await expect(tab).toHaveCount(0, { timeout: 60_000 });
});
