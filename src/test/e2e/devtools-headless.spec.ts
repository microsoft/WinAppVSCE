/**
 * E2E: a `devTools: "headless"` launch draws nothing in the app and opens no panel, as in the CLI.
 * VS Code is still the app's inspector, so the toolbar (once shown) opens the panel, which explains headless.
 */

import { test, expect } from '@playwright/test';
import { spawnSync } from 'child_process';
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
} from './devtools-fixture';
import { RUN_EXIT_GRACE_MS } from '../../process-tree';

test.describe.configure({ mode: 'serial' });

let ctx: VSCodeTestContext | undefined;
let launchFailure: string | undefined;

test.beforeAll(async () => {
    test.setTimeout(20 * 60_000);
    const dotnet = spawnSync('dotnet', ['--version'], { shell: true, encoding: 'utf-8' });
    if (dotnet.status !== 0) { launchFailure = 'the .NET SDK is not available'; return; }
    if (!cliSupportsDevTools()) { launchFailure = 'the winapp CLI in bin/ does not support "run --devtools"'; return; }

    const workspace = createDevToolsWorkspace(ensureFixtureAppBuilt(), { headless: true });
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

function cli(...args: string[]): void {
    const arch = process.arch === 'arm64' ? 'win-arm64' : 'win-x64';
    const exe = path.resolve(__dirname, '..', '..', '..', 'bin', arch, 'winapp.exe');
    const result = spawnSync(exe, [...args, '-a', 'SmokeFixture'], { encoding: 'utf-8', timeout: 60_000 });
    expect(result.status, result.stdout + result.stderr).toBe(0);
}

test('a headless launch opens no panel; opened, it explains what is off until the toolbar is shown @winui-app', async () => {
    test.setTimeout(300_000);
    if (launchFailure) { test.skip(true, `DevTools E2E skipped: ${launchFailure}`); }
    await expect.poll(() => readOverlayState()?.host, { timeout: 240_000 }).toBe('none');
    const tab = ctx!.page.locator('.tabs-container .tab', { hasText: 'WinUI DevTools' });
    await ctx!.page.waitForTimeout(5_000);
    await expect(tab).toHaveCount(0);

    await runCommand(ctx!.page, 'WinApp: Show DevTools Panel');
    const frame = await getWebviewFrameWaitingFor(ctx!.page, '#tree-viewport', 60_000);
    await dismissLateStartupDialogs(ctx!.page);
    const notice = frame.locator('#headless-notice');
    await expect(notice).toBeVisible({ timeout: 30_000 });
    await expect(frame.locator('#btn-pick')).toBeDisabled();

    await notice.locator('#btn-show-toolbar').click();
    await expect.poll(() => readOverlayState()?.toolbarVisible, { timeout: 30_000 }).toBe(true);
    await expect(notice).toBeHidden({ timeout: 30_000 });
    await expect(frame.locator('#btn-pick')).toBeEnabled();
});

test('after a headless launch, the toolbar\'s Open DevTools opens the panel in VS Code @winui-app', async () => {
    test.setTimeout(120_000);
    if (launchFailure) { test.skip(true, `DevTools E2E skipped: ${launchFailure}`); }
    const tab = ctx!.page.locator('.tabs-container .tab', { hasText: 'WinUI DevTools' });
    await tab.hover();
    await tab.locator('.tab-actions .action-label').first().click();
    await expect(tab).toHaveCount(0, { timeout: 30_000 });
    cli('ui', 'invoke', 'DevToolsToolbarOpenWindow');
    await expect(tab).toHaveCount(1, { timeout: 60_000 });
    const result = spawnSync(path.resolve(__dirname, '..', '..', '..', 'bin', process.arch === 'arm64' ? 'win-arm64' : 'win-x64', 'winapp.exe'),
        ['devtools', 'call', 'Window.getState', '-a', 'SmokeFixture', '--json'], { encoding: 'utf-8', timeout: 60_000 });
    expect(JSON.parse(result.stdout).result?.open ?? JSON.parse(result.stdout).open).toBe(false);
});
