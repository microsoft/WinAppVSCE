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
    panelProcessId,
    isProcessRunning,
    invokeInApp,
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
    await invokeInApp('FixtureButton');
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

test('a long comment wraps in its card, and resolving it clears the banner and lists it as resolved @winui-app', async () => {
    test.setTimeout(180_000);
    const frame = await devToolsFrame();
    await frame.locator('#filter').fill('FixtureHeading');
    await frame.locator('.tree-row', { hasText: 'FixtureHeading' }).last().click();
    await expect(frame.locator('#props-header .props-name')).toHaveText('#FixtureHeading');

    const tag = `E2E long ${Date.now()}`;
    await frame.locator('#props-header').getByRole('button', { name: 'Add comment' }).click();
    const box = frame.locator('#props-header .comment-box-text');
    await box.fill(tag + ' ' + 'x'.repeat(3000));
    await box.press('Enter');
    const card = frame.locator('#props-header .comment-card');
    await expect(card.locator('.comment-card-text')).toContainText(tag, { timeout: 30_000 });
    const widths = await frame.locator('#props-header').evaluate(header => ({ scroll: header.scrollWidth, client: header.clientWidth }));
    expect(widths.scroll, 'the card wraps instead of widening the header').toBeLessThanOrEqual(widths.client + 1);
    await expect(card.getByRole('button', { name: 'Resolve comment' })).toBeInViewport();

    await card.getByRole('button', { name: 'Resolve comment' }).click();
    await expect(frame.locator('#status')).toHaveClass(/hidden/, { timeout: 30_000 });
    await frame.locator('#tab-comments').click();
    await expect(frame.locator('#comments-host .comments-caption', { hasText: /^RESOLVED/ })).toBeVisible({ timeout: 30_000 });
    const row = frame.locator('#comments-host .comment.resolved', { hasText: tag });
    await expect(row).toHaveCount(1);
    expect(await row.evaluate(el => el.scrollWidth <= el.clientWidth + 1), 'a list row wraps too').toBe(true);

    await row.getByRole('button', { name: /^Delete:/ }).click();
    await confirmDelete();
    await expect(row).toHaveCount(0, { timeout: 30_000 });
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

    const client = await DevToolsClient.connect(await panelProcessId(ctx!.page));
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

// winappCli#1549 fixed blank enum dropdowns in the native window; the panel lists the engine's own members.
test('enum dropdowns list every member the engine sends, and picking one changes the app @winui-app', async () => {
    test.setTimeout(150_000);
    const frame = await devToolsFrame();
    const expected: Record<string, string[]> = {
        TextDecorations: ['None', 'Underline', 'Strikethrough'],
        FlowDirection: ['LeftToRight', 'RightToLeft'],
        HorizontalTextAlignment: ['Center', 'Left', 'Start', 'Right', 'End', 'Justify', 'DetectFromContent'],
    };
    for (const [prop, members] of Object.entries(expected)) {
        const row = await openProperty(frame, 'FixtureResourceLabel', prop);
        await row.getByRole('combobox', { name: prop, exact: true }).click();
        await expect(row.getByRole('option')).toHaveText(members);
        await row.getByRole('combobox', { name: prop, exact: true }).press('Escape');
    }
    const row = await openProperty(frame, 'FixtureResourceLabel', 'FlowDirection');
    try {
        await row.getByRole('combobox', { name: 'FlowDirection', exact: true }).click();
        await row.getByRole('option', { name: 'RightToLeft', exact: true }).click();
        await expect.poll(() => liveValue('FixtureResourceLabel', 'FlowDirection'), { timeout: 30_000 }).toBe('RightToLeft');
        await row.getByRole('button', { name: 'Restore original value of FlowDirection' }).click();
        await expect.poll(() => liveValue('FixtureResourceLabel', 'FlowDirection'), { timeout: 30_000 }).toBe('LeftToRight');
    } finally {
        // A failure part way must not leave the shared app mirrored for the tests after this one.
        if (liveValue('FixtureResourceLabel', 'FlowDirection') !== 'LeftToRight') {
            spawnSync(devToolsCliPath(), ['devtools', 'set-property', 'FixtureResourceLabel', 'FlowDirection', 'LeftToRight',
                '-a', 'SmokeFixture'], { encoding: 'utf8' });
        }
    }
});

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

test('an unknown resource key is refused under the key box and leaves the value alone @winui-app', async () => {
    const frame = await devToolsFrame();
    const row = await openProperty(frame, 'FixtureResourceLabel', 'Foreground');
    await chooseKind(row, 'Foreground', '{StaticResource}');
    const key = row.getByRole('combobox', { name: 'Foreground resource key' });
    await key.fill('NoSuchFixtureKey');
    await key.press('Enter');
    await expect(row.locator('.perror')).toContainText('No resource named "NoSuchFixtureKey" can be used for Foreground here', { timeout: 30_000 });
    await expect(ctx!.page.locator('.notification-toast', { hasText: 'NoSuchFixtureKey' })).toHaveCount(0);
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

test('Apply binding that fixes a broken path shows Works at once, though the text stays empty @winui-app', async () => {
    test.setTimeout(120_000);
    const frame = await devToolsFrame();
    const row = await openProperty(frame, 'FixtureBrokenEcho', 'Text');
    await expect(row.locator('.pbind-grid')).toContainText('Broken at Filtr', { timeout: 30_000 });
    await row.getByRole('textbox', { name: 'Text binding path' }).fill('Filter');
    await row.getByRole('button', { name: 'Apply binding to Text' }).click();
    // The native window says Works within 3 s; a value that didn't change must not keep the old verdict.
    await expect(row.locator('.pbind-grid')).toContainText('Works', { timeout: 5_000 });
    await expect(row.locator('.pexpand')).toContainText('was {Binding Filtr, Mode=OneWay}');

    await row.getByRole('button', { name: 'Restore original value of Text' }).click();
    await expect(row.locator('.pbind-grid')).toContainText('Broken at Filtr', { timeout: 5_000 });
});
test('References lists an accessibility label link both ways @winui-app', async () => {
    const frame = await devToolsFrame();
    await openProperty(frame, 'FixtureTwoWayBox', 'Text');
    const refs = frame.locator('#props-header [aria-label="References"]');
    await expect(refs).toContainText('LabeledBy \u2192 TextBlock #FixtureHeading', { timeout: 30_000 });
    await openProperty(frame, 'FixtureHeading', 'Text');
    await expect(refs).toContainText('TextBox #FixtureTwoWayBox \u2192 this (LabeledBy)', { timeout: 30_000 });
});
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

test('text over a local object value has no Restore original that would write its placeholder @winui-app', async () => {
    test.setTimeout(120_000);
    const frame = await devToolsFrame();
    const row = await openProperty(frame, 'FixtureObjectHost', 'Content');
    const box = row.locator('input[aria-label="Content"]');
    await expect(box).toHaveAttribute('placeholder', /Rectangle/);
    await box.fill('Now text');
    await box.press('Enter');
    await expect.poll(() => liveValue('FixtureObjectHost', 'Content'), { timeout: 30_000 }).toBe('Now text');
    await expect(row.locator('.pexpand')).toContainText('cannot be written back as text', { timeout: 15_000 });
    const restore = row.getByRole('button', { name: 'Restore original value of Content' });
    if (await restore.count()) { await expect(restore).toBeDisabled(); }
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

// The checks below follow up the Dec 10 user study: each drives the fix against the running fixture app.

test('Size & spacing does not call layout rounding clipping @winui-app', async () => {
    test.setTimeout(120_000);
    const frame = await devToolsFrame();
    // At 150% the engine reports 22.67 desired and 22.08 actual for this TextBlock: rounding, not clipping.
    await selectRow(frame, 'FixtureBoundLabel');
    const head = frame.locator('#props-header .lay-head');
    await head.click();
    await expect(frame.locator('#props-header .lay-box')).toContainText('Desired', { timeout: 30_000 });
    await expect(frame.locator('#props-header .lay-box')).not.toContainText('so it is clipped');
    await head.click();
});

test('a gradient set by a style can be replaced with a colour, and Restore original brings the gradient back @winui-app', async () => {
    test.setTimeout(120_000);
    const frame = await devToolsFrame();
    const row = await openProperty(frame, 'FixtureGradientCard', 'Background');
    const box = row.locator('input.pfield[aria-label="Background"]');
    await expect(box).toHaveAttribute('placeholder', /LinearGradientBrush/);
    await box.fill('#FF0078D4');
    await box.press('Enter');
    await expect.poll(() => liveValue('FixtureGradientCard', 'Background'), { timeout: 30_000 }).toBe('#FF0078D4');
    await row.getByRole('button', { name: 'Restore original value of Background' }).click();
    await expect.poll(() => liveValue('FixtureGradientCard', 'Background'), { timeout: 30_000 }).toContain('LinearGradientBrush');
});

test('a colour over a gradient resource set on the element is undone by Restore original assigning the key again @winui-app', async () => {
    test.setTimeout(120_000);
    const frame = await devToolsFrame();
    const row = await openProperty(frame, 'FixtureResourceCard', 'Background');
    await chooseKind(row, 'Background', 'Literal');
    await row.locator('input.pfield[aria-label="Background"]').fill('#FF0078D4');
    await row.getByRole('button', { name: 'Apply', exact: true }).click();
    await expect.poll(() => liveValue('FixtureResourceCard', 'Background'), { timeout: 30_000 }).toBe('#FF0078D4');
    await expect(row.locator('.pexpand')).not.toContainText('cannot reconnect');
    await row.getByRole('button', { name: 'Restore original value of Background' }).click();
    await expect.poll(() => liveValue('FixtureResourceCard', 'Background'), { timeout: 30_000 }).toContain('LinearGradientBrush');
});

test('an icon glyph reads as U+E721 and takes the &#x...; form XAML uses @winui-app', async () => {
    test.setTimeout(120_000);
    const frame = await devToolsFrame();
    const row = await openProperty(frame, 'FixtureGlyph', 'Glyph');
    await expect(row.locator('.pvalue')).toHaveAttribute('aria-label', 'Glyph: U+E721');
    const box = row.locator('input[aria-label="Glyph"]');
    await expect(box).toHaveValue('&#xE721;');
    await box.fill('&#xE8BB;');
    await box.press('Enter');
    await expect.poll(() => liveValue('FixtureGlyph', 'Glyph'), { timeout: 30_000 }).toBe('\uE8BB');
    await row.getByRole('button', { name: 'Restore original value of Glyph' }).click();
    await expect.poll(() => liveValue('FixtureGlyph', 'Glyph'), { timeout: 30_000 }).toBe('\uE721');
});

test('an element made from a DataTemplate says a live edit changes only that one @winui-app', async () => {
    test.setTimeout(120_000);
    const frame = await devToolsFrame();
    await frame.locator('#filter').fill('Audio');
    const chip = frame.locator('.tree-row', { hasText: 'Audio' }).first();
    await expect(chip).toBeVisible({ timeout: 30_000 });
    await chip.click();
    await expect(frame.locator('#props-header')).toContainText('This element comes from a DataTemplate', { timeout: 30_000 });
    await selectRow(frame, 'FixtureHeading');
    await expect(frame.locator('#props-header')).not.toContainText('comes from a DataTemplate');
});

test('a Boolean binding takes its test value from a checkbox and writes True to its source @winui-app', async () => {
    test.setTimeout(120_000);
    const frame = await devToolsFrame();
    const row = await openProperty(frame, 'FixtureToggle', 'IsOn');
    const box = row.getByRole('checkbox', { name: 'IsOn test value' });
    await box.check();
    await row.getByRole('button', { name: 'Write IsOn to its source' }).click();
    await expect.poll(() => liveValue('FixtureToggle', 'IsOn'), { timeout: 30_000 }).toBe('True');
    await box.uncheck();
    await row.getByRole('button', { name: 'Write IsOn to its source' }).click();
    await expect.poll(() => liveValue('FixtureToggle', 'IsOn'), { timeout: 30_000 }).toBe('False');
});

test('Restore original of a swapped theme resource reconnects it without a false warning @winui-app', async () => {
    test.setTimeout(120_000);
    const frame = await devToolsFrame();
    const row = await openProperty(frame, 'FixtureThemeLabel', 'Foreground');
    const original = liveValue('FixtureThemeLabel', 'Foreground');
    await chooseKind(row, 'Foreground', '{ThemeResource}');
    const key = row.getByRole('combobox', { name: 'Foreground resource key' });
    await key.fill('TextFillColorPrimaryBrush');
    await key.press('Enter');
    await expect.poll(() => liveValue('FixtureThemeLabel', 'Foreground'), { timeout: 30_000 }).not.toBe(original);
    await row.getByRole('button', { name: 'Restore original value of Foreground' }).click();
    await expect.poll(() => liveValue('FixtureThemeLabel', 'Foreground'), { timeout: 30_000 }).toBe(original);
    await expect(row.locator('.pdot')).toBeHidden({ timeout: 15_000 });
    await expect(row.locator('.pexpand')).not.toContainText('cannot reconnect the resource');
});

test('a whole Thickness typed into one Margin field is applied as XAML reads it @winui-app', async () => {
    test.setTimeout(120_000);
    const frame = await devToolsFrame();
    const row = await openProperty(frame, 'FixturePanel', 'Margin');
    const left = row.locator('input[aria-label="Margin Left"]');
    await left.fill('10,20');
    await left.press('Enter');
    await expect.poll(() => liveValue('FixturePanel', 'Margin'), { timeout: 30_000 }).toBe('10,20,10,20');
    await row.getByRole('button', { name: 'Restore original value of Margin' }).click();
    await expect.poll(() => liveValue('FixturePanel', 'Margin'), { timeout: 30_000 }).toBe('24,24,24,24');
});

test('a box clicked into but not typed in never writes back a value the app replaced @winui-app', async () => {
    test.setTimeout(120_000);
    const frame = await devToolsFrame();
    const row = await openProperty(frame, 'FixtureStaleText', 'Text');
    const box = row.locator('input[aria-label="Text"]');
    await box.click();
    const write = spawnSync(devToolsCliPath(), ['devtools', 'set-property', 'FixtureStaleText', 'Text', 'Newer from CLI',
        '-a', 'SmokeFixture'], { encoding: 'utf8' });
    expect(write.status, write.stderr).toBe(0);
    await expect(box).toHaveValue('Newer from CLI', { timeout: 15_000 });
    await expect(box).toBeFocused();
    await frame.locator('#prop-filter').click();
    await ctx!.page.waitForTimeout(2_000);
    expect(liveValue('FixtureStaleText', 'Text')).toBe('Newer from CLI');
});

test('Enter on an unchanged FontSize set by a Style writes nothing, so the Style still supplies it @winui-app', async () => {
    test.setTimeout(120_000);
    const frame = await devToolsFrame();
    const row = await openProperty(frame, 'FixtureStyledButton', 'FontSize');
    const box = row.locator('input[aria-label="FontSize"]');
    await expect(box).toHaveValue('18');
    await box.press('Enter');
    await ctx!.page.waitForTimeout(2_000);
    const read = JSON.parse(readLiveProperty('FixtureStyledButton', 'FontSize')) as { properties?: { valueSource?: string }[] };
    expect(read.properties?.[0]?.valueSource).toBe('Style');
    await expect(row.locator('.pdot')).toBeHidden();
});

test('a read-only property such as ActualWidth expands with no editor @winui-app', async () => {
    test.setTimeout(120_000);
    const frame = await devToolsFrame();
    const row = await openProperty(frame, 'FixtureHeading', 'ActualWidth');
    await expect(row.locator('.pexpand')).toContainText('Read-only');
    await expect(row.locator('.pexpand input, .pexpand .pdrop-btn')).toHaveCount(0);
});

test('an Object-typed Header the engine sends without a write type is editable live and never called read-only @winui-app', async () => {
    test.setTimeout(150_000);
    const frame = await devToolsFrame();
    const row = await openProperty(frame, 'FixtureHeaderBox', 'Header');
    await expect(row.locator('.pexpand')).not.toContainText('Read-only');
    const box = row.locator('input[aria-label="Header"]');
    await box.fill('Edited header');
    await box.press('Enter');
    await expect.poll(() => liveValue('FixtureHeaderBox', 'Header'), { timeout: 30_000 }).toBe('Edited header');
    await row.getByRole('button', { name: 'Restore original value of Header' }).click();
    await expect.poll(() => liveValue('FixtureHeaderBox', 'Header'), { timeout: 30_000 }).toBe('Fixture header');

    // Clear value then Restore original: the engine still says DevTools, but the authored text is back, so no edit dot.
    await row.getByRole('button', { name: 'Clear value of Header' }).click();
    await expect.poll(() => liveValue('FixtureHeaderBox', 'Header'), { timeout: 30_000 }).not.toBe('Fixture header');
    await row.getByRole('button', { name: 'Restore original value of Header' }).click();
    await expect.poll(() => liveValue('FixtureHeaderBox', 'Header'), { timeout: 30_000 }).toBe('Fixture header');
    await expect(row.locator('.pdot')).toHaveClass(/hidden/, { timeout: 15_000 });

    // A CLI write keeps the editor, and the panel can undo it.
    const write = spawnSync(devToolsCliPath(), ['devtools', 'set-property', 'FixtureHeaderBox', 'Header', 'From CLI',
        '--type', 'String', '-a', 'SmokeFixture'], { encoding: 'utf8' });
    expect(write.status, write.stdout + write.stderr).toBe(0);
    await expect(box).toHaveValue('From CLI', { timeout: 15_000 });
    await expect(row.locator('.pexpand')).not.toContainText('Read-only');
    await row.getByRole('button', { name: 'Clear value of Header' }).click();
    await expect.poll(() => liveValue('FixtureHeaderBox', 'Header'), { timeout: 30_000 }).not.toBe('From CLI');
});

test('a value supplied by a running VisualState says why an edit waits, and its key keeps its own colour @winui-app', async () => {
    test.setTimeout(120_000);
    const frame = await devToolsFrame();
    const row = await openProperty(frame, 'FixtureAnimatedText', 'Foreground');
    await expect(row.locator('.pexpand')).toContainText('An active animation or visual state supplies this value; your edit shows when it ends.');
    await expect(row.locator('.pexpand')).toContainText('currently FixtureAccentBrush = #FF0078D4', { timeout: 30_000 });
    await expect(row.locator('.pexpand')).not.toContainText('= #FF107C10');
});

test('a live element refreshing every second keeps keyboard focus and leaves the property count alone @winui-app', async () => {
    test.setTimeout(120_000);
    const frame = await devToolsFrame();
    await frame.locator('#prop-filter').fill('');
    await selectRow(frame, 'FixtureLiveClock');
    await invokeInApp('FixtureClockToggle');
    try {
        const text = frame.locator('.prow[data-prop="Text"] .pvalue');
        await expect(text).toHaveText(/^\d\d:\d\d:\d\d$/, { timeout: 15_000 });
        const comment = frame.locator('#props-header button[aria-label="Add comment"]');
        await comment.focus();
        const rewrites = await frame.locator('#prop-count').evaluate(count => new Promise<number>(resolve => {
            let seen = 0;
            new MutationObserver(records => { seen += records.length; })
                .observe(count, { childList: true, characterData: true, subtree: true });
            setTimeout(() => resolve(seen), 3_500);
        }));
        expect(rewrites).toBe(0);
        await expect(comment).toBeFocused();
        await text.focus();
        await ctx!.page.waitForTimeout(2_500);
        await expect(text).toBeFocused();
    } finally {
        await invokeInApp('FixtureClockToggle');
    }
});

test('a working binding shows its value without the engine\u2019s caveat paragraph @winui-app', async () => {
    test.setTimeout(120_000);
    const frame = await devToolsFrame();
    const row = await openProperty(frame, 'FixtureBoundLabel', 'Text');
    await expect(row.locator('.pbind-grid')).toContainText('Bound fixture', { timeout: 30_000 });
    await expect(row.locator('.pexpand')).not.toContainText('Forward path');
});

test('a property filter kept for the next element says it is applied @winui-app', async () => {
    test.setTimeout(120_000);
    const frame = await devToolsFrame();
    await openProperty(frame, 'FixtureHeading', 'FontSize');
    await selectRow(frame, 'FixtureButton');
    await expect(frame.locator('#prop-count')).toHaveText(/^1 of \d+ properties match \u201CFontSize\u201D$/, { timeout: 30_000 });
    await frame.locator('#prop-filter').fill('');
});

test('the tree header counts the whole tree, and a filter Just my XAML empties says what it hides @winui-app', async () => {
    test.setTimeout(120_000);
    const frame = await devToolsFrame();
    await frame.locator('#filter').fill('');
    const counted = spawnSync(devToolsCliPath(), ['devtools', 'call', 'VisualTree.enumerate', 'authored:=true', 'depth:=1', '-a', 'SmokeFixture', '--json'],
        { encoding: 'utf-8', timeout: 60_000 });
    const total = JSON.parse(counted.stdout).result.authoredNodes as number;
    await expect(frame.locator('#tree-header')).toHaveText(`VISUAL TREE \u00B7 ${total} NODES`, { timeout: 30_000 });
    await frame.locator('#filter').fill('ScrollContentPresenter');
    await expect(frame.locator('#filter-status')).toContainText(/\d+ match(es are| is) hidden by Just my XAML/, { timeout: 30_000 });
    await frame.locator('#filter').fill('');
});

test('a tree width saved in a wider panel never squeezes the properties out @winui-app', async () => {
    test.setTimeout(120_000);
    const frame = await devToolsFrame();
    const { props, width } = await frame.locator('body').evaluate(() => {
        const split = document.querySelector('.split') as HTMLElement;
        split.style.setProperty('--tree-width', '2000px');
        const result = { props: (document.getElementById('props-pane') as HTMLElement).getBoundingClientRect().width, width: split.clientWidth };
        split.style.removeProperty('--tree-width');
        return result;
    });
    // 360px for values, unless the panel is too narrow for that beside the tree's 300px floor and the divider.
    expect(props).toBeGreaterThanOrEqual(Math.min(360, width - 304) - 1);
});

test('a narrow tree keeps element names readable before file locations @winui-app', async () => {
    test.setTimeout(120_000);
    const frame = await devToolsFrame();
    await selectRow(frame, 'FixtureHeading');
    await frame.locator('#filter').fill('');
    // Squeeze the tree to a phone-width column, as a split editor does.
    const { overlap, squeezed } = await frame.locator('#tree-viewport').evaluate(viewport => {
        (viewport as HTMLElement).style.width = '220px';
        const truncated = (el: Element | null) => !!el && (el as HTMLElement).scrollWidth > (el as HTMLElement).clientWidth + 1;
        const rows = [...viewport.querySelectorAll('.tree-row')];
        return {
            overlap: rows.filter(row => {
                const file = row.querySelector('.node-file') as HTMLElement | null;
                return (truncated(row.querySelector('.node-type')) || truncated(row.querySelector('.node-name'))) && !!file && file.clientWidth > 2;
            }).length,
            squeezed: rows.filter(row => truncated(row.querySelector('.node-file'))).length,
        };
    });
    expect(squeezed, 'the narrow column cut some file labels').toBeGreaterThan(0);
    expect(overlap, 'a row cut its type or name while still showing its file').toBe(0);
    await frame.locator('#tree-viewport').evaluate(viewport => { (viewport as HTMLElement).style.width = ''; });
});

test('navigating away from the selected element deselects it without an error @winui-app', async () => {
    test.setTimeout(180_000);
    const frame = await devToolsFrame();
    await selectRow(frame, 'FixtureHeading');
    await frame.locator('#filter').fill('');

    await invokeInApp('NavDetails');
    await expect(frame.locator('#props-viewport')).toContainText('Select an element', { timeout: 30_000 });
    await expect(frame.locator('.tree-row[aria-selected="true"]')).toHaveCount(0);
    await expect(frame.locator('#status')).not.toContainText(/not found|handle/i);
    await frame.locator('#filter').fill('DetailsHeading');
    await expect(frame.locator('.tree-row', { hasText: 'DetailsHeading' }).first()).toBeVisible({ timeout: 30_000 });

    await invokeInApp('NavigationViewBackButton');
    await frame.locator('#filter').fill('FixtureHeading');
    await expect(frame.locator('.tree-row', { hasText: 'FixtureHeading' }).first()).toBeVisible({ timeout: 30_000 });
    await frame.locator('#filter').fill('');
});

test('elements the app adds appear in the tree, and removing the selected one deselects it @winui-app', async () => {
    test.setTimeout(240_000);
    const frame = await devToolsFrame();
    await invokeInApp('NavDynamic');
    // Code-created elements aren't in any XAML file, so Just my XAML hides them, as in the CLI.
    const jmx = frame.locator('#btn-jmx');
    await jmx.click();
    await expect(jmx).toHaveAttribute('aria-pressed', 'false');
    try {
        await invokeInApp('AddItemButton');
        // Asks the engine directly first, so a failure says whether the app or the panel missed the new element.
        await expect.poll(() => spawnSync(devToolsCliPath(), ['devtools', 'search', 'DynamicItem1', '-a', 'SmokeFixture', '--json'],
            { encoding: 'utf-8', timeout: 60_000 }).stdout ?? '', { message: 'the engine sees DynamicItem1', timeout: 30_000 }).toMatch(/"matchCount":\s*[1-9]/);
        await selectRow(frame, 'DynamicItem1').catch(async (error: Error) => {
            // CI only: say what the panel showed, and whether reading the tree again finds the element.
            const seen = await frame.locator('body').evaluate(() => ({
                rows: document.querySelectorAll('.tree-row').length,
                header: document.getElementById('tree-header')?.textContent,
                filterStatus: document.getElementById('filter-status')?.textContent,
                status: document.getElementById('status')?.textContent,
            }));
            await jmx.click();
            await jmx.click();
            await frame.locator('#filter').fill('DynamicItem1');
            const afterReread = await frame.locator('.tree-row', { hasText: 'DynamicItem1' }).first()
                .waitFor({ timeout: 30_000 }).then(() => true, () => false);
            throw new Error(`${error.message}\nPanel: ${JSON.stringify(seen)}\nFound after re-reading the tree: ${afterReread}`);
        });

        await invokeInApp('RemoveItemButton');
        await expect(frame.locator('.tree-row', { hasText: 'DynamicItem1' })).toHaveCount(0, { timeout: 30_000 });
        await expect(frame.locator('#props-viewport')).toContainText('Select an element', { timeout: 30_000 });
        await expect(frame.locator('#status')).not.toContainText(/not found|handle/i);
    } finally {
        await frame.locator('#filter').fill('');
        await jmx.click();
        await invokeInApp('NavInspect');
    }
});

test('turning Just my XAML back on with a framework element selected leaves one authored tree @winui-app', async () => {
    test.setTimeout(180_000);
    const frame = await devToolsFrame();
    const jmx = frame.locator('#btn-jmx');
    await frame.locator('#filter').fill('');
    const roots = await frame.locator('.tree-row[aria-level="1"]').count();
    await jmx.click();
    await expect(jmx).toHaveAttribute('aria-pressed', 'false');
    try {
        // The study's repro: the window chrome's presenter (themeresources.xbf), with nothing authored above it.
        await selectRow(frame, 'ClientAreaPresenter');
    } finally {
        await jmx.click();
    }
    await expect(jmx).toHaveAttribute('aria-pressed', 'true');
    await expect(frame.locator('#props-viewport')).toContainText('Select an element', { timeout: 30_000 });
    await frame.locator('#filter').fill('#ClientAreaPresenter');
    await expect(frame.locator('#filter-status')).toContainText(/hidden by Just my XAML/, { timeout: 30_000 });
    await expect(frame.locator('.tree-row', { hasText: 'ClientAreaPresenter' })).toHaveCount(0);
    await frame.locator('#filter').fill('');
    await expect(frame.locator('.tree-row[aria-level="1"]')).toHaveCount(roots);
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
    await invokeInApp('NavDynamic');
    await invokeInApp('SecondWindowButton');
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
    await invokeInApp('NavInspect');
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
    await invokeInApp('DevToolsToolbarLayout', 'toggle-on');
    try {
        await expect.poll(() => readLayout().placed, { timeout: 30_000 }).toBe(true);
    } finally {
        await invokeInApp('DevToolsToolbarLayout', 'toggle-off');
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
    await invokeInApp('DevToolsToolbarOpenWindow');
    await expect(tab).toHaveCount(1, { timeout: 60_000 });
    expect(readNativeWindowOpen()).toBe(false);

    // Reopened from the command palette, the panel still takes the toolbar's comments list.
    await closePanel('second close');
    await runCommand(ctx!.page, 'WinApp: Show DevTools Panel');
    const frame = await devToolsFrame();
    await expect(frame.locator('.tree-row').first()).toBeVisible({ timeout: 60_000 });
    await invokeInApp('DevToolsToolbarComments', 'expand');
    await invokeInApp('DevToolsCommentsMenuOpenList');
    await expect(frame.locator('#comments-viewport')).toBeVisible({ timeout: 30_000 });
    expect(readNativeWindowOpen()).toBe(false);
    await frame.locator('#tab-tree').click();
});

// Reload stops the apps the window launched, as closing it does, so no panel is left behind; F5 starts over.
test('after Reload Window the app stops and its panel closes, and F5 brings both back @winui-app', async () => {
    test.setTimeout(420_000);
    await devToolsFrame();
    const launched = await panelProcessId(ctx!.page);
    await runCommand(ctx!.page, 'Developer: Reload Window');
    const tab = ctx!.page.locator('.tabs-container .tab', { hasText: 'WinUI DevTools' });
    await expect.poll(() => isProcessRunning(launched), { timeout: 60_000 }).toBe(false);
    await expect(tab).toHaveCount(0, { timeout: 60_000 });
    await ctx!.page.keyboard.press('F5');
    const frame = await devToolsFrame(240_000);
    await expect(frame.locator('.tree-row').first()).toBeVisible({ timeout: 120_000 });
    expect(readNativeWindowOpen()).toBe(false);
    await expect(tab).toHaveCount(1);
});

// Last: it ends the shared app.
test('closing the app closes its DevTools panel @winui-app', async () => {
    test.setTimeout(90_000);
    await devToolsFrame();
    const tab = ctx!.page.locator('.tabs-container .tab', { hasText: 'WinUI DevTools' });
    await expect(tab).toHaveCount(1);
    process.kill(await panelProcessId(ctx!.page));
    await expect(tab).toHaveCount(0, { timeout: 60_000 });
});
