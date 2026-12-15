/**
 * E2E: how the panel ends with its app. A crash is reported with the app's exit code, and Restart Extension Host
 * stops the app and closes the old host's dead tab, so the next launch opens a single panel.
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
import { ensureFixtureAppBuilt, createDevToolsWorkspace, cliSupportsDevTools, FIXTURE_APP_DIR } from './devtools-fixture';
import { RUN_EXIT_GRACE_MS } from '../../process-tree';

test.describe.configure({ mode: 'serial' });

let ctx: VSCodeTestContext | undefined;
let launchFailure: string | undefined;

function cliPath(): string {
    return path.resolve(__dirname, '..', '..', '..', 'bin', process.arch === 'arm64' ? 'win-arm64' : 'win-x64', 'winapp.exe');
}

function fixtureProcessId(): number | undefined {
    const result = spawnSync(cliPath(), ['devtools', 'list', '--include-available', '--json'], { encoding: 'utf-8', timeout: 60_000 });
    const apps = (JSON.parse(result.stdout || '{}').apps ?? []) as { processId?: number; processName?: string }[];
    return apps.find(app => app.processName === 'SmokeFixture')?.processId;
}

/** Ends the app the way a XAML crash does: exit code 0xC000027B. */
function crashFixture(processId: number): void {
    const script = 'Add-Type -Namespace E2E -Name K -MemberDefinition \'[DllImport("kernel32.dll")] public static extern System.IntPtr OpenProcess(int a, bool b, int p); '
        + '[DllImport("kernel32.dll")] public static extern bool TerminateProcess(System.IntPtr h, uint c);\'; '
        + `[E2E.K]::TerminateProcess([E2E.K]::OpenProcess(1, $false, ${processId}), [uint32]3221226107) | Out-Null`;
    const result = spawnSync('powershell', ['-NoProfile', '-Command', script], { encoding: 'utf-8', timeout: 60_000 });
    expect(result.status, result.stderr).toBe(0);
}

const devToolsTab = () => ctx!.page.locator('.tabs-container .tab', { hasText: 'WinUI DevTools' });

async function launchAndWaitForPanel(): Promise<void> {
    await ctx!.page.keyboard.press('F5');
    const frame = await getWebviewFrameWaitingFor(ctx!.page, '#tree-viewport', 240_000);
    await dismissLateStartupDialogs(ctx!.page);
    await expect(frame.locator('.tree-row').first()).toBeVisible({ timeout: 120_000 });
}

test.beforeAll(async () => {
    test.setTimeout(20 * 60_000);
    const dotnet = spawnSync('dotnet', ['--version'], { shell: true, encoding: 'utf-8' });
    if (dotnet.status !== 0) { launchFailure = 'the .NET SDK is not available'; return; }
    if (!cliSupportsDevTools()) { launchFailure = 'the winapp CLI in bin/ does not support "run --devtools"'; return; }
    ensureFixtureAppBuilt();
    // A run left behind by the restarted extension host would unregister the app (and end it) when it exits.
    const workspace = createDevToolsWorkspace(path.join(FIXTURE_APP_DIR, 'SmokeFixture.csproj'), { unregisterOnExit: false });
    ctx = await launchVSCode(workspace, { openManifest: false });
});

test.afterAll(async () => {
    test.setTimeout(RUN_EXIT_GRACE_MS + 30_000);
    if (!ctx) { return; }
    const running = fixtureProcessId();
    if (running) { try { process.kill(running); } catch { /* already gone */ } }
    await ctx.page.waitForTimeout(RUN_EXIT_GRACE_MS + 1_000);
    await teardown(ctx);
});

test('when the app crashes, VS Code says so with its exit code @winui-app', async () => {
    test.setTimeout(400_000);
    if (launchFailure) { test.skip(true, `DevTools E2E skipped: ${launchFailure}`); }
    await launchAndWaitForPanel();
    crashFixture(fixtureProcessId()!);
    await expect(devToolsTab()).toHaveCount(0, { timeout: 60_000 });
    await expect(ctx!.page.locator('.notification-toast', { hasText: 'The app exited unexpectedly (exit code 0xC000027B)' }))
        .toBeVisible({ timeout: 30_000 });
});

test('after Restart Extension Host the app stops with it, its dead tab closes, and F5 opens one panel @winui-app', async () => {
    test.setTimeout(500_000);
    if (launchFailure) { test.skip(true, `DevTools E2E skipped: ${launchFailure}`); }
    await launchAndWaitForPanel();
    await runCommand(ctx!.page, 'Developer: Restart Extension Host');
    const confirm = ctx!.page.locator('.monaco-dialog-box').getByRole('button', { name: 'Restart Anyway' });
    if (await confirm.isVisible({ timeout: 5_000 }).catch(() => false)) { await confirm.click(); }
    // Apps the window launched end with its extension host, as a debugged app ends with its session.
    await expect.poll(() => fixtureProcessId(), { timeout: 60_000 }).toBeUndefined();
    await expect(devToolsTab(), 'no dead tab is left behind').toHaveCount(0, { timeout: 60_000 });
    await ctx!.page.keyboard.press('F5');
    await expect(async () => {
        const frame = await getWebviewFrameWaitingFor(ctx!.page, '#tree-viewport', 60_000);
        await expect(frame.locator('.tree-row').first()).toBeVisible({ timeout: 60_000 });
    }).toPass({ timeout: 400_000 });
    await expect(devToolsTab()).toHaveCount(1);
});
