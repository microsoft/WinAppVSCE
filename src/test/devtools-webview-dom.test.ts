import { after, test } from 'node:test';
import * as assert from 'node:assert';
import { JSDOM } from 'jsdom';
import { getDevToolsWebviewContent } from '../devtools/webview-content';
import type { ExtensionToWebviewMessage } from '../devtools/devtools-types';

/**
 * Exercises the webview script against a real DOM (jsdom), since extension-host tests cannot reach it.
 * The tree and property payloads below were captured from a live WinUI app under `winapp run --devtools`.
 */

const NONCE = 'dom-test-nonce';

// The page keeps a timer running (the extension heartbeat check), so every window is closed at the end.
const openWindows: { close(): void }[] = [];
after(() => { for (const window of openWindows) { window.close(); } });

test('expanding a truncated tree row requests its missing children', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: {
        authored: true,
        nodes: [{ handle: 'root', type: 'Grid', name: '', childCount: 1, children: [
            { handle: 'deep', type: 'Grid', name: 'Truncated', childCount: 2, children: [] },
        ] }],
    } });
    h.posted.length = 0;
    const twisty = h.doc.querySelector('[data-handle="deep"] .twisty');
    assert.ok(twisty);
    twisty.dispatchEvent(new h.dom.window.MouseEvent('click', { bubbles: true }));
    assert.ok(h.posted.some(m => m.type === 'expandNode' && m.handle === 'deep'));
});

test('filtering a partly loaded tree asks once for every level, so deep matches are found', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: {
        authored: false,
        nodes: [{ handle: 'root', type: 'Grid', name: '', childCount: 1, children: [
            { handle: 'deep', type: 'Grid', name: 'Truncated', childCount: 2, children: [] },
        ] }],
    } });
    h.posted.length = 0;
    const filter = h.doc.getElementById('filter') as HTMLInputElement;
    for (const text of ['#Counter', '#CounterButton']) {
        filter.value = text;
        filter.dispatchEvent(new h.dom.window.Event('input'));
        await new Promise(resolve => setTimeout(resolve, 200));
    }
    assert.equal(h.posted.filter(m => m.type === 'loadFullTree').length, 1);
});

test('a picked handle clears the tree filter and leaves the comments tab', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE });
    const filter = h.doc.getElementById('filter') as HTMLInputElement;
    filter.value = '#not-present';
    filter.dispatchEvent(new h.dom.window.Event('input'));
    await new Promise(resolve => setTimeout(resolve, 200));
    h.send({ type: 'showComments' });
    await h.sendAndFlush({ type: 'selectHandle', handle: '234881525' });
    assert.equal(filter.value, '');
    assert.equal(h.doc.getElementById('tab-tree')?.getAttribute('aria-selected'), 'true');
    assert.ok(h.doc.querySelector('[data-handle="234881525"][aria-selected="true"]'));
});

test('disconnect disables live controls but leaves saved comment actions available', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE });
    h.send({ type: 'comments', comments: [{ id: 'saved', text: 'Keep this note', status: 'open', handle: '134218229' }] });
    h.send({ type: 'status', status: { state: 'disconnected' } });
    assert.equal((h.doc.getElementById('btn-pick') as HTMLButtonElement).disabled, true);
    assert.equal((h.doc.getElementById('btn-focus') as HTMLButtonElement).disabled, true);
    assert.ok(!h.doc.querySelector('#props-header button[aria-label="Add comment"]'), 'a comment cannot be anchored offline');
    assert.ok(!h.doc.querySelector('#comments-host .comment-dot.live'), 'no comment has a live element offline');
    const resolve = [...h.doc.querySelectorAll('#comments-host button')].find(button => button.textContent === 'Resolve');
    assert.ok(resolve);
    h.posted.length = 0;
    resolve.dispatchEvent(new h.dom.window.MouseEvent('click', { bubbles: true }));
    assert.ok(h.posted.some(m => m.type === 'resolveComment' && m.id === 'saved'));
});

test('an element that left the app is deselected, and a request error clears once the app answers', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE });
    await h.sendAndFlush({ type: 'selectHandle', handle: '234881525' });
    h.send({ type: 'properties', properties: { ...LIVE_PROPS, handle: '234881525' } } as ExtensionToWebviewMessage);
    await h.sendAndFlush({ type: 'selectionCleared', handle: '234881525' });
    assert.ok(!h.doc.querySelector('#tree-viewport [aria-selected="true"]'));
    assert.match(h.doc.getElementById('props-viewport')?.textContent ?? '', /Select an element/);

    const status = h.doc.getElementById('status')!;
    h.send({ type: 'status', status: { state: 'error', message: 'The app is not responding.', recoverable: true } });
    assert.ok(!status.className.includes('hidden'));
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE });
    assert.ok(status.className.includes('hidden'), 'a recovered request error is cleared');
    h.send({ type: 'status', status: { state: 'error', message: 'Setup problem.' } });
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE });
    assert.equal(status.textContent, 'Setup problem.', 'a setup error stays');
});

test('the stacked layout has a keyboard-usable sash, and the filter hint is short', async t => {
    const h = loadPanel(undefined, { stacked: true });
    t.after(() => h.dom.window.close());
    assert.equal((h.doc.getElementById('filter') as HTMLInputElement).placeholder, 'Type or #name');
    const sash = h.doc.getElementById('pane-sash')!;
    assert.equal(sash.getAttribute('role'), 'separator');
    assert.equal(sash.getAttribute('aria-orientation'), 'horizontal');
    sash.dispatchEvent(new h.dom.window.KeyboardEvent('keydown', { key: 'ArrowDown', bubbles: true }));
    const split = h.doc.querySelector('.split') as HTMLElement;
    assert.ok(split.classList.contains('sized'));
    assert.match(split.style.getPropertyValue('--tree-height'), /^\d+px$/);
});

test('side by side, the sash widens the tree but never below its readable floor, and the width is kept', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    const sash = h.doc.getElementById('pane-sash')!;
    assert.equal(sash.getAttribute('aria-orientation'), 'vertical');
    const split = h.doc.querySelector('.split') as HTMLElement;
    sash.dispatchEvent(new h.dom.window.KeyboardEvent('keydown', { key: 'ArrowLeft', bubbles: true }));
    assert.equal(split.style.getPropertyValue('--tree-width'), '300px');
    let splitWidth = 1000;
    Object.defineProperty(split, 'clientWidth', { get: () => splitWidth });
    h.doc.getElementById('tree-pane')!.getBoundingClientRect = () => ({ width: 380, left: 0 }) as DOMRect;
    sash.dispatchEvent(new h.dom.window.KeyboardEvent('keydown', { key: 'ArrowRight', bubbles: true }));
    assert.equal(split.style.getPropertyValue('--tree-width'), '400px');
    // A narrow panel holds the tree at its default rather than shrinking it on a drag to the right.
    splitWidth = 600;
    sash.dispatchEvent(new h.dom.window.KeyboardEvent('keydown', { key: 'ArrowRight', bubbles: true }));
    assert.equal(split.style.getPropertyValue('--tree-width'), '380px');

    const reopened = loadPanel({ treeWidth: 400 });
    t.after(() => reopened.dom.window.close());
    assert.equal((reopened.doc.querySelector('.split') as HTMLElement).style.getPropertyValue('--tree-width'), '400px');
});

test('rows at the same depth line up, and a deep tree indents every level less to keep its labels', async t => {
    const node = (handle: string, children: unknown[] = []) => ({ handle, type: 'Grid', name: handle, childCount: children.length, children });
    let deep = node('leaf');
    const handles: string[] = [];
    for (let i = 30; i > 0; i--) { deep = node('n' + i, [deep]); handles.push('n' + i); }
    const h = loadPanel({ expanded: handles });
    t.after(() => h.dom.window.close());
    const viewport = h.doc.getElementById('tree-viewport')!;
    Object.defineProperty(viewport, 'clientWidth', { value: 360 });
    Object.defineProperty(viewport, 'clientHeight', { value: 2000 });
    await h.sendAndFlush({ type: 'tree', tree: { nodes: [deep], authored: false } } as unknown as ExtensionToWebviewMessage);
    const indent = (handle: string) => parseInt((h.doc.querySelector(`.tree-row[data-handle="${handle}"] .prop-indent`) as HTMLElement).style.width, 10);
    assert.ok(indent('leaf') <= 360 - 180, `the deepest row keeps room for its label (indent ${indent('leaf')}px)`);
    assert.equal(indent('leaf') / 30, indent('n30') / 29, 'every level indents by the same step');
});

test('a passing notice does not clear an error that replaced it', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE });
    h.send({ type: 'treeInvalidated', reason: 'navigation' } as ExtensionToWebviewMessage);
    h.send({ type: 'status', status: { state: 'error', message: 'Could not read the tree.' } } as ExtensionToWebviewMessage);
    await new Promise(resolve => setTimeout(resolve, 3300));
    assert.equal(h.doc.getElementById('status')!.textContent?.includes('Could not read the tree.'), true);
});

test('a filter scrolls its first match into view, also when the match only arrives with the deeper levels', async t => {
    const node = (handle: string, children: unknown[] = []) => ({ handle, type: 'Grid', name: handle, childCount: children.length, children });
    let deep = node('DeepTarget');
    for (let i = 30; i > 0; i--) { deep = node('n' + i, [deep]); }
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    const viewport = h.doc.getElementById('tree-viewport')!;
    Object.defineProperty(viewport, 'clientHeight', { value: 200 });
    // The first read stops short of the match, as a deep app's tree does at its depth limit.
    await h.sendAndFlush({ type: 'tree', tree: { nodes: [node('n1', [])], authored: false } } as unknown as ExtensionToWebviewMessage);
    const filter = h.doc.getElementById('filter') as HTMLInputElement;
    filter.value = 'DeepTarget';
    filter.dispatchEvent(new h.dom.window.Event('input'));
    await new Promise(resolve => setTimeout(resolve, 250));
    assert.equal(viewport.scrollTop, 0, 'nothing to scroll to yet');
    await h.sendAndFlush({ type: 'tree', tree: { nodes: [deep], authored: false } } as unknown as ExtensionToWebviewMessage);
    await new Promise(resolve => setTimeout(resolve, 50));
    assert.ok(viewport.scrollTop > 0, `scrolled down to the match (scrollTop ${viewport.scrollTop})`);
    assert.ok(h.doc.querySelector('.tree-row[data-handle="DeepTarget"]'), 'the matching row is rendered');
});

test('a property with nothing to edit or explain gets no chevron, and clicking it opens no empty card', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE });
    h.send({ type: 'capabilities', canEdit: true, canPick: true, canHighlight: true } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: { ...LIVE_PROPS, props: [
        { name: 'DataContext', value: 'ExampleViewModel', valueType: 'System.Object', editKind: 'none', valueSource: 'Inherited' },
        { name: 'RenderTransform', value: '', valueState: 'null', valueType: 'Microsoft.UI.Xaml.Media.Transform', editKind: 'none', valueSource: 'Default' },
        { name: 'Width', value: '120', valueType: 'System.Double', editKind: 'number', writeType: 'Double', valueSource: 'Local' },
    ] } } as unknown as ExtensionToWebviewMessage);
    h.revealAllProps();
    const row = (name: string) => h.doc.querySelector(`#props-viewport .prow[data-prop="${name}"]`)!;
    for (const name of ['DataContext', 'RenderTransform']) {
        assert.equal((row(name).querySelector('.pchevron') as HTMLElement).style.visibility, 'hidden', name);
        assert.equal(row(name).querySelector('.pvalue')!.hasAttribute('aria-expanded'), false, name);
        (row(name).querySelector('.prow-line') as HTMLElement).click();
        assert.equal(row(name).querySelector('.pexpand'), null, name);
    }
    assert.equal(row('Width').querySelector('.pvalue')!.getAttribute('aria-expanded'), 'false', 'an editable value still expands');
});

test('an unset size shows Auto and an empty editor, not NaN, and leaving it writes nothing', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE });
    h.send({ type: 'capabilities', canEdit: true, canPick: true, canHighlight: true } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: { ...LIVE_PROPS, props: [{
        name: 'Width', value: 'NaN', valueState: 'unset', valueType: 'System.Double', editKind: 'number', writeType: 'Double',
        valueSource: 'Default' }] } } as unknown as ExtensionToWebviewMessage);
    assert.equal(h.doc.querySelector('#props-viewport .pvalue')?.textContent, 'Auto');
    h.expandAllProps();
    const input = h.doc.querySelector('#props-viewport input[aria-label="Width"]') as HTMLInputElement;
    assert.deepEqual([input.value, input.placeholder], ['', 'not set - type a value']);
    h.posted.length = 0;
    input.dispatchEvent(new h.dom.window.FocusEvent('blur'));
    assert.ok(!h.posted.some(m => m.type === 'setProperty'), 'an untouched Auto is not written as text');
});

test('a value with line breaks gets a multi-line editor that keeps them', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE });
    h.send({ type: 'capabilities', canEdit: true, canPick: true, canHighlight: true } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: { ...LIVE_PROPS, props: [{
        name: 'Text', value: 'first\nsecond', valueType: 'System.String', editKind: 'text', writeType: 'String',
        valueSource: 'Local' }] } } as unknown as ExtensionToWebviewMessage);
    h.expandAllProps();
    const box = h.doc.querySelector('#props-viewport textarea[aria-label="Text"]') as HTMLTextAreaElement;
    assert.ok(box, 'a textarea, not a one-line input');
    assert.equal(box.value, 'first\nsecond');
    h.posted.length = 0;
    box.dispatchEvent(new h.dom.window.KeyboardEvent('keydown', { key: 'Enter', shiftKey: true, bubbles: true }));
    assert.ok(!h.posted.some(m => m.type === 'setProperty'), 'Shift+Enter adds a line');
    box.value = 'first\nsecond\nthird';
    box.dispatchEvent(new h.dom.window.KeyboardEvent('keydown', { key: 'Enter', bubbles: true }));
    assert.equal(h.posted.find(m => m.type === 'setProperty')?.value, 'first\nsecond\nthird');
});

test('a password row shows the value as hidden and offers no editor', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE });
    h.send({ type: 'capabilities', canEdit: true, canPick: true, canHighlight: true } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: { ...LIVE_PROPS, props: [{
        name: 'Password', value: '', redacted: true, valueType: 'System.String', editKind: 'text', writeType: 'String',
        valueSource: 'Local' }] } } as unknown as ExtensionToWebviewMessage);
    const value = h.doc.querySelector('#props-viewport .pvalue') as HTMLElement;
    assert.equal(value.textContent, '(value hidden)');
    assert.match(value.getAttribute('aria-label') ?? '', /value hidden/);
    h.expandAllProps();
    assert.equal(h.doc.querySelector('#props-viewport input[aria-label="Password"], #props-viewport textarea[aria-label="Password"]'), null);
});

test('a read-only computed property (no writeType) expands with no editor, as in the native window', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE });
    h.send({ type: 'properties', properties: { ...LIVE_PROPS, props: [
        { name: 'ActualWidth', value: '67.22', valueType: 'System.Double', editKind: 'number', valueSource: 'Default' },
        { name: 'DesiredSize', value: '67.33,22.67', valueType: 'Windows.Foundation.Size', editKind: 'fields', fields: ['Width', 'Height'], valueSource: 'Default' },
        { name: 'ActualTheme', value: 'Dark', valueType: 'Microsoft.UI.Xaml.ElementTheme', valueSource: 'Default', editKind: 'enum', enumValues: ['Default', 'Light', 'Dark'], origin: 'Default' },
        { name: 'IsPointerOver', value: 'False', valueType: 'Windows.Foundation.Boolean', valueSource: 'Default', editKind: 'bool', origin: 'Default' },
    ] } } as unknown as ExtensionToWebviewMessage);
    h.revealAllProps();
    h.expandAllProps();
    assert.equal(h.doc.querySelectorAll('#props-viewport .pexpand').length, 4, 'the rows still expand');
    assert.equal(h.doc.querySelectorAll('#props-viewport input, #props-viewport .pdrop-btn').length, 0);
    for (const name of ['ActualWidth', 'DesiredSize', 'ActualTheme', 'IsPointerOver']) {
        assert.match(h.doc.querySelector(`#props-viewport .prow[data-prop="${name}"] .pexpand`)?.textContent ?? '',
            new RegExp(`Read-only: ${name} can\u2019t be set`));
    }
});

test('a settable property the engine sends without a writeType keeps its editor and is never called read-only', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE });
    // Live Property.get rows: Object-typed text (Header, OnContent), a FontWeight, an attached Boolean, a Style, a null Header.
    const rows = [
        { name: 'Header', value: 'Custom spacing (px)', valueType: 'Windows.Foundation.String', valueSource: 'Local', editKind: 'text', authored: 'Custom spacing (px)', authoredKind: 'literal', origin: 'Local' },
        { name: 'OnContent', value: 'On', valueType: 'Windows.Foundation.String', valueSource: 'Default', editKind: 'text', origin: 'Default' },
        { name: 'FontWeight', value: 'Normal', valueType: 'Windows.UI.Text.FontWeight', valueSource: 'Default', editKind: 'text', origin: 'Default' },
        { name: 'VirtualizingStackPanel.IsVirtualizing', value: 'False', valueType: 'Windows.Foundation.Boolean', valueSource: 'Default', editKind: 'bool', origin: 'Default' },
        { name: 'Style', value: '{Style}', valueType: 'Microsoft.UI.Xaml.Style', valueSource: 'Local', editKind: 'none', valueState: 'unresolved', authored: '{StaticResource FixtureSizedButtonStyle}', authoredKind: 'staticResource', authoredKey: 'FixtureSizedButtonStyle', origin: 'StaticResource FixtureSizedButtonStyle' },
        { name: 'Description', value: '', valueType: 'Windows.Foundation.Object', valueSource: 'Default', editKind: 'none', valueState: 'null', origin: 'Default' },
    ];
    const send = () => h.send({ type: 'properties', properties: { ...LIVE_PROPS, props: rows } } as unknown as ExtensionToWebviewMessage);
    send();
    h.revealAllProps();
    h.expandAllProps();
    assert.doesNotMatch(h.doc.getElementById('props-viewport')?.textContent ?? '', /Read-only/);
    for (const name of ['Header', 'OnContent', 'FontWeight', 'VirtualizingStackPanel.IsVirtualizing']) {
        assert.ok(h.drop(`Kind of value for ${name}`), `${name} has an editor`);
    }
    // As in the native window, a Style or an empty Object row has no editor.
    assert.equal(h.drop('Kind of value for Style'), null);
    assert.equal(h.drop('Kind of value for Description'), null);

    const header = h.doc.querySelector('#props-viewport input[aria-label="Header"]') as HTMLInputElement;
    header.value = 'Spacing (px)';
    h.posted.length = 0;
    header.dispatchEvent(new h.dom.window.KeyboardEvent('keydown', { key: 'Enter', bubbles: true }));
    assert.deepEqual(h.posted.find(m => m.type === 'setProperty'), {
        type: 'setProperty', handle: LIVE_PROPS.handle, name: 'Header', value: 'Spacing (px)', writeType: 'Windows.Foundation.String',
    });

    // A write from the CLI: the row can be cleared from here, authored or not.
    const fresh = loadPanel();
    t.after(() => fresh.dom.window.close());
    await fresh.sendAndFlush({ type: 'tree', tree: LIVE_TREE });
    fresh.send({ type: 'properties', properties: { ...LIVE_PROPS, props: [
        { name: 'Header', value: 'Hdr1', valueType: 'Windows.Foundation.String', valueSource: 'DevTools', editKind: 'text', origin: 'DevTools',
            chain: [{ source: 'DevTools', value: 'Hdr1', winner: true }, { source: 'Default', value: '', winner: false }] },
    ] } } as unknown as ExtensionToWebviewMessage);
    fresh.revealAllProps();
    fresh.expandAllProps();
    assert.ok(fresh.drop('Kind of value for Header'), 'the CLI-written row keeps its editor');
    assert.ok(fresh.doc.querySelector('#props-viewport button[aria-label="Clear value of Header"]'), 'Clear value undoes the CLI write');
});

test('a working binding shows its labelled lines only, and a restore confirmation says what is not undone', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE });
    h.send({ type: 'capabilities', canEdit: true, canPick: true, canHighlight: true } as ExtensionToWebviewMessage);
    const text = (over: Record<string, unknown>) => ({ type: 'properties', properties: { ...LIVE_PROPS, props: [{
        name: 'Text', value: 'Bound title', valueType: 'System.String', editKind: 'text', writeType: 'String', ...over }] } }) as unknown as ExtensionToWebviewMessage;
    h.send(text({ valueSource: 'Binding', binding: '{Binding Title}' }));
    h.expandAllProps();
    h.send({ type: 'binding', handle: LIVE_PROPS.handle, name: 'Text', binding: {
        status: 'Works', ok: true, captured: true } } as ExtensionToWebviewMessage);
    assert.match(h.doc.getElementById('props-viewport')?.textContent ?? '', /Value\(empty\)/);
    assert.equal(h.doc.querySelector('#props-viewport .pbind-bad'), null);

    h.pickDrop('Kind of value for Text', 'literal');
    const input = h.doc.querySelector('#props-viewport input[aria-label="Text"]') as HTMLInputElement;
    input.value = 'literal';
    input.dispatchEvent(new h.dom.window.KeyboardEvent('keydown', { key: 'Enter', bubbles: true }));
    ([...h.doc.querySelectorAll('#props-viewport button')].find(b => b.textContent === 'Apply') as HTMLElement).click();
    h.send(text({ value: 'literal', valueSource: 'DevTools' }));
    h.send({ type: 'bindingRestoreConfirm', handle: LIVE_PROPS.handle, name: 'Text', scope: 'MainPage',
        disclosure: 'Source/model changes are not undone.' } as ExtensionToWebviewMessage);
    assert.match(h.doc.getElementById('props-viewport')?.textContent ?? '', /MainPage.*Source\/model changes are not undone\..*Press again/s);
});

test('Restore original goes away once the app changes the value after an edit, and says why', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE });
    h.send({ type: 'capabilities', canEdit: true, canPick: true, canHighlight: true } as ExtensionToWebviewMessage);
    const text = (value: string, valueSource: string) => ({ type: 'properties', properties: { ...LIVE_PROPS, props: [{
        name: 'Text', value, valueType: 'System.String', editKind: 'text', writeType: 'String', valueSource }] } }) as unknown as ExtensionToWebviewMessage;
    const restore = () => h.doc.querySelector('#props-viewport button[aria-label="Restore original value of Text"]');
    h.send(text('Ready', 'Local'));
    h.expandAllProps();
    const input = h.doc.querySelector('#props-viewport input[aria-label="Text"]') as HTMLInputElement;
    input.value = 'Edited';
    input.dispatchEvent(new h.dom.window.KeyboardEvent('keydown', { key: 'Enter', bubbles: true }));
    h.send(text('Ready', 'Local'));
    h.send(text('Edited', 'DevTools'));
    h.send(text('Edited', 'DevTools'));
    assert.ok(restore(), 'a poll before or after the write lands keeps Restore');

    h.send(text('Saving...', 'DevTools'));
    assert.equal(restore(), null, 'restoring now would overwrite the app\u2019s own change');
    assert.match(h.doc.getElementById('props-viewport')?.textContent ?? '', /The app changed Text since your edit/);
});

test('editing a value again, or clearing it, keeps Restore original', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE });
    h.send({ type: 'capabilities', canEdit: true, canPick: true, canHighlight: true } as ExtensionToWebviewMessage);
    const text = (value: string, valueSource: string, valueState?: string) => ({ type: 'properties', properties: { ...LIVE_PROPS, props: [{
        name: 'Text', value, valueType: 'System.String', editKind: 'text', writeType: 'String', valueSource, valueState }] } }) as unknown as ExtensionToWebviewMessage;
    const restore = () => h.doc.querySelector('#props-viewport button[aria-label="Restore original value of Text"]');
    const type = (value: string) => {
        const input = h.doc.querySelector('#props-viewport input[aria-label="Text"]') as HTMLInputElement;
        input.value = value;
        input.dispatchEvent(new h.dom.window.KeyboardEvent('keydown', { key: 'Enter', bubbles: true }));
    };
    h.send(text('Ready', 'Local'));
    h.expandAllProps();
    type('First');
    h.send(text('First', 'DevTools'));
    type('Second');
    h.send(text('First', 'DevTools'));
    h.send(text('Second', 'DevTools'));
    assert.ok(restore(), 'the second edit is the user\u2019s, not the app\u2019s');

    ([...h.doc.querySelectorAll('#props-viewport button')].find(b => b.getAttribute('aria-label') === 'Clear value of Text') as HTMLElement).click();
    h.send(text('', 'Default', 'unset'));
    assert.ok(restore(), 'a clear is the user\u2019s own change too');
    assert.doesNotMatch(h.doc.getElementById('props-viewport')?.textContent ?? '', /The app changed/);
    h.send(text('Saving...', 'Local'));
    assert.equal(restore(), null, 'a later change by the app still drops it');
});

test('a local value with no text form, edited live, has no Restore original that would write its placeholder', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE });
    h.send({ type: 'capabilities', canEdit: true, canPick: true, canHighlight: true } as ExtensionToWebviewMessage);
    const content = (over: Record<string, unknown>) => ({ type: 'properties', properties: { ...LIVE_PROPS, props: [{
        name: 'Content', value: '{StackPanel}', valueState: 'unresolved', valueType: 'System.Object', editKind: 'none',
        writeType: 'String', valueSource: 'Local', ...over }] } }) as unknown as ExtensionToWebviewMessage;
    h.send(content({}));
    h.expandAllProps();
    const input = h.doc.querySelector('#props-viewport input[aria-label="Content"]') as HTMLInputElement;
    input.value = 'Hello';
    input.dispatchEvent(new h.dom.window.KeyboardEvent('keydown', { key: 'Enter', bubbles: true }));
    h.send(content({ value: 'Hello', valueState: undefined, editKind: 'text', valueSource: 'DevTools' }));
    assert.match(h.doc.getElementById('props-viewport')?.textContent ?? '', /cannot be written back as text/);
    const restore = h.doc.querySelector('#props-viewport button[aria-label="Restore original value of Content"]') as HTMLButtonElement | null;
    h.posted.length = 0;
    restore?.click();
    assert.ok(!restore || restore.disabled);
    assert.ok(!h.posted.some(m => m.type === 'setProperty' || m.type === 'clearProperty'));
});

test('a literal over a local resource reference is restored by assigning the authored key again', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE });
    h.send({ type: 'capabilities', canEdit: true, canPick: true, canHighlight: true } as ExtensionToWebviewMessage);
    const bg = (over: Record<string, unknown>) => ({ type: 'properties', properties: { ...LIVE_PROPS, props: [{
        name: 'Background', value: '{LinearGradientBrush}', valueState: 'unresolved', valueType: 'Microsoft.UI.Xaml.Media.LinearGradientBrush',
        editKind: 'none', writeType: 'SolidColorBrush', valueSource: 'Local', authoredKind: 'themeResource',
        authored: '{ThemeResource CardGradient}', authoredKey: 'CardGradient', ...over }] } }) as unknown as ExtensionToWebviewMessage;
    h.send(bg({}));
    h.expandAllProps();
    h.pickDrop('Kind of value for Background', 'literal');
    const input = h.doc.querySelector('#props-viewport input.pfield[aria-label="Background"]') as HTMLInputElement;
    input.value = '#FF0078D4';
    input.dispatchEvent(new h.dom.window.KeyboardEvent('keydown', { key: 'Enter', bubbles: true }));
    ([...h.doc.querySelectorAll('#props-viewport button')].find(b => b.textContent === 'Apply') as HTMLElement).click();
    h.send(bg({ value: '#FF0078D4', valueState: undefined, editKind: 'color', valueSource: 'DevTools' }));
    const text = h.doc.getElementById('props-viewport')?.textContent ?? '';
    assert.doesNotMatch(text, /not available|cannot reconnect/);
    h.posted.length = 0;
    (h.doc.querySelector('#props-viewport button[aria-label="Restore original value of Background"]') as HTMLElement).click();
    assert.deepEqual(h.posted, [{
        type: 'assignResource', handle: LIVE_PROPS.handle, name: 'Background', key: 'CardGradient', theme: true, firstEdit: false,
    }]);
});

test('leaving or cancelling a multi-line value with \\r line breaks writes nothing', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE });
    h.send({ type: 'capabilities', canEdit: true, canPick: true, canHighlight: true } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: { ...LIVE_PROPS, props: [{
        name: 'Text', value: 'first\rsecond', valueType: 'System.String', editKind: 'text', writeType: 'String', valueSource: 'Local' }] } } as unknown as ExtensionToWebviewMessage);
    h.expandAllProps();
    const box = h.doc.querySelector('#props-viewport textarea[aria-label="Text"]') as HTMLTextAreaElement;
    assert.ok(box);
    h.posted.length = 0;
    box.focus();
    box.blur();
    box.focus();
    box.dispatchEvent(new h.dom.window.KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
    assert.ok(!h.posted.some(m => m.type === 'setProperty'));
});

test('the properties header shows why authored values are hidden', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE });
    h.send({ type: 'properties', properties: { ...LIVE_PROPS,
        authoredNote: 'The XAML on disk changed after the app was built, so its authored values are hidden.' } } as unknown as ExtensionToWebviewMessage);
    assert.match(h.doc.getElementById('props-header')?.textContent ?? '', /changed after the app was built/);
    h.send({ type: 'properties', properties: LIVE_PROPS } as unknown as ExtensionToWebviewMessage);
    assert.doesNotMatch(h.doc.getElementById('props-header')?.textContent ?? '', /changed after the app was built/);
});

test('after Clear value an Object property keeps its editor and Restore original', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE });
    const content = (over: Record<string, unknown>) => ({ type: 'properties', properties: { ...LIVE_PROPS, props: [{
        name: 'Content', value: 'Fixture Button', valueType: 'System.Object', editKind: 'text', writeType: 'String',
        valueSource: 'Local', ...over }] } }) as unknown as ExtensionToWebviewMessage;
    h.send(content({}));
    h.expandAllProps();
    (h.doc.querySelector('#props-viewport button[aria-label="Clear value of Content"]') as HTMLElement).click();
    h.send(content({ value: '', editKind: '', writeType: undefined, valueSource: 'Default' }));
    assert.ok(h.doc.querySelector('[aria-label="Kind of value for Content"]'), 'the editor stays');
    const restore = h.doc.querySelector('#props-viewport button[aria-label="Restore original value of Content"]') as HTMLElement;
    assert.ok(restore, 'Restore original stays');
    h.posted.length = 0;
    restore.click();
    assert.deepEqual(h.posted.find(m => m.type === 'setProperty'), {
        type: 'setProperty', handle: LIVE_PROPS.handle, name: 'Content', value: 'Fixture Button', writeType: 'String',
    });
});

test('Restore original over a replaced binding restores the binding, not its old text', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE });
    h.send({ type: 'properties', properties: { ...LIVE_PROPS, props: [{
        name: 'Text', value: 'literal over binding', valueType: 'System.String', editKind: 'text', writeType: 'String',
        valueSource: 'DevTools', authored: '{Binding Title}', authoredKind: 'binding' }] } } as unknown as ExtensionToWebviewMessage);
    h.expandAllProps();
    const input = h.doc.querySelector('#props-viewport input[aria-label="Text"]') as HTMLInputElement;
    input.value = 'again';
    input.dispatchEvent(new h.dom.window.KeyboardEvent('keydown', { key: 'Enter', bubbles: true }));
    h.posted.length = 0;
    (h.doc.querySelector('#props-viewport button[aria-label="Restore original value of Text"]') as HTMLElement).click();
    assert.deepEqual(h.posted, [{ type: 'restoreBinding', handle: LIVE_PROPS.handle, name: 'Text', confirm: false }]);
});

test('Restore original over a binding set in C# restores the binding, and Restore binding is offered', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE });
    // No authoredKind: the binding came from SetBinding in code, so only the live row knows about it.
    const text = (over: Record<string, unknown>) => ({ type: 'properties', properties: { ...LIVE_PROPS, props: [{
        name: 'Text', value: 'Bound title', valueType: 'System.String', editKind: 'text', writeType: 'String', ...over }] } }) as unknown as ExtensionToWebviewMessage;
    h.send(text({ valueSource: 'Binding', binding: '{Binding Title}' }));
    h.expandAllProps();
    h.send({ type: 'binding', handle: LIVE_PROPS.handle, name: 'Text', binding: { status: 'Working', ok: true, captured: true } });
    h.pickDrop('Kind of value for Text', 'literal');
    const input = h.doc.querySelector('#props-viewport input[aria-label="Text"]') as HTMLInputElement;
    input.value = 'literal';
    input.dispatchEvent(new h.dom.window.KeyboardEvent('keydown', { key: 'Enter', bubbles: true }));
    ([...h.doc.querySelectorAll('#props-viewport button')].find(b => b.textContent === 'Apply') as HTMLElement).click();
    assert.ok(h.posted.some(m => m.type === 'setProperty' && m.value === 'literal'));
    h.send(text({ value: 'literal', valueSource: 'DevTools' }));

    const buttons = () => [...h.doc.querySelectorAll('#props-viewport button')].map(b => b.textContent);
    assert.ok(buttons().includes('Restore binding'), 'the replaced binding can be restored on its own');
    h.posted.length = 0;
    (h.doc.querySelector('#props-viewport button[aria-label="Restore original value of Text"]') as HTMLElement).click();
    assert.deepEqual(h.posted, [{ type: 'restoreBinding', handle: LIVE_PROPS.handle, name: 'Text', confirm: false }]);
});

test('Restore original writes the old text back when the app could not save the binding', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE });
    const text = (over: Record<string, unknown>) => ({ type: 'properties', properties: { ...LIVE_PROPS, props: [{
        name: 'Text', value: 'hello', valueType: 'System.String', editKind: 'text', writeType: 'String', ...over }] } }) as unknown as ExtensionToWebviewMessage;
    h.send(text({ valueSource: 'Binding', binding: '{Binding Title}' }));
    h.expandAllProps();
    // A C++ or Native AOT app has no managed agent, so nothing could be captured.
    h.send({ type: 'binding', handle: LIVE_PROPS.handle, name: 'Text', binding: { unavailable: true, message: 'Binding diagnosis needs a managed (.NET) app.' } });
    h.pickDrop('Kind of value for Text', 'literal');
    const input = h.doc.querySelector('#props-viewport input[aria-label="Text"]') as HTMLInputElement;
    input.value = 'literal';
    input.dispatchEvent(new h.dom.window.KeyboardEvent('keydown', { key: 'Enter', bubbles: true }));
    ([...h.doc.querySelectorAll('#props-viewport button')].find(b => b.textContent === 'Apply') as HTMLElement).click();
    h.send(text({ value: 'literal', valueSource: 'DevTools' }));
    assert.ok(![...h.doc.querySelectorAll('#props-viewport button')].some(b => b.textContent === 'Restore binding'),
        'no Restore binding that cannot work');
    h.posted.length = 0;
    (h.doc.querySelector('#props-viewport button[aria-label="Restore original value of Text"]') as HTMLElement).click();
    assert.deepEqual(h.posted, [{ type: 'setProperty', handle: LIVE_PROPS.handle, name: 'Text', value: 'hello', writeType: 'String' }]);
});

test('a refused value is explained under its editor until the next write', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE });
    h.send({ type: 'properties', properties: LIVE_PROPS } as ExtensionToWebviewMessage);
    h.revealAllProps();
    h.expandAllProps();
    h.send({ type: 'setPropertyFailed', handle: LIVE_PROPS.handle, name: 'Opacity', message: '"abc" is not a valid Double for Opacity.' });
    const error = () => h.doc.querySelector('#props-viewport .perror[role="alert"]');
    assert.equal(error()?.textContent, '"abc" is not a valid Double for Opacity.');
    const input = h.doc.querySelector('#props-viewport input[aria-label="Opacity"]') as HTMLInputElement;
    input.value = '0.25';
    input.dispatchEvent(new h.dom.window.KeyboardEvent('keydown', { key: 'Enter', bubbles: true }));
    assert.equal(error(), null);
});

test('a broken binding shows why, in words', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE });
    h.send({ type: 'properties', properties: { ...LIVE_PROPS, props: [{
        name: 'Text', value: '', valueType: 'System.String', editKind: 'text',
        valueSource: 'Binding', authoredKind: 'binding', binding: '{Binding DoesNotExist}' }] } } as unknown as ExtensionToWebviewMessage);
    h.expandAllProps();
    h.send({ type: 'binding', handle: LIVE_PROPS.handle, name: 'Text', binding: {
        status: 'Broken path', ok: false, reason: "no public property or field 'DoesNotExist' on MainViewModel", path: 'DoesNotExist' } });
    const bad = [...h.doc.querySelectorAll('#props-viewport .pbind-bad')].map(el => el.textContent);
    assert.deepEqual(bad, ['Broken path', "no public property or field 'DoesNotExist' on MainViewModel"]);
});

test('a template part names its WinUI template without links, and a clipped element says so', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE });
    h.send({ type: 'properties', properties: { ...LIVE_PROPS,
        source: { file: 'Microsoft.UI.Xaml/Themes/themeresources.xaml', line: 0 } } } as ExtensionToWebviewMessage);
    const source = h.doc.querySelector('#props-header .prop-source')!;
    assert.match(source.textContent ?? '', /Part of a WinUI control template \(themeresources\.xaml\)/);
    assert.equal(source.querySelectorAll('button').length, 0);
    for (const file of ['ms-appx:///themeresources.xaml', 'generic.xaml']) {
        h.send({ type: 'properties', properties: { ...LIVE_PROPS, source: { file, line: 0 } } } as ExtensionToWebviewMessage);
        const framework = h.doc.querySelector('#props-header .prop-source')!;
        assert.match(framework.textContent ?? '', /Part of a WinUI control template/, file);
        assert.equal(framework.querySelectorAll('button').length, 0, `${file} offers no dead source link`);
    }
    // An app's own Themes\Generic.xaml holds its custom control templates, so it keeps its links.
    h.send({ type: 'properties', properties: { ...LIVE_PROPS, source: { file: 'C:\\MyApp\\Themes\\Generic.xaml', line: 42 } } } as ExtensionToWebviewMessage);
    const own = h.doc.querySelector('#props-header .prop-source')!;
    assert.doesNotMatch(own.textContent ?? '', /WinUI control template/);
    assert.ok(own.querySelectorAll('button').length > 0, 'Go to source, Reveal and Copy path stay');

    (h.doc.querySelector('#props-header .lay-head') as HTMLElement).click();
    h.send({ type: 'layout', layout: { handle: LIVE_PROPS.handle, desired: { w: 117, h: 21 }, actual: { w: 379, h: 22 },
        render: { w: 379, h: 22 }, offset: { x: 0, y: 0 }, inParent: { x: 0, y: 0 },
        parent: { type: 'Microsoft.UI.Xaml.Controls.Border', w: 120, h: 24 } } } as unknown as ExtensionToWebviewMessage);
    assert.match(h.doc.querySelector('#props-header .lay-why')?.textContent ?? '', /379 wide but its parent Border is only 120, so the rest is clipped/);
});

test('a caption poll keeps unchanged tree rows as the same DOM nodes', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE });
    const row = h.doc.querySelector('#tree-viewport [role="treeitem"]');
    assert.ok(row);
    await h.sendAndFlush({ type: 'previews', previews: [] });
    await h.sendAndFlush({ type: 'refreshCaptions' });
    assert.equal(h.doc.querySelector('#tree-viewport [role="treeitem"]'), row, 'the row was not re-created');
    await h.sendAndFlush({ type: 'previews', previews: [{ handle: row.getAttribute('data-handle')!, preview: 'New text' }] });
    assert.match(h.doc.querySelector('#tree-viewport [role="treeitem"]')?.textContent ?? '', /New text/, 'a changed row updates');
});

test('a filter that matches nothing says so, even while the selected element stays pinned', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE });
    await h.sendAndFlush({ type: 'selectHandle', handle: '234881525' });
    const filter = h.doc.getElementById('filter') as HTMLInputElement;
    filter.value = 'zzz-not-present';
    filter.dispatchEvent(new h.dom.window.Event('input'));
    await new Promise(resolve => setTimeout(resolve, 250));
    await h.flush();
    const status = h.doc.getElementById('filter-status')!;
    assert.ok(h.rowTexts().length > 0, 'the selected element stays pinned');
    assert.equal(status.getAttribute('role'), 'status');
    assert.match(status.textContent ?? '', /No elements match .zzz-not-present.\. Showing the selected element\./);
    assert.ok(!status.classList.contains('hidden'));
});

test('a declaration saved since the build shows no line and says why', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE });
    h.send({ type: 'properties', properties: { ...LIVE_PROPS, source: { file: 'ms-appx:///MainPage.xaml', stale: true } } });
    const source = h.doc.querySelector('#props-header .prop-source')!;
    assert.match(source.textContent ?? '', /Declared in MainPage\.xaml/);
    assert.ok(!/MainPage\.xaml:\d/.test(source.textContent ?? ''), 'no stale line number');
    assert.match(source.textContent ?? '', /changed since the app was built/);
});

test('clearing the filter keeps the selected element visible under its ancestors', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: { authored: true, nodes: [{ handle: 'root', type: 'Grid', name: '', childCount: 1, children: [
        { handle: 'frame', type: 'Frame', name: 'RootFrame', childCount: 1, children: [
            { handle: 'deep', type: 'Button', name: 'SubmitButton', childCount: 0, children: [] }] }] }] } });
    const filter = h.doc.getElementById('filter') as HTMLInputElement;
    const type = async (text: string) => {
        filter.value = text;
        filter.dispatchEvent(new h.dom.window.Event('input'));
        await new Promise(resolve => setTimeout(resolve, 200));
        await h.flush();
    };
    await type('#SubmitButton');
    (h.doc.querySelector('[data-handle="deep"]') as HTMLElement).click();
    await type('zzz');
    await type('');
    assert.ok(h.doc.querySelector('[data-handle="deep"][aria-selected="true"]'), 'the selected row is shown');
});

test('clearing the filter scrolls a selected row far down the tree into view', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    const leaf = (handle: string, name = '') => ({ handle, type: 'TextBlock', name, childCount: 0, children: [] });
    const rows = Array.from({ length: 40 }, (_, i) => leaf('t' + i));
    await h.sendAndFlush({ type: 'tree', tree: { authored: true, nodes: [{ handle: 'root', type: 'Grid', name: '', childCount: 41,
        children: [...rows, leaf('deep', 'SubmitButton')] }] } });
    // jsdom has no layout, so the viewport clamps scrollTop to its content height the way a browser does.
    const viewport = h.doc.getElementById('tree-viewport')!;
    const sizer = h.doc.getElementById('tree-sizer')!;
    let top = 0;
    Object.defineProperty(viewport, 'clientHeight', { get: () => 100 });
    Object.defineProperty(viewport, 'scrollTop', {
        get: () => top,
        set: (value: number) => { top = Math.max(0, Math.min(value, (parseFloat(sizer.style.height) || 0) - 100)); },
    });
    const filter = h.doc.getElementById('filter') as HTMLInputElement;
    const type = async (text: string) => {
        filter.value = text;
        filter.dispatchEvent(new h.dom.window.Event('input'));
        await new Promise(resolve => setTimeout(resolve, 200));
        await h.flush();
    };
    await type('#SubmitButton');
    (h.doc.querySelector('[data-handle="deep"]') as HTMLElement).click();
    await type('zzz');
    await type('');
    const row = h.doc.querySelector('[data-handle="deep"]') as HTMLElement | null;
    assert.ok(row, 'the selected row is rendered');
    const rowTop = parseFloat(row.style.top);
    assert.ok(top > 0 && rowTop >= top && rowTop < top + 100, `row at ${rowTop} is in view at scrollTop ${top}`);
});

test('a note about the selection stays until another element is selected', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE });
    await h.sendAndFlush({ type: 'selectHandle', handle: '234881525' });
    h.send({ type: 'status', status: { state: 'notice', message: 'The selected element has no row in this tree.' } });
    h.send({ type: 'properties', properties: { ...LIVE_PROPS, handle: '234881525' } });
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE });
    const status = h.doc.getElementById('status')!;
    assert.equal(status.textContent, 'The selected element has no row in this tree.');
    assert.ok(status.className.includes('info'));
    (h.doc.querySelector('[data-handle="134218229"]') as HTMLElement).click();
    assert.ok(status.className.includes('hidden'));
});

test('in VS Code High Contrast themes the selected row and the pressed view toggle are outlined', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    h.doc.body.className = 'vscode-high-contrast-light';
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE });
    await h.sendAndFlush({ type: 'selectHandle', handle: '234881525' });
    h.send({ type: 'properties', properties: LIVE_PROPS });
    const style = (el: Element) => h.dom.window.getComputedStyle(el);
    const row = h.doc.querySelector('.tree-row[aria-selected="true"]')!;
    assert.match(style(row).outline, /solid/);
    assert.match(style(h.doc.querySelector('.pview-btn.active')!).outline, /solid/);
    assert.doesNotMatch(style(h.doc.querySelector('.pview-btn:not(.active)')!).outline, /solid/);
});

test('a tab the extension stopped answering says so and disables itself, then recovers when answered', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE });
    await new Promise(resolve => setTimeout(resolve, 2300));
    const realNow = h.dom.window.Date.now;
    h.dom.window.Date.now = () => realNow() + 60_000;
    await new Promise(resolve => setTimeout(resolve, 2800));
    const status = h.doc.getElementById('status')!;
    assert.match(status.textContent ?? '', /WinApp extension stopped/);
    assert.equal((h.doc.getElementById('btn-pick') as HTMLButtonElement).disabled, true);
    assert.equal(h.rowTexts().length, 0, 'no stale tree to click');

    assert.ok(h.posted.some(m => m.type === 'ping'), 'the tab keeps asking');
    h.send({ type: 'heartbeat' } as never);
    assert.match(status.textContent ?? '', /WinApp extension stopped/, 'a message that is not an answer proves nothing');
    h.posted.length = 0;
    h.send({ type: 'pong' });
    assert.ok(h.posted.some(m => m.type === 'ready'), 'asks the extension to send everything again');
    assert.ok(status.className.includes('hidden'));
});

test('a stall in the tab itself is not taken for a silent extension, so nothing is reloaded', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE });
    await new Promise(resolve => setTimeout(resolve, 2300));
    // The page froze for a minute with a ping out; its pong is queued just behind the tick it wakes to.
    const realNow = h.dom.window.Date.now;
    h.dom.window.Date.now = () => realNow() + 60_000;
    h.posted.length = 0;
    while (!h.posted.some(m => m.type === 'ping')) { await new Promise(resolve => setTimeout(resolve, 20)); }
    h.send({ type: 'pong' });
    await new Promise(resolve => setTimeout(resolve, 800));
    assert.doesNotMatch(h.doc.getElementById('status')!.textContent ?? '', /WinApp extension stopped/);
    assert.ok(!h.posted.some(m => m.type === 'ready'), 'no reload that would collapse what the user has open');
});

test('a broken binding is marked on its collapsed row', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE });
    h.send({ type: 'properties', properties: { ...LIVE_PROPS, props: [
        { name: 'Text', value: '', valueType: 'System.String', binding: '{Binding DoesNotExist}' },
        { name: 'Tag', value: 'x', valueType: 'System.String', binding: '{Binding Title}' }] } } as unknown as ExtensionToWebviewMessage);
    h.revealAllProps();
    h.send({ type: 'bindingHealth', handle: LIVE_PROPS.handle, broken: ['Text'] });
    const badge = (name: string) => h.doc.querySelector(`.prow[data-prop="${name}"] .badge`)!;
    assert.equal(badge('Text').textContent, 'broken binding');
    assert.ok(badge('Text').classList.contains('broken'));
    assert.equal(badge('Tag').textContent, 'binding');
    assert.match(h.doc.querySelector('.prow[data-prop="Text"] .pvalue')!.getAttribute('aria-label') ?? '', /broken binding/);
});

test('Right arrow on a leaf row stays put, as an ARIA tree does', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: { authored: true, nodes: [{ handle: 'root', type: 'Grid', name: '', childCount: 2, children: [
        { handle: 'a', type: 'TextBlock', name: 'A', childCount: 0, children: [] },
        { handle: 'b', type: 'TextBlock', name: 'B', childCount: 0, children: [] }] }] } });
    await h.sendAndFlush({ type: 'selectHandle', handle: 'a' });
    const viewport = h.doc.getElementById('tree-viewport')!;
    viewport.dispatchEvent(new h.dom.window.KeyboardEvent('keydown', { key: 'ArrowRight', bubbles: true }));
    await h.flush();
    assert.equal(viewport.getAttribute('aria-activedescendant'), 'row-a');
});

test('a resource assigned outside the panel (set-property --resource) shows as a resource with its key', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE });
    h.send({ type: 'properties', properties: { ...LIVE_PROPS, props: [{
        name: 'Foreground', value: '#FF0078D4', valueType: 'Microsoft.UI.Xaml.Media.SolidColorBrush', editKind: 'color',
        writeType: 'SolidColorBrush', valueSource: 'DevTools', liveResourceKind: 'theme', liveResourceKey: 'AccentBrush' }] } } as unknown as ExtensionToWebviewMessage);
    h.expandAllProps();
    const key = h.doc.querySelector('#props-viewport input[aria-label="Foreground resource key"]') as HTMLInputElement;
    assert.ok(key, 'the resource editor is shown');
    assert.equal(key.value, 'AccentBrush');
    assert.match(h.doc.getElementById('props-viewport')?.textContent ?? '', /THEME RESOURCE KEY/);
});

/** A single-file-per-level tree, for exercising deep ancestor paths. */
function chain(types: string[]): Record<string, unknown> {
    let node: Record<string, unknown> | null = null;
    for (let i = types.length - 1; i >= 0; i--) {
        node = {
            handle: 'h' + i,
            name: '',
            type: 'Microsoft.UI.Xaml.Controls.' + types[i],
            file: 'ms-appx:///MainWindow.xaml',
            childCount: node ? 1 : 0,
            children: node ? [node] : [],
        };
    }
    return node as Record<string, unknown>;
}

const LIVE_TREE = {
    nodes: [
        {
            handle: '117441013',
            name: '',
            type: 'Microsoft.UI.Xaml.Controls.Grid',
            file: 'ms-appx:///MainWindow.xaml',
            childCount: 2,
            children: [
                {
                    handle: '134218229',
                    name: 'AppTitleBar',
                    type: 'Microsoft.UI.Xaml.Controls.TitleBar',
                    file: 'ms-appx:///MainWindow.xaml',
                    childCount: 0,
                    children: [],
                },
                {
                    handle: '150995445',
                    name: 'RootFrame',
                    type: 'Microsoft.UI.Xaml.Controls.Frame',
                    file: 'ms-appx:///MainWindow.xaml',
                    childCount: 1,
                    children: [
                        {
                            handle: '234881525',
                            name: '',
                            type: 'PocApp.MainPage',
                            file: 'ms-appx:///MainPage.xaml',
                            childCount: 0,
                            children: [],
                        },
                    ],
                },
            ],
        },
    ],
    authored: true,
};

const LIVE_PROPS = {
    handle: '234881525',
    canEdit: true,
    source: { file: 'MainPage.xaml', line: 17, column: 5 },
    props: [
        {
            name: 'Opacity',
            value: '0.5',
            valueType: 'Windows.Foundation.Double',
            valueSource: 'Local',
            editKind: 'number',
            writeType: 'Double',
            chain: [
                { source: 'Local', value: '0.5', winner: true, file: 'ms-appx:///MainPage.xaml', line: 9 },
                { source: 'Default', value: '1', winner: false },
            ],
        },
        {
            name: 'AutomationProperties.AccessibilityView',
            value: 'Content',
            valueType: 'Microsoft.UI.Xaml.Automation.Peers.AccessibilityView',
            valueSource: 'Default',
            editKind: 'enum',
            writeType: 'AccessibilityView',
            enumValues: ['Raw', 'Control', 'Content'],
        },
    ],
};

/**
 * Captured verbatim from a live app (winapp devtools call Property.get) so
 * the authored-markup fields match the engine rather than our guesses.
 */
const AUTHORED_PROPS = {
    handle: '301990376',
    canEdit: true,
    props: [
        {
            name: 'Text',
            value: 'bound title',
            valueType: 'Windows.Foundation.String',
            valueSource: 'Local',
            editKind: 'text',
            writeType: 'String',
            authored: '{x:Bind Vm.Title, Mode=OneWay}',
            authoredKind: 'xBind',
            authoredKey: 'Vm.Title',
            chain: [
                { source: 'Local', value: 'bound title', winner: true, file: 'ms-appx:///MainPage.xaml', line: 18 },
                { source: 'Default', value: '', winner: false },
            ],
        },
        {
            name: 'Background',
            value: '#FF3FBF6F',
            valueType: 'Microsoft.UI.Xaml.Media.SolidColorBrush',
            valueSource: 'Local',
            editKind: 'color',
            writeType: 'SolidColorBrush',
            authored: '{StaticResource ProbeBrush}',
            authoredKind: 'staticResource',
            authoredKey: 'ProbeBrush',
            chain: [
                { source: 'Local', value: '#FF3FBF6F', winner: true, file: 'ms-appx:///MainPage.xaml', line: 31 },
            ],
        },
    ],
};

interface Harness {
    dom: JSDOM;
    doc: Document;
    posted: Record<string, unknown>[];
    send: (message: ExtensionToWebviewMessage) => void;
    sendAndFlush: (message: ExtensionToWebviewMessage) => Promise<void>;
    flush: () => Promise<void>;
    rowTexts: () => string[];
    expandAllProps: () => void;
    revealAllProps: () => void;
    /** The custom dropdown root whose trigger carries this aria-label. */
    drop: (label: string) => HTMLElement | null;
    /** Labels of every option a custom dropdown offers. */
    dropOptions: (label: string) => string[];
    /** The value a custom dropdown currently shows as selected. */
    dropValue: (label: string) => string | undefined;
    /** Chooses an option by its visible label, as a user click would. */
    pickDrop: (label: string, option: string) => void;
}

/**
 * Builds the page with the VS Code API shim already present. The inline script calls `acquireVsCodeApi()`
 * at load, and jsdom's `beforeParse` hook is the only place early enough to install it.
 */
function loadPanel(initialState?: unknown, options: { stacked?: boolean } = {}): Harness {
    const webview = { cspSource: 'vscode-webview://test' } as never;
    const html = getDevToolsWebviewContent(webview, NONCE);
    const posted: Record<string, unknown>[] = [];
    let stored: unknown = initialState;

    const dom = new JSDOM(html, {
        runScripts: 'dangerously',
        pretendToBeVisual: true,
        beforeParse(window) {
            (window as unknown as Record<string, unknown>).acquireVsCodeApi = () => ({
                postMessage: (m: Record<string, unknown>) => { posted.push(m); },
                setState: (s: unknown) => { stored = s; },
                getState: () => stored,
            });
            (window as unknown as Record<string, unknown>).matchMedia = () => ({ matches: !!options.stacked, addEventListener: () => {} });
        },
    });

    const doc = dom.window.document;
    openWindows.push(dom.window);

    const send = (message: ExtensionToWebviewMessage) => {
        const event = new dom.window.MessageEvent('message', { data: message });
        dom.window.dispatchEvent(event);
    };

    // Tree rendering is deferred to requestAnimationFrame, so assertions have
    // to wait for the frame to run.
    const flush = () => new Promise<void>((resolve) => {
        dom.window.requestAnimationFrame(() => setTimeout(resolve, 0));
    });

    const sendAndFlush = async (message: ExtensionToWebviewMessage) => {
        send(message);
        await flush();
    };

    const rowTexts = () =>
        Array.from(doc.querySelectorAll('#tree-viewport [role="treeitem"]'))
            .map((el) => (el.textContent ?? '').trim());

    const click = (target: Element | null | undefined) =>
        (target as HTMLElement | null | undefined)?.dispatchEvent(
            new dom.window.MouseEvent('click', { bubbles: true }),
        );

    // The pane shows a curated subset in collapsed groups, mirroring the
    // native window. Tests that assert on an arbitrary property have to turn
    // the curation off and open every group first.
    const revealAllProps = () => {
        click(doc.querySelector('#props-viewport .plink'));
        for (const head of Array.from(doc.querySelectorAll('#props-viewport .pgroup'))) {
            if (!head.className.includes('open')) {
                click(head);
            }
        }
    };

    // Editors and provenance now live in the per-property expansion card, so
    // most property assertions need the card opened first.
    const expandAllProps = () => {
        for (const button of Array.from(doc.querySelectorAll('#props-viewport .pvalue'))) {
            click(button);
        }
    };

    // Dropdowns are custom widgets rather than native selects, so tests drive
    // them through the same button/listbox the user sees.
    const drop = (label: string): HTMLElement | null => {
        const btn = doc.querySelector(`.pdrop-btn[aria-label="${label}"]`);
        return (btn?.parentElement as HTMLElement | undefined) ?? null;
    };

    const dropItems = (label: string) =>
        Array.from(drop(label)?.querySelectorAll('.custom-dropdown-item') ?? []);

    const dropOptions = (label: string) =>
        dropItems(label).map((el) => el.getAttribute('data-value') ?? '');

    const dropValue = (label: string) =>
        dropItems(label).find((el) => el.className.includes('selected'))
            ?.getAttribute('data-value') ?? undefined;

    const pickDrop = (label: string, option: string) => {
        const root = drop(label);
        assert.ok(root, `expected a dropdown labelled "${label}"`);
        click(root.querySelector('.pdrop-btn'));
        const match = dropItems(label).find((el) => el.getAttribute('data-value') === option);
        assert.ok(match, `dropdown "${label}" has no option "${option}" (has ${dropOptions(label).join(', ')})`);
        click(match);
    };

    // The host always reports capabilities right after connecting; without it
    // the panel stays read-only.
    send({ type: 'capabilities', canEdit: true, canPick: true, canHighlight: true });

    return {
        dom, doc, posted, send, sendAndFlush, flush, rowTexts,
        expandAllProps, revealAllProps, drop, dropOptions, dropValue, pickDrop,
    };
}

test('webview announces readiness to the host', async () => {
    const h = loadPanel();
    assert.ok(h.posted.some((m) => m.type === 'ready'), 'should post a ready message');
});

test('renders a live visual tree payload', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);

    const texts = h.rowTexts();
    assert.ok(texts.length > 0, 'expected tree rows to render');
    assert.ok(texts.some((t) => t.includes('Grid')), `expected a Grid row, got: ${texts.join(' | ')}`);
});

test('shows short type names rather than full namespaces', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);

    const texts = h.rowTexts().join(' | ');
    assert.ok(!texts.includes('Microsoft.UI.Xaml.Controls.Grid'), 'namespace should be trimmed');
});

test('renders property rows including the enum editor', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: LIVE_PROPS } as ExtensionToWebviewMessage);

    const text = h.doc.getElementById('props-viewport')?.textContent ?? '';
    assert.ok(text.includes('Opacity'), `expected Opacity in: ${text.slice(0, 200)}`);

        h.revealAllProps();
        h.expandAllProps();

    const drop = h.drop('AutomationProperties.AccessibilityView');
    assert.ok(drop, 'enum property should render a dropdown editor');
    assert.strictEqual(h.dropOptions('AutomationProperties.AccessibilityView').length, 3);
});

test('property values from the app are never interpreted as markup', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({
        type: 'properties',
        properties: {
            ...LIVE_PROPS,
            props: [{
                name: 'Content',
                value: '<img src=x onerror="globalThis.__pwned=1">',
                valueType: 'System.String',
                editKind: 'none',
            }],
        },
    } as ExtensionToWebviewMessage);

    assert.strictEqual(h.doc.querySelectorAll('#props-viewport img').length, 0);
    assert.strictEqual((h.dom.window as unknown as Record<string, unknown>).__pwned, undefined);
    assert.ok((h.doc.getElementById('props-viewport')?.textContent ?? '').includes('onerror'));
});

test('element names from the app are never interpreted as markup', async () => {
    const h = loadPanel();
    h.send({
        type: 'tree',
        tree: {
            authored: true,
            nodes: [{
                handle: '1',
                name: '<img src=x onerror="globalThis.__pwned=1">',
                type: 'Grid',
                childCount: 0,
                children: [],
            }],
        },
    } as ExtensionToWebviewMessage);

    assert.strictEqual(h.doc.querySelectorAll('#tree-viewport img').length, 0);
    assert.strictEqual((h.dom.window as unknown as Record<string, unknown>).__pwned, undefined);
});

test('the Just my XAML toggle re-requests the tree with the new scope', async () => {
    const h = loadPanel();
    const toggle = h.doc.getElementById('btn-jmx') as HTMLElement;
    h.posted.length = 0;

    // Starts pressed, so one click asks for the full tree.
    toggle.dispatchEvent(new h.dom.window.MouseEvent('click', { bubbles: true }));

    const refresh = h.posted.find((m) => m.type === 'refreshTree');
    assert.ok(refresh, 'expected a refreshTree message');
    assert.strictEqual(refresh?.authored, false);
    assert.strictEqual(toggle.getAttribute('aria-pressed'), 'false');
});

test('the comments tab switches views and asks the host for comments', async () => {
    const h = loadPanel();
    h.posted.length = 0;

    h.doc.getElementById('tab-comments')?.dispatchEvent(new h.dom.window.MouseEvent('click', { bubbles: true }));

    assert.ok(h.posted.some((m) => m.type === 'loadComments'), 'expected loadComments');
    assert.strictEqual(h.doc.getElementById('tab-comments')?.getAttribute('aria-selected'), 'true');
    assert.ok(h.doc.getElementById('comments-viewport')?.className.includes('hidden') === false);
});

test('the comments badge stays hidden until something is open', async () => {
    const h = loadPanel();
    const badge = h.doc.getElementById('comments-badge') as HTMLElement;
    assert.ok(badge.className.includes('hidden'), 'badge should be hidden at zero');

    h.send({
        type: 'comments',
        comments: [
            { id: 'a', text: 'too tight', status: 'open', element: 'Button' },
            { id: 'b', text: 'done', status: 'resolved', element: 'Grid' },
        ],
    } as ExtensionToWebviewMessage);

    assert.ok(!badge.className.includes('hidden'), 'badge should appear once a comment is open');
    assert.strictEqual(badge.textContent, '1', 'badge counts only open comments');
});

test('clicking a row selects it and asks the host for properties', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.posted.length = 0;

    const row = h.doc.querySelector('#tree-viewport [role="treeitem"]') as HTMLElement;
    row.dispatchEvent(new h.dom.window.MouseEvent('click', { bubbles: true }));

    const select = h.posted.find((m) => m.type === 'selectNode');
    assert.ok(select, `expected selectNode, got ${JSON.stringify(h.posted)}`);
    assert.strictEqual(select?.handle, '117441013');
});

test('editing an enum property posts the engine writeType, not the runtime type', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: LIVE_PROPS } as ExtensionToWebviewMessage);
    h.revealAllProps();
    h.expandAllProps();
    h.posted.length = 0;

    h.pickDrop('AutomationProperties.AccessibilityView', 'Raw');

    const set = h.posted.find((m) => m.type === 'setProperty');
    assert.ok(set, `expected setProperty, got ${JSON.stringify(h.posted)}`);
    assert.strictEqual(set?.value, 'Raw');
    // The engine rejects the fully-qualified runtime type name here.
    assert.strictEqual(set?.writeType, 'AccessibilityView');
});

test('a read-only posture suppresses property editors', async () => {
    const h = loadPanel();
    // A read-only engine reports canEdit: false during negotiation.
    h.send({ type: 'capabilities', canEdit: false, canPick: true, canHighlight: true });
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({
        type: 'properties',
        properties: { ...LIVE_PROPS, canEdit: false },
    } as ExtensionToWebviewMessage);

    assert.ok(
        (h.doc.getElementById('props-viewport')?.textContent ?? '').includes('Opacity'),
        'properties should still be listed when read-only',
    );

    // Opening every card must not conjure an editor when the engine refuses
    // mutation; the expansion still shows provenance.
    h.expandAllProps();
    assert.strictEqual(h.doc.querySelectorAll('#props-viewport .pdrop').length, 0);
    assert.strictEqual(h.doc.querySelectorAll('#props-viewport input').length, 0);
});

test('choosing a different KIND stages the change rather than applying it', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: AUTHORED_PROPS } as unknown as ExtensionToWebviewMessage);
    h.expandAllProps();
    h.posted.length = 0;

    assert.ok(h.drop('Kind of value for Text'), 'expected a KIND dropdown');
    h.pickDrop('Kind of value for Text', 'literal');

    assert.ok(h.doc.querySelector('#props-viewport .pstaged'), 'expected a staged banner');
    // Switching representation can destroy a binding, so it must never happen
    // as a side effect of moving a dropdown.
    assert.ok(!h.posted.some((m) => m.type === 'setProperty'), 'staging must not write to the app');
});

test('an applied KIND survives a reload while the next edit is pending', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({ type: 'capabilities', canEdit: true, canPick: true, canHighlight: true } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: AUTHORED_PROPS } as unknown as ExtensionToWebviewMessage);
    h.expandAllProps();
    h.pickDrop('Kind of value for Text', 'literal');
    const apply = Array.from(h.doc.querySelectorAll('#props-viewport button')).find(b => b.textContent === 'Apply') as HTMLElement;
    apply.click();
    const input = h.doc.querySelector('#props-viewport input[aria-label="Text"]') as HTMLInputElement;
    input.focus();
    input.value = 'typing';
    input.dispatchEvent(new h.dom.window.Event('input', { bubbles: true }));

    // The bound value ticking in the app reloads the same element.
    const ticked = { ...AUTHORED_PROPS, props: [{ ...AUTHORED_PROPS.props[0], value: 'literal', valueSource: 'DevTools' }, AUTHORED_PROPS.props[1]] };
    h.send({ type: 'properties', properties: ticked } as unknown as ExtensionToWebviewMessage);

    const after = h.doc.querySelector('#props-viewport input[aria-label="Text"]') as HTMLInputElement | null;
    assert.ok(after, 'the Text editor the user applied is still there');
    assert.strictEqual(after.value, 'typing', 'and so is what they typed');
});

test('a reload waits for an open menu to close instead of destroying it', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: AUTHORED_PROPS } as unknown as ExtensionToWebviewMessage);
    h.expandAllProps();
    const root = h.drop('Kind of value for Text')!;
    (root.querySelector('.pdrop-btn') as HTMLElement).click();
    assert.ok(root.querySelector('.custom-dropdown-menu')?.classList.contains('open'));

    const ticked = { ...AUTHORED_PROPS, props: [{ ...AUTHORED_PROPS.props[0], value: 'bound title 2' }, AUTHORED_PROPS.props[1]] };
    h.send({ type: 'properties', properties: ticked } as unknown as ExtensionToWebviewMessage);
    assert.ok(root.isConnected, 'the open menu was not rebuilt under the pointer');
    assert.ok(root.querySelector('.custom-dropdown-menu')?.classList.contains('open'));

    h.doc.body.click();
    await h.flush();
    assert.ok(!root.isConnected, 'the held reload ran once the menu closed');
    assert.ok((h.doc.getElementById('props-viewport')?.textContent ?? '').includes('bound title 2'));
});

test('a pending Restore binding confirmation survives a change to another property', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    const text = {
        name: 'Text', value: 'literal', valueType: 'System.String', editKind: 'text',
        valueSource: 'DevTools', authoredKind: 'xBind', authoredKey: 'Title',
    };
    const opacity = { name: 'Opacity', value: '1', valueType: 'System.Double', editKind: 'number', valueSource: 'Default' };
    const props = (o: string) => ({ ...LIVE_PROPS, props: [text, { ...opacity, value: o }] });
    h.send({ type: 'properties', properties: props('1') } as unknown as ExtensionToWebviewMessage);
    h.expandAllProps();
    h.send({ type: 'bindingRestoreConfirm', handle: LIVE_PROPS.handle, name: 'Text', scope: 'MainPage' });

    h.send({ type: 'properties', properties: props('0.5') } as unknown as ExtensionToWebviewMessage);
    const labels = Array.from(h.doc.querySelectorAll('#props-viewport button')).map(b => b.textContent);
    assert.ok(labels.includes('Restore binding (confirm)'), 'the second press still confirms');
});

test('a staged value is not written until Apply, even after Enter or blur', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({ type: 'capabilities', canEdit: true, canPick: true, canHighlight: true } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: AUTHORED_PROPS } as unknown as ExtensionToWebviewMessage);
    h.expandAllProps();

    h.pickDrop('Kind of value for Text', 'literal');
    assert.ok(h.doc.querySelector('#props-viewport .pstaged'), 'picking a kind stages it');
    const input = h.doc.querySelector('#props-viewport input[aria-label="Text"]') as HTMLInputElement;
    input.value = 'literal';
    input.dispatchEvent(new h.dom.window.KeyboardEvent('keydown', { key: 'Enter', bubbles: true }));

    input.dispatchEvent(new h.dom.window.Event('blur'));
    assert.ok(!h.posted.some(m => m.type === 'setProperty'));
    const apply = [...h.doc.querySelectorAll<HTMLButtonElement>('.pstaged button')].find(b => b.textContent === 'Apply')!;
    apply.click();
    assert.equal(h.posted.filter(m => m.type === 'setProperty' && m.value === 'literal').length, 1);
    assert.ok(!h.doc.querySelector('#props-viewport .pstaged'));
});

test('an edit records the original value and says what it was', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: LIVE_PROPS } as ExtensionToWebviewMessage);
    h.expandAllProps();

    const input = h.doc.querySelector('#props-viewport input[aria-label="Opacity"]') as HTMLInputElement;
    input.value = '0.25';
    input.dispatchEvent(new h.dom.window.KeyboardEvent('keydown', { key: 'Enter', bubbles: true }));

    const row = h.doc.querySelector('#props-viewport [data-prop="Opacity"]') as HTMLElement;
    assert.ok(!row.querySelector('.pdot')?.className.includes('hidden'), 'changed marker should show');
    assert.ok(
        (row.textContent ?? '').includes('was 0.5'),
        'the expansion should say what the value was',
    );
});

test('restore original puts back the pre-edit value, and clears one that was never set', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: LIVE_PROPS } as ExtensionToWebviewMessage);
    h.revealAllProps();
    h.expandAllProps();

    const input = h.doc.querySelector('#props-viewport input[aria-label="Opacity"]') as HTMLInputElement;
    input.value = '0.25';
    input.dispatchEvent(new h.dom.window.KeyboardEvent('keydown', { key: 'Enter', bubbles: true }));
    h.pickDrop('AutomationProperties.AccessibilityView', 'Raw');
    h.posted.length = 0;

    const restore = (name: string) => h.doc.querySelector(
        `#props-viewport button[aria-label="Restore original value of ${name}"]`) as HTMLElement;
    restore('Opacity').dispatchEvent(new h.dom.window.MouseEvent('click', { bubbles: true }));
    assert.deepEqual(h.posted.find(m => m.type === 'setProperty'), {
        type: 'setProperty', handle: '234881525', name: 'Opacity', value: '0.5', writeType: 'Double',
    });

    // AccessibilityView came from its default, so putting "Content" back
    // locally would pin it; clearing returns it to the default instead.
    h.posted.length = 0;
    restore('AutomationProperties.AccessibilityView')
        .dispatchEvent(new h.dom.window.MouseEvent('click', { bubbles: true }));
    assert.deepEqual(h.posted, [{
        type: 'clearProperty', handle: '234881525', name: 'AutomationProperties.AccessibilityView',
    }]);
    assert.ok(!restore('Opacity') && !restore('AutomationProperties.AccessibilityView'),
        'restored rows stop offering restore');
});

test('clear value is offered only for a locally set value that is not a binding', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: LIVE_PROPS } as ExtensionToWebviewMessage);
    h.revealAllProps();
    h.expandAllProps();
    const clear = (name: string) => h.doc.querySelector(`#props-viewport button[aria-label="Clear value of ${name}"]`);
    assert.ok(clear('Opacity'), 'a Local value can be cleared');
    assert.ok(!clear('AutomationProperties.AccessibilityView'), 'a default has nothing to clear');

    h.posted.length = 0;
    (clear('Opacity') as HTMLElement).dispatchEvent(new h.dom.window.MouseEvent('click', { bubbles: true }));
    assert.deepEqual(h.posted, [{ type: 'clearProperty', handle: '234881525', name: 'Opacity' }]);

    h.send({ type: 'properties', properties: AUTHORED_PROPS } as ExtensionToWebviewMessage);
    h.revealAllProps();
    h.expandAllProps();
    assert.ok(!clear('Text'), 'clearing an x:Bind target would delete the binding');
    assert.ok(clear('Background'), 'a resource reference is a local value');
});

test('a half-typed value survives the element reloading', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: LIVE_PROPS } as ExtensionToWebviewMessage);
    h.expandAllProps();
    const box = () => h.doc.querySelector('#props-viewport input[aria-label="Opacity"]') as HTMLInputElement;
    box().focus();
    box().value = '0.3';
    h.posted.length = 0;

    h.send({ type: 'properties', properties: LIVE_PROPS } as ExtensionToWebviewMessage);

    assert.equal(box().value, '0.3');
    assert.equal(h.doc.activeElement, box());
    assert.ok(!h.posted.some(m => m.type === 'setProperty'), 'a reload is not the user committing');
});

test('an untouched box shows a value the app changed while it had focus, and leaving it writes nothing', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    const text = (value: string) => ({ ...LIVE_PROPS, props: [
        { name: 'Text', value, valueType: 'System.String', editKind: 'text', writeType: 'String', valueSource: 'Local' }] });
    h.send({ type: 'properties', properties: text('Lab page') } as unknown as ExtensionToWebviewMessage);
    h.expandAllProps();
    const box = () => h.doc.querySelector('#props-viewport input[aria-label="Text"]') as HTMLInputElement;
    box().focus();
    h.posted.length = 0;

    h.send({ type: 'properties', properties: text('Newer from CLI') } as unknown as ExtensionToWebviewMessage);
    assert.equal(box().value, 'Newer from CLI');
    assert.equal(h.doc.activeElement, box());
    box().blur();
    h.send({ type: 'properties', properties: AUTHORED_PROPS } as ExtensionToWebviewMessage);
    assert.ok(!h.posted.some(m => m.type === 'setProperty'), 'the stale text is never written back');
});

test('Enter or Apply on an unchanged value writes nothing and marks nothing changed', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: { ...LIVE_PROPS, props: [
        { name: 'FontSize', value: '18', valueType: 'System.Double', editKind: 'number', writeType: 'Double', valueSource: 'Style' },
        { name: 'Padding', value: '12,6,12,6', valueType: 'Microsoft.UI.Xaml.Thickness', editKind: 'fields', writeType: 'Thickness',
            fields: ['Left', 'Top', 'Right', 'Bottom'], valueSource: 'Style' },
        { name: 'Tag', value: 'note', valueType: 'System.String', editKind: 'text', writeType: 'String', valueSource: 'Style' },
        { name: 'BorderBrush', value: '#FF0078D4', valueType: 'Microsoft.UI.Xaml.Media.SolidColorBrush', editKind: 'color',
            writeType: 'SolidColorBrush', valueSource: 'Style' },
        { name: 'Background', value: '#FFC50F1F', valueType: 'Microsoft.UI.Xaml.Media.SolidColorBrush', editKind: 'color',
            writeType: 'SolidColorBrush', valueSource: 'Local', authoredKind: 'themeResource', authoredKey: 'LabBrush',
            authored: '{ThemeResource LabBrush}' },
        { name: 'HorizontalAlignment', value: 'Left', valueType: 'Microsoft.UI.Xaml.HorizontalAlignment', editKind: 'enum',
            writeType: 'HorizontalAlignment', enumValues: ['Left', 'Center', 'Right', 'Stretch'], valueSource: 'Style' },
    ] } } as unknown as ExtensionToWebviewMessage);
    h.revealAllProps();
    h.expandAllProps();
    h.posted.length = 0;
    const enter = (selector: string) => h.doc.querySelector(`#props-viewport ${selector}`)!
        .dispatchEvent(new h.dom.window.KeyboardEvent('keydown', { key: 'Enter', bubbles: true }));
    for (const selector of ['input[aria-label="FontSize"]', 'input[aria-label="Padding Top"]', 'input[aria-label="Tag"]',
        'input.pfield[aria-label="BorderBrush"]', 'input[aria-label="Background resource key"]']) {
        enter(selector);
    }
    (h.doc.querySelector('#props-viewport button[aria-label="Apply resource key to Background"]') as HTMLElement).click();
    h.pickDrop('HorizontalAlignment', 'Left');
    assert.deepEqual(h.posted.filter(m => m.type !== 'listResourceKeys' && m.type !== 'resolveResource'), []);
    assert.equal(h.doc.querySelectorAll('#props-viewport .pdot:not(.hidden)').length, 0);
});

test('a draft is saved to the element it was typed on when the selection moves', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: LIVE_PROPS } as ExtensionToWebviewMessage);
    h.expandAllProps();
    const box = h.doc.querySelector('#props-viewport input[aria-label="Opacity"]') as HTMLInputElement;
    box.focus();
    box.value = '0.3';
    h.posted.length = 0;

    h.send({ type: 'properties', properties: AUTHORED_PROPS } as ExtensionToWebviewMessage);

    const sets = h.posted.filter(m => m.type === 'setProperty');
    assert.deepEqual(sets, [{
        type: 'setProperty', handle: '234881525', name: 'Opacity', value: '0.3', writeType: 'Double',
    }]);

    // Restore must still be there when the user goes back.
    h.send({ type: 'properties', properties: LIVE_PROPS } as ExtensionToWebviewMessage);
    h.expandAllProps();
    assert.ok(h.doc.querySelector('#props-viewport button[aria-label="Restore original value of Opacity"]'));
});

test('an expanded value lists its precedence chain with the winner marked', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: LIVE_PROPS } as ExtensionToWebviewMessage);
    h.expandAllProps();
    const lines = Array.from(h.doc.querySelectorAll('#props-viewport .pchain .pwit-text')).map(e => e.textContent);
    assert.deepEqual(lines, ['\u25B8 Local  0.5   MainPage.xaml:9', '   Default  1']);
    const editor = h.doc.querySelector('#props-viewport input[aria-label="Opacity"]');
    assert.ok(editor, 'the editor still renders beside the chain');
});

test('blurring after a committed edit does not write the stale value back', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: LIVE_PROPS } as ExtensionToWebviewMessage);
    h.expandAllProps();
    const box = () => h.doc.querySelector('#props-viewport input[aria-label="Opacity"]') as HTMLInputElement;
    box().focus();
    box().value = '0.3';
    box().dispatchEvent(new h.dom.window.KeyboardEvent('keydown', { key: 'Enter', bubbles: true }));
    // The host confirms with a fresh payload for the same element.
    const confirmed = {
        ...LIVE_PROPS,
        props: LIVE_PROPS.props.map(p => p.name === 'Opacity' ? { ...p, value: '0.3' } : p),
    };
    h.send({ type: 'properties', properties: confirmed } as ExtensionToWebviewMessage);
    assert.equal(box().value, '0.3', 'the box shows the confirmed value, not the pre-edit one');
    h.posted.length = 0;
    box().blur();
    assert.ok(!h.posted.some(m => m.type === 'setProperty'), 'blur must not revert the edit');
});

test('a committed value is not re-applied when the selection moves', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: LIVE_PROPS } as ExtensionToWebviewMessage);
    h.expandAllProps();
    const box = h.doc.querySelector('#props-viewport input[aria-label="Opacity"]') as HTMLInputElement;
    box.focus();
    box.value = '0.3';
    box.dispatchEvent(new h.dom.window.KeyboardEvent('keydown', { key: 'Enter', bubbles: true }));
    h.posted.length = 0;
    h.send({ type: 'properties', properties: AUTHORED_PROPS } as ExtensionToWebviewMessage);
    assert.ok(!h.posted.some(m => m.type === 'setProperty'));
});

test('remembered originals are bounded', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    for (let i = 0; i < 520; i++) {
        h.send({ type: 'properties', properties: { ...LIVE_PROPS, handle: 'h' + i } } as ExtensionToWebviewMessage);
        h.expandAllProps();
        const clear = h.doc.querySelector('#props-viewport button[aria-label="Clear value of Opacity"]') as HTMLElement;
        clear.dispatchEvent(new h.dom.window.MouseEvent('click', { bubbles: true }));
    }
    const restoreOffered = (handle: string) => {
        h.send({ type: 'properties', properties: { ...LIVE_PROPS, handle } } as ExtensionToWebviewMessage);
        h.expandAllProps();
        return !!h.doc.querySelector('#props-viewport button[aria-label="Restore original value of Opacity"]');
    };
    assert.ok(!restoreOffered('h0'), 'the oldest originals are dropped first');
    assert.ok(!restoreOffered('h19'));
    assert.ok(restoreOffered('h20'), 'the newest 500 are kept');
    assert.ok(restoreOffered('h519'));
});

test('the view tabs follow the ARIA tab pattern from the keyboard', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    const tree = h.doc.getElementById('tab-tree') as HTMLElement;
    const comments = h.doc.getElementById('tab-comments') as HTMLElement;
    assert.equal(comments.tabIndex, -1, 'only the selected tab is a tab stop');
    tree.focus();
    tree.dispatchEvent(new h.dom.window.KeyboardEvent('keydown', { key: 'ArrowRight', bubbles: true }));
    assert.equal(comments.getAttribute('aria-selected'), 'true');
    assert.equal(h.doc.activeElement, comments);
    assert.equal(tree.tabIndex, -1);
    assert.ok(h.doc.getElementById(comments.getAttribute('aria-controls')!), 'the tab names its panel');
});

test('a value dropdown is a combobox that tells assistive tech which option is highlighted', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: AUTHORED_PROPS } as unknown as ExtensionToWebviewMessage);
    h.expandAllProps();
    const btn = h.drop('Kind of value for Text')!.querySelector('.pdrop-btn') as HTMLElement;
    assert.equal(btn.getAttribute('role'), 'combobox');
    const key = (k: string) => btn.dispatchEvent(new h.dom.window.KeyboardEvent('keydown', { key: k, bubbles: true }));
    key('Enter');
    const first = btn.getAttribute('aria-activedescendant');
    assert.ok(first && h.doc.getElementById(first)?.getAttribute('role') === 'option');
    key('ArrowDown');
    assert.notEqual(btn.getAttribute('aria-activedescendant'), first, 'moving the cursor is announced');
    key('Escape');
    assert.equal(btn.getAttribute('aria-activedescendant'), null);
});

test('Tab out of an open KIND list closes it, so it does not cover the next field', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: AUTHORED_PROPS } as unknown as ExtensionToWebviewMessage);
    h.expandAllProps();
    const root = h.drop('Kind of value for Text')!;
    const btn = root.querySelector('.pdrop-btn') as HTMLElement;
    btn.focus();
    btn.dispatchEvent(new h.dom.window.KeyboardEvent('keydown', { key: 'ArrowDown', bubbles: true }));
    assert.ok(root.querySelector('.custom-dropdown-menu.open'));
    btn.dispatchEvent(new h.dom.window.KeyboardEvent('keydown', { key: 'Tab', bubbles: true }));
    assert.equal(root.querySelector('.custom-dropdown-menu.open'), null);
    assert.equal(btn.getAttribute('aria-expanded'), 'false');
});

test('the source link offers reveal and copy path as recovery', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: LIVE_PROPS } as ExtensionToWebviewMessage);
    h.posted.length = 0;
    for (const label of ['Reveal source file in File Explorer', 'Copy path of source file']) {
        (h.doc.querySelector(`button[aria-label="${label}"]`) as HTMLElement)
            .dispatchEvent(new h.dom.window.MouseEvent('click', { bubbles: true }));
    }
    assert.deepEqual(h.posted, [
        { type: 'revealSource', file: 'MainPage.xaml' },
        { type: 'copySourcePath', file: 'MainPage.xaml' },
    ]);
});

test('a property row announces its value and expands from anywhere on the line', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: LIVE_PROPS } as ExtensionToWebviewMessage);
    const value = () => h.doc.querySelector('#props-viewport [data-prop="Opacity"] .pvalue') as HTMLElement;
    assert.equal(value().getAttribute('aria-label'), 'Opacity: 0.5');
    assert.equal(value().getAttribute('aria-expanded'), 'false');
    assert.equal(h.doc.querySelector('#props-viewport [data-prop="Opacity"] .pchevron')?.getAttribute('aria-hidden'), 'true');

    (h.doc.querySelector('#props-viewport [data-prop="Opacity"] .prow-line') as HTMLElement)
        .dispatchEvent(new h.dom.window.MouseEvent('click', { bubbles: true }));
    assert.equal(value().getAttribute('aria-expanded'), 'true');
});

test('the tree is named for what it lists and its rows count their siblings', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    await h.sendAndFlush({ type: 'selectHandle', handle: '234881525' } as ExtensionToWebviewMessage);
    const tree = h.doc.getElementById('tree-viewport') as HTMLElement;
    assert.equal(tree.getAttribute('aria-label'), 'UI elements');
    assert.equal(h.doc.getElementById('tree-header')?.getAttribute('aria-hidden'), 'true');

    const row = (handle: string) => h.doc.querySelector(`[data-handle="${handle}"]`) as HTMLElement;
    const position = (handle: string) => [row(handle).getAttribute('aria-posinset'), row(handle).getAttribute('aria-setsize')];
    assert.deepEqual(position('117441013'), ['1', '1']);
    assert.deepEqual(position('134218229'), ['1', '2']);
    assert.deepEqual(position('150995445'), ['2', '2']);
    assert.deepEqual(position('234881525'), ['1', '1']);
    assert.equal(row('150995445').querySelector('.twisty')?.getAttribute('aria-hidden'), 'true');
});

test('the tree filter matches element captions and follows caption changes', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({ type: 'previews', previews: [{ handle: '134218229', preview: 'Settings Header' }] });
    const filter = h.doc.getElementById('filter') as HTMLInputElement;
    filter.value = 'settings header';
    filter.dispatchEvent(new h.dom.window.Event('input'));
    await new Promise(resolve => setTimeout(resolve, 250));
    await h.flush();
    assert.ok(h.rowTexts().some(text => text.includes('AppTitleBar')), 'the caption should match');

    await h.sendAndFlush({ type: 'previews', previews: [{ handle: '134218229', preview: 'Account' }] });
    assert.ok(!h.rowTexts().some(text => text.includes('AppTitleBar')), 'a stale caption must not keep matching');
    assert.ok((h.doc.getElementById('filter-status')?.textContent ?? '').includes('No elements match'));
});

test('reloading the same element refreshes its caption and open diagnostics', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    await h.sendAndFlush({ type: 'selectHandle', handle: '234881525' } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: LIVE_PROPS } as ExtensionToWebviewMessage);
    h.expandAllProps();
    h.posted.length = 0;

    h.send({ type: 'properties', properties: LIVE_PROPS } as ExtensionToWebviewMessage);

    assert.ok(h.posted.some(m => m.type === 'requestPreviews'
        && JSON.stringify(m.handles) === JSON.stringify(['234881525'])), 'the caption may show the new value');
    assert.ok(!h.posted.some(m => m.type === 'resolveResource' && m.name === 'Opacity'), 'a literal value is never resolved as a resource');

    h.posted.length = 0;
    h.send({ type: 'properties', properties: AUTHORED_PROPS } as ExtensionToWebviewMessage);
    assert.ok(!h.posted.some(m => m.type === 'requestPreviews'), 'a new element is not a reload');
});

test('high contrast mode keeps state visible without colour', () => {
    const h = loadPanel();
    const css = Array.from(h.doc.querySelectorAll('style')).map(style => style.textContent).join('\n');
    assert.match(css, /@media \(forced-colors: active\)/);
});

test('hovering a tree row only asks for a highlight', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.posted.length = 0;
    h.doc.querySelector('[data-handle="117441013"]')
        ?.dispatchEvent(new h.dom.window.MouseEvent('mouseover', { bubbles: true }));
    assert.deepEqual(h.posted, [{ type: 'hoverNode', handle: '117441013' }]);
});

test('a pick result turns the pick button off', async () => {
    const h = loadPanel();
    const pick = h.doc.getElementById('btn-pick') as HTMLElement;
    h.send({ type: 'pickStateChanged', armed: true });
    assert.equal(pick.getAttribute('aria-pressed'), 'true');
    h.send({ type: 'pickStateChanged', armed: false });
    assert.equal(pick.getAttribute('aria-pressed'), 'false');
});

test('expanding a bound property asks the host to diagnose the binding', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({
        type: 'properties',
        properties: {
            ...LIVE_PROPS,
            props: [{
                name: 'Text',
                value: 'hello',
                valueType: 'System.String',
                editKind: 'text',
                writeType: 'String',
                binding: '{x:Bind ViewModel.Title}',
            }],
        },
    } as ExtensionToWebviewMessage);
    h.posted.length = 0;
    h.expandAllProps();

    const diagnose = h.posted.find((m) => m.type === 'diagnoseBinding');
    assert.ok(diagnose, `expected diagnoseBinding, got ${JSON.stringify(h.posted)}`);
    assert.strictEqual(diagnose?.name, 'Text');

    h.send({
        type: 'binding',
        handle: LIVE_PROPS.handle,
        name: 'Text',
        binding: { status: 'broken', ok: false, source: 'MainViewModel', path: 'Title', mode: 'OneWay' },
    } as ExtensionToWebviewMessage);

    const text = h.doc.getElementById('props-viewport')?.textContent ?? '';
    assert.ok(text.includes('BINDING'), 'expected the BINDING block');
    assert.ok(text.includes('MainViewModel'), 'expected the binding source');
    assert.ok(h.doc.querySelector('#props-viewport .pbind-bad'), 'a failing binding should read as failing');
});

test('an unavailable binding agent is explained rather than left blank', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({
        type: 'properties',
        properties: {
            ...LIVE_PROPS,
            props: [{
                name: 'Text',
                value: 'hello',
                valueType: 'System.String',
                editKind: 'text',
                binding: '{Binding Title}',
            }],
        },
    } as ExtensionToWebviewMessage);
    h.expandAllProps();
    h.send({
        type: 'binding',
        handle: LIVE_PROPS.handle,
        name: 'Text',
        binding: { unavailable: true, message: 'Binding diagnosis needs a managed (.NET) app.' },
    } as ExtensionToWebviewMessage);

    assert.ok(
        (h.doc.getElementById('props-viewport')?.textContent ?? '').includes('managed (.NET) app'),
        'the reason should be shown, not an empty block',
    );
});

test('the window switcher only appears once there is a choice to make', async () => {
    const h = loadPanel();
    const surface = h.doc.getElementById('surface') as HTMLElement;

    h.send({ type: 'surfaces', surfaces: [{ id: 'main', title: 'MainWindow', active: true }] });
    assert.ok(surface.className.includes('hidden'), 'one window needs no switcher');

    h.send({
        type: 'surfaces',
        surfaces: [
            { id: 'main', title: 'MainWindow', active: true },
            { id: 'dialog', title: 'Settings' },
        ],
    });
    assert.ok(!surface.className.includes('hidden'), 'two windows should offer a switcher');
    assert.strictEqual(surface.querySelectorAll('.custom-dropdown-item').length, 2);
});

test('focus tracking is off until asked for, then follows the app', async () => {
    const h = loadPanel();
    h.posted.length = 0;

    h.send({ type: 'focusChanged', handle: '117441013', label: 'Button' });
    assert.ok(
        h.doc.getElementById('focus-notice')?.className.includes('hidden'),
        'focus should not be announced while tracking is off',
    );

    h.doc.getElementById('btn-focus')?.dispatchEvent(new h.dom.window.MouseEvent('click', { bubbles: true }));
    const toggle = h.posted.find((m) => m.type === 'toggleFocusTracking');
    assert.strictEqual(toggle?.armed, true);

    h.send({ type: 'focusChanged', handle: '117441013', label: 'Button' });
    assert.ok(
        (h.doc.getElementById('focus-notice')?.textContent ?? '').includes('Button'),
        'focus should be announced once tracking is on',
    );
});

test('focus tracking the app refused turns the toggle back off and says why', async () => {
    const h = loadPanel();
    const toggle = h.doc.getElementById('btn-focus')!;
    toggle.dispatchEvent(new h.dom.window.MouseEvent('click', { bubbles: true }));
    assert.equal(toggle.getAttribute('aria-pressed'), 'true');
    h.send({ type: 'focusTrackingFailed', message: 'Track keyboard focus could not start: focus tracking is unavailable' } as ExtensionToWebviewMessage);
    assert.equal(toggle.getAttribute('aria-pressed'), 'false');
    assert.match(h.doc.getElementById('status')?.textContent ?? '', /could not start: focus tracking is unavailable/);
    h.send({ type: 'focusChanged', handle: '117441013', label: 'Button' });
    assert.ok(h.doc.getElementById('focus-notice')?.className.includes('hidden'), 'no focus is followed');
});

test('disconnect status is surfaced to the user', async () => {
    const h = loadPanel();    h.send({
        type: 'status',
        status: { state: 'disconnected', message: 'The app disconnected.' },
    } as ExtensionToWebviewMessage);

    const status = h.doc.getElementById('status');
    assert.ok(!status?.classList.contains('hidden'), 'status banner should be visible');
    assert.ok((status?.textContent ?? '').includes('disconnected'));
});

// ───────────────────────── failure-path UX ─────────────────────────
// On a bad setup (engine never up, app exited, edit refused) the status banner and compose error
// are the panel's only way to explain itself, so what they say, and how loudly, is the whole UX.

test('a headless app shows why Pick is off, with a way to show the toolbar', () => {
    const h = loadPanel();
    const notice = h.doc.getElementById('headless-notice')!;
    assert.ok(notice.classList.contains('hidden'));
    h.send({ type: 'capabilities', canEdit: true, canPick: false, canHighlight: true } as ExtensionToWebviewMessage);
    h.send({ type: 'headless', on: true } as ExtensionToWebviewMessage);
    assert.ok(!notice.classList.contains('hidden'));
    assert.match(notice.textContent ?? '', /headless.*Pick.*Show the toolbar.*"devTools": "on"/s);
    assert.ok((h.doc.getElementById('btn-pick') as HTMLButtonElement).disabled);
    h.posted.length = 0;
    (h.doc.getElementById('btn-show-toolbar') as HTMLButtonElement).click();
    assert.deepStrictEqual(h.posted.map(m => m.type), ['showToolbar']);
    h.send({ type: 'headless', on: false } as ExtensionToWebviewMessage);
    assert.ok(notice.classList.contains('hidden'));
});

test('an error banner can be dismissed', async () => {
    const h = loadPanel();
    h.send({ type: 'status', status: { state: 'error', message: 'Element is stale.' } } as ExtensionToWebviewMessage);
    const status = h.doc.getElementById('status')!;
    assert.ok(!status.classList.contains('hidden'));
    const dismiss = h.doc.getElementById('status-dismiss') as HTMLButtonElement;
    assert.equal(dismiss.getAttribute('aria-label'), 'Dismiss message');
    dismiss.click();
    assert.ok(status.classList.contains('hidden'));
    assert.equal(status.textContent, '');
});

test('a connect failure is reported as an error, not a passing remark', async () => {
    const h = loadPanel();

    h.send({
        type: 'status',
        status: { state: 'error', message: 'Could not connect to the DevTools engine.' },
    } as ExtensionToWebviewMessage);

    const status = h.doc.getElementById('status');
    assert.ok(!status?.classList.contains('hidden'), 'status banner should be visible');
    assert.ok((status?.textContent ?? '').includes('Could not connect'));
    assert.ok(
        status?.classList.contains('error'),
        `a failed connect should read as an error, got class "${status?.className}"`,
    );
});

test('a disconnect reads as a warning rather than a fault', async () => {
    // An app that exited is usually the user closing their own window. Styling
    // that the same as a genuine engine failure trains people to ignore both.
    const h = loadPanel();

    h.send({
        type: 'status',
        status: { state: 'disconnected', message: 'The app disconnected.' },
    } as ExtensionToWebviewMessage);

    const status = h.doc.getElementById('status');
    assert.ok(
        status?.classList.contains('warn'),
        `a disconnect should read as a warning, got class "${status?.className}"`,
    );
    assert.ok(!status?.classList.contains('error'), 'a disconnect is not an engine fault');
});

test('a failure with no reason attached still explains itself', async () => {
    // DevToolsError carries a message, but a socket error or a rejected
    // promise from somewhere else may not. An empty banner is worse than a
    // generic one: it looks like the panel simply stopped.
    const h = loadPanel();

    h.send({ type: 'status', status: { state: 'error' } } as ExtensionToWebviewMessage);
    const afterError = h.doc.getElementById('status')?.textContent ?? '';
    assert.ok(afterError.trim().length > 0, 'an error with no message should still say something');

    h.send({ type: 'status', status: { state: 'disconnected' } } as ExtensionToWebviewMessage);
    const afterDisconnect = h.doc.getElementById('status')?.textContent ?? '';
    assert.ok(afterDisconnect.trim().length > 0, 'a disconnect with no message should still say something');
});

test('the panel says it is connecting rather than looking empty', async () => {
    // The engine creates its pipe a moment after the PID is known, and the
    // client retries for 20s. Without this the panel is a blank tree for what
    // looks like a hang.
    const h = loadPanel();

    h.send({ type: 'status', status: { state: 'connecting', processId: 4242 } } as ExtensionToWebviewMessage);

    const status = h.doc.getElementById('status');
    assert.ok(!status?.classList.contains('hidden'), 'status banner should be visible while connecting');
    assert.match(status?.textContent ?? '', /connect/i);
});

test('failure text from the engine is never interpreted as markup', async () => {
    // Engine error strings can carry a pipe path, an exception message, or
    // anything else the app put in a property name. They reach the banner
    // unmodified, so the banner has to be the thing that refuses to render it.
    const h = loadPanel();
    const hostile = '<img src=x onerror="globalThis.__pwned = true">';

    h.send({ type: 'status', status: { state: 'error', message: hostile } } as ExtensionToWebviewMessage);

    const status = h.doc.getElementById('status');
    assert.strictEqual(
        (h.dom.window as unknown as Record<string, unknown>).__pwned,
        undefined,
        'engine failure text must not execute',
    );
    assert.strictEqual(status?.querySelector('img'), null, 'engine failure text must not become elements');
    assert.ok((status?.textContent ?? '').includes('<img'), 'the raw text should still be shown');
});

test('a failure is announced to assistive technology', async () => {
    // The banner is the only indication the panel has stopped working, and a
    // screen-reader user never sees it change colour.
    const h = loadPanel();

    h.send({ type: 'status', status: { state: 'error', message: 'Engine gone.' } } as ExtensionToWebviewMessage);

    const status = h.doc.getElementById('status');
    assert.strictEqual(status?.getAttribute('role'), 'status');
    assert.strictEqual(status?.getAttribute('aria-live'), 'polite');
});

test('a refused comment change is reported in the status line, with or without a reason', async () => {
    const h = loadPanel();
    const status = h.doc.getElementById('status')!;
    h.send({ type: 'commentError' } as unknown as ExtensionToWebviewMessage);
    assert.ok(status.classList.contains('error') && (status.textContent ?? '').trim().length > 0);
    h.send({ type: 'commentError', message: 'comments update failed' } as ExtensionToWebviewMessage);
    assert.ok((status.textContent ?? '').includes('comments update failed'));
});

test('a later success clears a previous failure', async () => {
    // A banner that outlives the condition it describes is worse than none:
    // the user reconnects, the panel works, and it still says it is broken.
    const h = loadPanel();

    h.send({ type: 'status', status: { state: 'error', message: 'Engine gone.' } } as ExtensionToWebviewMessage);
    assert.ok(!h.doc.getElementById('status')?.classList.contains('hidden'));

    h.send({
        type: 'status',
        status: { state: 'connected', processId: 4242, protocolVersion: '1.0' },
    } as ExtensionToWebviewMessage);

    const status = h.doc.getElementById('status');
    assert.ok(!status?.classList.contains('error'), 'the error styling should be gone');
    assert.ok((status?.textContent ?? '').includes('4242'), 'the banner should describe the new connection');
});

test('filtering narrows the rendered rows', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    const before = h.rowTexts().length;

    const filter = h.doc.getElementById('filter') as HTMLInputElement;
    filter.value = 'TitleBar';
    filter.dispatchEvent(new h.dom.window.Event('input'));
    // The filter input is debounced before the tree is rebuilt.
    await new Promise((resolve) => setTimeout(resolve, 250));
    await h.flush();

    const after = h.rowTexts();
    assert.ok(after.length < before, 'filter should reduce the row count');
    assert.ok(after.join(' | ').includes('TitleBar'));
});

test('a hash prefix searches names only, as the placeholder promises', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);

    const filter = h.doc.getElementById('filter') as HTMLInputElement;
    filter.value = '#Frame';
    filter.dispatchEvent(new h.dom.window.Event('input'));
    await new Promise((resolve) => setTimeout(resolve, 250));
    await h.flush();

    const text = h.rowTexts().join(' | ');
    // RootFrame matches by name; the Frame *type* alone must not qualify, or
    // the hash would be decoration rather than a narrowing operator.
    assert.ok(text.includes('RootFrame'), 'expected the named match');
});

test('comment actions name the comment they act on, and focus survives the list rebuild', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.doc.getElementById('tab-comments')?.dispatchEvent(new h.dom.window.Event('click', { bubbles: true }));
    const two = [
        { id: 'a', text: 'one', status: 'open', element: 'CounterButton' },
        { id: 'b', text: 'two', status: 'open', element: 'CounterText' },
    ];
    h.send({ type: 'comments', comments: two } as unknown as ExtensionToWebviewMessage);
    const host = h.doc.getElementById('comments-host')!;
    assert.equal(host.querySelector('[role="list"]')?.querySelectorAll('[role="listitem"]').length, 2);
    const del = h.doc.querySelector('button[aria-label="Delete: two"]') as HTMLElement;
    assert.ok(del, 'each Delete says which comment it removes');

    del.focus();
    h.send({ type: 'comments', comments: two } as unknown as ExtensionToWebviewMessage);
    assert.equal(h.doc.activeElement?.getAttribute('aria-label'), 'Delete: two', 'same action keeps focus');

    (h.doc.querySelector('button[aria-label="Delete: two"]') as HTMLElement).focus();
    h.send({ type: 'comments', comments: [two[0]] } as unknown as ExtensionToWebviewMessage);
    assert.equal(h.doc.activeElement?.getAttribute('data-comment-id'), 'a', 'a deleted comment hands focus to the next one');

    (h.doc.querySelector('button[data-comment-id="a"]') as HTMLElement).focus();
    h.send({ type: 'comments', comments: [] } as unknown as ExtensionToWebviewMessage);
    assert.equal(h.doc.activeElement?.id, 'tab-comments', 'the last deletion keeps focus in the view');
});

test('a bound property announces its binding with its value', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    const text = { name: 'Text', value: 'Hello', valueType: 'System.String', editKind: 'text', valueSource: 'Binding', binding: '{Binding Title}' };
    h.send({ type: 'properties', properties: { ...LIVE_PROPS, props: [text] } } as unknown as ExtensionToWebviewMessage);
    assert.ok(h.doc.querySelector('#props-viewport button[aria-label="Text: Hello, bound to {Binding Title}"]'));
});

test('the pick shortcut command toggles pick mode in the panel', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({ type: 'capabilities', canEdit: true, canPick: true, canHighlight: true } as ExtensionToWebviewMessage);
    h.posted.length = 0;
    h.send({ type: 'togglePick' } as ExtensionToWebviewMessage);
    assert.ok(h.posted.some(m => m.type === 'setPick' || m.type === 'pick' || String(m.type).toLowerCase().includes('pick')));
});

/** LIVE_PROPS selected and shown with editing on, as after clicking a row. */
async function showEditable(h: ReturnType<typeof loadPanel>, props: object = LIVE_PROPS) {
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({ type: 'capabilities', canEdit: true, canPick: true, canHighlight: true } as ExtensionToWebviewMessage);
    h.send({ type: 'selectHandle', handle: (props as { handle: string }).handle } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: props } as unknown as ExtensionToWebviewMessage);
}

function commentKey(h: ReturnType<typeof loadPanel>, box: HTMLTextAreaElement, key: string) {
    box.dispatchEvent(new h.dom.window.KeyboardEvent('keydown', { key, bubbles: true }));
}

test('the header Comment button opens a box under Source that saves on Enter, as the window does', async () => {
    const h = loadPanel();
    await showEditable(h);
    (h.doc.querySelector('#props-header button[aria-label="Add comment"]') as HTMLButtonElement).click();
    const box = () => h.doc.querySelector('#props-header .comment-box-text') as HTMLTextAreaElement | null;
    const status = () => h.doc.querySelector('#props-header .comment-box-status')?.textContent ?? '';
    assert.equal(h.doc.activeElement, box(), 'the box takes focus');
    assert.match(status(), /Enter to save/);

    box()!.value = '  needs more padding  ';
    box()!.dispatchEvent(new h.dom.window.Event('input', { bubbles: true }));
    h.posted.length = 0;
    commentKey(h, box()!, 'Enter');
    assert.deepEqual(JSON.parse(JSON.stringify(h.posted.find(m => m.type === 'addComment'))),
        { type: 'addComment', handle: '234881525', text: 'needs more padding', requestId: 1 });
    assert.ok(box()!.readOnly, 'the box waits for the host so the note is not sent twice');
    assert.equal(status(), 'Saving\u2026');

    h.send({ type: 'commentError', message: 'Element is stale', requestId: 1 });
    assert.equal(box()!.value, '  needs more padding  ', 'a failure must not lose what was typed');
    assert.ok(!box()!.readOnly && status().includes('Element is stale'));

    commentKey(h, box()!, 'Enter');
    h.send({ type: 'commentAdded', requestId: 1 });
    assert.ok(box()?.readOnly, 'a stale acknowledgment cannot clear the retry');
    h.send({ type: 'commentAdded', requestId: 2 });
    assert.equal(box(), null, 'a confirmed save closes the box');
    assert.ok(h.doc.getElementById('status')?.classList.contains('hidden'), 'a saved comment shows in the list, not a banner');
});

test('an element\u2019s open comment shows as a card whose Edit replaces it by id', async () => {
    const h = loadPanel();
    h.send({ type: 'comments', comments: [{ id: 'c1', text: 'Too tight', status: 'open', handle: '234881525' }] } as unknown as ExtensionToWebviewMessage);
    await showEditable(h);
    const card = h.doc.querySelector('#props-header .comment-card') as HTMLElement;
    assert.equal(card.querySelector('.comment-card-text')?.textContent, 'Too tight');
    assert.equal(card.querySelector('.comment-card-meta')?.textContent, 'Open \u00B7 c1');

    h.posted.length = 0;
    (card.querySelector('button[aria-label="Resolve comment"]') as HTMLButtonElement).click();
    assert.ok(h.posted.some(m => m.type === 'resolveComment' && m.id === 'c1'));

    (h.doc.querySelector('#props-header button[aria-label="Edit comment"]') as HTMLButtonElement).click();
    const box = h.doc.querySelector('#props-header .comment-box-text') as HTMLTextAreaElement;
    assert.equal(box.value, 'Too tight', 'the box holds the saved text');
    box.value = 'Too tight on the left';
    commentKey(h, box, 'Enter');
    assert.equal((h.posted.find(m => m.type === 'addComment') as { id?: string }).id, 'c1');
});

test('the resolve banner names the comment instead of its id, and goes once the comment is resolved', async () => {
    const h = loadPanel();
    const open = { id: 'cmt_2d294db5b440', text: 'Too tight', status: 'open', handle: '234881525', element: 'Button #Go' };
    h.send({ type: 'comments', comments: [open] } as unknown as ExtensionToWebviewMessage);
    await showEditable(h);
    const status = () => h.doc.getElementById('status-text')?.textContent ?? '';
    (h.doc.querySelector('#props-header button[aria-label="Resolve comment"]') as HTMLButtonElement).click();
    assert.equal(status(), 'Resolving \u201CToo tight\u201D\u2026');
    h.send({ type: 'comments', comments: [open] } as unknown as ExtensionToWebviewMessage);
    assert.equal(status(), 'Resolving \u201CToo tight\u201D\u2026', 'a list read before the resolve landed keeps it');
    h.send({ type: 'comments', comments: [{ ...open, status: 'resolved' }] } as unknown as ExtensionToWebviewMessage);
    assert.ok(h.doc.getElementById('status')?.classList.contains('hidden'), 'the finished resolve leaves no banner');

    h.send({ type: 'comments', comments: [open] } as unknown as ExtensionToWebviewMessage);
    h.doc.getElementById('tab-comments')?.dispatchEvent(new h.dom.window.Event('click', { bubbles: true }));
    (h.doc.querySelector('#comments-host [data-comment-id="cmt_2d294db5b440"][data-action="select"]') as HTMLElement).click();
    assert.equal(status(), 'Selected Button #Go for \u201CToo tight\u201D.');
});

test('a comment on an element with no XAML line warns before saving and shows as a card after', async () => {
    const h = loadPanel();
    const unlinked = { ...LIVE_PROPS, source: undefined };
    await showEditable(h, unlinked);
    (h.doc.querySelector('#props-header button[aria-label="Add comment"]') as HTMLButtonElement).click();
    const box = h.doc.querySelector('#props-header .comment-box-text') as HTMLTextAreaElement;
    assert.match(h.doc.querySelector('#props-header .comment-box-status')?.textContent ?? '', /^Not linked to source: /);
    box.value = 'Dynamic row';
    commentKey(h, box, 'Enter');
    h.send({ type: 'commentAdded', requestId: 1, id: 'cmt_dyn' } as ExtensionToWebviewMessage);
    assert.equal(h.doc.getElementById('status-text')?.textContent, 'Saved. Not linked to source.');
    // The engine lists a comment it could not place without the element's handle.
    h.send({ type: 'comments', comments: [{ id: 'cmt_dyn', text: 'Dynamic row', status: 'open', anchored: false }] } as unknown as ExtensionToWebviewMessage);
    const card = h.doc.querySelector('#props-header .comment-card') as HTMLElement;
    assert.equal(card?.querySelector('.comment-card-text')?.textContent, 'Dynamic row');
    assert.equal(card.querySelector('.comment-card-meta')?.textContent, 'Open \u00B7 cmt_dyn \u00B7 not linked to source');
});

test('resolving the comment being edited closes its box instead of saving over another comment', async () => {
    const h = loadPanel();
    const two = [{ id: 'first', text: 'one', status: 'open', handle: '234881525' }, { id: 'second', text: 'two', status: 'open', handle: '234881525' }];
    h.send({ type: 'comments', comments: two } as unknown as ExtensionToWebviewMessage);
    await showEditable(h);
    (h.doc.querySelector('#props-header button[aria-label="Edit comment"]') as HTMLButtonElement).click();
    const box = () => h.doc.querySelector('#props-header .comment-box-text') as HTMLTextAreaElement | null;
    box()!.value = 'one, edited';
    box()!.dispatchEvent(new h.dom.window.Event('input', { bubbles: true }));

    h.posted.length = 0;
    h.send({ type: 'comments', comments: [{ ...two[0], status: 'resolved' }, two[1]] } as unknown as ExtensionToWebviewMessage);
    assert.equal(box(), null, 'the box closes with its comment');
    assert.match(h.doc.getElementById('status')?.textContent ?? '', /was resolved or deleted/);
    assert.equal(h.doc.querySelector('#props-header .comment-card-text')?.textContent, 'two', 'the other comment is untouched');
    assert.ok(!h.posted.some(m => m.type === 'addComment'));
});

test('a comment store that cannot be read keeps the comment being edited and its text', async () => {
    const h = loadPanel();
    const comment = { id: 'first', text: 'one', status: 'open', handle: '234881525' };
    h.send({ type: 'comments', comments: [comment] } as unknown as ExtensionToWebviewMessage);
    await showEditable(h);
    (h.doc.querySelector('#props-header button[aria-label="Edit comment"]') as HTMLButtonElement).click();
    const box = () => h.doc.querySelector('#props-header .comment-box-text') as HTMLTextAreaElement | null;
    box()!.value = 'one, edited';
    box()!.dispatchEvent(new h.dom.window.Event('input', { bubbles: true }));

    // A failed read (merge conflict markers, a write in progress) arrives as an empty list plus the error.
    h.send({ type: 'comments', comments: [], storeError: 'UI comments store is corrupt (invalid JSON).' } as unknown as ExtensionToWebviewMessage);
    assert.equal(box()?.value, 'one, edited', 'the draft stays open');
    assert.doesNotMatch(h.doc.getElementById('status')?.textContent ?? '', /was resolved or deleted/);

    h.send({ type: 'comments', comments: [comment] } as unknown as ExtensionToWebviewMessage);
    assert.equal(box()?.value, 'one, edited', 'and survives the next good read');
});

test('an unsaved comment comes back with its element, and Esc discards it', async () => {
    const h = loadPanel();
    await showEditable(h);
    (h.doc.querySelector('#props-header button[aria-label="Add comment"]') as HTMLButtonElement).click();
    const box = () => h.doc.querySelector('#props-header .comment-box-text') as HTMLTextAreaElement | null;
    box()!.value = 'half a thought';
    box()!.dispatchEvent(new h.dom.window.Event('input', { bubbles: true }));

    h.send({ type: 'properties', properties: { ...LIVE_PROPS, handle: '134218229' } } as unknown as ExtensionToWebviewMessage);
    assert.equal(box(), null, 'the draft stays with the element it was started on');
    h.send({ type: 'properties', properties: LIVE_PROPS } as unknown as ExtensionToWebviewMessage);
    assert.equal(box()?.value, 'half a thought');
    assert.match(h.doc.querySelector('#props-header .comment-box-status')?.textContent ?? '', /unsaved comment is back/);

    commentKey(h, box()!, 'Escape');
    assert.equal(box(), null);
    h.send({ type: 'properties', properties: LIVE_PROPS } as unknown as ExtensionToWebviewMessage);
    assert.equal(box(), null, 'a discarded draft does not come back');
});

test('leaving the comments tab tells the host to stop polling', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);

    h.doc.getElementById('tab-comments')?.dispatchEvent(new h.dom.window.Event('click', { bubbles: true }));
    assert.ok(h.posted.some((m) => m.type === 'loadComments'), 'opening the tab should request the list');

    h.posted.length = 0;
    h.doc.getElementById('tab-tree')?.dispatchEvent(new h.dom.window.Event('click', { bubbles: true }));
    assert.ok(h.posted.some((m) => m.type === 'commentsHidden'), 'closing the tab should stop the poll');
});

test('each view tab names a tab panel holding all of that view, and the status banner belongs to neither', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    const panel = h.doc.getElementById(h.doc.getElementById('tab-tree')!.getAttribute('aria-controls')!)!;
    assert.equal(panel.getAttribute('role'), 'tabpanel');
    assert.equal(panel.getAttribute('aria-labelledby'), 'tab-tree');
    for (const id of ['tree-controls', 'filter', 'btn-pick', 'tree-notice', 'filter-status', 'tree-viewport']) {
        assert.ok(panel.contains(h.doc.getElementById(id)), `${id} is part of the Visual tree panel`);
    }
    assert.ok(!panel.contains(h.doc.getElementById('status')), 'connection errors show on either tab');
    h.doc.getElementById('tab-comments')?.dispatchEvent(new h.dom.window.Event('click', { bubbles: true }));
    assert.ok(panel.classList.contains('hidden'));
    assert.equal(h.doc.getElementById(h.doc.getElementById('tab-comments')!.getAttribute('aria-controls')!)!.getAttribute('role'), 'tabpanel');
});

test('tree-scoped toolbar controls collapse with the tree', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);

    const controls = h.doc.getElementById('tree-controls') as HTMLElement;
    assert.ok(!controls.className.includes('hidden'), 'the toolbar belongs to the tree view');

    // Matches the native window's SetCommentsView: pick, focus tracking, the
    // filter and Just my XAML all act on the tree, so none of them mean
    // anything once the tree is off screen.
    h.doc.getElementById('tab-comments')?.dispatchEvent(new h.dom.window.Event('click', { bubbles: true }));
    assert.ok(controls.className.includes('hidden'), 'comments view must not leave them acting on nothing');

    h.doc.getElementById('tab-tree')?.dispatchEvent(new h.dom.window.Event('click', { bubbles: true }));
    assert.ok(!controls.className.includes('hidden'), 'and they come back with the tree');
});

test('the properties header names the element and how you reached it', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({ type: 'selectHandle', handle: '234881525' } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: LIVE_PROPS } as ExtensionToWebviewMessage);

    const badge = h.doc.querySelector('#props-header .props-badge') as HTMLElement;
    assert.ok(badge, 'expected the identity badge');
    assert.strictEqual(
        badge.querySelector('.props-type')?.textContent,
        'MainPage',
        'the type is short, not namespaced',
    );

    const crumbs = h.doc.querySelector('#props-header .props-crumb-trail') as HTMLElement;
    // Root to parent, excluding the element itself.
    assert.strictEqual(crumbs.textContent, 'Grid \u203A Frame #RootFrame');
    assert.strictEqual(
        h.doc.querySelector('#props-header .props-crumb-toggle'),
        null,
        'a short path needs no expand link',
    );
});

test('a named element shows its name beside the type', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({ type: 'selectHandle', handle: '134218229' } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: { ...LIVE_PROPS, handle: '134218229' } } as ExtensionToWebviewMessage);

    const badge = h.doc.querySelector('#props-header .props-badge') as HTMLElement;
    assert.strictEqual(badge.querySelector('.props-type')?.textContent, 'TitleBar');
    assert.strictEqual(badge.querySelector('.props-name')?.textContent, '#AppTitleBar');
});

test('a deep ancestor path is elided until the user asks for all of it', async () => {
    const h = loadPanel();
    // Six ancestors, which is past the four-segment threshold.
    const deep = {
        nodes: [chain(['Window', 'Grid', 'Border', 'StackPanel', 'ScrollViewer', 'Grid', 'Button'])],
        authored: true,
    };
    await h.sendAndFlush({ type: 'tree', tree: deep } as unknown as ExtensionToWebviewMessage);
    h.send({ type: 'selectHandle', handle: 'h6' } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: { handle: 'h6', canEdit: false, props: [] } } as unknown as ExtensionToWebviewMessage);

    const trail = () => h.doc.querySelector('#props-header .props-crumb-trail')?.textContent;
    const toggle = () => h.doc.querySelector('#props-header .props-crumb-toggle') as HTMLElement;

    assert.strictEqual(trail(), 'Window \u203A \u2026 \u203A ScrollViewer \u203A Grid');
    assert.strictEqual(toggle().textContent, 'Show all 6 ancestors');

    toggle().dispatchEvent(new h.dom.window.MouseEvent('click', { bubbles: true }));
    assert.strictEqual(trail(), 'Window \u203A Grid \u203A Border \u203A StackPanel \u203A ScrollViewer \u203A Grid');
    assert.strictEqual(toggle().textContent, 'Show less');
});

test('the layout box model is a collapsed Size & spacing section, not an adorner toggle', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({ type: 'capabilities', canEdit: true, canPick: true, canHighlight: true } as ExtensionToWebviewMessage);
    h.send({ type: 'selectHandle', handle: '134218229' } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: LIVE_PROPS } as ExtensionToWebviewMessage);

    const layout = {
        handle: LIVE_PROPS.handle,
        desired: { w: 800, h: 48 },
        render: { w: 800, h: 48 },
        actual: { w: 796, h: 44 },
        offset: { x: 0, y: 0 },
        inParent: { x: 2, y: 2 },
        parent: { type: 'Microsoft.UI.Xaml.Controls.Grid', w: 800, h: 600, childIndex: 0, childCount: 2 },
        grid: { row: '0', column: '0' },
    };

    // Size & spacing is always there but starts collapsed, as the window's expander does.
    const layoutHead = h.doc.querySelector('#props-header .lay-head');
    assert.equal(layoutHead?.getAttribute('aria-expanded'), 'false');
    h.send({ type: 'layout', layout } as unknown as ExtensionToWebviewMessage);
    assert.strictEqual(h.doc.querySelector('#props-pane .lay-box'), null);
    assert.equal(h.doc.getElementById('btn-layout'), null, 'the panel has no layout adorner button');

    h.posted.length = 0;
    (h.doc.querySelector('#props-header .lay-head') as HTMLElement).click();
    assert.ok(h.posted.some(m => m.type === 'layoutExpanded' && m.open === true));
    h.send({ type: 'layout', layout } as unknown as ExtensionToWebviewMessage);

    // The box model is pinned in the header so it survives scrolling the
    // property list, exactly as the native window keeps it in view.
    const box = h.doc.querySelector('#props-header .lay-box');
    assert.ok(box, 'expected the box model once the adorner is on');
    const shown = box?.textContent ?? '';
    assert.ok(shown.includes('796'), 'actual size should be shown');
    assert.ok(shown.includes('800'), 'desired size should be shown');
    assert.ok(shown.includes('Grid'), 'the parent type should be named, not namespaced');
    assert.ok(!shown.includes('Microsoft.UI.Xaml'), 'the parent type should be short');
    assert.ok(shown.includes('1 of 2'), 'child position should read as 1-based');

    (h.doc.querySelector('#props-header .lay-head') as HTMLElement).click();
    assert.strictEqual(h.doc.querySelector('#props-header .lay-box'), null, 'collapsing hides the box model');
    (h.doc.querySelector('#props-header .lay-head') as HTMLElement).click();
    h.send({ type: 'properties', properties: { ...LIVE_PROPS, handle: 'other' } } as ExtensionToWebviewMessage);
    assert.equal(h.doc.querySelector('#props-header .lay-head')?.getAttribute('aria-expanded'), 'false',
        'a new element starts collapsed');
});

test('the box model names margin, padding and content like the in-app adorner', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({ type: 'selectHandle', handle: '134218229' } as ExtensionToWebviewMessage);
    h.send({
        type: 'properties',
        properties: {
            handle: '134218229',
            canEdit: true,
            props: [
                { name: 'Margin', value: '4,8,16,2', valueType: 'Microsoft.UI.Xaml.Thickness' },
                { name: 'Padding', value: '6', valueType: 'Microsoft.UI.Xaml.Thickness' },
            ],
        },
    } as unknown as ExtensionToWebviewMessage);

    (h.doc.querySelector('#props-header .lay-head') as HTMLElement).click();
    h.send({
        type: 'layout',
        layout: {
            handle: '134218229',
            desired: { w: 120, h: 40 },
            render: { w: 100, h: 32 },
            actual: { w: 100, h: 32 },
            offset: { x: 0, y: 0 },
            inParent: { x: 0, y: 0 },
        },
    } as unknown as ExtensionToWebviewMessage);

    const box = h.doc.querySelector('#props-header .lay-box') as HTMLElement;
    assert.ok(box, 'expected the box model');
    const tags = Array.from(box.querySelectorAll('.lay-tag')).map((el) => el.textContent);
    assert.deepStrictEqual(tags, ['margin', 'padding'], 'rings are named like the adorner');

    // Thickness is left, top, right, bottom; the edges carry those numbers.
    const edge = (ring: string, side: string) =>
        box.querySelector('.lay-ring.' + ring + ' > .lay-edge.' + side)?.textContent;
    assert.strictEqual(edge('margin', 'left'), '4');
    assert.strictEqual(edge('margin', 'top'), '8');
    assert.strictEqual(edge('margin', 'right'), '16');
    assert.strictEqual(edge('margin', 'bottom'), '2');
    // A single number expands to all four sides.
    assert.strictEqual(edge('padding', 'top'), '6');
    assert.strictEqual(edge('padding', 'left'), '6');

    // Content is the border box minus padding, not the border box itself.
    assert.ok(
        (box.querySelector('.lay-core')?.textContent ?? '').includes('88'),
        'content width is 100 less 6 and 6',
    );
    assert.ok(
        (box.querySelector('.lay-core')?.textContent ?? '').includes('20'),
        'content height is 32 less 6 and 6',
    );
});

test('an x:Bind property is recognised from the engine authoredKind', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({ type: 'capabilities', canEdit: true, canPick: true, canHighlight: true } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: AUTHORED_PROPS } as unknown as ExtensionToWebviewMessage);
    h.expandAllProps();

    assert.ok(h.drop('Kind of value for Text'), 'expected a KIND dropdown');
    const options = h.dropOptions('Kind of value for Text');
    // Guessing from the value type would never surface this; only the
    // engine's authoredKind can.
    assert.ok(options.includes('xbind'), 'x:Bind must be offered for an x:Bind property');
    assert.deepStrictEqual(options, ['literal', 'themeResource', 'staticResource', 'binding', 'xbind'], 'the window\u2019s KIND choices, in its order');
    const xbind = h.drop('Kind of value for Text')!.querySelector('[data-value="xbind"]')!;
    assert.strictEqual(xbind.getAttribute('aria-disabled'), 'true', 'an x:Bind cannot be created at run time');
    assert.strictEqual(xbind.textContent, '{x:Bind}');
    assert.strictEqual(
        h.dropValue('Kind of value for Text'), 'xbind',
        'and it must be the default, so the editor is read-only',
    );
});

test('the per-row source line went with the witness block', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({ type: 'capabilities', canEdit: true, canPick: true, canHighlight: true } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: AUTHORED_PROPS } as unknown as ExtensionToWebviewMessage);
    h.expandAllProps();

    const viewport = h.doc.getElementById('props-viewport')!.cloneNode(true) as HTMLElement;
    // The precedence chain cites each entry's declaration, as the native window does.
    viewport.querySelectorAll('.pchain').forEach(c => c.remove());
    const shown = viewport.textContent ?? '';
    // The one source link that remains is the element-level one in the header.
    assert.ok(!shown.includes('MainPage.xaml:18'), 'no per-row source line remains');
});

test('the default KIND names what the value is now, as the native window does', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    const text = { valueType: 'System.String', editKind: 'text', writeType: 'String' };
    h.send({
        type: 'properties',
        properties: {
            ...LIVE_PROPS,
            props: [
                { ...text, name: 'Text', value: 'a', valueSource: 'Binding', authoredKind: 'binding', binding: '{Binding Title}' },
                { ...text, name: 'Tag', value: 'b', valueSource: 'Local', authoredKind: 'themeResource', authoredKey: 'K' },
                { ...text, name: 'Name', value: 'c', valueSource: 'DevTools', authoredKind: 'binding', authoredKey: 'Title' },
            ],
        },
    } as unknown as ExtensionToWebviewMessage);
    h.expandAllProps();

    assert.strictEqual(h.dropValue('Kind of value for Text'), 'binding', 'a {Binding} is not plain text');
    assert.strictEqual(h.dropValue('Kind of value for Tag'), 'themeResource', 'a resource key is not plain text');
    assert.strictEqual(h.dropValue('Kind of value for Name'), 'literal', 'a live edit replaced the binding');
});

test('once Restore binding lands, the panel stops showing the replaced edit', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    const bound = {
        name: 'Text', value: 'Hello', valueType: 'System.String', editKind: 'text', writeType: 'String',
        valueSource: 'Binding', authoredKind: 'binding', binding: '{Binding Title}',
    };
    const props = (p: object) => ({
        type: 'properties', properties: { ...LIVE_PROPS, props: [p] },
    } as unknown as ExtensionToWebviewMessage);
    h.send(props(bound));
    h.expandAllProps();
    h.pickDrop('Kind of value for Text', 'literal');
    const input = h.doc.querySelector('#props-viewport input[aria-label="Text"]') as HTMLInputElement;
    input.value = 'literal';
    input.dispatchEvent(new h.dom.window.KeyboardEvent('keydown', { key: 'Enter', bubbles: true }));
    [...h.doc.querySelectorAll<HTMLButtonElement>('.pstaged button')].find(b => b.textContent === 'Apply')!.click();
    h.send(props({ ...bound, value: 'literal', valueSource: 'DevTools', binding: undefined }));
    assert.ok((h.doc.getElementById('props-viewport')?.textContent ?? '').includes('was Hello'));

    h.send(props(bound));

    const shown = h.doc.getElementById('props-viewport')?.textContent ?? '';
    assert.ok(!shown.includes('was Hello'), 'the edit is gone from the app');
    assert.ok(!shown.includes('Restore original'));
    assert.strictEqual(h.dropValue('Kind of value for Text'), 'binding', 'KIND follows the binding again');
});

test('once an x:Bind restore lands, the panel stops showing the replaced edit', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    const bound = {
        name: 'Text', value: 'Hello', valueType: 'System.String', editKind: 'text', writeType: 'String',
        valueSource: 'Local', authoredKind: 'xBind', authored: '{x:Bind ViewModel.Title}',
    };
    const props = (p: object) => ({
        type: 'properties', properties: { ...LIVE_PROPS, props: [p] },
    } as unknown as ExtensionToWebviewMessage);
    h.send(props(bound));
    h.expandAllProps();
    h.pickDrop('Kind of value for Text', 'literal');
    const input = h.doc.querySelector('#props-viewport input[aria-label="Text"]') as HTMLInputElement;
    input.value = 'literal';
    input.dispatchEvent(new h.dom.window.KeyboardEvent('keydown', { key: 'Enter', bubbles: true }));
    [...h.doc.querySelectorAll<HTMLButtonElement>('.pstaged button')].find(b => b.textContent === 'Apply')!.click();
    h.send(props({ ...bound, value: 'literal', valueSource: 'DevTools' }));
    assert.ok((h.doc.getElementById('props-viewport')?.textContent ?? '').includes('was Hello'));

    h.send(props(bound));

    const shown = h.doc.getElementById('props-viewport')?.textContent ?? '';
    assert.ok(!shown.includes('was Hello'), 'compiled bindings report Local once restored');
    assert.ok(!shown.includes('Restore original'));
});

test('every editable value offers the resource kind; an authored one is labelled with its key', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    const props = (p: object) => ({
        type: 'properties', properties: { ...LIVE_PROPS, props: [p] },
    } as unknown as ExtensionToWebviewMessage);
    const options = (label: string) => [...(h.drop(label)?.querySelectorAll('[data-value]') ?? [])]
        .map(o => (o as HTMLElement).dataset.value);

    h.send(props({ name: 'Padding', value: '16,16,16,16', valueType: 'Thickness', editKind: 'thickness', writeType: 'Thickness', valueSource: 'Local' }));
    h.posted.length = 0;
    h.expandAllProps();
    assert.ok(options('Kind of value for Padding').includes('staticResource') && options('Kind of value for Padding').includes('themeResource'));
    assert.ok(!h.posted.some(m => m.type === 'resolveResource'), 'a literal is never resolved as a resource');

    h.send(props({ name: 'Foreground', value: '#FF0078D4', valueType: 'Brush', editKind: 'text', writeType: 'Brush', valueSource: 'Local', authoredKind: 'staticResource', authoredKey: 'BrandBrush' }));
    h.expandAllProps();
    assert.strictEqual(h.dropValue('Kind of value for Foreground'), 'staticResource');
    h.send({ type: 'resource', handle: LIVE_PROPS.handle, name: 'Foreground', resource: { key: 'Foreground', resolved: '2587815578744' } });
    assert.ok((h.doc.querySelector('#props-viewport .pexpand')?.textContent ?? '').includes('currently BrandBrush = #FF0078D4'), 'a bare handle is not a value');
});

test('under a winning animation the editor says why an edit waits, and the key is not given the animated colour', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    // Live Property.get row for a TextBlock whose VisualState setter covers its {StaticResource} Foreground.
    const foreground = {
        name: 'Foreground', value: '#FF107C10', valueType: 'Microsoft.UI.Xaml.Media.SolidColorBrush', valueSource: 'Animation',
        editKind: 'color', writeType: 'SolidColorBrush', authored: '{StaticResource FixtureAccentBrush}', authoredKind: 'staticResource',
        authoredKey: 'FixtureAccentBrush', origin: 'StaticResource FixtureAccentBrush',
        chain: [
            { source: 'Animation', value: '#FF107C10', winner: true, file: 'ms-appx:///DevToolsPage.xaml', line: 30 },
            { source: 'Local', value: '#FF0078D4', winner: false, file: 'ms-appx:///DevToolsPage.xaml', line: 69 },
            { source: 'Default', value: '#FFFFFFFF', winner: false },
        ],
        children: [
            { name: 'Color', value: '#FF107C10', valueType: 'Windows.UI.Color', editKind: 'color' },
            { name: 'Opacity', value: '1', valueType: 'Windows.Foundation.Double', editKind: 'number' },
        ],
    };
    const card = () => h.doc.querySelector('#props-viewport .prow[data-prop="Foreground"] .pexpand')?.textContent ?? '';
    h.send({ type: 'properties', properties: { ...LIVE_PROPS, props: [foreground] } } as unknown as ExtensionToWebviewMessage);
    h.expandAllProps();
    assert.match(card(), /An active animation or visual state supplies this value; your edit shows when it ends\./);
    h.send({ type: 'resource', handle: LIVE_PROPS.handle, name: 'Foreground', resource: { key: 'Foreground', resolved: '2347921008920' } });
    assert.ok(card().includes('currently FixtureAccentBrush = #FF0078D4'), card());
    assert.ok(!card().includes('= #FF107C10'), 'the animated colour is not the key\u2019s');

    h.send({ type: 'properties', properties: { ...LIVE_PROPS, props: [{ ...foreground, value: '#FF0078D4', valueSource: 'Local',
        chain: [{ ...foreground.chain[1], winner: true }, foreground.chain[2]] }] } } as unknown as ExtensionToWebviewMessage);
    assert.doesNotMatch(card(), /active animation/);
});

test('an edit under a winning animation remembers the value beneath it, so Restore puts the key back', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({ type: 'capabilities', canEdit: true, canPick: true, canHighlight: true } as ExtensionToWebviewMessage);
    const foreground = (over: Record<string, unknown> = {}) => ({ type: 'properties', properties: { ...LIVE_PROPS, props: [{
        name: 'Foreground', value: '#FF107C10', valueType: 'Microsoft.UI.Xaml.Media.SolidColorBrush', valueSource: 'Animation',
        editKind: 'color', writeType: 'SolidColorBrush', authored: '{StaticResource FixtureAccentBrush}', authoredKind: 'staticResource',
        authoredKey: 'FixtureAccentBrush',
        chain: [{ source: 'Animation', value: '#FF107C10', winner: true }, { source: 'Local', value: '#FF0078D4', winner: false }],
        ...over }] } }) as unknown as ExtensionToWebviewMessage;
    h.send(foreground());
    h.expandAllProps();
    h.pickDrop('Kind of value for Foreground', 'literal');
    const input = h.doc.querySelector('#props-viewport input.pfield[aria-label="Foreground"]') as HTMLInputElement;
    input.value = '#FFFF0000';
    input.dispatchEvent(new h.dom.window.KeyboardEvent('keydown', { key: 'Enter', bubbles: true }));
    ([...h.doc.querySelectorAll('#props-viewport button')].find(b => b.textContent === 'Apply') as HTMLElement).click();
    h.send(foreground({ chain: [{ source: 'Animation', value: '#FF107C10', winner: true }, { source: 'DevTools', value: '#FFFF0000', winner: false }] }));
    const card = h.doc.querySelector('#props-viewport .prow[data-prop="Foreground"] .pexpand')?.textContent ?? '';
    assert.match(card, /was #FF0078D4/);
    assert.doesNotMatch(card, /was #FF107C10|not set on this element/);
    h.posted.length = 0;
    (h.doc.querySelector('#props-viewport button[aria-label="Restore original value of Foreground"]') as HTMLElement).click();
    assert.deepEqual(h.posted, [{
        type: 'assignResource', handle: LIVE_PROPS.handle, name: 'Foreground', key: 'FixtureAccentBrush', theme: false, firstEdit: false,
    }]);
});

test('a literal written back after Clear value counts as restored, though the engine still says DevTools', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    // Live Property.get after Clear value then Restore original on a TextBox Header.
    const header = (over: Record<string, unknown>) => ({ type: 'properties', properties: { ...LIVE_PROPS, props: [{
        name: 'Header', value: 'Fixture header', valueType: 'Windows.Foundation.String', valueSource: 'DevTools', editKind: 'text',
        authored: 'Fixture header', authoredKind: 'literal', origin: 'DevTools',
        chain: [{ source: 'DevTools', value: 'Fixture header', winner: true }, { source: 'Default', value: '', winner: false }],
        ...over }] } }) as unknown as ExtensionToWebviewMessage;
    const edited = () => {
        const dot = h.doc.querySelector('#props-viewport .prow[data-prop="Header"] .pdot');
        assert.ok(dot, 'the Header row is shown');
        return !dot.classList.contains('hidden');
    };
    h.send(header({}));
    assert.equal(edited(), false, 'the authored text is back');
    h.send(header({ value: 'Other', chain: [{ source: 'DevTools', value: 'Other', winner: true }] }));
    assert.equal(edited(), true, 'a different DevTools value is still an edit');
});

test('staging a literal over a binding or resource warns what it replaces', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    const props = (p: object) => ({
        type: 'properties', properties: { ...LIVE_PROPS, props: [p] },
    } as unknown as ExtensionToWebviewMessage);
    const staged = () => h.doc.querySelector('#props-viewport .pstaged')?.textContent ?? '';
    const brush = {
        name: 'Foreground', value: '#FF8A2BE2', valueType: 'Brush', editKind: 'color', writeType: 'SolidColorBrush',
        valueSource: 'Local', authoredKind: 'staticResource', authoredKey: 'BrandBrush', authored: '{StaticResource BrandBrush}',
    };

    h.send(props({ name: 'Text', value: 'Hi', valueType: 'System.String', editKind: 'text', writeType: 'String', valueSource: 'Binding', authoredKind: 'binding', binding: '{Binding Title}' }));
    h.expandAllProps();
    h.pickDrop('Kind of value for Text', 'literal');
    assert.ok(staged().includes('replaces the binding'));

    h.send(props(brush));
    h.expandAllProps();
    h.pickDrop('Kind of value for Foreground', 'literal');
    assert.ok(staged().includes('replaces {StaticResource BrandBrush}'));

    h.send(props({ ...brush, valueSource: 'DevTools' }));
    assert.ok((h.doc.querySelector('#props-viewport .pexpand')?.textContent ?? '').includes('cannot reconnect the resource'));
});

test('a brush edits as a whole colour while its sub-properties stay read-only', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({
        type: 'properties',
        properties: {
            ...LIVE_PROPS,
            props: [
                {
                    name: 'Foreground', value: '#FF8A2BE2', valueType: 'Microsoft.UI.Xaml.Media.SolidColorBrush',
                    editKind: 'color', writeType: 'SolidColorBrush', valueSource: 'Local',
                    children: [
                        { name: 'Color', value: 'BlueViolet', valueType: 'Windows.UI.Color', editKind: 'color' },
                        { name: 'Opacity', value: '1', valueType: 'Windows.Foundation.Double', editKind: 'number' },
                    ],
                },
                { name: 'Opacity', value: '1', valueType: 'Double', editKind: 'number', writeType: 'Double', valueSource: 'Default' },
            ],
        },
    } as unknown as ExtensionToWebviewMessage);
    h.expandAllProps();

    const keys = [...h.doc.querySelectorAll('#props-viewport .prow')].map(r => (r as HTMLElement).dataset.prop);
    assert.deepStrictEqual(keys, ['Foreground', 'Foreground.Color', 'Foreground.Opacity', 'Opacity']);
    assert.ok(h.drop('Kind of value for Foreground'), 'the brush itself is editable');
    const child = h.doc.querySelector('#props-viewport .prow[data-prop="Foreground.Color"]') as HTMLElement;
    assert.ok(!child.querySelector('input, .pdrop'), 'the engine cannot write a sub-property');
    assert.ok(!child.querySelector('.pexpand'), 'a sub-property has nothing to expand into');
    assert.equal(child.querySelector('.pvalue')?.getAttribute('aria-expanded'), null);
    assert.ok(h.drop('Kind of value for Opacity'), 'the element Opacity is unaffected by the child of the same name');
});

test('a rejected write leaves no EDITED marker, but an earlier applied edit stays', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    const local = { name: 'Text', value: 'Hello', valueType: 'System.String', editKind: 'text', writeType: 'String', valueSource: 'Local' };
    const props = (p: object) => ({
        type: 'properties', properties: { ...LIVE_PROPS, props: [p] },
    } as unknown as ExtensionToWebviewMessage);
    const write = (value: string) => {
        const input = h.doc.querySelector('#props-viewport input[aria-label="Text"]') as HTMLInputElement;
        input.value = value;
        input.dispatchEvent(new h.dom.window.KeyboardEvent('keydown', { key: 'Enter', bubbles: true }));
    };
    const shown = () => h.doc.getElementById('props-viewport')?.textContent ?? '';
    h.send(props(local));
    h.expandAllProps();
    write('bad');
    h.send({ type: 'setPropertyFailed', handle: LIVE_PROPS.handle, name: 'Text' } as ExtensionToWebviewMessage);
    assert.ok(!shown().includes('was Hello'), 'nothing changed in the app');

    write('good');
    h.send(props({ ...local, value: 'good', valueSource: 'DevTools' }));
    write('bad again');
    h.send({ type: 'setPropertyFailed', handle: LIVE_PROPS.handle, name: 'Text' } as ExtensionToWebviewMessage);
    assert.ok(shown().includes('was Hello'), 'the successful edit can still be restored');
});

test('a healthy binding offers no Restore binding, as there is nothing to restore', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({
        type: 'properties',
        properties: {
            ...LIVE_PROPS,
            props: [{
                name: 'Text', value: 'a', valueType: 'System.String', editKind: 'text',
                valueSource: 'Binding', authoredKind: 'binding', binding: '{Binding Title}',
            }],
        },
    } as unknown as ExtensionToWebviewMessage);
    h.expandAllProps();
    h.send({
        type: 'binding',
        handle: LIVE_PROPS.handle,
        name: 'Text',
        binding: { status: 'evaluated', ok: true, source: 'Vm', path: 'Title', mode: 'OneWay' },
    } as ExtensionToWebviewMessage);

    const shown = h.doc.getElementById('props-viewport')?.textContent ?? '';
    assert.ok(shown.includes('evaluated'), 'the diagnosis is shown');
    assert.ok(!shown.includes('Restore binding'), 'restore only follows a live edit');
    assert.ok(!h.doc.querySelector('#props-viewport .pbind-bad'), 'a working binding is not shown as failing');
});

test('a binding replaced by a live edit offers Restore binding without re-diagnosing', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({
        type: 'properties',
        properties: {
            ...LIVE_PROPS,
            props: [{
                name: 'Text', value: 'literal', valueType: 'System.String', editKind: 'text',
                valueSource: 'DevTools', authoredKind: 'binding', authoredKey: 'Title',
            }],
        },
    } as unknown as ExtensionToWebviewMessage);
    h.posted.length = 0;
    h.expandAllProps();

    // Diagnosing captures the binding; doing it now would save the literal instead.
    assert.ok(!h.posted.some((m) => m.type === 'diagnoseBinding'));
    const viewport = h.doc.getElementById('props-viewport')!.cloneNode(true) as HTMLElement;
    viewport.querySelectorAll('.pdrop').forEach(menu => menu.remove());
    const shown = viewport.textContent ?? '';
    assert.ok(shown.includes('replaced this binding'), 'the state is explained');
    assert.ok(!shown.includes('x:Bind'), 'a runtime binding restores on its own');

    const restore = Array.from(h.doc.querySelectorAll('#props-viewport button'))
        .find((b) => b.textContent === 'Restore binding') as HTMLElement | undefined;
    assert.ok(restore, 'expected Restore binding');
    restore.click();
    const sent = h.posted.find((m) => m.type === 'restoreBinding');
    assert.strictEqual(sent?.name, 'Text');
});

test('a resource key is assigned live and Restore original runs the engine undo', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({ type: 'capabilities', canEdit: true, canPick: true, canHighlight: true } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: AUTHORED_PROPS } as unknown as ExtensionToWebviewMessage);
    h.expandAllProps();
    assert.strictEqual(h.dropValue('Kind of value for Background'), 'staticResource');

    const keyBox = () => h.doc.querySelector('#props-viewport input[aria-label="Background resource key"]') as HTMLInputElement;
    assert.strictEqual(keyBox().value, 'ProbeBrush', 'the authored key should be prefilled, not blank');
    h.pickDrop('Kind of value for Background', 'themeResource');
    assert.ok((h.doc.querySelector('.prow[data-prop="Background"] .pexpand')?.textContent ?? '').includes('THEME RESOURCE KEY'));
    const key = keyBox();
    key.value = 'AccentBrush';
    key.dispatchEvent(new h.dom.window.KeyboardEvent('keydown', { key: 'Enter', bubbles: true }));
    assert.deepStrictEqual(JSON.parse(JSON.stringify(h.posted.find(m => m.type === 'assignResource'))), {
        type: 'assignResource', handle: AUTHORED_PROPS.handle, name: 'Background', key: 'AccentBrush', theme: true, firstEdit: true,
    });
    assert.ok(!h.posted.some(m => m.type === 'setProperty'), 'no markup string is written');

    h.send({ type: 'editApplied', handle: AUTHORED_PROPS.handle, name: 'Background', undoable: true } as ExtensionToWebviewMessage);
    const restore = [...h.doc.querySelectorAll('#props-viewport button')].find(b => b.textContent === 'Restore original') as HTMLButtonElement;
    restore.click();
    assert.deepStrictEqual(JSON.parse(JSON.stringify(h.posted.find(m => m.type === 'undoEdit'))), { type: 'undoEdit', handle: AUTHORED_PROPS.handle, name: 'Background' });
});

test('a property read that fails for a moment keeps the element\u2019s open rows when it recovers', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({ type: 'capabilities', canEdit: true, canPick: true, canHighlight: true } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: AUTHORED_PROPS } as unknown as ExtensionToWebviewMessage);
    h.expandAllProps();
    assert.ok(h.doc.querySelector('.prow[data-prop="Background"] .pexpand'));
    // A busy UI thread (a resource being reassigned, or a breakpoint) fails one read, then the next succeeds.
    h.send({ type: 'propertiesError', handle: AUTHORED_PROPS.handle, message: 'The app is paused in the debugger, or its UI thread is busy.' } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: AUTHORED_PROPS } as unknown as ExtensionToWebviewMessage);
    assert.ok(h.doc.querySelector('.prow[data-prop="Background"] .pexpand'), 'the row is still open');
});

test('a failed read for another element (selected while paused) does not hand it the last element\u2019s draft', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({ type: 'capabilities', canEdit: true, canPick: true, canHighlight: true } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: AUTHORED_PROPS } as unknown as ExtensionToWebviewMessage);
    h.expandAllProps();
    h.pickDrop('Kind of value for Background', 'literal');
    assert.ok(h.doc.querySelector('#props-viewport .pstaged'), 'a literal is staged on the first element');
    const other = { ...AUTHORED_PROPS, handle: 'other-element' };
    h.send({ type: 'propertiesError', handle: other.handle, message: 'The app is paused in the debugger, or its UI thread is busy.' } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: other } as unknown as ExtensionToWebviewMessage);
    assert.equal(h.doc.querySelector('#props-viewport .pstaged'), null, 'the draft stays with its own element');
    assert.equal(h.doc.querySelector('.prow[data-prop="Background"] .pexpand'), null, 'open rows start closed');
});
test('an edit the engine cannot undo explains why and disables Restore original', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({ type: 'capabilities', canEdit: true, canPick: true, canHighlight: true } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: AUTHORED_PROPS } as unknown as ExtensionToWebviewMessage);
    h.expandAllProps();
    const key = h.doc.querySelector('#props-viewport input[aria-label="Background resource key"]') as HTMLInputElement;
    key.value = 'AccentBrush';
    key.dispatchEvent(new h.dom.window.KeyboardEvent('keydown', { key: 'Enter', bubbles: true }));
    h.send({ type: 'editApplied', handle: AUTHORED_PROPS.handle, name: 'Background', undoable: false, undoReason: 'the brush opacity cannot be restored' } as ExtensionToWebviewMessage);
    const restore = [...h.doc.querySelectorAll('#props-viewport button')].find(b => b.textContent === 'Restore original') as HTMLButtonElement;
    assert.ok(restore.disabled);
    assert.ok((h.doc.getElementById('props-viewport')?.textContent ?? '').includes('the brush opacity cannot be restored'));
});

test('a binding path and mode install a new {Binding}; OneWay cannot write its source', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({ type: 'capabilities', canEdit: true, canPick: true, canHighlight: true } as ExtensionToWebviewMessage);
    const text = {
        ...AUTHORED_PROPS.props[0], valueSource: 'Binding',
        authored: '{Binding Vm.Title, Mode=OneWay}', authoredKind: 'binding',
    };
    h.send({ type: 'properties', properties: { ...AUTHORED_PROPS, props: [text] } } as unknown as ExtensionToWebviewMessage);
    h.expandAllProps();
    h.posted.length = 0;
    assert.strictEqual(h.dropValue('Kind of value for Text'), 'binding');
    assert.strictEqual(h.dropValue('Text binding mode'), 'OneWay', 'mode is parsed out of the authored markup');

    const write = [...h.doc.querySelectorAll('#props-viewport button')].find(b => b.textContent === 'OneWay: can\u2019t write') as HTMLButtonElement;
    assert.ok(write?.disabled, 'a OneWay binding has no source to write');

    const path = h.doc.querySelector('#props-viewport input[aria-label="Text binding path"]') as HTMLInputElement;
    assert.strictEqual(path.value, 'Vm.Title', 'path comes from authoredKey');
    path.value = 'Vm.Subtitle';
    h.pickDrop('Text binding mode', 'TwoWay');
    ([...h.doc.querySelectorAll('#props-viewport button')].find(b => b.textContent === 'Apply binding') as HTMLButtonElement).click();
    assert.deepStrictEqual(JSON.parse(JSON.stringify(h.posted.find(m => m.type === 'installBinding'))), {
        type: 'installBinding', handle: AUTHORED_PROPS.handle, name: 'Text', path: 'Vm.Subtitle', mode: 'TwoWay', firstEdit: true,
    });
    assert.ok(!h.posted.some(m => m.type === 'setProperty'), 'no markup string is written');
});

test('the EDITED note after Apply binding names the binding it replaced, even when its value was empty', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({ type: 'capabilities', canEdit: true, canPick: true, canHighlight: true } as ExtensionToWebviewMessage);
    const text = {
        ...AUTHORED_PROPS.props[0], value: '', valueSource: 'Binding', binding: '{Binding FilterTxt}',
        authored: '{Binding FilterTxt}', authoredKind: 'binding',
    };
    const props = (p: object) => ({ type: 'properties', properties: { ...AUTHORED_PROPS, props: [p] } } as unknown as ExtensionToWebviewMessage);
    h.send(props(text));
    h.expandAllProps();
    const path = h.doc.querySelector('#props-viewport input[aria-label="Text binding path"]') as HTMLInputElement;
    path.value = 'FilterText';
    ([...h.doc.querySelectorAll('#props-viewport button')].find(b => b.textContent === 'Apply binding') as HTMLButtonElement).click();
    h.send({ type: 'editApplied', handle: AUTHORED_PROPS.handle, name: 'Text', undoable: true } as ExtensionToWebviewMessage);
    h.send(props({ ...text, valueSource: 'DevTools', binding: '{Binding FilterText}' }));
    const shown = h.doc.getElementById('props-viewport')?.textContent ?? '';
    assert.ok(shown.includes('was {Binding FilterTxt}'), shown);
});

test('the binding mode picker shows each pick, and Apply uses the mode shown', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({ type: 'capabilities', canEdit: true, canPick: true, canHighlight: true } as ExtensionToWebviewMessage);
    const text = {
        ...AUTHORED_PROPS.props[0], valueSource: 'Binding',
        authored: '{Binding Vm.Title, Mode=OneWay}', authoredKind: 'binding',
    };
    h.send({ type: 'properties', properties: { ...AUTHORED_PROPS, props: [text] } } as unknown as ExtensionToWebviewMessage);
    h.expandAllProps();
    h.pickDrop('Text binding mode', 'TwoWay');
    assert.strictEqual(h.dropValue('Text binding mode'), 'TwoWay');
    assert.strictEqual(h.doc.querySelector('.pdrop-btn[aria-label="Text binding mode"] .pdrop-label')?.textContent, 'TwoWay');
    h.pickDrop('Text binding mode', 'OneWay');
    h.posted.length = 0;
    ([...h.doc.querySelectorAll('#props-viewport button')].find(b => b.textContent === 'Apply binding') as HTMLButtonElement).click();
    assert.strictEqual(h.posted.find(m => m.type === 'installBinding')?.mode, 'OneWay');
});

test('a page restored with Just my XAML off tells the host on ready', () => {
    const h = loadPanel({ authored: false });
    assert.strictEqual(h.doc.getElementById('btn-jmx')?.getAttribute('aria-pressed'), 'false');
    assert.deepStrictEqual(JSON.parse(JSON.stringify(h.posted.find(m => m.type === 'ready'))), { type: 'ready', authored: false });
});

test('filtering reads every element\u2019s text in a big tree, a batch at a time', async () => {
    const h = loadPanel();
    const kids = Array.from({ length: 700 }, (_, i) => ({ handle: 'n' + i, type: 'TextBlock', name: '', childCount: 0, children: [] }));
    await h.sendAndFlush({ type: 'tree', tree: { authored: true, nodes: [
        { handle: 'root', type: 'Grid', name: '', childCount: kids.length, children: kids },
    ] } } as unknown as ExtensionToWebviewMessage);
    const filter = h.doc.getElementById('filter') as HTMLInputElement;
    filter.value = 'needle';
    filter.dispatchEvent(new h.dom.window.Event('input', { bubbles: true }));
    await new Promise(resolve => setTimeout(resolve, 250));
    h.send({ type: 'refreshCaptions' } as ExtensionToWebviewMessage);
    const asked = new Set(h.posted.filter(m => m.type === 'requestPreviews').flatMap(m => m.handles as string[]));
    assert.strictEqual(asked.size, kids.length + 1);
});

test('a TwoWay binding writes a test value to its source, with the old value shown instead of a Restore', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({ type: 'capabilities', canEdit: true, canPick: true, canHighlight: true } as ExtensionToWebviewMessage);
    const text = {
        name: 'Text', value: 'Hello', valueType: 'System.String', editKind: 'text', writeType: 'String', valueSource: 'Binding',
        binding: '{Binding Editable, Mode=TwoWay}', authored: '{Binding Editable, Mode=TwoWay}', authoredKind: 'binding',
    };
    h.send({ type: 'properties', properties: { ...LIVE_PROPS, props: [text] } } as unknown as ExtensionToWebviewMessage);
    h.expandAllProps();
    const value = h.doc.querySelector('#props-viewport input[aria-label="Text test value"]') as HTMLInputElement;
    assert.strictEqual(value.value, 'Hello');
    value.focus();
    value.value = 'Test';
    // The poll re-renders the card while the user types; the draft must survive it.
    h.send({ type: 'properties', properties: { ...LIVE_PROPS, props: [text] } } as unknown as ExtensionToWebviewMessage);
    assert.strictEqual((h.doc.querySelector('#props-viewport input[aria-label="Text test value"]') as HTMLInputElement).value, 'Test');
    ([...h.doc.querySelectorAll('#props-viewport button')].find(b => b.textContent === 'Write to source') as HTMLButtonElement).click();
    assert.deepStrictEqual(JSON.parse(JSON.stringify(h.posted.find(m => m.type === 'writeSource'))), {
        type: 'writeSource', handle: LIVE_PROPS.handle, name: 'Text', value: 'Test',
    });

    h.send({ type: 'sourceWritten', handle: LIVE_PROPS.handle, name: 'Text', target: 'EditViewModel.Editable', before: 'Hello' } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: { ...LIVE_PROPS, props: [{ ...text, value: 'Test' }] } } as unknown as ExtensionToWebviewMessage);
    const card = h.doc.querySelector('#props-viewport .pexpand');
    assert.ok((card?.textContent ?? '').includes('Wrote to EditViewModel.Editable. It was \u201CHello\u201D. There is no undo'), card?.textContent ?? '');
    assert.strictEqual(card?.querySelector('button[aria-label="Restore original value of Text"]'), null);
});

test('a binding install the app refuses keeps the path and shows why under it', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({ type: 'capabilities', canEdit: true, canPick: true, canHighlight: true } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: LIVE_PROPS } as ExtensionToWebviewMessage);
    h.expandAllProps();
    h.pickDrop('Kind of value for Opacity', 'binding');
    const path = h.doc.querySelector('#props-viewport input[aria-label="Opacity binding path"]') as HTMLInputElement;
    path.value = 'Account.Password';
    h.doc.querySelector<HTMLButtonElement>('#props-viewport button[aria-label="Apply binding to Opacity"]')!.click();
    assert.ok(h.posted.some(m => m.type === 'installBinding' && m.path === 'Account.Password'));

    const reason = 'Binding.install refused: the path reads a secret (Password).';
    h.send({ type: 'setPropertyFailed', handle: LIVE_PROPS.handle, name: 'Opacity' } as ExtensionToWebviewMessage);
    h.send({ type: 'bindingRefused', handle: LIVE_PROPS.handle, name: 'Opacity', path: 'Account.Password', message: reason } as ExtensionToWebviewMessage);
    const card = h.doc.querySelector('#props-viewport .prow[data-prop="Opacity"] .pexpand');
    assert.strictEqual((card?.querySelector('input[aria-label="Opacity binding path"]') as HTMLInputElement)?.value, 'Account.Password');
    assert.strictEqual(card?.querySelector('[role="alert"]')?.textContent, reason);
});

test('Switch to {Binding} on an x:Bind seeds the binding editor with its path', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({ type: 'capabilities', canEdit: true, canPick: true, canHighlight: true } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: { ...AUTHORED_PROPS, props: [AUTHORED_PROPS.props[0]] } } as unknown as ExtensionToWebviewMessage);
    h.expandAllProps();
    assert.strictEqual(h.dropValue('Kind of value for Text'), 'xbind');
    ([...h.doc.querySelectorAll('#props-viewport button')].find(b => b.textContent === 'Switch to {Binding}...') as HTMLButtonElement).click();
    assert.strictEqual(h.dropValue('Kind of value for Text'), 'binding');
    const path = h.doc.querySelector('#props-viewport input[aria-label="Text binding path"]') as HTMLInputElement;
    assert.strictEqual(path.value, 'Vm.Title');
    assert.ok((h.doc.getElementById('props-viewport')?.textContent ?? '').includes('starts at the DataContext'));
});

test('a live binding without authoredKey takes its path from the markup', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    const text = {
        name: 'Text', value: 'Hello', valueType: 'System.String', editKind: 'text', writeType: 'String', valueSource: 'Binding',
        binding: '{Binding Title, Mode=OneWay}', authored: '{Binding Title, Mode=OneWay}',
    };
    h.send({ type: 'properties', properties: { ...LIVE_PROPS, props: [text] } } as unknown as ExtensionToWebviewMessage);
    h.expandAllProps();
    const path = h.doc.querySelector('#props-viewport input[aria-label="Text binding path"]') as HTMLInputElement;
    assert.strictEqual(path.value, 'Title');
});

test('the resource key box suggests the engine key list once, in its order, and notes a partial list', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({ type: 'capabilities', canEdit: true, canPick: true, canHighlight: true } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: AUTHORED_PROPS } as unknown as ExtensionToWebviewMessage);
    h.posted.length = 0;
    h.expandAllProps();
    const asked = h.posted.filter(m => m.type === 'listResourceKeys');
    assert.deepStrictEqual(JSON.parse(JSON.stringify(asked)), [{ type: 'listResourceKeys', handle: AUTHORED_PROPS.handle, name: 'Background' }]);
    const options = () => [...h.doc.querySelectorAll('#props-viewport datalist option')].map(o => (o as HTMLOptionElement).value);
    assert.deepStrictEqual(options(), ['ProbeBrush'], 'keys seen on the element stand in until the engine answers');

    h.send({ type: 'resourceKeys', handle: AUTHORED_PROPS.handle, name: 'Background', keys: ['PanelDangerBrush', 'AppBrandBrush'], partial: true } as ExtensionToWebviewMessage);
    assert.deepStrictEqual(options(), ['PanelDangerBrush', 'AppBrandBrush']);
    assert.ok((h.doc.getElementById('props-viewport')?.textContent ?? '').includes('may be missing keys'));
    assert.strictEqual(h.posted.filter(m => m.type === 'listResourceKeys').length, 1, 'a re-render does not ask again');
});

test('the resource key box lists at most 100 of a framework-sized key list, narrowed by what is typed', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({ type: 'capabilities', canEdit: true, canPick: true, canHighlight: true } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: AUTHORED_PROPS } as unknown as ExtensionToWebviewMessage);
    h.expandAllProps();
    const keys = Array.from({ length: 2000 }, (_, i) => `SystemKey${i}Brush`);
    h.send({ type: 'resourceKeys', handle: AUTHORED_PROPS.handle, name: 'Background', keys, partial: false } as ExtensionToWebviewMessage);
    const options = () => [...h.doc.querySelectorAll('#props-viewport datalist option')].map(o => (o as HTMLOptionElement).value);
    assert.strictEqual(options().length, 100);
    assert.strictEqual(options()[0], 'SystemKey0Brush', 'in the engine order');

    const box = h.doc.querySelector('#props-viewport input[aria-label="Background resource key"]') as HTMLInputElement;
    box.value = 'key1999';
    box.dispatchEvent(new h.dom.window.Event('input'));
    assert.deepStrictEqual(options(), ['SystemKey1999Brush'], 'a key past the first page is found by typing');
});

test('a typed binding path is checked once typing stops, and an unresolved one warns without blocking Apply', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({ type: 'capabilities', canEdit: true, canPick: true, canHighlight: true } as ExtensionToWebviewMessage);
    const text = { ...AUTHORED_PROPS.props[0], valueSource: 'Binding', authored: '{Binding Vm.Title, Mode=OneWay}', authoredKind: 'binding' };
    h.send({ type: 'properties', properties: { ...AUTHORED_PROPS, props: [text] } } as unknown as ExtensionToWebviewMessage);
    h.expandAllProps();
    h.posted.length = 0;
    const box = () => h.doc.querySelector('#props-viewport input[aria-label="Text binding path"]') as HTMLInputElement;
    box().focus();
    for (const typed of ['N', 'No', 'NoSuchProp']) {
        box().value = typed;
        box().dispatchEvent(new h.dom.window.Event('input', { bubbles: true }));
    }
    assert.ok(!h.posted.some(m => m.type === 'checkBindingPath'), 'nothing is checked while typing');
    await new Promise(resolve => setTimeout(resolve, 500));
    const checks = h.posted.filter(m => m.type === 'checkBindingPath');
    assert.deepStrictEqual(checks.map(m => m.path), ['NoSuchProp'], 'only the settled path is checked');

    h.send({ type: 'bindingPathVerdict', handle: AUTHORED_PROPS.handle, name: 'Text', path: 'No', resolves: true, verdict: 'stale' } as ExtensionToWebviewMessage);
    assert.ok(!(h.doc.getElementById('props-viewport')?.textContent ?? '').includes('stale'), 'an answer for an older path is ignored');
    h.send({ type: 'bindingPathVerdict', handle: AUTHORED_PROPS.handle, name: 'Text', path: 'NoSuchProp', resolves: false, verdict: 'No NoSuchProp on Vm.' } as ExtensionToWebviewMessage);
    const status = h.doc.querySelector('#props-viewport .ppath-verdict');
    assert.strictEqual(status?.textContent, 'No NoSuchProp on Vm.');
    assert.ok(status?.classList.contains('bad'));
    const apply = [...h.doc.querySelectorAll('#props-viewport button')].find(b => b.getAttribute('aria-label') === 'Apply binding to Text') as HTMLButtonElement;
    assert.strictEqual(apply.textContent, 'Apply anyway');
    apply.click();
    assert.strictEqual(h.posted.find(m => m.type === 'installBinding')?.path, 'NoSuchProp');
});

test('a path copied from x:Bind is checked at once and, if it fails, says x:Bind starts at the page', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({ type: 'capabilities', canEdit: true, canPick: true, canHighlight: true } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: { ...AUTHORED_PROPS, props: [AUTHORED_PROPS.props[0]] } } as unknown as ExtensionToWebviewMessage);
    h.expandAllProps();
    h.posted.length = 0;
    ([...h.doc.querySelectorAll('#props-viewport button')].find(b => b.textContent === 'Switch to {Binding}...') as HTMLButtonElement).click();
    assert.deepStrictEqual(h.posted.filter(m => m.type === 'checkBindingPath').map(m => m.path), ['Vm.Title']);
    h.send({ type: 'bindingPathVerdict', handle: AUTHORED_PROPS.handle, name: 'Text', path: 'Vm.Title', resolves: false, verdict: 'No Vm on Page.' } as ExtensionToWebviewMessage);
    assert.ok((h.doc.querySelector('#props-viewport .ppath-verdict')?.textContent ?? '').includes('copied from x:Bind, which starts at the page'));
});

test('the References section lists links to and from the element, and is absent when there are none', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    const section = () => h.doc.querySelector('#props-header [aria-label="References"]');

    h.send({ type: 'properties', properties: { ...LIVE_PROPS, references: { handle: LIVE_PROPS.handle, edges: [] } } } as unknown as ExtensionToWebviewMessage);
    assert.strictEqual(section(), null);

    h.send({ type: 'properties', properties: { ...LIVE_PROPS, references: { handle: LIVE_PROPS.handle, incomingTruncated: true, edges: [
        { kind: 'LabeledBy', direction: 'out', handle: '7', element: 'TextBlock #NameLabel', cycle: false },
        { kind: 'XYFocusDown', direction: 'in', handle: '8', element: 'Button #Save', cycle: true },
        { kind: 'XYFocusRight', direction: 'out', element: 'Button', cycle: false, pending: true },
    ] } } } as unknown as ExtensionToWebviewMessage);
    const lines = [...(section()?.querySelectorAll('[role="listitem"]') ?? [])].map(line => line.textContent);
    assert.deepStrictEqual(lines, [
        'LabeledBy \u2192 TextBlock #NameLabel',
        'Button #Save \u2192 this (XYFocusDown)  \u21BA cycle',
        'XYFocusRight \u2192 Button (not shown)',
    ]);
    assert.ok((section()?.textContent ?? '').includes('Only part of the tree was searched'));
});

test('an unbound property offers the binding and resource kinds', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: LIVE_PROPS } as ExtensionToWebviewMessage);
    h.expandAllProps();
    const options = [...(h.drop('Kind of value for Opacity')?.querySelectorAll('[data-value]') ?? [])]
        .map(o => (o as HTMLElement).dataset.value);
    assert.ok(options.includes('binding') && options.includes('staticResource'), options.join(','));
    // Like the window, a literal editor is captioned by its shape: Opacity is a number.
    const card = h.doc.querySelector('.prow[data-prop="Opacity"] .pexpand')!;
    assert.deepStrictEqual([...card.querySelectorAll('.pcap')].map(c => c.textContent).slice(0, 2), ['KIND', 'NUMBER']);
});

/**
 * A deliberate mix of the four cases the native window's curation predicate
 * distinguishes: core, set-here, style-supplied, and plain defaults.
 */
const CURATION_PROPS = {
    handle: '234881525',
    canEdit: true,
    props: [
        { name: 'Width', value: '120', valueType: 'Windows.Foundation.Double', valueSource: 'Local', editKind: 'number', writeType: 'Double' },
        { name: 'Opacity', value: '0.5', valueType: 'Windows.Foundation.Double', valueSource: 'Default', editKind: 'number', writeType: 'Double' },
        { name: 'Grid.Row', value: '2', valueType: 'Windows.Foundation.Int32', valueSource: 'Local', editKind: 'number', writeType: 'Int32' },
        { name: 'CornerRadius', value: '0,0,0,0', valueType: 'Microsoft.UI.Xaml.CornerRadius', valueSource: 'Default', editKind: 'text', writeType: 'CornerRadius' },
        { name: 'IsTabStop', value: 'True', valueType: 'Windows.Foundation.Boolean', valueSource: 'Style', editKind: 'bool', writeType: 'Boolean' },
        { name: 'AutomationProperties.AccessibilityView', value: 'Content', valueType: 'Microsoft.UI.Xaml.Automation.Peers.AccessibilityView', valueSource: 'Default', editKind: 'enum', writeType: 'AccessibilityView', enumValues: ['Raw', 'Control', 'Content'] },
    ],
};

function curated(h: ReturnType<typeof loadPanel>): string[] {
    return Array.from(h.doc.querySelectorAll('#props-viewport [data-prop]'))
        .map((el) => el.getAttribute('data-prop') ?? '');
}

function groupTitles(h: ReturnType<typeof loadPanel>): string[] {
    return Array.from(h.doc.querySelectorAll('#props-viewport .pgroup'))
        .map((el) => (el.querySelector('span:nth-child(1)')?.textContent ?? '').trim());
}

test('the default view shows the curated subset, not every property', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: CURATION_PROPS } as unknown as ExtensionToWebviewMessage);

    const shown = curated(h);
    // Core properties survive even on their default value, and anything set
    // locally survives even when it is not core.
    assert.ok(shown.includes('Width'), 'a locally set core property should show');
    assert.ok(shown.includes('Opacity'), 'a core property shows even at its default');
    assert.ok(shown.includes('Grid.Row'), 'a locally set non-core property should show');
    // A plain default that nobody is core or set is noise.
    assert.ok(!shown.includes('CornerRadius'), 'an untouched non-core default should be hidden');
    assert.ok(!shown.includes('IsTabStop'), 'a style-supplied non-core value should be hidden');
    assert.ok(
        !shown.includes('AutomationProperties.AccessibilityView'),
        'attached automation defaults are exactly the noise the user complained about',
    );
});

test('show all reveals the rest and offers the way back', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: CURATION_PROPS } as unknown as ExtensionToWebviewMessage);

    const link = h.doc.querySelector('#props-viewport .plink') as HTMLElement;
    assert.strictEqual(link.textContent, 'Show all 6 properties');

    link.dispatchEvent(new h.dom.window.MouseEvent('click', { bubbles: true }));
    const shown = curated(h);
    assert.ok(shown.includes('CornerRadius'), 'show-all must include the hidden defaults');
    assert.ok(shown.includes('IsTabStop'), 'show-all must include style-supplied values');
    assert.strictEqual(
        (h.doc.querySelector('#props-viewport .plink') as HTMLElement).textContent,
        'Show common properties only',
    );
});

test('automation noise is parked in its own group, not collapsed away', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: CURATION_PROPS } as unknown as ExtensionToWebviewMessage);
    (h.doc.querySelector('#props-viewport .plink') as HTMLElement)
        .dispatchEvent(new h.dom.window.MouseEvent('click', { bubbles: true }));

    const other = Array.from(h.doc.querySelectorAll('#props-viewport .pgroup'))
        .find((el) => (el.textContent ?? '').includes('Other')) as HTMLElement;
    assert.ok(other, 'expected an Other group');
    // Categories are labels now: no caret, no expanded state, nothing to click.
    assert.strictEqual(other.tagName, 'DIV', 'the heading is not a button');
    assert.strictEqual(other.getAttribute('aria-expanded'), null, 'headings do not toggle');
    assert.strictEqual(h.doc.querySelector('.pgroup-caret'), null, 'no category carets remain');
    assert.ok(
        curated(h).includes('AutomationProperties.AccessibilityView'),
        'every category renders its rows',
    );
});

test('rows are grouped by role, core first then alphabetical', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: CURATION_PROPS } as unknown as ExtensionToWebviewMessage);

    assert.deepStrictEqual(groupTitles(h), ['Layout', 'Appearance']);
    // Width is core so it sorts ahead of Grid.Row despite the alphabet.
    assert.deepStrictEqual(curated(h), ['Width', 'Grid.Row', 'Opacity']);
});

test('the Set view lists only what the element or its style actually supplies', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: CURATION_PROPS } as unknown as ExtensionToWebviewMessage);

    (h.doc.getElementById('pview-set') as HTMLElement)
        .dispatchEvent(new h.dom.window.MouseEvent('click', { bubbles: true }));

    assert.deepStrictEqual(groupTitles(h), ['Authored on this element', 'From a style']);
    const shown = curated(h);
    assert.ok(shown.includes('Width') && shown.includes('Grid.Row'), 'locally set values are authored here');
    assert.ok(shown.includes('IsTabStop'), 'the style contribution is the point of this view');
    assert.ok(!shown.includes('Opacity'), 'an untouched default is not set anywhere');
    assert.ok(!shown.includes('CornerRadius'), 'an untouched default is not set anywhere');
});

test('the property filter matches the name and the value', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: CURATION_PROPS } as unknown as ExtensionToWebviewMessage);

    const filter = h.doc.getElementById('prop-filter') as HTMLInputElement;
    filter.value = 'grid';
    filter.dispatchEvent(new h.dom.window.Event('input', { bubbles: true }));
    await new Promise((r) => setTimeout(r, 220));
    assert.deepStrictEqual(curated(h), ['Grid.Row'], 'filtering by name');

    // The filter also reaches values, so searching for a colour or a number
    // finds the property holding it without knowing its name.
    filter.value = '0.5';
    filter.dispatchEvent(new h.dom.window.Event('input', { bubbles: true }));
    await new Promise((r) => setTimeout(r, 220));
    assert.deepStrictEqual(curated(h), ['Opacity'], 'filtering by value');

    filter.value = 'nothingmatchesthis';
    filter.dispatchEvent(new h.dom.window.Event('input', { bubbles: true }));
    await new Promise((r) => setTimeout(r, 220));
    assert.ok(
        (h.doc.getElementById('props-viewport')?.textContent ?? '').includes('No property of this element matches'),
        'an empty filter result needs an explanation, not a blank pane',
    );
});

/**
 * The colour swatch is still an `input[type="color"]`, but its popup is ours: the Windows native popup
 * ignores the theme and renders light in a dark panel. These guard the suppression and the replacement.
 */
async function openColorPicker(): Promise<{ h: Harness; swatch: HTMLInputElement }> {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({ type: 'capabilities', canEdit: true, canPick: true, canHighlight: true } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: AUTHORED_PROPS } as ExtensionToWebviewMessage);
    h.revealAllProps();
    h.expandAllProps();
    // The brush comes from a resource, so colour is a deliberate KIND choice.
    h.pickDrop('Kind of value for Background', 'literal');
    [...h.doc.querySelectorAll<HTMLButtonElement>('.prow[data-prop="Background"] .pstaged button')]
        .find(b => b.textContent === 'Apply')!.click();
    const swatch = h.doc.querySelector('#props-viewport .pswatch') as HTMLInputElement;
    assert.ok(swatch, 'the colour property should render a swatch');

    const down = new h.dom.window.MouseEvent('mousedown', { bubbles: true, cancelable: true });
    swatch.dispatchEvent(down);
    assert.ok(down.defaultPrevented, 'the native OS colour dialog must be suppressed');
    return { h, swatch };
}

test('the colour swatch opens the themed picker instead of the OS dialog', async () => {
    const { h } = await openColorPicker();
    const pop = h.doc.querySelector('.wcp-pop');
    assert.ok(pop, 'a themed popup should replace the suppressed native one');
    assert.ok(pop?.querySelector('.wcp-sv'), 'saturation/value area');
    assert.ok(pop?.querySelector('.wcp-hue'), 'hue slider');
    assert.ok(pop?.querySelector('.wcp-hex'), 'hex field');
    assert.strictEqual(
        pop?.querySelectorAll('.wcp-preset').length,
        10,
        'the OS dialog offered basic colours, so the replacement needs presets too',
    );
});

test('the picker seeds itself from the colour the property already has', async () => {
    const { h } = await openColorPicker();
    const hex = h.doc.querySelector('.wcp-hex') as HTMLInputElement;
    // AUTHORED_PROPS Background is #FF3FBF6F; the alpha is dropped for the picker.
    assert.strictEqual(hex.value.toLowerCase(), '#3fbf6f');
});

test('picking a colour previews live and commits once, on Done', async () => {
    const { h, swatch } = await openColorPicker();
    const edits = () => h.posted.filter((m) => m.type === 'setProperty');
    const before = edits().length;

    const preset = h.doc.querySelectorAll<HTMLElement>('.wcp-preset')[7];
    preset.click();

    assert.strictEqual(swatch.value.toLowerCase(), '#0078d4', 'the swatch follows the picker');
    const text = h.doc.querySelector('#props-viewport .pcolor .pfield') as HTMLInputElement;
    assert.strictEqual(
        text.value.toLowerCase(),
        '#0078d4',
        'the text field mirrors the swatch while picking, as it did natively',
    );
    assert.strictEqual(edits().length, before, 'dragging must not spam the engine with writes');

    (h.doc.querySelector('.wcp-done') as HTMLElement).click();

    assert.strictEqual(h.doc.querySelector('.wcp-pop'), null, 'Done closes the popup');
    const written = edits();
    assert.strictEqual(written.length, before + 1, 'exactly one write lands');
    assert.strictEqual(written[written.length - 1].name, 'Background');
    assert.strictEqual(String(written[written.length - 1].value).toLowerCase(), '#0078d4');
});

test('the picker area and hue are keyboard sliders, and the swatch names its full value', async () => {
    const { h, swatch } = await openColorPicker();
    assert.match(swatch.getAttribute('aria-label') ?? '', /^Background color #FF3FBF6F$/i);
    const hue = h.doc.querySelector('.wcp-hue') as HTMLElement;
    const area = h.doc.querySelector('.wcp-sv') as HTMLElement;
    assert.equal(hue.getAttribute('role'), 'slider');
    assert.equal(area.getAttribute('role'), 'slider');
    const before = swatch.value;
    hue.dispatchEvent(new h.dom.window.KeyboardEvent('keydown', { key: 'ArrowRight', shiftKey: true, bubbles: true }));
    assert.notEqual(swatch.value, before, 'the hue moved');
    area.dispatchEvent(new h.dom.window.KeyboardEvent('keydown', { key: 'ArrowDown', bubbles: true }));
    assert.match(area.getAttribute('aria-valuetext') ?? '', /^saturation \d+%, brightness \d+%$/);
});

test('Cancel restores the original colour and writes nothing', async () => {
    const { h, swatch } = await openColorPicker();
    const before = h.posted.filter((m) => m.type === 'setProperty').length;
    const original = swatch.value;
    h.doc.querySelectorAll<HTMLElement>('.wcp-preset')[3].click();
    (h.doc.querySelector('.wcp-cancel') as HTMLElement).click();
    assert.strictEqual(h.doc.querySelector('.wcp-pop'), null);
    assert.strictEqual(swatch.value, original);
    assert.strictEqual(h.posted.filter((m) => m.type === 'setProperty').length, before);
});

test('Escape restores the original colour and writes nothing', async () => {
    const { h, swatch } = await openColorPicker();
    const before = h.posted.filter((m) => m.type === 'setProperty').length;

    h.doc.querySelectorAll<HTMLElement>('.wcp-preset')[3].click();
    assert.notStrictEqual(swatch.value.toLowerCase(), '#3fbf6f', 'preview applied');

    h.doc.dispatchEvent(new h.dom.window.KeyboardEvent('keydown', {
        key: 'Escape', bubbles: true, cancelable: true,
    }));

    assert.strictEqual(h.doc.querySelector('.wcp-pop'), null, 'Escape closes the popup');
    assert.strictEqual(
        swatch.value.toLowerCase(),
        '#3fbf6f',
        'cancelling has to undo the live preview, like the native dialog did',
    );
    assert.strictEqual(
        h.posted.filter((m) => m.type === 'setProperty').length,
        before,
        'a cancelled pick must not reach the engine',
    );
    assert.equal(h.doc.querySelector<HTMLInputElement>('.pcolor .pfield')?.value, '#FF3FBF6F');
});

test('opening and closing a picker without editing does not write its RGB fallback', async t => {
    const { h } = await openColorPicker();
    t.after(() => h.dom.window.close());
    const before = h.posted.filter(m => m.type === 'setProperty').length;
    (h.doc.querySelector('.wcp-done') as HTMLButtonElement).click();
    assert.equal(h.posted.filter(m => m.type === 'setProperty').length, before);
});

test('typing a hex into the picker drives the swatch', async () => {
    const { h, swatch } = await openColorPicker();
    const hex = h.doc.querySelector('.wcp-hex') as HTMLInputElement;
    hex.value = '#ff8c00';
    hex.dispatchEvent(new h.dom.window.Event('input', { bubbles: true }));
    assert.strictEqual(swatch.value.toLowerCase(), '#ff8c00');

    // Partial input while the user is still typing must not throw or reset.
    hex.value = '#ff8';
    hex.dispatchEvent(new h.dom.window.Event('input', { bubbles: true }));
    assert.strictEqual(swatch.value.toLowerCase(), '#ffff88');
});

test('Cancel discards staged text after blur without replacing the binding', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    h.send({ type: 'properties', properties: AUTHORED_PROPS });
    h.expandAllProps();
    h.pickDrop('Kind of value for Text', 'literal');
    const input = h.doc.querySelector<HTMLInputElement>('input[aria-label="Text"]')!;
    input.focus();
    input.value = 'do not write';
    input.dispatchEvent(new h.dom.window.Event('input'));
    const cancel = [...h.doc.querySelectorAll<HTMLButtonElement>('.pstaged button')].find(b => b.textContent === 'Cancel')!;
    cancel.focus();
    cancel.click();
    assert.ok(!h.posted.some(m => m.type === 'setProperty'));
    assert.equal(h.dropValue('Kind of value for Text'), 'xbind');
    assert.ok(!h.doc.querySelector('.pstaged'));
});

test('same-element refresh preserves all compound fields and the active field', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    const properties = {
        ...LIVE_PROPS, props: [
            { name: 'Margin', value: '1,2,3,4', valueType: 'Thickness', editKind: 'fields', writeType: 'Thickness', valueSource: 'Local' },
            { name: 'Text', value: 'tick 1', valueType: 'String', editKind: 'text', writeType: 'String' },
        ],
    };
    h.send({ type: 'properties', properties });
    h.expandAllProps();
    const fields = [...h.doc.querySelectorAll<HTMLInputElement>('.pfields input')];
    fields[0].value = '77';
    fields[0].dispatchEvent(new h.dom.window.Event('input'));
    fields[1].focus();
    fields[1].value = '88';
    fields[1].dispatchEvent(new h.dom.window.Event('input'));
    h.send({ type: 'properties', properties: { ...properties, props: [properties.props[0], { ...properties.props[1], value: 'tick 2' }] } });
    const refreshed = [...h.doc.querySelectorAll<HTMLInputElement>('.pfields input')];
    assert.deepEqual(refreshed.map(f => f.value), ['77', '88', '3', '4']);
    assert.equal(h.doc.activeElement, refreshed[1]);
    assert.ok(!h.posted.some(m => m.type === 'setProperty'));
    refreshed[1].dispatchEvent(new h.dom.window.KeyboardEvent('keydown', { key: 'Enter' }));
    assert.equal(h.posted.filter(m => m.type === 'setProperty').at(-1)?.value, '77,88,3,4');
});

test('a once-a-second refresh of a live element keeps focus in the pane and leaves the count alone', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE });
    const tick = (time: string) => h.send({ type: 'properties', properties: { ...LIVE_PROPS, props: [
        LIVE_PROPS.props[0],
        { name: 'Text', value: time, valueType: 'System.String', editKind: 'text', writeType: 'String', valueSource: 'Local' },
    ] } } as unknown as ExtensionToWebviewMessage);
    tick('13:59:17');
    const count = h.doc.getElementById('prop-count')!;
    const changes: MutationRecord[] = [];
    new h.dom.window.MutationObserver(records => { changes.push(...records); })
        .observe(count, { childList: true, characterData: true, subtree: true });
    const comment = h.doc.querySelector('#props-header button[aria-label="Add comment"]') as HTMLElement;
    const opacity = h.doc.querySelector('#props-viewport .prow[data-prop="Opacity"] .pvalue') as HTMLElement;
    for (const [focused, time] of [[comment, '13:59:18'], [opacity, '13:59:19']] as const) {
        focused.focus();
        tick(time);
        assert.equal(h.doc.activeElement, focused, 'an unchanged control keeps focus');
    }
    (h.doc.querySelector('#props-viewport .prow[data-prop="Text"] .pvalue') as HTMLElement).focus();
    tick('13:59:20');
    assert.equal(h.doc.activeElement, h.doc.querySelector('#props-viewport .prow[data-prop="Text"] .pvalue'),
        'focus follows the row whose value changed');
    await h.flush();
    assert.equal(changes.length, 0, 'the live region is not rewritten');
});

test('color text and an open picker survive unrelated property refreshes', async t => {
    const { h } = await openColorPicker();
    t.after(() => h.dom.window.close());
    const popup = h.doc.querySelector('.wcp-pop')!;
    h.send({ type: 'properties', properties: AUTHORED_PROPS });
    assert.ok(popup.isConnected);
    h.doc.dispatchEvent(new h.dom.window.KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
    h.pickDrop('Kind of value for Background', 'literal');
    const text = h.doc.querySelector<HTMLInputElement>('.pcolor .pfield')!;
    text.focus();
    text.value = '#123456';
    text.dispatchEvent(new h.dom.window.Event('input'));
    h.send({ type: 'properties', properties: AUTHORED_PROPS });
    const after = h.doc.querySelector<HTMLInputElement>('.pcolor .pfield')!;
    assert.equal(after.value, '#123456');
    assert.equal(h.doc.activeElement, after);
});

test('binding and resource replies from another element cannot populate the selected property', t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    const props = { ...AUTHORED_PROPS, handle: 'B', props: AUTHORED_PROPS.props.map(p => ({ ...p, valueSource: 'DevTools' })) };
    h.send({ type: 'properties', properties: props });
    h.expandAllProps();
    h.send({ type: 'bindingRestoreConfirm', handle: 'A', name: 'Text', scope: 'WrongPage' });
    h.send({ type: 'binding', handle: 'A', name: 'Text', binding: { source: 'WrongSource' } });
    h.send({ type: 'resource', handle: 'A', name: 'Background', resource: { key: 'WrongResource' } });
    assert.doesNotMatch(h.doc.getElementById('props-viewport')!.textContent!, /WrongPage|WrongSource|WrongResource|Restore binding \(confirm\)/);
    h.send({ type: 'bindingRestoreConfirm', handle: 'B', name: 'Text', scope: 'RightPage' });
    assert.match(h.doc.getElementById('props-viewport')!.textContent!, /RightPage/);
});

test('returning to a binding or resource KIND cancels the literal stage', t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    h.send({ type: 'properties', properties: AUTHORED_PROPS });
    h.expandAllProps();
    for (const [name, literal, original] of [['Background', 'literal', 'staticResource']]) {
        h.pickDrop('Kind of value for ' + name, literal);
        assert.ok(h.doc.querySelector('.prow[data-prop="' + name + '"] .pstaged'));
        h.pickDrop('Kind of value for ' + name, original);
        assert.ok(!h.doc.querySelector('.prow[data-prop="' + name + '"] .pstaged'));
    }
    assert.ok(!h.posted.some(m => m.type === 'setProperty'));
});

test('closing a picker flushes a changed property payload even without a prior text draft', async t => {
    const { h } = await openColorPicker();
    t.after(() => h.dom.window.close());
    h.send({ type: 'properties', properties: {
        ...AUTHORED_PROPS, props: [
            { ...AUTHORED_PROPS.props[0], value: 'changed while picking' },
            { ...AUTHORED_PROPS.props[1], valueSource: 'DevTools' },
        ],
    } });
    assert.notEqual(h.doc.querySelector('.prow[data-prop="Text"] .pvalue')?.textContent, 'changed while picking');
    h.doc.dispatchEvent(new h.dom.window.KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
    await h.flush();
    assert.equal(h.doc.querySelector('.prow[data-prop="Text"] .pvalue')?.textContent, 'changed while picking');
});

test('comment markup is displayed literally and cannot create executable elements', t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    const text = '<svg onload="globalThis.__winappSecurityProbe=1"></svg>';
    h.send({ type: 'comments', comments: [{ id: 'probe', text, status: 'open' }] });
    assert.ok(h.doc.getElementById('comments-host')?.textContent?.includes(text));
    assert.equal(h.doc.querySelector('#comments-host svg'), null);
    assert.equal(Reflect.get(h.dom.window, '__winappSecurityProbe'), undefined);
});

test('arrow keys move the selection at once but load properties only after a pause', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: { ...LIVE_TREE, nodes: LIVE_TREE.nodes } } as ExtensionToWebviewMessage);
    h.send({ type: 'selectHandle', handle: '117441013' });
    const viewport = h.doc.getElementById('tree-viewport') as HTMLElement;
    h.posted.length = 0;
    const key = (k: string) => viewport.dispatchEvent(new h.dom.window.KeyboardEvent('keydown', { key: k, bubbles: true }));
    key('ArrowDown');
    key('ArrowDown');
    await new Promise(resolve => setTimeout(resolve, 20));
    assert.ok(!h.posted.some(m => m.type === 'selectNode'), 'no reload per arrow press');
    await new Promise(resolve => setTimeout(resolve, 320));
    const selects = h.posted.filter(m => m.type === 'selectNode');
    assert.equal(selects.length, 1, 'one load for where the user stopped');
    assert.equal(selects[0].handle, '150995445');
    h.posted.length = 0;
    key('Enter');
    assert.ok(h.posted.some(m => m.type === 'selectNode'), 'Enter selects immediately');
});

test('a filter keeps the selected row visible and re-reads captions for every loaded row', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    await h.sendAndFlush({ type: 'selectHandle', handle: '134218229' });
    h.posted.length = 0;
    const filter = h.doc.getElementById('filter') as HTMLInputElement;
    filter.value = 'zzzz';
    filter.dispatchEvent(new h.dom.window.Event('input'));
    await new Promise(resolve => setTimeout(resolve, 200));
    await new Promise<void>(resolve => h.dom.window.requestAnimationFrame(() => setTimeout(resolve, 0)));
    assert.ok(h.doc.querySelector('[data-handle="134218229"]'), 'the selected row survives a non-matching filter');
    const asked = h.posted.filter(m => m.type === 'requestPreviews').flatMap(m => m.handles as string[]);
    assert.ok(asked.includes('234881525'), 'off-screen and unmatched rows are re-read so new text can match');
});

test('captions are re-read when the host asks, so live text does not go stale', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.posted.length = 0;
    h.send({ type: 'refreshCaptions' });
    assert.ok(h.posted.some(m => m.type === 'requestPreviews' && (m.handles as string[]).includes('117441013')));
});

test('a tree notice explains a raw-tree fallback and clears on the next normal tree', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    const notice = h.doc.getElementById('tree-notice') as HTMLElement;
    await h.sendAndFlush({ type: 'tree', tree: { ...LIVE_TREE, notice: 'No XAML source information.' } } as ExtensionToWebviewMessage);
    assert.equal(notice.textContent, 'No XAML source information.');
    assert.ok(!notice.classList.contains('hidden'));
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    assert.ok(notice.classList.contains('hidden'));
});

test('expanding a property header from the keyboard keeps focus on that header', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: LIVE_PROPS } as ExtensionToWebviewMessage);
    const value = () => h.doc.querySelector('#props-viewport [data-prop="Opacity"] .pvalue') as HTMLElement;
    value().focus();
    value().click();
    assert.equal(h.doc.activeElement, value(), 'focus returns to the rebuilt header');
    assert.equal(value().getAttribute('aria-expanded'), 'true');
    value().click();
    assert.equal(h.doc.activeElement, value());
    assert.equal(value().getAttribute('aria-expanded'), 'false');
    assert.equal(h.doc.getElementById('props-pane')?.getAttribute('aria-label'), 'Properties');
});

test('Clear value that returns the app to its starting value drops the changed marker', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    const margin = (value: string, valueSource: string) => ({
        type: 'properties', properties: { ...LIVE_PROPS, props: [
            { name: 'Margin', value, valueType: 'Thickness', editKind: 'fields', writeType: 'Thickness', valueSource },
        ] },
    } as unknown as ExtensionToWebviewMessage);
    const marker = () => !h.doc.querySelector('#props-viewport [data-prop="Margin"] .pdot')?.classList.contains('hidden');
    h.send(margin('0,0,0,0', 'Default'));
    h.expandAllProps();
    const left = h.doc.querySelector('#props-viewport input[aria-label="Margin Left"]') as HTMLInputElement;
    left.value = '8';
    left.dispatchEvent(new h.dom.window.KeyboardEvent('keydown', { key: 'Enter', bubbles: true }));
    h.send(margin('8,0,0,0', 'DevTools'));
    assert.ok(marker(), 'a live edit is marked');
    (h.doc.querySelector('#props-viewport button[aria-label="Clear value of Margin"]') as HTMLElement).click();
    h.send(margin('8,0,0,0', 'DevTools'));
    assert.ok(marker(), 'a poll racing the clear keeps the marker');
    h.send(margin('0,0,0,0', 'Default'));
    assert.ok(!marker(), 'back on the starting value, the marker is gone');
});

test('a color property offers presets that write through the normal edit path', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: { ...LIVE_PROPS, props: [{
        name: 'Background', value: '#FF00AA00', valueType: 'Brush', editKind: 'color', writeType: 'SolidColorBrush', valueSource: 'Local',
    }] } } as unknown as ExtensionToWebviewMessage);
    h.expandAllProps();
    assert.ok(h.dropOptions('Kind of value for Background').length > 0);
    assert.ok((h.doc.querySelector('#props-viewport')?.textContent ?? '').indexOf('Colour') === -1);
    h.posted.length = 0;
    (h.doc.querySelector('button[aria-label="Set Background to Blue"]') as HTMLElement).click();
    assert.deepEqual(h.posted.find(m => m.type === 'setProperty'), {
        type: 'setProperty', handle: '234881525', name: 'Background', value: '#FF0078D4', writeType: 'SolidColorBrush',
    });
});

test('the comments view shows placement reasons and a store error instead of a stale list', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({ type: 'showComments' });
    h.send({ type: 'comments', comments: [{
        id: 'c1', text: 'Fix spacing', status: 'open', requiresConfirmation: true,
        diagnostic: 'No current source match. The source may be unavailable, or the element was renamed or removed.',
    }] });
    assert.match(h.doc.querySelector('.comment-diagnostic')?.textContent ?? '', /renamed or removed/);
    h.send({ type: 'comments', comments: [], storeError: 'UI comments store is corrupt (invalid JSON).' });
    assert.match(h.doc.querySelector('.comment-store-error')?.textContent ?? '', /corrupt/);
    assert.equal(h.doc.querySelectorAll('.comment').length, 0);
});

test('the list groups by file, marks off-screen comments as the window does, and clicking a row keeps Comments open', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({ type: 'showComments' });
    h.send({ type: 'comments', comments: [
        { id: 'on', text: 'Title bar', status: 'open', handle: '134218229', element: 'TitleBar #AppTitleBar', file: 'C:\\app\\MainWindow.xaml', line: 4 },
        { id: 'off', text: 'Go button', status: 'open', anchored: true, element: 'Button #GoButton', file: 'C:\\app\\SmokePage.xaml', line: 61 },
        { id: 'part', text: 'Template part', status: 'open', handle: 'not-loaded', element: 'Root', file: 'C:\\app\\MainWindow.xaml', line: 9 },
        { id: 'done', text: 'Fixed', status: 'resolved', element: 'Grid' },
    ] } as unknown as ExtensionToWebviewMessage);
    const host = h.doc.getElementById('comments-host')!;
    assert.deepEqual([...host.querySelectorAll('.comments-caption')].map(c => c.textContent), ['MainWindow.xaml', 'SmokePage.xaml', 'RESOLVED (1)']);
    assert.equal(host.querySelector('.comments-count')?.textContent, '3 open');
    const off = host.querySelector('[data-comment-id="off"][data-action="select"]') as HTMLElement;
    assert.equal(off.querySelector('.comment-absent')?.textContent, 'not on this screen');
    assert.ok(!off.querySelector('.comment-dot')?.classList.contains('live'));
    assert.ok(!host.textContent?.includes('needs confirmation'), 'an off-screen element is not a placement problem');
    assert.match(host.querySelector('.comments-offscreen')?.textContent ?? '', /^1 of these isn\u2019t on this screen/);
    assert.ok(host.querySelector('.comment.resolved'));

    h.posted.length = 0;
    off.click();
    assert.ok(!h.posted.some(m => m.type === 'selectNode' || m.type === 'revealElement'), 'an off-screen handle selects nothing');
    assert.match(h.doc.getElementById('status')?.textContent ?? '', /isn\u2019t on this screen right now/);

    (host.querySelector('[data-comment-id="on"][data-action="select"]') as HTMLElement).click();
    assert.ok(h.posted.some(m => m.type === 'selectNode' && m.handle === '134218229'));
    (host.querySelector('[data-comment-id="part"][data-action="select"]') as HTMLElement).click();
    assert.deepEqual(h.posted.find(m => m.type === 'revealElement'), { type: 'revealElement', handle: 'not-loaded', keepView: true });
    h.send({ type: 'selectHandle', handle: '134218229', keepView: true } as ExtensionToWebviewMessage);
    assert.equal(h.doc.getElementById('tab-comments')?.getAttribute('aria-selected'), 'true');

    h.send({ type: 'capabilities', canEdit: true, canPick: true, canHighlight: true } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: { ...LIVE_PROPS, handle: '134218229' } } as unknown as ExtensionToWebviewMessage);
    const show = [...h.doc.querySelectorAll('#props-header button')].find(b => b.textContent === 'Show in tree') as HTMLButtonElement;
    show.click();
    assert.equal(h.doc.getElementById('tab-tree')?.getAttribute('aria-selected'), 'true');
    assert.ok(![...h.doc.querySelectorAll('#props-header button')].some(b => b.textContent === 'Show in tree'), 'only while Comments is showing');
});

test('a live edit made outside the panel is still marked as changed', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: { ...LIVE_PROPS, props: [
        { name: 'Width', value: '300', valueType: 'Double', editKind: 'number', writeType: 'Double', valueSource: 'DevTools' },
    ] } } as unknown as ExtensionToWebviewMessage);
    const value = h.doc.querySelector('#props-viewport [data-prop="Width"] .pvalue') as HTMLElement;
    assert.match(value.getAttribute('aria-label') ?? '', /, changed$/);
    assert.ok(!h.doc.querySelector('#props-viewport [data-prop="Width"] .pdot')?.classList.contains('hidden'));
});

/** A Reactor app's tree and selection, shaped as the host posts them after annotating a live ReactorFixture answer. */
const REACTOR_TREE = {
    authored: true,
    reactor: true,
    nodes: [{ handle: '117440843', type: 'Microsoft.UI.Xaml.Controls.StackPanel', name: '', childCount: 2,
        reactor: { label: '<App>', site: 'App.cs:14' }, children: [
            { handle: '150995275', type: 'Microsoft.UI.Xaml.Controls.Border', name: '', childCount: 1,
                reactor: { label: '<Counter>', site: 'App.cs:16' }, children: [
                    { handle: '268435787', type: 'Microsoft.UI.Xaml.Controls.Button', name: '', childCount: 0, children: [],
                        reactor: { label: 'Button', name: 'incrementButton', site: 'App.cs:30' } },
                ] },
            { handle: '318767435', type: 'Microsoft.UI.Xaml.Controls.TextBlock', name: '', childCount: 0, children: [],
                reactor: { label: 'TextBlock', key: 't1', site: 'App.cs:51' } },
        ] }],
};

const REACTOR_PROPS = {
    handle: '268435787',
    canEdit: true,
    source: { file: 'C:\\repo\\App.cs', line: 30, column: 31, csharp: true,
        statement: 'var incrementButton = Button("+1", () => setCount(count + 1)).Width(120);' },
    props: [{
        name: 'Width', value: '120', valueType: 'Windows.Foundation.Double', valueSource: 'Local', editKind: 'number', writeType: 'Double',
        reactor: { origin: 'C#  \u00B7  .Width(120)  \u00B7  App.cs:30',
            warning: 'Width is set in C# (App.cs:30); Reactor reapplies its C# value when <Counter> re-renders with a changed value.' },
    }],
    reactor: { canEdit: true, component: {
        where: 'Rendered by <Counter> \u00B7 class component \u00B7 defined App.cs:27 (Counter.Render) \u00B7 declared App.cs:16',
        themes: [], propsHeading: 'Props (CounterProps)', props: ['Label = "Clicks"'], contexts: [],
        hooks: [
            { index: 0, label: '[0] count state int', value: '0', editText: '0', editable: true },
            { index: 1, label: '[1] password state string', value: '<redacted>', editable: false },
        ],
        handlers: [{ event: 'OnClick', line: 'OnClick \u2192 lambda in Counter.Render  App.cs:30', invokable: true }],
    } },
};

test('Reactor rows show the component, C# name, key and call site, and the filter finds them', async () => {
    const h = loadPanel();
    h.send({ type: 'tree', tree: REACTOR_TREE } as unknown as ExtensionToWebviewMessage);
    h.send({ type: 'selectHandle', handle: '268435787' } as ExtensionToWebviewMessage);
    await h.flush();
    const rows = h.rowTexts();
    assert.ok(rows.some(row => row.includes('<Counter>') && row.includes('App.cs:16')), rows.join(' | '));
    assert.ok(rows.some(row => row.includes('Button') && row.includes('incrementButton') && row.includes('App.cs:30')), rows.join(' | '));
    assert.ok(rows.some(row => row.includes('key=t1')), rows.join(' | '));
    assert.strictEqual(h.doc.getElementById('btn-jmx')?.title, 'Just my code');

    const filter = h.doc.getElementById('filter') as HTMLInputElement;
    filter.value = 'incrementButton';
    filter.dispatchEvent(new h.dom.window.Event('input'));
    await new Promise(resolve => setTimeout(resolve, 200));
    await h.flush();
    assert.ok(h.rowTexts().some(row => row.includes('incrementButton')));
    assert.ok(!h.rowTexts().some(row => row.includes('key=t1')), 'rows that do not match are filtered out');

    h.send({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    assert.strictEqual(h.doc.getElementById('btn-jmx')?.title, 'Just my XAML');
});

test('a Reactor element shows its C# source, DERIVED FROM, and a component section that edits state and runs handlers', async () => {
    const h = loadPanel();
    h.send({ type: 'tree', tree: REACTOR_TREE } as unknown as ExtensionToWebviewMessage);
    await h.sendAndFlush({ type: 'selectHandle', handle: '268435787' } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: REACTOR_PROPS } as unknown as ExtensionToWebviewMessage);
    const header = h.doc.getElementById('props-header');
    assert.ok((header?.textContent ?? '').includes('C# source in'));
    assert.ok((header?.querySelector('.prop-source-code')?.textContent ?? '').includes('.Width(120)'));
    assert.ok((header?.querySelector('.props-type')?.textContent ?? '') === 'Button');

    const section = header?.querySelector('[aria-label="Reactor component"]');
    assert.ok(section, 'component section is shown');
    const text = section.textContent ?? '';
    for (const part of ['Rendered by <Counter>', 'Props (CounterProps)', 'Label = "Clicks"', '[1] password state string = <redacted>']) {
        assert.ok(text.includes(part), `missing ${part}: ${text}`);
    }
    assert.strictEqual(section.querySelectorAll('input').length, 1, 'only the editable hook gets an input');

    h.posted.length = 0;
    const input = section.querySelector('input') as HTMLInputElement;
    input.value = '7';
    input.dispatchEvent(new h.dom.window.KeyboardEvent('keydown', { key: 'Enter', bubbles: true }));
    (section.querySelector('button[aria-label="Run OnClick"]') as HTMLButtonElement).click();
    assert.deepStrictEqual(JSON.parse(JSON.stringify(h.posted)), [
        { type: 'setReactorState', handle: '268435787', hook: 0, value: '7' },
        { type: 'runReactorHandler', handle: '268435787', event: 'OnClick' },
    ]);

    h.send({ type: 'reactorEditResult', handle: '268435787', problem: "'abc' is not a valid int" } as unknown as ExtensionToWebviewMessage);
    const status = h.doc.querySelector('#props-header [aria-label="Reactor component"] [role="status"]');
    assert.strictEqual(status?.textContent, "'abc' is not a valid int");

    h.expandAllProps();
    const card = h.doc.querySelector('#props-viewport .pexpand')?.textContent ?? '';
    assert.ok(card.includes('DERIVED FROM') && card.includes('the app\u2019s source') && card.includes('.Width(120)'), card);
    assert.ok(card.indexOf('Reactor reapplies its C# value') < card.indexOf('DERIVED FROM'), 'the warning sits under the editor, DERIVED FROM below');
    assert.strictEqual(h.doc.querySelector('#props-header .props-type')?.textContent, 'Button');
});

test('DERIVED FROM names the authored source and the precedence chain, with the resource caveat', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({ type: 'capabilities', canEdit: true, canPick: true, canHighlight: true } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: AUTHORED_PROPS } as unknown as ExtensionToWebviewMessage);
    h.revealAllProps();
    h.expandAllProps();
    const card = (prop: string) => h.doc.querySelector(`#props-viewport .prow[data-prop="${prop}"] .pexpand`)?.textContent ?? '';
    assert.ok(card('Background').includes('RES  \u00B7  StaticResource ProbeBrush'), card('Background'));
    assert.ok(!card('Background').includes('PRECEDENCE'), 'one chain line is not a competition, so no chain is listed');
    assert.ok(card('Text').includes('X:BIND  \u00B7  x:Bind Vm.Title, Mode=OneWay'), card('Text'));
    assert.ok(card('Text').includes('the runtime\u2019s precedence chain - a compiled binding lands as a plain local value'), card('Text'));
});

test('a second value typed into a Reactor state box survives a redraw', async () => {
    const h = loadPanel();
    h.send({ type: 'tree', tree: REACTOR_TREE } as unknown as ExtensionToWebviewMessage);
    await h.sendAndFlush({ type: 'selectHandle', handle: '268435787' } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: REACTOR_PROPS } as unknown as ExtensionToWebviewMessage);
    const box = () => h.doc.querySelector('#props-header [aria-label="Reactor component"] input') as HTMLInputElement;
    box().focus();
    box().value = '5';
    box().dispatchEvent(new h.dom.window.KeyboardEvent('keydown', { key: 'Enter', bubbles: true }));
    box().value = '12';
    box().dispatchEvent(new h.dom.window.Event('input', { bubbles: true }));
    h.send({ type: 'properties', properties: REACTOR_PROPS } as unknown as ExtensionToWebviewMessage);
    assert.strictEqual(box().value, '12');
});
test('Reactor state and handlers are read-only when the app does not allow edits', async () => {
    const h = loadPanel();
    h.send({ type: 'tree', tree: REACTOR_TREE } as unknown as ExtensionToWebviewMessage);
    await h.sendAndFlush({ type: 'selectHandle', handle: '268435787' } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: { ...REACTOR_PROPS, reactor: { ...REACTOR_PROPS.reactor, canEdit: false } } } as unknown as ExtensionToWebviewMessage);
    const section = h.doc.querySelector('#props-header [aria-label="Reactor component"]');
    assert.strictEqual(section?.querySelectorAll('input, button').length, 0);
    assert.ok((section?.textContent ?? '').includes('[0] count state int = 0'));
});

/** Assigns a resource key to AUTHORED_PROPS' Background and returns the harness; the engine has not answered yet. */
function startResourceEdit(key: string) {
    const h = loadPanel();
    return (async () => {
        await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
        h.send({ type: 'capabilities', canEdit: true, canPick: true, canHighlight: true } as ExtensionToWebviewMessage);
        h.send({ type: 'properties', properties: AUTHORED_PROPS } as unknown as ExtensionToWebviewMessage);
        h.expandAllProps();
        const box = h.doc.querySelector('#props-viewport input[aria-label="Background resource key"]') as HTMLInputElement;
        box.value = key;
        box.dispatchEvent(new h.dom.window.KeyboardEvent('keydown', { key: 'Enter', bubbles: true }));
        return h;
    })();
}

test('the header names the element whose rows are shown until the new selection loads', async () => {
    const h = loadPanel();
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: LIVE_PROPS } as ExtensionToWebviewMessage);
    // Select another row; its properties have not arrived, so the rows and their edits still belong to MainPage.
    (h.doc.querySelector('[data-handle="134218229"]') as HTMLElement).dispatchEvent(new h.dom.window.MouseEvent('click', { bubbles: true }));
    await h.flush();
    h.send({ type: 'properties', properties: LIVE_PROPS } as ExtensionToWebviewMessage);
    assert.strictEqual(h.doc.querySelector('#props-header .props-type')?.textContent, 'MainPage');
});

test('Restore original waits for the engine to answer with its undo steps', async () => {
    const h = await startResourceEdit('AccentBrush');
    const restore = () => h.doc.querySelector('#props-viewport button[aria-label="Restore original value of Background"]') as HTMLButtonElement | null;
    assert.strictEqual(restore()?.disabled, true, 'nothing can be restored before the edit lands');
    h.send({ type: 'editApplied', handle: AUTHORED_PROPS.handle, name: 'Background', undoable: true } as ExtensionToWebviewMessage);
    assert.strictEqual(restore()?.disabled, false);
});

test('a first edit refused after the user moved on leaves no record, so the retry is a first edit again', async () => {
    const h = await startResourceEdit('NoSuchKey');
    h.send({ type: 'properties', properties: { ...LIVE_PROPS, handle: '134218229' } } as unknown as ExtensionToWebviewMessage);
    h.send({ type: 'setPropertyFailed', handle: AUTHORED_PROPS.handle, name: 'Background' } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: AUTHORED_PROPS } as unknown as ExtensionToWebviewMessage);
    h.expandAllProps();
    assert.ok(!(h.doc.querySelector('#props-viewport .prow[data-prop="Background"] .pexpand')?.textContent ?? '').includes('EDITED'));
    const box = h.doc.querySelector('#props-viewport input[aria-label="Background resource key"]') as HTMLInputElement;
    box.value = 'AccentBrush';
    box.dispatchEvent(new h.dom.window.KeyboardEvent('keydown', { key: 'Enter', bubbles: true }));
    assert.strictEqual(h.posted.filter(m => m.type === 'assignResource').at(-1)?.firstEdit, true);
});

test('a refused second edit leaves the first edit, its key and its Restore original in place', async () => {
    const h = await startResourceEdit('AccentBrush');
    h.send({ type: 'editApplied', handle: AUTHORED_PROPS.handle, name: 'Background', undoable: true } as ExtensionToWebviewMessage);
    const box = () => h.doc.querySelector('#props-viewport input[aria-label="Background resource key"]') as HTMLInputElement;
    box().value = 'NoSuchKey';
    box().dispatchEvent(new h.dom.window.KeyboardEvent('keydown', { key: 'Enter', bubbles: true }));
    h.send({ type: 'setPropertyFailed', handle: AUTHORED_PROPS.handle, name: 'Background' } as ExtensionToWebviewMessage);
    const restore = h.doc.querySelector('#props-viewport button[aria-label="Restore original value of Background"]') as HTMLButtonElement;
    assert.ok(restore && !restore.disabled, 'the first edit can still be restored');
    box().value = 'OtherBrush';
    box().dispatchEvent(new h.dom.window.KeyboardEvent('keydown', { key: 'Enter', bubbles: true }));
    assert.deepStrictEqual(h.posted.filter(m => m.type === 'assignResource').map(m => [m.key, m.firstEdit]),
        [['AccentBrush', true], ['NoSuchKey', false], ['OtherBrush', false]], 'only the first edit saves undo steps');
});

test('a second resource or binding edit waits until the first is answered', async () => {
    const h = await startResourceEdit('NoSuchKey');
    const box = h.doc.querySelector('#props-viewport input[aria-label="Background resource key"]') as HTMLInputElement;
    box.value = 'AccentBrush';
    box.dispatchEvent(new h.dom.window.KeyboardEvent('keydown', { key: 'Enter', bubbles: true }));
    assert.deepStrictEqual(h.posted.filter(m => m.type === 'assignResource').map(m => m.key), ['NoSuchKey']);
    assert.strictEqual((h.doc.querySelector('#props-viewport button[aria-label="Apply resource key to Background"]') as HTMLButtonElement).disabled, true);
    h.send({ type: 'setPropertyFailed', handle: AUTHORED_PROPS.handle, name: 'Background' } as ExtensionToWebviewMessage);
    const retry = h.doc.querySelector('#props-viewport input[aria-label="Background resource key"]') as HTMLInputElement;
    retry.value = 'AccentBrush';
    retry.dispatchEvent(new h.dom.window.KeyboardEvent('keydown', { key: 'Enter', bubbles: true }));
    assert.deepStrictEqual(h.posted.filter(m => m.type === 'assignResource').map(m => [m.key, m.firstEdit]),
        [['NoSuchKey', true], ['AccentBrush', true]], 'the retry after a refused first edit saves the undo steps');
});

test('Restore original waits while a later edit for the property is still on its way', async () => {
    const h = await startResourceEdit('AccentBrush');
    h.send({ type: 'editApplied', handle: AUTHORED_PROPS.handle, name: 'Background', undoable: true } as ExtensionToWebviewMessage);
    const box = h.doc.querySelector('#props-viewport input[aria-label="Background resource key"]') as HTMLInputElement;
    box.value = 'OtherBrush';
    box.dispatchEvent(new h.dom.window.KeyboardEvent('keydown', { key: 'Enter', bubbles: true }));
    const restore = () => h.doc.querySelector('#props-viewport button[aria-label="Restore original value of Background"]') as HTMLButtonElement;
    assert.strictEqual(restore().disabled, true);
    h.send({ type: 'editApplied', handle: AUTHORED_PROPS.handle, name: 'Background', undoable: true } as ExtensionToWebviewMessage);
    assert.strictEqual(restore().disabled, false);
});

test('Clear value forgets a key the panel assigned, as the app does', async () => {
    const h = await startResourceEdit('AccentBrush');
    h.send({ type: 'editApplied', handle: AUTHORED_PROPS.handle, name: 'Background', undoable: true } as ExtensionToWebviewMessage);
    const literal = { ...AUTHORED_PROPS.props[1], authored: undefined, authoredKind: undefined, authoredKey: undefined, valueSource: 'Local' };
    h.send({ type: 'properties', properties: { ...AUTHORED_PROPS, props: [AUTHORED_PROPS.props[0], literal] } } as unknown as ExtensionToWebviewMessage);
    assert.strictEqual(h.dropValue('Kind of value for Background'), 'staticResource', 'the assigned key still shows before the clear');
    ([...h.doc.querySelectorAll('#props-viewport .prow[data-prop="Background"] button')].find(b => b.textContent === 'Clear value') as HTMLButtonElement).click();
    assert.ok(h.posted.some(m => m.type === 'clearProperty' && m.name === 'Background'));
    assert.strictEqual(h.dropValue('Kind of value for Background'), 'literal');
});

test('a tree reload from the app says so, with the reason the app gave', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({ type: 'treeInvalidated', reason: 'window content replaced' } as ExtensionToWebviewMessage);
    const status = h.doc.getElementById('status')!;
    assert.ok(!status.className.includes('hidden'));
    assert.match(status.textContent ?? '', /Visual tree reloaded \(window content replaced\)\./);
});

test('Restore original over a Style or Animation value clears it instead of writing the old value locally', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: { ...LIVE_PROPS, props: [
        { name: 'Opacity', value: '0.5', valueType: 'System.Double', editKind: 'number', writeType: 'Double', valueSource: 'Style' },
        { name: 'Width', value: '120', valueType: 'System.Double', editKind: 'number', writeType: 'Double', valueSource: 'Animation' },
    ] } } as unknown as ExtensionToWebviewMessage);
    h.revealAllProps();
    h.expandAllProps();
    for (const name of ['Opacity', 'Width']) {
        const input = h.doc.querySelector(`#props-viewport input[aria-label="${name}"]`) as HTMLInputElement;
        input.value = '7';
        input.dispatchEvent(new h.dom.window.KeyboardEvent('keydown', { key: 'Enter', bubbles: true }));
    }
    for (const name of ['Opacity', 'Width']) {
        h.posted.length = 0;
        (h.doc.querySelector(`#props-viewport button[aria-label="Restore original value of ${name}"]`) as HTMLElement).click();
        assert.deepEqual(h.posted, [{ type: 'clearProperty', handle: LIVE_PROPS.handle, name }]);
    }
});

test('Size & spacing explains a MaxWidth cap and a parent too small for the asked size', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    const handle = '134218229';
    h.send({ type: 'selectHandle', handle } as ExtensionToWebviewMessage);
    const show = (props: Record<string, string>, actual: { w: number; h: number }, parent: { w: number; h: number }) => {
        h.send({ type: 'properties', properties: { handle, canEdit: true, props: Object.entries(props).map(([name, value]) =>
            ({ name, value, valueType: 'System.Double' })) } } as unknown as ExtensionToWebviewMessage);
        h.send({ type: 'layout', layout: { handle, desired: actual, render: actual, actual, offset: { x: 0, y: 0 },
            inParent: { x: 0, y: 0 }, parent: { type: 'Microsoft.UI.Xaml.Controls.Grid', ...parent, childIndex: 0, childCount: 1 } },
        } as unknown as ExtensionToWebviewMessage);
        return h.doc.querySelector('#props-header .lay-why')?.textContent ?? '';
    };
    h.send({ type: 'properties', properties: { handle, canEdit: true, props: [] } } as unknown as ExtensionToWebviewMessage);
    (h.doc.querySelector('#props-header .lay-head') as HTMLElement).click();
    assert.strictEqual(show({ Width: '300', MaxWidth: '200' }, { w: 200, h: 40 }, { w: 800, h: 600 }),
        'Asked for 300 wide, got 200: MaxWidth caps it at 200.');
    assert.strictEqual(show({ Width: '300' }, { w: 250, h: 40 }, { w: 250, h: 600 }),
        'Asked for 300 wide, got 250: the parent Grid is only 250 wide.');
});

test('a new tree opens like the native window: five levels into the app content, framework branches and scroll bars closed', async t => {
    const node = (handle: string, children: unknown[] = [], file?: string, type = 'Microsoft.UI.Xaml.Controls.Grid') =>
        ({ handle, type, name: handle, childCount: children.length, children, ...(file ? { file } : {}) });
    const app = (handle: string, children: unknown[] = []) => node(handle, children, 'MainPage.xaml');
    let content = app('c6');
    for (let i = 5; i >= 0; i--) { content = app('c' + i, [content]); }
    const tree = node('root', [
        node('frame', [content]),
        node('viewer', [node('presenter', [node('chrome')])]),
        node('bar', [app('thumb')], undefined, 'Microsoft.UI.Xaml.Controls.Primitives.ScrollBar'),
    ]);
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: { nodes: [tree], authored: false } } as unknown as ExtensionToWebviewMessage);
    const shown = (handle: string) => !!h.doc.querySelector(`.tree-row[data-handle="${handle}"]`);
    for (const handle of ['frame', 'c0', 'c1', 'c2', 'c3', 'c4', 'c5']) { assert.ok(shown(handle), `${handle} is open to view`); }
    assert.ok(!shown('c6'), 'five levels into the content, then closed');
    assert.ok(shown('presenter') === false, 'a branch with none of the app\u2019s elements stays closed');
    assert.ok(!shown('thumb'), 'a scroll bar stays closed');

    // Closing everything is the user's choice; the next tree does not open it all again.
    for (const handle of ['c4', 'c3', 'c2', 'c1', 'c0', 'frame', 'root']) {
        (h.doc.querySelector(`.tree-row[data-handle="${handle}"] .twisty`) as HTMLElement).dispatchEvent(new h.dom.window.MouseEvent('click', { bubbles: true }));
        await h.flush();
    }
    assert.ok(!shown('frame'));
    await h.sendAndFlush({ type: 'tree', tree: { nodes: [tree], authored: false } } as unknown as ExtensionToWebviewMessage);
    assert.ok(!shown('frame'), 'a refresh keeps the tree closed');
});

test('a collapsed row stays collapsed across a tree refresh and a cleared filter', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    const frame = () => h.doc.querySelector('[data-handle="150995445"]');
    const twisty = () => frame()?.querySelector('.twisty') as HTMLElement;
    assert.ok(h.doc.querySelector('[data-handle="234881525"]'), 'a new tree opens to the app content, as the native window does');
    twisty().dispatchEvent(new h.dom.window.MouseEvent('click', { bubbles: true }));
    await h.flush();
    const collapsed = () => frame()?.getAttribute('aria-expanded') === 'false' && !h.doc.querySelector('[data-handle="234881525"]');
    assert.ok(collapsed(), 'collapsed by the user');

    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    assert.ok(collapsed(), 'a refresh with the same handles keeps it collapsed');

    const filter = h.doc.getElementById('filter') as HTMLInputElement;
    for (const text of ['Frame', '']) {
        filter.value = text;
        filter.dispatchEvent(new h.dom.window.Event('input'));
        await new Promise(resolve => setTimeout(resolve, 200));
        await h.flush();
    }
    assert.ok(collapsed(), 'clearing the filter keeps it collapsed');
});

test('reselecting an element with a binding the panel installed seeds its path and mode, not the authored ones', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    const text = { ...AUTHORED_PROPS.props[0], valueSource: 'Binding', authored: '{Binding Vm.Title, Mode=OneWay}', authoredKind: 'binding' };
    h.send({ type: 'properties', properties: { ...AUTHORED_PROPS, props: [text] } } as unknown as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: LIVE_PROPS } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: { ...AUTHORED_PROPS, props: [
        { ...text, binding: '{Binding Vm.Subtitle, Mode=TwoWay}' }] } } as unknown as ExtensionToWebviewMessage);
    if (!h.doc.querySelector('#props-viewport input[aria-label="Text binding path"]')) { h.expandAllProps(); }
    const path = h.doc.querySelector('#props-viewport input[aria-label="Text binding path"]') as HTMLInputElement;
    assert.strictEqual(path.value, 'Vm.Subtitle');
    assert.strictEqual(h.dropValue('Text binding mode'), 'TwoWay');
});

test('a binding with no path seeds an empty path box, not its other settings', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    const text = { ...AUTHORED_PROPS.props[0], valueSource: 'Binding', authored: undefined, authoredKind: undefined, authoredKey: undefined };
    for (const [binding, expected] of [['{Binding Mode=OneWay}', ''], ['{Binding Path=Vm.Name, Mode=OneWay}', 'Vm.Name'], ['{Binding Vm.Title}', 'Vm.Title']]) {
        h.send({ type: 'properties', properties: LIVE_PROPS } as ExtensionToWebviewMessage);
        h.send({ type: 'properties', properties: { ...AUTHORED_PROPS, props: [{ ...text, binding }] } } as unknown as ExtensionToWebviewMessage);
        if (!h.doc.querySelector('#props-viewport input[aria-label="Text binding path"]')) { h.expandAllProps(); }
        const path = h.doc.querySelector('#props-viewport input[aria-label="Text binding path"]') as HTMLInputElement;
        assert.strictEqual(path.value, expected, binding);
    }
});

test('the comments view says when there are no comments, and when every comment is resolved', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    h.send({ type: 'showComments' });
    const host = () => h.doc.getElementById('comments-host')?.textContent ?? '';
    h.send({ type: 'comments', comments: [] });
    assert.match(host(), /No comments for this app yet\. Pick an element and use Comment in its header/);
    h.send({ type: 'comments', comments: [
        { id: 'a', text: 'Done one', status: 'resolved' },
        { id: 'b', text: 'Done two', status: 'resolved' },
    ] });
    assert.match(host(), /No open comments \(2 resolved\)\./);
    assert.doesNotMatch(host(), /comments list --all/, 'the resolved ones are listed right below');
    assert.doesNotMatch(host(), /No comments for this app yet/);
});

// Captured from the fixture's style-set gradient (winapp devtools call Property.get).
const GRADIENT_BACKGROUND = {
    name: 'Background', value: '{LinearGradientBrush}', valueType: 'Microsoft.UI.Xaml.Media.LinearGradientBrush',
    valueSource: 'Style', editKind: 'none', writeType: 'SolidColorBrush', valueState: 'unresolved', origin: 'Style',
    chain: [
        { source: 'Style', value: '{LinearGradientBrush}', winner: true, file: 'ms-appx:///DevToolsPage.xaml', line: 14 },
        { source: 'Default', value: '', winner: false },
    ],
};

test('a gradient set by a style can still be replaced, as in the native window', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE });
    h.send({ type: 'capabilities', canEdit: true, canPick: true, canHighlight: true } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: { ...LIVE_PROPS, props: [GRADIENT_BACKGROUND] } } as unknown as ExtensionToWebviewMessage);
    h.expandAllProps();
    assert.ok(h.drop('Kind of value for Background'), 'KIND is offered');
    const box = h.doc.querySelector('#props-viewport input.pfield[aria-label="Background"]') as HTMLInputElement;
    assert.ok(box, 'a value box is offered');
    assert.equal(box.value, '', 'the gradient is not offered as text to write back');
    assert.match(box.placeholder, /LinearGradientBrush.*type a value/);
    h.posted.length = 0;
    box.value = '#FF0078D4';
    box.dispatchEvent(new h.dom.window.KeyboardEvent('keydown', { key: 'Enter', bubbles: true }));
    assert.deepEqual(h.posted.find(m => m.type === 'setProperty'),
        { type: 'setProperty', handle: LIVE_PROPS.handle, name: 'Background', value: '#FF0078D4', writeType: 'SolidColorBrush' });
});

test('a narrow tree row gives up its file label before the element name, and the tooltip keeps both', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE });
    const row = h.doc.querySelector('#tree-viewport [role="treeitem"]') as HTMLElement;
    assert.match(row.title, /^Grid {2}MainWindow\.xaml/);
    const shrink = (selector: string) => Number(h.dom.window.getComputedStyle(h.doc.querySelector(selector) ?? h.doc.body).flexShrink);
    const named = h.doc.querySelector('#tree-viewport .node-name') as HTMLElement;
    const file = h.doc.querySelector('#tree-viewport .node-file') as HTMLElement;
    assert.ok(named && file);
    assert.ok(shrink('#tree-viewport .node-file') > shrink('#tree-viewport .node-name'));
    assert.ok(shrink('#tree-viewport .node-name') > shrink('#tree-viewport .node-type'));
    assert.equal(h.dom.window.getComputedStyle(file).textOverflow, 'ellipsis');
});

test('a property filter kept from the last element says so, and can be cleared from an empty result', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE });
    h.send({ type: 'properties', properties: LIVE_PROPS } as unknown as ExtensionToWebviewMessage);
    const filter = h.doc.getElementById('prop-filter') as HTMLInputElement;
    filter.value = 'Opacity';
    filter.dispatchEvent(new h.dom.window.Event('input', { bubbles: true }));
    await new Promise((r) => setTimeout(r, 220));
    assert.equal(h.doc.getElementById('prop-count')?.textContent, '1 of 2 properties match \u201COpacity\u201D');

    // The next element has no such property: the pane says the filter is why, and offers a way out.
    h.send({ type: 'properties', properties: { ...LIVE_PROPS, handle: '134218229', props: [LIVE_PROPS.props[1]] } } as unknown as ExtensionToWebviewMessage);
    assert.match(h.doc.getElementById('props-viewport')?.textContent ?? '', /No property of this element matches \u201COpacity\u201D/);
    const clear = [...h.doc.querySelectorAll('#props-viewport button')].find(b => b.textContent === 'Clear the filter') as HTMLElement;
    clear.click();
    assert.equal(filter.value, '');
    assert.doesNotMatch(h.doc.getElementById('prop-count')?.textContent ?? '', /match/);
});

test('a filter Just my XAML leaves empty says how many matches it hides, and Show them turns it off', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE });
    const filter = h.doc.getElementById('filter') as HTMLInputElement;
    filter.value = 'ScrollContentPresenter';
    filter.dispatchEvent(new h.dom.window.Event('input'));
    await new Promise(resolve => setTimeout(resolve, 200));
    assert.ok(h.posted.some(m => m.type === 'countHiddenMatches' && m.query === 'scrollcontentpresenter'));
    h.send({ type: 'hiddenMatches', query: 'scrollcontentpresenter', count: 3 } as ExtensionToWebviewMessage);
    const status = h.doc.getElementById('filter-status')!;
    assert.match(status.textContent ?? '', /No elements in your XAML match \u201CScrollContentPresenter\u201D\. 3 matches are hidden by Just my XAML\./);
    h.posted.length = 0;
    ([...status.querySelectorAll('button')].find(b => b.textContent === 'Show them') as HTMLElement).click();
    assert.ok(h.posted.some(m => m.type === 'refreshTree' && m.authored === false));
});

test('an icon glyph reads as U+E721 with a preview, and takes XAML\'s &#x...; and U+ forms', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE });
    h.send({ type: 'capabilities', canEdit: true, canPick: true, canHighlight: true } as ExtensionToWebviewMessage);
    const glyph = (value: string, valueSource = 'Local') => ({ type: 'properties', properties: { ...LIVE_PROPS, props: [{
        name: 'Glyph', value, valueType: 'Windows.Foundation.String', valueSource, editKind: 'text', writeType: 'String',
        authored: '&#xE721;', authoredKind: 'literal' }] } }) as unknown as ExtensionToWebviewMessage;
    h.send(glyph('\uE721'));
    const cell = h.doc.querySelector('#props-viewport .pvalue') as HTMLElement;
    assert.equal(cell.getAttribute('aria-label'), 'Glyph: U+E721');
    assert.equal(cell.querySelector('.pglyph')?.textContent, '\uE721');
    h.expandAllProps();
    const box = () => h.doc.querySelector('#props-viewport input[aria-label="Glyph"]') as HTMLInputElement;
    assert.equal(box().value, '&#xE721;');
    h.posted.length = 0;
    box().focus();
    box().blur();
    assert.ok(!h.posted.some(m => m.type === 'setProperty'), 'looking at the glyph writes nothing');

    box().value = '&#xE8BB;';
    box().dispatchEvent(new h.dom.window.KeyboardEvent('keydown', { key: 'Enter', bubbles: true }));
    h.send(glyph('\uE8BB', 'DevTools'));
    box().value = 'U+E713';
    box().dispatchEvent(new h.dom.window.KeyboardEvent('keydown', { key: 'Enter', bubbles: true }));
    assert.deepEqual(h.posted.filter(m => m.type === 'setProperty').map(m => m.value), ['\uE8BB', '\uE713']);
});

test('an element made from a DataTemplate says a live edit changes this one only', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE });
    const note = 'This element comes from a DataTemplate, which the app uses to make one element like it for each item. '
        + 'A live edit changes only this one; to change them all, edit the DataTemplate in XAML.';
    h.send({ type: 'properties', properties: { ...LIVE_PROPS, templateNote: note } } as unknown as ExtensionToWebviewMessage);
    assert.ok((h.doc.getElementById('props-header')?.textContent ?? '').includes(note));
});

test('after Restore puts a theme resource back, the row is not marked edited or said to have lost the resource', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE });
    h.send({ type: 'capabilities', canEdit: true, canPick: true, canHighlight: true } as ExtensionToWebviewMessage);
    // Captured from the fixture after Resource.assign and its undo step: the engine reports DevTools with the authored key live again.
    const foreground = (liveResourceKey: string | undefined, value = '#C5FFFFFF') => ({ type: 'properties', properties: { ...LIVE_PROPS, props: [{
        name: 'Foreground', value, valueType: 'Microsoft.UI.Xaml.Media.SolidColorBrush', valueSource: 'DevTools', editKind: 'color',
        writeType: 'SolidColorBrush', authored: '{ThemeResource TextFillColorSecondaryBrush}', authoredKind: 'themeResource',
        authoredKey: 'TextFillColorSecondaryBrush', liveResourceKey, liveResourceKind: liveResourceKey ? 'themeResource' : undefined,
        chain: [{ source: 'DevTools', value, winner: true }, { source: 'Default', value: '#FFFFFFFF', winner: false }] }] } }) as unknown as ExtensionToWebviewMessage;
    const text = () => h.doc.getElementById('props-viewport')?.textContent ?? '';
    const dotShown = () => !h.doc.querySelector('#props-viewport .pdot')?.classList.contains('hidden');

    h.send(foreground('TextFillColorSecondaryBrush'));
    h.expandAllProps();
    assert.equal(dotShown(), false);
    assert.doesNotMatch(text(), /cannot reconnect the resource/);

    // A literal over the resource still warns that it no longer follows the theme.
    h.send(foreground(undefined, '#FFE81123'));
    assert.equal(dotShown(), true);
    assert.match(text(), /cannot reconnect the resource/);
});

test('a broken binding shows (none) for its value, the full reason, and a OneWay write button that says why it is off', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE });
    h.send({ type: 'capabilities', canEdit: true, canPick: true, canHighlight: true } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: { ...LIVE_PROPS, props: [{
        name: 'Text', value: '', valueType: 'System.String', editKind: 'text', writeType: 'String', valueSource: 'Binding',
        binding: '{Binding FilterTxt}', authored: '{Binding FilterTxt}', authoredKind: 'binding' }] } } as unknown as ExtensionToWebviewMessage);
    h.expandAllProps();
    h.send({ type: 'binding', handle: LIVE_PROPS.handle, name: 'Text', binding: {
        status: 'Broken at FilterTxt', ok: false, reason: "no public property or field 'FilterTxt' on HomeDashboardViewModel",
        source: 'DataContext=HomeDashboardViewModel', path: 'FilterTxt', mode: 'OneWay' } } as ExtensionToWebviewMessage);
    const text = h.doc.getElementById('props-viewport')?.textContent ?? '';
    assert.match(text, /Value\(none\)/);
    assert.match(text, /no public property or field 'FilterTxt' on HomeDashboardViewModel/);
    const write = [...h.doc.querySelectorAll('#props-viewport button')].find(b => /can\u2019t write/.test(b.textContent ?? '')) as HTMLButtonElement;
    assert.ok(write?.disabled);
});

test('Size & spacing does not call layout rounding or a margin clipping, but still reports real clipping', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE } as ExtensionToWebviewMessage);
    const handle = '134218229';
    h.send({ type: 'selectHandle', handle } as ExtensionToWebviewMessage);
    const show = (margin: string, desired: { w: number; h: number }, actual: { w: number; h: number }) => {
        h.send({ type: 'properties', properties: { handle, canEdit: true, props: [{ name: 'Margin', value: margin, valueType: 'Microsoft.UI.Xaml.Thickness' }] } } as unknown as ExtensionToWebviewMessage);
        h.send({ type: 'layout', layout: { handle, desired, render: actual, actual, offset: { x: 0, y: 0 },
            inParent: { x: 0, y: 0 }, parent: { type: 'Microsoft.UI.Xaml.Controls.StackPanel', w: 800, h: 600, childIndex: 0, childCount: 1 } },
        } as unknown as ExtensionToWebviewMessage);
        return h.doc.querySelector('#props-header .lay-why')?.textContent ?? '';
    };
    h.send({ type: 'properties', properties: { handle, canEdit: true, props: [] } } as unknown as ExtensionToWebviewMessage);
    (h.doc.querySelector('#props-header .lay-head') as HTMLElement).click();
    // Seen on AI Dev Gallery at 150%: 22.67 asked, 22.08 given.
    assert.strictEqual(show('0,0,0,0', { w: 100, h: 22.67 }, { w: 100, h: 22.08 }), '');
    assert.strictEqual(show('0,8,0,8', { w: 100, h: 38 }, { w: 100, h: 22 }), '', 'the margin is not part of the element');
    assert.match(show('0,0,0,0', { w: 100, h: 40 }, { w: 100, h: 22 }), /^Its content wants 40 tall but only gets 22, so it is clipped/);
});

test('the tree header counts the whole tree, not the rows loaded so far', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    const header = () => h.doc.getElementById('tree-header')?.textContent;
    await h.sendAndFlush({ type: 'tree', tree: { ...LIVE_TREE, total: 487 } } as ExtensionToWebviewMessage);
    assert.equal(header(), 'VISUAL TREE \u00B7 487 NODES');
    // Without the engine's count, a partly loaded tree says what it counted.
    await h.sendAndFlush({ type: 'tree', tree: { authored: false, nodes: [{ handle: 'r', type: 'Grid', name: '', childCount: 3, children: [] }] } } as ExtensionToWebviewMessage);
    assert.equal(header(), 'VISUAL TREE \u00B7 1 LOADED');
});

test('a whole Thickness typed into one field is read as XAML reads it, not glued to the other sides', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE });
    h.send({ type: 'capabilities', canEdit: true, canPick: true, canHighlight: true } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: { ...LIVE_PROPS, props: [{
        name: 'Margin', value: '24,0,24,24', valueType: 'Microsoft.UI.Xaml.Thickness', valueSource: 'Local',
        editKind: 'fields', writeType: 'Thickness', fields: ['Left', 'Top', 'Right', 'Bottom'] }] } } as unknown as ExtensionToWebviewMessage);
    h.expandAllProps();
    const fields = [...h.doc.querySelectorAll('#props-viewport input.pfield')] as HTMLInputElement[];
    assert.equal(fields.length, 4);
    const type = (value: string) => {
        fields[0].value = value;
        fields[0].dispatchEvent(new h.dom.window.KeyboardEvent('keydown', { key: 'Enter', bubbles: true }));
    };
    type('10,20');
    type('1 2 3 4');
    type('8');
    assert.deepEqual(h.posted.filter(m => m.type === 'setProperty').map(m => m.value), ['10,20,10,20', '1,2,3,4', '8,0,24,24']);
});

test('a Boolean binding takes its test value from a checkbox, and a refusal is shown under it', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    await h.sendAndFlush({ type: 'tree', tree: LIVE_TREE });
    h.send({ type: 'capabilities', canEdit: true, canPick: true, canHighlight: true } as ExtensionToWebviewMessage);
    h.send({ type: 'properties', properties: { ...LIVE_PROPS, props: [{
        name: 'IsOn', value: 'False', valueType: 'Windows.Foundation.Boolean', editKind: 'bool', writeType: 'Boolean', valueSource: 'Binding',
        binding: '{Binding IsCompact, Mode=TwoWay}', authored: '{Binding IsCompact, Mode=TwoWay}', authoredKind: 'binding' }] } } as unknown as ExtensionToWebviewMessage);
    h.expandAllProps();
    const box = h.doc.querySelector('#props-viewport input[aria-label="IsOn test value"]') as HTMLInputElement;
    assert.equal(box.type, 'checkbox');
    box.checked = true;
    h.posted.length = 0;
    ([...h.doc.querySelectorAll('#props-viewport button')].find(b => b.textContent === 'Write to source') as HTMLElement).click();
    assert.deepEqual(h.posted.find(m => m.type === 'writeSource'), { type: 'writeSource', handle: LIVE_PROPS.handle, name: 'IsOn', value: 'True' });
    h.send({ type: 'sourceWriteFailed', handle: LIVE_PROPS.handle, name: 'IsOn', message: 'The source was not written: the setter threw.' } as ExtensionToWebviewMessage);
    assert.equal(h.doc.querySelector('#props-viewport .perror[role="alert"]')?.textContent, 'The source was not written: the setter threw.');
});

test('with no app running, comments say so instead of "not on this screen"', async t => {
    const h = loadPanel();
    t.after(() => h.dom.window.close());
    h.send({ type: 'status', status: { state: 'disconnected', message: 'Saved workspace comments - no running app required.' } } as ExtensionToWebviewMessage);
    h.send({ type: 'showComments' });
    h.send({ type: 'comments', comments: [
        { id: 'off', text: 'Go button', status: 'open', anchored: true, element: 'Button #GoButton', file: 'C:\\app\\SmokePage.xaml', line: 61 },
    ] } as unknown as ExtensionToWebviewMessage);
    const host = h.doc.getElementById('comments-host')!;
    assert.equal(host.querySelector('.comment-absent')?.textContent, 'app not running');
    assert.equal(host.querySelector('.comments-offscreen'), null);
});
