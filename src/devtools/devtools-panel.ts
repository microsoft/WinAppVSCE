/**
 * Hosts the WinUI DevTools webview and bridges it to a running app's engine.
 *
 * One panel owns one {@link DevToolsClient}. The webview renders the visual
 * tree and property grid; every protocol call is made here so the owner token
 * and the pipe stay in the extension host.
 */

import * as vscode from 'vscode';
import * as crypto from 'crypto';
import { DevToolsClient, DevToolsError } from './devtools-client';
import { getDevToolsWebviewContent } from './webview-content';
import {
    CommentPayload,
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
import { copySourcePath, openSourceLocation, revealSourceLocation } from './source-navigation';
import { annotateReactorTree, mergeReactorFacts, reactorAnnotationsOf, reactorComponentView, reactorEditProblem } from './reactor';
import { diagnoseBinding, resolveResource, restoreBinding } from './binding-handlers';
import { highlightTarget } from './overlay';
import { DevToolsCli } from './devtools-cli';
import { findTreeNode, replaceSubtree, subtreeRoot } from './tree-model';

/**
 * Depth requested from `VisualTree.enumerate`.
 *
 * The protocol returns the subtree in a single response, so an unbounded
 * request on a large app produces a very large payload. This depth covers
 * typical page structure; deeper levels load when a node is expanded.
 */
const DEFAULT_TREE_DEPTH = 12;

/** Coalescing window for `VisualTree.changed`, which can fire per-element. */
const TREE_REFRESH_DEBOUNCE_MS = 300;
/** A burst of Reactor renders reloads the Component section once. */
const REACTOR_REFRESH_DEBOUNCE_MS = 250;

/**
 * How often to re-read the comment list while the Comments tab is visible.
 * The protocol has no change event for comments, so this is the only way a
 * comment added from the overlay reaches the panel.
 */
const COMMENT_POLL_MS = 1500;

/** The protocol has no comment events, so the badge is refreshed this often while the tree tab is up. */
const COMMENT_BACKGROUND_POLL_MS = 6000;

/** New windows raise no protocol event, so the window list is re-read this often. */
const SURFACE_POLL_MS = 3000;

/** Window titles come from a CLI process, so they are re-read at most this often. */
const WINDOW_TITLE_REFRESH_MS = 10000;

/**
 * The engine builds a headless app's overlay with the toolbar shown. Builds the
 * panel causes are re-hidden; this window covers builds the engine attributes to nobody.
 */
const HEADLESS_SETTLE_MS = 5000;

/** The engine only emits `Property.changed` for DevTools writes, so app-driven changes are polled. */
const PROPERTY_POLL_MS = 1000;

/** Engine error code for a handle that no longer resolves (token `not-found`). */
const ENGINE_NOT_FOUND = -32009;

/**
 * Shapes of the parity-domain results we consume. These mirror the bundled
 * schema's `$defs`; only the fields the panel renders are declared.
 */
interface CommentListResult {
    comments?: {
        id: string;
        text: string;
        status?: string;
        element?: string;
        handle?: string;
        file?: string;
        uri?: string;
        line?: number;
        anchor?: string;
        placed?: boolean;
    }[];
}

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
    toolbarOwner?: string;
    origin?: string | null;
}

/** Explains a raw-tree fallback; shown instead of an empty tree. */
const RAW_TREE_NOTICE = 'This app has no XAML source information (DevTools was not on when it started), '
    + 'so Just my XAML has nothing to match. Showing the full visual tree.';

/** Engine events name their cause by connection id; older builds used the owner token. */
function isOwnOrigin(client: DevToolsClient, origin: string | null | undefined): boolean {
    return !!origin && (origin === client.info?.connectionId || origin === client.ownerToken);
}

export class DevToolsPanel {
    private static readonly viewType = 'winapp.devToolsPanel';

    /** Panels keyed by process id so a second launch reuses nothing stale. */
    private static readonly open = new Map<number, DevToolsPanel>();
    private static readonly commentPanels = new Map<string, DevToolsPanel>();
    /** Source roots of apps a panel was opened for, so a closed panel reopens on the same project. */
    private static readonly sourceRoots = new Map<number, string>();

    private readonly disposables: vscode.Disposable[] = [];
    private client: DevToolsClient | undefined;
    private refreshTimer: NodeJS.Timeout | undefined;
    private authoredOnly = true;
    private fullTree = false;
    private selectedHandle: string | undefined;
    private focusTracking = false;
    private layoutOn = false;
    private disposed = false;
    private commentPoll: NodeJS.Timeout | undefined;
    private propertyPoll: NodeJS.Timeout | undefined;
    private propertyPollBusy = false;
    private lastPropsKey: string | undefined;
    private commentsVisible = false;
    private lastCommentsJson = '';
    private lastTree: VisualNode[] = [];
    private readonly cli: DevToolsCli;
    private connected = false;
    private connecting = false;
    private ended = false;
    private treeRevision = 0;
    private readonly expanding = new Set<string>();
    private refreshingComments = false;
    private readonly bindingInspections = new Map<string, Promise<ExtensionToWebviewMessage>>();
    /** The engine's undo steps back to each edited property's original value, keyed like bindingInspections. */
    private readonly editUndo = new Map<string, EditUndoStep[]>();
    /** True while the authored tree is empty and the raw tree is shown in its place. */
    private rawFallback = false;
    /** Whether the app uses Microsoft.UI.Reactor; unknown until the first tree read. */
    private reactorPresent: boolean | undefined;
    private reactorRefreshTimer: NodeJS.Timeout | undefined;
    private keepToolbarHidden = false;
    private connectedAt = 0;
    private surfacePoll: NodeJS.Timeout | undefined;
    private readonly windowTitles = new Map<string, string>();
    private windowTitlesAt = 0;
    private lastSurfacesJson = '';
    private commentTicks = 0;
    /** CLI view of each comment (current line, placement reason), keyed by id. */
    private commentDetails = new Map<string, CommentPayload>();
    private commentDetailsStale = true;
    private lastLiveCommentsJson = '';
    private lastLayoutJson = '';

    /** Shared across panels so protocol noise lands in one place. */
    private static output: vscode.OutputChannel | undefined;

    private log(message: string): void {
        if (!DevToolsPanel.output) {
            DevToolsPanel.output = vscode.window.createOutputChannel('WinUI DevTools');
        }
        DevToolsPanel.output.appendLine(`[${new Date().toISOString()}] pid ${this.processId}: ${message}`);
    }

    private constructor(
        private readonly panel: vscode.WebviewPanel,
        private readonly processId: number | undefined,
        private readonly extensionUri: vscode.Uri,
        private readonly sourceRoot: string,
    ) {
        this.cli = new DevToolsCli(extensionUri.fsPath, message => this.log(message));
        this.panel.webview.html = getDevToolsWebviewContent(
            this.panel.webview,
            crypto.randomBytes(16).toString('hex'),
        );

        this.panel.onDidDispose(() => this.dispose(), null, this.disposables);
        this.panel.webview.onDidReceiveMessage(
            (message: WebviewToExtensionMessage) => void this.handleMessage(message),
            null,
            this.disposables,
        );
        // Editing XAML moves declarations, so comment lines are re-resolved on the next read.
        vscode.workspace.onDidSaveTextDocument(document => {
            if (/\.xaml$/i.test(document.fileName)) {
                this.commentDetailsStale = true;
                if (this.commentsVisible) { void this.refreshComments(true).catch(error => this.reportError(error)); }
            }
        }, null, this.disposables);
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
        viewColumn: vscode.ViewColumn = vscode.ViewColumn.Active,
        sourceRoot = vscode.workspace.workspaceFolders?.[0]?.uri.fsPath ?? extensionUri.fsPath,
    ): Promise<DevToolsPanel> {
        const existing = DevToolsPanel.open.get(processId);
        if (existing && !existing.disposed && !existing.ended) {
            // Reveal it where the user put it; a column here would move it into that editor group.
            existing.panel.reveal(undefined, false);
            return existing;
        }
        existing?.dispose();
        // A relaunch gets a new PID; the previous run's disconnected panel is now just a stale tab.
        for (const stale of [...DevToolsPanel.open.values()]) {
            if (stale.ended && stale.sourceRoot.toLowerCase() === sourceRoot.toLowerCase()) { stale.dispose(); }
        }

        const panel = vscode.window.createWebviewPanel(
            DevToolsPanel.viewType,
            'WinUI DevTools',
            { viewColumn, preserveFocus: true },
            {
                enableScripts: true,
                retainContextWhenHidden: true,
                localResourceRoots: [vscode.Uri.joinPath(extensionUri, 'images')],
            },
        );

        const instance = new DevToolsPanel(panel, processId, extensionUri, sourceRoot);
        DevToolsPanel.open.set(processId, instance);
        DevToolsPanel.sourceRoots.set(processId, sourceRoot);
        return instance;
    }

    static knownSourceRoot(processId: number): string | undefined {
        return DevToolsPanel.sourceRoots.get(processId);
    }


    /** Closes the panel for a process, if one is open. */
    static closeFor(processId: number): void {
        DevToolsPanel.open.get(processId)?.dispose();
    }

    /** The panel's pick shortcut; a contributed keybinding so it never also opens VS Code UI. */
    static togglePickInActive(): void {
        for (const instance of DevToolsPanel.open.values()) {
            if (instance.panel.active) { instance.post({ type: 'togglePick' }); return; }
        }
    }

    static async showComments(extensionUri: vscode.Uri, sourceRoot: string): Promise<DevToolsPanel> {
        const key = sourceRoot.toLowerCase();
        const existing = DevToolsPanel.commentPanels.get(key);
        if (existing && !existing.disposed) {
            existing.panel.reveal(undefined, false);
            existing.post({ type: 'showComments' });
            await existing.refreshComments();
            return existing;
        }
        const panel = vscode.window.createWebviewPanel(
            DevToolsPanel.viewType, 'WinUI DevTools Comments',
            { viewColumn: vscode.ViewColumn.Active, preserveFocus: false },
            { enableScripts: true, retainContextWhenHidden: true, localResourceRoots: [] },
        );
        const instance = new DevToolsPanel(panel, undefined, extensionUri, sourceRoot);
        DevToolsPanel.commentPanels.set(key, instance);
        return instance;
    }

    /** The app owns the pipe, but the workspace owns its saved comments. */
    static disconnectFor(processId: number): void {
        const instance = DevToolsPanel.open.get(processId);
        if (instance) { instance.disconnect(); }
    }

    static disposeAll(): void {
        for (const instance of [...DevToolsPanel.open.values(), ...DevToolsPanel.commentPanels.values()]) {
            instance.dispose();
        }
        DevToolsPanel.output?.dispose();
        DevToolsPanel.output = undefined;
    }

    private disconnect(): void {
        this.ended = true;
        this.connected = false;
        this.treeRevision++;
        this.client?.dispose();
        this.client = undefined;
        this.lastTree = [];
        this.selectedHandle = undefined;
        this.post({ type: 'status', status: { state: 'disconnected', message: 'App disconnected. Saved comments remain available.' } });
        if (this.commentsVisible) {
            void this.refreshComments().catch(error => this.reportError(error));
        }
    }

    private reportError(error: unknown): void {
        const message = error instanceof Error ? error.message : String(error);
        this.log(message);
        this.post({ type: 'status', status: { state: 'error', message } });
    }

    // -----------------------------------------------------------------------

    /** Connects to the engine and performs the initial load. */
    private async connect(): Promise<void> {
        if (this.connecting || this.connected || this.disposed) { return; }
        if (this.processId === undefined || this.ended) {
            this.post({ type: 'status', status: { state: 'disconnected', message: 'Saved workspace comments - no running app required.' } });
            this.post({ type: 'showComments' });
            await this.refreshComments();
            return;
        }
        this.connecting = true;
        this.reactorPresent = undefined;
        this.post({ type: 'status', status: { state: 'connecting', processId: this.processId } });

        try {
            this.client = await DevToolsClient.connect(this.processId);
        } catch (err) {
            const message = err instanceof Error ? err.message : String(err);
            this.post({ type: 'status', status: { state: 'error', message } });
            return;
        } finally {
            this.connecting = false;
        }

        if (this.disposed || this.ended) {
            this.client.dispose();
            this.client = undefined;
            return;
        }

        const info = this.client.info;
        this.connected = true;
        this.post({
            type: 'status',
            status: {
                state: 'connected',
                processId: this.processId,
                protocolVersion: info?.protocolVersion,
                experimental: info?.experimental,
            },
        });

        this.post({
            type: 'capabilities',
            canEdit: this.client.canMutate && this.client.supports('HotReload.setProperty'),
            canPick: this.client.supports('Selection.arm'),
            canHighlight: this.client.supports('Overlay.highlight'),
        });

        this.registerEventHandlers(this.client);
        if (!this.client.supports('Inspector.registerExternal')) {
            this.reportError(new DevToolsError(
                'This winapp DevTools build cannot route the native inspector to Visual Studio Code.'
            ));
        } else {
            try {
                await this.client.registerExternalInspector('Visual Studio Code');
            } catch (error) {
                this.reportError(error);
            }
        }
        // Read before the event streams start: enabling them can itself build a headless app's overlay.
        const overlay = await this.client.trySend<OverlayStateEvent>('Overlay.getState', {});
        this.keepToolbarHidden = overlay?.toolbarVisible === false;
        this.connectedAt = Date.now();
        await this.client.enableEventStreams();
        if (this.keepToolbarHidden) {
            const now = await this.client.trySend<OverlayStateEvent>('Overlay.getState', {});
            if (now) { this.onOverlayStateChanged(this.client, now); }
        }
        this.startPropertyPoll();
        this.startSurfacePoll();
        this.startCommentPoll();

        await this.refreshTree();
        await this.refreshSurfaces();
        await this.refreshComments();
    }

    /**
     * Keeps a headless app's toolbar hidden when the panel's own overlay use builds it.
     * A toolbar the user brings back (Ctrl+Shift+F12) is left alone.
     */
    private onOverlayStateChanged(client: DevToolsClient, state: OverlayStateEvent): void {
        if (!this.keepToolbarHidden || state.toolbarVisible !== true) { return; }
        // The engine attributes events to its connection id; older builds used the owner token.
        const ours = isOwnOrigin(client, state.origin) || isOwnOrigin(client, state.toolbarOwner);
        const settling = !state.origin && Date.now() - this.connectedAt < HEADLESS_SETTLE_MS;
        if (!ours && !settling) {
            this.keepToolbarHidden = false;
            return;
        }
        void client.trySend('Overlay.hide', { owner: client.ownerToken });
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
            void this.revealPickedElement(handle).catch(error => this.reportError(error));
        });

        client.on('Inspector.openRequested', (payload) => {
            const request = payload as InspectorOpenRequestedEvent;
            this.panel.reveal(this.panel.viewColumn, false);
            if (request.view === 'comments') {
                this.post({ type: 'showComments' });
                void this.refreshComments().catch(error => this.reportError(error));
            } else if (request.handle) {
                void this.revealPickedElement(request.handle).catch(error => this.reportError(error));
            } else {
                this.post({ type: 'showInspect' });
            }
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
            this.selectedHandle = focus.handle;
            this.post({
                type: 'focusChanged',
                handle: focus.handle,
                label: focus.name || focus.type,
            });
            void this.loadProperties(focus.handle);
        });

        client.on('closed', (err?: Error) => {
            if (err) { this.log(err.message); }
            this.disconnect();
        });
    }

    private async revealPickedElement(handle: string, revealPanel = true, keepView = false): Promise<void> {
        this.selectedHandle = handle;
        if (revealPanel) { this.panel.reveal(this.panel.viewColumn, false); }
        if (!findTreeNode(this.lastTree, handle)) {
            const client = this.client;
            if (!client) { return; }
            const revision = this.treeRevision;
            const result = await client.send<VisualTreeEnumerateResult>('VisualTree.enumerate', {
                rootHandle: handle, authored: false, depth: DEFAULT_TREE_DEPTH, annotate: this.reactorPresent === true,
            });
            if (revision !== this.treeRevision || this.selectedHandle !== handle) { return; }
            // A picked template part may be outside the authored tree. Keep it
            // as an explicit additional root instead of silently hiding it.
            if (!findTreeNode(this.lastTree, handle)) {
                const root = subtreeRoot(result, handle);
                annotateReactorTree([root], reactorAnnotationsOf(result));
                this.lastTree.push(root);
            }
            this.postTree();
        }
        if (this.selectedHandle !== handle) { return; }
        if (revealPanel) { this.post({ type: 'selectHandle', handle, keepView }); }
        await this.loadProperties(handle);
    }

    private postTree(): void {
        this.post({
            type: 'tree',
            tree: {
                nodes: this.lastTree,
                authored: this.authoredOnly,
                notice: this.rawFallback ? RAW_TREE_NOTICE : undefined,
                reactor: this.reactorPresent === true,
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
            });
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

    /** A stale handle must not silently retarget a draft to a reused name. */
    private async addComment(
        client: DevToolsClient,
        handle: string,
        text: string,
    ): Promise<string | undefined> {
        if (!client.supports('Comment.add')) {
            return 'This app\u2019s DevTools engine does not support UI comments.';
        }

        try {
            await client.send('Comment.add', { handle, text });
            return undefined;
        } catch (err) {
            const message = err instanceof Error ? err.message : String(err);
            // The engine's failure is generic; the store itself says why (read-only, corrupt).
            const problem = await this.cli.commentStoreProblem(this.sourceRoot).catch(() => undefined);
            return problem ? `${problem} The comment was not saved.` : message;
        }
    }

    /**
     * The protocol cannot replace a comment, so Edit uses the CLI writer, as the window does. With --app the CLI
     * writes to the app's own project store, where Comment.add wrote it; the workspace may be another folder.
     */
    private async editComment(handle: string, id: string, text: string): Promise<string | undefined> {
        if (this.processId === undefined) { return 'Not connected to the app, so the comment cannot be anchored.'; }
        try {
            await this.cli.run(['devtools', 'comments', 'add', '--from-element', handle, '--app', String(this.processId),
                '-t', text, '--id', id], this.sourceRoot);
            return undefined;
        } catch (err) {
            return err instanceof Error ? err.message : String(err);
        }
    }

    /**
     * The protocol has no `Comment.changed` event, so a comment added from the
     * overlay would never reach the panel. The list is polled quickly while the
     * Comments tab is on screen and slowly otherwise, so the tab badge stays current.
     */
    private startCommentPoll(): void {
        if (this.commentPoll) { return; }
        const slowEvery = Math.max(1, Math.round(COMMENT_BACKGROUND_POLL_MS / COMMENT_POLL_MS));
        this.commentPoll = setInterval(() => {
            // Offline, the list comes from a CLI process; it is re-read on open, tab switch, edits and XAML saves instead.
            if (this.disposed || !this.panel.visible || !this.connected) { return; }
            if (!this.commentsVisible && ++this.commentTicks % slowEvery !== 0) { return; }
            void this.refreshComments(false).catch(error => this.reportError(error));
        }, COMMENT_POLL_MS);
    }

    private startPropertyPoll(): void {
        if (this.propertyPoll) { return; }
        this.propertyPoll = setInterval(() => {
            const handle = this.selectedHandle;
            if (!handle || this.propertyPollBusy || this.disposed || !this.connected || !this.panel.visible) { return; }
            this.propertyPollBusy = true;
            void this.loadProperties(handle, true)
                .then(() => this.refreshLayout(handle))
                .finally(() => { this.propertyPollBusy = false; });
        }, PROPERTY_POLL_MS);
    }

    /** A window resize re-lays out the element without any event, so the adorner numbers are polled too. */
    private async refreshLayout(handle: string): Promise<void> {
        const client = this.client;
        if (!this.layoutOn || !client || this.selectedHandle !== handle) { return; }
        const layout = await client.trySend('Layout.get', { handle });
        if (!layout || this.selectedHandle !== handle || !this.layoutOn) { return; }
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

    private stopCommentPoll(): void {
        if (!this.commentPoll) { return; }
        clearInterval(this.commentPoll);
        this.commentPoll = undefined;
    }

    /**
     * UI comments live in the repo, not in the app, so the list is pulled on
     * demand rather than mirrored; a second DevTools client may have changed it.
     */
    private async refreshComments(force = true): Promise<void> {
        const client = this.client;
        if (this.disposed || this.refreshingComments) { return; }
        this.refreshingComments = true;
        try {
            let comments: CommentPayload[];
            let storeError: string | undefined;
            if (client && this.connected) {
                comments = (await client.send<CommentListResult>('Comment.list', {})).comments?.map(row => ({
                    id: row.id,
                    text: row.text,
                    status: row.status,
                    element: row.element,
                    // An off-screen comment's handle is "0", which selects nothing.
                    handle: row.placed && row.handle && row.handle !== '0' ? row.handle : undefined,
                    anchored: !!row.anchor,
                    file: row.file || row.uri,
                    line: row.line,
                })) ?? [];
                if (!this.connected) { return; }
                const changed = JSON.stringify(comments) !== this.lastLiveCommentsJson;
                this.lastLiveCommentsJson = JSON.stringify(comments);
                if (force || changed || this.commentDetailsStale) {
                    await this.loadCommentDetails();
                }
                // The engine reports where a comment was made; the CLI knows where that element is now.
                comments = comments.map(comment => {
                    const detail = this.commentDetails.get(comment.id);
                    return detail ? {
                        ...comment,
                        file: detail.file ?? comment.file,
                        line: detail.line ?? comment.line,
                        requiresConfirmation: detail.requiresConfirmation,
                        diagnostic: !comment.handle || detail.requiresConfirmation ? detail.diagnostic : undefined,
                    } : comment;
                });
            } else {
                try {
                    comments = await this.cli.comments(this.sourceRoot);
                } catch (error) {
                    comments = [];
                    storeError = error instanceof Error ? error.message : String(error);
                }
            }
            // Ignore a live response that raced the disconnect. The next read
            // must come from disk and must not resurrect process-local handles.
            if (client && !this.connected) { return; }
            if (storeError) { comments = []; }
            const json = JSON.stringify([comments, storeError]);
            if (!force && json === this.lastCommentsJson) { return; }
            this.lastCommentsJson = json;
            this.post({ type: 'comments', comments, storeError });
        } finally {
            this.refreshingComments = false;
        }
    }

    /**
     * Re-reads the CLI's view of the store (current lines, placement notes). The
     * engine's list stays authoritative while connected, so a failed read only keeps the old details.
     */
    private async loadCommentDetails(): Promise<void> {
        this.commentDetailsStale = false;
        try {
            const details = await this.cli.comments(this.sourceRoot);
            this.commentDetails = new Map(details.map(detail => [detail.id, detail]));
        } catch (error) {
            this.log(`Reading saved comment details failed: ${error instanceof Error ? error.message : String(error)}`);
        }
    }

    /**
     * Fetches one-line captions for the rows the webview currently shows.
     *
     * `VisualTree.enumerate` carries no caption, so without this the tree reads
     * as a column of bare type names and you cannot tell two Buttons apart. The
     * webview asks only for what is on screen, because a caption costs a live
     * read of the element.
     */
    private async sendPreviews(handles: string[]): Promise<void> {
        const client = this.client;
        if (!client || this.disposed || handles.length === 0) { return; }
        if (!client.supports('VisualTree.getPreviews')) { return; }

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

    private async refreshSurfaces(): Promise<void> {
        const client = this.client;
        if (!client || this.disposed) { return; }

        const result = await client.trySend('Surface.list', {}) as SurfaceListResult | undefined;
        if (!result || this.client !== client) { return; }
        const surfaces = result.surfaces ?? [];
        // HWNDs mean nothing to a person; titles only matter once there is a choice to make.
        const untitled = surfaces.some(entry => entry.window && !this.windowTitles.has(entry.window));
        if (surfaces.length > 1 && untitled && this.processId !== undefined
            && Date.now() - this.windowTitlesAt >= WINDOW_TITLE_REFRESH_MS) {
            this.windowTitlesAt = Date.now();
            for (const [hwnd, title] of await this.cli.windowTitles(this.processId, this.sourceRoot)) {
                this.windowTitles.set(hwnd, title);
            }
            if (this.client !== client || this.disposed) { return; }
        }
        const payload = surfaces.map((entry, index) => ({
            id: entry.name,
            title: (entry.window && this.windowTitles.get(entry.window)) || `Window ${index + 1}`,
            active: entry.active,
        }));
        const json = JSON.stringify(payload);
        if (json === this.lastSurfacesJson) { return; }
        this.lastSurfacesJson = json;
        this.post({ type: 'surfaces', surfaces: payload });
    }

    private startSurfacePoll(): void {
        if (this.surfacePoll) { return; }
        this.surfacePoll = setInterval(() => {
            if (this.disposed || !this.connected || !this.panel.visible) { return; }
            this.post({ type: 'refreshCaptions' });
            void this.refreshSurfaces().catch(error => this.log(`Surface.list failed: ${error}`));
        }, SURFACE_POLL_MS);
    }

    private stopSurfacePoll(): void {
        if (!this.surfacePoll) { return; }
        clearInterval(this.surfacePoll);
        this.surfacePoll = undefined;
    }

    /** Coalesces bursts of tree-change events into a single reload. */    private scheduleTreeRefresh(): void {
        if (this.refreshTimer) { clearTimeout(this.refreshTimer); }
        this.refreshTimer = setTimeout(() => {
            this.refreshTimer = undefined;
            void this.refreshTree();
        }, TREE_REFRESH_DEBOUNCE_MS);
    }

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
            });
            let result = await enumerate(this.authoredOnly);
            let nodes = normalizeEnumerateResult(result);
            let rawFallback = false;
            if (this.authoredOnly && nodes.length === 0) {
                // No source information (attached late) leaves nothing "authored"; an empty tree explains nothing.
                const raw = await enumerate(false);
                rawFallback = normalizeEnumerateResult(raw).length > 0;
                if (rawFallback) { result = raw; nodes = normalizeEnumerateResult(raw); }
            }
            if (revision !== this.treeRevision) { return; }
            const annotations = reactorAnnotationsOf(result);
            if (this.reactorPresent === undefined) {
                this.reactorPresent = annotations?.present === true;
                if (this.reactorPresent) { await client.trySend('Reactor.enable', {}); }
            }
            annotateReactorTree(nodes, annotations);
            this.rawFallback = rawFallback;
            this.lastTree = nodes;
            this.postTree();
            void this.refreshSurfaces().catch(error => this.log(`Surface.list failed: ${error}`));
            if (this.selectedHandle && !findTreeNode(nodes, this.selectedHandle)) {
                await this.revealPickedElement(this.selectedHandle, false);
            }
        } catch (err) {
            if (this.disposed) { return; }
            const message = err instanceof Error ? err.message : String(err);
            this.post({ type: 'status', status: { state: 'error', message } });
        }
    }

    /** An edit saved to an element the user has since left must not pull the panel back to it. */
    private async reloadIfSelected(handle: string): Promise<void> {
        if (this.selectedHandle !== handle) { return; }
        await this.loadProperties(handle);
    }

    /** Resource.assign, Binding.install and Binding.writeSource share one shape: an edit with undo steps. */
    private async runEdit(
        client: DevToolsClient,
        message: { handle: string; name: string; firstEdit: boolean },
        method: string,
        params: Record<string, unknown>,
    ): Promise<void> {
        const key = JSON.stringify([message.handle, message.name]);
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
        } catch (err) {
            const detail = err instanceof DevToolsError ? err.message : String(err);
            this.post({ type: 'setPropertyFailed', handle: message.handle, name: message.name });
            // A refused path is explained in the binding editor, next to the path, as the window does.
            if (method === 'Binding.install' && err instanceof DevToolsError) {
                this.post({ type: 'bindingRefused', handle: message.handle, name: message.name, path: String(params.path ?? ''), message: detail });
            } else {
                void vscode.window.showWarningMessage(`Could not change ${message.name}: ${detail}`);
            }
        }
        await this.reloadIfSelected(message.handle);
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
            void vscode.window.showWarningMessage(`Could not write ${name} to its source: ${detail}`);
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
        await this.reloadIfSelected(handle);
    }

    private async loadProperties(handle: string, onlyIfChanged = false): Promise<void> {
        const client = this.client;
        if (!client || this.disposed) { return; }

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
                canEdit: client.canMutate && client.supports('HotReload.setProperty'),
                references,
                reactor: this.reactorPresent ? {
                    component: reactorComponentView(component, element),
                    canEdit: client.canMutate,
                } : undefined,
            };
            this.post({ type: 'properties', properties: payload });
        } catch (err) {
            if (this.disposed) { return; }
            if (this.selectedHandle !== handle || !this.connected) { return; }
            if (err instanceof DevToolsError && err.code === ENGINE_NOT_FOUND) {
                this.selectedHandle = undefined;
                this.lastPropsKey = undefined;
                this.post({ type: 'propertiesError', handle, message: 'This element is no longer in the app. Select another element.' });
                return;
            }
            const message = err instanceof Error ? err.message : String(err);
            this.post({ type: 'propertiesError', handle, message });
        }
    }

    /** Asks the engine where an element was declared, preferring authored coordinates. */
    private async resolveSource(handle: string): Promise<SourceLocation | undefined> {
        const client = this.client;
        if (!client) { return undefined; }

        const result = await client.trySend<SourceResult>('Source.get', { handle });
        if (!result) { return undefined; }

        const file = result.authoredFileName || result.fileName;
        if (!file) { return undefined; }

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

        switch (message.type) {
            case 'ready':
                await this.connect();
                return;

            case 'refreshTree':
                this.authoredOnly = message.authored;
                await this.refreshTree();
                return;

            case 'selectNode':
                this.selectedHandle = message.handle;
                await this.loadProperties(message.handle);
                if (this.selectedHandle !== message.handle) { return; }
                if (this.layoutOn) {
                    const layout = await client?.trySend('Layout.get', { handle: message.handle });
                    if (this.selectedHandle !== message.handle) { return; }
                    if (layout) { this.post({ type: 'layout', layout: layout as never }); }
                }
                if (client?.supports('Overlay.highlight')) {
                    await client.trySend('Overlay.highlight', {
                        handle: message.handle,
                        owner: client.ownerToken,
                    });
                }
                if (this.selectedHandle !== message.handle) { return; }
                if (client?.supports('Selection.select')) {
                    const result = await client.trySend<{ selected: boolean }>('Selection.select', {
                        handle: message.handle, owner: client.ownerToken,
                    });
                    if (!result?.selected) {
                        this.reportError(new Error('The app selection could not be synchronized. See the WinUI DevTools output for details.'));
                    }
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

            case 'toggleFocusTracking':
                this.focusTracking = message.armed;
                return;

            case 'toggleLayout':
                this.layoutOn = message.armed;
                if (!client) { return; }
                await client.trySend('Overlay.layout', {
                    set: message.armed ? 'on' : 'off',
                    owner: client.ownerToken,
                });
                if (message.armed && message.handle) {
                    const layout = await client.trySend('Layout.get', { handle: message.handle });
                    if (layout) { this.post({ type: 'layout', layout: layout as never }); }
                }
                return;

            case 'setSurface':
                if (!client) { return; }
                await client.trySend('Surface.setActive', {
                    name: message.surface,
                    owner: client.ownerToken,
                });
                await this.refreshSurfaces();
                await this.refreshTree();
                return;

            case 'requestPreviews':
                await this.sendPreviews(message.handles ?? []);
                return;

            case 'loadComments':
                this.commentsVisible = true;
                this.startCommentPoll();
                await this.refreshComments(true);
                return;

            case 'commentsHidden':
                this.commentsVisible = false;
                return;

            case 'addComment': {
                if (!client) {
                    this.post({ type: 'commentError', requestId: message.requestId, message: 'Not connected to the app, so the comment cannot be anchored.' });
                    return;
                }
                const failure = message.id
                    ? await this.editComment(message.handle, message.id, message.text)
                    : await this.addComment(client, message.handle, message.text);
                if (failure) {
                    this.log(`Comment.add failed: ${failure}`);
                    this.post({ type: 'commentError', requestId: message.requestId, message: failure });
                } else {
                    this.post({ type: 'commentAdded', requestId: message.requestId });
                }
                await this.refreshComments(true);
                return;
            }

            case 'resolveComment':
                try {
                    if (client && this.connected) {
                        await client.send('Comment.resolve', { id: message.id });
                    } else {
                        await this.cli.changeComment(this.sourceRoot, message.id, 'resolve');
                    }
                    this.post({ type: 'commentResolved', id: message.id });
                } catch (err) {
                    const text = err instanceof Error ? err.message : String(err);
                    this.log(`Comment.resolve failed: ${text}`);
                    this.post({ type: 'commentError', message: text });
                }
                await this.refreshComments(true);
                return;

            case 'deleteComment':
                try {
                    if (client && this.connected) {
                        await client.send('Comment.delete', { id: message.id });
                    } else {
                        await this.cli.changeComment(this.sourceRoot, message.id, 'delete');
                    }
                } catch (err) {
                    const text = err instanceof Error ? err.message : String(err);
                    this.log(`Comment.delete failed: ${text}`);
                    this.post({ type: 'commentError', message: text });
                }
                await this.refreshComments(true);
                return;

            case 'diagnoseBinding': {
                if (!client) { return; }
                const key = JSON.stringify([message.handle, message.name]);
                let pending = this.bindingInspections.get(key);
                if (!pending) {
                    pending = diagnoseBinding(client, message.handle, message.name);
                    this.bindingInspections.set(key, pending);
                }
                try { this.post(await pending); }
                finally {
                    if (this.bindingInspections.get(key) === pending) { this.bindingInspections.delete(key); }
                }
                return;
            }

            case 'restoreBinding': {
                if (!client) { return; }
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

            case 'goToSource':
                await openSourceLocation(message.file, message.line, message.column, this.sourceRoot, this.panel.viewColumn);
                return;

            case 'revealSource':
                await revealSourceLocation(message.file, this.sourceRoot);
                return;

            case 'copySourcePath':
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
                    void vscode.window.showWarningMessage(`Could not set ${message.name}: ${detail}`);
                    this.post({ type: 'setPropertyFailed', handle: message.handle, name: message.name });
                }
                await this.reloadIfSelected(message.handle);
                return;
            }

            case 'clearProperty':
                if (!client) { return; }
                await client.trySend('HotReload.clearProperty', {
                    handle: message.handle,
                    prop: message.name,
                });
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

    dispose(): void {
        if (this.disposed) { return; }
        this.disposed = true;
        if (this.processId !== undefined) { DevToolsPanel.open.delete(this.processId); }
        else { DevToolsPanel.commentPanels.delete(this.sourceRoot.toLowerCase()); }

        if (this.refreshTimer) {
            clearTimeout(this.refreshTimer);
            this.refreshTimer = undefined;
        }
        if (this.reactorRefreshTimer) {
            clearTimeout(this.reactorRefreshTimer);
            this.reactorRefreshTimer = undefined;
        }

        this.stopCommentPoll();
        this.stopPropertyPoll();
        this.stopSurfacePoll();
        if (this.client) {
            const client = this.client;
            this.client = undefined;
            void client.unregisterExternalInspector()
                .finally(() => client.releaseOwnedState())
                .finally(() => client.dispose());
        }

        for (const disposable of this.disposables) {
            disposable.dispose();
        }
        this.disposables.length = 0;
        this.panel.dispose();
    }
}
