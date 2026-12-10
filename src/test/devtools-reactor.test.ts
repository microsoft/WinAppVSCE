import { test } from 'node:test';
import * as assert from 'node:assert';
import {
    annotateReactorTree, codeLeaf, mergeReactorFacts, reactorAnnotationsOf, reactorComponentView, reactorEditProblem,
} from '../devtools/reactor';
import type {
    PropertyRow, ReactorAnnotations, ReactorComponentResult, ReactorElementResult, VisualNode,
} from '../devtools/protocol';

/** Answers captured from test/fixtures/reactor under `winapp run --devtools headless`, trimmed to what is read. */
const APP_CS = 'C:\\repo\\test\\fixtures\\reactor\\App.cs';

const ANNOTATIONS = {
    present: true,
    files: [APP_CS],
    nodes: [
        { handle: '117440843', element: 'Stack', file: 0, line: 14, host: { root: { name: 'App' } } },
        { handle: '134218059', element: 'TextBlock', name: 'heading', file: 0, line: 13 },
        { handle: '150995275', element: 'Component', file: 0, line: 16, component: { name: 'Counter', kind: 'class' } },
        { handle: '268435787', element: 'Button', name: 'incrementButton', file: 0, line: 30 },
        { handle: '201326923', element: 'Stack', file: 0, line: 31 },
        { handle: '318767435', element: 'TextBlock', key: 't1', file: 0, line: 51 },
    ],
} as unknown as ReactorAnnotations;

const BUTTON_ELEMENT = {
    state: 'ok', tagged: true, element: 'Button', file: APP_CS, line: 30, column: 31,
    props: [{ name: 'Label', property: 'Content', value: '+1' }],
    modifiers: [
        { modifier: 'Width', property: 'Width', value: '120' },
        { modifier: 'DefaultAutomationName', property: 'AutomationProperties.Name', value: '+1' },
    ],
    themeBindings: [],
    handlers: [{ event: 'OnClick', method: 'lambda in Counter.Render', signature: '()', invokable: true, file: APP_CS, line: 30 }],
    owner: 'Counter',
} as unknown as ReactorElementResult;

const HEADING_ELEMENT = {
    state: 'ok', tagged: true, element: 'TextBlock', file: APP_CS, line: 13,
    props: [{ name: 'Content', property: 'Text', value: 'Reactor fixture' }],
    modifiers: [],
    themeBindings: [{ property: 'Foreground', resourceKey: 'AccentTextFillColorPrimaryBrush' }],
    handlers: [],
    owner: 'App',
} as unknown as ReactorElementResult;

const COUNTER_COMPONENT = {
    state: 'ok', exact: false,
    component: { isRoot: false, kind: 'class', name: 'Counter' },
    declared: { file: APP_CS, line: 16 },
    definition: { file: APP_CS, line: 27, method: 'Counter.Render', stale: false },
    hooks: [{ canSet: true, editable: true, index: 0, kind: 'state', name: 'count', type: 'int', value: '0' }],
    props: { type: 'CounterProps', values: [{ name: 'Label', value: '"Clicks"' }] },
    contexts: [],
} as unknown as ReactorComponentResult;

const LOGIN_COMPONENT = {
    state: 'ok', exact: true,
    component: { isRoot: false, kind: 'class', name: 'LoginForm' },
    hooks: [
        { canSet: true, editable: true, index: 0, kind: 'state', name: 'userName', type: 'string', value: '"say \\"hi\\""' },
        { canSet: true, editable: false, index: 1, kind: 'state', name: 'password', type: 'string', redacted: true, value: '<redacted>' },
    ],
    props: { values: [] },
} as unknown as ReactorComponentResult;

function tree(): VisualNode[] {
    const node = (handle: string, type: string, children: VisualNode[] = []) =>
        ({ handle, type: `Microsoft.UI.Xaml.Controls.${type}`, name: '', childCount: children.length, children }) as VisualNode;
    return [node('117440843', 'StackPanel', [
        node('134218059', 'TextBlock'),
        node('150995275', 'Border', [node('201326923', 'StackPanel', [node('268435787', 'Button')])]),
        node('318767435', 'TextBlock'),
        node('999', 'Grid'),
    ])];
}

function flatten(nodes: VisualNode[]): Map<string, VisualNode> {
    const all = new Map<string, VisualNode>();
    const visit = (node: VisualNode) => { all.set(node.handle, node); node.children?.forEach(visit); };
    nodes.forEach(visit);
    return all;
}

test('tree rows read as the Reactor component or element that produced them', () => {
    const nodes = tree();
    annotateReactorTree(nodes, ANNOTATIONS);
    const byHandle = flatten(nodes);
    assert.strictEqual(byHandle.get('117440843')?.reactor?.label, '<App>');
    assert.strictEqual(byHandle.get('150995275')?.reactor?.label, '<Counter>');
    assert.deepStrictEqual(byHandle.get('268435787')?.reactor, {
        label: 'Button', name: 'incrementButton', key: undefined, site: 'App.cs:30', file: APP_CS, line: 30, column: undefined,
    });
    assert.strictEqual(byHandle.get('201326923')?.reactor?.label, 'Stack', 'the window shows the Reactor kind alone');
    assert.strictEqual(byHandle.get('318767435')?.reactor?.key, 't1');
    assert.strictEqual(byHandle.get('999')?.reactor, undefined, 'a control Reactor did not create stays a XAML row');
});

test('a tree without Reactor annotations is left untouched', () => {
    const nodes = tree();
    annotateReactorTree(nodes, undefined);
    annotateReactorTree(nodes, { present: false } as ReactorAnnotations);
    assert.ok([...flatten(nodes).values()].every(node => node.reactor === undefined));
    assert.strictEqual(reactorAnnotationsOf([]), undefined, 'the plain array answer carries no annotations');
    assert.strictEqual(reactorAnnotationsOf({ nodes: [], reactor: ANNOTATIONS } as never), ANNOTATIONS);
});

test('C#-set properties carry DERIVED FROM and the re-render warning; XAML rows are left alone', () => {
    const rows = [
        { name: 'Width', value: '120', valueSource: 'Local' },
        { name: 'AutomationProperties.Name', value: '+1', valueSource: 'Local' },
        { name: 'Content', value: '+1', valueSource: 'Local' },
        { name: 'Opacity', value: '1', valueSource: 'Default' },
    ] as PropertyRow[];
    const merged = mergeReactorFacts(rows, BUTTON_ELEMENT);
    assert.deepStrictEqual(merged[0].reactor, {
        origin: 'C#  \u00B7  .Width(120)  \u00B7  App.cs:30',
        warning: 'Width is set in C# (App.cs:30); Reactor reapplies its C# value when <Counter> re-renders with a changed value.',
    });
    assert.strictEqual(merged[1].reactor?.origin, 'C#  \u00B7  .DefaultAutomationName(+1)  \u00B7  App.cs:30');
    assert.strictEqual(merged[2].reactor?.origin, 'C#  \u00B7  Button Label = +1  \u00B7  App.cs:30');
    assert.strictEqual(merged[3].reactor, undefined);
    assert.strictEqual(rows[0].reactor, undefined, 'the input rows are not mutated');
});

test('a ThemeRef reads as a ThemeResource key so the resource editor starts there', () => {
    const [row] = mergeReactorFacts([{ name: 'Foreground', value: '#FF0078D4' } as PropertyRow], HEADING_ELEMENT);
    assert.strictEqual(row.authoredKind, 'themeResource');
    assert.strictEqual(row.authoredKey, 'AccentTextFillColorPrimaryBrush');
    assert.strictEqual(row.reactor?.origin, 'THEME  \u00B7  ThemeRef AccentTextFillColorPrimaryBrush  \u00B7  App.cs:13');
    assert.strictEqual(row.reactor?.warning, undefined, 'a ThemeRef follows its resource, so there is no re-render warning');
});

test('an authored row or an untagged element keeps the engine facts', () => {
    const authored = { name: 'Width', value: '120', authored: '120' } as PropertyRow;
    assert.strictEqual(mergeReactorFacts([authored], BUTTON_ELEMENT)[0].reactor, undefined);
    const untagged = { ...BUTTON_ELEMENT, tagged: false } as ReactorElementResult;
    assert.strictEqual(mergeReactorFacts([{ name: 'Width' } as PropertyRow], untagged)[0].reactor, undefined);
});

test('the component section shows where the component lives, its props, hooks and handlers', () => {
    const view = reactorComponentView(COUNTER_COMPONENT, BUTTON_ELEMENT);
    assert.strictEqual(view.where, 'Rendered by <Counter> \u00B7 class component \u00B7 defined App.cs:27 (Counter.Render) \u00B7 declared App.cs:16');
    assert.strictEqual(view.propsHeading, 'Props (CounterProps)');
    assert.deepStrictEqual(view.props, ['Label = "Clicks"']);
    assert.deepStrictEqual(view.hooks, [{ index: 0, label: '[0] count state int', value: '0', editable: true, editText: '0' }]);
    assert.deepStrictEqual(view.handlers, [{ event: 'OnClick', line: 'OnClick \u2192 lambda in Counter.Render  App.cs:30', invokable: true }]);
    assert.strictEqual(view.problem, undefined);
});

test('a redacted hook is not editable and a string hook edits without its quotes', () => {
    const view = reactorComponentView(LOGIN_COMPONENT, undefined);
    assert.strictEqual(view.where, '<LoginForm> \u00B7 class component');
    assert.deepStrictEqual(view.hooks.map(hook => [hook.label, hook.editable, hook.editText]), [
        ['[0] userName state string', true, 'say "hi"'],
        ['[1] password state string', false, undefined],
    ]);
    assert.strictEqual(view.propsHeading, 'Props');
});

test('the component section explains why it has nothing to show', () => {
    assert.match(reactorComponentView(undefined, undefined).problem ?? '', /did not describe/);
    assert.match(reactorComponentView({ state: 'none' } as ReactorComponentResult, undefined).problem ?? '', /No Reactor component/);
    assert.strictEqual(
        reactorComponentView({ state: 'none', errorScreen: true, reason: 'Counter.Render threw' } as ReactorComponentResult, undefined).problem,
        'Reactor is showing its error screen: Counter.Render threw');
    assert.match(reactorComponentView({ state: 'absent' } as ReactorComponentResult, undefined).problem ?? '', /does not use/);
    assert.strictEqual(
        reactorComponentView({ state: 'unavailable', reason: 'the agent is busy' } as unknown as ReactorComponentResult, undefined).problem,
        'Component state is unavailable: the agent is busy.');
});

test('a handler that needs an argument is listed but not runnable', () => {
    const element = { ...BUTTON_ELEMENT, handlers: [{ event: 'OnChanged', method: 'm', invokable: true, needsValue: true }] } as unknown as ReactorElementResult;
    assert.strictEqual(reactorComponentView(COUNTER_COMPONENT, element).handlers[0].invokable, false);
});

test('a refused state edit or handler run becomes the status line', () => {
    assert.strictEqual(reactorEditProblem({ state: 'ok' } as never), undefined);
    assert.strictEqual(reactorEditProblem({ state: 'refused', code: 'bad-value', reason: "'abc' is not a valid int" } as never),
        "'abc' is not a valid int");
    assert.strictEqual(reactorEditProblem({ state: 'refused', code: 'secret', reason: 'secret values cannot be set' } as never),
        'Secret values cannot be set');
    assert.match(reactorEditProblem({ state: 'threw', exception: 'InvalidOperationException', message: 'boom' } as never) ?? '',
        /threw InvalidOperationException: boom/);
    assert.match(reactorEditProblem({ state: 'refused', indeterminate: true } as never) ?? '', /may or may not/);
    assert.match(reactorEditProblem(undefined) ?? '', /did not answer/);
});

test('code sites print as a file leaf and line', () => {
    assert.strictEqual(codeLeaf(APP_CS, 30), 'App.cs:30');
    assert.strictEqual(codeLeaf('/src/App.cs'), 'App.cs');
    assert.strictEqual(codeLeaf(undefined, 3), '');
});

test('a secret prop or modifier set in C# shows <redacted> in DERIVED FROM, never its value', () => {
    const element = {
        ...BUTTON_ELEMENT,
        props: [{ name: 'Password', property: 'Password', value: 'hunter2', redacted: true }],
        modifiers: [{ modifier: 'Tag', property: 'Tag', value: 'api-key-123', redacted: true }],
    } as unknown as ReactorElementResult;
    const merged = mergeReactorFacts([{ name: 'Password' }, { name: 'Tag' }] as PropertyRow[], element);
    assert.strictEqual(merged[0].reactor?.origin, 'C#  \u00B7  Button Password = <redacted>  \u00B7  App.cs:30');
    assert.strictEqual(merged[1].reactor?.origin, 'C#  \u00B7  .Tag(<redacted>)  \u00B7  App.cs:30');
    const shown = JSON.stringify(merged);
    assert.ok(!shown.includes('hunter2') && !shown.includes('api-key-123'), shown);
});
