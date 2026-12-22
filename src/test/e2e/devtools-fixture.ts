/**
 * Build + workspace helpers for the DevTools E2E spec. The panel needs a real debug launch, so this builds
 * the shared WinUI fixture in `test/fixtures/xaml/fixture` and launches it with `--devtools-page`. The
 * launch uses `noDebug`, so no language-debugger extension (C# Dev Kit) is needed on a clean machine.
 */

import { spawnSync } from 'child_process';
import type { Page } from '@playwright/test';
import * as fs from 'fs';
import * as os from 'os';
import * as path from 'path';

/** Source directory of the committed WinUI fixture app. */
export const FIXTURE_APP_DIR = path.resolve(__dirname, '..', '..', '..', 'test', 'fixtures', 'xaml', 'fixture');

const FIXTURE_EXE = 'SmokeFixture.exe';
const FIXTURE_RID = process.arch === 'arm64' ? 'win-arm64' : 'win-x64';

/** Repository root, three levels up from src/test/e2e. */
const REPO_ROOT = path.resolve(__dirname, '..', '..', '..');

/**
 * Whether the bin/ CLI supports `winapp run --devtools <mode>`, so specs skip cleanly on a CLI without
 * DevTools. The mode is required: earlier builds took a bare `--devtools` flag we no longer support, and
 * matching it would let such a build start the suite and then fail at launch.
 */
/** Path to the winapp CLI staged in bin/ for this machine's architecture. */
function cliPath(): string {
    const arch = process.arch === 'arm64' ? 'win-arm64' : 'win-x64';
    return path.join(REPO_ROOT, 'bin', arch, 'winapp.exe');
}

export function cliSupportsDevTools(): boolean {
    const cli = cliPath();
    if (!fs.existsSync(cli)) {
        return false;
    }

    const help = spawnSync(cli, ['run', '--help'], {
        encoding: 'utf-8',
        timeout: 60_000,
    });
    return /--devtools\s*<[^>]*\bon\b[^>]*>/.test(help.stdout ?? '');
}

/** The overlay state the engine reports, as returned by `Overlay.getState`. */
export interface OverlayState {
    toolbarVisible: boolean;
    highlightHandle: string;
    layoutAdornersOn: boolean;
    revision: number;
    /** "none" until the in-app overlay is built (a headless app, until its toolbar is shown). */
    host?: string;
}

/**
 * Asks the fixture app's DevTools engine for the overlay state via the CLI, an independent client, since
 * the panel is what is under test. Returns undefined when the app is not running or the call fails, so
 * callers can poll rather than crash on a race with app startup.
 */
export function readOverlayState(): OverlayState | undefined {
    const result = spawnSync(
        cliPath(),
        ['devtools', 'call', 'Overlay.getState', '-a', path.parse(FIXTURE_EXE).name, '--json'],
        { encoding: 'utf-8', timeout: 60_000 },
    );

    if (result.status !== 0 || !result.stdout) {
        return undefined;
    }

    try {
        // The CLI wraps protocol results in its own envelope on some commands,
        // so accept either the bare result or a { result: ... } wrapper.
        const parsed = JSON.parse(result.stdout) as Record<string, unknown>;
        const state = (parsed.result ?? parsed) as Partial<OverlayState>;
        return typeof state.toolbarVisible === 'boolean' ? (state as OverlayState) : undefined;
    } catch {
        return undefined;
    }
}

/**
 * Locates the fixture's build output directory by searching for the executable, since the target
 * framework and runtime identifier are machine-dependent.
 */
function findBuildOutput(): string | undefined {
    const binDir = path.join(FIXTURE_APP_DIR, 'bin');
    if (!fs.existsSync(binDir)) {
        return undefined;
    }

    const stack = [binDir];
    while (stack.length > 0) {
        const dir = stack.pop()!;
        let entries: fs.Dirent[];
        try {
            entries = fs.readdirSync(dir, { withFileTypes: true });
        } catch {
            continue;
        }
        for (const entry of entries) {
            // Only this machine's RID: the extension's CLI cannot inject into another architecture's build.
            if (entry.isFile() && entry.name === FIXTURE_EXE && path.basename(dir) === FIXTURE_RID) {
                return dir;
            }
            // AppX is the CLI's staged copy of the build output, not the output itself.
            if (entry.isDirectory() && entry.name !== 'AppX') {
                stack.push(path.join(dir, entry.name));
            }
        }
    }
    return undefined;
}

/**
 * Builds the fixture app unless already built and returns its binaries folder (the launch config's
 * `inputFolder`). Throws with the build output on failure so a broken fixture reports the compiler error.
 */
export function ensureFixtureAppBuilt(): string {
    const existing = findBuildOutput();
    if (existing) {
        return existing;
    }

    // No --source / --registry: the machine's configured feeds must be used.
    const result = spawnSync('dotnet', ['build', '-c', 'Debug', '-r', FIXTURE_RID], {
        cwd: FIXTURE_APP_DIR,
        encoding: 'utf-8',
        shell: true,
        timeout: 15 * 60_000,
    });

    if (result.status !== 0) {
        throw new Error(
            `Failed to build the DevTools fixture app.\n` +
            `stdout:\n${result.stdout ?? ''}\nstderr:\n${result.stderr ?? ''}`,
        );
    }

    const built = findBuildOutput();
    if (!built) {
        throw new Error(
            `The fixture app built but ${FIXTURE_EXE} was not found under bin.`,
        );
    }
    return built;
}

/**
 * Creates a throwaway workspace whose launch.json points at the built fixture. It is not the fixture
 * directory, since writing .vscode/launch.json there would dirty the repo; `input` is absolute.
 */
export function createDevToolsWorkspace(input: string, options: { headless?: boolean; args?: string; unregisterOnExit?: boolean } = {}): string {
    const tmpDir = fs.mkdtempSync(path.join(os.tmpdir(), 'devtools-e2e-'));
    const vscodeDir = path.join(tmpDir, '.vscode');
    fs.mkdirSync(vscodeDir, { recursive: true });

    fs.writeFileSync(
        path.join(vscodeDir, 'launch.json'),
        JSON.stringify({
            version: '0.2.0',
            configurations: [
                {
                    type: 'winapp',
                    request: 'launch',
                    name: 'DevTools E2E',
                    input,
                    // Skips the debugger-extension requirement entirely, so this
                    // spec does not depend on C# Dev Kit being installed.
                    noDebug: true,
                    devTools: options.headless ? 'headless' : 'on',
                    args: options.args ?? '--devtools-page',
                    unregisterOnExit: options.unregisterOnExit ?? true,
                },
            ],
        }, null, 2),
    );

    return tmpDir;
}

/** The PID of the app this test launched, from its panel's tab title, so cleanup never stops another SmokeFixture. */
export async function panelProcessId(page: Page): Promise<number> {
    const label = await page.locator('.tabs-container .tab', { hasText: 'WinUI DevTools' }).first().textContent({ timeout: 60_000 }) ?? '';
    const processId = Number(/\(PID (\d+)\)/.exec(label)?.[1]);
    if (!(processId > 0)) { throw new Error(`The DevTools tab title names no PID: "${label}"`); }
    return processId;
}

export function isProcessRunning(processId: number): boolean {
    try { process.kill(processId, 0); return true; } catch (err) { return (err as NodeJS.ErrnoException).code === 'EPERM'; }
}

/**
 * Drives the fixture app, including its DevTools toolbar, through UI Automation as a user clicking would.
 * Tries every app window, and opens the toolbar when it is collapsed, as it is on a machine that never pinned it.
 */
export async function invokeInApp(automationId: string, action?: string, timeoutMs = 30_000): Promise<void> {
    const ui = (...args: string[]) => spawnSync(cliPath(), ['ui', ...args], { encoding: 'utf-8', timeout: 60_000 });
    const toolbarControl = automationId.startsWith('DevTools') && automationId !== 'DevToolsToolbarExpand';
    const deadline = Date.now() + timeoutMs;
    let last = '';
    let windows: { hwnd: number }[] = [];
    let attempt = 0;
    do {
        try { windows = JSON.parse(ui('list-windows', '-a', 'SmokeFixture', '--json').stdout || '[]'); } catch { windows = []; }
        for (const { hwnd } of windows) {
            if (attempt > 0) { ui('focus', '-w', String(hwnd)); }
            const invoke = () => ui('invoke', automationId, '-w', String(hwnd), ...(action ? ['--action', action] : []));
            let result = invoke();
            // Opened through UI Automation, the toolbar stays open for the commands after it (winappCli#1477).
            if (result.status !== 0 && toolbarControl && ui('invoke', 'DevToolsToolbarExpand', '-w', String(hwnd)).status === 0) {
                result = invoke();
            }
            if (result.status === 0) { return; }
            last = (result.stdout ?? '') + (result.stderr ?? '');
        }
        attempt++;
        await new Promise(resolve => setTimeout(resolve, 1_000));
    } while (Date.now() < deadline);
    // A plain inspect leaves the DevTools toolbar out on purpose; DevToolsOverlay lists it.
    const toolbars = windows.map(({ hwnd }) => ui('inspect', 'DevToolsOverlay', '-w', String(hwnd), '-i').stdout.trim());
    throw new Error(`ui invoke ${automationId} failed in every SmokeFixture window: ${last}\nOverlay state: ${JSON.stringify(readOverlayState())}`
        + `\nWindows: ${JSON.stringify(windows)}\n${toolbars.join('\n---\n')}`);
}

/** Removes the fixture's development registration, which a run with unregister-on-exit off leaves behind. */
export function unregisterFixture(): void {
    spawnSync(cliPath(), ['unregister', path.join(FIXTURE_APP_DIR, 'SmokeFixture.csproj')], { encoding: 'utf-8', timeout: 120_000 });
}
