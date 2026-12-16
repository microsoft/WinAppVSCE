import * as vscode from 'vscode';
import * as fs from 'fs';
import * as path from 'path';
import { execFile } from 'child_process';
import { BUILD_OUTPUT_EXCLUDE_GLOB } from '../project-detection';
import { getWinappOutputChannel, selectFolder } from '../winapp-host';
import { resolveWindowsPowerShellPath } from '../winapp-cli-utils';
import { commentStoreRoot, DevToolsCli, parseApps } from './devtools-cli';
import { DevToolsPanel } from './devtools-panel';
import { registerTrustedCommand } from '../workspace-trust';
import { existingSourceRoot, matchSourceRoot, sourceRootChoices } from './source-resolver';

/** The running exe's path, which tells apart two projects that build the same exe name. */
function processImagePath(processId: number): Promise<string | undefined> {
    return new Promise(resolve => {
        execFile(resolveWindowsPowerShellPath(process.env.SystemRoot), ['-NoProfile', '-NonInteractive', '-Command',
            `(Get-Process -Id ${Math.trunc(processId)} -ErrorAction Stop).Path`],
        { windowsHide: true, timeout: 10_000 }, (error, stdout) => {
            const text = stdout?.trim();
            resolve(!error && text ? text : undefined);
        });
    });
}

async function chooseSourceRoot(processName?: string, exePath?: string): Promise<string | undefined> {
    const projects = await vscode.workspace.findFiles('**/*.{csproj,vcxproj}', BUILD_OUTPUT_EXCLUDE_GLOB);
    const match = matchSourceRoot(projects.map(uri => uri.fsPath), processName, exePath);
    if (match) { return match; }
    const folders = vscode.workspace.workspaceFolders ?? [];
    if (projects.length === 0 && folders.length === 1) { return folders[0].uri.fsPath; }
    const readProject = (file: string) => { try { return fs.readFileSync(file, 'utf8'); } catch { return undefined; } };
    const items: { label: string; description: string; root: string | undefined }[] = [
        ...sourceRootChoices(projects.map(uri => uri.fsPath),
            folders.map(folder => ({ name: folder.name, path: folder.uri.fsPath })), readProject),
        { label: 'Browse for a project folder...', description: '', root: undefined },
    ];
    const picked = await vscode.window.showQuickPick(items, { placeHolder: 'Select the app project folder (source root)' });
    if (!picked) { return undefined; }
    return picked.root ?? selectFolder('Select the app project folder');
}

const COMMENT_STORE = path.join('.winapp', 'ui-comments.json');
/** Long enough for a reloaded window to hand its restored panels back to this host. */
export const DEAD_TAB_SWEEP_MS = 3_000;
const COMMENT_STORE_GLOB = '**/.winapp/ui-comments.json';
/** Not BUILD_OUTPUT_EXCLUDE_GLOB: that skips .winapp, the folder being searched for. */
const COMMENT_STORE_EXCLUDE = '{**/node_modules/**,**/bin/**,**/obj/**}';

/**
 * Folders with a comments file the CLI would actually use. A workspace inside a repo has its file at the
 * repo root, above the workspace; a file anywhere else is one the CLI ignores, so it is not offered.
 */
async function savedCommentRoots(): Promise<string[]> {
    const stores = await vscode.workspace.findFiles(COMMENT_STORE_GLOB, COMMENT_STORE_EXCLUDE);
    const candidates = [
        ...stores.map(uri => path.dirname(path.dirname(uri.fsPath))),
        ...(vscode.workspace.workspaceFolders ?? []).map(folder => commentStoreRoot(folder.uri.fsPath)),
    ];
    const roots = new Map<string, string>();
    for (const root of candidates) {
        if (commentStoreRoot(root).toLowerCase() !== root.toLowerCase()) { continue; }
        if (fs.existsSync(path.join(root, COMMENT_STORE))) { roots.set(root.toLowerCase(), root); }
    }
    return [...roots.values()];
}

/** Slow CLI work shows a notification so the command does not look like it did nothing. */
function withProgress<T>(title: string, task: () => Promise<T>): Thenable<T> {
    return vscode.window.withProgress({ location: vscode.ProgressLocation.Notification, title: `WinUI DevTools: ${title}` }, task);
}

export function registerDevToolsCommands(context: vscode.ExtensionContext): void {
    // A reloaded window restores only visible panels, so a tab whose app has exited would otherwise linger.
    const sweep = setTimeout(() => { void DevToolsPanel.closeDeadTabs(true).catch(() => undefined); }, DEAD_TAB_SWEEP_MS);
    sweep.unref?.();
    context.subscriptions.push({ dispose: () => clearTimeout(sweep) });
    let devToolsCli: DevToolsCli | undefined;
    const cli = () => devToolsCli ??= new DevToolsCli(context.extensionPath, message => getWinappOutputChannel().appendLine(message));
    const register = (name: string, run: () => Promise<void>) => {
        context.subscriptions.push(registerTrustedCommand(name, async () => {
            try { await run(); }
            catch (error) {
                const message = error instanceof Error ? error.message : String(error);
                getWinappOutputChannel().appendLine(`${name}: ${message}`);
                void vscode.window.showErrorMessage(`WinUI DevTools: ${message}`);
            }
        }));
    };

    register('winapp.attachDevTools', async () => {
        const cwd = vscode.workspace.workspaceFolders?.[0]?.uri.fsPath ?? context.extensionPath;
        const apps = parseApps(await withProgress('Finding running apps\u2026',
            () => cli().run(['devtools', 'list', '--include-available'], cwd)));
        if (!apps.length) {
            void vscode.window.showInformationMessage('No running WinUI apps were found.');
            return;
        }
        const picked = await vscode.window.showQuickPick(apps.map(app => ({
            label: app.windowTitle || app.processName,
            description: `${app.processName} (${app.processId})${app.attached ? ' - DevTools attached' : ''}`,
            app,
        })), { placeHolder: 'Attach WinUI DevTools to a running app' });
        if (!picked) { return; }
        const chosenRoot = await chooseSourceRoot(picked.app.processName, await processImagePath(picked.app.processId));
        if (!chosenRoot) { return; }
        const attachArgs = ['devtools', 'attach', '--pid', String(picked.app.processId)];
        const sourceRoot = await withProgress(`Attaching to ${picked.label}\u2026`, async () => {
            try {
                await cli().run([...attachArgs, '--source-root', chosenRoot, '--overlay'], chosenRoot);
                return chosenRoot;
            } catch (error) {
                // An app launched from another folder keeps that folder; attach to it rather than fail.
                const existing = existingSourceRoot(error instanceof Error ? error.message : String(error));
                if (!existing) { throw error; }
                await cli().run([...attachArgs, '--overlay'], existing);
                return existing;
            }
        });
        await DevToolsPanel.show(picked.app.processId, context.extensionUri, vscode.ViewColumn.Beside, sourceRoot);
    });

    register('winapp.showDevTools', async () => {
        // The app this window is debugging is the one the user means; other apps need a choice.
        const launched = DevToolsPanel.launchedApps();
        if (launched.length === 1) {
            await DevToolsPanel.show(launched[0], context.extensionUri, vscode.ViewColumn.Beside,
                DevToolsPanel.knownSourceRoot(launched[0]));
            return;
        }
        const cwd = vscode.workspace.workspaceFolders?.[0]?.uri.fsPath ?? context.extensionPath;
        const apps = parseApps(await cli().run(['devtools', 'list'], cwd))
            .filter(app => app.attached && (launched.length === 0 || launched.includes(app.processId)));
        if (!apps.length) {
            const attach = 'Attach to Running App';
            const start = 'Start Debugging';
            const choice = await vscode.window.showInformationMessage('No running app has DevTools attached.', start, attach);
            if (choice === attach) { await vscode.commands.executeCommand('winapp.attachDevTools'); }
            if (choice === start) { await vscode.commands.executeCommand('workbench.action.debug.start'); }
            return;
        }
        // An app this window didn't start may be another VS Code window's; opening it there takes over its inspector.
        const ours = (processId: number) => launched.includes(processId) || DevToolsPanel.knownSourceRoot(processId) !== undefined;
        const app = apps.length === 1 && ours(apps[0].processId) ? apps[0] : (await vscode.window.showQuickPick(apps.map(entry => ({
            label: entry.windowTitle || entry.processName,
            description: `${entry.processName} (${entry.processId})`,
            detail: ours(entry.processId) ? undefined : 'Not started from this window: another VS Code window may be showing its DevTools.',
            app: entry,
        })), { placeHolder: 'Show WinUI DevTools for' }))?.app;
        if (!app) { return; }
        const sourceRoot = DevToolsPanel.knownSourceRoot(app.processId)
            ?? await chooseSourceRoot(app.processName, await processImagePath(app.processId));
        if (!sourceRoot) { return; }
        await DevToolsPanel.show(app.processId, context.extensionUri, vscode.ViewColumn.Beside, sourceRoot);
    });

    register('winapp.openDevToolsComments', async () => {
        const roots = await savedCommentRoots();
        if (!roots.length) {
            void vscode.window.showInformationMessage(
                'No saved DevTools comments in this workspace. Add comments from the DevTools panel while your app runs.');
            return;
        }
        const sourceRoot = roots.length === 1 ? roots[0] : (await vscode.window.showQuickPick(
            roots.map(root => ({ label: path.basename(root), description: root, root })),
            { placeHolder: 'Open DevTools comments for' }))?.root;
        if (sourceRoot) { await DevToolsPanel.showComments(context.extensionUri, sourceRoot); }
    });
    register('winapp.devToolsTogglePick', async () => { DevToolsPanel.togglePickInActive(); });
    context.subscriptions.push(vscode.window.registerWebviewPanelSerializer('winapp.devToolsPanel', {
        deserializeWebviewPanel: async (panel, state) => DevToolsPanel.restore(panel, state, context.extensionUri),
    }));
    context.subscriptions.push({ dispose: () => DevToolsPanel.disposeAll() });
}
