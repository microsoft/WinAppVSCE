/**
 * Webview script fragment: the property grid (category curation, identity header and breadcrumb,
 * layout box, property rows). The editors those rows host live in the editors fragment.
 */

export const PROPERTIES_FRAGMENT = `
    // ───────────────────────── property grid ─────────────────────────

    /* ── Curation helpers (ports of the native predicates) ── */


    /** Unset, null and unreadable values are states the engine names; they are not editable text. */
    function valueIsMissing(prop) {
        return prop.valueState === 'unset' || prop.valueState === 'null' || prop.valueState === 'unresolved';
    }

    function shortType(type) {
        const name = String(type || '');
        return name.slice(name.lastIndexOf('.') + 1);
    }

    /** Computed properties the engine reports as values it could write, though nothing can set them. */
    const COMPUTED_PROPS = new Set(['ActualWidth', 'ActualHeight', 'ActualOffset', 'ActualSize', 'ActualTheme',
        'DesiredSize', 'RenderSize', 'DefaultStyleKey']);
    /** The value types the engine gives a writeType whenever the property is declared as one (DeriveWriteType). */
    const ENGINE_WRITE_TYPES = new Set(['Double', 'Single', 'Int32', 'Int64', 'Boolean', 'Thickness', 'CornerRadius',
        'Point', 'Vector3', 'Vector2']);

    /**
     * A guess until the engine reports read-only rows (winappCli#1571): a missing writeType also means a settable type
     * it can't name (Object, Style), so it counts only for a value type or enum it would name, or a computed property.
     */
    function isReadOnlyProp(prop) {
        if (prop.writeType) { return false; }
        if (COMPUTED_PROPS.has(prop.name)) { return true; }
        // An attached property is settable by design, though the engine may have no type for it (IsVirtualizing).
        if (String(prop.name).indexOf('.') !== -1) { return false; }
        return prop.editKind === 'enum' || ENGINE_WRITE_TYPES.has(shortType(prop.valueType));
    }

    /** A running animation or VisualState setter wins the precedence chain, covering any local value. */
    function animationWins(prop) {
        return prop.valueSource === 'Animation'
            || (prop.chain || []).some(function (entry) { return entry.winner && entry.source === 'Animation'; });
    }

    /** What shows once the animation ends: the next source in the chain, or '' when the chain names none. */
    function valueUnderAnimation(prop) {
        const entry = (prop.chain || []).find(function (e) { return !e.winner && e.source !== 'Animation'; });
        return entry && entry.value && !/^\\d{10,}$/.test(entry.value) ? entry.value : '';
    }

    /** What the row shows, as the native window does: Auto, (null) or the type instead of a sentinel. */
    function shownValue(prop) {
        if (prop.valueState === 'unset') { return 'Auto'; }
        if (prop.valueState === 'null') { return '(null)'; }
        if (prop.valueState === 'unresolved') { return shortType(prop.value || prop.valueType); }
        return glyphLabel(prop.value) || String(prop.value ?? '');
    }

    /** Icon-font text (Private Use Area) can't be drawn here; name it U+E721 as the native tree does. */
    function glyphLabel(value) {
        const text = String(value ?? '');
        if (!text || !/^[\\uE000-\\uF8FF]+$/.test(text)) { return ''; }
        return Array.from(text).map(function (c) { return 'U+' + c.charCodeAt(0).toString(16).toUpperCase(); }).join(' ');
    }

    /** A glyph is edited the way XAML writes it, &#xE721;. */
    function glyphMarkup(value) {
        if (!glyphLabel(value)) { return ''; }
        return Array.from(String(value)).map(function (c) { return '&#x' + c.charCodeAt(0).toString(16).toUpperCase() + ';'; }).join('');
    }

    /** XAML's character references become characters, as they would in markup; U+E8BB too for a glyph. */
    function decodeTypedText(prop, value) {
        let text = String(value).replace(/&#(x[0-9a-f]+|[0-9]+);/gi, function (all, code) {
            const n = code[0].toLowerCase() === 'x' ? parseInt(code.slice(1), 16) : parseInt(code, 10);
            return n > 0 && n <= 0x10FFFF ? String.fromCodePoint(n) : all;
        });
        const glyph = prop.name === 'Glyph' || !!glyphLabel(prop.value);
        if (glyph && /^\\s*(U\\+[0-9a-f]{4,6}\\s*)+$/i.test(text)) {
            text = text.trim().split(/\\s+/).map(function (code) { return String.fromCodePoint(parseInt(code.slice(2), 16)); }).join('');
        }
        return text;
    }

    function missingValuePlaceholder(prop) {
        if (prop.valueState === 'unset') { return 'not set - type a value'; }
        if (prop.valueState === 'null') { return 'null - type a value'; }
        if (prop.valueState === 'unresolved') { return shortType(prop.value || prop.valueType) + ' - type a value to replace it'; }
        return '';
    }

    function isCoreProp(name) { return CORE_PROPS.has(name); }

    /** Native SourceIsSetHere: written on this element, not inherited. */
    function sourceIsSetHere(source) {
        return source === 'Local' || source === 'Binding';
    }

    function isAuthored(prop) {
        return !!(prop.authoredKind && String(prop.authoredKind).length > 0);
    }

    /** DevTools wrote the value, but it is the authored resource again (Restore original reconnected it). */
    function resourceRestored(prop) {
        return prop.valueSource === 'DevTools' && !!prop.liveResourceKey && prop.liveResourceKey === prop.authoredKey
            && prop.liveResourceKind === prop.authoredKind;
    }

    /** DevTools wrote the authored literal back; the engine keeps calling it DevTools after a Clear value. */
    function literalRestored(prop) {
        return prop.valueSource === 'DevTools' && prop.authoredKind === 'literal'
            && prop.authored !== undefined && String(prop.value) === String(prop.authored);
    }

    /** Native OnlySetKeeps: a no-op outside the Set view. */
    function onlySetKeeps(prop) {
        if (state.propView !== 'set') { return true; }
        return sourceIsSetHere(prop.valueSource) || isAuthored(prop)
            || STYLE_SOURCES.has(prop.valueSource);
    }

    /** Native PropRowIsRendered. Order of the clauses is load-bearing. */
    function propRowIsRendered(prop) {
        if (!onlySetKeeps(prop)) { return false; }
        if (state.propView === 'set' || state.propShowAll || state.propFilter) { return true; }
        return isCoreProp(prop.name) || sourceIsSetHere(prop.valueSource) || isAuthored(prop);
    }

    /** The haystack the property filter searches: name, value and authored text. */
    function propLabel(prop) {
        return (String(prop.name || '') + ' ' + String(prop.value || '') + ' '
            + String(prop.authored || '')).toLowerCase();
    }

    function propMatchesFilter(prop) {
        if (!state.propFilter) { return true; }
        return propLabel(prop).indexOf(state.propFilter) !== -1;
    }

    /** Native PropGroupIndex. Unknown names, including attached properties
        such as AutomationProperties.*, fall through to "Other". */
    function propGroupIndex(prop) {
        if (state.propView === 'set') {
            return STYLE_SOURCES.has(prop.valueSource) && !isAuthored(prop) ? 1 : 0;
        }
        for (let i = 0; i < PROP_GROUPS.length - 1; i++) {
            if (PROP_GROUPS[i].names.has(prop.name)) { return i; }
        }
        return PROP_GROUPS.length - 1;
    }

    function groupTitle(index) {
        if (state.propView === 'set') { return SET_VIEW_GROUPS[index]; }
        return PROP_GROUPS[index].title;
    }

    function groupCount() { return state.propView === 'set' ? 2 : PROP_GROUPS.length; }

    /** Core first, then alphabetical within each partition. */
    function compareProps(a, b) {
        const ca = isCoreProp(a.name);
        const cb = isCoreProp(b.name);
        if (ca !== cb) { return ca ? -1 : 1; }
        return a.name < b.name ? -1 : (a.name > b.name ? 1 : 0);
    }

    /** True while the grid is rebuilt, so replaced editors do not commit. */
    let propsRendering = false;
    /** The element the grid currently shows, so a draft knows where it belongs. */
    let renderedHandle = null;

    /**
     * Rebuilds the grid. A half-typed value survives a rebuild of the same
     * element, and is saved to its own element when the selection moves on.
     */
    /** Editable boxes in the pane, including the Reactor state boxes in the header. */
    function draftBoxes() {
        return Array.from(el.propsHeader.querySelectorAll('[data-draft]'))
            .concat(Array.from(el.propsViewport.querySelectorAll('[data-draft]')));
    }

    /** Group sections and bodies are merged row by row; any other node is kept whole or replaced. */
    const MERGED_PARTS = new Set(['pgroup-section', 'pgroup-body']);

    /** Moves a fresh render into the pane, keeping each node that renders the same as before. */
    function keepUnchanged(live, built) {
        const fresh = Array.from(built.childNodes);
        const old = Array.from(live.childNodes);
        fresh.forEach(function (node, i) {
            const prev = old[i];
            if (!prev) { live.appendChild(node); return; }
            if (sameRender(prev, node)) { return; }
            if (MERGED_PARTS.has(node.className) && prev.className === node.className) { keepUnchanged(prev, node); return; }
            live.replaceChild(node, prev);
        });
        for (let i = fresh.length; i < old.length; i++) { live.removeChild(old[i]); }
    }

    /** Equal markup and equal text in its boxes, which markup alone does not carry. */
    function sameRender(a, b) {
        if (!a.isEqualNode(b)) { return false; }
        if (a.nodeType !== 1) { return true; }
        const before = a.querySelectorAll('input, textarea');
        const after = b.querySelectorAll('input, textarea');
        for (let i = 0; i < before.length; i++) {
            if (before[i].value !== after[i].value || before[i].checked !== after[i].checked) { return false; }
        }
        return true;
    }

    /** Where a focused control sits in the pane, so its rebuilt counterpart can take the focus. */
    function pathInPane(node) {
        const root = [el.propsHeader, el.propsViewport].find(function (r) { return node && r !== node && r.contains(node); });
        if (!root) { return null; }
        const steps = [];
        for (let n = node; n !== root; n = n.parentNode) { steps.unshift(Array.prototype.indexOf.call(n.parentNode.children, n)); }
        return { node: node, root: root, steps: steps };
    }

    function refocusPath(path) {
        let node = path.root;
        for (const i of path.steps) { node = node && node.children[i]; }
        if (node && node.tagName === path.node.tagName) { node.focus(); }
    }

    function renderProperties() {
        // Rebuilding would destroy an open menu under the pointer; redraw once it closes.
        if (((openDrop && el.propsViewport.contains(openDrop.root)) || document.querySelector('.wcp-pop'))
            && state.properties && state.properties.handle === renderedHandle) {
            propsRenderPending = true;
            return;
        }
        propsRenderPending = false;
        const active = document.activeElement;
        const draft = active && active.dataset && active.dataset.draft
            && (el.propsViewport.contains(active) || el.propsHeader.contains(active)) && renderedHandle
            ? {
                handle: renderedHandle,
                prop: active.dataset.draft,
                value: active.value,
                values: draftBoxes()
                    .filter(function (box) {
                        return (box.dataset.draftGroup || box.dataset.draft)
                            === (active.dataset.draftGroup || active.dataset.draft);
                    })
                    .map(function (box) { return { key: box.dataset.draft, value: box.value, typed: box.value !== box.renderedValue }; }),
                typed: active.value !== active.renderedValue,
                committed: active.dataset.committed === '1',
                save: active.saveDraft,
                start: active.selectionStart,
                end: active.selectionEnd,
            }
            : null;
        const handle = state.properties && state.properties.handle;
        const sameElement = !!handle && handle === renderedHandle;
        const focusPath = !draft && sameElement ? pathInPane(active) : null;

        propsRendering = true;
        try {
            if (sameElement) {
                // Built aside and merged, so unchanged nodes, and the focus in them, stay put.
                const header = document.createElement('div');
                const viewport = document.createElement('div');
                renderPropertiesNow(header, viewport);
                keepUnchanged(el.propsHeader, header);
                keepUnchanged(el.propsViewport, viewport);
            } else {
                renderPropertiesNow(el.propsHeader, el.propsViewport);
            }
        } finally {
            propsRendering = false;
        }
        renderedHandle = handle || null;
        for (const box of draftBoxes()) {
            if (box.renderedValue === undefined) { box.renderedValue = box.value; }
        }
        if (focusPath && !focusPath.node.isConnected) { refocusPath(focusPath); }

        if (!draft) { return; }
        if (handle !== draft.handle) {
            if (!draft.committed && draft.save) { draft.save(draft.value); }
            return;
        }
        const boxes = draftBoxes();
        // Only what the user typed is carried; an untouched box shows the app's new value.
        if (!draft.committed) {
            for (const box of boxes) {
                const saved = draft.values.find(function (value) { return value.key === box.dataset.draft; });
                if (saved && saved.typed) { box.value = saved.value; }
            }
        }
        for (const box of boxes) {
            if (box.dataset.draft !== draft.prop) { continue; }
            // A committed value is the app's to report back, not ours to keep.
            // Carry the flag so the stale box is not later restored as a draft.
            if (!draft.committed) { if (draft.typed) { box.value = draft.value; } } else { box.dataset.committed = '1'; }
            box.focus();
            if (draft.committed) { break; }
            try { box.setSelectionRange(draft.start, draft.end); } catch (e) { /* not a text box */ }
            break;
        }

    }

    document.addEventListener('colorclosed', function () {
        if (propsRenderPending) { renderProperties(); }
    });

    function renderPropertiesNow(header, viewport) {
        header.textContent = '';
        viewport.textContent = '';
        const payload = state.properties;

        if (!payload || payload.error) {
            el.propsControls.classList.add('hidden');
            const empty = document.createElement('div');
            empty.className = 'props-empty';
            empty.textContent = payload && payload.error
                ? payload.error
                : 'Select an element to inspect its properties.';
            viewport.appendChild(empty);
            return;
        }

        header.appendChild(buildPropsIdentity());

        if (payload.source && payload.source.file) {
            header.appendChild(buildSourceLink(payload.source));
        }
        if (payload.authoredNote) {
            const authored = note(payload.authoredNote);
            authored.classList.add('authored-note');
            header.appendChild(authored);
        }
        if (payload.templateNote) {
            const template = note(payload.templateNote);
            template.classList.add('authored-note');
            header.appendChild(template);
        }

        const comment = buildCommentBlock(payload.handle);
        if (comment) { header.appendChild(comment); }

        const references = buildReferences(payload.references);
        if (references) { header.appendChild(references); }

        if (payload.reactor) { header.appendChild(buildReactorComponent(payload)); }

        header.appendChild(buildLayoutSection(payload));

        const all = payload.props || [];
        if (all.length === 0) {
            el.propsControls.classList.add('hidden');
            const empty = document.createElement('div');
            empty.className = 'props-empty';
            empty.textContent = 'This element reported no properties.';
            viewport.appendChild(empty);
            return;
        }

        el.propsControls.classList.remove('hidden');
        syncPropControls();

        let shown = 0;
        for (let g = 0; g < groupCount(); g++) {
            const members = all.filter(function (prop) {
                return propGroupIndex(prop) === g
                    && propMatchesFilter(prop)
                    && propRowIsRendered(prop);
            });
            if (members.length === 0) { continue; }
            members.sort(compareProps);
            shown += members.length;
            viewport.appendChild(buildPropGroup(groupTitle(g), members, payload));
        }

        if (shown === 0) {
            const empty = document.createElement('div');
            empty.className = 'props-empty';
            empty.textContent = state.propFilter
                ? 'No property of this element matches \\u201C' + el.propFilter.value.trim() + '\\u201D. '
                : 'Nothing is set on this element.';
            if (state.propFilter) {
                const clear = document.createElement('button');
                clear.type = 'button';
                clear.className = 'plink';
                clear.textContent = 'Clear the filter';
                clear.addEventListener('click', clearPropFilter);
                empty.appendChild(clear);
            }
            viewport.appendChild(empty);
        }

        // A filter typed for one element stays for the next, so the count says it is still applied.
        const count = state.propFilter
            ? shown + ' of ' + all.length + (all.length === 1 ? ' property matches ' : ' properties match ')
                + '\\u201C' + el.propFilter.value.trim() + '\\u201D'
            : shown + (shown === 1 ? ' property' : ' properties');
        // A live region: rewriting the same text would announce it again on every refresh.
        if (el.propCount.textContent !== count) { el.propCount.textContent = count; }
        el.propCount.title = count;
        viewport.appendChild(buildShowAllLink(all.length));
    }

    function clearPropFilter() {
        el.propFilter.value = '';
        state.propFilter = '';
        renderProperties();
        el.propFilter.focus();
    }

    /** A collapsible group header plus its rows. */
    /**
     * Category headings are labels, not expanders: a second level of carets on top of the per-row carets
     * read as clutter, and categories are short with the filter already narrowing them.
     */
    function buildPropGroup(title, members, payload) {
        const section = document.createElement('div');
        section.className = 'pgroup-section';

        const head = document.createElement('div');
        head.className = 'pgroup';
        head.setAttribute('role', 'heading');
        head.setAttribute('aria-level', '3');

        const label = document.createElement('span');
        label.textContent = title;
        head.appendChild(label);

        const count = document.createElement('span');
        count.className = 'pgroup-count';
        count.textContent = String(members.length);
        head.appendChild(count);

        section.appendChild(head);

        const body = document.createElement('div');
        body.className = 'pgroup-body';
        for (const prop of members) {
            const rows = [];
            flattenProps([prop], 0, rows);
            for (const entry of rows) {
                body.appendChild(buildPropRow(entry.prop, entry.depth, payload));
            }
        }
        section.appendChild(body);

        return section;
    }

    /** The native's "Show all N properties" / "Show common properties only". */
    function buildShowAllLink(total) {
        const link = document.createElement('button');
        link.type = 'button';
        link.className = 'plink';
        link.textContent = state.propShowAll
            ? 'Show common properties only'
            : 'Show all ' + total + ' properties';
        link.addEventListener('click', function () {
            state.propShowAll = !state.propShowAll;
            persist();
            renderProperties();
        });
        return link;
    }

    function syncPropControls() {
        const set = state.propView === 'set';
        el.pviewComputed.setAttribute('aria-pressed', set ? 'false' : 'true');
        el.pviewSet.setAttribute('aria-pressed', set ? 'true' : 'false');
        el.pviewComputed.classList.toggle('active', !set);
        el.pviewSet.classList.toggle('active', set);
    }

    function setPropView(view) {
        if (state.propView === view) { return; }
        state.propView = view;
        persist();
        renderProperties();
    }

    function flattenProps(props, depth, out, parent) {
        for (const raw of props) {
            const prop = parent ? Object.assign({}, raw, { parent: parent }) : raw;
            out.push({ prop: prop, depth: depth });
            if (prop.children && prop.children.length) {
                flattenProps(prop.children, depth + 1, out, rowKey(prop));
            }
        }
    }

    /** Sub-property rows (a brush's Color) are keyed by path so they never collide with the element's own. */
    function rowKey(prop) {
        return prop.parent ? prop.parent + '.' + prop.name : prop.name;
    }

    function isResourceAuthored(prop) {
        return prop.authoredKind === 'staticResource' || prop.authoredKind === 'themeResource';
    }

    function size(value) {
        if (!value) { return '-'; }
        return num(value.w) + ' \\u00D7 ' + num(value.h);
    }

    function point(value) {
        if (!value) { return '-'; }
        return num(value.x) + ', ' + num(value.y);
    }

    function num(value) {
        if (value === undefined || value === null) { return '-'; }
        return String(Math.round(value * 100) / 100);
    }

    /** The window's collapsed "Size & spacing" expander; numbers are read only while it is open. */
    function buildLayoutSection(payload) {
        const section = document.createElement('div');
        section.className = 'lay-section';
        const head = document.createElement('button');
        head.type = 'button';
        head.className = 'lay-head';
        head.setAttribute('aria-expanded', state.layoutOpen ? 'true' : 'false');
        const chevron = document.createElement('span');
        chevron.className = 'pchevron' + (state.layoutOpen ? ' open' : '');
        chevron.textContent = '\\uE76C';
        chevron.setAttribute('aria-hidden', 'true');
        head.appendChild(chevron);
        head.appendChild(document.createTextNode('Size & spacing'));
        head.addEventListener('click', function () {
            state.layoutOpen = !state.layoutOpen;
            if (!state.layoutOpen) { state.layout = null; }
            vscode.postMessage({ type: 'layoutExpanded', handle: payload.handle, open: state.layoutOpen });
            renderProperties();
        });
        section.appendChild(head);
        if (!state.layoutOpen) { return section; }
        if (state.layout && state.layout.handle === payload.handle) {
            section.appendChild(buildLayoutBox(state.layout, payload));
        } else {
            const wait = document.createElement('div');
            wait.className = 'props-empty';
            wait.textContent = 'Measuring\\u2026';
            section.appendChild(wait);
        }
        return section;
    }

    /**
     * Box model drawn like the in-app adorner: margin rect, border box, content rect after padding.
     * Layout.get carries no margin or padding of its own (only the parent's padding), so those come
     * from the element's Margin/Padding properties, as the native adorner does.
     */
    function buildLayoutBox(layout, payload) {
        const box = document.createElement('div');
        box.className = 'lay-box';

        const margin = thicknessOf(payload, 'Margin');
        const padding = thicknessOf(payload, 'Padding');
        const border = layout.actual || layout.render || null;

        const marginRing = ring('margin', margin);
        const paddingRing = ring('padding', padding);

        const core = document.createElement('div');
        core.className = 'lay-core';
        const content = border
            ? { w: border.w - padding[0] - padding[2], h: border.h - padding[1] - padding[3] }
            : null;
        const contentLabel = content ? size(content) : '-';
        core.textContent = 'content ' + contentLabel;
        core.setAttribute('aria-label', 'Content size ' + contentLabel);

        paddingRing.appendChild(core);
        marginRing.appendChild(paddingRing);
        box.appendChild(marginRing);

        const facts = document.createElement('dl');
        facts.className = 'lay-facts';
        if (border) { fact(facts, 'Border box', size(border)); }
        fact(facts, 'Desired', size(layout.desired));
        fact(facts, 'Offset', point(layout.offset));
        if (layout.parent) {
            const p = layout.parent;
            fact(facts, 'Parent', shortTypeName(p.type) + ' ' + size({ w: p.w, h: p.h }));
            if (p.orientation) { fact(facts, 'Orientation', p.orientation); }
            if (p.spacing) { fact(facts, 'Spacing', p.spacing); }
            if (p.padding) { fact(facts, 'Parent padding', p.padding); }
            if (p.childCount !== undefined) {
                fact(facts, 'Child', (Number(p.childIndex) + 1) + ' of ' + p.childCount);
            }
        }
        if (layout.grid) {
            const g = layout.grid;
            fact(facts, 'Grid cell', 'row ' + (g.row || '0') + ', column ' + (g.column || '0'));
            if (g.rowSpan || g.columnSpan) {
                fact(facts, 'Grid span', (g.rowSpan || '1') + ' \\u00D7 ' + (g.columnSpan || '1'));
            }
        }
        box.appendChild(facts);
        const why = layoutExplanation(layout, payload);
        if (why) {
            const text = document.createElement('div');
            text.className = 'lay-why';
            text.textContent = why;
            box.appendChild(text);
        }
        return box;
    }

    function numericProp(payload, name) {
        const prop = ((payload && payload.props) || []).find(function (p) { return p.name === name; });
        const value = prop ? Number(String(prop.value).trim()) : NaN;
        return isFinite(value) ? value : NaN;
    }

    /** Layout rounding snaps to physical pixels, up to 1 DIP at 100% scaling; less than that is not clipping. */
    const LAYOUT_ROUNDING = 1;

    /** DesiredSize includes Margin and the actual size doesn't; compare like with like, as the native window does. */
    function marginOn(payload, key) {
        const prop = ((payload && payload.props) || []).find(function (p) { return p.name === 'Margin'; });
        let parts = prop ? String(prop.value).split(',').map(Number) : [];
        if (parts.length === 1) { parts = [parts[0], parts[0], parts[0], parts[0]]; }
        if (parts.length === 2) { parts = [parts[0], parts[1], parts[0], parts[1]]; }
        if (parts.length !== 4 || !parts.every(isFinite)) { return 0; }
        return Math.max(0, key === 'w' ? parts[0] + parts[2] : parts[1] + parts[3]);
    }

    /** Plain-language reason the element is not the size it asked for, as the native adorner explains it. */
    function layoutExplanation(layout, payload) {
        const actual = layout.actual || layout.render;
        if (!actual) { return ''; }
        const lines = [];
        const axes = [
            { key: 'w', size: 'Width', max: 'MaxWidth', word: 'wide', parent: layout.parent && layout.parent.w },
            { key: 'h', size: 'Height', max: 'MaxHeight', word: 'tall', parent: layout.parent && layout.parent.h },
        ];
        for (const axis of axes) {
            const got = Number(actual[axis.key]);
            if (!isFinite(got)) { continue; }
            const asked = numericProp(payload, axis.size);
            const cap = numericProp(payload, axis.max);
            const wanted = layout.desired ? Number(layout.desired[axis.key]) : NaN;
            if (isFinite(asked) && got < asked - 0.5) {
                let reason = 'layout gave it less room';
                if (isFinite(cap) && cap < asked) { reason = axis.max + ' caps it at ' + num(cap); }
                else if (isFinite(axis.parent) && axis.parent < asked) {
                    reason = 'the parent ' + shortTypeName(layout.parent.type) + ' is only ' + num(axis.parent) + ' ' + axis.word;
                }
                lines.push('Asked for ' + num(asked) + ' ' + axis.word + ', got ' + num(got) + ': ' + reason + '.');
            } else if (isFinite(axis.parent) && got > axis.parent + 0.5) {
                lines.push('It is ' + num(got) + ' ' + axis.word + ' but its parent ' + shortTypeName(layout.parent.type)
                    + ' is only ' + num(axis.parent) + ', so the rest is clipped. Give the parent more room'
                    + (axis.key === 'w' ? ', or let the text wrap or trim.' : '.'));
            } else if (!isFinite(asked) && isFinite(wanted) && wanted - marginOn(payload, axis.key) > got + LAYOUT_ROUNDING) {
                lines.push('Its content wants ' + num(wanted - marginOn(payload, axis.key)) + ' ' + axis.word + ' but only gets ' + num(got)
                    + ', so it is clipped. Give it more ' + (axis.key === 'w' ? 'width' : 'height') + ' or let the content wrap.');
            }
        }
        return lines.join(' ');
    }

    /** One labelled rect of the box model, with its four edge values. */
    function ring(name, edges) {
        const node = document.createElement('div');
        node.className = 'lay-ring ' + name;

        const label = document.createElement('div');
        label.className = 'lay-tag';
        label.textContent = name;
        node.appendChild(label);

        const sides = ['top', 'right', 'bottom', 'left'];
        // thickness order is left, top, right, bottom.
        const bySide = [edges[1], edges[2], edges[3], edges[0]];
        for (let i = 0; i < sides.length; i++) {
            const edge = document.createElement('div');
            edge.className = 'lay-edge ' + sides[i];
            edge.textContent = num(bySide[i]);
            edge.setAttribute('aria-label', name + ' ' + sides[i] + ' ' + num(bySide[i]));
            node.appendChild(edge);
        }
        return node;
    }

    /**
     * XAML thickness, as left, top, right, bottom. Accepts the one-, two- and
     * four-number forms; anything unparseable reads as zero so the diagram
     * still renders rather than collapsing.
     */
    function parseThickness(value) {
        const parts = String(value === undefined || value === null ? '' : value)
            .split(',')
            .map(function (p) { return Number(p.trim()); })
            .filter(function (n) { return isFinite(n); });
        if (parts.length === 1) { return [parts[0], parts[0], parts[0], parts[0]]; }
        if (parts.length === 2) { return [parts[0], parts[1], parts[0], parts[1]]; }
        if (parts.length === 4) { return parts; }
        return [0, 0, 0, 0];
    }

    function thicknessOf(payload, name) {
        const props = (payload && payload.props) || [];
        for (const prop of props) {
            if (prop.name === name) { return parseThickness(prop.value); }
        }
        return [0, 0, 0, 0];
    }

    /**
     * Identity header: type, name and ancestor chain. The native window puts it above the list because
     * half a dozen identical Borders are indistinguishable until you can see their parents.
     */
    function buildPropsIdentity() {
        const host = document.createElement('div');
        host.className = 'props-identity';

        // Name the element the rows below belong to; until a new selection's reply lands, that is still the old one.
        const shown = shownHandle();
        const node = nodeForHandle(shown);
        if (!node) { return host; }

        const badge = document.createElement('div');
        badge.className = 'props-badge';

        const type = document.createElement('span');
        type.className = 'props-type';
        // The window's header reads "<Counter>  ·  Border" for a Reactor element.
        type.textContent = node.reactor && node.reactor.label !== shortTypeName(node.type)
            ? node.reactor.label + '  \\u00B7  ' + shortTypeName(node.type)
            : shortTypeName(node.type);
        badge.appendChild(type);

        if (nodeName(node)) {
            const name = document.createElement('span');
            name.className = 'props-name';
            name.textContent = '#' + nodeName(node);
            badge.appendChild(name);
        }
        host.appendChild(badge);
        host.appendChild(buildHeaderActions(shown));

        const path = ancestorPath(shown);
        if (path.length) { host.appendChild(buildBreadcrumb(path)); }
        return host;
    }

    /** The window's header buttons: Show in tree while Comments is showing, and Comment. */
    function buildHeaderActions(handle) {
        const actions = document.createElement('div');
        actions.className = 'props-actions';
        if (state.view === 'comments') {
            const reveal = document.createElement('button');
            reveal.type = 'button';
            reveal.className = 'pbtn';
            reveal.textContent = 'Show in tree';
            reveal.title = 'Show this element in the visual tree';
            reveal.addEventListener('click', function () {
                setView('tree');
                revealHandle(handle);
            });
            actions.appendChild(reveal);
        }
        if (state.caps.canEdit && state.properties && state.properties.handle === handle) {
            const add = document.createElement('button');
            add.type = 'button';
            add.className = 'pbtn';
            add.textContent = 'Comment';
            add.title = 'Comment on this element';
            add.setAttribute('aria-label', 'Add comment');
            add.addEventListener('click', function () { openCommentBox(handle); });
            actions.appendChild(add);
        }
        return actions;
    }

    /** The element the property rows describe, and so the one their editors change. */
    function shownHandle() {
        return (state.properties && state.properties.handle) || state.selected;
    }

    /** Ancestors of a handle, outermost first, excluding the element itself. */
    function ancestorPath(handle) {
        let found = null;

        function walk(node, trail) {
            if (found) { return; }
            if (node.handle === handle) { found = trail; return; }
            const next = trail.concat(node);
            for (const child of node.children || []) { walk(child, next); }
        }

        for (const root of state.roots) { walk(root, []); }
        return found || [];
    }

    /** Ancestors read as their XAML types, as the window's breadcrumb does, Reactor app or not. */
    function crumbLabel(node) {
        return shortTypeName(node.type) + (node.name ? ' #' + node.name : '');
    }

    /**
     * Long chains are elided to first, last two. The full path is one click
     * away rather than permanently eating the top of the pane.
     */
    function buildBreadcrumb(path) {
        const host = document.createElement('div');
        host.className = 'props-crumbs';

        const expanded = state.crumbFor === shownHandle() && state.crumbOpen;
        const visible = (expanded || path.length <= 4)
            ? path.map(crumbLabel)
            : [crumbLabel(path[0]), '\\u2026',
                crumbLabel(path[path.length - 2]), crumbLabel(path[path.length - 1])];

        const trail = document.createElement('span');
        trail.className = 'props-crumb-trail';
        trail.textContent = visible.join(' \\u203A ');
        trail.title = path.map(crumbLabel).join(' \\u203A ');
        host.appendChild(trail);

        if (path.length > 4) {
            const toggle = document.createElement('button');
            toggle.type = 'button';
            toggle.className = 'props-crumb-toggle';
            toggle.textContent = expanded
                ? 'Show less'
                : 'Show all ' + path.length + ' ancestors';
            toggle.addEventListener('click', function () {
                state.crumbFor = shownHandle();
                state.crumbOpen = !expanded;
                renderProperties();
            });
            host.appendChild(toggle);
        }
        return host;
    }

    function fact(list, label, value) {
        const dt = document.createElement('dt');
        dt.textContent = label;
        const dd = document.createElement('dd');
        dd.textContent = value;
        list.appendChild(dt);
        list.appendChild(dd);
    }

    /** WinUI's own template markup, not a file the user has or can open; matches isFrameworkXaml. */
    function isFrameworkSource(file) {
        const name = String(file || '');
        return /(^|[\\\\/])Microsoft\\.UI\\.Xaml[\\\\/]/i.test(name)
            || /^(ms-appx:\\/\\/\\/)?(themeresources|generic)\\.xaml$/i.test(name);
    }

    function buildSourceLink(source) {
        const wrapper = document.createElement('div');
        wrapper.className = 'prop-source';
        if (isFrameworkSource(source.file)) {
            wrapper.textContent = 'Part of a WinUI control template (' + fileLabel(source.file) + ')';
            return wrapper;
        }

        const label = document.createElement('span');
        label.textContent = source.csharp ? 'C# source in ' : 'Declared in ';
        wrapper.appendChild(label);

        const link = document.createElement('button');
        link.className = 'link';
        link.type = 'button';
        link.textContent = fileLabel(source.file) + (source.line ? ':' + source.line : '');
        link.title = source.file;
        link.addEventListener('click', function () {
            vscode.postMessage({
                type: 'goToSource',
                file: source.file,
                line: source.line,
                column: source.column,
            });
        });
        wrapper.appendChild(link);

        // Recovery lives next to the link that can fail, not in a far-off status.
        const reveal = document.createElement('button');
        reveal.type = 'button';
        reveal.className = 'link prop-source-action';
        reveal.textContent = 'Reveal';
        reveal.setAttribute('aria-label', 'Reveal source file in File Explorer');
        reveal.addEventListener('click', function () {
            vscode.postMessage({ type: 'revealSource', file: source.file });
        });
        wrapper.appendChild(reveal);

        const copy = document.createElement('button');
        copy.type = 'button';
        copy.className = 'link prop-source-action';
        copy.textContent = 'Copy path';
        copy.setAttribute('aria-label', 'Copy path of source file');
        copy.addEventListener('click', function () {
            vscode.postMessage({ type: 'copySourcePath', file: source.file });
        });
        wrapper.appendChild(copy);

        if (source.stale) {
            const stale = document.createElement('div');
            stale.className = 'pnote';
            stale.textContent = 'Line unknown: this XAML changed since the app was built. Rebuild and relaunch to see where it is declared now.';
            wrapper.appendChild(stale);
        }

        if (source.statement) {
            const statement = document.createElement('div');
            statement.className = 'prop-source-code';
            statement.textContent = source.statement;
            statement.title = 'C# on disk at the Reactor call site that created this element. The running app may differ after a rebuild or hot reload.';
            wrapper.appendChild(statement);
        }
        return wrapper;
    }

    /**
     * One property row, matching the native window's 14/126/star grid. The name column is fixed-width so
     * every value starts on the same vertical edge; the expansion card below carries everything else.
     */
    function buildPropRow(prop, depth, payload) {
        const wrap = document.createElement('div');
        wrap.className = 'prow';
        wrap.dataset.prop = rowKey(prop);

        const line = document.createElement('div');
        line.className = 'prow-line';
        line.style.paddingLeft = (4 + depth * INDENT_PX) + 'px';

        // A read-only sub-property (a brush's Color), or a value with nothing to edit or explain, has nothing to expand into.
        const hasRows = !!(prop.children && prop.children.length) || !!(prop.chain && prop.chain.length > 1);
        const leaf = prop.parent ? !hasRows : !hasRows && !hasExpansion(prop, payload);
        const open = !leaf && state.openProps.has(rowKey(prop));
        // A live write from any client (this panel, the CLI) counts as a change, not only ours.
        const edited = !prop.parent && (isEdited(payload.handle, prop.name)
            || (prop.valueSource === 'DevTools' && !resourceRestored(prop) && !literalRestored(prop)));
        const toggle = function () { togglePropExpand(prop, payload); };

        // Decorative: the value button below is the one keyboard stop and
        // carries aria-expanded, so the caret must not be a second control.
        const chevron = document.createElement('span');
        chevron.className = 'pchevron' + (open ? ' open' : '');
        chevron.textContent = '\\uE76C';
        chevron.setAttribute('aria-hidden', 'true');
        if (leaf) { chevron.style.visibility = 'hidden'; }
        line.appendChild(chevron);

        const name = document.createElement('span');
        name.className = 'pname';
        name.title = prop.name;
        name.textContent = prop.name;
        const brokenBinding = !!prop.binding && !prop.parent && state.brokenBindings.handle === payload.handle
            && state.brokenBindings.names.has(prop.name);
        if (prop.binding) {
            const badge = document.createElement('span');
            badge.className = 'badge' + (brokenBinding ? ' broken' : '');
            badge.textContent = brokenBinding ? 'broken binding' : 'binding';
            badge.title = brokenBinding ? prop.binding + ' does not resolve. Expand for the reason.' : prop.binding;
            name.appendChild(badge);
        }
        line.appendChild(name);

        const cell = document.createElement('div');
        cell.className = 'pvalue-cell';

        // The changed marker is a sibling of the button, never inside it, so
        // assistive tech does not read status as part of the action.
        const dot = document.createElement('span');
        dot.className = 'pdot';
        dot.textContent = '\\u25CF';
        dot.setAttribute('aria-hidden', 'true');
        if (!edited) { dot.classList.add('hidden'); }
        cell.appendChild(dot);

        const value = document.createElement('button');
        value.type = 'button';
        value.className = 'pvalue';
        if (prop.redacted) {
            value.classList.add('redacted');
            value.textContent = '(value hidden)';
        } else {
            value.textContent = shownValue(prop);
            value.title = shownValue(prop);
            if (glyphLabel(prop.value) && prop.valueState !== 'unresolved') {
                const icon = document.createElement('span');
                icon.className = 'pglyph';
                icon.textContent = prop.value;
                icon.setAttribute('aria-hidden', 'true');
                value.appendChild(icon);
            }
        }
        // The focus announcement has to carry the value, not just the name.
        value.setAttribute('aria-label', prop.name + ': '
            + (prop.redacted ? 'value hidden' : (shownValue(prop) || 'empty'))
            + (prop.binding ? (brokenBinding ? ', broken binding ' : ', bound to ') + prop.binding : '')
            + (edited ? ', changed' : ''));
        if (!leaf) { value.setAttribute('aria-expanded', open ? 'true' : 'false'); }
        cell.appendChild(value);
        line.appendChild(cell);

        // The whole header row expands, matching the native window.
        if (!leaf) { line.addEventListener('click', toggle); }

        wrap.appendChild(line);

        if (open) { wrap.appendChild(buildExpansion(prop, payload)); }
        return wrap;
    }

    function editKey(handle, name) { return String(handle) + '|' + name; }

    function isEdited(handle, name) {
        return Object.prototype.hasOwnProperty.call(state.edited, editKey(handle, name));
    }

    /**
     * Remembers what a property was before its first edit. Bounded, oldest
     * first, so a long session of selecting and editing cannot grow forever.
     */
    function recordOriginal(handle, prop, engine) {
        const key = editKey(handle, prop.name);
        if (Object.prototype.hasOwnProperty.call(state.edited, key)) { return false; }
        delete state.appChanged[key];
        // Under a running animation the edit replaces the value beneath it, not the animated one shown.
        const under = animationWins(prop)
            ? (prop.chain || []).find(function (e) { return !e.winner && e.source !== 'Animation'; }) : undefined;
        const source = under ? under.source : prop.valueSource;
        state.edited[key] = {
            value: under ? under.value : prop.value,
            wasSet: sourceIsSetHere(source) || isAuthored(prop),
            editKind: prop.editKind,
            writeType: prop.writeType || prop.valueType,
            // A binding is what Restore original brings back: an authored one, or one set in C# the engine saved.
            bound: prop.authoredKind === 'binding' || prop.authoredKind === 'xBind'
                || (!!prop.binding && !!state.bindings[prop.name] && state.bindings[prop.name].captured === true),
            // Resource and binding edits are undone by the engine's own steps, not by writing the old text.
            engine: !!engine,
        };
        // As the native window classifies a prior (DevToolsEditUndo.h): a local resource reference comes back by its
        // key, and any other local value with no text form (a StackPanel) can't be written back, so has no Restore.
        const record = state.edited[key];
        if (!record.engine && !record.bound && source === 'Local' && isResourceAuthored(prop) && prop.authoredKey) {
            record.resource = { key: prop.authoredKey, theme: prop.authoredKind === 'themeResource' };
        }
        record.unwritable = !record.engine && !record.bound && !record.resource && record.wasSet && valueIsMissing(prop);
        const keys = Object.keys(state.edited);
        for (let i = 0; i < keys.length - MAX_EDITED; i++) { delete state.edited[keys[i]]; }
        return true;
    }

    function shownText(prop) { return valueIsMissing(prop) ? '' : String(prop.value ?? ''); }

    /** Every write from the panel starts a new baseline, as the native window's RebaselineRecords does. */
    function noteOwnWrite(handle, prop, cleared) {
        const record = state.edited[editKey(handle, prop.name)];
        if (!record) { return; }
        delete record.baseline;
        record.before = shownText(prop);
        record.cleared = !!cleared;
    }

    /**
     * Puts the pre-edit value back. A property that was never set locally is
     * cleared instead, so it falls back to its style or default again.
     */
    function restoreOriginal(handle, prop) {
        const key = editKey(handle, prop.name);
        const record = state.edited[key];
        // An undo run while an edit is still on its way could land before it and leave that edit in place.
        if (!record || record.unwritable || (record.engine && state.editsInFlight[key])) { return; }
        if (!record.engine && (record.bound || bindingReplaced(prop))) {
            vscode.postMessage({
                type: 'restoreBinding', handle: handle, name: prop.name, confirm: state.restoreConfirm === prop.name,
            });
            return;
        }
        delete state.edited[key];
        delete state.assigned[key];
        delete state.applied[prop.name];
        if (record.engine) {
            vscode.postMessage({ type: 'undoEdit', handle: handle, name: prop.name });
        } else if (record.resource) {
            vscode.postMessage({
                type: 'assignResource', handle: handle, name: prop.name,
                key: record.resource.key, theme: record.resource.theme, firstEdit: false,
            });
        } else if (record.wasSet) {
            vscode.postMessage({
                type: 'setProperty',
                handle: handle,
                name: prop.name,
                value: String(record.value),
                writeType: prop.writeType || prop.valueType,
            });
        } else {
            vscode.postMessage({ type: 'clearProperty', handle: handle, name: prop.name });
        }
        renderProperties();
    }

    function clearValue(handle, prop) {
        recordOriginal(handle, prop);
        noteOwnWrite(handle, prop, true);
        // A cleared value no longer follows the key this panel assigned, as the app also forgets it.
        delete state.assigned[editKey(handle, prop.name)];
        delete state.applied[prop.name];
        state.clearing[editKey(handle, prop.name)] = prop.valueSource || '';
        vscode.postMessage({ type: 'clearProperty', handle: handle, name: prop.name });
        renderProperties();
    }

    /** Clearing a binding deletes it, and clearing an unset value does nothing. A CLI write is cleared like a local one. */
    function canClear(prop, payload) {
        const kind = activeKind(prop);
        if (kind === 'binding' || kind === 'xbind' || prop.binding) { return false; }
        return sourceIsSetHere(prop.valueSource) || isAuthored(prop) || prop.valueSource === 'DevTools'
            || isEdited(payload.handle, prop.name);
    }

    /**
     * Re-reads open binding and resource cards whose property changed in a reload.
     * Unchanged ones keep their diagnosis and any pending Restore confirmation.
     */
    function refreshOpenDiagnostics(previousProps) {
        const payload = state.properties;
        if (!payload || !payload.handle) { return; }
        const before = new Map((previousProps || []).map(p => [p.name, p]));
        for (const prop of payload.props || []) {
            const old = before.get(prop.name);
            if (old && old.value === prop.value && old.valueSource === prop.valueSource) { continue; }
            if (state.restoreConfirm === prop.name) { state.restoreConfirm = null; }
            if (!state.openProps.has(prop.name)) {
                delete state.bindings[prop.name];
                delete state.resources[prop.name];
                continue;
            }
            if (wantsDiagnosis(prop)) {
                vscode.postMessage({ type: 'diagnoseBinding', handle: payload.handle, name: prop.name });
            }
            if (isResourceAuthored(prop)) {
                vscode.postMessage({ type: 'resolveResource', handle: payload.handle, name: prop.name });
            }
        }
    }

    /** Also a binding set in C#, which only this panel's own edit record remembers. */
    function bindingReplacedHere(handle, prop) {
        const record = state.edited[editKey(handle, prop.name)];
        return bindingReplaced(prop) || !!(record && record.bound && !record.engine
            && !prop.binding && prop.valueSource === 'DevTools');
    }

    /** A live write took over an authored binding, so only Restore binding applies. */
    function bindingReplaced(prop) {
        return (prop.authoredKind === 'binding' || prop.authoredKind === 'xBind')
            && prop.valueSource === 'DevTools';
    }

    /** A rejected first write changed nothing, so it must not leave an EDITED marker. */
    function forgetRejectedEdit(handle, name, flight) {
        const payload = state.properties;
        const key = editKey(handle, name);
        const record = state.edited[key];
        if (record && record.engine) {
            if (record.pending) {
                // The first resource or binding edit failed, so there is nothing to restore, even if the user moved on.
                delete state.edited[key];
                delete state.assigned[key];
            } else if (flight) {
                // A later edit failed: the earlier one still stands with its undo, and so does the key it assigned.
                if (flight.assigned) { state.assigned[key] = flight.assigned; } else { delete state.assigned[key]; }
            }
            if (payload && payload.handle === handle) { renderProperties(); }
            return;
        }
        if (!payload || payload.handle !== handle) { return; }
        const prop = (payload.props || []).find(p => p.name === name);
        if (prop && prop.valueSource === 'DevTools') { return; }
        delete state.edited[editKey(handle, name)];
        renderProperties();
    }

    /** A property back on its live or compiled binding no longer carries our edit, so forget it. */
    function dropRestoredBindingEdits(handle, props) {
        for (const prop of props || []) {
            const bound = prop.binding || prop.authoredKind === 'binding' || prop.authoredKind === 'xBind';
            if (!bound || prop.valueSource === 'DevTools') { continue; }
            // A kind applied without a write yet is the user's choice, not a restored edit.
            const record = state.edited[editKey(handle, prop.name)];
            if (!record || record.engine) { continue; }
            delete state.edited[editKey(handle, prop.name)];
            delete state.applied[prop.name];
        }
    }

    /** Diagnosing also captures the binding for Restore, so a replaced one is skipped. */
    function wantsDiagnosis(prop) {
        return !!prop.binding && !bindingReplaced(prop);
    }

    function togglePropExpand(prop, payload) {
        const key = rowKey(prop);
        // The header is rebuilt, so keyboard focus is put back on it rather than lost to the page.
        const hadFocus = el.propsViewport.contains(document.activeElement);
        const refocus = function () {
            if (!hadFocus) { return; }
            const rows = el.propsViewport.querySelectorAll('.prow');
            for (const row of Array.from(rows)) {
                if (row.dataset.prop !== key) { continue; }
                const button = row.querySelector('.pvalue');
                if (button) { button.focus(); }
                return;
            }
        };
        if (state.openProps.has(key)) {
            state.openProps.delete(key);
        } else {
            state.openProps.add(key);
            // Sub-property rows are read-only; the engine cannot address them by path.
            if (prop.parent) { renderProperties(); refocus(); return; }
            // Binding diagnosis is expensive and needs the managed agent, so it
            // is requested only when the card is actually opened.
            if (wantsDiagnosis(prop) && !state.bindings[prop.name]) {
                vscode.postMessage({
                    type: 'diagnoseBinding',
                    handle: payload.handle,
                    name: prop.name,
                });
            }
            if (isResourceAuthored(prop) && !state.resources[prop.name]) {
                vscode.postMessage({
                    type: 'resolveResource',
                    handle: payload.handle,
                    name: prop.name,
                });
            }
        }
        renderProperties();
        refocus();
    }

    /**
     * A Clear value that put the app back on the value it started with is no
     * longer a change. Only judged once the clear has landed (the value source
     * moved), so a poll racing the write cannot drop a real edit's marker.
     */
    function dropSettledEdits(handle, props) {
        for (const prop of props || []) {
            const key = editKey(handle, prop.name);
            if (!Object.prototype.hasOwnProperty.call(state.clearing, key)) { continue; }
            if (prop.valueSource === state.clearing[key]) { continue; }
            delete state.clearing[key];
            const record = state.edited[key];
            if (record && String(prop.value) === String(record.value)) { delete state.edited[key]; }
        }
    }

    /**
     * After a literal edit lands, a different value means the app changed the property, so Restore original
     * would undo the app's change, not the edit: drop it and say why, as the native window does.
     */
    function dropEditsTheAppChanged(handle, props) {
        for (const prop of props || []) {
            const key = editKey(handle, prop.name);
            const record = state.edited[key];
            if (!record || record.engine || record.bound || state.editsInFlight[key]
                || Object.prototype.hasOwnProperty.call(state.clearing, key)) { continue; }
            const now = shownText(prop);
            if (record.baseline === undefined) {
                // A clear has landed once its guard is gone; a write has landed once DevTools owns a new value.
                const before = record.before !== undefined ? record.before : String(record.value ?? '');
                if (record.cleared || (prop.valueSource === 'DevTools' && now !== before)) { record.baseline = now; }
                continue;
            }
            if (now === record.baseline) { continue; }
            delete state.edited[key];
            delete state.applied[prop.name];
            state.appChanged[key] = true;
        }
    }

    /** The kinds the native KIND dropdown can offer for a given property. */
    function kindsFor(prop) {
        const kinds = [];
        const type = (prop.valueType || prop.writeType || '').toLowerCase();
        // The engine names the authored markup, so trust it rather than
        // guessing a binding from the value type.
        if (prop.authoredKind === 'xBind') { kinds.push('xbind'); }
        if (prop.enumValues && prop.enumValues.length) { kinds.push('enum'); }
        if (type.indexOf('boolean') !== -1) { kinds.push('bool'); }
        if (type.indexOf('brush') !== -1 || type.indexOf('color') !== -1) { kinds.push('color'); }
        if (fieldNamesFor(prop)) { kinds.push('fields'); }
        kinds.push('text');
        kinds.push('resource');
        kinds.push('binding');
        return kinds;
    }

    /** The markup the app authored, parsed back into path and mode. */
    function authoredPath(prop) {
        if (prop.authoredKey) { return prop.authoredKey; }
        const markup = prop.authored || prop.binding || '';
        const named = /Path\\s*=\\s*([^,}\\s]+)/.exec(markup);
        if (named) { return named[1]; }
        const first = /^\\{\\s*(?:x:)?Bind(?:ing)?\\s+([^,=}\\s]+)\\s*[,}]/.exec(markup);
        return first ? first[1] : '';
    }

    function authoredMode(prop) {
        const match = /Mode\\s*=\\s*([A-Za-z]+)/.exec(prop.authored || prop.binding || '');
        return match ? match[1] : '';
    }

    /** The chip the window puts before an authored value in DERIVED FROM. */
    const ORIGIN_CHIPS = {
        themeResource: 'THEME', staticResource: 'RES', xBind: 'X:BIND', binding: 'BIND',
        templateBinding: 'TMPL', customMarkup: 'MARKUP',
    };

    /** The window's KIND choices, in its order. Every literal editor sits under Literal. */
    const KIND_CHOICES = [
        { value: 'literal', label: 'Literal' },
        { value: 'themeResource', label: '{ThemeResource}' },
        { value: 'staticResource', label: '{StaticResource}' },
        { value: 'binding', label: '{Binding}' },
        { value: 'xbind', label: '{x:Bind}' },
    ];
    const LITERAL_KINDS = ['text', 'bool', 'enum', 'color', 'fields'];

    /** The literal editor the property's type calls for. */
    function literalKind(prop) {
        return kindsFor(prop).find(function (k) { return LITERAL_KINDS.includes(k); }) || 'text';
    }

    /** Whether a resource edit on this property uses {ThemeResource}. */
    function resourceTheme(prop, handle) {
        const key = editKey(handle, prop.name);
        const choice = state.editorChoice[key];
        if (choice && choice.theme !== undefined) { return choice.theme; }
        const assigned = state.assigned[key];
        if (assigned) { return !!assigned.theme; }
        if (prop.liveResourceKey) { return /theme/i.test(prop.liveResourceKind || ''); }
        return prop.authoredKind === 'themeResource';
    }

    /** The KIND choice an editor kind is shown under. */
    function kindChoiceOf(kind, prop, handle) {
        if (kind === 'resource') { return resourceTheme(prop, handle) ? 'themeResource' : 'staticResource'; }
        return kind === 'binding' || kind === 'xbind' ? kind : 'literal';
    }

    /** The caption the window puts over each literal editor. */
    function literalCaption(kind, prop) {
        if (kind === 'color') { return 'COLOR'; }
        if (kind === 'fields') { return 'FIELDS'; }
        return kind === 'text' && prop.editKind === 'number' ? 'NUMBER' : 'VALUE';
    }

    /** Comma-grouped values (Thickness, Point, GridLength) get per-field boxes. */
    function fieldNamesFor(prop) {
        if (prop.fields && prop.fields.length) { return prop.fields; }
        const type = (prop.valueType || '').toLowerCase();
        if (type.indexOf('thickness') !== -1) { return ['Left', 'Top', 'Right', 'Bottom']; }
        if (type.indexOf('cornerradius') !== -1) { return ['TopLeft', 'TopRight', 'BottomRight', 'BottomLeft']; }
        if (type.indexOf('point') !== -1 || type.indexOf('size') !== -1) { return ['X', 'Y']; }
        return null;
    }

    function activeKind(prop) {
        const staged = state.staged[prop.name];
        if (staged) { return staged.kind; }
        if (state.applied[prop.name]) { return state.applied[prop.name]; }
        return currentKind(prop);
    }

    /** What the value is now, as the native window reports it; a live write makes it a literal. */
    function currentKind(prop) {
        const kinds = kindsFor(prop);
        if (state.properties && state.assigned[editKey(state.properties.handle, prop.name)]) { return 'resource'; }
        if (prop.liveResourceKey) { return 'resource'; }
        if (prop.valueSource === 'DevTools') {
            return kinds.find(function (k) { return k !== 'xbind' && k !== 'binding' && k !== 'resource'; }) || 'text';
        }
        if (prop.authoredKind === 'xBind') { return 'xbind'; }
        if (prop.binding || prop.valueSource === 'Binding' || prop.authoredKind === 'binding') { return 'binding'; }
        if (isResourceAuthored(prop)) { return 'resource'; }
        return kinds[0];
    }

    function caption(text, spaced) {
        const div = document.createElement('div');
        div.className = 'pcap' + (spaced ? ' spaced' : '');
        div.textContent = text;
        return div;
    }

    function note(text) {
        const div = document.createElement('div');
        div.className = 'pnote';
        div.textContent = text;
        return div;
    }
`;
