/**
 * Message contract between the DevTools panel host and its webview. The webview never talks to the
 * pipe; it posts intents and the host makes the protocol calls, so the owner token and socket stay
 * out of webview script and a compromised page cannot issue arbitrary mutations.
 */

import { PropertyRow, ReferencesResult, VisualNode } from './protocol';
import type { ReactorComponentView } from './reactor';

/** A visual tree node flattened for transfer, with children already resolved. */
export interface TreePayload {
    nodes: VisualNode[];
    /** True when the tree was filtered to app-authored elements. */
    authored: boolean;
    truncated?: boolean;
    /** Why the tree differs from what the toggles ask for, e.g. a raw-tree fallback. */
    notice?: string;
    /** The app uses Microsoft.UI.Reactor, so rows carry C# components and call sites. */
    reactor?: boolean;
    /** How many elements the whole tree has, loaded or not, when the engine says. */
    total?: number;
}

export interface SourceLocation {
    file: string;
    line?: number;
    column?: number;
    /** A Reactor element's C# call site, with the statement there. */
    csharp?: boolean;
    statement?: string;
    /** The XAML changed since the app was built, so the line is not known. */
    stale?: boolean;
}

export interface PropertiesPayload {
    handle: string;
    props: PropertyRow[];
    /** Resolved declaration site for the element itself, when known. */
    source?: SourceLocation;
    /** Why the element's authored values ({x:Bind}, {ThemeResource}) can't be shown, when they can't. */
    authoredNote?: string;
    /** Says the element was made from a DataTemplate, so a live edit changes this one item only. */
    templateNote?: string;
    /** False when the engine refuses mutations, so editors render read-only. */
    canEdit: boolean;
    /** Accessibility and XY focus links to or from the element, as the window's References section lists them. */
    references?: ReferencesResult;
    /** The Reactor component section, in a Reactor app. */
    reactor?: { component: ReactorComponentView; canEdit: boolean };
}

export interface StatusPayload {
    state: 'connecting' | 'connected' | 'disconnected' | 'error' | 'notice';
    message?: string;
    /** The error came from a request; it clears once the app answers again. */
    recoverable?: boolean;
    processId?: number;
    protocolVersion?: string;
    experimental?: boolean;
}

/** A UI comment captured against a live element. */
export interface CommentPayload {
    id: string;
    text: string;
    /** open | resolved | stale | dismissed, mirroring the engine's lifecycle. */
    status?: string;
    element?: string;
    automationId?: string;
    /** Set only while the commented element is on screen; a stale handle would select the wrong thing. */
    handle?: string;
    /** False for a comment that was never linked to an element's source. */
    anchored?: boolean;
    /** Declaration site of the commented element, when the engine still knows it. */
    file?: string;
    line?: number;
    /** True when the CLI matched the source weakly and wants a human check. */
    requiresConfirmation?: boolean;
    /** Why the comment could not be placed on one live element, in the CLI's words. */
    diagnostic?: string;
}

/** A one-line caption for a tree row, read live from the element. */
export interface PreviewPayload {
    handle: string;
    preview: string;
    automationId?: string;
    file?: string;
    line?: number;
}

/** One diagnosed binding, as reported by the managed binding agent. */
export interface BindingPayload {
    status?: string;
    ok?: boolean;
    /** Why the binding is not healthy, as the native window words it. */
    reason?: string;
    /** The engine saved this binding, so Restore can put it back after a literal replaces it. */
    captured?: boolean;
    source?: string;
    path?: string;
    mode?: string;
    value?: string;
    /** True for Native AOT and C++ apps, where no managed agent can attach. */
    unavailable?: boolean;
    message?: string;
}

/** A top-level window or island the app is rendering. */
export interface SurfacePayload {
    id: string;
    title?: string;
    active?: boolean;
}

/** The box model behind the layout adorner. Mirrors LayoutResult in the engine schema. */
export interface LayoutSize { w?: number; h?: number }
export interface LayoutPoint { x?: number; y?: number }
export interface LayoutPayload {
    handle: string;
    desired?: LayoutSize;
    render?: LayoutSize;
    actual?: LayoutSize;
    offset?: LayoutPoint;
    inParent?: LayoutPoint;
    parent?: {
        type?: string;
        handle?: string;
        orientation?: string;
        spacing?: string;
        padding?: string;
        w?: number;
        h?: number;
        childIndex?: number;
        childCount?: number;
    };
    grid?: { row?: string; column?: string; rowSpan?: string; columnSpan?: string };
}

/** Messages the extension host sends to the webview. */
export type ExtensionToWebviewMessage =
    | { type: 'status'; status: StatusPayload }
    | { type: 'tree'; tree: TreePayload }
    | { type: 'properties'; properties: PropertiesPayload }
    | { type: 'propertiesError'; handle: string; message: string }
    /** Which app and project this panel shows; kept in webview state so Reload Window can restore it. */
    | { type: 'identity'; processId?: number; sourceRoot: string }
    /** Which of an element's bindings fail, so their collapsed rows can say so. */
    | { type: 'bindingHealth'; handle: string; broken: string[] }
    /** Answers the webview's ping: the extension still receives this tab's messages. */
    | { type: 'pong' }
    /** The selected element left the app, so nothing is selected now. */
    | { type: 'selectionCleared'; handle: string }
    /** `message` is shown under the editor; resource and binding refusals have their own messages. */
    | { type: 'setPropertyFailed'; handle: string; name: string; message?: string }
    /** A resource or binding edit landed; `undoable` says whether Restore original can put it back. */
    | { type: 'editApplied'; handle: string; name: string; undoable: boolean; undoReason?: string }
    /** A test value reached the binding's source. There is no undo: the binding may point at another record by then. */
    | { type: 'sourceWritten'; handle: string; name: string; target?: string; before?: string | null }
    /** The app refused a test value; shown under it. */
    | { type: 'sourceWriteFailed'; handle: string; name: string; message: string }
    /** The app refused a binding install, such as a path that reads a secret; shown under the path. */
    | { type: 'bindingRefused'; handle: string; name: string; path: string; message: string }
    | { type: 'resourceKeys'; handle: string; name: string; keys: string[]; partial: boolean }
    | { type: 'bindingPathVerdict'; handle: string; name: string; path: string; resolves?: boolean; verdict: string }
    | { type: 'reactorEditResult'; handle: string; problem?: string }
    | { type: 'selectHandle'; handle: string; keepView?: boolean }
    | { type: 'showInspect' }
    | { type: 'showComments' }
    | { type: 'togglePick' }
    | { type: 'pickStateChanged'; armed: boolean }
    | { type: 'focusTrackingFailed'; message: string }
    | { type: 'treeInvalidated'; reason?: string }
    | { type: 'comments'; comments: CommentPayload[]; storeError?: string }
    | { type: 'previews'; previews: PreviewPayload[] }
    /** Captions are live text with no change event, so the host asks for them to be re-read. */
    | { type: 'refreshCaptions' }
    /** How many elements of the full tree match a filter that Just my XAML left with none. */
    | { type: 'hiddenMatches'; query: string; count: number }
    | { type: 'commentError'; message: string; requestId?: number }
    | { type: 'binding'; handle: string; name: string; binding: BindingPayload }
    | { type: 'bindingRestoreConfirm'; handle: string; name: string; scope?: string; disclosure?: string }
    | { type: 'resource'; handle: string; name: string; resource: { key: string; resolved?: string } }
    | { type: 'surfaces'; surfaces: SurfacePayload[] }
    | { type: 'layout'; layout: LayoutPayload }
    /** `notice` replaces the usual "Focus moved to" text; without a handle the selection stays where it is. */
    | { type: 'focusChanged'; handle?: string; label?: string; notice?: string }
    /** `id` is the saved comment's, so the pane can show a comment the engine could not place on its element. */
    | { type: 'commentAdded'; requestId: number; id?: string }
    | { type: 'capabilities'; canEdit: boolean; canPick: boolean; canHighlight: boolean }
    /** Headless: nothing is drawn in the app until its toolbar is shown. */
    | { type: 'headless'; on: boolean };

/** Messages the webview sends to the extension host. */
export type WebviewToExtensionMessage =
    | { type: 'ready'; authored?: boolean }
    /** Sent every few seconds; no pong means nothing answers this tab any more. */
    | { type: 'ping' }
    /** Shows the in-app toolbar, which ends headless mode. */
    | { type: 'showToolbar' }
    | { type: 'refreshTree'; authored: boolean }
    | { type: 'selectNode'; handle: string }
    | { type: 'hoverNode'; handle: string | undefined }
    | { type: 'expandNode'; handle: string }
    | { type: 'revealElement'; handle: string; keepView?: boolean }
    | { type: 'loadFullTree' }
    | { type: 'countHiddenMatches'; query: string }
    | { type: 'requestPreviews'; handles: string[] }
    | { type: 'togglePick'; armed: boolean }
    | { type: 'toggleFocusTracking'; armed: boolean }
    /** The Size & spacing section opened or closed; while open the host keeps its numbers current. */
    | { type: 'layoutExpanded'; handle: string; open: boolean }
    | { type: 'setSurface'; surface: string }
    | { type: 'loadComments' }
    | { type: 'commentsHidden' }
    /** With `id`, replaces that comment's text, as the window's Edit does. */
    | { type: 'addComment'; handle: string; text: string; requestId: number; id?: string }
    | { type: 'resolveComment'; id: string }
    | { type: 'deleteComment'; id: string }
    | { type: 'diagnoseBinding'; handle: string; name: string }
    | { type: 'restoreBinding'; handle: string; name: string; confirm?: boolean }
    | { type: 'resolveResource'; handle: string; name: string }
    | { type: 'goToSource'; file: string; line?: number; column?: number }
    | { type: 'revealSource'; file: string }
    | { type: 'copySourcePath'; file: string }
    | { type: 'setProperty'; handle: string; name: string; value: string; writeType?: string }
    | { type: 'clearProperty'; handle: string; name: string }
    | { type: 'assignResource'; handle: string; name: string; key: string; theme: boolean; firstEdit: boolean }
    | { type: 'installBinding'; handle: string; name: string; path: string; mode: string; firstEdit: boolean }
    | { type: 'writeSource'; handle: string; name: string; value: string }
    | { type: 'undoEdit'; handle: string; name: string }
    | { type: 'listResourceKeys'; handle: string; name: string }
    | { type: 'checkBindingPath'; handle: string; name: string; path: string }
    | { type: 'setReactorState'; handle: string; hook: number; value: string }
    | { type: 'runReactorHandler'; handle: string; event: string };
