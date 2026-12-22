/**
 * Webview script fragment: the virtualized visual tree. Only rows in the viewport are in the DOM because
 * a WinUI tree can run to many thousands of elements and a webview gets no native virtualization.
 */

export const TREE_FRAGMENT = `    // ───────────────────────── tree model ─────────────────────────

    function nodeMatches(node, needle) {
        const reactor = node.reactor;
        // A Reactor row is found by what it shows: its component or element kind, C# name, key and call site.
        const type = ((node.type || '') + (reactor ? ' ' + reactor.label + ' ' + (reactor.site || '') + ' key=' + (reactor.key || '') : '')).toLowerCase();
        const name = nodeName(node).toLowerCase();
        // The placeholder promises "#name", so honour it as a name-only search
        // rather than letting the hash fall through and match nothing.
        if (needle.charAt(0) === '#') {
            return name.indexOf(needle.slice(1)) !== -1;
        }
        // The caption is part of the visible label, so it must be searchable
        // too, and always the latest one the engine reported.
        const preview = state.previews[node.handle];
        const caption = preview && preview.text ? String(preview.text).toLowerCase() : '';
        return type.indexOf(needle) !== -1 || name.indexOf(needle) !== -1
            || caption.indexOf(needle) !== -1;
    }

    /**
     * Collects handles of nodes matching the filter plus all their ancestors,
     * so a deep match stays reachable without the user expanding by hand.
     */
    function computeFilterSet(needle) {
        const keep = new Set();
        state.filterMatches = 0;

        function walk(node, ancestors) {
            const branch = ancestors.concat(node.handle);
            const matches = nodeMatches(node, needle);
            if (matches) { state.filterMatches++; }
            // The selected row stays visible so filtering never hides what the properties pane shows.
            if (matches || node.handle === state.selected) {
                for (const handle of branch) { keep.add(handle); }
            }
            const children = node.children || [];
            for (const child of children) { walk(child, branch); }
        }

        for (const root of state.roots) { walk(root, []); }
        return keep;
    }

    /**
     * Rebuilds the flat row list from the expanded set and active filter.
     * Only expanded branches contribute rows, which is what keeps the flatten
     * cost proportional to what is actually on screen.
     */
    function rebuildRows() {
        const needle = state.filter.trim().toLowerCase();
        const filtering = needle.length > 0;
        const keep = filtering ? computeFilterSet(needle) : null;
        const rows = [];

        function visible(nodes) {
            return nodes.filter(function (node) { return !filtering || keep.has(node.handle); });
        }

        // Screen readers announce "n of m" among siblings, not among every row.
        function walk(node, depth, posInSet, setSize) {
            const children = visible(node.children || []);
            const hasChildren = children.length > 0 || (node.childCount || 0) > 0;

            rows.push({
                node: node, depth: depth, hasChildren: hasChildren,
                posInSet: posInSet, setSize: setSize,
            });

            // While filtering, matched branches are forced open so results are
            // visible without disturbing the user's saved expansion state.
            const isOpen = filtering ? true : state.expanded.has(node.handle);
            if (isOpen) {
                children.forEach(function (child, i) { walk(child, depth + 1, i + 1, children.length); });
            }
        }

        const roots = visible(state.roots);
        roots.forEach(function (root, i) { walk(root, 0, i + 1, roots.length); });
        state.rows = rows;
        updateFilterStatus(filtering);
    }

    /** Says when nothing matches, even while the pinned selection keeps rows on screen; announced politely. */
    function updateFilterStatus(filtering) {
        const none = filtering && state.filterMatches === 0;
        const needle = state.filter.trim().toLowerCase();
        // Just my XAML hides template parts and code-made items; say how many it hid instead of "nothing".
        const counting = none && state.treeAuthored && treeFullyLoaded();
        const hidden = counting && state.hiddenMatches && state.hiddenMatches.query === needle
            ? state.hiddenMatches.count : 0;
        if (counting && (!state.hiddenMatches || state.hiddenMatches.query !== needle)) {
            state.hiddenMatches = { query: needle, count: 0 };
            vscode.postMessage({ type: 'countHiddenMatches', query: needle });
        }
        const scope = el.jmx.getAttribute('aria-label') || 'Just my XAML';
        const text = !none ? ''
            : hidden > 0
                ? 'No elements in your ' + (scope === 'Just my code' ? 'code' : 'XAML') + ' match \u201C' + state.filter.trim() + '\u201D. '
                    + hidden + (hidden === 1 ? ' match is' : ' matches are') + ' hidden by ' + scope + '. '
                : 'No elements match \u201C' + state.filter.trim() + '\u201D.' + (state.rows.length ? ' Showing the selected element.' : '');
        if (el.filterStatus.dataset.text !== text) {
            el.filterStatus.dataset.text = text;
            el.filterStatus.textContent = text;
            if (hidden > 0) {
                const show = document.createElement('button');
                show.type = 'button';
                show.className = 'plink';
                show.textContent = 'Show them';
                show.addEventListener('click', function () { if (state.authored) { el.jmx.click(); } });
                el.filterStatus.appendChild(show);
            }
        }
        el.filterStatus.classList.toggle('hidden', !none || state.view !== 'tree');
    }

    // ───────────────────────── tree rendering ─────────────────────────

    let renderQueued = false;

    function scheduleRender() {
        if (renderQueued) { return; }
        renderQueued = true;
        requestAnimationFrame(function () {
            renderQueued = false;
            renderTree();
        });
    }

    function countNodes(nodes) {
        let n = 0;
        for (const node of nodes) {
            n += 1 + countNodes(node.children || []);
        }
        return n;
    }

    /** Room the deepest row keeps for its caret, type and name. */
    const TREE_LABEL_ROOM = 180;
    const MIN_INDENT_PX = 4;
    let indentStep = INDENT_PX;

    /** A deep tree indents every level less, so its deepest row stays readable and siblings still line up. */
    function treeIndentStep(width) {
        let deepest = 0;
        for (const row of state.rows) { if (row.depth > deepest) { deepest = row.depth; } }
        if (!deepest || !width) { return INDENT_PX; }
        return Math.max(MIN_INDENT_PX, Math.min(INDENT_PX, Math.floor((width - TREE_LABEL_ROOM) / deepest)));
    }

    function renderTree() {
        const total = state.rows.length;
        indentStep = treeIndentStep(el.treeViewport.clientWidth);
        el.treeSizer.style.height = (total * ROW_HEIGHT) + 'px';
        // The whole tree's size, as the native window shows it; a count of loaded rows would change on every expand.
        el.treeHeader.textContent = state.treeTotal
            ? 'VISUAL TREE \\u00B7 ' + state.treeTotal + ' NODES'
            : 'VISUAL TREE \\u00B7 ' + countNodes(state.roots) + (treeFullyLoaded() ? ' NODES' : ' LOADED');
        if (total === 0) {
            el.treeSizer.textContent = '';
            if (!state.filter.trim()) {
                const empty = document.createElement('div');
                empty.className = 'tree-empty';
                empty.textContent = 'No elements to show.';
                el.treeSizer.appendChild(empty);
            }
            el.treeViewport.removeAttribute('aria-activedescendant');
            return;
        }

        const scrollTop = el.treeViewport.scrollTop;
        const viewportHeight = el.treeViewport.clientHeight || 400;
        const first = Math.max(0, Math.floor(scrollTop / ROW_HEIGHT) - OVERSCAN);
        const last = Math.min(total - 1, Math.ceil((scrollTop + viewportHeight) / ROW_HEIGHT) + OVERSCAN);

        // An unchanged row keeps its DOM node, so a caption poll doesn't re-create every row for assistive tech.
        const existing = new Map();
        for (const child of Array.from(el.treeSizer.children)) {
            if (child.dataset && child.dataset.handle) { existing.set(child.dataset.handle, child); }
            else { el.treeSizer.removeChild(child); }
        }
        const kept = new Set();
        let cursor = el.treeSizer.firstChild;
        for (let i = first; i <= last; i++) {
            const built = buildRow(state.rows[i], i, total);
            const old = existing.get(built.dataset.handle);
            const row = old && old.outerHTML === built.outerHTML ? old : built;
            kept.add(row);
            if (row === cursor) { cursor = cursor.nextSibling; } else { el.treeSizer.insertBefore(row, cursor); }
        }
        for (const child of Array.from(el.treeSizer.children)) {
            if (!kept.has(child)) { el.treeSizer.removeChild(child); }
        }
        requestPreviews(first, last);

        if (state.focused) {
            el.treeViewport.setAttribute('aria-activedescendant', rowId(state.focused));
        }
    }

    function rowId(handle) {
        return 'row-' + handle;
    }

    // ───────────────────────── row captions ─────────────────────────

    let previewTimer = null;
    let previewQueue = [];

    /**
     * Queues caption reads for the rows now on screen. Debounced because scrolling fires this every frame,
     * and a fast flick should cost one request for where the user landed, not one per frame.
     */
    function requestPreviews(first, last) {
        for (let i = first; i <= last; i++) {
            const row = state.rows[i];
            if (!row) { continue; }
            const handle = row.node.handle;
            if (state.previewsAsked.has(handle)) { continue; }
            state.previewsAsked.add(handle);
            previewQueue.push(handle);
        }
        if (previewQueue.length === 0 || previewTimer) { return; }

        previewTimer = setTimeout(function () {
            previewTimer = null;
            const handles = previewQueue;
            previewQueue = [];
            vscode.postMessage({ type: 'requestPreviews', handles: handles });
        }, PREVIEW_DEBOUNCE_MS);
    }

    /**
     * Re-reads one element's caption. A caption is fetched once per handle,
     * so a value the app (or an edit) changed would otherwise go stale.
     */
    function refreshPreview(handle) {
        if (!handle) { return; }
        state.previewsAsked.delete(handle);
        if (indexOfHandle(handle) === -1) { return; }
        state.previewsAsked.add(handle);
        vscode.postMessage({ type: 'requestPreviews', handles: [handle] });
    }

    /** Drops captions when the tree changes: handles do not survive a reload. */
    function resetPreviews() {
        state.previews = Object.create(null);
        state.previewsAsked = new Set();
        previewQueue = [];
        if (previewTimer) { clearTimeout(previewTimer); previewTimer = null; }
    }

    /**
     * Captions are live text (a ticking counter, a status line), so they are
     * re-read while the panel is on screen. While filtering, every loaded row is
     * re-read, because a row whose text now matches is not on screen to be asked about.
     */
    let filterCaptionCursor = 0;

    function refreshLiveCaptions() {
        if (document.hidden || state.view !== 'tree' || state.roots.length === 0) { return; }
        const handles = [];
        if (state.filter.trim()) {
            const all = [];
            const pending = [].concat(state.roots);
            while (pending.length) {
                const node = pending.pop();
                all.push(node.handle);
                for (const kid of node.children || []) { pending.push(kid); }
            }
            // A big tree is read in turns, so every element's text is searched within a few refreshes.
            const start = all.length > MAX_FILTER_PREVIEWS ? filterCaptionCursor % all.length : 0;
            for (let i = 0; i < Math.min(all.length, MAX_FILTER_PREVIEWS); i++) { handles.push(all[(start + i) % all.length]); }
            filterCaptionCursor = start + handles.length;
        } else {
            const scrollTop = el.treeViewport.scrollTop;
            const first = Math.max(0, Math.floor(scrollTop / ROW_HEIGHT));
            const last = Math.min(state.rows.length - 1,
                Math.ceil((scrollTop + (el.treeViewport.clientHeight || 400)) / ROW_HEIGHT));
            for (let i = first; i <= last; i++) { handles.push(state.rows[i].node.handle); }
        }
        for (const handle of handles) { state.previewsAsked.add(handle); }
        if (handles.length) { vscode.postMessage({ type: 'requestPreviews', handles: handles }); }
    }

    /**
     * The row's full caption, in the same order the native DevTools window
     * uses: type, then #name, then the element's own text in quotes.
     */
    function rowLabel(node) {
        const preview = state.previews[node.handle];
        let label = nodeKind(node);
        if (nodeName(node)) { label += '  #' + nodeName(node); }
        if (preview && preview.text) { label += '  \\u201C' + preview.text + '\\u201D'; }
        if (node.reactor && node.reactor.key) { label += '  key=' + node.reactor.key; }
        if (node.reactor && node.reactor.site) { label += '  ' + node.reactor.site; }
        else if (node.file) { label += '  ' + fileLabel(node.file) + (preview && preview.line ? ':' + preview.line : ''); }
        return label;
    }

    /** A Reactor row reads as its component or element kind, a XAML row as its type. */
    function nodeKind(node) {
        return node.reactor ? node.reactor.label : shortTypeName(node.type);
    }

    /** x:Name, or the C# variable a Reactor element was assigned to. */
    function nodeName(node) {
        return node.name || (node.reactor && node.reactor.name) || '';
    }

    function buildRow(row, index, total) {
        const node = row.node;
        const div = document.createElement('div');
        div.className = 'tree-row' + (node.handle === state.selected ? ' selected' : '');
        div.style.top = (index * ROW_HEIGHT) + 'px';
        div.id = rowId(node.handle);
        div.dataset.handle = node.handle;
        // Rows ellipsize rather than scroll sideways, so the full label has to
        // stay reachable somehow.
        div.title = rowLabel(node);

        div.setAttribute('role', 'treeitem');
        div.setAttribute('aria-level', String(row.depth + 1));
        div.setAttribute('aria-selected', node.handle === state.selected ? 'true' : 'false');
        div.setAttribute('aria-setsize', String(row.setSize || total));
        div.setAttribute('aria-posinset', String(row.posInSet || index + 1));
        if (row.hasChildren) {
            div.setAttribute('aria-expanded', state.expanded.has(node.handle) ? 'true' : 'false');
        }

        const indent = document.createElement('span');
        indent.className = 'prop-indent';
        indent.style.width = (row.depth * indentStep) + 'px';
        div.appendChild(indent);

        const twisty = document.createElement('span');
        twisty.className = 'twisty' + (row.hasChildren ? '' : ' leaf') + (state.expanded.has(node.handle) ? ' open' : '');
        twisty.textContent = '\\uE76C';
        twisty.dataset.twisty = '1';
        // aria-expanded already says this; the glyph would be read as noise.
        twisty.setAttribute('aria-hidden', 'true');
        div.appendChild(twisty);

        const type = document.createElement('span');
        type.className = 'node-type' + (node.reactor ? ' reactor' : '');
        type.textContent = nodeKind(node);
        div.appendChild(type);

        if (nodeName(node)) {
            const name = document.createElement('span');
            name.className = 'node-name';
            name.textContent = nodeName(node);
            div.appendChild(name);
        }

        const preview = state.previews[node.handle];
        if (preview && preview.text) {
            const caption = document.createElement('span');
            caption.className = 'node-preview';
            caption.textContent = '\\u201C' + preview.text + '\\u201D';
            div.appendChild(caption);
        }

        // The window shows a list item's key after its caption, beside the call site.
        if (node.reactor && node.reactor.key) {
            const key = document.createElement('span');
            key.className = 'node-key';
            key.textContent = 'key=' + node.reactor.key;
            div.appendChild(key);
        }

        if (node.reactor && node.reactor.site) {
            const site = document.createElement('span');
            site.className = 'node-file';
            site.textContent = node.reactor.site;
            div.appendChild(site);
        } else if (node.file) {
            const file = document.createElement('span');
            file.className = 'node-file';
            // The engine only reports a line with the caption, so a row shows
            // one as soon as its caption has arrived.
            file.textContent = preview && preview.line
                ? fileLabel(node.file) + ':' + preview.line
                : fileLabel(node.file);
            div.appendChild(file);
        }

        return div;
    }

    /** Trims the namespace so the tree reads as "Grid", not the full type name. */
    function shortTypeName(type) {
        if (!type) { return '(unknown)'; }
        const index = type.lastIndexOf('.');
        return index === -1 ? type : type.slice(index + 1);
    }

    // How deep a new tree opens, as in the native window (DevToolsTreeLayout ComputeCollapse).
    const AUTO_EXPAND_DEPTH = 5;
    const MAX_AUTO_EXPAND_DEPTH = 12;

    /**
     * Opens the branches that hold the app's own elements, five levels into that content; without any, five levels of
     * branching. Only loaded children are opened, so a new tree never asks for more levels.
     */
    function autoExpand(roots) {
        const isApp = function (node) { return !!node.file && !isFrameworkSource(node.file); };
        const branches = [];
        let appTotal = 0;
        function walk(node, viewDepth, firstApp, branchDepth) {
            const own = isApp(node);
            if (own) { appTotal++; if (firstApp < 0) { firstApp = viewDepth; } }
            const kids = node.children || [];
            let hasApp = own;
            for (const kid of kids) {
                if (walk(kid, viewDepth + 1, firstApp, branchDepth + (kids.length > 1 ? 1 : 0))) { hasApp = true; }
            }
            if (kids.length) {
                branches.push({ node: node, viewDepth: viewDepth, branchDepth: branchDepth, hasApp: hasApp,
                    contentDepth: firstApp >= 0 ? viewDepth - firstApp : 0 });
            }
            return hasApp;
        }
        for (const root of roots) { walk(root, 0, -1, 0); }
        for (const b of branches) {
            const collapse = appTotal === 0
                ? b.branchDepth >= AUTO_EXPAND_DEPTH || b.viewDepth >= MAX_AUTO_EXPAND_DEPTH
                : !b.hasApp || b.contentDepth >= AUTO_EXPAND_DEPTH;
            if (!collapse && shortTypeName(b.node.type) !== 'ScrollBar') { state.expanded.add(b.node.handle); }
        }
    }

    function fileLabel(file) {
        const cleaned = String(file).replace(/^ms-appx(-web)?:\\/\\/\\//i, '');
        const index = Math.max(cleaned.lastIndexOf('/'), cleaned.lastIndexOf('\\\\'));
        return index === -1 ? cleaned : cleaned.slice(index + 1);
    }

    // ───────────────────────── tree interaction ─────────────────────────

    function indexOfHandle(handle) {
        for (let i = 0; i < state.rows.length; i++) {
            if (state.rows[i].node.handle === handle) { return i; }
        }
        return -1;
    }

    let selectTimer = null;

    /**
     * Arrow keys move the selection; loading properties and highlighting the
     * element wait until the user stops, so holding an arrow does not reload
     * the pane once per row. Enter, Space and clicks select at once.
     */
    function selectHandle(handle, opts) {
        if (state.selected !== handle) { clearSelectionNote(); }
        state.selected = handle;
        state.focused = handle;
        if (selectTimer) { clearTimeout(selectTimer); selectTimer = null; }
        if (!opts || !opts.silent) {
            if (opts && opts.deferred) {
                selectTimer = setTimeout(function () {
                    selectTimer = null;
                    if (state.selected === handle) { vscode.postMessage({ type: 'selectNode', handle: handle }); }
                }, KEY_SELECT_DELAY_MS);
            } else {
                vscode.postMessage({ type: 'selectNode', handle: handle });
            }
        }
        scheduleRender();
    }

    /** A filter only searches loaded nodes, so ask once for the levels not yet fetched. */
    function requestFullTreeIfFiltering() {
        if (state.fullTreeRequested || !state.filter.trim() || treeFullyLoaded()) { return; }
        state.fullTreeRequested = true;
        vscode.postMessage({ type: 'loadFullTree' });
    }

    function treeFullyLoaded() {
        const pending = [].concat(state.roots);
        while (pending.length) {
            const node = pending.pop();
            const kids = node.children || [];
            if ((node.childCount || 0) > 0 && !kids.length) { return false; }
            for (const kid of kids) { pending.push(kid); }
        }
        return true;
    }

    function toggleExpand(handle, force) {
        const open = force === undefined ? !state.expanded.has(handle) : force;
        if (open) {
            state.expanded.add(handle);
            const node = nodeForHandle(handle);
            if (node && (node.childCount || 0) > 0 && !(node.children || []).length) {
                vscode.postMessage({ type: 'expandNode', handle: handle });
            }
        } else {
            state.expanded.delete(handle);
        }
        persist();
        rebuildRows();
        scheduleRender();
    }

    function revealHandle(handle) {
        // Open every ancestor so the row exists before scrolling to it.
        for (const ancestor of ancestorPath(handle)) { state.expanded.add(ancestor.handle); }

        rebuildRows();
        scrollRowIntoView(indexOfHandle(handle));
        scheduleRender();
    }

    function scrollRowIntoView(index) {
        if (index === -1) { return; }
        // Grow the tree before scrolling: the browser clamps scrollTop to the height left by a filter.
        el.treeSizer.style.height = (state.rows.length * ROW_HEIGHT) + 'px';
        const target = el.treeSizer.offsetTop + index * ROW_HEIGHT;
        const viewTop = el.treeViewport.scrollTop;
        const viewBottom = viewTop + el.treeViewport.clientHeight;
        if (target < viewTop || target + ROW_HEIGHT > viewBottom) {
            el.treeViewport.scrollTop = Math.max(0, target - el.treeViewport.clientHeight / 2);
        }
    }

    /** A deep match sits below its ancestors, so a new filter scrolls to the first one, once it is loaded. */
    function seekFirstFilterMatch() {
        const needle = state.filter.trim().toLowerCase();
        if (!state.seekFilterMatch || !needle) { return; }
        const index = state.rows.findIndex(function (row) { return nodeMatches(row.node, needle); });
        if (index === -1) { return; }
        state.seekFilterMatch = false;
        scrollRowIntoView(index);
        scheduleRender();
    }

    el.treeViewport.addEventListener('scroll', scheduleRender);

    el.treeViewport.addEventListener('click', function (event) {
        const row = event.target.closest('.tree-row');
        if (!row) { return; }
        const handle = row.dataset.handle;
        if (event.target.dataset && event.target.dataset.twisty) {
            toggleExpand(handle);
            return;
        }
        selectHandle(handle);
    });

    el.treeViewport.addEventListener('mouseover', function (event) {
        if (!state.caps.canHighlight) { return; }
        const row = event.target.closest('.tree-row');
        if (!row) { return; }
        vscode.postMessage({ type: 'hoverNode', handle: row.dataset.handle });
    });

    el.treeViewport.addEventListener('mouseleave', function () {
        if (!state.caps.canHighlight) { return; }
        vscode.postMessage({ type: 'hoverNode', handle: undefined });
    });

    el.treeViewport.addEventListener('keydown', function (event) {
        if (state.rows.length === 0) { return; }

        let index = state.focused === null ? -1 : indexOfHandle(state.focused);
        if (index === -1) { index = 0; }
        const row = state.rows[index];

        switch (event.key) {
            case 'ArrowDown':
                event.preventDefault();
                moveFocus(Math.min(state.rows.length - 1, index + 1));
                break;
            case 'ArrowUp':
                event.preventDefault();
                moveFocus(Math.max(0, index - 1));
                break;
            case 'ArrowRight':
                event.preventDefault();
                // ARIA tree: closed opens, open moves to the first child, a leaf does nothing.
                if (row.hasChildren && !state.expanded.has(row.node.handle)) {
                    toggleExpand(row.node.handle, true);
                } else if (row.hasChildren) {
                    moveFocus(Math.min(state.rows.length - 1, index + 1));
                }
                break;
            case 'ArrowLeft':
                event.preventDefault();
                if (row.hasChildren && state.expanded.has(row.node.handle)) {
                    toggleExpand(row.node.handle, false);
                } else {
                    // Step to the parent, which is the nearest shallower row above.
                    for (let i = index - 1; i >= 0; i--) {
                        if (state.rows[i].depth < row.depth) { moveFocus(i); break; }
                    }
                }
                break;
            case 'Home':
                event.preventDefault();
                moveFocus(0);
                break;
            case 'End':
                event.preventDefault();
                moveFocus(state.rows.length - 1);
                break;
            case 'Enter':
            case ' ':
                event.preventDefault();
                selectHandle(row.node.handle);
                break;
            default:
                return;
        }
    });

    function moveFocus(index) {
        const row = state.rows[index];
        if (!row) { return; }
        selectHandle(row.node.handle, { deferred: true });
        revealHandle(row.node.handle);
    }`;
