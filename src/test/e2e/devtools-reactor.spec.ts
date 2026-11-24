/**
 * E2E tests: the DevTools panel against a real Microsoft.UI.Reactor app (test/fixtures/reactor).
 * F5 launches the project with DevTools; values are read back through the CLI, a second client.
 */

import { test, expect } from '@playwright/test';
import { spawnSync } from 'child_process';
import * as path from 'path';
import {
    launchVSCode,
    getWebviewFrameWaitingFor,
    dismissLateStartupDialogs,
    teardown,
    type VSCodeTestContext,
} from './helpers';
import { createDevToolsWorkspace, cliSupportsDevTools } from './devtools-fixture';
import { RUN_EXIT_GRACE_MS } from '../../process-tree';

test.describe.configure({ mode: 'serial' });

const REACTOR_APP_DIR = path.resolve(__dirname, '..', '..', '..', 'test', 'fixtures', 'reactor');
const APP = 'ReactorFixture';

let ctx: VSCodeTestContext | undefined;
let launchFailure: string | undefined;

function cli(args: string[]): string {
    const arch = process.arch === 'arm64' ? 'win-arm64' : 'win-x64';
    const exe = path.resolve(__dirname, '..', '..', '..', 'bin', arch, 'winapp.exe');
    return spawnSync(exe, args, { encoding: 'utf-8', timeout: 60_000 }).stdout ?? '';
}

/** The live Text of the element a Reactor C# variable (or, unnamed, element kind) names, found through the annotated tree. */
function readReactorText(variable: string): string {
    try {
        const tree = JSON.parse(cli(['devtools', 'call', 'VisualTree.enumerate', 'authored:=true', 'annotate:=true', '-a', APP, '--json']));
        const node = (tree.result?.reactor?.nodes ?? []).find((n: { name?: string; element?: string }) => n.name === variable || (!n.name && n.element === variable));
        if (!node) { return ''; }
        return JSON.parse(cli(['devtools', 'get-property', String(node.handle), 'Text', '-a', APP, '--json'])).properties?.[0]?.value ?? '';
    } catch {
        return '';
    }
}

test.beforeAll(async () => {
    test.setTimeout(20 * 60_000);
    if (spawnSync('dotnet', ['--version'], { shell: true }).status !== 0) {
        launchFailure = 'the .NET SDK is not available';
        return;
    }
    if (!cliSupportsDevTools()) {
        launchFailure = 'the winapp CLI in bin/ does not support "run --devtools"';
        return;
    }
    // Built up front so a broken fixture reports the compiler error, not a timeout. No --source: use the machine's feeds.
    const build = spawnSync('dotnet', ['build', '-c', 'Debug'], { cwd: REACTOR_APP_DIR, encoding: 'utf-8', shell: true, timeout: 15 * 60_000 });
    if (build.status !== 0) {
        throw new Error(`Failed to build the Reactor fixture.\n${build.stdout}\n${build.stderr}`);
    }
    const workspace = createDevToolsWorkspace(path.join(REACTOR_APP_DIR, 'ReactorFixture.csproj'), { args: '' });
    ctx = await launchVSCode(workspace, { openManifest: false });
    await ctx.page.keyboard.press('F5');
});

test.afterAll(async () => {
    test.setTimeout(RUN_EXIT_GRACE_MS + 30_000);
    if (!ctx) { return; }
    try {
        await ctx.page.keyboard.press('Shift+F5');
        await ctx.page.waitForTimeout(RUN_EXIT_GRACE_MS + 1_000);
    } catch { /* window may already be gone */ }
    await teardown(ctx);
});

async function devToolsFrame(timeout = 240_000) {
    if (launchFailure) { test.skip(true, `Reactor DevTools E2E skipped: ${launchFailure}`); }
    if (!ctx) { throw new Error('VS Code was not launched'); }
    const frame = await getWebviewFrameWaitingFor(ctx.page, '#tree-viewport', timeout);
    await dismissLateStartupDialogs(ctx.page);
    return frame;
}

type Frame = Awaited<ReturnType<typeof devToolsFrame>>;

async function select(frame: Frame, filter: string, rowText = filter) {
    await frame.locator('#filter').fill(filter);
    const row = frame.locator('.tree-row', { hasText: rowText }).last();
    await expect(row).toBeVisible({ timeout: 30_000 });
    await row.click();
    // The previous element's section stays up until this one's properties arrive; acting on it edits the wrong element.
    await expect(frame.locator('#props-header .props-badge')).toContainText(rowText, { timeout: 30_000 });
}

function componentSection(frame: Frame) {
    return frame.locator('#props-header [aria-label="Reactor component"]');
}

test('the tree shows Reactor components, C# names and call sites @winui-app', async () => {
    test.setTimeout(300_000);
    const frame = await devToolsFrame();
    await expect(frame.locator('.tree-row', { hasText: '<App>' }).first()).toBeVisible({ timeout: 60_000 });
    await frame.locator('#filter').fill('incrementButton');
    const row = frame.locator('.tree-row', { hasText: 'incrementButton' });
    await expect(row).toContainText('App.cs:30');
    await frame.locator('#filter').fill('key=t2');
    await expect(frame.locator('.tree-row', { hasText: 'key=t2' })).toBeVisible();
    await expect(frame.locator('#btn-jmx')).toHaveAttribute('title', 'Just my code');
});

test('a Reactor element links to its C# and shows its component @winui-app', async () => {
    const frame = await devToolsFrame();
    await select(frame, 'incrementButton');
    const header = frame.locator('#props-header');
    await expect(header).toContainText('C# source in', { timeout: 30_000 });
    await expect(header.locator('.prop-source-code')).toContainText('Button("+1", () => setCount(count + 1)).Width(120)');
    const section = componentSection(frame);
    await expect(section).toContainText('Rendered by <Counter>');
    await expect(section).toContainText('defined App.cs:27 (Counter.Render)');
    await expect(section).toContainText('Props (CounterProps)');
    await expect(section).toContainText('OnClick');
});

test('a C#-set property says where it came from @winui-app', async () => {
    const frame = await devToolsFrame();
    await select(frame, 'incrementButton');
    await frame.locator('#prop-filter').fill('Width');
    const row = frame.locator('.prow[data-prop="Width"]');
    if (await row.locator('.pexpand').count() === 0) { await row.locator('.pvalue').click(); }
    await expect(row.locator('.pexpand')).toContainText('DERIVED FROM');
    await expect(row.locator('.pexpand')).toContainText('.Width(120)');
    await expect(row.locator('.pexpand')).toContainText('Reactor reapplies its C# value when <Counter> re-renders');
});

test('a ThemeRef reads as a theme resource @winui-app', async () => {
    const frame = await devToolsFrame();
    await select(frame, 'heading');
    await frame.locator('#prop-filter').fill('Foreground');
    const row = frame.locator('.prow[data-prop="Foreground"]');
    if (await row.locator('.pexpand').count() === 0) { await row.locator('.pvalue').click(); }
    await expect(row.locator('.pexpand')).toContainText('ThemeRef AccentTextFillColorPrimaryBrush');
    await expect(componentSection(frame)).toContainText('Foreground \u2190 ThemeRef AccentTextFillColorPrimaryBrush');
});

test('editing a state hook re-renders the app, and a bad value is explained @winui-app', async () => {
    const frame = await devToolsFrame();
    await select(frame, 'incrementButton');
    const hook = componentSection(frame).getByRole('textbox', { name: 'State [0] count state int' });
    await hook.fill('5');
    await hook.press('Enter');
    await expect.poll(() => readReactorText('countText'), { timeout: 30_000 }).toBe('Clicks: 5');
    await expect(hook).toHaveValue('5', { timeout: 30_000 });

    await hook.fill('abc');
    await hook.press('Enter');
    await expect(componentSection(frame).getByRole('status')).toHaveText("'abc' is not a valid int", { timeout: 30_000 });
    expect(readReactorText('countText')).toBe('Clicks: 5');
});

test('Run invokes a handler in the app @winui-app', async () => {
    const frame = await devToolsFrame();
    await select(frame, 'incrementButton');
    const before = Number(readReactorText('countText').replace(/\D+/g, ''));
    await componentSection(frame).getByRole('button', { name: 'Run OnClick' }).click();
    await expect.poll(() => readReactorText('countText'), { timeout: 30_000 }).toBe(`Clicks: ${before + 1}`);
    await expect(componentSection(frame).getByRole('status')).toHaveCount(0);
});

test('a secret hook is shown redacted and cannot be edited @winui-app', async () => {
    const frame = await devToolsFrame();
    await select(frame, 'PasswordBox');
    const section = componentSection(frame);
    await expect(section).toContainText('<LoginForm>', { timeout: 30_000 });
    await expect(section).toContainText('[1] password state string = <redacted>');
    await expect(section.getByRole('textbox')).toHaveCount(1);
    await expect(section.getByRole('textbox', { name: 'State [0] userName state string' })).toHaveValue('ada');
});

test('a string hook takes text as typed, quotes included @winui-app', async () => {
    const frame = await devToolsFrame();
    await select(frame, 'TextBox');
    const hook = componentSection(frame).getByRole('textbox', { name: 'State [0] userName state string' });
    await hook.fill('say "hi"');
    await hook.press('Enter');
    await expect.poll(() => readReactorText('TextBox'), { timeout: 30_000 }).toBe('say "hi"');
    await expect(componentSection(frame).getByRole('status')).toHaveCount(0);
});