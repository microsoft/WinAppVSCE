/**
 * Microsoft.UI.Reactor support for the DevTools panel: turns the engine's
 * Reactor answers into what the inspector window shows. Pure, so it is unit-tested.
 */

import type {
    PropertyRow, ReactorAnnotations, ReactorComponentResult, ReactorElementResult, ReactorWriteResult, VisualNode,
    VisualTreeEnumerateResult,
} from './protocol';

/** What a tree row shows for a control a Reactor element produced. */
export interface ReactorNodeLabel {
    /** `<Counter>` for a component, the element kind (`Button`, `Stack`) otherwise. */
    label: string;
    /** The C# variable the element was assigned to. */
    name?: string;
    key?: string;
    /** `App.cs:30`. */
    site?: string;
    file?: string;
    line?: number;
    column?: number;
}

/** A property the element's C# sets: the window's DERIVED FROM line and the re-render warning. */
export interface ReactorPropertyFact {
    /** `C#  ·  .Width(120)  ·  App.cs:30` or `THEME  ·  ThemeRef Key  ·  App.cs:13`. */
    origin: string;
    /** Only for a C# value; a ThemeRef follows its resource, so the window gives it no warning. */
    warning?: string;
}

export interface ReactorHookView {
    index: number;
    label: string;
    value?: string;
    /** Text a state editor starts with: the value without the quotes the agent adds. */
    editText?: string;
    editable: boolean;
}

export interface ReactorHandlerView {
    event: string;
    line: string;
    invokable: boolean;
}

/** The inspector window's Reactor component section. */
export interface ReactorComponentView {
    problem?: string;
    where?: string;
    stale?: boolean;
    themes: string[];
    propsHeading?: string;
    props: string[];
    hooks: ReactorHookView[];
    contexts: string[];
    handlers: ReactorHandlerView[];
}

/** `App.cs:30` from a full path and a line. */
export function codeLeaf(file: string | undefined, line?: number): string {
    if (!file) { return ''; }
    const leaf = file.split(/[\\/]/).pop() ?? file;
    return line ? `${leaf}:${line}` : leaf;
}

/** Attaches each Reactor annotation to the tree node for the same control. */
export function annotateReactorTree(nodes: VisualNode[], annotations: ReactorAnnotations | undefined): void {
    if (!annotations?.present || !annotations.nodes?.length) { return; }
    const files = annotations.files ?? [];
    const byHandle = new Map(annotations.nodes.map(node => [node.handle, node]));
    const visit = (node: VisualNode) => {
        const reactor = byHandle.get(node.handle);
        if (reactor) {
            const file = reactor.file === undefined ? undefined : files[reactor.file];
            const componentName = reactor.component?.name ?? (reactor.element === 'Component' ? undefined : reactor.host?.root?.name);
            node.reactor = {
                label: componentName ? `<${componentName}>` : reactor.element,
                name: reactor.name,
                key: reactor.key,
                site: codeLeaf(file, reactor.line) || undefined,
                file,
                line: reactor.line,
                column: reactor.column,
            };
        }
        for (const child of node.children ?? []) { visit(child); }
    };
    for (const node of nodes) { visit(node); }
}

/** Per-property facts from Reactor.element, keyed by WinUI property name. */
export function reactorPropertyFacts(element: ReactorElementResult | undefined): Map<string, ReactorPropertyFact & { themeKey?: string }> {
    const facts = new Map<string, ReactorPropertyFact & { themeKey?: string }>();
    if (!element || element.state !== 'ok' || !element.tagged) { return facts; }
    const site = codeLeaf(element.fileOnDisk ?? element.file, element.line);
    const renderedBy = element.component?.name ?? element.owner;
    const warning = (property: string) => `${property} is set in C#${site ? ` (${site})` : ''}; Reactor reapplies its C# value when `
        + `${renderedBy ? `<${renderedBy}>` : 'its component'} re-renders with a changed value.`;
    const withSite = (body: string) => site ? `${body}  \u00B7  ${site}` : body;
    for (const owned of [...(element.props ?? []), ...(element.modifiers ?? [])]) {
        if (!owned.property) { continue; }
        const value = owned.redacted ? '<redacted>' : owned.value ?? '';
        const body = owned.modifier ? `.${owned.modifier}(${value})`
            : `${element.element ? element.element + ' ' : ''}${owned.name} = ${value}`;
        facts.set(owned.property, { origin: withSite(`C#  \u00B7  ${body}`), warning: warning(owned.property) });
    }
    for (const binding of element.themeBindings ?? []) {
        if (!binding.property || !binding.resourceKey) { continue; }
        facts.set(binding.property, {
            origin: withSite(`THEME  \u00B7  ThemeRef ${binding.resourceKey}`),
            themeKey: binding.resourceKey,
        });
    }
    return facts;
}

/**
 * Adds the element's C# facts to its property rows, as the window does: a ThemeRef reads as a
 * {ThemeResource} key, and every C#-set row carries its origin. XAML-authored rows are left alone.
 */
export function mergeReactorFacts(rows: PropertyRow[], element: ReactorElementResult | undefined): PropertyRow[] {
    const facts = reactorPropertyFacts(element);
    if (facts.size === 0) { return rows; }
    return rows.map(row => {
        const fact = facts.get(row.name);
        if (!fact || row.authored) { return row; }
        const merged: PropertyRow = { ...row, reactor: { origin: fact.origin, warning: fact.warning } };
        if (fact.themeKey) {
            merged.authoredKind = 'themeResource';
            merged.authoredKey = fact.themeKey;
        }
        return merged;
    });
}

/** The value a state editor starts with: text without the quotes the agent adds. */
function editText(value: string | undefined): string {
    if (!value) { return ''; }
    if (value.length >= 2 && value.startsWith('"') && value.endsWith('"')) {
        return value.slice(1, -1).replace(/\\"/g, '"').replace(/\\\\/g, '\\');
    }
    return value;
}

/** The Reactor component section, built from Reactor.component (and the element's handlers and ThemeRefs). */
export function reactorComponentView(
    component: ReactorComponentResult | undefined,
    element: ReactorElementResult | undefined,
): ReactorComponentView {
    const view: ReactorComponentView = { themes: [], props: [], hooks: [], contexts: [], handlers: [] };
    if (!component) { view.problem = 'The app did not describe this component.'; return view; }
    if (component.state === 'none') {
        // The engine says why when Reactor shows its error screen instead of the app.
        view.problem = component.errorScreen && component.reason
            ? `Reactor is showing its error screen: ${component.reason}`
            : 'No Reactor component renders this element.';
        return view;
    }
    if (component.state === 'absent') { view.problem = 'This app does not use Microsoft.UI.Reactor.'; return view; }
    if (component.state !== 'ok') {
        view.problem = `Component state is unavailable: ${component.reason || 'the managed DevTools agent did not answer'}.`;
        return view;
    }
    const info = component.component;
    const kind = (info?.isRoot ? 'root ' : '')
        + (info?.kind === 'function' ? 'function component' : info?.kind === 'memo' ? 'memo component' : 'class component');
    let where = `${component.exact === false ? 'Rendered by <' : '<'}${info?.name ?? '?'}> \u00B7 ${kind}`;
    const definition = component.definition;
    if (definition) {
        const defined = codeLeaf(definition.fileOnDisk ?? definition.file, definition.line);
        if (defined) { where += ` \u00B7 defined ${defined}${definition.method ? ` (${definition.method})` : ''}`; }
        view.stale = !!definition.stale;
    }
    const declared = codeLeaf(component.declared?.fileOnDisk ?? component.declared?.file, component.declared?.line);
    if (declared) { where += ` \u00B7 declared ${declared}`; }
    view.where = where;

    for (const binding of element?.state === 'ok' ? element.themeBindings ?? [] : []) {
        view.themes.push(`${binding.property} \u2190 ThemeRef ${binding.resourceKey}`);
    }
    if (component.props) {
        view.propsHeading = component.props.type ? `Props (${component.props.type})` : 'Props';
        view.props = (component.props.values ?? []).map(value => `${value.name} = ${value.value}`);
    }
    for (const hook of component.hooks ?? []) {
        let label = `[${hook.index}] ${hook.name ? hook.name + ' ' : ''}${hook.kind}`;
        if (hook.type) { label += ` ${hook.type}`; }
        if (hook.context) { label += ` (${hook.context})`; }
        const editable = !!hook.editable && !hook.redacted;
        view.hooks.push({ index: hook.index, label, value: hook.value, editable, editText: editable ? editText(hook.value) : undefined });
    }
    view.contexts = (component.contexts ?? []).map(context => `${context.name} = ${context.value}`);
    for (const handler of element?.state === 'ok' ? element.handlers ?? [] : []) {
        const site = codeLeaf(handler.file, handler.line);
        view.handlers.push({
            event: handler.event,
            line: `${handler.event} \u2192 ${handler.method}${site ? '  ' + site : ''}`,
            // A handler that needs an argument is run from `winapp devtools invoke-handler --value`.
            invokable: handler.invokable && !handler.needsValue,
        });
    }
    return view;
}

/** The status line after a state edit or handler run: undefined when it worked, the refusal otherwise. */
export function reactorEditProblem(result: ReactorWriteResult | undefined): string | undefined {
    if (!result) { return 'The app did not answer.'; }
    if (result.state === 'ok') { return undefined; }
    if (result.state === 'threw') { return `The handler threw ${result.exception ?? 'an exception'}: ${result.message ?? ''}`.trim(); }
    if (result.indeterminate) { return 'The app did not answer in time; the change may or may not have been applied.'; }
    const reason = result.reason || 'the app refused the change';
    return reason.charAt(0).toUpperCase() + reason.slice(1);
}

/** The Reactor annotations of an enumerate answer, when it carries any. */
export function reactorAnnotationsOf(result: VisualTreeEnumerateResult | undefined): ReactorAnnotations | undefined {
    return result && !Array.isArray(result) ? result.reactor : undefined;
}
