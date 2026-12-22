/**
 * Webview script fragment: the host message handler and startup. Must be emitted last: it is the only
 * fragment that runs at load time, so every const the others declare is initialized before it executes.
 */

export const MESSAGES_FRAGMENT = `
    // ───────────────────────── host messages ─────────────────────────

    // Restarting or disabling the extension can leave this tab behind: an old extension host may still post to it,
    // but nothing receives what it sends. Only a reply to its own ping proves the extension still hears it.
    const HOST_SILENCE_MS = 10000;
    // Timed from the oldest unanswered ping, so a stall in this page (which sends none) is not the host's silence.
    let waitingSince = 0;
    let hostLost = false;
    setInterval(function () {
        if (!waitingSince) { waitingSince = Date.now(); }
        vscode.postMessage({ type: 'ping' });
        if (hostLost || Date.now() - waitingSince < HOST_SILENCE_MS) { return; }
        // A pong queued behind this tick, after a stall, still counts.
        setTimeout(function () {
            if (hostLost || !waitingSince || Date.now() - waitingSince < HOST_SILENCE_MS) { return; }
            hostLost = true;
            window.dispatchEvent(new MessageEvent('message', { data: { type: 'status', local: true, status: {
                state: 'disconnected',
                message: 'The WinApp extension stopped (it was restarted or disabled). Close this tab, then run WinApp: Show DevTools Panel.',
            } } }));
        }, 500);
    }, 2000);

    window.addEventListener('message', function (event) {
        const message = event.data;
        if (message.type === 'pong') {
            waitingSince = 0;
            // The extension answers again (a long pause, not a restart): start over with it.
            if (hostLost) { hostLost = false; setStatus(''); vscode.postMessage({ type: 'ready', authored: state.authored }); }
        }

        switch (message.type) {
            case 'status': {
                const status = message.status;
                if (status.state === 'connecting') {
                    setStatus('Connecting to the app…', 'info');
                } else if (status.state === 'connected') {
                    state.appOffline = false;
                    const note = status.experimental
                        ? 'Connected to process ' + status.processId +
                          ' · protocol ' + status.protocolVersion + ' (experimental)'
                        : 'Connected to process ' + status.processId;
                    // Transient confirmation; the toolbar carries state from here.
                    flashStatus(note, 4000);
                } else if (status.state === 'disconnected') {
                    setStatus(status.message || 'Disconnected.', 'warn');
                    state.appOffline = true;
                    state.caps = { canEdit: false, canPick: false, canHighlight: false };
                    state.picking = false;
                    state.focusTracking = false;
                    state.layoutOpen = false;
                    state.selected = null;
                    state.focused = null;
                    state.roots = [];
                    el.treeNotice.textContent = '';
                    el.treeNotice.classList.add('hidden');
                    el.headlessNotice.classList.add('hidden');
                    state.properties = null;
                    state.layout = null;
                    state.commentSaving = null;
                    state.commentBox = null;
                    state.comments.forEach(function (comment) { delete comment.handle; });
                    el.pick.disabled = true;
                    el.focusBtn.disabled = true;
                    updatePickButton();
                    setPressed(el.focusBtn, false);
                    rebuildRows();
                    scheduleRender();
                    renderProperties();
                    renderComments();
                } else if (status.state === 'error') {
                    setStatus(status.message || 'DevTools error.', 'error', status.recoverable);
                } else if (status.state === 'notice') {
                    setStatus(status.message || '', 'info', false, true);
                }
                break;
            }

            case 'capabilities':
                state.caps = {
                    canEdit: !!message.canEdit,
                    canPick: !!message.canPick,
                    canHighlight: !!message.canHighlight,
                };
                el.pick.disabled = !state.caps.canPick;
                el.pick.title = state.caps.canPick
                    ? 'Pick element (Ctrl+Shift+C)'
                    : 'Element picking is not available in this app';
                el.focusBtn.disabled = false;
                break;

            case 'headless':
                el.headlessNotice.classList.toggle('hidden', !message.on);
                if (message.on) { el.pick.title = 'Pick element needs the in-app toolbar; DevTools is running headless'; }
                break;

            case 'tree': {
                clearRecoveredStatus();
                // Switching Just my XAML swaps the whole tree; the window keeps the selection in view across it.
                const modeChanged = state.treeAuthored !== undefined && state.treeAuthored !== message.tree.authored;
                state.treeAuthored = message.tree.authored;
                state.roots = message.tree.nodes || [];
                state.treeTotal = message.tree.total;
                // Counts of what Just my XAML hides belong to the tree they were taken from.
                state.hiddenMatches = null;
                el.treeNotice.textContent = message.tree.notice || '';
                el.treeNotice.classList.toggle('hidden', !message.tree.notice || state.view !== 'tree');
                // A Reactor app's own elements are C#, so the toggle names what it keeps the way the CLI does.
                const jmxLabel = message.tree.reactor ? 'Just my code' : 'Just my XAML';
                el.jmx.title = jmxLabel;
                el.jmx.setAttribute('aria-label', jmxLabel);
                resetPreviews();
                // A new tree opens as the native window does; a restored page keeps what the user opened.
                const firstTree = !state.treeSeen;
                state.treeSeen = true;
                if (state.roots.length > 0 && ((firstTree && state.expanded.size === 0) || modeChanged)) {
                    autoExpand(state.roots);
                    if (state.expanded.size === 0) { state.expanded.add(state.roots[0].handle); }
                }
                rebuildRows();
                if (modeChanged && state.selected) { revealHandle(state.selected); }
                // The levels a filter asked for may hold the match it is waiting to show.
                seekFirstFilterMatch();
                requestFullTreeIfFiltering();
                for (const handle of state.expanded) {
                    const node = nodeForHandle(handle);
                    if (node && (node.childCount || 0) > 0 && !(node.children || []).length) {
                        vscode.postMessage({ type: 'expandNode', handle: handle });
                    }
                }
                scheduleRender();
                break;
            }

            case 'refreshCaptions':
                refreshLiveCaptions();
                break;

            case 'hiddenMatches':
                if (!state.hiddenMatches || state.hiddenMatches.query !== message.query) { break; }
                state.hiddenMatches.count = message.count;
                updateFilterStatus(!!state.filter.trim());
                break;

            case 'previews': {
                for (const row of message.previews || []) {
                    state.previews[row.handle] = {
                        text: row.preview || row.automationId || '',
                        line: row.line,
                    };
                }
                // A caption that arrives or changes can add or drop a match.
                if (state.filter.trim()) { rebuildRows(); }
                scheduleRender();
                break;
            }

            case 'properties': {
                clearRecoveredStatus();
                // Expansion and staging are scoped to one element; carrying
                // them to the next selection would show another element's
                // pending edit.
                const sameElement = !!state.properties
                    && state.properties.handle === message.properties.handle;
                const previousProps = sameElement ? state.properties.props : null;
                if (!sameElement) {
                    state.openProps = new Set();
                    state.staged = Object.create(null);
                    state.applied = Object.create(null);
                    state.bindings = Object.create(null);
                    state.resources = Object.create(null);
                    state.pathVerdict = Object.create(null);
                    state.reactorProblem = null;
                    state.sourceWrites = Object.create(null);
                    state.bindingProblem = Object.create(null);
                    if (state.pathTimer) { clearTimeout(state.pathTimer); state.pathTimer = null; }
                    state.restoreConfirm = null;
                    state.layoutOpen = false;
                    state.layout = null;
                }
                state.properties = {
                    handle: message.properties.handle,
                    props: message.properties.props,
                    source: message.properties.source,
                    authoredNote: message.properties.authoredNote,
                    templateNote: message.properties.templateNote,
                    canEdit: message.properties.canEdit,
                    references: message.properties.references,
                    reactor: message.properties.reactor,
                };
                dropSettledEdits(message.properties.handle, message.properties.props);
                dropEditsTheAppChanged(message.properties.handle, message.properties.props);
                if (sameElement) {
                    dropRestoredBindingEdits(message.properties.handle, message.properties.props);
                    refreshOpenDiagnostics(previousProps);
                    // A reload means a value changed, and the caption may show it.
                    refreshPreview(message.properties.handle);
                }
                renderProperties();
                break;
            }

            case 'propertiesError': {
                // A read that failed for a moment (a busy or paused app) keeps the same element's open rows and drafts.
                // Another element's failed read keeps no handle, so its first read starts clean instead of inheriting them.
                const same = !!state.properties && state.properties.handle === message.handle;
                state.properties = { handle: same ? message.handle : undefined, error: message.message };
                renderProperties();
                break;
            }

            case 'identity':
                state.identity = { processId: message.processId, sourceRoot: message.sourceRoot };
                persist();
                break;

            case 'pong':
                break;

            case 'bindingHealth':
                state.brokenBindings = { handle: message.handle, names: new Set(message.broken) };
                if (state.properties && state.properties.handle === message.handle) { renderProperties(); }
                break;

            case 'selectionCleared':
                if (state.selected !== message.handle) { break; }
                clearSelectionNote();
                state.selected = null;
                state.layout = null;
                if (state.properties && state.properties.handle === message.handle) { state.properties = null; }
                rebuildRows();
                scheduleRender();
                renderProperties();
                break;

            case 'setPropertyFailed': {
                const key = editKey(message.handle, message.name);
                if (message.message) { state.editErrors[key] = message.message; }
                // A refused Clear value never lands, so nothing waits for it.
                delete state.clearing[key];
                const flight = state.editsInFlight[key];
                delete state.editsInFlight[key];
                forgetRejectedEdit(message.handle, message.name, flight);
                break;
            }

            case 'editApplied': {
                delete state.editsInFlight[editKey(message.handle, message.name)];
                const record = state.edited[editKey(message.handle, message.name)];
                if (record && record.engine) {
                    delete record.pending;
                    record.undoable = message.undoable;
                    record.undoReason = message.undoReason;
                }
                renderProperties();
                break;
            }

            case 'sourceWritten':
                state.sourceWrites[editKey(message.handle, message.name)] = { target: message.target, before: message.before };
                renderProperties();
                break;

            case 'sourceWriteFailed':
                state.sourceWrites[editKey(message.handle, message.name)] = { error: message.message };
                renderProperties();
                break;

            case 'bindingRefused': {
                const key = editKey(message.handle, message.name);
                state.bindingProblem[key] = { path: message.path, text: message.message };
                // Keep the refused path in the box so the reason sits next to what caused it.
                (state.editorChoice[key] || (state.editorChoice[key] = {})).path = message.path;
                state.applied[message.name] = 'binding';
                renderProperties();
                break;
            }

            case 'resourceKeys':
                state.resourceKeys[editKey(message.handle, message.name)] = { keys: message.keys, partial: message.partial };
                renderProperties();
                break;

            case 'reactorEditResult':
                state.reactorProblem = message.problem ? { handle: message.handle, text: message.problem } : null;
                renderProperties();
                break;

            case 'bindingPathVerdict': {
                const key = editKey(message.handle, message.name);
                const pending = state.pathVerdict[key];
                // Only the answer for the path still in the box counts; an older one would mislabel it.
                if (!pending || pending.path !== message.path) { break; }
                state.pathVerdict[key] = { path: message.path, resolves: message.resolves, verdict: message.verdict };
                renderProperties();
                break;
            }

            case 'selectHandle':
                state.filter = '';
                el.filter.value = '';
                // Picking a comment's element keeps Comments on screen, as the window does.
                if (!message.keepView) { setView('tree'); }
                selectHandle(message.handle, { silent: true });
                revealHandle(message.handle);
                break;

            case 'showInspect':
                setView('tree');
                break;

            case 'showComments':
                setView('comments');
                break;

            case 'togglePick':
                if (!el.pick.disabled) { el.pick.click(); }
                break;

            case 'pickStateChanged':
                state.picking = !!message.armed;
                updatePickButton();
                break;

            case 'focusTrackingFailed':
                state.focusTracking = false;
                setPressed(el.focusBtn, false);
                showFocusNotice('');
                setStatus(message.message, 'error', true);
                break;

            case 'treeInvalidated':
                flashStatus(message.reason ? 'Visual tree reloaded (' + message.reason + ').' : 'Visual tree reloaded.', 3000);
                break;

            case 'comments': {
                const shown = JSON.stringify(elementComment(shownHandle()));
                state.comments = message.comments || [];
                state.commentStoreError = message.storeError || '';
                renderComments();
                settleResolve();
                // The pane's card shows the element's comment, and an open box closes when its comment goes.
                if (JSON.stringify(elementComment(shownHandle())) !== shown || commentBoxOrphaned(state.commentBox)) {
                    renderProperties();
                }
                break;
            }

            case 'commentError':
                if (message.requestId !== undefined) {
                    commentSaved(message.requestId, message.message || 'the app did not say why');
                } else {
                    settleResolve(true);
                    setStatus(message.message || 'The comment could not be changed.', 'error');
                }
                break;

            case 'commentAdded':
                commentSaved(message.requestId, undefined, message.id);
                break;


            case 'surfaces':
                state.surfaces = message.surfaces || [];
                renderSurfaces();
                break;

            case 'binding':
                if (!state.properties || message.handle !== state.properties.handle) { break; }
                state.bindings[message.name] = message.binding;
                renderProperties();
                break;

            case 'bindingRestoreConfirm':
                if (!state.properties || message.handle !== state.properties.handle) { break; }
                state.restoreConfirm = message.name;
                state.restoreConfirmScope = message.scope || '';
                state.restoreConfirmDisclosure = message.disclosure || '';
                renderProperties();
                break;

            case 'resource':
                if (!state.properties || message.handle !== state.properties.handle) { break; }
                state.resources[message.name] = message.resource;
                renderProperties();
                break;

            case 'layout':
                state.layout = message.layout;
                renderProperties();
                break;

            case 'focusChanged':
                if (!state.focusTracking) { break; }
                if (message.handle) {
                    showFocusNotice(message.notice || 'Focus moved to ' + (message.label || 'an element with no name'));
                    selectHandle(message.handle, { silent: false });
                    revealHandle(message.handle);
                } else if (message.notice) {
                    showFocusNotice(message.notice);
                }
                break;
        }
    });

    renderProperties();
    renderComments();
    renderSurfaces();
    vscode.postMessage({ type: 'ready', authored: state.authored });`;
