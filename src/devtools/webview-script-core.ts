/**
 * Webview script fragment: constants, shared state, element handles, persistence and the status line.
 * All fragments are slices of one IIFE sharing the state and el objects declared here, so this goes first.
 * The strings end up inside another template literal, so they must not contain a backtick or a dollar-brace.
 */

export const CORE_FRAGMENT = `
    const vscode = acquireVsCodeApi();

    const ROW_HEIGHT = 22;
    const OVERSCAN = 8;
    const INDENT_PX = 14;

    /** Coalescing window for caption reads while the tree is being scrolled. */
    const PREVIEW_DEBOUNCE_MS = 90;
    /** Cap on caption re-reads per refresh while filtering a large tree. */
    const MAX_FILTER_PREVIEWS = 600;
    /** Pause after the last arrow key before the selection loads its properties. */
    const KEY_SELECT_DELAY_MS = 250;
    // Cap on remembered pre-edit values; each one is a few bytes of text.
    const MAX_EDITED = 500;

    /** Editors are suppressed for these kinds regardless of mutation posture. */
    const READONLY_EDIT_KINDS = new Set(['', 'none', 'readonly', 'readOnly']);

    /* ── Property curation ──────────────────────────────────────────────
       Ports of the native window's DevToolsRead_IsCoreProp (DevToolsRead.cpp) and PropGroupIndex /
       PropRowIsRendered (DevToolsWindow.PropsLayout.inc); change both together or the panels drift. */

    /** Shown by default even when untouched. Deliberately NOT the union of the
        group tables below — the native core list is its own, shorter set. */
    const CORE_PROPS = new Set([
        'Text', 'Content', 'Foreground', 'Background', 'Visibility',
        'HorizontalAlignment', 'VerticalAlignment', 'Margin', 'Padding',
        'Opacity', 'Width', 'Height', 'FontSize',
        'IsEnabled',
        'DataContext',
        'MinWidth', 'MaxWidth', 'MinHeight', 'MaxHeight', 'BorderThickness',
        'RenderTransform',
    ]);

    const PROP_GROUPS = [
        { title: 'Layout', names: new Set(['Width', 'Height', 'Margin', 'Padding', 'HorizontalAlignment',
            'VerticalAlignment', 'MinWidth', 'MinHeight', 'MaxWidth', 'MaxHeight', 'Grid.Row', 'Grid.Column']) },
        { title: 'Appearance', names: new Set(['Foreground', 'Background', 'BorderBrush', 'BorderThickness',
            'Opacity', 'Visibility', 'CornerRadius', 'Fill', 'Stroke']) },
        { title: 'Text', names: new Set(['Text', 'Content', 'FontSize', 'FontFamily', 'FontWeight',
            'FontStyle', 'CharacterSpacing', 'TextWrapping']) },
        // Behavior is its own open group because "Other" is collapsed by
        // default, and IsEnabled — the curated set's one boolean — would
        // otherwise be unreachable without expanding a section called "Other".
        { title: 'Behavior', names: new Set(['IsEnabled', 'IsChecked', 'IsReadOnly', 'IsTabStop',
            'IsHitTestVisible']) },
        { title: 'Other', names: new Set() },
    ];

    const SET_VIEW_GROUPS = ['Authored on this element', 'From a style'];

    /** Groups closed on first paint. Everything else starts open. */

    const STYLE_SOURCES = new Set(['Style', 'Built-in style']);

    const state = {
        roots: [],
        /** Handles of expanded nodes. */
        expanded: new Set(),
        /** Flattened visible rows: { node, depth, hasChildren }. */
        rows: [],
        /**
         * Row captions keyed by handle, filled in lazily for visible rows.
         * A caption is a live read of the element, so the tree asks only for
         * what is on screen rather than for every node it knows about.
         */
        previews: Object.create(null),
        /** Handles already asked for, so scrolling does not re-ask. */
        previewsAsked: new Set(),
        selected: null,
        focused: null,
        filter: '',
        authored: true,
        picking: false,
        focusTracking: false,
        /** Size & spacing starts collapsed for every element, as the window's expander does. */
        layoutOpen: false,
        view: 'tree',
        caps: { canEdit: false, canPick: false, canHighlight: false },
        properties: null,
        /** Property names whose expansion card is open. */
        openProps: new Set(),
        /** 'computed' shows resolved values; 'set' shows only what was written. */
        propView: 'computed',
        /** Escape hatch past the curated subset. */
        propShowAll: false,
        /** Tree height in the stacked layout, once the user drags the sash. */
        treeHeight: undefined,
        /** Tree width side by side, once the user drags the sash. */
        treeWidth: undefined,
        /** A new filter's first match has yet to be scrolled to. */
        seekFilterMatch: false,
        /** A tree has arrived on this page, so it no longer opens its levels on its own. */
        treeSeen: false,
        /** Free-text filter over property name, value and authored markup. */
        propFilter: '',
        /** Handle the breadcrumb expansion belongs to, and whether it is open. */
        crumbFor: null,
        crumbOpen: false,
        /** Staged-but-unapplied edits, keyed by property name. */
        staged: Object.create(null),
        /** Applied editor kind, keyed by property name. */
        applied: Object.create(null),
        /** Original values for session edits, keyed by handle|name. */
        edited: Object.create(null),
        /** Value source before a pending Clear value, keyed by handle|name. */
        clearing: Object.create(null),
        /** The selected element's bindings that fail, from bindingHealth. */
        brokenBindings: { handle: null, names: new Set() },
        /** Why the app refused the last write, keyed by handle|name; shown under the editor. */
        editErrors: Object.create(null),
        /** Binding diagnoses, keyed by property name. */
        bindings: Object.create(null),
        /** Resource-key suggestions, keyed by property name. */
        resources: Object.create(null),
        /** Keys assigned this session, keyed by handle|name; the engine still reports the authored key. */
        assigned: Object.create(null),
        /** The path a binding editor starts with, keyed by property name (set by Switch to {Binding}). */
        bindingSeed: Object.create(null),
        /** Key type and binding mode picked in an open editor, kept across re-renders; keyed by handle|name. */
        editorChoice: Object.create(null),
        /** Resource.list answers, keyed by handle|name. */
        resourceKeys: Object.create(null),
        /** Full-tree matches for a filter Just my XAML left empty: { query, count }. */
        hiddenMatches: null,
        /** The last Binding.walk verdict for a typed path, keyed by handle|name. */
        pathVerdict: Object.create(null),
        /** Pending path check, so typing restarts the wait instead of queuing checks. */
        pathTimer: null,
        /** Why the last Reactor state edit or handler run did not take, for the element it was on. */
        reactorProblem: null,
        /** Resource or binding edits awaiting the app's answer, with the key assigned before each. */
        editsInFlight: Object.create(null),
        /** Last test value written through a binding, per element and property: target and old value. */
        sourceWrites: Object.create(null),
        /** A binding install the app refused, per element and property: the path and the app's reason. */
        bindingProblem: Object.create(null),
        comments: [],
        /** Why the saved comment store cannot be read or written, when it cannot. */
        commentStoreError: '',
        /** The comment box open under Source: { handle, editing, status }. */
        commentBox: null,
        /** Unsaved comment text by element handle, kept when the selection moves on. */
        commentDrafts: {},
        commentRequest: 0,
        /** The comment save awaiting the host: { requestId, handle }. */
        commentSaving: null,
        surfaces: [],
        layout: null,
        restoreConfirm: null,
        restoreConfirmScope: '',
        /** Properties whose edit record was dropped because the app changed them since. */
        appChanged: {},
        restoreConfirmDisclosure: '',
        /** Set once the host was asked for every tree level; it keeps them from then on. */
        fullTreeRequested: false,
    };

    const el = {
        status: document.getElementById('status'),
        statusText: document.getElementById('status-text'),
        statusDismiss: document.getElementById('status-dismiss'),
        pick: document.getElementById('btn-pick'),
        focusBtn: document.getElementById('btn-focus'),
        jmx: document.getElementById('btn-jmx'),
        tabTree: document.getElementById('tab-tree'),
        tabComments: document.getElementById('tab-comments'),
        commentsBadge: document.getElementById('comments-badge'),
        surface: document.getElementById('surface'),
        focusNotice: document.getElementById('focus-notice'),
        treeNotice: document.getElementById('tree-notice'),
        headlessNotice: document.getElementById('headless-notice'),
        showToolbar: document.getElementById('btn-show-toolbar'),
        filter: document.getElementById('filter'),
        filterStatus: document.getElementById('filter-status'),
        treeHeader: document.getElementById('tree-header'),
        treeViewport: document.getElementById('tree-viewport'),
        treeControls: document.getElementById('tree-controls'),
        treePanel: document.getElementById('tree-panel'),
        treeSizer: document.getElementById('tree-sizer'),
        treePane: document.getElementById('tree-pane'),
        commentsViewport: document.getElementById('comments-viewport'),
        commentsHost: document.getElementById('comments-host'),
        propsViewport: document.getElementById('props-viewport'),
        propsHeader: document.getElementById('props-header'),
        propsControls: document.getElementById('props-controls'),
        pviewComputed: document.getElementById('pview-computed'),
        pviewSet: document.getElementById('pview-set'),
        propFilter: document.getElementById('prop-filter'),
        propCount: document.getElementById('prop-count'),
    };

    // ───────────────────────── persistence ─────────────────────────

    const persisted = vscode.getState();
    if (persisted) {
        state.expanded = new Set(persisted.expanded || []);
        state.filter = persisted.filter || '';
        state.authored = persisted.authored !== false;
        state.propView = persisted.propView === 'set' ? 'set' : 'computed';
        state.propShowAll = persisted.propShowAll === true;
        state.treeHeight = typeof persisted.treeHeight === 'number' ? persisted.treeHeight : undefined;
        state.treeWidth = typeof persisted.treeWidth === 'number' ? persisted.treeWidth : undefined;
        state.identity = persisted.identity;
        el.filter.value = state.filter;
    }
    setPressed(el.jmx, state.authored);

    function persist() {
        vscode.setState({
            expanded: Array.from(state.expanded),
            filter: state.filter,
            authored: state.authored,
            propView: state.propView,
            propShowAll: state.propShowAll,
            treeHeight: state.treeHeight,
            treeWidth: state.treeWidth,
            identity: state.identity,
        });
    }

    function setPressed(button, on) {
        button.setAttribute('aria-pressed', on ? 'true' : 'false');
        button.classList.toggle('active', !!on);
    }

    // ───────────────────────── status ─────────────────────────

    /** A recoverable error is a failed request; the next answer from the app clears it. */
    let statusRecoverable = false;
    /** A note about the current selection; it goes when the selection does. */
    let statusSelectionNote = false;
    let statusTimer = null;
    function setStatus(text, kind, recoverable, selectionNote) {
        // A newer message replaces a passing one, so that one's timer must not clear it.
        if (statusTimer) { clearTimeout(statusTimer); statusTimer = null; }
        statusRecoverable = !!recoverable;
        statusSelectionNote = !!selectionNote;
        if (!text) {
            el.status.className = 'status hidden';
            el.statusText.textContent = '';
            return;
        }
        el.status.className = 'status ' + (kind || 'info');
        el.statusText.textContent = text;
    }

    /** A passing confirmation, gone after a moment unless something else is shown first. */
    function flashStatus(text, ms) {
        setStatus(text, 'info');
        statusTimer = setTimeout(function () { statusTimer = null; setStatus(''); }, ms);
    }

    function clearRecoveredStatus() {
        if (statusRecoverable) { setStatus(''); }
    }

    function clearSelectionNote() {
        if (statusSelectionNote) { setStatus(''); }
    }
`;
