/**
 * Webview script fragment: toolbar controls and view switching.
 *
 * Pick, focus, the DevTools window button, the tree and
 * comments tabs, and the two filter boxes.
 */

export const CONTROLS_FRAGMENT = `
    // ───────────────────────── controls ─────────────────────────

    el.statusDismiss.addEventListener('click', function () { setStatus(''); });
    el.showToolbar.addEventListener('click', function () { vscode.postMessage({ type: 'showToolbar' }); });

    el.pick.addEventListener('click', function () {
        state.picking = !state.picking;
        updatePickButton();
        vscode.postMessage({ type: 'togglePick', armed: state.picking });
    });

    // ── Stacked-layout sash: trades height between the tree and properties ──
    const paneSash = document.getElementById('pane-sash');
    const paneSplit = document.querySelector('.split');
    const SASH_MIN = 80;
    const PROPS_MIN = 160;

    function setTreeHeight(px, save) {
        const room = paneSplit.clientHeight - PROPS_MIN - paneSash.offsetHeight;
        let height = Math.max(SASH_MIN, Math.round(px));
        if (room > SASH_MIN) { height = Math.min(height, room); }
        state.treeHeight = height;
        paneSplit.style.setProperty('--tree-height', height + 'px');
        paneSplit.classList.add('sized');
        paneSash.setAttribute('aria-valuenow', String(height));
        if (save) { persist(); }
    }
    if (state.treeHeight) { setTreeHeight(state.treeHeight, false); }

    paneSash.addEventListener('pointerdown', function (event) {
        event.preventDefault();
        const top = document.getElementById('tree-pane').getBoundingClientRect().top;
        paneSash.classList.add('dragging');
        if (paneSash.setPointerCapture) { paneSash.setPointerCapture(event.pointerId); }
        const move = function (e) { setTreeHeight(e.clientY - top, false); };
        const up = function () {
            paneSash.classList.remove('dragging');
            paneSash.removeEventListener('pointermove', move);
            paneSash.removeEventListener('pointerup', up);
            paneSash.removeEventListener('pointercancel', up);
            persist();
        };
        paneSash.addEventListener('pointermove', move);
        paneSash.addEventListener('pointerup', up);
        paneSash.addEventListener('pointercancel', up);
    });

    paneSash.addEventListener('keydown', function (event) {
        const step = event.shiftKey ? 60 : 20;
        const current = document.getElementById('tree-pane').getBoundingClientRect().height;
        if (event.key === 'ArrowUp') { setTreeHeight(current - step, true); }
        else if (event.key === 'ArrowDown') { setTreeHeight(current + step, true); }
        else { return; }
        event.preventDefault();
    });

    el.focusBtn.addEventListener('click', function () {
        state.focusTracking = !state.focusTracking;
        setPressed(el.focusBtn, state.focusTracking);
        if (!state.focusTracking) { showFocusNotice(''); }
        vscode.postMessage({ type: 'toggleFocusTracking', armed: state.focusTracking });
    });

    el.jmx.addEventListener('click', function () {
        state.authored = !state.authored;
        setPressed(el.jmx, state.authored);
        persist();
        vscode.postMessage({ type: 'refreshTree', authored: state.authored });
    });

    el.tabTree.addEventListener('click', function () { setView('tree'); });
    el.tabComments.addEventListener('click', function () { setView('comments'); });
    // Tabs follow the ARIA pattern: one tab stop, arrows move and select.
    [el.tabTree, el.tabComments].forEach(function (tab) {
        tab.addEventListener('keydown', function (ev) {
            if (!['ArrowLeft', 'ArrowRight', 'Home', 'End'].includes(ev.key)) { return; }
            ev.preventDefault();
            const next = (ev.key === 'Home') ? el.tabTree : (ev.key === 'End') ? el.tabComments
                : (tab === el.tabTree ? el.tabComments : el.tabTree);
            next.click();
            next.focus();
        });
    });

    function setView(view) {
        state.view = view;
        const onTree = view === 'tree';
        el.tabTree.setAttribute('aria-selected', onTree ? 'true' : 'false');
        el.tabComments.setAttribute('aria-selected', onTree ? 'false' : 'true');
        el.tabTree.tabIndex = onTree ? 0 : -1;
        el.tabComments.tabIndex = onTree ? -1 : 0;
        el.treeViewport.classList.toggle('hidden', !onTree);
        el.commentsViewport.classList.toggle('hidden', onTree);
        // Pick, focus tracking, the filter and Just my XAML are all scoped to
        // the tree, so the native window collapses the whole row with it
        // rather than leave controls acting on nothing.
        el.treeControls.classList.toggle('hidden', !onTree);
        el.treeNotice.classList.toggle('hidden', !onTree || !el.treeNotice.textContent);
        el.filterStatus.classList.toggle('hidden', !onTree || !el.filterStatus.textContent);
        if (onTree) {
            vscode.postMessage({ type: 'commentsHidden' });
        } else {
            vscode.postMessage({ type: 'loadComments' });
        }
        // The header's Show in tree is offered only while Comments is showing.
        renderProperties();
    }

    function showFocusNotice(text) {
        el.focusNotice.textContent = text;
        el.focusNotice.classList.toggle('hidden', !text);
    }

    let filterTimer;
    el.filter.addEventListener('input', function () {
        clearTimeout(filterTimer);
        filterTimer = setTimeout(function () {
            state.filter = el.filter.value;
            persist();
            requestFullTreeIfFiltering();
            rebuildRows();
            el.treeViewport.scrollTop = 0;
            // A cleared filter puts the selection back under collapsed ancestors; open them, as the window does.
            if (!state.filter.trim() && state.selected && nodeForHandle(state.selected)) { revealHandle(state.selected); }
            scheduleRender();
            // Off-screen rows have stale or no captions, and a filter must see current text.
            refreshLiveCaptions();
        }, 150);
    });

    let propFilterTimer = 0;
    el.propFilter.addEventListener('input', function () {
        clearTimeout(propFilterTimer);
        propFilterTimer = setTimeout(function () {
            state.propFilter = el.propFilter.value.trim().toLowerCase();
            renderProperties();
        }, 150);
    });

    el.pviewComputed.addEventListener('click', function () { setPropView('computed'); });
    el.pviewSet.addEventListener('click', function () { setPropView('set'); });

    function updatePickButton() {
        setPressed(el.pick, state.picking);
    }`;
