/**
 * Hosts the WinUI DevTools webview and bridges it to a running app's engine. Every protocol call is
 * made here, not in the webview, so the owner token and the pipe stay in the extension host.
 */

import * as vscode from 'vscode';
import * as crypto from 'crypto';
import * as path from 'path';
import { execFile } from 'child_process';
import { DevToolsClient, DevToolsError } from './devtools-client';
import { getDevToolsWebviewContent } from './webview-content';
import {
    ExtensionToWebviewMessage,
    PropertiesPayload,
    SourceLocation,
    WebviewToExtensionMessage,
} from './devtools-types';
import {
    normalizeEnumerateResult,
    InspectorOpenRequestedEvent,
    PropertyGetResult,
    SelectionEvent,
    VisualNode,
    SourceResult,
    VisualTreeEnumerateResult,
    EditResult,
    EditUndoStep,
    UNDO_METHODS,
    ReferencesResult,
    ResourceListResult,
    BindingPathCheck,
    ReactorComponentResult,
    ReactorElementResult,
    ReactorWriteResult,
} from './protocol';
import { copySourcePath, openSourceLocation, revealSourceLocation, trustedLocalFile } from './source-navigation';
import { authoredUnavailableNote, enclosingDataTemplate, sourceCandidates } from './source-resolver';
import { BUILD_OUTPUT_EXCLUDE_GLOB } from '../project-detection';
import { annotateReactorTree, mergeReactorFacts, reactorAnnotationsOf, reactorComponentView, reactorEditProblem } from './reactor';
import { brokenBindings, diagnoseBinding, resolveResource, restoreBinding } from './binding-handlers';
import { highlightTarget, NO_HIGHLIGHT } from './overlay';
import { commentStoreRoot, DevToolsCli } from './devtools-cli';
import { PanelComments } from './panel-comments';
import { findTreeNode, replaceSubtree, subtreeRoot } from './tree-model';

/**
 * Depth requested from `VisualTree.enumerate`. The subtree comes back in one response, so this is
 * bounded to keep payloads small on large apps; deeper levels load when a node is expanded.
 */
const DEFAULT_TREE_DEPTH = 12;
/** A pick tries again on a newer tree this many times, so a page that keeps changing can't loop it forever. */
const MAX_REVEAL_ATTEMPTS = 3;

/** Coalescing window for `VisualTree.changed`, which can fire per-element. */
const TREE_REFRESH_DEBOUNCE_MS = 300;
/** A burst of Reactor renders reloads the Component section once. */
const REACTOR_REFRESH_DEBOUNCE_MS = 250;

/** Tree captions are live text with no change event, so the webview re-reads them this often. */
const CAPTION_POLL_MS = 3000;
/** Bound properties checked per element for the collapsed-row "broken" marker. */
const MAX_HEALTH_CHECKS = 12;

/** The engine only emits `Property.changed` for DevTools writes, so app-driven changes are polled. */
const PROPERTY_POLL_MS = 1000;

/** The engine's message without a trailing "(FormatException: ...)", which repeats it in .NET terms. */
export function withoutException(message: string): string {
    return message.replace(/\s*\((?:[\w.]*Exception)(?::[^)]*)?\)/g, '');
}

/** The engine's count of the whole tree being shown: authored elements, or every element. */
export function treeTotal(result: VisualTreeEnumerateResult | undefined, authored: boolean): number | undefined {
    if (!result || Array.isArray(result)) { return undefined; }
    const total = authored ? result.authoredNodes : result.censusNodes;
    return typeof total === 'number' && total > 0 ? total : undefined;
}
/** Webview messages that change the running app; the last one is named if the app then crashes. */
const LIVE_EDITS = new Set(['setProperty', 'clearProperty', 'assignResource', 'installBinding', 'writeSource']);

/** Engine error code for a handle that no longer resolves (token `not-found`). */
const ENGINE_NOT_FOUND = -32009;
/** The handle's slot now holds another element (a page navigated); for the panel, the element is gone. */
const ENGINE_STALE_HANDLE = -32001;
const ENGINE_INTERNAL = -32603;

/** A frozen UI thread, as at a breakpoint: the engine says "ui-thread", or its wait for the thread timed out. */
function isPausedApp(err: unknown): boolean {
    if (!(err instanceof DevToolsError) || err.code !== ENGINE_INTERNAL) { return false; }
    return err.message === 'ui-thread' || (err.data as { hresult?: string } | undefined)?.hresult?.toLowerCase() === '0x80070102';
}

const PAUSED_NOTICE = 'The app is paused in the debugger, or its UI thread is busy. The properties come back when it continues.';
/** An edit that reached the panel while the debugger holds the app; the engine could not apply it. */
const PAUSED_EDIT = 'The app is paused in the debugger, so nothing was changed. Continue it, then try again.';
/** Messages that change the app, refused while it is paused rather than left to time out. */
const PAUSE_BLOCKED = new Set([...LIVE_EDITS, 'undoEdit', 'restoreBinding', 'setReactorState', 'runReactorHandler']);

/** The part of a debugger pause from `from` to `to` that came after the edit and before its app's pipe dropped. */
function pausedDuring(edit: { at: number; droppedAt?: number }, from: number, to: number): number {
    return Math.max(0, Math.min(to, edit.droppedAt ?? to) - Math.max(from, edit.at));
}

interface StandbyInspector { client: DevToolsClient }

/** Brings VS Code's own window forward; reveal alone only switches tabs inside it. */
function focusVsCodeWindow(): void {
    void vscode.commands.executeCommand('workbench.action.focusWindow').then(undefined, () => undefined);
}

/** Beside would leave an empty editor group when no editor is open, so the panel takes the active one then. */
function besideCode(viewColumn: vscode.ViewColumn): vscode.ViewColumn {
    const empty = viewColumn === vscode.ViewColumn.Beside && vscode.window.tabGroups?.activeTabGroup?.tabs.length === 0;
    return empty ? vscode.ViewColumn.Active : viewColumn;
}

/** The app's exe name for the tab title; tasklist answers without starting PowerShell. */
function appProcessName(processId: number): Promise<string | undefined> {
    const tasklist = path.join(process.env.SystemRoot ?? 'C:\\Windows', 'System32', 'tasklist.exe');
    return new Promise(resolve => execFile(tasklist, ['/FI', `PID eq ${Math.trunc(processId)}`, '/FO', 'CSV', '/NH'],
        { windowsHide: true, timeout: 10_000 }, (error, stdout) => {
            const match = error ? null : /^"([^"]+?)(?:\.exe)?","(\d+)"/im.exec(stdout ?? '');
            resolve(match && Number(match[2]) === processId ? match[1] : undefined);
        }));
}

/** Names the app as the native window does ("PID 3276"), so two panels can be told apart. */
function panelTitle(processId: number, name?: string): string {
    return `WinUI DevTools \u00B7 ${name ? name + ' ' : ''}(PID ${processId})`;
}

/** A refused write, in words: no HRESULT, and a conversion failure says what was wrong with the value. */
export function writeFailure(detail: string, value: string, name: string, writeType: string): string {
    if (/conversion .*failed/i.test(detail)) {
        return `"${value}" is not a valid ${writeType.split('.').pop()} for ${name}.`;
    }
    return detail.replace(/\s*\(0x[0-9a-f]{8}\)/gi, '').trim() || `${name} could not be changed.`;
}

const NOT_IN_TREE_NOTICE = 'The selected element has no row in this tree: it is in a popup, or Just my XAML hides it. '
    + 'Its properties are shown.';

/** "Button #SubmitButton" from what the engine reported; never the raw handle. */
function elementLabel(type: string | undefined, name: string | undefined): string | undefined {
    const short = type ? type.split('.').pop() : undefined;
    return short ? short + (name ? ' #' + name : '') : name ? '#' + name : undefined;
}

function isRunning(processId: number): boolean {
    try { process.kill(processId, 0); return true; } catch (err) { return (err as NodeJS.ErrnoException).code === 'EPERM'; }
}

function isNotFound(err: unknown): boolean {
    return err instanceof DevToolsError && (err.code === ENGINE_NOT_FOUND || err.code === ENGINE_STALE_HANDLE);
}

/**
 * Shapes of the parity-domain results we consume. These mirror the bundled
 * schema's `$defs`; only the fields the panel renders are declared.
 */
interface VisualTreePreviewResult {
    previews?: {
        handle: string;
        preview: string;
        automationId?: string;
        file?: string;
        line?: number;
    }[];
}

/**
 * The engine's cap on one `VisualTree.getPreviews` call. Asking for more is a
 * protocol error rather than a truncated answer, so the panel chunks instead.
 */
const PREVIEW_BATCH = 256;

interface SurfaceListResult {
    surfaces?: { name: string; window?: string; active?: boolean }[];
}

interface OverlayStateEvent {
    toolbarVisible?: boolean;
    /** "none" until the in-app overlay is built: a headless app, until its toolbar is shown. */
    host?: string;
    toolbarOwner?: string;
    origin?: string | null;
}

/** Explains a raw-tree fallback; shown instead of an empty tree. */
const RAW_TREE_NOTICE = 'This app has no XAML source information (DevTools was not on when it started), '
    + 'so Just my XAML has nothing to match. Showing the full visual tree.';
/** The app has source information, but this window's content was made in code (a second window, say). */
const CODE_WINDOW_NOTICE = 'Nothing in this window comes from your XAML (its content was made in code), '
    + 'so Just my XAML has nothing to match. Showing the full visual tree.';

/** The nodes from a root down to the element, or undefined when it isn't in the tree. */
function pathTo(nodes: VisualNode[] | undefined, handle: string): VisualNode[] | undefined {
    for (const node of nodes ?? []) {
        if (node.handle === handle) { return [node]; }
        const below = pathTo(node.children, handle);
        if (below) { return [node, ...below]; }
    }
    return undefined;
}

/** Whether any element in the tree carries a XAML source, which shows the app's build and launch report one. */
function treeReportsSource(nodes: VisualNode[] | undefined): boolean {
    return (nodes ?? []).some(node => !!node.file || treeReportsSource(node.children));
}

/** Engine events name their cause by connection id; older builds used the owner token. */
function isOwnOrigin(client: DevToolsClient, origin: string | null | undefined): boolean {
    return !!origin && (origin === client.info?.connectionId || origin === client.ownerToken);
}

/** How the app's toolbar names this inspector. */
const INSPECTOR_NAME = 'Visual Studio Code';

export class DevToolsPanel {
    private static readonly viewType = 'winapp.devToolsPanel';

    /** Panels keyed by process id so a second launch reuses nothing stale. */
    private static readonly open = new Map<number, DevToolsPanel>();
    private static readonly commentPanels = new Map<string, DevToolsPanel>();
    /** Source roots of apps a panel was opened for, so a closed panel reopens on the same project. */
    private static readonly sourceRoots = new Map<number, string>();
    private static readonly lastEdits = new Map<number, { name: string; at: number; droppedAt?: number; pausedMs: number }>();
    /** Debug sessions holding each app stopped, and since when; paused time is not time the app ran. */
    private static readonly debuggerPauses = new Map<number, { sessions: Set<string>; since: number }>();
    /** Apps this window launched with DevTools, so Show DevTools Panel needs no picker. */
    private static readonly launched = new Set<number>();
    /** Connections kept after the user closed a panel, so the app's Open in DevTools still reaches VS Code. */
    private static readonly standby = new Map<number, StandbyInspector>();

    private readonly disposables: vscode.Disposable[] = [];
    private client: DevToolsClient | undefined;
    private refreshTimer: NodeJS.Timeout | undefined;
    private authoredOnly = true;
    private fullTree = false;
    private selectedHandle: string | undefined;
    private focusTracking = false;
    /** The element whose Size & spacing section is open; its numbers are polled. */
    private layoutHandle: string | undefined;
    private disposed = false;
    private propertyPoll: NodeJS.Timeout | undefined;
    private propertyPollBusy = false;
    private lastPropsKey: string | undefined;
    private lastTree: VisualNode[] = [];
    private readonly cli: DevToolsCli;
    private connected = false;
    private connecting = false;
    /** A standby connection handed over when the panel reopens; it is already the app's inspector. */
    private adoptedClient: DevToolsClient | undefined;
    /** The app's Open in DevTools request that reopened this panel, applied once connected. */
    private pendingOpen: InspectorOpenRequestedEvent | undefined;
    private treeRevision = 0;
    private readonly expanding = new Set<string>();
    private readonly bindingInspections = new Map<string, Promise<ExtensionToWebviewMessage>>();
    /** The engine's undo steps back to each edited property's original value, keyed like bindingInspections. */
    private readonly editUndo = new Map<string, EditUndoStep[]>();
    /** True while the authored tree is empty and the raw tree is shown in its place. */
    private rawFallback = false;
    private rawTreeNotice = RAW_TREE_NOTICE;
    /** The full tree, read to find the element from the app's XAML above a focused template part. */
    private fullTreeForFocus: { revision: number; nodes: VisualNode[]; authored: Set<string> } | undefined;
    /** Template notes by handle and declaration; a new tree may reuse a handle, so it clears them. */
    private readonly templateNotes = new Map<string, string | undefined>();
    /** The whole tree's size as the engine counts it, so the header doesn't change as rows load. */
    private treeTotal: number | undefined;
    private focusGeneration = 0;
    /** Whether the app uses Microsoft.UI.Reactor; unknown until the first tree read. */
    private reactorPresent: boolean | undefined;
    private reactorRefreshTimer: NodeJS.Timeout | undefined;
    /** Headless: nothing is drawn in the app, so Pick and the in-app boxes are off until the toolbar is shown. */
    private headless = false;
    private captionPoll: NodeJS.Timeout | undefined;
    private readonly windowTitles = new Map<string, string>();
    private lastSurfacesJson = '';
    private readingSurfaces = false;
    /** A window change reported mid-read; the read in flight may predate it. */
    private surfacesStale = false;
    private readonly comments: PanelComments;
    private lastLayoutJson = '';
    private bindingHealthKey = '';
    /** With more than one window, the HWND whose tree is shown; the engine otherwise lists every window. */
    private activeWindow: string | undefined;
    /** Counts debugger stops and resumes, so a read that spans one is not shown. */
    private debugEpoch = 0;
    /** Just my XAML was turned on and no tree refresh has handled a selection it hides yet. */
    private hidingRaw = false;

    /** Shared across panels so protocol noise lands in one place. */
    private static output: vscode.OutputChannel | undefined;

    private log(message: string): void {
        DevToolsPanel.logFor(this.processId, message);
    }

    private static logFor(processId: number | undefined, message: string): void {
        if (!DevToolsPanel.output) {
            DevToolsPanel.output = vscode.window.createOutputChannel('WinUI DevTools');
        }
        DevToolsPanel.output.appendLine(`[${new Date().toISOString()}] pid ${processId}: ${message}`);
    }

    private constructor(
        private readonly panel: vscode.WebviewPanel,
        private processId: number | undefined,
        private readonly extensionUri: vscode.Uri,
        private sourceRoot: string,
    ) {
        this.cli = new DevToolsCli(extensionUri.fsPath, message => this.log(message));
        this.comments = new PanelComments({
            cli: this.cli,
            sourceRoot: () => this.sourceRoot,
            processId: () => this.processId,
            client: () => this.client,
            connected: () => this.connected,
            disposed: () => this.disposed,
            post: message => this.post(message),
            log: message => this.log(message),
            reportError: error => this.reportError(error),
            confirm: async (message, action) =>
                await vscode.window.showWarningMessage(message, { modal: true }, action) === action,
        });
        this.panel.webview.html = getDevToolsWebviewContent(
            this.panel.webview,
            crypto.randomBytes(16).toString('hex'),
        );

        this.panel.onDidDispose(() => this.dispose(true), null, this.disposables);
        this.panel.webview.onDidReceiveMessage(
            (message: WebviewToExtensionMessage) => void this.handleMessage(message),
            null,
            this.disposables,
        );
        // Editing XAML moves declarations, so comment lines are re-resolved on the next read.
        vscode.workspace.onDidSaveTextDocument(document => {
            if (/\.xaml$/i.test(document.fileName)) { this.comments.sourceSaved(); }
        }, null, this.disposables);
        // A store fixed or changed outside the panel (an editor, git) is re-read.
        const store = vscode.workspace.createFileSystemWatcher(
            new vscode.RelativePattern(vscode.Uri.file(commentStoreRoot(sourceRoot)), '.winapp/ui-comments.json'));
        const reread = () => { if (this.comments.visible) { this.comments.refreshQuietly(); } };
        this.disposables.push(store, store.onDidChange(reread), store.onDidCreate(reread), store.onDidDelete(reread));
    }

    /**
     * Opens (or focuses) the DevTools panel for a process and connects to it.
     *
     * Connection failures surface inside the panel rather than as a modal, so a
     * DevTools problem never blocks the debug session that triggered it.
     */
    static async show(
        processId: number,
        extensionUri: vscode.Uri,
        viewColumn: vscode.ViewColumn = vscode.ViewColumn.Beside,
        sourceRoot = vscode.workspace.workspaceFolders?.[0]?.uri.fsPath ?? extensionUri.fsPath,
        request?: InspectorOpenRequestedEvent,
    ): Promise<DevToolsPanel> {
        // Before the lookup: no await may sit between finding no panel and registering the new one.
        await DevToolsPanel.closeDeadTabs();
        const existing = DevToolsPanel.open.get(processId);
        if (existing && !existing.disposed) {
            // Reveal it where the user put it; a column here would move it into that editor group.
            existing.panel.reveal(undefined, false);
            if (request) { existing.applyOpenRequest(request); }
            return existing;
        }
        DevToolsPanel.sourceRoots.set(processId, sourceRoot);
        const standby = DevToolsPanel.standby.get(processId);
        DevToolsPanel.standby.delete(processId);
        standby?.client.removeAllListeners();

        // One panel per project: a comments-only panel for it becomes this app's panel.
        const key = DevToolsPanel.storeKey(sourceRoot);
        const idle = DevToolsPanel.commentPanels.get(key);
        if (idle && !idle.disposed) {
            DevToolsPanel.commentPanels.delete(key);
            idle.processId = processId;
            // Same comments file; source links now search the launched project.
            idle.sourceRoot = sourceRoot;
            idle.adoptedClient = standby?.client;
            idle.pendingOpen = request;
            DevToolsPanel.open.set(processId, idle);
            idle.panel.reveal(undefined, true);
            idle.post({ type: 'identity', processId, sourceRoot });
            idle.post({ type: 'showInspect' });
            void idle.connect();
            return idle;
        }

        const panel = vscode.window.createWebviewPanel(
            DevToolsPanel.viewType,
            'WinUI DevTools',
            { viewColumn: besideCode(viewColumn), preserveFocus: true },
            {
                enableScripts: true,
                retainContextWhenHidden: true,
                localResourceRoots: [vscode.Uri.joinPath(extensionUri, 'images')],
            },
        );

        const instance = new DevToolsPanel(panel, processId, extensionUri, sourceRoot);
        instance.adoptedClient = standby?.client;
        instance.pendingOpen = request;
        DevToolsPanel.open.set(processId, instance);
        return instance;
    }

    /** Reload Window: reconnects a restored panel to its app if it still runs; a closed app's panel goes. */
    static restore(panel: vscode.WebviewPanel, state: unknown, extensionUri: vscode.Uri): void {
        const identity = (state as { identity?: { processId?: unknown; sourceRoot?: unknown } } | undefined)?.identity;
        const sourceRoot = typeof identity?.sourceRoot === 'string' ? identity.sourceRoot : undefined;
        const processId = typeof identity?.processId === 'number' ? identity.processId : undefined;
        // Restricted Mode: a restored panel would reconnect and run the CLI, which the commands are blocked from.
        if (!vscode.workspace.isTrusted || !sourceRoot || (processId !== undefined && !isRunning(processId))) {
            panel.dispose();
            return;
        }
        panel.webview.options = { enableScripts: true, localResourceRoots: [vscode.Uri.joinPath(extensionUri, 'images')] };
        const instance = new DevToolsPanel(panel, processId, extensionUri, sourceRoot);
        if (processId === undefined) {
            DevToolsPanel.commentPanels.set(DevToolsPanel.storeKey(sourceRoot), instance);
        } else {
            DevToolsPanel.open.set(processId, instance);
            DevToolsPanel.sourceRoots.set(processId, sourceRoot);
        }
    }

    /** Records an app this window launched with DevTools, until closeFor. */
    static trackLaunch(processId: number): void {
        DevToolsPanel.launched.add(processId);
    }

    static launchedApps(): number[] {
        return [...DevToolsPanel.launched];
    }

    /** Keeps the closed panel's connection registered as the app's inspector, and reopens on its request. */
    private static standBy(
        processId: number, client: DevToolsClient, sourceRoot: string, extensionUri: vscode.Uri, log: (message: string) => void,
    ): void {
        client.removeAllListeners();
        // The engine drops the inspector registration with the rest of the owned state, so register again.
        void client.releaseOwnedState()
            .then(() => client.registerExternalInspector(INSPECTOR_NAME))
            .catch(error => log(`Keeping Visual Studio Code as the inspector failed: ${error instanceof Error ? error.message : error}`));
        const entry: StandbyInspector = { client };
        DevToolsPanel.standby.set(processId, entry);
        client.on('closed', () => {
            if (DevToolsPanel.standby.get(processId) === entry) { DevToolsPanel.standby.delete(processId); }
            client.dispose();
        });
        client.on('Inspector.openRequested', payload => {
            if (DevToolsPanel.standby.get(processId) !== entry) { return; }
            void DevToolsPanel.show(processId, extensionUri, vscode.ViewColumn.Beside, sourceRoot,
                (payload ?? {}) as InspectorOpenRequestedEvent);
        });
    }

    /**
     * A headless launch opens no panel, as in the CLI. VS Code still becomes the app's inspector,
     * so the toolbar's Open DevTools (after Ctrl+Shift+F12) opens the panel, not the CLI's window.
     */
    static async connectInBackground(processId: number, extensionUri: vscode.Uri, sourceRoot: string): Promise<void> {
        DevToolsPanel.sourceRoots.set(processId, sourceRoot);
        if (DevToolsPanel.open.has(processId) || DevToolsPanel.standby.has(processId)) { return; }
        try {
            const client = await DevToolsClient.connect(processId);
            if (!client.supports('Inspector.registerExternal') || DevToolsPanel.open.has(processId)) { client.dispose(); return; }
            await client.registerExternalInspector(INSPECTOR_NAME);
            DevToolsPanel.standBy(processId, client, sourceRoot, extensionUri, message => DevToolsPanel.logFor(processId, message));
        } catch (error) {
            DevToolsPanel.logFor(processId, `Connecting in the background failed: ${error instanceof Error ? error.message : error}`);
        }
    }

    private static dropStandby(processId: number): void {
        const entry = DevToolsPanel.standby.get(processId);
        DevToolsPanel.standby.delete(processId);
        entry?.client.dispose();
    }

    static knownSourceRoot(processId: number): string | undefined {
        return DevToolsPanel.sourceRoots.get(processId);
    }


    /** The app ended: close its panel and forget it. */
    static closeFor(processId: number): void {
        DevToolsPanel.launched.delete(processId);
        DevToolsPanel.debuggerPauses.delete(processId);
        DevToolsPanel.dropStandby(processId);
        DevToolsPanel.open.get(processId)?.dispose();
    }

    /** The last live edit sent to this app, so a crash right after it can name it; time stopped in a debugger doesn't count. */
    static lastEditFor(processId: number): { name: string; secondsAgo: number; pausedInDebugger?: boolean } | undefined {
        const edit = DevToolsPanel.lastEdits.get(processId);
        DevToolsPanel.lastEdits.delete(processId);
        if (!edit) { return undefined; }
        const end = edit.droppedAt ?? Date.now();
        const pause = DevToolsPanel.debuggerPauses.get(processId);
        const paused = edit.pausedMs + (pause ? pausedDuring(edit, pause.since, end) : 0);
        const secondsAgo = Math.max(0, Math.round((end - edit.at - paused) / 1000));
        // Said in the toast, since the wall-clock time since the edit was longer.
        return paused >= 1000 ? { name: edit.name, secondsAgo, pausedInDebugger: true } : { name: edit.name, secondsAgo };
    }

    /** A debug session attached to the app stopped it (a breakpoint, Pause) or let it run again. */
    static debuggerPaused(processId: number, sessionId: string, paused: boolean): void {
        const pause = DevToolsPanel.debuggerPauses.get(processId);
        if (paused) {
            if (pause) { pause.sessions.add(sessionId); return; }
            DevToolsPanel.debuggerPauses.set(processId, { sessions: new Set([sessionId]), since: Date.now() });
        } else {
            if (!pause?.sessions.delete(sessionId) || pause.sessions.size) { return; }
            DevToolsPanel.debuggerPauses.delete(processId);
            const edit = DevToolsPanel.lastEdits.get(processId);
            if (edit) { edit.pausedMs += pausedDuring(edit, pause.since, Date.now()); }
        }
        DevToolsPanel.open.get(processId)?.debuggerStateChanged(paused);
    }

    /** The panel's pick shortcut; a contributed keybinding so it never also opens VS Code UI. */
    static togglePickInActive(): void {
        for (const instance of DevToolsPanel.open.values()) {
            if (instance.panel.active) { instance.post({ type: 'togglePick' }); return; }
        }
    }

    /** Panels for one comments file are one project's, however each was opened. */
    private static storeKey(sourceRoot: string): string {
        return commentStoreRoot(sourceRoot).toLowerCase();
    }

    static async showComments(extensionUri: vscode.Uri, sourceRoot: string): Promise<DevToolsPanel> {
        await DevToolsPanel.closeDeadTabs();
        const key = DevToolsPanel.storeKey(sourceRoot);
        const existing = [...DevToolsPanel.open.values()].find(panel => DevToolsPanel.storeKey(panel.sourceRoot) === key)
            ?? DevToolsPanel.commentPanels.get(key);
        if (existing && !existing.disposed) {
            existing.panel.reveal(undefined, false);
            existing.post({ type: 'showComments' });
            await existing.comments.refresh();
            return existing;
        }
        const panel = vscode.window.createWebviewPanel(
            DevToolsPanel.viewType, 'WinUI DevTools',
            { viewColumn: vscode.ViewColumn.Active, preserveFocus: false },
            { enableScripts: true, retainContextWhenHidden: true, localResourceRoots: [] },
        );
        const instance = new DevToolsPanel(panel, undefined, extensionUri, sourceRoot);
        DevToolsPanel.commentPanels.set(key, instance);
        return instance;
    }

    /**
     * After Restart Extension Host the old host's tabs stay open but can never answer again (their apps stopped
     * with that host), and this host owns none of them; close them rather than leave dead "WinUI DevTools" tabs.
     */
    /**
     * Closes DevTools tabs no panel in this host owns. With onlyStopped, only those whose app (the PID in the title)
     * has exited: VS Code restores a background tab only when it is shown, so an unrestored tab may still be live.
     */
    static async closeDeadTabs(onlyStopped = false): Promise<void> {
        if (DevToolsPanel.open.size || DevToolsPanel.commentPanels.size || !vscode.window.tabGroups) { return; }
        const stopped = (label: string) => {
            const pid = Number(/\(PID (\d+)\)$/.exec(label)?.[1]);
            return pid > 0 && !isRunning(pid);
        };
        const dead = vscode.window.tabGroups.all.flatMap(group => group.tabs).filter(tab =>
            tab.input instanceof vscode.TabInputWebview && tab.input.viewType.endsWith(DevToolsPanel.viewType)
            && (!onlyStopped || stopped(tab.label)));
        if (dead.length) { await vscode.window.tabGroups.close(dead, true); }
    }

    static disposeAll(): void {
        for (const instance of [...DevToolsPanel.open.values(), ...DevToolsPanel.commentPanels.values()]) {
            instance.dispose();
        }
        for (const processId of [...DevToolsPanel.standby.keys()]) { DevToolsPanel.dropStandby(processId); }
        DevToolsPanel.output?.dispose();
        DevToolsPanel.output = undefined;
    }

    /** A failed request clears from the status line once the app answers again; a setup problem stays. */
    private reportError(error: unknown, recoverable = true): void {
        const message = error instanceof Error ? error.message : String(error);
        const method = error instanceof DevToolsError ? (error.data as { method?: string } | undefined)?.method : undefined;
        this.log(method ? `${method}: ${message}` : message);
        // Requests fail while the debugger holds the app; the panel already says it is paused.
        if (recoverable && this.debuggerPaused) { return; }
        this.post({ type: 'status', status: { state: 'error', message, recoverable } });
    }

    private get debuggerPaused(): boolean {
        return this.processId !== undefined && DevToolsPanel.debuggerPauses.has(this.processId);
    }

    /** Paused: say so at once instead of after a request times out. Resumed: read the selection again. */
    private debuggerStateChanged(paused: boolean): void {
        this.debugEpoch++;
        if (!this.connected || this.disposed) { return; }
        this.lastPropsKey = undefined;
        const handle = this.selectedHandle;
        if (paused) {
            if (handle) { this.post({ type: 'propertiesError', handle, message: PAUSED_NOTICE }); }
            return;
        }
        if (handle) { void this.loadProperties(handle); }
        this.post({ type: 'refreshCaptions' });
    }

    /** An edit the engine can't run while the app is stopped is refused where it was made, never silently dropped. */
    private refuseWhilePaused(message: WebviewToExtensionMessage): void {
        const handle = 'handle' in message ? message.handle : undefined;
        const name = 'name' in message ? message.name : undefined;
        if (message.type === 'writeSource') {
            this.post({ type: 'sourceWriteFailed', handle: message.handle, name: message.name, message: PAUSED_EDIT });
        } else if (message.type === 'setReactorState' || message.type === 'runReactorHandler') {
            this.post({ type: 'reactorEditResult', handle: message.handle, problem: PAUSED_EDIT });
        } else if (message.type === 'undoEdit' || message.type === 'restoreBinding') {
            void vscode.window.showWarningMessage(`Could not restore ${message.name}: ${PAUSED_EDIT}`);
        } else if (handle && name) {
            this.post({ type: 'setPropertyFailed', handle, name, message: PAUSED_EDIT });
        }
        if (this.selectedHandle) { this.post({ type: 'propertiesError', handle: this.selectedHandle, message: PAUSED_NOTICE }); }
    }

    /** An element that left the app (a page navigated away) is simply no longer selected. */
    private clearSelection(handle: string): void {
        if (this.selectedHandle !== handle) { return; }
        this.selectedHandle = undefined;
        this.lastPropsKey = undefined;
        this.post({ type: 'selectionCleared', handle });
    }

    // -----------------------------------------------------------------------

    /** Connects to the engine and performs the initial load. */
    private async connect(): Promise<void> {
        if (this.connecting || this.connected || this.disposed) { return; }
        if (this.processId === undefined) {
            this.post({ type: 'status', status: { state: 'disconnected', message: 'Saved workspace comments - no running app required.' } });
            this.post({ type: 'showComments' });
            await this.comments.refresh();
            return;
        }
        this.connecting = true;
        this.reactorPresent = undefined;
        this.post({ type: 'status', status: { state: 'connecting', processId: this.processId } });

        const adopted = this.adoptedClient;
        this.adoptedClient = undefined;
        try {
            this.client = adopted ?? await DevToolsClient.connect(this.processId);
        } catch (err) {
            const message = err instanceof Error ? err.message : String(err);
            if (err instanceof DevToolsError && err.data) { this.log(`${message} ${JSON.stringify(err.data)}`); }
            this.post({ type: 'status', status: { state: 'error', message } });
            return;
        } finally {
            this.connecting = false;
        }

        if (this.disposed) {
            this.client.dispose();
            this.client = undefined;
            return;
        }

        this.connected = true;
        this.focusTracking = false;
        // Kept locally: a close during the awaits below clears this.client.
        const client = this.client;
        this.postConnected(client);
        this.nameTab(this.processId);

        this.registerEventHandlers(client);
        if (!client.supports('Inspector.registerExternal')) {
            this.reportError(new DevToolsError(
                'This winapp DevTools build cannot route the native inspector to Visual Studio Code.'
            ), false);
        } else {
            try {
                await client.registerExternalInspector(INSPECTOR_NAME);
            } catch (error) {
                this.reportError(error, false);
            }
        }
        const overlay = await client.trySend<OverlayStateEvent>('Overlay.getState', {});
        this.headless = overlay?.host === 'none';
        if (this.headless) { this.postCapabilities(client); }
        await client.enableEventStreams();
        // Closed while connecting: dispose already ran, so a poll started now would never stop.
        if (this.disposed) { return; }
        this.startPropertyPoll();
        this.startCaptionPoll();

        await this.refreshTree();
        await this.refreshSurfaces();
        await this.comments.refresh();
        const request = this.pendingOpen;
        this.pendingOpen = undefined;
        if (request && !this.disposed) { this.applyOpenRequest(request); }
    }

    /** The tab names its app, so two panels can be told apart; the exe name follows a moment later. */
    private nameTab(processId: number | undefined): void {
        if (processId === undefined) { return; }
        this.panel.title = panelTitle(processId);
        void appProcessName(processId).then(name => {
            if (name && !this.disposed && this.processId === processId) { this.panel.title = panelTitle(processId, name); }
        });
    }

    private postConnected(client: DevToolsClient): void {
        const info = client.info;
        this.post({
            type: 'status',
            status: {
                state: 'connected',
                processId: this.processId,
                protocolVersion: info?.protocolVersion,
                experimental: info?.experimental,
            },
        });
        this.postCapabilities(client);
    }

    private postCapabilities(client: DevToolsClient): void {
        this.post({
            type: 'capabilities',
            canEdit: client.canMutate && client.supports('HotReload.setProperty'),
            canPick: client.supports('Selection.arm') && !this.headless,
            canHighlight: client.supports('Overlay.highlight'),
        });
        this.post({ type: 'headless', on: this.headless });
    }

    /** The webview was reloaded (moved into a new window), so its page starts empty; the connection did not. */
    private async resendState(client: DevToolsClient): Promise<void> {
        // The reloaded page starts with Track keyboard focus off.
        if (this.focusTracking) {
            this.focusTracking = false;
            await stopFollowingFocus(client);
        }
        this.postConnected(client);
        this.lastSurfacesJson = '';
        this.lastLayoutJson = '';
        this.bindingHealthKey = '';
        this.layoutHandle = undefined;
        await this.refreshTree();
        await this.refreshSurfaces();
        await this.comments.refresh();
        const selected = this.selectedHandle;
        if (selected && !this.disposed) {
            this.post({ type: 'selectHandle', handle: selected, keepView: true });
            this.lastPropsKey = undefined;
            await this.loadProperties(selected);
        }
    }

    /** The app's Open in DevTools button: show this panel, in front of whatever window has focus. */
    private applyOpenRequest(request: InspectorOpenRequestedEvent): void {
        this.panel.reveal(this.panel.viewColumn, false);
        focusVsCodeWindow();
        if (request.view === 'comments') {
            this.post({ type: 'showComments' });
            this.comments.refreshQuietly();
        } else if (request.handle) {
            void this.revealPickedElement(request.handle).catch(error => this.reportError(error));
        } else {
            this.post({ type: 'showInspect' });
        }
    }

    /** Showing the toolbar (Ctrl+Shift+F12, or the notice's button) builds the overlay, so headless ends. */
    private onOverlayStateChanged(client: DevToolsClient, state: OverlayStateEvent): void {
        if (!this.headless || state.toolbarVisible !== true) { return; }
        this.headless = false;
        this.postCapabilities(client);
    }

    private registerEventHandlers(client: DevToolsClient): void {
        client.on('protocolError', (method, error) => {
            // trySend keeps optional calls non-fatal, but a silent failure is
            // indistinguishable from a no-op bug, so every one is logged.
            this.log(`${method} failed: ${error.message}`);
        });

        client.on('VisualTree.changed', () => this.scheduleTreeRefresh());
        client.on('VisualTree.invalidated', (payload) => {
            const reason = (payload as { reason?: string })?.reason;
            this.post({ type: 'treeInvalidated', reason });
            this.scheduleTreeRefresh();
        });

        client.on('Selection.picked', (payload) => {
            const handle = (payload as SelectionEvent)?.handle;
            if (!handle) { return; }
            this.post({ type: 'pickStateChanged', armed: false });
            // The engine echoes the panel's own selection; revealing it would steal keyboard focus.
            if (isOwnOrigin(client, (payload as SelectionEvent).origin) || handle === this.selectedHandle) { return; }
            focusVsCodeWindow();
            void this.revealPickedElement(handle).catch(error => this.reportError(error));
        });

        client.on('Inspector.openRequested', (payload) => {
            this.applyOpenRequest((payload ?? {}) as InspectorOpenRequestedEvent);
        });

        client.on('Selection.armChanged', (payload) => {
            const armed = (payload as { armed?: boolean })?.armed === true;
            this.post({ type: 'pickStateChanged', armed });
        });

        client.on('Overlay.stateChanged', (payload) => {
            this.onOverlayStateChanged(client, (payload ?? {}) as OverlayStateEvent);
        });

        client.on('Property.changed', (payload) => {
            const handle = (payload as { handle?: string })?.handle;
            // Only refresh the pane the user is actually looking at.
            if (handle && handle === this.selectedHandle) {
                void this.loadProperties(handle);
            }
        });

        // A state change, render or unmount can change what the Component section shows.
        client.on('Comment.changed', () => this.comments.refreshQuietly(false));
        client.on('Surface.changed', () => {
            void this.refreshSurfaces().catch(error => this.log(`Surface.list failed: ${error}`));
        });

        client.on('Reactor.changed', () => {
            if (!this.selectedHandle) { return; }
            if (this.reactorRefreshTimer) { clearTimeout(this.reactorRefreshTimer); }
            this.reactorRefreshTimer = setTimeout(() => {
                this.reactorRefreshTimer = undefined;
                if (this.selectedHandle) { void this.loadProperties(this.selectedHandle); }
            }, REACTOR_REFRESH_DEBOUNCE_MS);
        });

        client.on('Focus.changed', (payload) => {
            if (!this.focusTracking) { return; }
            const focus = payload as { handle?: string; type?: string; name?: string };
            if (!focus?.handle) { return; }
            const generation = ++this.focusGeneration;
            // As the native window does, Just my XAML moves focus on a template part to the element the app wrote.
            if (this.authoredOnly && !this.rawFallback && !findTreeNode(this.lastTree, focus.handle)) {
                void this.followFocusToAuthored(client, focus as { handle: string; type?: string; name?: string }, generation)
                    .catch(error => this.reportError(error));
                return;
            }
            this.showFocused(focus as { handle: string; type?: string; name?: string });
        });

        // The app closed (or dropped DevTools), so its panel closes with it.
        client.on('closed', (err?: Error) => {
            if (err) { this.log(err.message); }
            // A crashing app can drop the pipe long before Windows Error Reporting lets it exit.
            const edit = DevToolsPanel.lastEdits.get(this.processId ?? 0);
            if (edit) { edit.droppedAt ??= Date.now(); }
            this.connected = false;
            this.dispose();
        });
    }

    private async revealPickedElement(handle: string, revealPanel = true, keepView = false, attempt = 0): Promise<void> {
        this.selectedHandle = handle;
        if (revealPanel && attempt === 0) { this.panel.reveal(this.panel.viewColumn, false); }
        if (!findTreeNode(this.lastTree, handle)) {
            const client = this.client;
            if (!client) { return; }
            const revision = this.treeRevision;
            // A refresh that overtook the lookup already holds the element or a newer tree to search; start again on it.
            const overtaken = () => revision !== this.treeRevision || this.selectedHandle !== handle;
            const retry = () => this.selectedHandle === handle && attempt < MAX_REVEAL_ATTEMPTS
                ? this.revealPickedElement(handle, revealPanel, keepView, attempt + 1) : Promise.resolve();
            // A deep or new element goes in its place under the nearest loaded row, not on a new root row.
            const placed = await this.loadPathTo(client, handle, revision).catch(error => {
                this.log(`Finding the picked element's place in the tree failed: ${error instanceof Error ? error.message : error}`);
                return false;
            });
            if (overtaken()) { return retry(); }
            const result = placed ? undefined : await client.send<VisualTreeEnumerateResult>('VisualTree.enumerate', {
                rootHandle: handle, authored: false, depth: DEFAULT_TREE_DEPTH, annotate: this.reactorPresent === true,
            });
            if (overtaken()) { return retry(); }
            // A picked template part may be outside the authored tree. Keep it
            // as an explicit additional root instead of silently hiding it.
            if (result && !findTreeNode(this.lastTree, handle)) {
                let root: VisualNode;
                try { root = subtreeRoot(result, handle); } catch {
                    // Popup content, or an element Just my XAML hides: its properties still work, it just has no row.
                    if (revealPanel) { this.post({ type: 'selectHandle', handle, keepView }); }
                    this.post({ type: 'status', status: { state: 'notice', message: NOT_IN_TREE_NOTICE } });
                    await this.loadProperties(handle);
                    return;
                }
                annotateReactorTree([root], reactorAnnotationsOf(result));
                this.lastTree.push(root);
            }
            this.postTree();
        }
        if (this.selectedHandle !== handle) { return; }
        if (revealPanel) { this.post({ type: 'selectHandle', handle, keepView }); }
        await this.loadProperties(handle);
    }

    /** Reads the nearest loaded ancestor's subtree deep enough to reach the element; false when the tree can't hold it. */
    private async loadPathTo(client: DevToolsClient, handle: string, revision: number): Promise<boolean> {
        const { nodes } = await this.fullRawTree(client);
        if (revision !== this.treeRevision) { return false; }
        const path = pathTo(nodes, handle);
        const anchor = path?.slice(0, -1).reverse().find(node => findTreeNode(this.lastTree, node.handle));
        if (!path || !anchor) { return false; }
        const result = await client.send<VisualTreeEnumerateResult>('VisualTree.enumerate', {
            rootHandle: anchor.handle, authored: this.authoredOnly && !this.rawFallback,
            depth: Math.max(DEFAULT_TREE_DEPTH, path.length - path.indexOf(anchor)), annotate: this.reactorPresent === true,
        });
        if (revision !== this.treeRevision) { return false; }
        const replacement = subtreeRoot(result, anchor.handle);
        annotateReactorTree([replacement], reactorAnnotationsOf(result));
        // Just my XAML leaves out a template part; it then gets its own row, as before.
        if (!findTreeNode([replacement], handle)) { return false; }
        this.lastTree = replaceSubtree(this.lastTree, replacement);
        return true;
    }

    private postTree(): void {
        this.post({
            type: 'tree',
            tree: {
                nodes: this.lastTree,
                authored: this.authoredOnly,
                notice: this.rawFallback ? this.rawTreeNotice : undefined,
                reactor: this.reactorPresent === true,
                total: this.treeTotal,
            },
        });
    }

    private async expandNode(handle: string): Promise<void> {
        const client = this.client;
        const target = findTreeNode(this.lastTree, handle);
        const revision = this.treeRevision;
        const key = `${revision}:${handle}`;
        if (!client || !target || this.expanding.has(key)) { return; }
        this.expanding.add(key);
        try {
            const result = await client.send<VisualTreeEnumerateResult>('VisualTree.enumerate', {
                rootHandle: handle, authored: this.authoredOnly && !this.rawFallback, depth: DEFAULT_TREE_DEPTH,
                annotate: this.reactorPresent === true,
            }).catch((err: unknown) => {
                // The row's element left the app before it expanded; the next tree read drops the row.
                if (isNotFound(err)) { this.scheduleTreeRefresh(); return undefined; }
                throw err;
            });
            if (!result) { return; }
            if (revision !== this.treeRevision) { return; }
            const replacement = subtreeRoot(result, handle);
            annotateReactorTree([replacement], reactorAnnotationsOf(result));
            if ((replacement.childCount ?? 0) > 0 && !(replacement.children?.length)) {
                throw new Error('The engine returned no children for this expandable element.');
            }
            this.lastTree = replaceSubtree(this.lastTree, replacement);
            this.postTree();
        } finally {
            this.expanding.delete(key);
        }
    }

    private startPropertyPoll(): void {
        if (this.propertyPoll) { return; }
        this.propertyPoll = setInterval(() => {
            const handle = this.selectedHandle;
            if (!handle || this.propertyPollBusy || this.disposed || !this.connected || !this.panel.visible || this.debuggerPaused) { return; }
            this.propertyPollBusy = true;
            void this.loadProperties(handle, true)
                .then(() => this.refreshLayout(handle))
                .finally(() => { this.propertyPollBusy = false; });
        }, PROPERTY_POLL_MS);
    }

    /** A window resize re-lays out the element without any event, so the adorner numbers are polled too. */
    private async refreshLayout(handle: string): Promise<void> {
        const client = this.client;
        if (this.layoutHandle !== handle || !client || this.selectedHandle !== handle) { return; }
        const layout = await client.trySend('Layout.get', { handle });
        if (!layout || this.selectedHandle !== handle || this.layoutHandle !== handle) { return; }
        const json = JSON.stringify(layout);
        if (json === this.lastLayoutJson) { return; }
        this.lastLayoutJson = json;
        this.post({ type: 'layout', layout: layout as never });
    }

    private stopPropertyPoll(): void {
        if (!this.propertyPoll) { return; }
        clearInterval(this.propertyPoll);
        this.propertyPoll = undefined;
    }

    /**
     * Fetches one-line captions for the visible rows. `VisualTree.enumerate` carries none, so two Buttons
     * would look identical; only on-screen rows are requested because each caption is a live read.
     */
    private async sendPreviews(handles: string[]): Promise<void> {
        const client = this.client;
        if (!client || this.disposed || handles.length === 0) { return; }
        // A stopped app answers captions with nothing, which would drop the rows' line numbers.
        if (!client.supports('VisualTree.getPreviews') || this.debuggerPaused) { return; }

        const previews: NonNullable<VisualTreePreviewResult['previews']> = [];
        for (let i = 0; i < handles.length; i += PREVIEW_BATCH) {
            const batch = handles.slice(i, i + PREVIEW_BATCH);
            const result = await client.trySend(
                'VisualTree.getPreviews',
                { handles: batch },
            ) as VisualTreePreviewResult | undefined;
            if (!result) { return; }
            previews.push(...(result.previews ?? []));
        }

        if (this.disposed) { return; }
        this.post({ type: 'previews', previews });
    }

    /** One read at a time, so window-title lookups never pile up; a change mid-read gets one more read. */
    private async refreshSurfaces(): Promise<void> {
        if (this.readingSurfaces) { this.surfacesStale = true; return; }
        this.readingSurfaces = true;
        try {
            do {
                this.surfacesStale = false;
                await this.readSurfaces();
            } while (this.surfacesStale && !this.disposed);
        } finally {
            this.readingSurfaces = false;
        }
    }

    private async readSurfaces(): Promise<void> {
        const client = this.client;
        if (!client || this.disposed) { return; }

        const result = await client.trySend('Surface.list', {}) as SurfaceListResult | undefined;
        if (!result || this.client !== client) { return; }
        const surfaces = result.surfaces ?? [];
        // HWNDs mean nothing to a person; titles only matter once there is a choice to make.
        const untitled = surfaces.some(entry => entry.window && !this.windowTitles.has(entry.window));
        if (surfaces.length > 1 && untitled && this.processId !== undefined) {
            for (const [hwnd, title] of await this.cli.windowTitles(this.processId, this.sourceRoot)) {
                this.windowTitles.set(hwnd, title);
            }
            if (this.client !== client || this.disposed) { return; }
        }
        if (this.surfacesStale) { return; }
        const payload = surfaces.map((entry, index) => ({
            id: entry.name,
            title: (entry.window && this.windowTitles.get(entry.window)) || `Window ${index + 1}`,
            active: entry.active,
        }));
        const window = surfaces.length > 1 ? surfaces.find(entry => entry.active)?.window : undefined;
        if (window !== this.activeWindow) {
            this.activeWindow = window;
            this.scheduleTreeRefresh();
        }
        const json = JSON.stringify(payload);
        if (json === this.lastSurfacesJson) { return; }
        this.lastSurfacesJson = json;
        this.post({ type: 'surfaces', surfaces: payload });
    }

    private startCaptionPoll(): void {
        if (this.captionPoll) { return; }
        this.captionPoll = setInterval(() => {
            if (this.disposed || !this.connected || !this.panel.visible || this.debuggerPaused) { return; }
            this.post({ type: 'refreshCaptions' });
        }, CAPTION_POLL_MS);
    }

    private stopCaptionPoll(): void {
        if (!this.captionPoll) { return; }
        clearInterval(this.captionPoll);
        this.captionPoll = undefined;
    }

    /** Coalesces bursts of tree-change events into a single reload. */
    private scheduleTreeRefresh(): void {
        // A focus change can arrive before the refresh does, so it must not trust the tree it saw before.
        this.fullTreeForFocus = undefined;
        this.templateNotes.clear();
        if (this.refreshTimer) { clearTimeout(this.refreshTimer); }
        this.refreshTimer = setTimeout(() => {
            this.refreshTimer = undefined;
            void this.refreshTree();
        }, TREE_REFRESH_DEBOUNCE_MS);
    }

    /** Just my XAML was just turned on, so a selection it hides moves up instead of becoming a root. */
    private async refreshTree(): Promise<void> {
        const client = this.client;
        if (!client || this.disposed) { return; }

        const revision = ++this.treeRevision;
        try {
            const enumerate = (authored: boolean) => client.send<VisualTreeEnumerateResult>('VisualTree.enumerate', {
                authored,
                // A filter can only find what was loaded, so filtering loads every level.
                depth: this.fullTree ? -1 : DEFAULT_TREE_DEPTH,
                // Until the first answer says otherwise, ask whether this is a Reactor app.
                annotate: this.reactorPresent !== false,
                ...(this.activeWindow ? { window: this.activeWindow } : {}),
            });
            let result = await enumerate(this.authoredOnly);
            let nodes = normalizeEnumerateResult(result);
            let rawFallback = false;
            const noSource = !Array.isArray(result) && result?.sourceInstrumented === false;
            if (this.authoredOnly && nodes.length === 0) {
                // No source information (attached late) leaves nothing "authored"; an empty tree explains nothing.
                const raw = await enumerate(false);
                rawFallback = normalizeEnumerateResult(raw).length > 0;
                if (rawFallback) { result = raw; nodes = normalizeEnumerateResult(raw); }
            }
            if (revision !== this.treeRevision) { return; }
            // Kept until a refresh that isn't superseded uses it: a tree-change refresh can overtake the toggle's.
            const hidingRaw = this.hidingRaw;
            this.hidingRaw = false;
            const annotations = reactorAnnotationsOf(result);
            if (this.reactorPresent === undefined) {
                this.reactorPresent = annotations?.present === true;
                if (this.reactorPresent) { await client.trySend('Reactor.enable', {}); }
            }
            annotateReactorTree(nodes, annotations);
            this.rawFallback = rawFallback;
            this.rawTreeNotice = noSource ? RAW_TREE_NOTICE : CODE_WINDOW_NOTICE;
            this.lastTree = nodes;
            this.treeTotal = treeTotal(result, this.authoredOnly && !rawFallback);
            this.postTree();
            const selected = this.selectedHandle;
            if (selected && !findTreeNode(nodes, selected)) {
                try {
                    if (hidingRaw && !rawFallback) { await this.selectNearestAuthored(client, selected); }
                    else { await this.revealPickedElement(selected, false); }
                } catch (err) {
                    if (!isNotFound(err)) { throw err; }
                    this.clearSelection(selected);
                }
            }
        } catch (err) {
            if (this.disposed) { return; }
            this.reportError(err);
        }
    }

    /** Selects the nearest element in the shown tree above a focused element it hides, or says there is none. */
    private showFocused(focus: { handle: string; type?: string; name?: string }): void {
        this.selectedHandle = focus.handle;
        // The engine names the element; a tree row is the fallback for builds that don't.
        const node = findTreeNode(this.lastTree, focus.handle);
        this.post({
            type: 'focusChanged',
            handle: focus.handle,
            label: elementLabel(focus.type || node?.type, focus.name || node?.name),
        });
        void this.loadProperties(focus.handle);
    }

    /** The whole raw tree and the engine's app-authored set, read once per tree revision. */
    private async fullRawTree(client: DevToolsClient): Promise<{ revision: number; nodes: VisualNode[]; authored: Set<string> }> {
        if (this.fullTreeForFocus?.revision !== this.treeRevision) {
            const revision = this.treeRevision;
            const [result, authored] = await Promise.all([
                client.send<VisualTreeEnumerateResult>('VisualTree.enumerate', {
                    authored: false, depth: -1, annotate: false, ...(this.activeWindow ? { window: this.activeWindow } : {}),
                }),
                client.send<{ appAuthored?: string[] }>('VisualTree.getAppAuthored', {}),
            ]);
            this.fullTreeForFocus = { revision, nodes: normalizeEnumerateResult(result), authored: new Set(authored?.appAuthored ?? []) };
        }
        return this.fullTreeForFocus;
    }

    /** Counts full-tree elements a filter matches, the way the webview matches type and #name. */
    private async countHiddenMatches(client: DevToolsClient, query: string): Promise<void> {
        let count = 0;
        if (this.authoredOnly && !this.rawFallback && query) {
            const { nodes } = await this.fullRawTree(client);
            const nameOnly = query.startsWith('#');
            const needle = nameOnly ? query.slice(1) : query;
            const visit = (list: VisualNode[]) => {
                for (const node of list) {
                    const name = (node.name ?? '').toLowerCase();
                    if (nameOnly ? name.includes(needle) : (node.type ?? '').toLowerCase().includes(needle) || name.includes(needle)) { count++; }
                    visit(node.children ?? []);
                }
            };
            visit(nodes);
        }
        this.post({ type: 'hiddenMatches', query, count });
    }

    private async followFocusToAuthored(
        client: DevToolsClient, focus: { handle: string; type?: string; name?: string }, generation: number,
    ): Promise<void> {
        const { nodes, authored } = await this.fullRawTree(client);
        if (generation !== this.focusGeneration || !this.focusTracking || this.disposed) { return; }
        const path = pathTo(nodes, focus.handle);
        // Not in the tree at all (a popup the tree doesn't list): select it as is, as the native window does.
        if (!path) { this.showFocused(focus); return; }
        // The engine's authored set, not the loaded rows, decides: a deep or not yet refreshed row is still the app's.
        const isAuthored = (handle: string) => authored.has(handle) || !!findTreeNode(this.lastTree, handle);
        if (isAuthored(focus.handle)) { await this.revealFocused(focus, generation); return; }
        const target = path.slice(0, -1).reverse().find(node => isAuthored(node.handle));
        const scope = this.reactorPresent ? 'your code' : 'your XAML';
        const focused = elementLabel(focus.type, undefined) ?? 'an element';
        if (!target) {
            this.post({ type: 'focusChanged', notice: `Focus is on ${focused}, which isn't from ${scope}, and neither is anything above it. `
                + `The tree didn't move. Turn off ${this.reactorPresent ? 'Just my code' : 'Just my XAML'} to see it.` });
            return;
        }
        const label = elementLabel(target.type, target.name);
        await this.revealFocused({ handle: target.handle, type: target.type, name: target.name }, generation,
            `Focus is on ${focused}, which isn't from ${scope}. Selected the nearest element you did write: ${label}.`);
    }

    /** Just my XAML hides the selected element: select the nearest element above it from the app's XAML, or nothing. */
    private async selectNearestAuthored(client: DevToolsClient, hidden: string): Promise<void> {
        const { nodes, authored } = await this.fullRawTree(client);
        if (this.selectedHandle !== hidden || this.disposed) { return; }
        const path = pathTo(nodes, hidden) ?? [];
        const target = path.slice(0, -1).reverse().find(node => authored.has(node.handle) || !!findTreeNode(this.lastTree, node.handle));
        if (!target) { this.clearSelection(hidden); return; }
        await this.revealPickedElement(target.handle, false);
        if (this.selectedHandle !== target.handle || this.disposed) { return; }
        this.post({ type: 'selectHandle', handle: target.handle, keepView: true });
        const hiddenNode = path.at(-1);
        const scope = this.reactorPresent ? 'your code' : 'your XAML';
        this.post({ type: 'status', status: { state: 'notice', message:
            `${elementLabel(hiddenNode?.type, hiddenNode?.name) ?? 'The selected element'} isn't from ${scope}, so `
            + `${this.reactorPresent ? 'Just my code' : 'Just my XAML'} selected the nearest element you did write: ${elementLabel(target.type, target.name)}.` } });
    }

    /** Loads a row for an element the tree hasn't reached yet, then selects it as a focus change. */
    private async revealFocused(focus: { handle: string; type?: string; name?: string }, generation: number, notice?: string): Promise<void> {
        await this.revealPickedElement(focus.handle, false);
        if (generation !== this.focusGeneration || this.selectedHandle !== focus.handle || this.disposed) { return; }
        const node = findTreeNode(this.lastTree, focus.handle);
        this.post({ type: 'focusChanged', handle: focus.handle, label: elementLabel(focus.type || node?.type, focus.name || node?.name), notice });
    }

    /** An edit saved to an element the user has since left must not pull the panel back to it. */
    private async reloadIfSelected(handle: string): Promise<void> {
        if (this.selectedHandle !== handle) { return; }
        await this.loadProperties(handle);
    }

    /** One diagnosis per property at a time; fresh skips one already running, which may predate an edit. */
    private async inspectBinding(client: DevToolsClient, handle: string, name: string, fresh = false): Promise<void> {
        const key = JSON.stringify([handle, name]);
        let pending = fresh ? undefined : this.bindingInspections.get(key);
        if (!pending) {
            pending = diagnoseBinding(client, handle, name);
            this.bindingInspections.set(key, pending);
        }
        try { this.post(await pending); }
        finally {
            if (this.bindingInspections.get(key) === pending) { this.bindingInspections.delete(key); }
        }
    }

    /** Resource.assign, Binding.install and Binding.writeSource share one shape: an edit with undo steps. */
    private async runEdit(
        client: DevToolsClient,
        message: { handle: string; name: string; firstEdit: boolean },
        method: string,
        params: Record<string, unknown>,
    ): Promise<void> {
        const key = JSON.stringify([message.handle, message.name]);
        let installed = false;
        try {
            await this.bindingInspections.get(key);
            // A refusal, including a binding the app could not change, arrives as an error.
            const result = await client.send<EditResult>(method, { handle: message.handle, prop: message.name, ...params });
            // Only the first edit's steps lead back to the original; later ones lead to an earlier edit.
            const steps = Array.isArray(result?.undo) ? result.undo : [];
            if (message.firstEdit) { this.editUndo.set(key, steps); }
            const undoable = (this.editUndo.get(key) ?? []).length > 0;
            this.post({
                type: 'editApplied', handle: message.handle, name: message.name, undoable,
                undoReason: undoable ? undefined : result?.undoReason,
            });
            // Binding.install always explains itself in `warning`; a key's warning is an exception worth raising.
            if (method === 'Resource.assign' && result?.warning) {
                void vscode.window.showWarningMessage(`${message.name}: ${result.warning}`);
            }
            installed = method === 'Binding.install';
        } catch (err) {
            const detail = err instanceof DevToolsError ? err.message : String(err);
            // A refused path is explained in the binding editor, next to the path, as the window does.
            if (method === 'Binding.install' && err instanceof DevToolsError) {
                this.post({ type: 'setPropertyFailed', handle: message.handle, name: message.name });
                this.post({ type: 'bindingRefused', handle: message.handle, name: message.name, path: String(params.path ?? ''), message: detail });
            } else if (method === 'Resource.assign') {
                // Shown under the key box, like a refused literal, instead of a toast.
                const text = await this.resourceRefusal(client, message.handle, message.name, String(params.key ?? ''), detail);
                this.post({ type: 'setPropertyFailed', handle: message.handle, name: message.name, message: text });
            } else {
                this.post({ type: 'setPropertyFailed', handle: message.handle, name: message.name });
                void vscode.window.showWarningMessage(`Could not change ${message.name}: ${detail}`);
            }
        }
        // The new binding may give the same value as the old one, so no reload would re-read its status.
        if (installed && this.selectedHandle === message.handle) {
            await this.inspectBinding(client, message.handle, message.name, true);
        }
        await this.reloadIfSelected(message.handle);
    }

    /** The engine says "not found or wrong type" for both; its per-property key list (filtered by type) tells which. */
    private async resourceRefusal(client: DevToolsClient, handle: string, name: string, key: string, detail: string): Promise<string> {
        const listed = await client.trySend<ResourceListResult>('Resource.list', { handle, prop: name });
        const keys = Array.isArray(listed?.keys) ? listed.keys : undefined;
        if (!keys || listed?.partial || keys.includes(key)) { return detail; }
        return `No resource named "${key}" can be used for ${name} here, so the value was not changed. Pick a key from the list.`;
    }

    /**
     * Writes a test value through a TwoWay binding. Not an undoable edit: by the time an undo ran,
     * the binding could point at another record, so the panel shows the old value instead.
     */
    private async writeSource(client: DevToolsClient, handle: string, name: string, value: string): Promise<void> {
        try {
            const result = await client.send<EditResult>('Binding.writeSource', { handle, prop: name, value });
            this.post({ type: 'sourceWritten', handle, name, target: result?.sourceTarget, before: result?.sourceBefore });
        } catch (err) {
            const detail = err instanceof DevToolsError ? err.message : String(err);
            // Shown under the test value, as other refusals are; the .NET exception adds nothing a reader can act on.
            this.post({ type: 'sourceWriteFailed', handle, name, message: withoutException(detail) });
        }
        await this.reloadIfSelected(handle);
    }

    /** Runs the saved undo steps in order; they only ever name the engine's own edit methods. */
    private async undoEdit(client: DevToolsClient, handle: string, name: string): Promise<void> {
        const key = JSON.stringify([handle, name]);
        const steps = this.editUndo.get(key) ?? [];
        this.editUndo.delete(key);
        try {
            for (const step of steps) {
                if (!UNDO_METHODS.has(step.method)) { throw new Error(`unexpected undo step ${step.method}`); }
                await client.send(step.method, step.params);
            }
        } catch (err) {
            const detail = err instanceof DevToolsError || err instanceof Error ? err.message : String(err);
            void vscode.window.showWarningMessage(`Could not restore ${name}: ${detail}`);
        }
        // Putting a binding back may leave the value as it was, so its status is read again here too.
        if (steps.some(step => step.method.startsWith('Binding.')) && this.selectedHandle === handle) {
            await this.inspectBinding(client, handle, name, true);
        }
        await this.reloadIfSelected(handle);
    }

    private async loadProperties(handle: string, onlyIfChanged = false): Promise<void> {
        const client = this.client;
        if (!client || this.disposed) { return; }
        if (this.debuggerPaused) {
            this.lastPropsKey = undefined;
            this.post({ type: 'propertiesError', handle, message: PAUSED_NOTICE });
            return;
        }
        const epoch = this.debugEpoch;

        try {
            const result = await client.send<PropertyGetResult>('Property.get', { handle });
            if (this.selectedHandle !== handle || !this.connected) { return; }
            const key = handle + '\n' + JSON.stringify(result?.props ?? []);
            if (onlyIfChanged && key === this.lastPropsKey) { return; }
            this.lastPropsKey = key;
            const source = await this.resolveSource(handle);
            if (this.selectedHandle !== handle || !this.connected) { return; }
            const references = await client.trySend<ReferencesResult>('Property.references', { handle });
            if (this.selectedHandle !== handle || !this.connected) { return; }
            // The window reads the element's C# and its component from the managed agent; so does the panel.
            const [element, component] = this.reactorPresent ? await Promise.all([
                client.trySend<ReactorElementResult>('Reactor.element', { handle }),
                client.trySend<ReactorComponentResult>('Reactor.component', { handle }),
            ]) : [undefined, undefined];
            if (this.selectedHandle !== handle || !this.connected) { return; }

            const payload: PropertiesPayload = {
                handle,
                props: mergeReactorFacts(result?.props ?? [], element),
                source,
                authoredNote: result?.props?.length
                    ? authoredUnavailableNote(result.authoredState, source?.file, treeReportsSource(this.lastTree)) : undefined,
                templateNote: await this.templateNote(handle, source),
                canEdit: client.canMutate && client.supports('HotReload.setProperty'),
                references,
                reactor: this.reactorPresent ? {
                    component: reactorComponentView(component, element),
                    canEdit: client.canMutate,
                } : undefined,
            };
            if (this.selectedHandle !== handle || !this.connected || epoch !== this.debugEpoch) { return; }
            this.post({ type: 'properties', properties: payload });
            void this.checkBindingHealth(client, handle, payload.props);
        } catch (err) {
            if (this.disposed) { return; }
            // A stop or resume since the read began has already said what to show.
            if (this.selectedHandle !== handle || !this.connected || epoch !== this.debugEpoch) { return; }
            if (isNotFound(err)) {
                this.clearSelection(handle);
                return;
            }
            const message = isPausedApp(err) ? PAUSED_NOTICE : err instanceof Error ? err.message : String(err);
            // The error replaced the pane, so the next good read must post even if nothing changed.
            this.lastPropsKey = undefined;
            this.post({ type: 'propertiesError', handle, message });
        }
    }

    /** Once per element and set of bindings: a few reads, not one per poll. */
    private async checkBindingHealth(client: DevToolsClient, handle: string, props: PropertiesPayload['props']): Promise<void> {
        const bound = props.filter(prop => !!prop.binding).slice(0, MAX_HEALTH_CHECKS);
        const names = bound.map(prop => prop.name);
        // Replacing a binding keeps its property name, so the expression is part of the key.
        const key = handle + '|' + JSON.stringify(bound.map(prop => [prop.name, prop.binding]));
        if (key === this.bindingHealthKey || !client.supports('Binding.diagnose')) { return; }
        this.bindingHealthKey = key;
        const broken = names.length ? await brokenBindings(client, handle, names) : [];
        if (this.selectedHandle !== handle || this.disposed) { return; }
        this.post({ type: 'bindingHealth', handle, broken });
    }

    /** Asks the engine where an element was declared, preferring authored coordinates. */
    /** The note for an element made from a DataTemplate; read from the XAML once per element. */
    private async templateNote(handle: string, source: SourceLocation | undefined): Promise<string | undefined> {
        if (!source?.line || source.csharp || source.stale) { return undefined; }
        const key = `${handle}\n${source.file}:${source.line}`;
        if (!this.templateNotes.has(key)) {
            let note: string | undefined;
            const text = await this.readSourceText(source.file).catch(() => undefined);
            const template = text === undefined ? undefined : enclosingDataTemplate(text, source.line, source.column);
            if (template) {
                const kind = template.replace(/^.*[:.]/, '');
                note = `This element comes from a ${kind}, which the app uses to make one element like it for each item. `
                    + `A live edit changes only this one; to change them all, edit the ${kind} in XAML.`;
            }
            this.templateNotes.set(key, note);
        }
        return this.templateNotes.get(key);
    }

    /** A XAML file's text, found the way Go to source finds it but never by asking the user to pick. */
    private async readSourceText(reference: string): Promise<string | undefined> {
        const read = async (uri: vscode.Uri) => {
            try { return Buffer.from(await vscode.workspace.fs.readFile(uri)).toString('utf8'); } catch { return undefined; }
        };
        const direct = trustedLocalFile(reference, this.sourceRoot);
        if (direct) {
            const text = await read(direct);
            if (text !== undefined) { return text; }
        }
        for (const candidate of sourceCandidates(reference)) {
            const pattern = new vscode.RelativePattern(vscode.Uri.file(this.sourceRoot), `**/${candidate.replace(/\\/g, '/')}`);
            const matches = await vscode.workspace.findFiles(pattern, BUILD_OUTPUT_EXCLUDE_GLOB, 2);
            if (matches.length === 1) { return read(matches[0]); }
            if (matches.length > 1) { return undefined; }
        }
        return undefined;
    }

    private async resolveSource(handle: string): Promise<SourceLocation | undefined> {
        const client = this.client;
        if (!client) { return undefined; }

        const result = await client.trySend<SourceResult>('Source.get', { handle });
        if (!result) { return undefined; }

        const file = result.authoredFileName || result.fileName;
        if (!file) { return undefined; }

        // Saved since the build: the compiled line may now hold something else, so none is offered.
        if (result.authoredState === 'stale' && result.kind !== 'csharp') { return { file, stale: true }; }
        const line = result.authoredFileName ? result.authoredLineNumber : result.lineNumber;
        const column = result.authoredFileName ? result.authoredColumnNumber : result.columnNumber;
        // A Reactor element's source is the C# call site that created it, with the statement there.
        return result.kind === 'csharp' ? { file, line, column, csharp: true, statement: result.csharp } : { file, line, column };
    }

    // -----------------------------------------------------------------------

    private async handleMessage(message: WebviewToExtensionMessage): Promise<void> {
        try { await this.dispatchMessage(message); }
        catch (error) { this.reportError(error); }
    }

    private async dispatchMessage(message: WebviewToExtensionMessage): Promise<void> {
        const client = this.client;
        if (PanelComments.handles(message)) { return this.comments.handleMessage(message); }
        if (this.debuggerPaused && PAUSE_BLOCKED.has(message.type)) { this.refuseWhilePaused(message); return; }
        if (this.processId !== undefined && LIVE_EDITS.has(message.type) && 'name' in message) {
            DevToolsPanel.lastEdits.set(this.processId, { name: message.name, at: Date.now(), pausedMs: 0 });
        }

        switch (message.type) {
            case 'ping':
                this.post({ type: 'pong' });
                return;

            case 'ready':
                // A restored page keeps its Just my XAML choice; the tree must follow it.
                if (typeof message.authored === 'boolean') { this.authoredOnly = message.authored; }
                this.post({ type: 'identity', processId: this.processId, sourceRoot: this.sourceRoot });
                if (this.connected && client) { await this.resendState(client); return; }
                await this.connect();
                return;

            case 'refreshTree': {
                this.hidingRaw = message.authored && (this.hidingRaw || !this.authoredOnly);
                this.authoredOnly = message.authored;
                await this.refreshTree();
                return;
            }

            case 'selectNode':
                this.selectedHandle = message.handle;
                await this.loadProperties(message.handle);
                if (this.selectedHandle !== message.handle || this.debuggerPaused) { return; }
                if (client?.supports('Overlay.highlight')) {
                    await client.trySend('Overlay.highlight', {
                        handle: message.handle,
                        owner: client.ownerToken,
                    });
                }
                if (this.selectedHandle !== message.handle) { return; }
                // `selected: false` means the element has no visible box (zero size, collapsed), not a failure.
                if (client?.supports('Selection.select')) {
                    await client.trySend('Selection.select', { handle: message.handle, owner: client.ownerToken });
                }
                return;

            case 'expandNode':
                await this.expandNode(message.handle);
                return;

            case 'revealElement':
                try {
                    await this.revealPickedElement(message.handle, true, message.keepView === true);
                } catch (error) {
                    this.log(`Revealing a commented element failed: ${error}`);
                    this.post({
                        type: 'commentError',
                        message: 'This comment\u2019s element is not in the app right now. '
                            + 'Open the screen it is on, or check its placement note.',
                    });
                }
                return;

            case 'loadFullTree':
                if (this.fullTree) { return; }
                this.fullTree = true;
                await this.refreshTree();
                return;

            case 'countHiddenMatches':
                if (!client) { return; }
                await this.countHiddenMatches(client, message.query.trim().toLowerCase());
                return;

            case 'hoverNode':
                if (!client) { return; }
                await client.trySend('Overlay.highlight', {
                    handle: highlightTarget(message.handle, this.selectedHandle),
                    owner: client.ownerToken,
                });
                return;

            case 'togglePick':
                if (!client) { return; }
                await client.trySend(message.armed ? 'Selection.arm' : 'Selection.disarm', {
                    owner: client.ownerToken,
                });
                return;

            case 'showToolbar':
                // Unowned, like Ctrl+Shift+F12, so closing the panel doesn't take the toolbar away.
                if (client) { await client.trySend('Overlay.show', {}); }
                return;

            case 'toggleFocusTracking':
                if (message.armed === this.focusTracking) { return; }
                if (!message.armed) {
                    this.focusTracking = false;
                    if (client) { await stopFollowingFocus(client); }
                    return;
                }
                // On from the request, so a focus event sent before the reply counts; a refusal turns it back off.
                this.focusTracking = true;
                try {
                    if (!client) { throw new Error('the app is not connected'); }
                    await client.send('Focus.enable', {});
                } catch (err) {
                    this.focusTracking = false;
                    const detail = err instanceof Error ? err.message : String(err);
                    this.log(`Focus.enable: ${detail}`);
                    this.post({ type: 'focusTrackingFailed', message: `Track keyboard focus could not start: ${detail}` });
                }
                return;

            case 'layoutExpanded':
                this.layoutHandle = message.open ? message.handle : undefined;
                this.lastLayoutJson = '';
                await this.refreshLayout(message.handle);
                return;

            case 'setSurface':
                if (!client) { return; }
                try {
                    await client.send('Surface.setActive', { name: message.surface, owner: client.ownerToken });
                    // The selection belongs to the window just left.
                    if (this.selectedHandle) { this.clearSelection(this.selectedHandle); }
                } catch (err) {
                    // The picker snaps back to the active window, so say why it did.
                    const detail = err instanceof DevToolsError && err.data && typeof err.data === 'object'
                        && 'token' in err.data && err.data.token !== 'internal' ? ` ${err.message}` : '';
                    this.log(`Surface.setActive failed: ${err instanceof Error ? err.message : String(err)}`);
                    this.post({ type: 'status', status: {
                        state: 'notice',
                        message: `DevTools couldn't switch to "${message.surface}", so the tree still shows the previous window.${detail}`,
                    } });
                }
                this.lastSurfacesJson = '';
                await this.refreshSurfaces();
                await this.refreshTree();
                return;

            case 'requestPreviews':
                await this.sendPreviews(message.handles ?? []);
                return;

            case 'diagnoseBinding':
                if (!client) { return; }
                await this.inspectBinding(client, message.handle, message.name);
                return;

            case 'restoreBinding': {
                if (!client) { return; }
                // A literal applied just before waits on this inspection; the restore must not overtake it.
                await this.bindingInspections.get(JSON.stringify([message.handle, message.name]));
                const confirmation = await restoreBinding(
                    client, message.handle, message.name, message.confirm);
                if (confirmation && 'failed' in confirmation) {
                    void vscode.window.showWarningMessage(
                        `Could not restore the binding on ${message.name}: ${confirmation.failed}`);
                    return;
                }
                if (confirmation) {
                    this.post(confirmation);
                    return;
                }
                await this.reloadIfSelected(message.handle);
                return;
            }

            case 'resolveResource':
                if (!client) { return; }
                this.post(await resolveResource(client, message.handle, message.name));
                return;

            // The webview's file names come from the engine and the comments file, so only a real path is used.
            case 'goToSource':
                if (typeof message.file !== 'string' || !message.file) { return; }
                await openSourceLocation(message.file, message.line, message.column, this.sourceRoot, this.panel.viewColumn);
                return;

            case 'revealSource':
                if (typeof message.file !== 'string' || !message.file) { return; }
                await revealSourceLocation(message.file, this.sourceRoot);
                return;

            case 'copySourcePath':
                if (typeof message.file !== 'string' || !message.file) { return; }
                await copySourcePath(message.file, this.sourceRoot);
                return;

            case 'setProperty': {
                if (!client) { return; }
                // The engine names the property `prop`; its `name` parameter
                // selects an element by x:Name instead, and `type` is required.
                if (!message.writeType) {
                    void vscode.window.showWarningMessage(
                        `${message.name} does not report a writable type, so it cannot be edited.`
                    );
                    return;
                }
                try {
                    await this.bindingInspections.get(JSON.stringify([message.handle, message.name]));
                    await client.send('HotReload.setProperty', {
                        handle: message.handle,
                        prop: message.name,
                        type: message.writeType,
                        value: message.value,
                    });
                } catch (err) {
                    const detail = err instanceof DevToolsError ? err.message : String(err);
                    this.log(`HotReload.setProperty ${message.name}: ${detail}`);
                    this.post({
                        type: 'setPropertyFailed', handle: message.handle, name: message.name,
                        message: writeFailure(detail, message.value, message.name, message.writeType),
                    });
                }
                await this.reloadIfSelected(message.handle);
                return;
            }

            case 'clearProperty':
                if (!client) { return; }
                try {
                    await client.send('HotReload.clearProperty', { handle: message.handle, prop: message.name });
                } catch (err) {
                    // A refused clear is reported under the row, like a refused write, instead of looking done.
                    const detail = err instanceof Error ? err.message : String(err);
                    this.log(`HotReload.clearProperty ${message.name}: ${detail}`);
                    this.post({ type: 'setPropertyFailed', handle: message.handle, name: message.name,
                        message: `Could not clear ${message.name}: ${detail}` });
                }
                await this.reloadIfSelected(message.handle);
                return;

            case 'assignResource':
                if (!client) { return; }
                await this.runEdit(client, message, 'Resource.assign', { key: message.key, theme: message.theme });
                return;

            case 'installBinding':
                if (!client) { return; }
                await this.runEdit(client, message, 'Binding.install', { path: message.path, mode: message.mode });
                return;

            case 'writeSource':
                if (!client) { return; }
                await this.writeSource(client, message.handle, message.name, message.value);
                return;

            case 'undoEdit':
                if (!client) { return; }
                await this.undoEdit(client, message.handle, message.name);
                return;

            case 'setReactorState':
            case 'runReactorHandler': {
                if (!client) { return; }
                const answer = message.type === 'setReactorState'
                    ? await client.trySend<ReactorWriteResult>('Reactor.setState', { handle: message.handle, hook: message.hook, value: message.value })
                    : await client.trySend<ReactorWriteResult>('Reactor.invokeHandler', { handle: message.handle, event: message.event });
                this.post({ type: 'reactorEditResult', handle: message.handle, problem: reactorEditProblem(answer) });
                await this.reloadIfSelected(message.handle);
                return;
            }

            case 'listResourceKeys': {
                if (!client) { return; }
                const listed = await client.trySend<ResourceListResult>('Resource.list', { handle: message.handle, prop: message.name });
                this.post({
                    type: 'resourceKeys', handle: message.handle, name: message.name,
                    keys: Array.isArray(listed?.keys) ? listed.keys : [], partial: !!listed?.partial,
                });
                return;
            }

            case 'checkBindingPath': {
                if (!client) { return; }
                let check: BindingPathCheck | undefined;
                let refusal: string | undefined;
                try {
                    check = await client.send<BindingPathCheck>('Binding.walk', {
                        handle: message.handle, prop: message.name, path: message.path,
                    });
                } catch (err) {
                    // A path through a secret is refused rather than walked; say so the way the window does.
                    refusal = err instanceof DevToolsError ? err.message : undefined;
                }
                this.post({
                    type: 'bindingPathVerdict', handle: message.handle, name: message.name, path: message.path,
                    resolves: refusal ? false : check?.resolves,
                    verdict: refusal || check?.verdict || check?.reason || 'This path could not be checked.',
                });
                return;
            }
        }
    }

    private post(message: ExtensionToWebviewMessage): void {
        if (this.disposed) { return; }
        void this.panel.webview.postMessage(message);
    }

    /** keepInspector: the user closed the tab while the app runs, so its toolbar can reopen the panel. */
    dispose(keepInspector = false): void {
        if (this.disposed) { return; }
        this.disposed = true;
        if (this.processId !== undefined) { DevToolsPanel.open.delete(this.processId); }
        else { DevToolsPanel.commentPanels.delete(DevToolsPanel.storeKey(this.sourceRoot)); }

        if (this.refreshTimer) {
            clearTimeout(this.refreshTimer);
            this.refreshTimer = undefined;
        }
        if (this.reactorRefreshTimer) {
            clearTimeout(this.reactorRefreshTimer);
            this.reactorRefreshTimer = undefined;
        }

        this.stopPropertyPoll();
        this.stopCaptionPoll();
        this.adoptedClient?.dispose();
        if (this.client) {
            const client = this.client;
            this.client = undefined;
            if (this.focusTracking) {
                this.focusTracking = false;
                void stopFollowingFocus(client);
            }
            if (keepInspector && this.connected && this.processId !== undefined) {
                DevToolsPanel.standBy(this.processId, client, this.sourceRoot, this.extensionUri, message => this.log(message));
            } else {
                void client.unregisterExternalInspector()
                    .finally(() => client.releaseOwnedState())
                    .finally(() => client.dispose());
            }
        }

        for (const disposable of this.disposables) {
            disposable.dispose();
        }
        this.disposables.length = 0;
        this.panel.dispose();
    }
}

/**
 * While any client subscribes to Focus, the engine selects and boxes each element that takes keyboard focus,
 * clicks included. So the panel subscribes only during Track keyboard focus, and clears the box when it stops.
 */
async function stopFollowingFocus(client: DevToolsClient): Promise<void> {
    await client.trySend('Focus.disable', {});
    await client.trySend('Selection.select', { handle: NO_HIGHLIGHT, owner: client.ownerToken });
}
