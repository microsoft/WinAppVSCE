/**
 * Styles for the WinUI DevTools webview, all in `--vscode-*` custom properties so they track the theme
 * (including High Contrast). Form controls come from `src/shared/webview-controls.ts` so this panel and
 * the manifest editor stay identical; only geometry is overridden here.
 */

import { getSharedControlStyles } from '../shared/webview-controls';

export function getDevToolsStyles(nonce: string): string {
    return /*html*/`<style nonce="${nonce}">
* { box-sizing: border-box; }

${getSharedControlStyles({
    fieldSelectors: ['.filter', '.prop-filter', '.pfield', '.comment-box-text', '.pdrop-btn'],
    primaryButtonSelectors: ['.pbtn.primary'],
    secondaryButtonSelectors: ['.pbtn'],
    colorSwatchSelectors: ['.pswatch'],
    includeDropdownMenu: true,
})}

html, body {
    height: 100%;
    margin: 0;
    padding: 0;
    overflow: hidden;
    font-family: var(--vscode-font-family);
    font-size: var(--vscode-font-size);
    color: var(--vscode-foreground);
    background-color: var(--vscode-editor-background);

    /* Tree column geometry. The divider drags wider or back, but never below the floor,
       because narrower widths produced an unreadable tree. */
    --tree-width: 380px;
    --tree-width-min: 300px;

    /* Property name column. Fixed so values form a straight vertical edge, but wide enough for dotted
       attached-property names, which used to truncate. Widens again when there is room. */
    --pname-width: 164px;
}

@media (min-width: 900px) {
    html, body { --pname-width: 210px; }
}

body { display: flex; flex-direction: column; }

/* ───────── View tabs (Visual tree / Comments) ─────────
   Mirrors the native RadioButton tab strip. The open-comment badge stays hidden at zero
   so "no comments" reads as absence. */

.view-tabs {
    display: flex;
    gap: 2px;
    margin: 6px 8px 0 8px;
    border-bottom: 1px solid var(--vscode-panel-border);
    flex: 0 0 auto;
}

.view-tab {
    position: relative;
    display: inline-flex;
    align-items: center;
    gap: 6px;
    padding: 6px 11px 7px 11px;
    border: none;
    border-radius: 4px 4px 0 0;
    background: transparent;
    color: var(--vscode-descriptionForeground);
    font-family: inherit;
    font-size: 12px;
    cursor: pointer;
}

.view-tab:hover { background: var(--vscode-toolbar-hoverBackground); }
.view-tab:focus-visible { outline: 1px solid var(--vscode-focusBorder); outline-offset: -1px; }

.view-tab[aria-selected="true"] {
    color: var(--vscode-foreground);
    font-weight: 600;
}

.view-tab[aria-selected="true"]::after {
    content: '';
    position: absolute;
    left: 8px;
    right: 8px;
    bottom: 0;
    height: 2px;
    border-radius: 1px;
    background: var(--vscode-focusBorder);
}

.tab-badge {
    min-width: 18px;
    height: 16px;
    padding: 0 5px;
    border-radius: 8px;
    background: var(--vscode-activityBarBadge-background);
    color: var(--vscode-activityBarBadge-foreground);
    font-size: 10px;
    font-weight: 600;
    line-height: 16px;
    text-align: center;
}

/* ───────── Controls row ───────── */

.controls {
    display: flex;
    align-items: center;
    gap: 8px;
    margin: 8px 8px 4px 8px;
    flex: 0 0 auto;
}

/* 32x32 square icon buttons with the native "on" accent rule along the bottom
   edge, which survives High Contrast where a background fill would not. */
.icon-btn {
    position: relative;
    width: 32px;
    height: 32px;
    flex: 0 0 auto;
    padding: 0;
    border: 1px solid transparent;
    border-radius: 4px;
    background: transparent;
    color: var(--vscode-foreground);
    cursor: pointer;
}

.icon-btn:hover:not(:disabled) { background: var(--vscode-toolbar-hoverBackground); }
.icon-btn:disabled { opacity: 0.4; cursor: default; }
.icon-btn:focus-visible { outline: 1px solid var(--vscode-focusBorder); outline-offset: -1px; }

.glyph {
    font-family: 'Segoe Fluent Icons', 'Segoe MDL2 Assets', var(--vscode-font-family);
    font-size: 14px;
    line-height: 1;
}

.on-rule {
    position: absolute;
    left: 50%;
    bottom: 4px;
    width: 16px;
    height: 2px;
    margin-left: -8px;
    border-radius: 1px;
    background: var(--vscode-focusBorder);
    display: none;
}

.icon-btn[aria-pressed="true"] .on-rule { display: block; }

/* Now a wrapper around a shared dropdown, so it carries only layout. */
.surface {
    margin: 0 8px 4px 8px;
    flex: 0 0 auto;
}
.surface .pdrop { display: block; }

.focus-notice {
    margin: 0 8px 4px 8px;
    padding: 6px 8px;
    border-radius: 4px;
    background: var(--vscode-editorWidget-background);
    color: var(--vscode-descriptionForeground);
    font-size: 11px;
    flex: 0 0 auto;
}

/* The node-count header above the tree, matching the native caption style. */
.tree-header {
    margin: 4px 4px 10px 4px;
    font-size: 11px;
    letter-spacing: 0.06em;
    color: var(--vscode-descriptionForeground);
}

.comments-viewport {
    flex: 1 1 auto;
    overflow-y: auto;
    padding: 8px;
}

.hidden { display: none !important; }

/* Geometry only; colour, border and focus come from the shared controls. The filter lives in
   the .controls row, so it must be targeted there (a .toolbar prefix matched nothing). */
.controls .filter {
    flex: 1 1 auto;
    min-width: 60px;
}

/* ───────── Status banner ───────── */

.status {
    flex: 0 0 auto;
    display: flex;
    align-items: flex-start;
    gap: 8px;
    padding: 4px 10px;
    font-size: 0.9em;
    border-bottom: 1px solid var(--vscode-panel-border);
}

.status.hidden { display: none; }
.pfield-multiline { resize: vertical; min-height: 3.2em; max-height: 160px; font-family: inherit; }
.status-text { flex: 1 1 auto; min-width: 0; }
.status-dismiss {
    flex: 0 0 auto;
    background: none;
    border: none;
    padding: 2px;
    color: inherit;
    cursor: pointer;
    font-family: 'Segoe Fluent Icons', 'Segoe MDL2 Assets';
    font-size: 10px;
    line-height: 1;
}
.status-dismiss::before { content: '\\E711'; }
.status-dismiss:hover { background: var(--vscode-toolbar-hoverBackground); }
.status-dismiss:focus-visible { outline: 1px solid var(--vscode-focusBorder); }
.status.info { background: var(--vscode-editorInfo-background, transparent); }
.status.warn {
    background: var(--vscode-inputValidation-warningBackground);
    border-bottom-color: var(--vscode-inputValidation-warningBorder);
}
.status.error {
    background: var(--vscode-inputValidation-errorBackground);
    border-bottom-color: var(--vscode-inputValidation-errorBorder);
}

/* ───────── Split layout ───────── */

.split {
    flex: 1 1 auto;
    display: flex;
    min-height: 0;
}

.pane {
    display: flex;
    flex-direction: column;
    min-width: 0;
    min-height: 0;
}

/* The tree pane is a fixed column that may shrink to its floor but never below, or type names
   truncate. Properties keeps room for its values; in a panel too narrow for both, it takes what the
   tree's floor leaves, so the row never overflows and clips its own content. */
#tree-pane {
    flex: 0 1 var(--tree-width);
    min-width: var(--tree-width-min);
}

#props-pane {
    flex: 1 1 0;
    min-width: min(360px, calc(100% - var(--tree-width-min) - 4px));
    border: 1px solid var(--vscode-panel-border);
    border-right: none;
    border-bottom: none;
    border-radius: 8px 0 0 0;
    background: var(--vscode-editorWidget-background);
}

.pane-sash {
    flex: 0 0 4px;
    cursor: col-resize;
    touch-action: none;
}
.pane-sash:hover, .pane-sash:focus-visible, .pane-sash.dragging {
    outline: none;
    background: var(--vscode-sash-hoverBorder, var(--vscode-focusBorder));
}

/* Below this width the two panes cannot both be usable side by side, so they
   stack instead, with a sash between them to trade height. */
@media (max-width: 620px) {
    .split { flex-direction: column; }
    .pane-sash {
        display: block;
        flex: 0 0 6px;
        cursor: row-resize;
        touch-action: none;
    }
    .pane-sash:hover, .pane-sash:focus-visible, .pane-sash.dragging {
        outline: none;
        background: var(--vscode-sash-hoverBorder, var(--vscode-focusBorder));
    }
    .split.sized #tree-pane { flex: 0 0 var(--tree-height); min-height: 80px; }
    #tree-pane {
        flex: 1 1 auto;
        min-width: 0;
        min-height: 180px;
    }
    #props-pane {
        flex: 1 1 auto;
        min-width: 0;
        min-height: 160px;
        border-right: 1px solid var(--vscode-panel-border);
        border-radius: 8px 8px 0 0;
    }
}

.pane-header {
    flex: 0 0 auto;
    padding: 4px 10px;
    font-size: 0.85em;
    text-transform: uppercase;
    letter-spacing: 0.04em;
    color: var(--vscode-descriptionForeground);
    border-bottom: 1px solid var(--vscode-panel-border);
}

/* ───────── Virtualized tree ───────── */

/* The Visual tree tab's panel: its controls, notices and tree, laid out as the pane was before it. */
.tree-panel {
    flex: 1 1 auto;
    display: flex;
    flex-direction: column;
    min-height: 0;
}

.tree-viewport {
    flex: 1 1 auto;
    overflow-y: auto;
    /* Rows ellipsize instead of scrolling sideways: a horizontal scrollbar
       moves the whole tree off-screen to read one long label, and the label
       is already reachable through the row tooltip. */
    overflow-x: hidden;
    position: relative;
    outline: none;
    padding: 8px;
    font-family: 'Cascadia Mono', Consolas, var(--vscode-editor-font-family), monospace;
    font-size: 12px;
}

/* Sized to the full row count so the scrollbar reflects the whole tree
   while only the visible window is in the DOM. */
.tree-sizer { position: relative; width: 100%; }

.tree-row {
    position: absolute;
    left: 0;
    right: 0;
    height: 22px;
    display: flex;
    align-items: center;
    white-space: nowrap;
    cursor: pointer;
    padding-right: 8px;
}

.tree-row:hover { background: var(--vscode-list-hoverBackground); }
.tree-row.selected { background: var(--vscode-list-activeSelectionBackground); color: var(--vscode-list-activeSelectionForeground); }
.tree-row.selected .node-type, .tree-row.selected .node-name, .tree-row.selected .node-file, .tree-row.selected .node-preview { color: inherit; }

/* Every caret is the same icon glyph in a square, flex-centred box, so the
   ink sits in the middle and rotating it to "open" turns it in place. */
.twisty, .pchevron, .pdrop-chev {
    display: inline-flex;
    align-items: center;
    justify-content: center;
    font-family: 'Segoe Fluent Icons', 'Segoe MDL2 Assets', var(--vscode-font-family);
    font-size: 8px;
    line-height: 1;
    font-style: normal;
    user-select: none;
    transition: transform 100ms linear;
}
.twisty {
    flex: 0 0 16px;
    width: 16px;
    height: 16px;
    opacity: 0.8;
}
.twisty.open, .pchevron.open { transform: rotate(90deg); }
.twisty.leaf { visibility: hidden; }
/* Never shrinks, so rows at the same depth line up; deep trees narrow every level instead. */
.tree-row .prop-indent { flex: 0 0 auto; }

/* Rows never scroll sideways, so every caption part has to be able to shrink;
   without min-width:0 a flex item refuses to go below its text width.
   Colours mirror the native tree (accent type, secondary italic text) through theme tokens. */
/* When the row is narrow, the file shrinks first, then the caption, then the name; the type is the last to go. */
.node-type { flex: 0 1 auto; min-width: 0; overflow: hidden; text-overflow: ellipsis; color: var(--vscode-symbolIcon-interfaceForeground, var(--vscode-foreground)); }
.node-name { flex: 0 10 auto; min-width: 0; overflow: hidden; text-overflow: ellipsis; margin-left: 6px; color: var(--vscode-descriptionForeground); }
/* The element's own text, which is usually how a human recognizes the row. */
.node-preview { flex: 1 100 auto; min-width: 0; overflow: hidden; text-overflow: ellipsis; margin-left: 8px; font-style: italic; color: var(--vscode-descriptionForeground); }
.node-file { flex: 0 10000 auto; min-width: 0; overflow: hidden; text-overflow: ellipsis; margin-left: 8px; font-size: 0.85em; color: var(--vscode-descriptionForeground); }
/* A Reactor list item's key, as the native tree shows it. */
.node-key { flex: 0 0 auto; margin-left: 6px; font-size: 0.85em; color: var(--vscode-descriptionForeground); }

.tree-empty, .props-empty {
    padding: 12px 10px;
    color: var(--vscode-descriptionForeground);
}

/* ───────── Property grid ─────────
   Mirrors the native row metrics: 14px chevron, FIXED 126px monospace name column, star value
   column. The fixed width is load-bearing: it keeps values on a straight vertical edge. */

.props-header {
    flex: 0 0 auto;
    /* A long component or an open Size & spacing scrolls here, so the property list stays reachable. */
    max-height: 55vh;
    overflow-y: auto;
    padding: 12px 14px 0 14px;
}

.props-header:empty { padding: 0; }

.props-controls {
    flex: 0 0 auto;
    display: flex;
    align-items: center;
    gap: 8px;
    padding: 8px 14px;
}

/* Segmented Computed/Set switch, matching the native toggle pair. */
.pview-toggle { display: inline-flex; flex: 0 0 auto; }

.pview-btn {
    padding: 3px 10px;
    border: 1px solid var(--vscode-input-border, var(--vscode-panel-border));
    background: transparent;
    color: var(--vscode-descriptionForeground);
    font-family: inherit;
    font-size: 12px;
    cursor: pointer;
}
.pview-btn:first-child { border-radius: 4px 0 0 4px; }
.pview-btn:last-child { border-radius: 0 4px 4px 0; margin-left: -1px; }
.pview-btn:hover:not(.active) { background: var(--vscode-toolbar-hoverBackground); }
.pview-btn:focus-visible { outline: 1px solid var(--vscode-focusBorder); outline-offset: -1px; z-index: 1; }
.pview-btn.active {
    background: var(--vscode-inputOption-activeBackground);
    border-color: var(--vscode-inputOption-activeBorder);
    color: var(--vscode-inputOption-activeForeground);
}

.prop-filter { flex: 1 1 auto; min-width: 8em; }

/* An icon glyph's own picture, beside its U+ code. */
.pglyph { margin-left: 6px; font-family: 'Segoe Fluent Icons', 'Segoe MDL2 Assets'; font-style: normal; }

.prop-count {
    flex: 0 1 auto;
    min-width: 0;
    overflow: hidden;
    text-overflow: ellipsis;
    font-size: 11px;
    color: var(--vscode-descriptionForeground);
    white-space: nowrap;
}

.props-viewport {
    flex: 1 1 auto;
    overflow: auto;
    padding: 0 14px 14px 14px;
}

.prop-source {
    padding: 0 0 8px 0;
    margin-bottom: 6px;
    border-bottom: 1px solid var(--vscode-panel-border);
}
.prop-source-action { margin-left: 8px; font-size: 11px; }
.prop-references {
    padding: 0 0 8px 0;
    margin-bottom: 6px;
    border-bottom: 1px solid var(--vscode-panel-border);
}
.pref { font-size: 12px; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; user-select: text; }
.pref.pending { color: var(--vscode-descriptionForeground); }
.pref.cycle { color: var(--vscode-editorWarning-foreground); }
.pwit-who { margin-top: 4px; font-size: 11px; color: var(--vscode-descriptionForeground); }
.prop-source-code { margin-top: 2px; font-family: var(--vscode-editor-font-family); font-size: 12px; white-space: pre-wrap; overflow-wrap: anywhere; user-select: text; }
.prop-reactor {
    padding: 0 0 8px 0;
    margin-bottom: 6px;
    border-bottom: 1px solid var(--vscode-panel-border);
}
.preact-line { font-size: 12px; overflow-wrap: anywhere; user-select: text; }
.preact-heading { margin-top: 6px; font-weight: 600; }
.preact-dim { color: var(--vscode-descriptionForeground); }
.preact-caution { margin-top: 4px; color: var(--vscode-editorWarning-foreground); }
.preact-edit { display: flex; align-items: center; gap: 6px; font-size: 12px; margin: 2px 0; }
.preact-edit > span { flex: 0 1 auto; min-width: 0; overflow-wrap: anywhere; }
.preact-edit > .pfield { flex: 1 1 80px; min-width: 60px; }
.prow-line { cursor: pointer; }

/* Group heading. A label, not a control: categories no longer collapse, so it
   carries no caret, no hover affordance and no focus ring. */
.pgroup {
    display: flex;
    align-items: center;
    gap: 6px;
    width: 100%;
    margin: 10px 0 3px 0;
    padding: 2px 4px;
    border: none;
    background: transparent;
    color: var(--vscode-descriptionForeground);
    font-family: inherit;
    font-size: 10px;
    letter-spacing: 0.06em;
    text-transform: uppercase;
    text-align: left;
}

.pgroup-count {
    margin-left: auto;
    font-size: 10px;
}

/* The "Show all N properties" escape hatch, styled as a link rather than a
   button so it reads as secondary to the rows above it. */
.plink {
    display: inline-block;
    margin: 10px 0 0 4px;
    padding: 0;
    border: none;
    background: transparent;
    color: var(--vscode-textLink-foreground);
    font-family: inherit;
    font-size: 12px;
    text-align: left;
    cursor: pointer;
}
.plink:hover { color: var(--vscode-textLink-activeForeground); text-decoration: underline; }
.plink:focus-visible { outline: 1px solid var(--vscode-focusBorder); outline-offset: 1px; }

.prow-line {
    display: grid;
    grid-template-columns: 14px var(--pname-width) 1fr;
    column-gap: 8px;
    min-height: 22px;
    padding: 1px 4px;
    align-items: center;
}

.prow-line:hover { background: var(--vscode-list-hoverBackground); }

.pchevron {
    width: 14px;
    height: 14px;
    padding: 0;
    border: none;
    background: transparent;
    color: var(--vscode-foreground);
    cursor: pointer;
}
.pchevron.leaf { visibility: hidden; }
.pchevron:focus-visible { outline: 1px solid var(--vscode-focusBorder); }

.pname {
    font-family: Consolas, 'Cascadia Mono', monospace;
    font-size: 12px;
    white-space: nowrap;
    overflow: hidden;
    text-overflow: ellipsis;
}

.pvalue-cell { display: flex; align-items: center; min-width: 0; }

/* Status only — kept outside the value button so assistive tech cannot turn
   the changed marker into the button's action. */
.pdot {
    margin: 0 5px 0 2px;
    font-size: 10px;
    color: var(--vscode-charts-blue, var(--vscode-focusBorder));
}

.pvalue {
    flex: 1 1 auto;
    min-width: 0;
    min-height: 22px;
    padding: 0 2px;
    border: none;
    background: transparent;
    color: var(--vscode-foreground);
    font-family: Consolas, 'Cascadia Mono', monospace;
    font-size: 12px;
    text-align: left;
    white-space: nowrap;
    overflow: hidden;
    text-overflow: ellipsis;
    cursor: pointer;
}
.pvalue:focus-visible { outline: 1px solid var(--vscode-focusBorder); outline-offset: -1px; }

/* The expansion card: a 2px accent stroke on the leading edge rather than a
   fill, so it survives High Contrast. */
.pexpand {
    margin: 1px 0 6px 22px;
    padding: 7px 9px 8px 9px;
    border-left: 2px solid var(--vscode-focusBorder);
    border-radius: 0 4px 4px 0;
    background: var(--vscode-editorWidget-background);
}

.pcap {
    margin: 0 0 3px 0;
    font-size: 10px;
    letter-spacing: 0.06em;
    color: var(--vscode-descriptionForeground);
}
.pcap.spaced { margin-top: 10px; }

/* Monospace and height only — the rest comes from the shared field styling. */
.pfield {
    width: 100%;
    min-height: 30px;
    font-family: Consolas, 'Cascadia Mono', monospace;
    font-size: 12px;
}

select.pfield { font-family: var(--vscode-font-family); }

/* Padding only — colour and focus come from the shared button styling. */
.pbtn { padding: 4px 10px; }
.prow-actions { display: flex; gap: 6px; margin-top: 8px; flex-wrap: wrap; }

/* Color editor: swatch + hex field + preset row. */
.pcolor { display: grid; grid-template-columns: auto 1fr; column-gap: 7px; row-gap: 6px; align-items: center; }
/* .pswatch sizing and border come from the shared controls module. */
.pcolor-presets { grid-column: 1 / -1; display: flex; flex-wrap: wrap; gap: 4px; }
.pcolor-preset {
    width: 18px;
    height: 18px;
    padding: 0;
    border: 1px solid var(--vscode-contrastBorder, var(--vscode-widget-border, var(--vscode-input-border, transparent)));
    border-radius: 3px;
    cursor: pointer;
    forced-color-adjust: none;
}
.pcolor-preset:focus-visible { outline: 1px solid var(--vscode-focusBorder); outline-offset: 1px; }
/* Transparent shows as a diagonal so it reads as "no color", not as the panel background. */
.pcolor-preset.transparent {
    background-image: linear-gradient(135deg, transparent 45%, var(--vscode-errorForeground) 45%, var(--vscode-errorForeground) 55%, transparent 55%);
}

/* Value picker built on the shared dropdown. The trigger is styled as a
   field (see fieldSelectors) so it matches the inputs it sits beside. */
.pdrop { display: block; }
.pdrop-btn {
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: 6px;
    width: 100%;
    text-align: left;
    cursor: pointer;
}
.pdrop-label { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.pdrop-chev { flex: 0 0 auto; width: 12px; height: 12px; opacity: 0.7; }
.pdrop .custom-dropdown-menu {
    left: 0;
    right: 0;
    min-width: 0;
    max-height: 260px;
    overflow-y: auto;
}

.pfields { display: flex; gap: 6px; flex-wrap: wrap; }
.pfields .pfield { width: 72px; min-width: 0; }

.pnote.perror { color: var(--vscode-errorForeground); }
.pnote {
    margin-top: 3px;
    font-size: 11px;
    color: var(--vscode-descriptionForeground);
}

/* Staged edit: a caution stroke, never a fill. */
.pstaged {
    margin-top: 8px;
    padding: 6px 8px 7px 8px;
    border-left: 2px solid var(--vscode-editorWarning-foreground);
    border-radius: 0 4px 4px 0;
}
.pstaged-head { font-size: 11px; font-weight: 600; }
.pstaged-body { font-size: 11px; color: var(--vscode-descriptionForeground); }

/* Binding diagnosis block. */
.pbind-grid {
    display: grid;
    grid-template-columns: 88px 1fr;
    column-gap: 8px;
    row-gap: 4px;
    font-size: 12px;
}
.pbind-key { color: var(--vscode-descriptionForeground); }
.pbind-bad { color: var(--vscode-errorForeground); }
.ppath-verdict { margin-top: 3px; }
.ppath-verdict.bad { color: var(--vscode-editorWarning-foreground); }
/* Provenance witnesses. Each is a leading hairline, matching the native
   "the app's source" / "DevTools, this session" / precedence-chain blocks. */
.pwit {
    margin-bottom: 4px;
    padding: 4px 0 4px 7px;
    border-left: 1px solid var(--vscode-panel-border);
}
.pwit.session { border-left-color: var(--vscode-descriptionForeground); }
.pwit-who { font-size: 10px; color: var(--vscode-descriptionForeground); }
.pwit-text {
    font-family: Consolas, 'Cascadia Mono', monospace;
    font-size: 11px;
    color: var(--vscode-descriptionForeground);
    white-space: pre-wrap;
}
.pwit-note { font-size: 10px; font-style: italic; color: var(--vscode-descriptionForeground); }
.pchain .pwit-text { white-space: pre; overflow: hidden; text-overflow: ellipsis; }
.pchain .pwit-text.winner { color: var(--vscode-foreground); }

.link {
    color: var(--vscode-textLink-foreground);
    cursor: pointer;
    text-decoration: none;
    background: none;
    border: none;
    padding: 0;
    font-family: inherit;
    font-size: inherit;
}
.link:hover { color: var(--vscode-textLink-activeForeground); text-decoration: underline; }
.link:focus-visible { outline: 1px solid var(--vscode-focusBorder); }

.badge.broken {
    background: transparent;
    color: var(--vscode-errorForeground);
    border: 1px solid var(--vscode-errorForeground);
}
.badge {
    display: inline-block;
    margin-left: 6px;
    padding: 0 4px;
    border-radius: 2px;
    font-size: 0.8em;
    background: var(--vscode-badge-background);
    color: var(--vscode-badge-foreground);
}

/* Value-precedence chain, winner first. Losing entries are struck through the
   same way a browser shows an overridden declaration. */
.chain { margin: 2px 0 0 0; padding: 0; list-style: none; }
.chain li { font-size: 11px; font-family: Consolas, 'Cascadia Mono', monospace; color: var(--vscode-descriptionForeground); }
.chain li.loser { text-decoration: line-through; opacity: 0.7; }
.chain li.winner { color: var(--vscode-foreground); }

/* ───────── Comments ───────── */

.comments-count {
    margin: 0 4px 6px;
    font-size: 12px;
    color: var(--vscode-descriptionForeground);
}
.comments-caption {
    margin: 10px 4px 6px;
    font-size: 11px;
    letter-spacing: 0.06em;
    color: var(--vscode-descriptionForeground);
}
.comments-offscreen {
    margin: 12px 4px 0;
    font-size: 11px;
    color: var(--vscode-descriptionForeground);
}
.comment { margin-bottom: 4px; border-radius: 4px; }
.comment-body {
    display: flex;
    gap: 8px;
    width: 100%;
    padding: 6px 8px;
    border: none;
    border-radius: 4px;
    background: transparent;
    color: inherit;
    font: inherit;
    text-align: left;
    cursor: pointer;
}
.comment-body:hover { background: var(--vscode-list-hoverBackground); }
.comment-body:focus-visible { outline: 1px solid var(--vscode-focusBorder); }
/* Filled while the element is on screen, hollow while it is not, as in the window. */
.comment-dot {
    flex: none;
    width: 8px;
    height: 8px;
    margin-top: 5px;
    border-radius: 50%;
    border: 1px solid var(--vscode-descriptionForeground);
}
.comment-dot.live { background: var(--vscode-focusBorder); border-color: var(--vscode-focusBorder); }
.comment-main { display: flex; flex-direction: column; min-width: 0; }
.comment-text {
    font-size: 13px;
    white-space: pre-wrap;
    overflow-wrap: anywhere;
    display: -webkit-box;
    -webkit-line-clamp: 2;
    -webkit-box-orient: vertical;
    overflow: hidden;
}
.comment.resolved .comment-text { text-decoration: line-through; color: var(--vscode-disabledForeground); }
.comment-meta { display: flex; flex-wrap: wrap; align-items: center; gap: 6px; margin-top: 3px; font-size: 11px; }
.comment-el { color: var(--vscode-descriptionForeground); }
.comment-where { color: var(--vscode-textLink-foreground); }
.comment-absent {
    padding: 0 5px;
    font-size: 10px;
    border: 1px solid var(--vscode-panel-border);
    border-radius: 3px;
    color: var(--vscode-descriptionForeground);
}
.comment-diagnostic {
    margin: 0 8px 2px 24px;
    font-size: 11px;
    color: var(--vscode-editorWarning-foreground, var(--vscode-descriptionForeground));
}
.comment-store-error {
    margin: 8px;
    font-size: 12px;
    color: var(--vscode-errorForeground);
}
.comment-actions { display: flex; gap: 10px; margin: 0 0 4px 24px; }
.comment-actions .plink { font-size: 11px; }

.props-actions { display: flex; gap: 6px; grid-column: 2; grid-row: 1 / span 2; align-self: start; }
.comment-box { display: flex; flex-direction: column; gap: 6px; margin: 6px 0 10px; }
.comment-box-text { width: 100%; min-height: 56px; max-height: 120px; resize: vertical; font-size: 12px; }
.comment-box-status { font-size: 11px; color: var(--vscode-descriptionForeground); }
.comment-card {
    display: grid;
    grid-template-columns: auto minmax(0, 1fr) auto auto;
    gap: 10px;
    align-items: start;
    margin: 6px 0 10px;
    padding: 10px 12px;
    border: 1px solid var(--vscode-panel-border);
    border-radius: 6px;
    background: var(--vscode-editorWidget-background);
}
.comment-card-icon {
    display: inline-flex;
    align-items: center;
    justify-content: center;
    width: 20px;
    height: 20px;
    border-radius: 50%;
    font-family: 'Segoe Fluent Icons', 'Segoe MDL2 Assets', var(--vscode-font-family);
    font-size: 10px;
    background: var(--vscode-button-background);
    color: var(--vscode-button-foreground);
}
.comment-card-text { font-size: 13px; white-space: pre-wrap; overflow-wrap: anywhere; }
.comment-card-meta { font-size: 11px; color: var(--vscode-descriptionForeground); word-break: break-all; }

.pbtn.needs-confirm { border-color: var(--vscode-editorWarning-foreground); }

/* Nested box model drawn like the in-app adorner: margin around padding around content, with each
   rect's edge values on the edge they describe. The side padding reserves room for those numbers. */
.lay-section { margin: 6px 0 4px 0; }
.lay-head {
    display: flex;
    align-items: center;
    gap: 4px;
    width: 100%;
    padding: 2px 0;
    border: none;
    background: transparent;
    color: var(--vscode-foreground);
    font-family: inherit;
    font-size: 12px;
    font-weight: 600;
    text-align: left;
    cursor: pointer;
}
.lay-head:focus-visible { outline: 1px solid var(--vscode-focusBorder); }
.lay-box {
    margin: 2px 0 10px 0;
    padding: 8px 9px;
    border: 1px dashed var(--vscode-panel-border);
    border-radius: 4px;
}
.lay-ring {
    position: relative;
    padding: 18px 26px;
    border: 1px solid var(--vscode-panel-border);
    border-radius: 3px;
}
.lay-ring.margin { border-color: #F2A03D; }
.lay-ring.padding { border-color: #3FBF6F; }
.lay-tag {
    position: absolute;
    top: 2px;
    left: 5px;
    font-size: 9px;
    letter-spacing: 0.06em;
    text-transform: uppercase;
    color: var(--vscode-descriptionForeground);
}
.lay-edge {
    position: absolute;
    font-family: Consolas, 'Cascadia Mono', monospace;
    font-size: 10px;
    color: var(--vscode-descriptionForeground);
}
.lay-edge.top { top: 3px; left: 50%; transform: translateX(-50%); }
.lay-edge.bottom { bottom: 3px; left: 50%; transform: translateX(-50%); }
.lay-edge.left { left: 5px; top: 50%; transform: translateY(-50%); }
.lay-edge.right { right: 5px; top: 50%; transform: translateY(-50%); }
.lay-core {
    padding: 10px 6px;
    text-align: center;
    font-family: Consolas, 'Cascadia Mono', monospace;
    font-size: 11px;
    border: 1px solid var(--vscode-focusBorder);
    border-radius: 3px;
}
.lay-facts { display: grid; grid-template-columns: auto 1fr; gap: 2px 10px; margin-top: 8px; font-size: 11px; }
.lay-facts dt { color: var(--vscode-descriptionForeground); }
.lay-facts dd { margin: 0; font-family: Consolas, 'Cascadia Mono', monospace; }
.lay-why { margin-top: 6px; font-size: 11px; color: var(--vscode-foreground); }

/* Identity header: what the selection is, then how you got to it. */
.props-identity { display: grid; grid-template-columns: 1fr auto; column-gap: 8px; margin-bottom: 6px; }
.props-identity > :not(.props-actions) { grid-column: 1; }
.props-identity:empty { display: none; }

.props-badge {
    display: flex;
    align-items: baseline;
    gap: 6px;
    font-size: 13px;
    font-weight: 600;
    color: var(--vscode-foreground);
}
.props-name {
    font-family: Consolas, 'Cascadia Mono', monospace;
    font-size: 12px;
    font-weight: 400;
    color: var(--vscode-descriptionForeground);
}

.props-crumbs {
    display: flex;
    align-items: baseline;
    flex-wrap: wrap;
    gap: 6px;
    margin-top: 2px;
    font-size: 11px;
    color: var(--vscode-descriptionForeground);
}
.props-crumb-trail { word-break: break-word; }
.props-crumb-toggle {
    border: none;
    padding: 0;
    background: transparent;
    color: var(--vscode-textLink-foreground);
    font-family: inherit;
    font-size: 11px;
    cursor: pointer;
    white-space: nowrap;
}
.props-crumb-toggle:hover { text-decoration: underline; }
.props-crumb-toggle:focus-visible { outline: 1px solid var(--vscode-focusBorder); outline-offset: 2px; }

.redacted { font-style: italic; opacity: 0.7; }

/* OS high contrast drops author backgrounds, which carried every on/selected
   state above. Restate them with outlines in system colours. */
@media (forced-colors: active) {
    .on-rule { background: Highlight; forced-color-adjust: none; }
    .icon-btn[aria-pressed="true"],
    .pview-btn.active { outline: 2px solid Highlight; outline-offset: -2px; }
    .tree-row.selected { outline: 1px solid Highlight; outline-offset: -1px; }
    .view-tab[aria-selected="true"] { text-decoration: underline; }
}

/* VS Code's own High Contrast themes keep backgrounds faint and mark state with the contrast border
   colours instead, as its lists and toggles do. */
body.vscode-high-contrast .tree-row.selected,
body.vscode-high-contrast-light .tree-row.selected {
    outline: 1px solid var(--vscode-list-focusOutline, var(--vscode-contrastActiveBorder));
    outline-offset: -1px;
}
body.vscode-high-contrast .tree-row:hover,
body.vscode-high-contrast-light .tree-row:hover {
    outline: 1px dashed var(--vscode-contrastActiveBorder);
    outline-offset: -1px;
}
body.vscode-high-contrast .pview-btn.active,
body.vscode-high-contrast-light .pview-btn.active,
body.vscode-high-contrast .icon-btn[aria-pressed="true"],
body.vscode-high-contrast-light .icon-btn[aria-pressed="true"] {
    outline: 2px solid var(--vscode-contrastActiveBorder);
    outline-offset: -2px;
    font-weight: 600;
}
</style>`;
}
