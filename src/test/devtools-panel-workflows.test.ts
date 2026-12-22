import { test } from 'node:test';
import * as assert from 'node:assert/strict';
import * as fs from 'fs';
import * as os from 'os';
import * as path from 'path';
import type * as vscode from 'vscode';
import { FakeDevToolsEngine } from './helpers/fake-devtools-engine';
import { USED_METHODS } from '../devtools/protocol';
import { DevToolsCli } from '../devtools/devtools-cli';
import type { ExtensionToWebviewMessage, WebviewToExtensionMessage } from '../devtools/devtools-types';

const disposable = { dispose() {} };
class Panel {
    viewColumn = 1;
    visible = false;
    title = '';
    showOptions: { viewColumn?: number } | undefined;
    messages: ExtensionToWebviewMessage[] = [];
    reveals: unknown[][] = [];
    receive: (message: WebviewToExtensionMessage) => void = () => { throw new Error('No message handler'); };
    onDispose: (() => void) | undefined;
    webview = {
        html: '', cspSource: 'vscode-webview://test',
        onDidReceiveMessage: (handler: typeof this.receive) => { this.receive = handler; return disposable; },
        postMessage: (message: ExtensionToWebviewMessage) => { this.messages.push(message); return Promise.resolve(true); },
    };
    onDidDispose(handler: () => void) { this.onDispose = handler; return disposable; }
    reveal(...args: unknown[]) { this.reveals.push(args); }
    dispose() { const handler = this.onDispose; this.onDispose = undefined; handler?.(); }
}

const panels: Panel[] = [];
const shownDocuments: Record<string, unknown>[] = [];
const uri = (fsPath: string) => ({ fsPath, toString: () => fsPath });
const registered = new Map<string, () => Promise<void>>();
let projects: ReturnType<typeof uri>[] = [];
let commentStores: ReturnType<typeof uri>[] = [];
const executed: string[] = [];
const quickPicks: unknown[][] = [];
const infos: string[] = [];
/** The answer to a modal confirmation, such as Delete. */
let confirmAnswer: string | undefined = 'Delete';
const findExcludes: string[] = [];
const watchedFolders: string[] = [];
const watcher = (pattern: { base: { fsPath: string } }) => (watchedFolders.push(pattern.base.fsPath), { onDidChange: () => disposable, onDidCreate: () => disposable, onDidDelete: () => disposable, dispose() {} });
const trackerFactories: vscode.DebugAdapterTrackerFactory[] = [];
const stub = {
    ViewColumn: { Active: -1, Beside: -2 },
    ProgressLocation: { Notification: 15 },
    debug: {
        registerDebugAdapterTrackerFactory: (_type: string, factory: vscode.DebugAdapterTrackerFactory) => { trackerFactories.push(factory); return disposable; },
    },
    Uri: { file: uri, joinPath: (base: { fsPath: string }, ...parts: string[]) => uri(path.join(base.fsPath, ...parts)) },
    RelativePattern: class { constructor(readonly base: unknown, readonly pattern: string) {} },
    TabInputWebview: class { constructor(readonly viewType: string) {} },
    Range: class { constructor(readonly startLine: number, readonly startColumn: number, readonly endLine: number, readonly endColumn: number) {} },
    workspace: {
        workspaceFolders: [], isTrusted: true, fs: { stat: async () => ({}) },
        findFiles: async (glob: string, exclude?: string) => {
            if (!glob.includes('ui-comments')) { return projects; }
            findExcludes.push(exclude ?? '');
            return commentStores;
        },
        getConfiguration: () => ({ get: () => undefined }),
        onDidSaveTextDocument: () => disposable,
        createFileSystemWatcher: watcher,
    },
    commands: {
        registerCommand: (name: string, handler: () => Promise<void>) => { registered.set(name, handler); return disposable; },
        executeCommand: async (name: string) => { executed.push(name); },
    },
    window: {
        createWebviewPanel: (_type: string, title: string, showOptions: { viewColumn?: number }) => {
            const panel = new Panel();
            panel.title = title;
            panel.showOptions = showOptions;
            panels.push(panel);
            return panel;
        },
        registerWebviewPanelSerializer: () => disposable,
        createOutputChannel: () => ({ appendLine() {}, dispose() {} }),
        showTextDocument: async (_target: unknown, options: Record<string, unknown>) => { shownDocuments.push(options); },
        showWarningMessage: async (_message: string, options?: { modal?: boolean }) => options?.modal ? confirmAnswer : undefined,
        showErrorMessage: async () => undefined,
        showQuickPick: async (items: unknown[]) => { quickPicks.push(items); return items[0]; },
        showInformationMessage: async (message: string) => { infos.push(message); return undefined; },
        withProgress: (_options: unknown, task: () => Promise<unknown>) => task(),
    },
};

// Only the VS Code boundary is replaced. The panel and its JSON-RPC client run
// unchanged, against the real named-pipe fake engine.
const loader = require('node:module') as {
    _load: (request: string, parent: unknown, isMain: boolean) => unknown;
};
const originalLoad = loader._load;
let panelModule: typeof import('../devtools/devtools-panel');
let sourceModule: typeof import('../devtools/source-navigation');
let commandsModule: typeof import('../devtools/commands');
let debugPauseModule: typeof import('../devtools/debug-pause');
try {
    loader._load = (request, parent, isMain) => request === 'vscode'
        ? stub : originalLoad(request, parent, isMain);
    panelModule = require('../devtools/devtools-panel');
    sourceModule = require('../devtools/source-navigation');
    commandsModule = require('../devtools/commands');
    debugPauseModule = require('../devtools/debug-pause');
} finally {
    loader._load = originalLoad;
}
const { DevToolsPanel, treeTotal, withoutException } = panelModule;
const extensionUri = uri(process.cwd()) as vscode.Uri;
// The panel enriches live comments from the CLI; tests that care mock these per test.
DevToolsCli.prototype.comments = async () => [];
DevToolsCli.prototype.windowTitles = async () => new Map();
DevToolsCli.prototype.commentStoreProblem = async () => undefined;

async function until(predicate: () => boolean): Promise<void> {
    const deadline = Date.now() + 5000;
    while (!predicate()) {
        if (Date.now() >= deadline) { throw new Error('Timed out waiting for panel result'); }
        await new Promise(resolve => setTimeout(resolve, 10));
    }
}

/** The tracker VS Code would create for a debug session attached to processId. */
function debugTracker(processId: number | undefined, id = 'session-' + processId): vscode.DebugAdapterTracker | undefined {
    if (!trackerFactories.length) { debugPauseModule.trackDebuggerPauses(); }
    const session = { id, configuration: processId === undefined ? {} : { processId } } as unknown as vscode.DebugSession;
    return trackerFactories.at(-1)!.createDebugAdapterTracker(session) as vscode.DebugAdapterTracker | undefined;
}
const STOPPED = { type: 'event', event: 'stopped', body: { reason: 'breakpoint', threadId: 1 } };
const CONTINUE = { type: 'request', command: 'continue', arguments: { threadId: 1 } };

test('the panel closes when its app closes', async t => {
    const pid = 830500 + process.pid;
    const engine = await FakeDevToolsEngine.start(pid, { methods: [...USED_METHODS] });
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri, 1, process.cwd());
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ready' });
    await until(() => panel.messages.some(m => m.type === 'comments'));
    await engine.stop();
    await until(() => panel.onDispose === undefined);
    assert.ok(!panel.messages.some(m => m.type === 'status' && m.status.state === 'disconnected'));
});

test('launching a project reuses its comments panel instead of opening a second one', async t => {
    const pid = 830600 + process.pid;
    const engine = await FakeDevToolsEngine.start(pid, { methods: [...USED_METHODS] });
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.showComments(extensionUri, process.cwd());
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ready' });
    await until(() => panel.messages.some(m => m.type === 'comments'));
    await DevToolsPanel.show(pid, extensionUri, 1, process.cwd().toUpperCase());
    assert.equal(panels.at(-1), panel, 'no second panel');
    await until(() => panel.messages.some(m => m.type === 'status' && m.status.state === 'connected'));
    assert.ok(panel.messages.some(m => m.type === 'showInspect'));
    await until(() => engine.received.some(m => m.method === 'Inspector.registerExternal'));
    await DevToolsPanel.showComments(extensionUri, process.cwd());
    assert.equal(panels.at(-1), panel, 'Open DevTools Comments shows the live panel');
});

test('showing an open panel reveals it in its own editor group', async t => {
    const pid = 812000 + process.pid;
    const engine = await FakeDevToolsEngine.start(pid, { methods: [...USED_METHODS] });
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    await DevToolsPanel.show(pid, extensionUri, 1);
    assert.equal(panels.at(-1), panel, 'no second panel');
    assert.deepEqual(panel.reveals.at(-1), [undefined, false]);
});

test('a new panel opens beside the code, and its tab names the app and PID once connected', async t => {
    // This process is the "app", so the tab can name a real exe.
    const pid = process.pid;
    const engine = await FakeDevToolsEngine.start(pid, { methods: [...USED_METHODS] });
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    assert.equal(panel.showOptions?.viewColumn, stub.ViewColumn.Beside);
    assert.equal(panel.title, 'WinUI DevTools');
    panel.receive({ type: 'ready' });
    await until(() => panel.title === `WinUI DevTools \u00B7 node (PID ${pid})`);
    await DevToolsPanel.showComments(extensionUri, os.tmpdir());
    assert.equal(panels.at(-1)!.title, 'WinUI DevTools', 'a comments-only panel names no app');
});

test('tree selection updates the engine selection and highlight', async t => {
    const pid = 810000 + process.pid;
    const engine = await FakeDevToolsEngine.start(pid, { methods: [...USED_METHODS] });
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ready' });
    await until(() => panel.messages.some(m => m.type === 'comments'));
    panel.receive({ type: 'selectNode', handle: 'h-title' });
    await until(() => engine.received.some(m => m.method === 'Selection.select'));
    await until(() => panel.messages.some(m => m.type === 'properties'));
    assert.deepEqual(engine.received.find(m => m.method === 'Selection.select')?.params,
        { handle: 'h-title', owner: 'fake-owner-token' });
    assert.equal(engine.received.find(m => m.method === 'Overlay.highlight')?.params.handle, 'h-title');
    assert.ok(!panel.messages.some(m => m.type === 'status' && m.status.state === 'error'));
});

test('selecting an element with nothing to box (zero size, collapsed) shows its properties without an error', async t => {
    const pid = 850000 + process.pid;
    // The engine answers `selected: false` and keeps the old selection when there is no box to draw.
    const engine = await FakeDevToolsEngine.start(pid, {
        methods: [...USED_METHODS],
        handlers: { 'Selection.select': () => ({ selected: false, generation: 6, handle: 'previous' }) },
    });
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ready' });
    await until(() => panel.messages.some(m => m.type === 'comments'));
    panel.receive({ type: 'selectNode', handle: 'h-title' });
    await until(() => engine.received.some(m => m.method === 'Selection.select'));
    await new Promise(resolve => setTimeout(resolve, 100));
    assert.ok(panel.messages.some(m => m.type === 'properties' && m.properties.handle === 'h-title'));
    assert.ok(!panel.messages.some(m => m.type === 'status' && m.status.state === 'error'));
});

test('a picked element stays selected in the app, as in the native DevTools window', async t => {
    const pid = 850500 + process.pid;
    const engine = await FakeDevToolsEngine.start(pid, { methods: [...USED_METHODS], handlers: {
        'VisualTree.enumerate': params => ({ nodes: [{ handle: params.rootHandle ?? 'root', type: 'Button', name: '', childCount: 0, children: [] }] }),
    } });
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ready' });
    await until(() => panel.messages.some(m => m.type === 'comments'));
    engine.emit('Selection.picked', { handle: 'picked', origin: null, generation: 1 });
    await until(() => panel.messages.some(m => m.type === 'properties' && m.properties.handle === 'picked'));
    // The engine keeps its box (and the layout adorners) on its selection; clearing it would remove both.
    await new Promise(resolve => setTimeout(resolve, 200));
    assert.ok(!engine.received.some(m => m.method === 'Selection.select'));
});

test('with Just my XAML on, focus on a generated item selects the nearest element from the app\'s XAML', async t => {
    const pid = 851500 + process.pid;
    const node = (handle: string, type: string, children: unknown[] = [], name = '') => ({ handle, type, name, childCount: children.length, children });
    const engine = await FakeDevToolsEngine.start(pid, { methods: [...USED_METHODS], handlers: {
        'VisualTree.enumerate': params => ({ nodes: params.authored === false
            ? [node('root', 'Grid', [node('list', 'Microsoft.UI.Xaml.Controls.ListView', [node('item', 'Microsoft.UI.Xaml.Controls.ListViewItem')], 'Items'),
                node('deep', 'Microsoft.UI.Xaml.Controls.TextBox', [], 'DeepBox')]),
            node('popup', 'Microsoft.UI.Xaml.Controls.Primitives.PopupRoot', [node('menu', 'Microsoft.UI.Xaml.Controls.MenuFlyoutPresenter')])]
            : [node('root', 'Grid', [node('list', 'Microsoft.UI.Xaml.Controls.ListView', [], 'Items')])] }),
        // The authored rows the panel has loaded stop short of DeepBox, which the app still wrote.
        'VisualTree.getAppAuthored': () => ({ appAuthored: ['root', 'list', 'deep'], sourceInstrumented: true, truncated: false,
            classifiedNodes: 5, censusNodes: 5, classifier: 'test' }),
    } });
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ready' });
    await until(() => panel.messages.some(m => m.type === 'comments'));
    panel.receive({ type: 'toggleFocusTracking', armed: true });
    await until(() => engine.received.some(m => m.method === 'Focus.enable'));

    engine.emit('Focus.changed', { handle: 'item', type: 'Microsoft.UI.Xaml.Controls.ListViewItem', name: '', origin: null, generation: 1 });
    await until(() => panel.messages.some(m => m.type === 'focusChanged' && m.handle === 'list'));
    const moved = panel.messages.find(m => m.type === 'focusChanged' && m.handle === 'list');
    assert.match(moved?.type === 'focusChanged' ? moved.notice ?? '' : '', /Focus is on ListViewItem.*nearest element you did write: ListView #Items/);
    await until(() => panel.messages.some(m => m.type === 'properties' && m.properties.handle === 'list'));

    engine.emit('Focus.changed', { handle: 'menu', type: 'Microsoft.UI.Xaml.Controls.MenuFlyoutPresenter', name: '', origin: null, generation: 2 });
    await until(() => panel.messages.some(m => m.type === 'focusChanged' && !m.handle));
    const stayed = panel.messages.find(m => m.type === 'focusChanged' && !m.handle);
    assert.match(stayed?.type === 'focusChanged' ? stayed.notice ?? '' : '', /neither is anything above it.*Turn off Just my XAML/);

    engine.emit('Focus.changed', { handle: 'deep', type: 'Microsoft.UI.Xaml.Controls.TextBox', name: 'DeepBox', origin: null, generation: 3 });
    await until(() => panel.messages.some(m => m.type === 'focusChanged' && m.handle === 'deep'));
    const deep = panel.messages.find(m => m.type === 'focusChanged' && m.handle === 'deep');
    assert.equal(deep?.type === 'focusChanged' ? deep.notice : 'missing', undefined, 'an element the app wrote is selected as is');
});

test('the app follows keyboard focus only while Track keyboard focus is on', async t => {
    const pid = 851000 + process.pid;
    const engine = await FakeDevToolsEngine.start(pid, { methods: [...USED_METHODS] });
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ready' });
    await until(() => panel.messages.some(m => m.type === 'comments'));
    // The engine boxes every focused (so every clicked) element while anyone subscribes to Focus.
    const focusCalls = () => engine.received.filter(m => m.method.startsWith('Focus.') || m.method === 'Selection.select')
        .map(m => m.method === 'Selection.select' ? `select ${m.params.handle}` : m.method);
    assert.deepEqual(focusCalls(), []);

    panel.receive({ type: 'toggleFocusTracking', armed: true });
    await until(() => focusCalls().length === 1);
    engine.emit('Focus.changed', { handle: 'focused', origin: null, generation: 1 });
    await until(() => panel.messages.some(m => m.type === 'focusChanged' && m.handle === 'focused'));

    panel.receive({ type: 'toggleFocusTracking', armed: false });
    await until(() => focusCalls().length === 3);
    assert.deepEqual(focusCalls(), ['Focus.enable', 'Focus.disable', 'select 0']);
});

test('a refused Clear value or Track keyboard focus says so instead of looking done', async t => {
    const pid = 819950 + process.pid;
    const engine = await FakeDevToolsEngine.start(pid, { methods: [...USED_METHODS], handlers: {
        'HotReload.clearProperty': () => { throw Object.assign(new Error('Width is not settable here'), { code: -32005 }); },
        'Focus.enable': () => { throw Object.assign(new Error('focus tracking is unavailable'), { code: -32005 }); },
    } });
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ready' });
    await until(() => panel.messages.some(m => m.type === 'comments'));

    panel.receive({ type: 'clearProperty', handle: 'h', name: 'Width' });
    await until(() => panel.messages.some(m => m.type === 'setPropertyFailed'));
    const failed = panel.messages.find(m => m.type === 'setPropertyFailed');
    assert.match(failed?.type === 'setPropertyFailed' ? failed.message ?? '' : '', /Could not clear Width: Width is not settable here/);

    panel.receive({ type: 'toggleFocusTracking', armed: true });
    await until(() => panel.messages.some(m => m.type === 'focusTrackingFailed'));
    // The panel did not start following focus, so turning the toggle on again tries again.
    panel.receive({ type: 'toggleFocusTracking', armed: true });
    await until(() => engine.received.filter(m => m.method === 'Focus.enable').length === 2);
});

test('expanding a truncated node fetches its children and surfaces subtree failures', async t => {
    const pid = 820000 + process.pid;
    let fail = false;
    const leaf = { handle: 'deep', type: 'Button', name: 'DeepButton', children: [], childCount: 0 };
    const engine = await FakeDevToolsEngine.start(pid, {
        methods: [...USED_METHODS],
        handlers: {
            'VisualTree.enumerate': params => {
                if (params.rootHandle && fail) { throw new Error('Element went stale'); }
                return { nodes: [{
                    handle: 'root', type: 'Grid', name: '', childCount: 1,
                    children: params.rootHandle ? [leaf] : [],
                }] };
            },
        },
    });
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ready' });
    await until(() => panel.messages.some(m => m.type === 'comments'));
    panel.receive({ type: 'expandNode', handle: 'root' });
    await until(() => panel.messages.some(m => m.type === 'tree' && m.tree.nodes[0].children?.length === 1));
    assert.deepEqual(engine.received.find(m => m.method === 'VisualTree.enumerate' && m.params.rootHandle)?.params,
        { rootHandle: 'root', authored: true, depth: 12, annotate: false });
    fail = true;
    panel.receive({ type: 'expandNode', handle: 'root' });
    await until(() => panel.messages.some(m => m.type === 'status' && m.status.message === 'Element went stale'));
});

test('a source write reports the old value without undo, and a refused install is explained inline', async t => {
    const pid = 823000 + process.pid;
    const engine = await FakeDevToolsEngine.start(pid, {
        methods: [...USED_METHODS],
        handlers: {
            'Binding.writeSource': () => ({ state: 'wroteSource', sourceTarget: 'Vm.Editable', sourceBefore: 'Hello', undo: [], undoReason: 'no undo' }),
            'Binding.install': () => { throw Object.assign(new Error('the path reads a secret'), { code: -32005 }); },
        },
    });
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ready' });
    await until(() => panel.messages.some(m => m.type === 'comments'));

    panel.receive({ type: 'writeSource', handle: 'h-title', name: 'Text', value: 'Test' });
    await until(() => panel.messages.some(m => m.type === 'sourceWritten'));
    assert.deepEqual(panel.messages.find(m => m.type === 'sourceWritten'),
        { type: 'sourceWritten', handle: 'h-title', name: 'Text', target: 'Vm.Editable', before: 'Hello' });
    assert.ok(!panel.messages.some(m => m.type === 'editApplied'), 'a source write is not an undoable edit');

    panel.receive({ type: 'installBinding', handle: 'h-title', name: 'Text', path: 'Account.Password', mode: 'OneWay', firstEdit: true });
    await until(() => panel.messages.some(m => m.type === 'bindingRefused'));
    assert.deepEqual(panel.messages.find(m => m.type === 'bindingRefused'),
        { type: 'bindingRefused', handle: 'h-title', name: 'Text', path: 'Account.Password', message: 'the path reads a secret' });
});

test('a typed binding path through a secret shows the app\'s refusal as its verdict', async t => {
    const pid = 825500 + process.pid;
    const engine = await FakeDevToolsEngine.start(pid, {
        methods: [...USED_METHODS],
        handlers: {
            'Binding.walk': () => { throw Object.assign(new Error("'AdminPassword.Value' reads a secret; DevTools does not walk or bind a path through it."), { code: -32005 }); },
        },
    });
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ready' });
    await until(() => panel.messages.some(m => m.type === 'comments'));
    panel.receive({ type: 'checkBindingPath', handle: 'h-title', name: 'Text', path: 'AdminPassword.Value' });
    await until(() => panel.messages.some(m => m.type === 'bindingPathVerdict'));
    assert.deepEqual(panel.messages.find(m => m.type === 'bindingPathVerdict'), {
        type: 'bindingPathVerdict', handle: 'h-title', name: 'Text', path: 'AdminPassword.Value', resolves: false,
        verdict: "'AdminPassword.Value' reads a secret; DevTools does not walk or bind a path through it.",
    });
});

test('a resource key that may have reached the app\'s data says so', async t => {
    const pid = 826500 + process.pid;
    const engine = await FakeDevToolsEngine.start(pid, {
        methods: [...USED_METHODS],
        handlers: {
            'Resource.assign': () => ({ undo: [{ method: 'HotReload.clearProperty', params: {} }],
                warning: "The replaced value was a TwoWay {x:Bind}; the edit may have changed the app's data, which undo does not put back." }),
        },
    });
    const warnings: string[] = [];
    const original = stub.window.showWarningMessage;
    (stub.window as Record<string, unknown>).showWarningMessage = async (text: string) => { warnings.push(text); return undefined; };
    t.after(async () => { stub.window.showWarningMessage = original; DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ready' });
    await until(() => panel.messages.some(m => m.type === 'comments'));
    panel.receive({ type: 'assignResource', handle: 'h-title', name: 'Text', key: 'AccentBrush', theme: false, firstEdit: true });
    await until(() => warnings.length > 0);
    assert.match(warnings[0], /^Text: The replaced value was a TwoWay \{x:Bind\}/);
    assert.ok(panel.messages.some(m => m.type === 'editApplied' && m.undoable));
});

test('a resource key the app refuses is explained under the key box, not in a toast', async t => {
    const pid = 826700 + process.pid;
    const refuse = (key: string) => () => { throw Object.assign(new Error(`Resource '${key}' was not found or could not be assigned to Foreground. DevTools put the previous value back. Check the key and resource type.`), { code: -32009 }); };
    let key = 'NoSuchBrush';
    const engine = await FakeDevToolsEngine.start(pid, {
        methods: [...USED_METHODS, 'Resource.list'],
        handlers: {
            'Resource.assign': () => refuse(key)(),
            'Resource.list': () => ({ prop: 'Foreground', valueType: 'Microsoft.UI.Xaml.Media.SolidColorBrush', keys: ['AccentBrush', 'BrokenBrush'], partial: false }),
        },
    });
    const warnings: string[] = [];
    const original = stub.window.showWarningMessage;
    (stub.window as Record<string, unknown>).showWarningMessage = async (text: string) => { warnings.push(text); return undefined; };
    t.after(async () => { stub.window.showWarningMessage = original; DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ready' });
    await until(() => panel.messages.some(m => m.type === 'comments'));
    const failures = () => panel.messages.filter(m => m.type === 'setPropertyFailed');

    panel.receive({ type: 'assignResource', handle: 'h-title', name: 'Foreground', key, theme: true, firstEdit: true });
    await until(() => failures().length === 1);
    const unknown = failures()[0];
    assert.match(unknown.type === 'setPropertyFailed' ? unknown.message ?? '' : '', /^No resource named "NoSuchBrush" can be used for Foreground here/);

    // A key that fits but still fails keeps the engine's own reason.
    key = 'BrokenBrush';
    panel.receive({ type: 'assignResource', handle: 'h-title', name: 'Foreground', key, theme: true, firstEdit: true });
    await until(() => failures().length === 2);
    const listed = failures()[1];
    assert.match(listed.type === 'setPropertyFailed' ? listed.message ?? '' : '', /^Resource 'BrokenBrush' was not found/);
    assert.deepEqual(warnings, []);
});

test('a source write the app refuses is reported and not shown as written', async t => {
    const pid = 824000 + process.pid;
    const engine = await FakeDevToolsEngine.start(pid, {
        methods: [...USED_METHODS],
        handlers: {
            'Binding.writeSource': () => { throw Object.assign(new Error("The source was not written: 'Text' is not bound to a runtime {Binding}."), { code: -32003 }); },
        },
    });
    const warnings: string[] = [];
    const original = stub.window.showWarningMessage;
    (stub.window as Record<string, unknown>).showWarningMessage = async (text: string) => { warnings.push(text); return undefined; };
    t.after(async () => { stub.window.showWarningMessage = original; DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ready' });
    await until(() => panel.messages.some(m => m.type === 'comments'));
    panel.receive({ type: 'writeSource', handle: 'h-title', name: 'Text', value: 'Test' });
    await until(() => panel.messages.some(m => m.type === 'sourceWriteFailed'));
    const failed = panel.messages.find(m => m.type === 'sourceWriteFailed');
    assert.match(failed?.type === 'sourceWriteFailed' ? failed.message : '', /not bound to a runtime \{Binding\}/);
    assert.deepEqual(warnings, [], 'shown under the test value, not in a toast');
    assert.ok(!panel.messages.some(m => m.type === 'sourceWritten'));
});

test('a refused test value is explained without the .NET exception', () => {
    assert.equal(withoutException("The source was not written: 'maybe' is not a Boolean (FormatException: String 'maybe' was not recognized as a valid Boolean.). Nothing was changed."),
        "The source was not written: 'maybe' is not a Boolean. Nothing was changed.");
    assert.equal(withoutException('Plain reason (see the docs).'), 'Plain reason (see the docs).');
});

test('a Reactor app is detected once, its tree labelled, and a refused state edit explained', async t => {
    const pid = 822000 + process.pid;
    const engine = await FakeDevToolsEngine.start(pid, {
        methods: [...USED_METHODS],
        handlers: {
            'VisualTree.enumerate': () => ({
                nodes: [{ handle: 'h-title', type: 'Microsoft.UI.Xaml.Controls.Button', name: '', childCount: 0, children: [] }],
                reactor: { present: true, files: ['C:\\app\\App.cs'], nodes: [{ handle: 'h-title', element: 'Button', name: 'incrementButton', file: 0, line: 30 }] },
            }),
            'Reactor.element': () => ({ state: 'ok', tagged: true, element: 'Button', file: 'C:\\app\\App.cs', line: 30, owner: 'Counter',
                modifiers: [{ modifier: 'Width', property: 'Width', value: '120' }], handlers: [] }),
            'Reactor.component': () => ({ state: 'ok', exact: false, component: { name: 'Counter', kind: 'class' },
                hooks: [{ index: 0, kind: 'state', name: 'count', type: 'int', value: '0', editable: true }] }),
            'Reactor.setState': () => ({ state: 'refused', code: 'bad-value', reason: "'abc' is not a valid int" }),
        },
    });
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ready' });
    await until(() => panel.messages.some(m => m.type === 'tree' && m.tree.reactor === true));
    const tree = panel.messages.find(m => m.type === 'tree' && m.tree.reactor);
    assert.equal(tree?.type === 'tree' && tree.tree.nodes[0].reactor?.site, 'App.cs:30');

    panel.receive({ type: 'selectNode', handle: 'h-title' });
    await until(() => panel.messages.some(m => m.type === 'properties' && !!m.properties.reactor));
    const props = panel.messages.find(m => m.type === 'properties' && !!m.properties.reactor);
    assert.ok(props?.type === 'properties');
    assert.equal(props.properties.reactor?.component.hooks[0].label, '[0] count state int');

    panel.receive({ type: 'setReactorState', handle: 'h-title', hook: 0, value: 'abc' });
    await until(() => panel.messages.some(m => m.type === 'reactorEditResult'));
    assert.deepEqual(panel.messages.find(m => m.type === 'reactorEditResult'),
        { type: 'reactorEditResult', handle: 'h-title', problem: "'abc' is not a valid int" });
    assert.deepEqual(engine.received.find(m => m.method === 'Reactor.setState')?.params, { handle: 'h-title', hook: 0, value: 'abc' });
    assert.equal(engine.received.filter(m => m.method === 'Reactor.enable').length, 1, 'Reactor.enable is sent once per connection');
});

test('a filter request loads the whole tree, and later refreshes keep every level', async t => {
    const pid = 825000 + process.pid;
    const engine = await FakeDevToolsEngine.start(pid, {
        methods: [...USED_METHODS],
        handlers: {
            'VisualTree.enumerate': () => ({ nodes: [{ handle: 'root', type: 'Grid', name: '', childCount: 0, children: [] }] }),
        },
    });
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ready' });
    await until(() => panel.messages.some(m => m.type === 'comments'));
    const depths = () => engine.received
        .filter(m => m.method === 'VisualTree.enumerate' && !m.params.rootHandle)
        .map(m => m.params.depth);
    assert.deepEqual(depths(), [12]);

    panel.receive({ type: 'loadFullTree' });
    await until(() => depths().length === 2);
    panel.receive({ type: 'refreshTree', authored: false });
    await until(() => depths().length === 3);

    assert.deepEqual(depths(), [12, -1, -1]);
});

test('a picked element outside the loaded tree is fetched and the panel revealed', async t => {
    const pid = 830000 + process.pid;
    const engine = await FakeDevToolsEngine.start(pid, {
        methods: [...USED_METHODS],
        handlers: {
            'VisualTree.enumerate': params => ({ nodes: [{
                handle: params.rootHandle ?? 'root', type: 'Button', name: '', childCount: 0, children: [],
            }] }),
        },
    });
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ready' });
    await until(() => panel.messages.some(m => m.type === 'comments'));
    engine.emit('Selection.picked', { handle: 'outside' });
    await until(() => panel.messages.some(m => m.type === 'properties' && m.properties.handle === 'outside'));
    assert.ok(panel.reveals.some(args => args[1] === false));
    assert.ok(panel.messages.some(m => m.type === 'selectHandle' && m.handle === 'outside'));
    assert.ok(engine.received.some(m => m.method === 'VisualTree.enumerate'
        && m.params.rootHandle === 'outside' && m.params.authored === false));
});

test('a picked element deeper than the loaded tree goes in its place under its ancestor, not on a new root row', async t => {
    const pid = 831000 + process.pid;
    const node = (handle: string, children: unknown[] = [], childCount = children.length) =>
        ({ handle, type: 'Grid', name: handle, childCount, children });
    const full = node('root', [node('page', [node('panel', [node('deep')])])]);
    const engine = await FakeDevToolsEngine.start(pid, { methods: [...USED_METHODS], handlers: {
        'VisualTree.enumerate': params => {
            if (params.rootHandle === 'page') { return { nodes: [full.children[0]] }; }
            if (params.depth === -1) { return { nodes: [full] }; }
            // The first read stops at the page, as a deep app's does at its depth limit.
            return { nodes: [node('root', [node('page', [], 1)])] };
        },
    } });
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ready', authored: false });
    await until(() => panel.messages.some(m => m.type === 'comments'));
    engine.emit('Selection.picked', { handle: 'deep' });
    await until(() => panel.messages.some(m => m.type === 'selectHandle' && m.handle === 'deep'));
    const tree = panel.messages.filter(m => m.type === 'tree').at(-1);
    const roots = tree?.type === 'tree' ? tree.tree.nodes : [];
    assert.deepEqual(roots.map(n => n.handle), ['root'], 'no extra root row');
    assert.equal(roots[0].children?.[0].children?.[0].children?.[0].handle, 'deep');
});

test('a panel closed while it is still connecting starts no polls that would run forever', async t => {
    const pid = 832000 + process.pid;
    let release!: () => void;
    const gate = new Promise<void>(resolve => { release = resolve; });
    let gated = false;
    const engine = await FakeDevToolsEngine.start(pid, { methods: [...USED_METHODS], handlers: {
        'Surface.enable': async () => { gated = true; await gate; return {}; },
    } });
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    const panel = await DevToolsPanel.show(pid, extensionUri);
    panels.at(-1)!.receive({ type: 'ready' });
    await until(() => gated);
    panel.dispose();
    release();
    await new Promise(resolve => setTimeout(resolve, 200));
    const timers = panel as unknown as { propertyPoll?: unknown; captionPoll?: unknown };
    assert.equal(timers.propertyPoll, undefined);
    assert.equal(timers.captionPoll, undefined);
});

test('a pick that a tree refresh overtakes still selects the element and shows its properties', async t => {
    const pid = 833000 + process.pid;
    const node = (handle: string, children: unknown[] = [], childCount = children.length) => ({ handle, type: 'Grid', name: handle, childCount, children });
    const full = node('root', [node('page', [node('panel', [node('deep')])])]);
    let release!: () => void;
    const held = new Promise<void>(resolve => { release = resolve; });
    let holding = false;
    let refreshed = false;
    const engine = await FakeDevToolsEngine.start(pid, { methods: [...USED_METHODS], handlers: {
        'VisualTree.enumerate': async params => {
            if (params.rootHandle === 'page') { return { nodes: [full.children[0]] }; }
            if (params.depth === -1) { holding = true; await held; return { nodes: [full] }; }
            // A navigation's refresh brings the picked element into the tree while the pick is still looking for it.
            return refreshed ? { nodes: [full] } : { nodes: [node('root', [node('page', [], 1)])] };
        },
    } });
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ready', authored: false });
    await until(() => panel.messages.some(m => m.type === 'comments'));
    engine.emit('Selection.picked', { handle: 'deep' });
    await until(() => holding);
    refreshed = true;
    engine.emit('VisualTree.changed', {});
    await until(() => engine.received.filter(m => m.method === 'VisualTree.enumerate' && m.params.depth !== -1).length >= 2);
    release();
    await until(() => panel.messages.some(m => m.type === 'selectHandle' && m.handle === 'deep'));
    await until(() => panel.messages.some(m => m.type === 'properties' && m.properties.handle === 'deep'));
});

test('external inspector registration routes inspect and comments requests to the panel', async t => {
    const pid = 835000 + process.pid;
    const engine = await FakeDevToolsEngine.start(pid, {
        methods: [...USED_METHODS],
        handlers: {
            'VisualTree.enumerate': params => ({ nodes: [{
                handle: params.rootHandle ?? 'root', type: 'Button', name: '', childCount: 0, children: [],
            }] }),
        },
    });
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ready' });
    await until(() => engine.received.some(m => m.method === 'Inspector.registerExternal'));
    assert.deepEqual(engine.received.find(m => m.method === 'Inspector.registerExternal')?.params, {
        owner: 'fake-owner-token',
        displayName: 'Visual Studio Code',
    });
    assert.ok(!engine.received.some(m => m.method === 'Window.close'));

    engine.emit('Inspector.openRequested', { view: 'inspect', origin: null });
    await until(() => panel.messages.some(m => m.type === 'showInspect'));
    assert.ok(panel.reveals.some(args => args[1] === false));

    engine.emit('Inspector.openRequested', { view: 'comments', origin: null });
    await until(() => panel.messages.some(m => m.type === 'showComments'));

    engine.emit('Inspector.openRequested', { view: 'inspect', handle: 'external', origin: null });
    await until(() => panel.messages.some(m => m.type === 'selectHandle' && m.handle === 'external'));

    assert.ok(executed.includes('workbench.action.focusWindow'), 'VS Code comes to the front');

    DevToolsPanel.closeFor(pid);
    await until(() => engine.received.some(m => m.method === 'Inspector.unregisterExternal'));
    assert.deepEqual(engine.received.find(m => m.method === 'Inspector.unregisterExternal')?.params, {
        owner: 'fake-owner-token',
    });
});

test('after the user closes the panel, the app\'s Open in DevTools reopens it in VS Code', async t => {
    const pid = 835500 + process.pid;
    const engine = await FakeDevToolsEngine.start(pid, {
        methods: [...USED_METHODS],
        handlers: {
            'VisualTree.enumerate': params => ({ nodes: [{
                handle: params.rootHandle ?? 'root', type: 'Button', name: '', childCount: 0, children: [],
            }] }),
        },
    });
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri, 1, process.cwd());
    const first = panels.at(-1)!;
    first.receive({ type: 'ready' });
    await until(() => first.messages.some(m => m.type === 'comments'));
    first.dispose();
    // The engine drops the registration with the released state, so the toolbar would open its own window.
    const registeredAfterRelease = () => {
        const release = engine.received.findIndex(m => m.method === 'DevTools.releaseOwnedState');
        return release >= 0 && engine.received.slice(release).some(m => m.method === 'Inspector.registerExternal');
    };
    await until(registeredAfterRelease);
    assert.equal(engine.inspectorOwner, 'fake-owner-token', 'still the app\'s inspector');

    engine.emit('Inspector.openRequested', { view: 'inspect', handle: 'picked', origin: null });
    await until(() => panels.at(-1) !== first);
    const reopened = panels.at(-1)!;
    reopened.receive({ type: 'ready' });
    await until(() => reopened.messages.some(m => m.type === 'selectHandle' && m.handle === 'picked'));
    assert.equal(engine.received.filter(m => m.method === 'DevTools.negotiate').length, 1, 'the kept connection is reused');
    assert.equal(engine.inspectorOwner, 'fake-owner-token', 'the reopened panel is the inspector');

    // Reopened from the command palette, the panel still takes the toolbar's comments list.
    reopened.dispose();
    await until(() => engine.received.filter(m => m.method === 'DevTools.releaseOwnedState').length === 2);
    await DevToolsPanel.show(pid, extensionUri, 1, process.cwd());
    const fromCommand = panels.at(-1)!;
    fromCommand.receive({ type: 'ready' });
    await until(() => fromCommand.messages.some(m => m.type === 'status' && m.status.state === 'connected'));
    await until(() => engine.inspectorOwner === 'fake-owner-token');
    engine.emit('Inspector.openRequested', { view: 'comments', origin: null });
    await until(() => fromCommand.messages.some(m => m.type === 'showComments'));
});

test('saved comments can be opened, resolved and deleted without a running app', async t => {
    const comments = [{ id: 'cmt_1', text: 'Saved note', status: 'open' }];
    t.mock.method(DevToolsCli.prototype, 'comments', async () => comments);
    const writes = t.mock.method(DevToolsCli.prototype, 'changeComment', async () => {});
    t.after(() => DevToolsPanel.disposeAll());
    await DevToolsPanel.showComments(extensionUri, process.cwd());
    const offline = panels.at(-1)!;
    offline.receive({ type: 'ready' });
    await until(() => offline.messages.some(m => m.type === 'comments'));
    assert.ok(offline.messages.some(m => m.type === 'showComments'));
    offline.receive({ type: 'resolveComment', id: 'cmt_1' });
    await until(() => writes.mock.callCount() === 1);
    assert.deepEqual(writes.mock.calls[0].arguments, [process.cwd(), 'cmt_1', 'resolve']);
    offline.receive({ type: 'deleteComment', id: 'cmt_1' });
    await until(() => writes.mock.callCount() === 2);
    assert.deepEqual(writes.mock.calls[1].arguments, [process.cwd(), 'cmt_1', 'delete']);
});

test('Reload Window restores the panel and reconnects to the still-running app', async t => {
    const pid = process.pid;
    const engine = await FakeDevToolsEngine.start(pid, { methods: [...USED_METHODS] });
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    const restored = new Panel();
    DevToolsPanel.restore(restored as never, { identity: { processId: pid, sourceRoot: process.cwd() } }, extensionUri);
    restored.receive({ type: 'ready' });
    await until(() => restored.messages.some(m => m.type === 'status' && m.status.state === 'connected'));
    assert.ok(restored.messages.some(m => m.type === 'identity' && m.processId === pid));
    await until(() => engine.received.some(m => m.method === 'Inspector.registerExternal'));

    const gone = new Panel();
    let closed = false;
    gone.dispose = () => { closed = true; };
    DevToolsPanel.restore(gone as never, { identity: { processId: 0x7ffffff0, sourceRoot: process.cwd() } }, extensionUri);
    assert.ok(closed, 'a panel whose app has closed is not restored');
});

test('Delete asks first; Resolve or Delete on a read-only store says why it failed', async t => {
    t.mock.method(DevToolsCli.prototype, 'comments', async () => [{ id: 'cmt_1', text: 'Saved note', status: 'open' }]);
    const writes = t.mock.method(DevToolsCli.prototype, 'changeComment', async () => {
        throw new Error('winapp devtools comments update failed');
    });
    t.mock.method(DevToolsCli.prototype, 'commentStoreProblem', async () => 'The comment store C:\\x\\ui-comments.json is read-only.');
    t.after(() => { confirmAnswer = 'Delete'; DevToolsPanel.disposeAll(); });
    await DevToolsPanel.showComments(extensionUri, process.cwd());
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ready' });
    await until(() => panel.messages.some(m => m.type === 'comments'));

    confirmAnswer = undefined;
    panel.receive({ type: 'deleteComment', id: 'cmt_1' });
    await new Promise(resolve => setTimeout(resolve, 50));
    assert.equal(writes.mock.callCount(), 0, 'declining deletes nothing');

    panel.receive({ type: 'resolveComment', id: 'cmt_1' });
    await until(() => panel.messages.some(m => m.type === 'commentError'));
    const error = panel.messages.find(m => m.type === 'commentError');
    assert.equal(error?.type === 'commentError' && error.message,
        'The comment store C:\\x\\ui-comments.json is read-only. Nothing was changed.');
});

test('a corrupt comment store is reported while connected, and the error clears once the file is fixed', async t => {
    const pid = 842000 + process.pid;
    const engine = await FakeDevToolsEngine.start(pid, { methods: [...USED_METHODS],
        handlers: { 'Comment.list': () => ({ comments: [{ id: 'cached', text: 'stale', status: 'open' }] }) } });
    let corrupt = true;
    t.mock.method(DevToolsCli.prototype, 'comments', async () => {
        if (corrupt) { throw new Error('UI comments store is corrupt (invalid JSON).'); }
        return [];
    });
    t.mock.method(DevToolsCli.prototype, 'commentStoreProblem', async () =>
        corrupt ? 'UI comments store is corrupt (invalid JSON).' : undefined);
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri, 1, process.cwd());
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ready' });
    panel.receive({ type: 'loadComments' });
    const last = () => panel.messages.filter(m => m.type === 'comments').at(-1);
    await until(() => { const m = last(); return m?.type === 'comments' && !!m.storeError; });
    const broken = last();
    assert.ok(broken?.type === 'comments' && broken.comments.length === 0, 'no stale cached list');

    corrupt = false;
    panel.receive({ type: 'loadComments' });
    await until(() => { const m = last(); return m?.type === 'comments' && !m.storeError && m.comments.length === 1; });
});

test('properties come back after the app stops responding, even when nothing changed', async t => {
    const pid = 899200 + process.pid;
    let paused = false;
    const engine = await FakeDevToolsEngine.start(pid, { methods: [...USED_METHODS], handlers: {
        'Property.get': () => {
            if (paused) { throw new Error('The app is not responding. It may be paused in the debugger.'); }
            return { props: [{ name: 'Text', value: 'a', type: 'String' }] };
        },
    } });
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.visible = true;
    panel.receive({ type: 'ready' });
    await until(() => panel.messages.some(m => m.type === 'comments'));
    panel.receive({ type: 'selectNode', handle: 'h' });
    await until(() => panel.messages.some(m => m.type === 'properties'));
    paused = true;
    await until(() => panel.messages.some(m => m.type === 'propertiesError'));
    paused = false;
    const at = panel.messages.length;
    await until(() => panel.messages.slice(at).some(m => m.type === 'properties'));
});

test('an app paused at a breakpoint shows a plain paused state in Properties, not the engine\'s internal error', async t => {
    const pid = 899250 + process.pid;
    let paused = false;
    // What the engine answers while the debugger holds the UI thread (WAIT_TIMEOUT).
    const engine = await FakeDevToolsEngine.start(pid, { methods: [...USED_METHODS], handlers: {
        'Property.get': () => {
            if (paused) { throw Object.assign(new Error('internal error'), { code: -32603, data: { hresult: '0x80070102' } }); }
            return { props: [{ name: 'Text', value: 'a', type: 'String' }] };
        },
    } });
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.visible = true;
    panel.receive({ type: 'ready' });
    await until(() => panel.messages.some(m => m.type === 'comments'));
    panel.receive({ type: 'selectNode', handle: 'h' });
    await until(() => panel.messages.some(m => m.type === 'properties'));
    paused = true;
    await until(() => panel.messages.some(m => m.type === 'propertiesError'));
    const error = panel.messages.find(m => m.type === 'propertiesError');
    assert.match(error?.type === 'propertiesError' ? error.message : '', /^The app is paused in the debugger/);
    paused = false;
    const at = panel.messages.length;
    await until(() => panel.messages.slice(at).some(m => m.type === 'properties'));
});

test('a debugger stop shows the paused state at once and refuses edits; continuing reads the selection again', async t => {
    const pid = 899270 + process.pid;
    let frozen = false;
    // A stopped UI thread never answers; the client would wait 15 s for its timeout.
    const engine = await FakeDevToolsEngine.start(pid, { methods: [...USED_METHODS], handlers: {
        'Property.get': params => frozen ? undefined : { props: [{ name: 'Width', value: 'Auto', type: 'Double', writeType: 'Double' }], handle: params.handle },
    } });
    t.after(async () => { DevToolsPanel.disposeAll(); DevToolsPanel.closeFor(pid); DevToolsPanel.closeFor(pid + 1); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.visible = true;
    panel.receive({ type: 'ready' });
    await until(() => panel.messages.some(m => m.type === 'comments'));
    panel.receive({ type: 'selectNode', handle: 'dialog' });
    await until(() => panel.messages.some(m => m.type === 'properties'));
    assert.equal(debugTracker(undefined), undefined, 'a launch session with no process is not watched');
    debugTracker(pid + 1)!.onDidSendMessage!(STOPPED);
    assert.ok(!panel.messages.some(m => m.type === 'propertiesError'), 'another app\'s debugger stop changes nothing here');
    const tracker = debugTracker(pid)!;

    frozen = true;
    let at = panel.messages.length;
    tracker.onDidSendMessage!(STOPPED);
    const pausedFor = (handle: string) => panel.messages.slice(at).some(m => m.type === 'propertiesError' && m.handle === handle
        && /^The app is paused in the debugger/.test(m.message));
    assert.ok(pausedFor('dialog'), 'said at once, not after a timeout');
    panel.receive({ type: 'selectNode', handle: 'spacing' });
    await until(() => pausedFor('spacing'));
    const edits = engine.received.filter(m => m.method === 'HotReload.setProperty').length;
    panel.receive({ type: 'setProperty', handle: 'spacing', name: 'Width', value: '200', writeType: 'Double' });
    await until(() => panel.messages.some(m => m.type === 'setPropertyFailed' && m.name === 'Width'));
    const refused = panel.messages.find(m => m.type === 'setPropertyFailed');
    assert.match(refused?.type === 'setPropertyFailed' ? refused.message ?? '' : '', /paused in the debugger, so nothing was changed/);
    assert.equal(engine.received.filter(m => m.method === 'HotReload.setProperty').length, edits, 'nothing sent to a stopped app');
    assert.ok(!engine.received.some(m => m.method === 'Property.get' && m.params.handle === 'spacing'));

    frozen = false;
    at = panel.messages.length;
    tracker.onWillReceiveMessage!(CONTINUE);
    await until(() => panel.messages.slice(at).some(m => m.type === 'properties' && m.properties.handle === 'spacing'));
    assert.ok(panel.messages.slice(at).some(m => m.type === 'refreshCaptions'), 'tree captions are read again');
});

test('Show DevTools Panel opens the app this window launched without asking', async t => {
    const pid = 841000 + process.pid;
    const engine = await FakeDevToolsEngine.start(pid, { methods: [...USED_METHODS] });
    const run = t.mock.method(DevToolsCli.prototype, 'run', async () => ({ apps: [] }));
    t.after(async () => { DevToolsPanel.closeFor(pid); DevToolsPanel.disposeAll(); await engine.stop(); });
    commandsModule.registerDevToolsCommands({ extensionPath: process.cwd(), extensionUri, subscriptions: [] } as never);
    DevToolsPanel.trackLaunch(pid);
    quickPicks.length = 0;
    const before = panels.length;
    await registered.get('winapp.showDevTools')!();
    assert.equal(panels.length, before + 1);
    assert.equal(quickPicks.length, 0, 'no app picker');
    assert.equal(run.mock.callCount(), 0, 'no app discovery');
});

test('Show DevTools Panel never opens an app this window did not start without asking', async t => {
    const pid = 841100 + process.pid;
    t.mock.method(DevToolsCli.prototype, 'run', async () => ({ apps: [{ processId: pid, processName: 'Other', attached: true }] }));
    const offered: { description?: string; detail?: string }[][] = [];
    t.mock.method(stub.window, 'showQuickPick', async (items: { description?: string; detail?: string }[]) => { offered.push(items); return undefined; });
    commandsModule.registerDevToolsCommands({ extensionPath: process.cwd(), extensionUri, subscriptions: [] } as never);
    const before = panels.length;
    await registered.get('winapp.showDevTools')!();
    assert.equal(panels.length, before, 'nothing opens until the user picks');
    assert.equal(offered.length, 1, 'the one app is offered, not opened');
    assert.match(offered[0][0].detail ?? '', /Not started from this window: another VS Code window may be showing its DevTools/);
});

test('Show DevTools Panel with no app offers to start debugging, not only to attach', async t => {
    t.mock.method(DevToolsCli.prototype, 'run', async () => ({ apps: [] }));
    const offered: string[][] = [];
    t.mock.method(stub.window, 'showInformationMessage', async (_message: string, ...items: string[]) => { offered.push(items); return 'Start Debugging'; });
    commandsModule.registerDevToolsCommands({ extensionPath: process.cwd(), extensionUri, subscriptions: [] } as never);
    executed.length = 0;
    await registered.get('winapp.showDevTools')!();
    assert.deepEqual(offered, [['Start Debugging', 'Attach to Running App']]);
    assert.deepEqual(executed, ['workbench.action.debug.start']);
});

/** A git repo with an app in src/App, laid out the way the CLI decides where comments live. */
function makeRepo(t: { after(fn: () => void): void }): { repo: string; app: string; store: string } {
    const repo = fs.mkdtempSync(path.join(os.tmpdir(), 'devtools-repo-'));
    t.after(() => fs.rmSync(repo, { recursive: true, force: true }));
    const app = path.join(repo, 'src', 'App');
    fs.mkdirSync(app, { recursive: true });
    fs.mkdirSync(path.join(repo, '.git'));
    return { repo, app, store: path.join(repo, '.winapp', 'ui-comments.json') };
}

test('Open DevTools Comments finds the file the CLI uses, even above the workspace folder', async t => {
    const { repo, app, store } = makeRepo(t);
    const folders = stub.workspace.workspaceFolders;
    t.after(() => { commentStores = []; stub.workspace.workspaceFolders = folders; DevToolsPanel.disposeAll(); });
    commandsModule.registerDevToolsCommands({ extensionPath: process.cwd(), extensionUri, subscriptions: [] } as never);
    stub.workspace.workspaceFolders = [{ uri: uri(app) }] as never;
    commentStores = [];
    infos.length = 0;
    const before = panels.length;
    await registered.get('winapp.openDevToolsComments')!();
    assert.equal(panels.length, before, 'nothing to open yet');
    assert.match(infos.at(-1) ?? '', /No saved DevTools comments/);
    assert.ok(!findExcludes.at(-1)?.includes('.winapp'), 'the search must not exclude the folder it looks for');

    // A leftover file in the project folder is one the CLI never reads, so it is not offered.
    fs.mkdirSync(path.join(app, '.winapp'));
    fs.writeFileSync(path.join(app, '.winapp', 'ui-comments.json'), '{}');
    commentStores = [uri(path.join(app, '.winapp', 'ui-comments.json'))];
    await registered.get('winapp.openDevToolsComments')!();
    assert.equal(panels.length, before, 'the project-folder file is ignored');

    fs.mkdirSync(path.dirname(store));
    fs.writeFileSync(store, '{}');
    quickPicks.length = 0;
    await registered.get('winapp.openDevToolsComments')!();
    assert.equal(quickPicks.length, 0, 'one store opens directly, with no picker');
    assert.equal(panels.length, before + 1);
    assert.equal(watchedFolders.at(-1), repo, 'the panel watches the file the CLI writes');
});

test('a comments tab at the repo root becomes the live panel for an app in a subfolder, and the reverse', async t => {
    const { repo, app } = makeRepo(t);
    const pid = 899100 + process.pid;
    const engine = await FakeDevToolsEngine.start(pid, { methods: [...USED_METHODS] });
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.showComments(extensionUri, repo);
    const tab = panels.at(-1)!;
    await DevToolsPanel.show(pid, extensionUri, 1, app);
    assert.equal(panels.at(-1), tab, 'F5 reuses the comments tab');
    assert.ok(tab.messages.some(m => m.type === 'identity' && m.sourceRoot === app), 'source links use the project');
    await DevToolsPanel.showComments(extensionUri, repo);
    assert.equal(panels.at(-1), tab, 'Open DevTools Comments shows the live panel');
});

test('source navigation opens a stable adjacent group, not another group on each click', async () => {
    shownDocuments.length = 0;
    await sourceModule.openSourceLocation('C:\\src\\MainPage.xaml', 10, 5, 'C:\\src', 1);
    await sourceModule.openSourceLocation('C:\\src\\MainPage.xaml', 10, 5, 'C:\\src', 1);
    await sourceModule.openSourceLocation('C:\\src\\MainPage.xaml', 10, 5, 'C:\\src', 3);
    assert.deepEqual(shownDocuments.map(options => options.viewColumn), [2, 2, 2]);
    assert.deepEqual(shownDocuments[0].selection,
        new stub.Range(9, 4, 9, 4));
});

test('a reported path on a network share or outside the project is searched for by name, never opened as is', async t => {
    const statted: string[] = [];
    t.mock.method(stub.workspace.fs, 'stat', async (target: { fsPath: string }) => { statted.push(target.fsPath); return {}; });
    const searched: string[] = [];
    t.mock.method(stub.workspace, 'findFiles', async (glob: { pattern?: string } | string) => {
        searched.push(typeof glob === 'string' ? glob : glob.pattern ?? '');
        return [];
    });
    for (const reference of ['\\\\server\\share\\MainPage.xaml', 'C:\\elsewhere\\MainPage.xaml', 'C:\\src\\..\\elsewhere\\MainPage.xaml']) {
        assert.equal(await sourceModule.findSourceFile(reference, 'C:\\src'), undefined, reference);
    }
    assert.deepEqual(statted, []);
    assert.ok(searched.every(glob => glob.endsWith('MainPage.xaml')) && searched.length > 0);
    assert.equal((await sourceModule.findSourceFile('C:\\src\\Views\\MainPage.xaml', 'C:\\src'))?.fsPath, 'C:\\src\\Views\\MainPage.xaml');
});

test('attach discovers apps and passes the matching workspace project as source root', async t => {
    const root = path.resolve('workspace', 'Gallery');
    projects = [uri(path.join(root, 'Gallery.csproj')), uri(path.resolve('workspace', 'Other', 'Other.csproj'))];
    const run = t.mock.method(DevToolsCli.prototype, 'run', async (args: string[]) =>
        args[1] === 'list' ? { apps: [{ processId: 123, processName: 'Gallery', attached: false }] } : { ok: true });
    t.after(() => DevToolsPanel.disposeAll());
    commandsModule.registerDevToolsCommands({
        extensionPath: process.cwd(), extensionUri, subscriptions: [],
    } as never);
    await registered.get('winapp.attachDevTools')!();
    assert.deepEqual(run.mock.calls[1].arguments, [[
        'devtools', 'attach', '--pid', '123', '--source-root', root, '--overlay',
    ], root]);
    assert.equal(DevToolsPanel.knownSourceRoot(123), root);
});

test('attach keeps the project folder an app already reports instead of failing', async t => {
    projects = [uri(path.resolve('workspace', 'Gallery', 'Gallery.csproj'))];
    const run = t.mock.method(DevToolsCli.prototype, 'run', async (args: string[]) => {
        if (args[1] === 'list') { return { apps: [{ processId: 124, processName: 'Gallery', attached: false }] }; }
        if (args.includes('--source-root')) { throw new Error('This app already uses the project folder C:\\src\\winui-app.'); }
        return { ok: true };
    });
    t.after(() => DevToolsPanel.disposeAll());
    commandsModule.registerDevToolsCommands({
        extensionPath: process.cwd(), extensionUri, subscriptions: [],
    } as never);
    await registered.get('winapp.attachDevTools')!();
    assert.deepEqual(run.mock.calls[2].arguments, [['devtools', 'attach', '--pid', '124', '--overlay'], 'C:\\src\\winui-app']);
    assert.equal(DevToolsPanel.knownSourceRoot(124), 'C:\\src\\winui-app');
});

test('a headless app turns off Pick and says why, until its toolbar is shown', async t => {
    const pid = 870100 + process.pid;
    // Mirrors the live engine: headless builds no overlay (host "none") until Overlay.show.
    const engine = await FakeDevToolsEngine.start(pid, { methods: [...USED_METHODS], handlers: {
        'Overlay.getState': () => ({ toolbarVisible: false, host: 'none' }),
    } });
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ready' });
    await until(() => panel.messages.some(m => m.type === 'headless' && m.on));
    const caps = () => panel.messages.filter(m => m.type === 'capabilities').at(-1);
    assert.equal(caps()?.type === 'capabilities' && caps()?.canPick, false);

    panel.receive({ type: 'showToolbar' });
    await until(() => engine.received.some(m => m.method === 'Overlay.show'));
    assert.deepEqual(engine.received.find(m => m.method === 'Overlay.show')?.params, {}, 'not owned, so it outlives the panel');
    engine.emit('Overlay.stateChanged', { toolbarVisible: true, origin: 'fake-connection' });
    await until(() => panel.messages.filter(m => m.type === 'headless').at(-1)?.type === 'headless'
        && !(panel.messages.filter(m => m.type === 'headless').at(-1) as { on: boolean }).on);
    assert.equal(caps()?.type === 'capabilities' && caps()?.canPick, true);
});

test('a headless launch opens no panel, but the toolbar\'s Open DevTools opens it in VS Code', async t => {
    const pid = 870150 + process.pid;
    const engine = await FakeDevToolsEngine.start(pid, { methods: [...USED_METHODS] });
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    const before = panels.length;
    await DevToolsPanel.connectInBackground(pid, extensionUri, process.cwd());
    assert.equal(panels.length, before, 'no panel opens');
    assert.equal(engine.inspectorOwner, 'fake-owner-token', 'VS Code is the app\'s inspector');
    engine.emit('Inspector.openRequested', { view: 'inspect', origin: null });
    await until(() => panels.length === before + 1);
});

test('an app with no XAML source shows the raw tree with an explanation, not an empty tree', async t => {
    const pid = 870200 + process.pid;
    const raw = { handle: 'raw', type: 'Microsoft.UI.Xaml.Controls.Grid', name: '', childCount: 0, children: [] };
    const engine = await FakeDevToolsEngine.start(pid, {
        methods: [...USED_METHODS],
        handlers: { 'VisualTree.enumerate': params => (params.authored ? { nodes: [], authored: true, sourceInstrumented: false } : { nodes: [raw] }) },
    });
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ready' });
    await until(() => panel.messages.some(m => m.type === 'tree'));
    const tree = panel.messages.find(m => m.type === 'tree');
    assert.ok(tree?.type === 'tree');
    assert.equal(tree.tree.nodes[0].handle, 'raw');
    assert.match(tree.tree.notice ?? '', /no XAML source information/);
});

test('a window whose content was made in code says so, not that the app has no XAML source', async t => {
    const pid = 870250 + process.pid;
    const raw = { handle: 'raw', type: 'Microsoft.UI.Xaml.Controls.StackPanel', name: 'SecondWindowRoot', childCount: 0, children: [] };
    // What the engine answers for a second window built in code, in an app with source information.
    const engine = await FakeDevToolsEngine.start(pid, {
        methods: [...USED_METHODS],
        handlers: { 'VisualTree.enumerate': params => (params.authored ? { nodes: [], authored: true, sourceInstrumented: true } : [raw]) },
    });
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ready' });
    await until(() => panel.messages.some(m => m.type === 'tree'));
    const tree = panel.messages.find(m => m.type === 'tree');
    assert.ok(tree?.type === 'tree');
    assert.equal(tree.tree.nodes[0].handle, 'raw');
    assert.match(tree.tree.notice ?? '', /^Nothing in this window comes from your XAML/);
});

test('the window picker names windows by title and adds a window when Surface.changed says one opened', async t => {
    const pid = 870300 + process.pid;
    let surfaces = [{ name: 'main', window: '11', active: true }];
    const engine = await FakeDevToolsEngine.start(pid, {
        methods: [...USED_METHODS],
        handlers: { 'Surface.list': () => ({ surfaces }) },
    });
    t.mock.method(DevToolsCli.prototype, 'windowTitles', async () => new Map([['11', 'BBFixture'], ['22', 'BBFixture 2']]));
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.visible = true;
    panel.receive({ type: 'ready' });
    await until(() => panel.messages.some(m => m.type === 'surfaces'));
    assert.ok(engine.received.some(m => m.method === 'Surface.enable'));
    surfaces = [...surfaces, { name: 'second', window: '22', active: false }];
    engine.emit('Surface.changed', { origin: null, reason: 'added', surfaceCount: 2, activeSurface: 'main' });
    await until(() => panel.messages.some(m => m.type === 'surfaces' && m.surfaces.length === 2));
    const latest = panel.messages.filter(m => m.type === 'surfaces').at(-1);
    assert.ok(latest?.type === 'surfaces');
    assert.deepEqual(latest.surfaces.map(s => s.title), ['BBFixture', 'BBFixture 2']);
});

test('Comment.changed re-reads the list, so a comment added outside the panel appears', async t => {
    const pid = 870350 + process.pid;
    let rows: Record<string, unknown>[] = [];
    const engine = await FakeDevToolsEngine.start(pid, {
        methods: [...USED_METHODS],
        handlers: { 'Comment.list': () => ({ total: rows.length, placed: 0, comments: rows }) },
    });
    t.mock.method(DevToolsCli.prototype, 'comments', async () => []);
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ready' });
    await until(() => panel.messages.some(m => m.type === 'comments'));
    assert.ok(engine.received.some(m => m.method === 'Comment.enable'));
    rows = [{ id: 'c9', text: 'from the toolbar', status: 'open', element: 'Button', file: '', uri: '', anchor: 'a', line: 1, placed: false, handle: '0' }];
    engine.emit('Comment.changed', { origin: null, reason: 'added', id: 'c9', total: 1 });
    await until(() => panel.messages.some(m => m.type === 'comments' && m.comments.some(c => c.id === 'c9')));
});

test('a comment change reported while a read is running gets its own read', async t => {
    const pid = 870360 + process.pid;
    const row = { id: 'c9', text: 'mid-read', status: 'open', element: 'Button', file: '', uri: '', anchor: 'a', line: 1, placed: false, handle: '0' };
    let rows: Record<string, unknown>[] = [];
    let release!: () => void;
    const gate = new Promise<void>(resolve => { release = resolve; });
    let calls = 0;
    const engine = await FakeDevToolsEngine.start(pid, {
        methods: [...USED_METHODS],
        handlers: { 'Comment.list': async () => {
            const snapshot = rows;
            if (++calls === 1) { await gate; }
            return { total: snapshot.length, placed: 0, comments: snapshot };
        } },
    });
    t.mock.method(DevToolsCli.prototype, 'comments', async () => []);
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ready' });
    await until(() => calls === 1);
    rows = [row];
    engine.emit('Comment.changed', { origin: null, reason: 'added', id: 'c9', total: 1 });
    await new Promise(resolve => setTimeout(resolve, 50));
    release();
    await until(() => panel.messages.some(m => m.type === 'comments' && m.comments.some(c => c.id === 'c9')));
    const posted = panel.messages.filter(m => m.type === 'comments');
    assert.ok(posted.every(m => m.type === 'comments' && m.comments.length === 1), 'the read that predates the change is not posted');
});

test('window changes during a title lookup run one lookup and end on the newest list', async t => {
    const pid = 870370 + process.pid;
    let surfaces = [{ name: 'main', window: '11', active: true }];
    let release!: () => void;
    const gate = new Promise<void>(resolve => { release = resolve; });
    let lookups = 0;
    const engine = await FakeDevToolsEngine.start(pid, {
        methods: [...USED_METHODS],
        handlers: { 'Surface.list': () => ({ surfaces }) },
    });
    t.mock.method(DevToolsCli.prototype, 'windowTitles', async () => {
        lookups++;
        await gate;
        return new Map([['11', 'Main'], ['22', 'Second']]);
    });
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ready' });
    await until(() => panel.messages.some(m => m.type === 'surfaces'));
    surfaces = [...surfaces, { name: 'second', window: '22', active: false }];
    engine.emit('Surface.changed', { origin: null, reason: 'added', surfaceCount: 2, activeSurface: 'main' });
    await until(() => lookups === 1);
    surfaces = [surfaces[0]];
    engine.emit('Surface.changed', { origin: null, reason: 'removed', surfaceCount: 1, activeSurface: 'main' });
    engine.emit('Surface.changed', { origin: null, reason: 'active', surfaceCount: 1, activeSurface: 'main' });
    await new Promise(resolve => setTimeout(resolve, 50));
    release();
    await new Promise(resolve => setTimeout(resolve, 200));
    assert.equal(lookups, 1, 'one title lookup at a time');
    const posted = panel.messages.filter(m => m.type === 'surfaces');
    assert.ok(posted.every(m => m.type === 'surfaces' && m.surfaces.length === 1), 'the closed window never comes back');
});

test('a failed comment add explains a read-only store instead of a generic failure', async t => {
    const pid = 870400 + process.pid;
    const engine = await FakeDevToolsEngine.start(pid, {
        methods: [...USED_METHODS],
        handlers: { 'Comment.add': () => { throw new Error('winapp devtools comments add failed'); } },
    });
    t.mock.method(DevToolsCli.prototype, 'commentStoreProblem', async () => 'The comment store C:\\a\\.winapp\\ui-comments.json is read-only.');
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ready' });
    await until(() => panel.messages.some(m => m.type === 'comments'));
    panel.receive({ type: 'addComment', handle: 'h-title', text: 'note', requestId: 1 });
    await until(() => panel.messages.some(m => m.type === 'commentError'));
    const error = panel.messages.find(m => m.type === 'commentError');
    assert.ok(error?.type === 'commentError');
    assert.match(error.message, /is read-only\. The comment was not saved\./);
});

test('a comment the engine placed on screen gets no "may have been removed" note, as in the native window', async t => {
    const pid = 870400 + process.pid;
    const engine = await FakeDevToolsEngine.start(pid, {
        methods: [...USED_METHODS],
        handlers: { 'Comment.list': () => ({ total: 2, placed: 1, comments: [
            { id: 'on', text: 'a', status: 'open', element: 'Grid #AutoSuggestArea', file: 'Styles\\NavigationView.xaml', uri: '', anchor: 'x', line: 381, placed: true, handle: 'h-title' },
            { id: 'off', text: 'b', status: 'open', element: 'Grid #Gone', file: '', uri: '', anchor: 'y', line: 4, placed: false, handle: '0' },
        ] }) },
    });
    // The CLI cannot confirm a templated element's anchor offline, so it asks for confirmation on both.
    const note = 'The element may have been removed or renamed, so this comment is not linked to a line.';
    t.mock.method(DevToolsCli.prototype, 'comments', async () => ['on', 'off'].map(id => ({
        id, text: id, status: 'open', anchored: true, file: 'C:\\app\\Styles\\NavigationView.xaml',
        line: undefined, requiresConfirmation: true, diagnostic: note,
    })));
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ready' });
    await until(() => panel.messages.some(m => m.type === 'comments' && m.comments.length === 2));
    const list = panel.messages.filter(m => m.type === 'comments').at(-1);
    assert.ok(list?.type === 'comments');
    const [on, off] = list.comments;
    assert.deepEqual([on.diagnostic, on.requiresConfirmation, on.line], [undefined, undefined, 381]);
    assert.deepEqual([off.diagnostic, off.requiresConfirmation, off.line], [note, true, undefined]);
});

test('an off-screen comment carries no handle, and Edit replaces a comment through the CLI writer', async t => {
    const pid = 870500 + process.pid;
    const engine = await FakeDevToolsEngine.start(pid, {
        methods: [...USED_METHODS],
        handlers: { 'Comment.list': () => ({ total: 2, placed: 1, comments: [
            { id: 'on', text: 'a', status: 'open', element: 'Button #Go', file: '', uri: '', anchor: 'x', line: 3, placed: true, handle: 'h-title' },
            { id: 'off', text: 'b', status: 'open', element: 'Button #Gone', file: '', uri: '', anchor: 'y', line: 4, placed: false, handle: '0' },
        ] }) },
    });
    const runs: string[][] = [];
    t.mock.method(DevToolsCli.prototype, 'comments', async () => []);
    t.mock.method(DevToolsCli.prototype, 'run', async (args: string[]) => { runs.push(args); return {}; });
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ready' });
    await until(() => panel.messages.some(m => m.type === 'comments' && m.comments.length === 2));
    const list = panel.messages.filter(m => m.type === 'comments').at(-1);
    assert.ok(list?.type === 'comments');
    assert.deepEqual(list.comments.map(c => [c.id, c.handle, c.anchored, c.requiresConfirmation]),
        [['on', 'h-title', true, undefined], ['off', undefined, true, undefined]]);

    panel.receive({ type: 'addComment', handle: 'h-title', text: 'b, reworded', requestId: 7, id: 'on' });
    await until(() => panel.messages.some(m => m.type === 'commentAdded' && m.requestId === 7));
    assert.ok(!engine.received.some(m => m.method === 'Comment.add'), 'the protocol cannot replace a comment');
    const edit = runs.find(args => args.includes('add'));
    assert.deepEqual(edit?.slice(0, 10), ['devtools', 'comments', 'add', '--from-element', 'h-title', '--app', String(pid), '-t', 'b, reworded', '--id']);
    assert.equal(edit?.[10], 'on');
    assert.ok(!edit?.includes('--source-root'), 'the app\'s own project store, not the workspace');
});

test('the live list adds the resolved comments the engine leaves out, and a new comment\'s id reaches the pane', async t => {
    const pid = 870600 + process.pid;
    const engine = await FakeDevToolsEngine.start(pid, {
        methods: [...USED_METHODS],
        handlers: {
            'Comment.list': () => ({ total: 1, placed: 1, comments: [
                { id: 'open', text: 'a', status: 'open', element: 'Button #Go', file: '', uri: '', anchor: 'x', line: 3, placed: true, handle: 'h-title' },
            ] }),
            'Comment.add': () => ({ id: 'cmt_new', status: 'open', placed: false }),
        },
    });
    t.mock.method(DevToolsCli.prototype, 'comments', async () => [
        { id: 'open', text: 'a', status: 'open', anchored: true },
        { id: 'done', text: 'b', status: 'resolved', anchored: true, element: 'Grid' },
    ]);
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ready' });
    await until(() => panel.messages.some(m => m.type === 'comments' && m.comments.length === 2));
    const list = panel.messages.filter(m => m.type === 'comments').at(-1);
    assert.ok(list?.type === 'comments');
    assert.deepEqual(list.comments.map(c => [c.id, c.status]), [['open', 'open'], ['done', 'resolved']]);

    // The engine refuses to change a comment it does not list, so a resolved one is deleted through the CLI.
    const writes = t.mock.method(DevToolsCli.prototype, 'changeComment', async () => {});
    panel.receive({ type: 'deleteComment', id: 'done' });
    await until(() => writes.mock.callCount() === 1);
    assert.deepEqual(writes.mock.calls[0].arguments.slice(1), ['done', 'delete']);
    assert.ok(!engine.received.some(m => m.method === 'Comment.delete'));

    panel.receive({ type: 'addComment', handle: 'h-title', text: 'c', requestId: 3 });
    await until(() => panel.messages.some(m => m.type === 'commentAdded'));
    assert.deepEqual(panel.messages.find(m => m.type === 'commentAdded'), { type: 'commentAdded', requestId: 3, id: 'cmt_new' });
});

test('the engine echoing the panel\'s own selection does not steal keyboard focus', async t => {
    const pid = 830700 + process.pid;
    const engine = await FakeDevToolsEngine.start(pid, { methods: [...USED_METHODS] });
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ready' });
    await until(() => panel.messages.some(m => m.type === 'comments'));
    panel.receive({ type: 'selectNode', handle: 'h-title' });
    await until(() => panel.messages.some(m => m.type === 'properties'));
    const reveals = panel.reveals.length;
    engine.emit('Selection.picked', { handle: 'h-title' });
    await until(() => panel.messages.some(m => m.type === 'pickStateChanged'));
    await new Promise(resolve => setTimeout(resolve, 50));
    assert.equal(panel.reveals.length, reveals, 'revealing would move focus out of the tree');
});

test('a picked element disarms pick mode in the panel', async t => {
    const pid = 860000 + process.pid;
    const engine = await FakeDevToolsEngine.start(pid, { methods: [...USED_METHODS] });
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ready' });
    await until(() => panel.messages.some(m => m.type === 'comments'));
    engine.emit('Selection.picked', { handle: 'h-title' });
    await until(() => panel.messages.some(m => m.type === 'pickStateChanged' && m.armed === false));
});

test('hovering a row only highlights and never arms selection', async t => {
    const pid = 861000 + process.pid;
    const engine = await FakeDevToolsEngine.start(pid, { methods: [...USED_METHODS] });
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ready' });
    await until(() => panel.messages.some(m => m.type === 'comments'));
    panel.receive({ type: 'hoverNode', handle: 'h-title' });
    await until(() => engine.received.some(m => m.method === 'Overlay.highlight'));
    assert.ok(!engine.received.some(m => m.method === 'Selection.arm' || m.method === 'Selection.select'));
});

function duplicateNameEngine(pid: number, names: string[]) {
    return FakeDevToolsEngine.start(pid, {
        methods: [...USED_METHODS],
        handlers: {
            'VisualTree.enumerate': () => ({ nodes: [{
                handle: 'root', type: 'Grid', name: '', childCount: names.length,
                children: names.map((name, i) => ({ handle: `n${i}`, type: 'Button', name, childCount: 0, children: [] })),
            }] }),
            'Comment.add': params => {
                if (params.handle) { throw new Error('Element is stale'); }
                return { id: 'c1' };
            },
        },
    });
}

test('a stale comment anchor is not re-resolved by an ambiguous name', async t => {
    const pid = 862000 + process.pid;
    const engine = await duplicateNameEngine(pid, ['Dup', 'Dup']);
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ready' });
    await until(() => panel.messages.some(m => m.type === 'tree'));
    panel.receive({ type: 'addComment', handle: 'n1', text: 'too tight', requestId: 1 });
    await until(() => panel.messages.some(m => m.type === 'commentError'));
    const error = panel.messages.find(m => m.type === 'commentError');
    assert.match(error?.type === 'commentError' ? error.message : '', /stale/);
    assert.ok(!engine.received.some(m => m.method === 'Comment.add' && m.params.name));
    assert.ok(!panel.messages.some(m => m.type === 'commentAdded'));
});

test('a stale comment anchor never moves to a reused name from a later page', async t => {
    const pid = 863000 + process.pid;
    const engine = await duplicateNameEngine(pid, ['Only', 'Other']);
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ready' });
    await until(() => panel.messages.some(m => m.type === 'tree'));
    panel.receive({ type: 'addComment', handle: 'n0', text: 'too tight', requestId: 1 });
    await until(() => panel.messages.some(m => m.type === 'commentError'));
    assert.ok(!engine.received.some(m => m.method === 'Comment.add' && m.params.name));
    assert.ok(!panel.messages.some(m => m.type === 'commentAdded'));
});

test('app-driven value changes reach the selected element, unchanged polls post nothing', async t => {
    const pid = 866000 + process.pid;
    let text = 'Count: 0';
    const engine = await FakeDevToolsEngine.start(pid, {
        methods: [...USED_METHODS],
        handlers: { 'Property.get': () => ({ props: [{ name: 'Text', value: text, type: 'String' }] }) },
    });
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.visible = true;
    panel.receive({ type: 'ready' });
    await until(() => panel.messages.some(m => m.type === 'comments'));
    panel.receive({ type: 'selectNode', handle: 'counter' });
    const posted = () => panel.messages.filter(m => m.type === 'properties');
    await until(() => posted().length === 1);
    const gets = () => engine.received.filter(m => m.method === 'Property.get').length;
    const start = gets();
    await until(() => gets() > start);
    await new Promise(resolve => setTimeout(resolve, 50));
    assert.equal(posted().length, 1);

    text = 'Count: 2';
    await until(() => posted().length === 2);
    const last = posted().at(-1);
    assert.ok(last?.type === 'properties' && last.properties.props[0].value === 'Count: 2');
});

test('a rejected property write tells the webview so it can drop the edit marker', async t => {
    const pid = 868000 + process.pid;
    const engine = await FakeDevToolsEngine.start(pid, {
        methods: [...USED_METHODS],
        handlers: { 'HotReload.setProperty': () => {
            throw new Error("Cannot set property 'Width' to 'abc' (type Double): conversion to the requested XAML type failed (0x80004005)");
        } },
    });
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ready' });
    await until(() => panel.messages.some(m => m.type === 'comments'));
    panel.receive({ type: 'setProperty', handle: 'border', name: 'Width', value: 'abc', writeType: 'Double' });
    await until(() => panel.messages.some(m => m.type === 'setPropertyFailed'));
    assert.deepEqual(panel.messages.find(m => m.type === 'setPropertyFailed'),
        { type: 'setPropertyFailed', handle: 'border', name: 'Width', message: '"abc" is not a valid Double for Width.' });
});

test('a selected element removed by the app is deselected quietly and polling stops', async t => {
    const pid = 867000 + process.pid;
    let gone = false;
    const engine = await FakeDevToolsEngine.start(pid, {
        methods: [...USED_METHODS],
        handlers: {
            'Property.get': () => {
                if (gone) { throw Object.assign(new Error('handle or name not found'), { code: -32009 }); }
                return { props: [{ name: 'Text', value: 'Dynamic 0', type: 'String' }] };
            },
        },
    });
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.visible = true;
    panel.receive({ type: 'ready' });
    await until(() => panel.messages.some(m => m.type === 'comments'));
    panel.receive({ type: 'selectNode', handle: 'dynamic0' });
    await until(() => panel.messages.some(m => m.type === 'properties'));

    gone = true;
    await until(() => panel.messages.some(m => m.type === 'selectionCleared'));
    assert.deepEqual(panel.messages.find(m => m.type === 'selectionCleared'), { type: 'selectionCleared', handle: 'dynamic0' });
    assert.ok(!panel.messages.some(m => m.type === 'propertiesError' || (m.type === 'status' && m.status.state === 'error')));
    const gets = engine.received.filter(m => m.method === 'Property.get').length;
    await new Promise(resolve => setTimeout(resolve, 1300));
    assert.equal(engine.received.filter(m => m.method === 'Property.get').length, gets, 'the removed handle is not re-polled');
});

test('a XAML file saved since the build gives a declaration with no line', async t => {
    const pid = 866100 + process.pid;
    const engine = await FakeDevToolsEngine.start(pid, { methods: [...USED_METHODS], handlers: {
        'Source.get': () => ({ handle: 'h', kind: 'xaml', fileName: 'ms-appx:///MainPage.xaml', lineNumber: 15, columnNumber: 9, authoredState: 'stale' }),
    } });
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ready' });
    await until(() => panel.messages.some(m => m.type === 'comments'));
    panel.receive({ type: 'selectNode', handle: 'h' });
    await until(() => panel.messages.some(m => m.type === 'properties'));
    const props = panel.messages.find(m => m.type === 'properties');
    assert.deepEqual(props?.type === 'properties' && props.properties.source, { file: 'ms-appx:///MainPage.xaml', stale: true });
});

test('opening Size & spacing reads the layout; the panel never toggles the in-app adorners', async t => {
    const pid = 866200 + process.pid;
    const engine = await FakeDevToolsEngine.start(pid, {
        methods: [...USED_METHODS],
        handlers: { 'Layout.get': params => ({ handle: params.handle, actual: { w: 10, h: 10 } }) },
    });
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ready' });
    await until(() => panel.messages.some(m => m.type === 'comments'));
    panel.receive({ type: 'selectNode', handle: 'box' });
    await until(() => panel.messages.some(m => m.type === 'properties'));
    assert.ok(!engine.received.some(m => m.method === 'Layout.get'), 'collapsed: nothing is measured');
    panel.receive({ type: 'layoutExpanded', handle: 'box', open: true });
    await until(() => panel.messages.some(m => m.type === 'layout'));
    assert.ok(!engine.received.some(m => m.method === 'Overlay.layout'));
});

test('navigating away from the selected element deselects it without a status error', async t => {
    const pid = 866500 + process.pid;
    let page = 'inspect';
    const engine = await FakeDevToolsEngine.start(pid, {
        methods: [...USED_METHODS],
        handlers: {
            'VisualTree.enumerate': params => {
                if (params.rootHandle === 'heading' && page !== 'inspect') {
                    throw Object.assign(new Error('handle or name not found'), { code: -32009 });
                }
                const leaf = page === 'inspect' ? 'heading' : 'details';
                return { nodes: [{ handle: 'root', type: 'Grid', name: '', childCount: 1, children: [
                    { handle: leaf, type: 'TextBlock', name: leaf, childCount: 0, children: [] }] }] };
            },
        },
    });
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ready' });
    await until(() => panel.messages.some(m => m.type === 'comments'));
    panel.receive({ type: 'selectNode', handle: 'heading' });
    await until(() => panel.messages.some(m => m.type === 'properties'));

    page = 'details';
    engine.emit('VisualTree.changed', {});
    await until(() => panel.messages.some(m => m.type === 'selectionCleared'));
    assert.ok(!panel.messages.some(m => m.type === 'status' && m.status.state === 'error'), 'no raw engine error in the status line');
});

test('a handle whose slot was reused after navigation is deselected quietly too', async t => {
    const pid = 866600 + process.pid;
    let gone = false;
    const engine = await FakeDevToolsEngine.start(pid, { methods: [...USED_METHODS], handlers: {
        'Property.get': () => {
            if (gone) { throw Object.assign(new Error('handle slot reused since minted'), { code: -32001 }); }
            return { props: [] };
        },
    } });
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.visible = true;
    panel.receive({ type: 'ready' });
    await until(() => panel.messages.some(m => m.type === 'comments'));
    panel.receive({ type: 'selectNode', handle: 'h' });
    await until(() => panel.messages.some(m => m.type === 'properties'));
    gone = true;
    await until(() => panel.messages.some(m => m.type === 'selectionCleared'));
    assert.ok(!panel.messages.some(m => m.type === 'propertiesError' || (m.type === 'status' && m.status.state === 'error')));
});

test('a webview reloaded by moving it to a new window gets the tree and selection again', async t => {
    const pid = 866700 + process.pid;
    const engine = await FakeDevToolsEngine.start(pid, { methods: [...USED_METHODS] });
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ready' });
    await until(() => panel.messages.some(m => m.type === 'comments'));
    panel.receive({ type: 'selectNode', handle: 'h' });
    await until(() => panel.messages.some(m => m.type === 'properties'));
    const at = panel.messages.length;
    panel.receive({ type: 'ready' });
    const after = () => panel.messages.slice(at).map(m => m.type);
    await until(() => after().includes('properties'));
    for (const type of ['status', 'capabilities', 'tree', 'comments', 'selectHandle', 'properties']) {
        assert.ok(after().includes(type as never), `${type} is sent again`);
    }
    assert.equal(engine.received.filter(m => m.method === 'Inspector.registerExternal').length, 1, 'the connection is reused');
});

test('an element with no row in the tree keeps its properties and gets a plain note, not a raw error', async t => {
    const pid = 866800 + process.pid;
    const engine = await FakeDevToolsEngine.start(pid, { methods: [...USED_METHODS], handlers: {
        'VisualTree.enumerate': params => params.rootHandle === 'part' ? { nodes: [] }
            : { nodes: [{ handle: 'root', type: 'Grid', name: '', childCount: 0, children: [] }] },
    } });
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ready' });
    await until(() => panel.messages.some(m => m.type === 'comments'));
    panel.receive({ type: 'selectNode', handle: 'part' });
    await until(() => panel.messages.some(m => m.type === 'properties'));
    const at = panel.messages.length;
    panel.receive({ type: 'refreshTree', authored: true });
    await until(() => panel.messages.slice(at).some(m => m.type === 'status'));
    const later = panel.messages.slice(at);
    assert.ok(!later.some(m => m.type === 'status' && m.status.state === 'error'), 'no raw engine error');
    assert.ok(later.some(m => m.type === 'status' && m.status.state === 'notice' && /popup, or Just my XAML/.test(m.status.message ?? '')));
    assert.ok(!later.some(m => m.type === 'selectionCleared'), 'the element is still selected');
});

test('focus tracking names the element instead of showing its handle', async t => {
    const pid = 866900 + process.pid;
    const engine = await FakeDevToolsEngine.start(pid, { methods: [...USED_METHODS], handlers: {
        'VisualTree.enumerate': () => ({ nodes: [{ handle: 'root', type: 'Grid', name: '', childCount: 1, children: [
            { handle: 'btn', type: 'Microsoft.UI.Xaml.Controls.Button', name: 'SubmitButton', childCount: 0, children: [] }] }] }),
    } });
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ready' });
    await until(() => panel.messages.some(m => m.type === 'tree'));
    panel.receive({ type: 'toggleFocusTracking', armed: true });
    engine.emit('Focus.changed', { handle: 'btn', origin: null, generation: 1 });
    await until(() => panel.messages.some(m => m.type === 'focusChanged'));
    const focus = panel.messages.find(m => m.type === 'focusChanged');
    assert.equal(focus?.type === 'focusChanged' && focus.label, 'Button #SubmitButton');
    // An element with no row (a dropdown item) is named from the event itself.
    engine.emit('Focus.changed', { handle: 'item', origin: null, generation: 2, type: 'Microsoft.UI.Xaml.Controls.ComboBoxItem', name: '' });
    await until(() => panel.messages.filter(m => m.type === 'focusChanged').length === 2);
    const item = panel.messages.filter(m => m.type === 'focusChanged').at(-1);
    assert.equal(item?.type === 'focusChanged' && item.label, 'ComboBoxItem');
});

test('the panel answers its webview\'s ping, so the tab knows the extension still hears it', async t => {
    const pid = 867100 + process.pid;
    const engine = await FakeDevToolsEngine.start(pid, { methods: [...USED_METHODS] });
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ping' });
    await until(() => panel.messages.some(m => m.type === 'pong'));
});

test('a panel restored in Restricted Mode closes instead of reconnecting', () => {
    const restored = new Panel();
    let closed = false;
    restored.dispose = () => { closed = true; };
    stub.workspace.isTrusted = false;
    try {
        DevToolsPanel.restore(restored as never, { identity: { processId: process.pid, sourceRoot: process.cwd() } }, extensionUri);
    } finally {
        stub.workspace.isTrusted = true;
    }
    assert.ok(closed);
});

test('a page restored with Just my XAML off gets the full tree, not the authored one', async t => {
    const pid = 867100 + process.pid;
    const engine = await FakeDevToolsEngine.start(pid, { methods: [...USED_METHODS] });
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ready', authored: false });
    await until(() => engine.received.some(m => m.method === 'VisualTree.enumerate'));
    assert.equal(engine.received.find(m => m.method === 'VisualTree.enumerate')?.params.authored, false);
});

test('turning Just my XAML back on moves a hidden selection to the nearest authored element, with no extra root', async t => {
    const pid = 867150 + process.pid;
    const node = (handle: string, type: string, children: unknown[] = [], name = '') => ({ handle, type, name, childCount: children.length, children });
    const raw = [node('root', 'Grid', [node('presenter', 'Microsoft.UI.Xaml.Controls.ContentPresenter',
        [node('part', 'Microsoft.UI.Xaml.Controls.Grid', [], 'PART_Root')], 'ClientAreaPresenter')], 'LayoutRoot'),
    node('popup', 'Microsoft.UI.Xaml.Controls.Primitives.PopupRoot')];
    const engine = await FakeDevToolsEngine.start(pid, { methods: [...USED_METHODS], handlers: {
        'VisualTree.enumerate': params => ({ nodes: params.authored === false ? raw : [node('root', 'Grid', [], 'LayoutRoot')] }),
        'VisualTree.getAppAuthored': () => ({ appAuthored: ['root'], sourceInstrumented: true, truncated: false,
            classifiedNodes: 4, censusNodes: 4, classifier: 'test' }),
    } });
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ready', authored: false });
    await until(() => panel.messages.some(m => m.type === 'comments'));
    panel.receive({ type: 'selectNode', handle: 'presenter' });
    await until(() => panel.messages.some(m => m.type === 'properties' && m.properties.handle === 'presenter'));

    let at = panel.messages.length;
    panel.receive({ type: 'refreshTree', authored: true });
    // A second refresh, like one from a tree change, overtakes the toggle's and must still move the selection.
    panel.receive({ type: 'refreshTree', authored: true });
    await until(() => panel.messages.slice(at).some(m => m.type === 'properties' && m.properties.handle === 'root'));
    const trees = panel.messages.slice(at).filter(m => m.type === 'tree');
    assert.deepEqual(trees.at(-1)?.type === 'tree' ? trees.at(-1)!.tree.nodes.map(n => n.handle) : [], ['root'], 'no ghost raw root');
    await until(() => panel.messages.slice(at).some(m => m.type === 'selectHandle' && m.handle === 'root'));
    const notice = panel.messages.slice(at).find(m => m.type === 'status' && m.status.state === 'notice');
    assert.match(notice?.type === 'status' ? notice.status.message ?? '' : '',
        /ContentPresenter #ClientAreaPresenter isn't from your XAML.*nearest element you did write: Grid #LayoutRoot/);

    // Nothing above a popup's root is the app's, so the selection clears.
    panel.receive({ type: 'refreshTree', authored: false });
    panel.receive({ type: 'selectNode', handle: 'popup' });
    await until(() => panel.messages.some(m => m.type === 'properties' && m.properties.handle === 'popup'));
    at = panel.messages.length;
    panel.receive({ type: 'refreshTree', authored: true });
    await until(() => panel.messages.slice(at).some(m => m.type === 'selectionCleared' && m.handle === 'popup'));
    assert.ok(!panel.messages.slice(at).some(m => m.type === 'tree' && m.tree.nodes.length > 1), 'no ghost raw root');
});

test('applying a binding re-reads its status at once, though the value it gives is unchanged', async t => {
    const pid = 867250 + process.pid;
    let path = 'FilterTxt';
    const engine = await FakeDevToolsEngine.start(pid, { methods: [...USED_METHODS], handlers: {
        'Property.get': () => ({ props: [{ name: 'Text', value: '', valueType: 'String', binding: `{Binding ${path}}` }] }),
        'Binding.diagnose': () => path === 'FilterTxt'
            ? { state: 'bad-segment', path, segment: path, reason: `no public property or field '${path}' on Vm` }
            : { state: 'evaluated', path, mode: 'OneWay', resolvedValue: '' },
        'Binding.install': params => { path = String(params.path); return { state: 'installed', undo: [{ method: 'Binding.restore', params: {} }] }; },
        'Binding.restore': () => { path = 'FilterTxt'; return { state: 'restored' }; },
    } });
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ready' });
    await until(() => panel.messages.some(m => m.type === 'comments'));
    panel.receive({ type: 'selectNode', handle: 'h' });
    panel.receive({ type: 'diagnoseBinding', handle: 'h', name: 'Text' });
    const bindings = () => panel.messages.filter(m => m.type === 'binding').map(m => m.type === 'binding' ? m.binding : undefined);
    await until(() => bindings().length === 1);
    assert.equal(bindings()[0]?.status, 'Broken at FilterTxt');

    panel.receive({ type: 'installBinding', handle: 'h', name: 'Text', path: 'FilterText', mode: 'OneWay', firstEdit: true });
    await until(() => bindings().length === 2);
    assert.deepEqual([bindings()[1]?.status, bindings()[1]?.path], ['Works', 'FilterText']);

    panel.receive({ type: 'undoEdit', handle: 'h', name: 'Text' });
    await until(() => bindings().length === 3);
    assert.equal(bindings()[2]?.status, 'Broken at FilterTxt', 'Restore original puts the broken binding back');
});

test('replacing a binding re-checks its health, though the property name is the same', async t => {
    const pid = 867300 + process.pid;
    let expression = '{Binding DoesNotExist}';
    const engine = await FakeDevToolsEngine.start(pid, { methods: [...USED_METHODS], handlers: {
        'Property.get': () => ({ props: [{ name: 'Text', value: '', valueType: 'String', binding: expression }] }),
        'Binding.diagnose': () => ({ state: expression.includes('DoesNotExist') ? 'bad-segment' : 'evaluated' }),
    } });
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.visible = true;
    panel.receive({ type: 'ready' });
    await until(() => panel.messages.some(m => m.type === 'comments'));
    panel.receive({ type: 'selectNode', handle: 'h' });
    await until(() => panel.messages.some(m => m.type === 'bindingHealth'));
    expression = '{Binding Title}';
    panel.receive({ type: 'selectNode', handle: 'h' });
    await until(() => panel.messages.filter(m => m.type === 'bindingHealth').length === 2);
    assert.deepEqual(panel.messages.filter(m => m.type === 'bindingHealth').at(-1), { type: 'bindingHealth', handle: 'h', broken: [] });
});

test('switching windows clears the selection made in the window left behind', async t => {
    const pid = 867400 + process.pid;
    const engine = await FakeDevToolsEngine.start(pid, { methods: [...USED_METHODS] });
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ready' });
    await until(() => panel.messages.some(m => m.type === 'comments'));
    panel.receive({ type: 'selectNode', handle: 'in-window-a' });
    await until(() => panel.messages.some(m => m.type === 'properties'));
    panel.receive({ type: 'setSurface', surface: 'Second window' });
    await until(() => panel.messages.some(m => m.type === 'selectionCleared' && m.handle === 'in-window-a'));
    await new Promise(resolve => setTimeout(resolve, 100));
    assert.ok(!engine.received.some(m => m.method === 'VisualTree.enumerate' && m.params.rootHandle === 'in-window-a'),
        'the old window\'s element is not pulled into the new tree');
});

test('a broken binding is reported for its collapsed row, once per element', async t => {
    const pid = 867200 + process.pid;
    const engine = await FakeDevToolsEngine.start(pid, { methods: [...USED_METHODS], handlers: {
        'Property.get': () => ({ props: [
            { name: 'Text', value: '', valueType: 'String', binding: '{Binding DoesNotExist}' },
            { name: 'Tag', value: 'x', valueType: 'String', binding: '{Binding Title}' },
            { name: 'Width', value: '10', valueType: 'Double' }] }),
        'Binding.diagnose': params => ({ state: params.prop === 'Text' ? 'bad-segment' : 'evaluated' }),
    } });
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.visible = true;
    panel.receive({ type: 'ready' });
    await until(() => panel.messages.some(m => m.type === 'comments'));
    panel.receive({ type: 'selectNode', handle: 'h' });
    await until(() => panel.messages.some(m => m.type === 'bindingHealth'));
    assert.deepEqual(panel.messages.find(m => m.type === 'bindingHealth'), { type: 'bindingHealth', handle: 'h', broken: ['Text'] });
    assert.ok(!engine.received.some(m => m.method === 'Binding.capture'), 'the check changes nothing in the app');
    const diagnoses = engine.received.filter(m => m.method === 'Binding.diagnose').length;
    assert.equal(diagnoses, 2);
    panel.receive({ type: 'selectNode', handle: 'h' });
    await new Promise(resolve => setTimeout(resolve, 1300));
    assert.equal(engine.received.filter(m => m.method === 'Binding.diagnose').length, diagnoses, 'not re-checked on reload or poll');
});

test('a window the engine cannot switch to is explained, not silently undone', async t => {
    const pid = 867300 + process.pid;
    const engine = await FakeDevToolsEngine.start(pid, { methods: [...USED_METHODS], handlers: {
        'Surface.setActive': () => { throw Object.assign(new Error('internal error'), { code: -32603 }); },
    } });
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ready' });
    await until(() => panel.messages.some(m => m.type === 'comments'));
    panel.receive({ type: 'setSurface', surface: 'Second window' });
    await until(() => panel.messages.some(m => m.type === 'status' && m.status.state === 'notice'));
    const status = panel.messages.find(m => m.type === 'status' && m.status.state === 'notice');
    assert.equal(status?.type === 'status' && status.status.message,
        'DevTools couldn\'t switch to "Second window", so the tree still shows the previous window.');
});

test('with two windows the tree shows the chosen window only', async t => {
    const pid = 867400 + process.pid;
    let active = 'Main';
    const engine = await FakeDevToolsEngine.start(pid, { methods: [...USED_METHODS], handlers: {
        'Surface.list': () => ({ activeSurface: active, surfaces: [
            { name: 'Main', window: '100', rootHandle: 'r1', active: active === 'Main' },
            { name: 'Second', window: '200', rootHandle: 'r2', active: active === 'Second' }] }),
        'Surface.setActive': params => { active = String(params.name); return { activeSurface: active, changed: true }; },
    } });
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ready' });
    const windows = () => engine.received.filter(m => m.method === 'VisualTree.enumerate' && !m.params.rootHandle).map(m => m.params.window);
    await until(() => windows().includes('100'));
    panel.receive({ type: 'setSurface', surface: 'Second' });
    await until(() => windows().at(-1) === '200');
});

test('an edit saved to an element the user has left does not pull the panel back', async t => {
    const pid = 864000 + process.pid;
    const engine = await FakeDevToolsEngine.start(pid, { methods: [...USED_METHODS] });
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ready' });
    await until(() => panel.messages.some(m => m.type === 'comments'));
    panel.receive({ type: 'selectNode', handle: 'first' });
    panel.receive({ type: 'selectNode', handle: 'second' });
    await until(() => engine.received.filter(m => m.method === 'Property.get').length >= 2);
    const before = engine.received.length;
    panel.receive({ type: 'setProperty', handle: 'first', name: 'Width', value: '10', writeType: 'Double' });
    await until(() => engine.received.some(m => m.method === 'HotReload.setProperty'));
    await new Promise(resolve => setTimeout(resolve, 100));
    assert.ok(!engine.received.slice(before).some(m => m.method === 'Property.get' && m.params.handle === 'first'));

    panel.receive({ type: 'setProperty', handle: 'second', name: 'Width', value: '10', writeType: 'Double' });
    await until(() => engine.received.slice(before).some(m => m.method === 'Property.get' && m.params.handle === 'second'));
});

test('a delayed highlight cannot send an obsolete selection or reveal an old local echo', async t => {
    const pid = 868000 + process.pid;
    let release!: () => void;
    const held = new Promise<void>(resolve => { release = resolve; });
    const engine = await FakeDevToolsEngine.start(pid, {
        methods: [...USED_METHODS],
        handlers: {
            'Overlay.highlight': async params => {
                if (params.handle === 'first') { await held; }
                return {};
            },
        },
    });

    t.after(async () => { release(); DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ready' });
    await until(() => panel.messages.some(m => m.type === 'comments'));
    panel.receive({ type: 'selectNode', handle: 'first' });
    await until(() => engine.received.some(m => m.method === 'Overlay.highlight' && m.params.handle === 'first'));
    panel.receive({ type: 'selectNode', handle: 'second' });
    await until(() => engine.received.some(m => m.method === 'Selection.select' && m.params.handle === 'second'));
    const reveals = panel.reveals.length;
    release();
    // The live engine names the panel's own changes by its negotiate connection id.
    engine.emit('Selection.picked', { handle: 'first', origin: 'fake-connection' });
    await new Promise(resolve => setTimeout(resolve, 100));
    assert.ok(!engine.received.some(m => m.method === 'Selection.select' && m.params.handle === 'first'));
    assert.equal(panel.reveals.length, reveals);
});

test('a failed CLI detail read keeps the engine\'s live comments on screen', async t => {
    const pid = 870500 + process.pid;
    const engine = await FakeDevToolsEngine.start(pid, {
        methods: [...USED_METHODS],
        handlers: { 'Comment.list': () => ({ comments: [{ id: 'c1', text: 'live note', status: 'open', placed: true }] }) },
    });
    t.mock.method(DevToolsCli.prototype, 'comments', async () => {
        throw new Error('Command failed: winapp.exe devtools comments list --source-root C:\\app --json');
    });
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ready' });
    await until(() => panel.messages.some(m => m.type === 'comments'));
    const shown = panel.messages.filter(m => m.type === 'comments').at(-1);
    assert.ok(shown?.type === 'comments');
    assert.deepEqual(shown.comments.map(c => c.id), ['c1']);
    assert.equal(shown.storeError, undefined);
});

test('a saved-comments panel with no running app does not poll the CLI', async t => {
    let reads = 0;
    t.mock.method(DevToolsCli.prototype, 'comments', async () => { reads++; return []; });
    t.after(() => DevToolsPanel.disposeAll());
    await DevToolsPanel.showComments(extensionUri, path.resolve('offline-root'));
    const panel = panels.at(-1)!;
    panel.visible = true;
    panel.receive({ type: 'ready' });
    panel.receive({ type: 'loadComments' });
    await until(() => reads >= 1);
    // Opening asks twice (connect and the tab); the second runs once after the first, then reads stop.
    await new Promise(resolve => setTimeout(resolve, 500));
    const afterOpen = reads;
    await new Promise(resolve => setTimeout(resolve, 3500));
    assert.equal(reads, afterOpen, 'no CLI read per poll tick while offline');
});

test('a literal write waits for the pending binding capture', async t => {
    const pid = 869000 + process.pid;
    let release!: () => void;
    const held = new Promise<void>(resolve => { release = resolve; });
    const engine = await FakeDevToolsEngine.start(pid, {
        methods: [...USED_METHODS],
        handlers: {
            'Binding.diagnose': () => ({ state: 'evaluated' }),
            'Binding.capture': async () => { await held; return {}; },
        },
    });
    t.after(async () => { release(); DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ready' });
    await until(() => panel.messages.some(m => m.type === 'comments'));
    panel.receive({ type: 'diagnoseBinding', handle: 'h-title', name: 'Text' });
    await until(() => engine.received.some(m => m.method === 'Binding.capture'));
    panel.receive({ type: 'setProperty', handle: 'h-title', name: 'Text', value: 'literal', writeType: 'String' });
    await new Promise(resolve => setTimeout(resolve, 100));
    assert.ok(!engine.received.some(m => m.method === 'HotReload.setProperty'));
    release();
    await until(() => engine.received.some(m => m.method === 'HotReload.setProperty'));
    assert.ok(engine.received.findIndex(m => m.method === 'Binding.capture')
        < engine.received.findIndex(m => m.method === 'HotReload.setProperty'));
});

test('Restore binding clicked right after Apply waits for the capture and the literal write', async t => {
    const pid = 869100 + process.pid;
    let release!: () => void;
    const held = new Promise<void>(resolve => { release = resolve; });
    const engine = await FakeDevToolsEngine.start(pid, {
        methods: [...USED_METHODS],
        handlers: {
            'Binding.diagnose': () => ({ state: 'evaluated' }),
            'Binding.capture': async () => { await held; return { state: 'captured', restoreKind: 'binding' }; },
            'Binding.restore': () => ({ state: 'restored' }),
        },
    });
    t.after(async () => { release(); DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ready' });
    await until(() => panel.messages.some(m => m.type === 'comments'));
    panel.receive({ type: 'diagnoseBinding', handle: 'h-title', name: 'Text' });
    await until(() => engine.received.some(m => m.method === 'Binding.capture'));
    panel.receive({ type: 'setProperty', handle: 'h-title', name: 'Text', value: 'literal', writeType: 'String' });
    panel.receive({ type: 'restoreBinding', handle: 'h-title', name: 'Text', confirm: false });
    await new Promise(resolve => setTimeout(resolve, 100));
    assert.ok(!engine.received.some(m => m.method === 'Binding.restore'), 'the restore waits');
    release();
    await until(() => engine.received.some(m => m.method === 'Binding.restore'));
    const order = engine.received.map(m => m.method).filter(m => ['Binding.capture', 'HotReload.setProperty', 'Binding.restore'].includes(m));
    assert.deepEqual(order, ['Binding.capture', 'HotReload.setProperty', 'Binding.restore']);
});

test('VisualTree.invalidated re-reads the tree and tells the webview why', async t => {
    const pid = 871000 + process.pid;
    const engine = await FakeDevToolsEngine.start(pid, { methods: [...USED_METHODS] });
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ready' });
    await until(() => panel.messages.some(m => m.type === 'comments'));
    const enumerations = () => engine.received.filter(m => m.method === 'VisualTree.enumerate').length;
    const before = enumerations();
    engine.emit('VisualTree.invalidated', { reason: 'window content replaced' });
    await until(() => panel.messages.some(m => m.type === 'treeInvalidated'));
    assert.deepEqual(panel.messages.find(m => m.type === 'treeInvalidated'), { type: 'treeInvalidated', reason: 'window content replaced' });
    await until(() => enumerations() > before);
});

test('an app that refuses the inspector registration says so instead of failing silently', async t => {
    const pid = 871100 + process.pid;
    const refusal = 'The native inspector window is active, so another inspector cannot be registered.';
    const engine = await FakeDevToolsEngine.start(pid, { methods: [...USED_METHODS], handlers: {
        'Inspector.registerExternal': () => { throw Object.assign(new Error(refusal), { code: -32003 }); },
    } });
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ready' });
    await until(() => panel.messages.some(m => m.type === 'status' && m.status.state === 'error'));
    const status = panel.messages.find(m => m.type === 'status' && m.status.state === 'error');
    assert.ok(status?.type === 'status' && status.status.message?.includes(refusal), JSON.stringify(status));
    assert.equal(engine.inspectorOwner, undefined);
    // The rest of the panel still works against the app.
    await until(() => panel.messages.some(m => m.type === 'tree'));
});

test('when the inspected window closes, the picker drops it and the tree stops scoping to it', async t => {
    const pid = 871200 + process.pid;
    let surfaces = [
        { name: 'Main', window: '100', rootHandle: 'r1', active: false },
        { name: 'Second', window: '200', rootHandle: 'r2', active: true },
    ];
    const engine = await FakeDevToolsEngine.start(pid, { methods: [...USED_METHODS], handlers: {
        'Surface.list': () => ({ surfaces }),
    } });
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ready' });
    const roots = () => engine.received.filter(m => m.method === 'VisualTree.enumerate' && !m.params.rootHandle);
    await until(() => roots().some(m => m.params.window === '200'));
    await until(() => panel.messages.some(m => m.type === 'surfaces' && m.surfaces.length === 2));
    const seen = roots().length;
    surfaces = [{ name: 'Main', window: '100', rootHandle: 'r1', active: true }];
    engine.emit('Surface.changed', { origin: null, reason: 'removed', surfaceCount: 1, activeSurface: 'Main' });
    await until(() => panel.messages.some(m => m.type === 'surfaces' && m.surfaces.length === 1));
    await until(() => roots().length > seen);
    assert.ok(!('window' in roots().at(-1)!.params), JSON.stringify(roots().at(-1)!.params));
});

test('a filter Just my XAML leaves empty is counted over the whole tree, by type and #name', async t => {
    const pid = 851700 + process.pid;
    const node = (handle: string, type: string, children: unknown[] = [], name = '') => ({ handle, type, name, childCount: children.length, children });
    const engine = await FakeDevToolsEngine.start(pid, { methods: [...USED_METHODS], handlers: {
        'VisualTree.enumerate': params => ({ nodes: params.authored === false
            ? [node('root', 'Grid', [node('sv', 'Microsoft.UI.Xaml.Controls.ScrollViewer', [
                node('scp1', 'Microsoft.UI.Xaml.Controls.ScrollContentPresenter'), node('scp2', 'Microsoft.UI.Xaml.Controls.ScrollContentPresenter', [], 'Inner')])])]
            : [node('root', 'Grid')] }),
    } });
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ready' });
    await until(() => panel.messages.some(m => m.type === 'tree'));
    const answer = (query: string) => panel.messages.flatMap(m => m.type === 'hiddenMatches' && m.query === query ? [m.count] : [])[0];
    panel.receive({ type: 'countHiddenMatches', query: 'ScrollContentPresenter' });
    panel.receive({ type: 'countHiddenMatches', query: '#inner' });
    await until(() => answer('scrollcontentpresenter') !== undefined && answer('#inner') !== undefined);
    assert.equal(answer('scrollcontentpresenter'), 2);
    assert.equal(answer('#inner'), 1);
});

test('the last live edit is remembered for the app, so a crash right after it can name it', async t => {
    const pid = 851900 + process.pid;
    const engine = await FakeDevToolsEngine.start(pid, { methods: [...USED_METHODS] });
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ready' });
    await until(() => panel.messages.some(m => m.type === 'comments'));
    assert.equal(DevToolsPanel.lastEditFor(pid), undefined);
    panel.receive({ type: 'setProperty', handle: 'h-title', name: 'MinWidth', value: 'Infinity', writeType: 'Double' });
    await until(() => engine.received.some(m => m.method === 'HotReload.setProperty'));
    assert.deepEqual(DevToolsPanel.lastEditFor(pid), { name: 'MinWidth', secondsAgo: 0 });
    assert.equal(DevToolsPanel.lastEditFor(pid), undefined, 'read once, by the run that ended');
});

test('a crash still names the last edit when the app exits long after its DevTools pipe dropped', async t => {
    const pid = 851950 + process.pid;
    const engine = await FakeDevToolsEngine.start(pid, { methods: [...USED_METHODS] });
    t.after(async () => { DevToolsPanel.disposeAll(); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ready' });
    await until(() => panel.messages.some(m => m.type === 'comments'));
    panel.receive({ type: 'setProperty', handle: 'h-title', name: 'FontSize', value: '1e6', writeType: 'Double' });
    await until(() => engine.received.some(m => m.method === 'HotReload.setProperty'));
    await engine.stop();
    await until(() => panel.onDispose === undefined);
    const now = Date.now();
    t.mock.method(Date, 'now', () => now + 85_000);
    assert.deepEqual(DevToolsPanel.lastEditFor(pid), { name: 'FontSize', secondsAgo: 0 });
});

test('time the app spent stopped in the debugger does not count toward a crash naming the last edit', async t => {
    const pid = 851970 + process.pid;
    const engine = await FakeDevToolsEngine.start(pid, { methods: [...USED_METHODS] });
    t.after(async () => { DevToolsPanel.disposeAll(); DevToolsPanel.closeFor(pid); await engine.stop(); });
    await DevToolsPanel.show(pid, extensionUri);
    const panel = panels.at(-1)!;
    panel.receive({ type: 'ready' });
    await until(() => panel.messages.some(m => m.type === 'comments'));
    const edit = async () => {
        const start = Date.now();
        panel.receive({ type: 'setProperty', handle: 'h-title', name: 'MinWidth', value: 'Infinity', writeType: 'Double' });
        await until(() => engine.received.filter(m => m.method === 'HotReload.setProperty').length > 0);
        engine.received.length = 0;
        return start;
    };
    const tracker = debugTracker(pid)!;
    const clock = { now: 0 };
    let start = await edit();
    const mock = t.mock.method(Date, 'now', () => clock.now);
    // As in the study: stopped at Debugger.Break a second later, continued after 40 s, exited 42 s after the edit.
    clock.now = start + 1_000; tracker.onDidSendMessage!(STOPPED);
    clock.now = start + 41_000; tracker.onWillReceiveMessage!(CONTINUE);
    clock.now = start + 42_000;
    assert.deepEqual(DevToolsPanel.lastEditFor(pid), { name: 'MinWidth', secondsAgo: 2, pausedInDebugger: true });

    mock.mock.restore();
    start = await edit();
    t.mock.method(Date, 'now', () => clock.now);
    // Still stopped on the crash when the app exits.
    clock.now = start + 3_000; tracker.onDidSendMessage!(STOPPED);
    clock.now = start + 60_000;
    assert.deepEqual(DevToolsPanel.lastEditFor(pid), { name: 'MinWidth', secondsAgo: 3, pausedInDebugger: true });
});

test('the tree total is the engine\'s count for the tree shown', () => {
    const result = { nodes: [], authored: true, authoredNodes: 29, censusNodes: 216 };
    assert.equal(treeTotal(result, true), 29);
    assert.equal(treeTotal(result, false), 216);
    assert.equal(treeTotal([], false), undefined, 'a raw array carries no count');
});

test('after an extension host restart, the old host\'s dead DevTools tabs close before a new panel opens', async t => {
    const pid = 852100 + process.pid;
    const engine = await FakeDevToolsEngine.start(pid, { methods: [...USED_METHODS] });
    const TabInputWebview = stub.TabInputWebview;
    const dead = { input: new TabInputWebview('mainThreadWebview-winapp.devToolsPanel') };
    const other = { input: new TabInputWebview('mainThreadWebview-markdown.preview') };
    const closed: unknown[][] = [];
    (stub.window as Record<string, unknown>).tabGroups = { all: [{ tabs: [dead, other] }], close: async (tabs: unknown[]) => { closed.push(tabs); return true; } };
    t.after(async () => {
        delete (stub.window as Record<string, unknown>).tabGroups;
        DevToolsPanel.disposeAll(); await engine.stop();
    });
    DevToolsPanel.disposeAll();
    await DevToolsPanel.show(pid, extensionUri);
    assert.deepEqual(closed, [[dead]]);
    // While this host owns a panel, a DevTools tab may be its own; nothing else is closed.
    await DevToolsPanel.showComments(extensionUri, path.join(os.tmpdir(), 'other-project'));
    assert.equal(closed.length, 1);
});

test('a dead DevTools tab left by a restarted extension host closes on its own soon after startup', async t => {
    // Labels as panelTitle writes them; a background tab is restored only when shown, so a live one may be unrestored.
    const tab = (label: string) => ({ label, input: new stub.TabInputWebview('mainThreadWebview-winapp.devToolsPanel') });
    const dead = tab('WinUI DevTools \u00B7 App (PID 4194303)');
    const live = tab(`WinUI DevTools \u00B7 node (PID ${process.pid})`);
    const comments = tab('DevTools Comments');
    const closed: unknown[][] = [];
    (stub.window as Record<string, unknown>).tabGroups = { all: [{ tabs: [dead, live, comments] }], close: async (tabs: unknown[]) => { closed.push(tabs); return true; } };
    const context = { extensionPath: process.cwd(), extensionUri, subscriptions: [] as { dispose(): void }[] };
    t.after(() => {
        for (const item of context.subscriptions) { item.dispose(); }
        delete (stub.window as Record<string, unknown>).tabGroups;
    });
    DevToolsPanel.disposeAll();
    commandsModule.registerDevToolsCommands(context as never);
    assert.deepEqual(closed, [], 'not before a reloaded window could restore its panels');
    await until(() => closed.length > 0);
    assert.deepEqual(closed, [[dead]], 'a running app\u2019s tab and the comments tab wait to be restored');
});

test('two DevTools opens for one app at once give one panel', async t => {
    const pid = 852200 + process.pid;
    const engine = await FakeDevToolsEngine.start(pid, { methods: [...USED_METHODS] });
    (stub.window as Record<string, unknown>).tabGroups = { all: [], close: async () => true };
    t.after(async () => {
        delete (stub.window as Record<string, unknown>).tabGroups;
        DevToolsPanel.disposeAll(); await engine.stop();
    });
    DevToolsPanel.disposeAll();
    const [first, second] = await Promise.all([DevToolsPanel.show(pid, extensionUri), DevToolsPanel.show(pid, extensionUri)]);
    assert.equal(first, second);
    const root = path.join(os.tmpdir(), 'comments-race');
    const [a, b] = await Promise.all([DevToolsPanel.showComments(extensionUri, root), DevToolsPanel.showComments(extensionUri, root)]);
    assert.equal(a, b);
});
