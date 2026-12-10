/**
 * Hand-maintained TypeScript mirror of the subset of `winapp-devtools-schema.json` the panel uses;
 * `npm run check-devtools-schema` fails the build on drift. Methods may still be absent at runtime,
 * so callers must feature-detect (see `DevToolsClient.supports`).
 */

/** Pipe name the DevTools engine publishes for a given app process. */
export function devToolsPipePath(processId: number): string {
    return `\\\\.\\pipe\\winapp-devtools-${processId}`;
}

// ---------------------------------------------------------------------------
// Negotiation
// ---------------------------------------------------------------------------

/**
 * Result of `DevTools.negotiate`. This is the capability manifest: it lists the
 * domains, methods and events the *connected engine* actually supports, which
 * may be a subset or superset of what this file knows about.
 */
export interface NegotiateResult {
    protocol: string;
    protocolVersion: string;
    experimental: boolean;
    processId: number;
    /** False when the engine refuses state-changing calls (read-only posture). */
    mutation: boolean;
    posture: string;
    connectionId: string;
    /** Opaque token identifying this connection as the owner of UI/mutation state. */
    ownerToken: string;
    domains: string[];
    methods: string[];
    events: string[];
    access: Record<string, AccessLevel>;
}

export type AccessLevel = 'read' | 'ui' | 'mutation';

// ---------------------------------------------------------------------------
// Visual tree
// ---------------------------------------------------------------------------

export interface VisualNode {
    /** Opaque live handle. Only valid for the lifetime of the connection. */
    handle: string;
    name: string;
    type: string;
    /** Source file that declared the element, e.g. `ms-appx:///MainWindow.xaml`. */
    file?: string;
    id?: string;
    uniqueName?: boolean;
    childCount?: number;
    children?: VisualNode[];
    /** Added by the panel for a control a Reactor element produced: what its row shows instead of the type. */
    reactor?: { label: string; name?: string; key?: string; site?: string; file?: string; line?: number; column?: number };
}

export interface VisualTreeEnumerateParams {
    /** Restrict to app-authored elements, hiding control-template internals. */
    authored?: boolean;
    /** Add Reactor annotations (components, C# names, keys, call sites). */
    annotate?: boolean;
    depth?: number | string;
    root?: string;
    rootHandle?: string;
    window?: string;
}

/**
 * `VisualTree.enumerate` is a `oneOf`: a bare array or an envelope with classification metadata, both
 * from the current engine. {@link normalizeEnumerateResult} collapses both into a node array.
 */
export type VisualTreeEnumerateResult =
    | VisualNode[]
    | {
        nodes: VisualNode[];
        authored?: boolean;
        sourceInstrumented?: boolean;
        classificationTruncated?: boolean;
        classifiedNodes?: number;
        censusNodes?: number;
        authoredNodes?: number;
        classifier?: string;
        reactor?: ReactorAnnotations;
    };

/** Collapses either shape of `VisualTree.enumerate` into a plain node array. */
export function normalizeEnumerateResult(result: VisualTreeEnumerateResult | undefined): VisualNode[] {
    if (!result) { return []; }
    if (Array.isArray(result)) { return result; }
    return Array.isArray(result.nodes) ? result.nodes : [];
}

// ---------------------------------------------------------------------------
// Properties
// ---------------------------------------------------------------------------

/**
 * One entry in a property's value-precedence chain, analogous to a CSS cascade
 * entry. `winner` marks the source that produced the effective value, and
 * `file`/`line` point at the declaration when the engine could resolve it.
 */
export interface PropertyChainEntry {
    source: string;
    value: string;
    winner: boolean;
    targetType?: string;
    file?: string;
    line?: number;
}

/**
 * A single row in the property grid. `editKind` tells the client which editor
 * to render; `children` makes this a tree rather than a flat list.
 */
export interface PropertyRow {
    name: string;
    value: string;
    valueType: string;
    editKind: string;
    valueSource?: string;
    fields?: string[];
    writeType?: string;
    enumValues?: string[];
    valueState?: string;
    binding?: string;
    authored?: string;
    authoredKind?: string;
    authoredKey?: string;
    /** A resource a DevTools edit assigned live (the panel, or `set-property --resource`): its kind and key. */
    liveResourceKind?: string;
    liveResourceKey?: string;
    /** True when the engine withheld the value (e.g. passwords). */
    redacted?: boolean;
    chain?: PropertyChainEntry[];
    children?: PropertyRow[];
    /** Added by the panel: where the element's C# sets this value (Reactor apps). */
    reactor?: { origin: string; warning?: string };
}

export interface PropertyGetResult {
    handle: string;
    props: PropertyRow[];
    authoredState?: string;
}

/** Params shared by the handle-scoped read methods. */
export interface HandleParams {
    handle: string;
    root?: string;
    window?: string;
}

export interface SetPropertyParams {
    handle: string;
    /** Property name. The engine accepts either `name` or `prop`. */
    name?: string;
    prop?: string;
    type?: string;
    value: string;
    root?: string;
    window?: string;
}

export interface ClearPropertyParams {
    handle: string;
    name?: string;
    prop?: string;
    root?: string;
    window?: string;
}

// ---------------------------------------------------------------------------
// Source
// ---------------------------------------------------------------------------

export interface SourceResult {
    handle: string;
    fileName?: string;
    lineNumber?: number;
    columnNumber?: number;
    authoredFileName?: string;
    authoredLineNumber?: number;
    authoredColumnNumber?: number;
    authoredState?: string;
    coordinateProvenance?: string;
    sourceEvidence?: string;
    xaml?: string;
    /** `csharp` for a Reactor element, whose source is the C# call site that created it. */
    kind?: 'xaml' | 'csharp';
    /** The C# statement at that call site. */
    csharp?: string;
}

// ---------------------------------------------------------------------------
// Overlay / selection — these carry the owner token
// ---------------------------------------------------------------------------

export interface OwnerParams {
    owner: string;
    root?: string;
    window?: string;
}

export interface OwnerHandleParams extends OwnerParams {
    handle: string;
}

export interface SelectionArmResult {
    armed: boolean;
    armOwner: string;
    revision: number;
}

export interface WindowStateResult {
    open: boolean;
    owner: string;
    revision: number;
}

export interface InspectorRegisterExternalParams extends Record<string, unknown> {
    owner: string;
    displayName: string;
}

// ---------------------------------------------------------------------------
// Events
// ---------------------------------------------------------------------------

export interface VisualTreeChangedEvent {
    added?: number;
    removed?: number;
    origin?: string;
}

export interface VisualTreeInvalidatedEvent {
    reason?: string;
    droppedEvents?: number;
    origin?: string;
}

export interface SelectionEvent {
    handle: string;
    generation?: number;
    origin?: string;
}

export interface PropertyChangedEvent {
    handle: string;
    name?: string;
    prop?: string;
    value?: string;
    origin?: string;
}

/** A comment was added, edited, resolved or deleted; `reason` and `id` only when exactly one changed. */
export interface CommentChangedEvent {
    origin: string | null;
    reason?: 'added' | 'updated' | 'resolved' | 'deleted';
    id?: string;
    total: number;
}

/** An app window opened or closed, or the active one changed. */
export interface SurfaceChangedEvent {
    origin: string | null;
    reason?: 'added' | 'removed' | 'active';
    surfaceCount: number;
    activeSurface: string;
}

export interface InspectorOpenRequestedEvent {
    view: 'inspect' | 'comments';
    handle?: string;
    origin: string | null;
}

/** Event names this client subscribes to, keyed to their payload types. */
export interface DevToolsEventMap {
    'VisualTree.changed': VisualTreeChangedEvent;
    'VisualTree.invalidated': VisualTreeInvalidatedEvent;
    'Selection.picked': SelectionEvent;
    'Selection.armChanged': SelectionArmResult & { origin?: string };
    'Focus.changed': SelectionEvent;
    'Property.changed': PropertyChangedEvent;
    'Overlay.stateChanged': Record<string, unknown>;
    'Inspector.openRequested': InspectorOpenRequestedEvent;
    'Reactor.changed': ReactorChangedEvent;
    'Comment.changed': CommentChangedEvent;
    'Surface.changed': SurfaceChangedEvent;
}

export type DevToolsEventName = keyof DevToolsEventMap;

/**
 * Methods this client actually calls. Must mirror the call sites exactly: `check-devtools-schema`
 * fails the build in both directions, and an entry with no call site reads as an implemented feature.
 */
export const USED_METHODS = [
    'DevTools.negotiate',
    'DevTools.releaseOwnedState',
    'Inspector.registerExternal',
    'Inspector.unregisterExternal',
    'VisualTree.enumerate',
    'VisualTree.getAppAuthored',
    'VisualTree.getPreviews',
    'VisualTree.enable',
    'Property.get',
    'Property.references',
    'Property.enable',
    'Source.get',
    'Overlay.highlight',
    'Overlay.enable',
    'Overlay.getState',
    'Overlay.show',
    'Selection.arm',
    'Selection.select',
    'Selection.disarm',
    'Selection.enable',
    'Focus.enable',
    'Focus.disable',
    'HotReload.setProperty',
    'HotReload.clearProperty',
    'Comment.list',
    'Comment.add',
    'Comment.resolve',
    'Comment.delete',
    'Comment.enable',
    'Binding.diagnose',
    'Binding.capture',
    'Binding.walk',
    'Binding.restore',
    'Binding.install',
    'Binding.writeSource',
    'Resource.resolve',
    'Resource.assign',
    'Resource.list',
    'Reactor.enable',
    'Reactor.element',
    'Reactor.component',
    'Reactor.setState',
    'Reactor.invokeHandler',
    'Layout.get',
    'Surface.list',
    'Surface.setActive',
    'Surface.enable',
] as const;

/** Events this client subscribes to. Also diffed by the schema-drift check. */
export const USED_EVENTS: DevToolsEventName[] = [
    'VisualTree.changed',
    'VisualTree.invalidated',
    'Selection.picked',
    'Selection.armChanged',
    'Focus.changed',
    'Property.changed',
    'Overlay.stateChanged',
    'Inspector.openRequested',
    'Reactor.changed',
    'Comment.changed',
    'Surface.changed',
];

/** One call that puts back what a resource or binding edit replaced; run them in order. */
export interface EditUndoStep {
    method: string;
    params: Record<string, unknown>;
}

/** The shared result of Resource.assign, Binding.install and Binding.writeSource. */
export interface EditResult {
    state?: 'bound' | 'wroteSource';
    undo?: EditUndoStep[];
    undoReason?: string;
    /** Resource.assign over a TwoWay x:Bind: the edit may have changed the app's data, which undo does not restore. */
    warning?: string;
    /** Binding.writeSource: the source property written, and its exact text before the write (absent when it has none or is very long). */
    sourceTarget?: string;
    sourceBefore?: string | null;
}

/** The only methods an engine undo step may name. */
export const UNDO_METHODS = new Set([
    'HotReload.setProperty', 'HotReload.clearProperty', 'Resource.assign',
    'Binding.install', 'Binding.restore',
]);
/** One accessibility or XY focus link from `Property.references`. */
export interface ReferenceEdge {
    kind: string;
    /** out: this element names the other one; in: the other element names this one. */
    direction: 'out' | 'in';
    handle?: string;
    element: string;
    cycle: boolean;
    /** The target exists but is not in the live tree (an unselected tab, a closed popup). */
    pending?: boolean;
}

export interface ReferencesResult {
    handle: string;
    edges: ReferenceEdge[];
    incomingTruncated?: boolean;
}

/** `Resource.list`: the keys the in-app key box suggests, in its order. */
export interface ResourceListResult {
    prop: string;
    valueType: string;
    keys: string[];
    /** Some dictionaries could not be read, so keys may be missing. */
    partial: boolean;
}

/** `Binding.walk` with a proposed `path`: whether it resolves against the DataContext, in the window's words. */
export interface BindingPathCheck {
    state?: string;
    resolves?: boolean;
    verdict?: string;
    reason?: string;
}

// ---------------------------------------------------------------------------
// Microsoft.UI.Reactor
// ---------------------------------------------------------------------------

/** One Reactor element in `VisualTree.enumerate` annotations, keyed to the WinUI control it produced. */
export interface ReactorNode {
    handle: string;
    parent?: string;
    /** Element kind (`Button`, `Stack`) or `Component` for a component's host control. */
    element: string;
    key?: string;
    /** Index into {@link ReactorAnnotations.files}. */
    file?: number;
    line?: number;
    column?: number;
    /** The C# variable the element was assigned to, shown like an x:Name. */
    name?: string;
    component?: { kind?: string; name: string; type?: string };
    /** Set on a window's root element: the component Reactor mounted there. */
    host?: { kind?: string; root?: { kind?: string; name: string; type?: string } };
}

export interface ReactorAnnotations {
    present: boolean;
    agent: 'ok' | 'absent' | 'unavailable';
    version?: string;
    reason?: string;
    nodes?: ReactorNode[];
    files?: string[];
}

/** A WinUI property the element's C# sets, as a record property or a modifier. */
export interface ReactorOwnedValue {
    name?: string;
    modifier?: string;
    property: string;
    value?: string;
    redacted?: boolean;
}

export interface ReactorHandlerInfo {
    event: string;
    method: string;
    signature?: string;
    invokable: boolean;
    needsValue?: boolean;
    file?: string;
    line?: number;
}

export interface ReactorElementResult {
    state: 'ok' | 'absent' | 'unavailable';
    reason?: string;
    tagged?: boolean;
    element?: string;
    file?: string;
    fileOnDisk?: string;
    line?: number;
    column?: number;
    component?: { name: string };
    owner?: string;
    props?: ReactorOwnedValue[];
    modifiers?: ReactorOwnedValue[];
    themeBindings?: { property: string; resourceKey: string }[];
    handlers?: ReactorHandlerInfo[];
}

export interface ReactorCodeLocation {
    file?: string;
    fileOnDisk?: string;
    line?: number;
    column?: number;
    method?: string;
    stale?: boolean;
}

export interface ReactorHookInfo {
    index: number;
    kind: string;
    name?: string;
    type?: string;
    value?: string;
    redacted?: boolean;
    context?: string;
    editable?: boolean;
}

export interface ReactorComponentResult {
    state: 'ok' | 'none' | 'absent' | 'unavailable';
    reason?: string;
    /** With state `none`: the window shows Reactor's error screen instead of its root, and `reason` says why. */
    errorScreen?: boolean;
    exact?: boolean;
    component?: { name: string; kind?: string; isRoot?: boolean };
    declared?: ReactorCodeLocation;
    definition?: ReactorCodeLocation;
    props?: { type?: string; values?: { name: string; value: string }[] };
    hooks?: ReactorHookInfo[];
    contexts?: { name: string; value: string }[];
}

/** The answer of Reactor.setState and Reactor.invokeHandler. */
export interface ReactorWriteResult {
    state: 'ok' | 'refused' | 'threw' | 'absent' | 'unavailable';
    code?: string;
    reason?: string;
    indeterminate?: boolean;
    exception?: string;
    message?: string;
}

/** A Reactor state change, render, unmount or error; the panel only needs to know something changed. */
export interface ReactorChangedEvent {
    kind: string;
    component?: string;
    origin?: string | null;
}
