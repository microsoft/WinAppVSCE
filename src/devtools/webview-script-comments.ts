/**
 * Webview script fragment: the comments view and the surface switcher.
 */

export const COMMENTS_FRAGMENT = `
    // ───────────────────────── comments ─────────────────────────

    function renderComments() {
        // A rebuild would drop focus to the page; remember which comment action had it.
        const active = document.activeElement;
        const keep = active && el.commentsHost.contains(active) && active.dataset && active.dataset.commentId
            ? { id: active.dataset.commentId, action: active.dataset.action }
            : null;
        el.commentsHost.textContent = '';
        el.commentsHost.removeAttribute('role');

        const open = state.comments.filter(function (c) { return c.status === 'open'; });
        el.commentsBadge.textContent = String(open.length);
        // Hidden at zero so "no comments" reads as absence, not as a zero score.
        el.commentsBadge.classList.toggle('hidden', open.length === 0);

        if (state.commentStoreError) {
            const problem = document.createElement('div');
            problem.className = 'comment-store-error';
            problem.setAttribute('role', 'alert');
            problem.textContent = 'Saved comments cannot be read: ' + state.commentStoreError;
            el.commentsHost.appendChild(problem);
            if (keep) { el.tabComments.focus(); }
            return;
        }

        const count = document.createElement('div');
        count.className = 'comments-count';
        count.textContent = open.length + ' open';
        el.commentsHost.appendChild(count);

        const resolved = state.comments.filter(function (c) { return c.status === 'resolved'; });
        if (open.length === 0) {
            const empty = document.createElement('div');
            empty.className = 'props-empty';
            empty.textContent = resolved.length
                ? 'No open comments (' + resolved.length + ' resolved).'
                : 'No comments for this app yet. Pick an element and use Comment in its header; they are saved in your '
                    + 'project. An agent can read them with \u2018winapp devtools comments list --status open --json\u2019.';
            el.commentsHost.appendChild(empty);
        }

        // Open comments under their file, then the resolved ones, as the window lists them.
        const list = document.createElement('div');
        list.setAttribute('role', 'list');
        list.setAttribute('aria-label', 'UI comments');
        const files = [];
        for (const comment of open) {
            const key = comment.file ? fileLabel(comment.file) : '(source not resolved)';
            if (files.indexOf(key) === -1) { files.push(key); }
        }
        for (const key of files) {
            list.appendChild(commentCaption(key));
            for (const comment of open) {
                if ((comment.file ? fileLabel(comment.file) : '(source not resolved)') === key) {
                    list.appendChild(buildComment(comment));
                }
            }
        }
        if (resolved.length) {
            list.appendChild(commentCaption('RESOLVED (' + resolved.length + ')'));
            for (const comment of resolved) { list.appendChild(buildComment(comment)); }
        }
        if (list.childNodes.length) { el.commentsHost.appendChild(list); }

        const offscreen = open.filter(function (c) { return !c.handle && c.anchored !== false; }).length;
        if (offscreen && !state.appOffline) {
            const note = document.createElement('div');
            note.className = 'comments-offscreen';
            note.textContent = offscreen === 1
                ? '1 of these isn\u2019t on this screen right now, so it has no marker in the app.'
                : offscreen + ' of these aren\u2019t on this screen right now, so they have no marker in the app.';
            el.commentsHost.appendChild(note);
        }
        if (keep) { restoreCommentFocus(keep); }
    }

    function commentCaption(text) {
        const caption = document.createElement('div');
        caption.className = 'comments-caption';
        caption.setAttribute('role', 'heading');
        caption.setAttribute('aria-level', '3');
        caption.textContent = text;
        return caption;
    }

    /** Same action on the same comment, else the next comment's first action, else the tab. */
    function restoreCommentFocus(keep) {
        const buttons = Array.from(el.commentsHost.querySelectorAll('[data-action]'));
        const mine = buttons.filter(function (b) { return b.dataset.commentId === keep.id; });
        const target = mine.find(function (b) { return b.dataset.action === keep.action; })
            || mine[0] || buttons[0] || el.tabComments;
        target.focus();
    }

    function commentButton(comment, action, label, subject) {
        const button = document.createElement('button');
        button.type = 'button';
        button.className = 'plink';
        button.textContent = label;
        button.dataset.commentId = comment.id;
        button.dataset.action = action;
        button.setAttribute('aria-label', label + ': ' + subject);
        return button;
    }

    /** Why an open comment has no marker, in the window's words; with no app running there is no screen at all. */
    function absentLabel(comment) {
        if (comment.anchored === false) { return 'not linked to source'; }
        return state.appOffline ? 'app not running' : 'not on this screen';
    }

    function commentWhere(comment) {
        if (!comment.file) { return ''; }
        return fileLabel(comment.file) + (comment.line ? ':' + comment.line : '');
    }

    function commentSubject(comment) {
        const text = comment.text || '';
        return text.length > 40 ? text.slice(0, 40) + '\u2026' : text;
    }

    function buildComment(comment) {
        const done = comment.status === 'resolved';
        const live = !done && !!comment.handle;
        const subject = commentSubject(comment);
        const box = document.createElement('div');
        box.className = 'comment' + (done ? ' resolved' : '');
        box.setAttribute('role', 'listitem');

        const body = document.createElement('button');
        body.type = 'button';
        body.className = 'comment-body';
        body.dataset.commentId = comment.id;
        body.dataset.action = 'select';
        body.title = live ? 'Select this element'
            : done ? '' : 'Marker unavailable: ' + absentLabel(comment) + '. Use the actions on the row';
        const where = commentWhere(comment);
        body.setAttribute('aria-label', [comment.text || '', comment.element].filter(Boolean).join(' \u00B7 ')
            + (where ? ', ' + where : '') + (done ? ', resolved' : live ? '' : ', ' + absentLabel(comment)));

        const dot = document.createElement('span');
        dot.className = 'comment-dot' + (live ? ' live' : '');
        dot.setAttribute('aria-hidden', 'true');
        body.appendChild(dot);

        const main = document.createElement('span');
        main.className = 'comment-main';
        const text = document.createElement('span');
        text.className = 'comment-text';
        text.textContent = comment.text || '';
        main.appendChild(text);

        const meta = document.createElement('span');
        meta.className = 'comment-meta';
        if (!done && !live) {
            const chip = document.createElement('span');
            chip.className = 'comment-absent';
            chip.textContent = absentLabel(comment);
            meta.appendChild(chip);
        }
        if (comment.element) {
            const element = document.createElement('span');
            element.className = 'comment-el';
            element.textContent = comment.element;
            meta.appendChild(element);
        }
        if (where) {
            const at = document.createElement('span');
            at.className = 'comment-where';
            at.textContent = where;
            meta.appendChild(at);
        }
        main.appendChild(meta);
        body.appendChild(main);
        body.addEventListener('click', function () { goToComment(comment); });
        box.appendChild(body);

        if (comment.diagnostic) {
            // The reason a comment is unplaced is the thing to fix, so it is shown, not just flagged.
            const note = document.createElement('div');
            note.className = 'comment-diagnostic';
            note.textContent = comment.diagnostic;
            box.appendChild(note);
        }

        const actions = document.createElement('div');
        actions.className = 'comment-actions';
        if (comment.file) {
            const source = commentButton(comment, 'source', 'Open source', subject);
            source.title = 'Open ' + comment.file;
            source.addEventListener('click', function () {
                vscode.postMessage({ type: 'goToSource', file: comment.file, line: comment.line });
            });
            actions.appendChild(source);
        }
        if (comment.status === 'open') {
            const resolve = commentButton(comment, 'resolve', 'Resolve', subject);
            resolve.title = 'Mark this comment resolved';
            resolve.addEventListener('click', function () { resolveComment(comment); });
            actions.appendChild(resolve);
        }
        const remove = commentButton(comment, 'delete', 'Delete', subject);
        remove.title = 'Delete this comment (not the same as resolving it)';
        remove.addEventListener('click', function () {
            vscode.postMessage({ type: 'deleteComment', id: comment.id });
        });
        actions.appendChild(remove);
        box.appendChild(actions);
        return box;
    }

    /** Selects the comment's element and stays on Comments; an element not on screen says so instead. */
    function goToComment(comment) {
        if (comment.status === 'open' && comment.handle) {
            if (nodeForHandle(comment.handle)) {
                selectHandle(comment.handle);
            } else {
                // Not loaded (outside Just my XAML, or deeper than the first read); the host fetches it.
                vscode.postMessage({ type: 'revealElement', handle: comment.handle, keepView: true });
            }
            setStatus('Selected ' + (comment.element || 'the element') + ' for \u201C' + commentSubject(comment) + '\u201D.', 'info', false, true);
            return;
        }
        setStatus('That element isn\u2019t on this screen right now. '
            + (comment.file ? 'Its actions are on the row.' : 'This comment has no source file.'), 'info');
    }

    /** The banner of the resolve in flight, so it goes once the comment leaves the open list. */
    let resolving = null;

    function resolveComment(comment) {
        resolving = { id: comment.id, text: 'Resolving \u201C' + commentSubject(comment) + '\u201D\u2026' };
        setStatus(resolving.text, 'info');
        vscode.postMessage({ type: 'resolveComment', id: comment.id });
    }

    /** Clears the resolve banner when the list shows it done, or when a failure replaces it. */
    function settleResolve(failed) {
        if (!resolving) { return; }
        const id = resolving.id;
        if (!failed && state.comments.some(function (c) { return c.id === id && c.status === 'open'; })) { return; }
        if (el.statusText.textContent === resolving.text) { setStatus(''); }
        resolving = null;
    }

    // ───────────────── the selected element's comment, under Source ─────────────────

    const COMMENT_HINT = 'Enter to save \u00B7 Shift+Enter for a new line \u00B7 Esc to close';
    const NOT_LINKED_HINT = 'Not linked to source: this element has no XAML line, so the comment is saved without one.';

    /** Comments this pane saved, by element: one the engine could not place has no handle to find it by. */
    const savedHere = {};

    /** The element's open comment, so the pane edits it rather than starting a second one. */
    function elementComment(handle) {
        return state.comments.find(function (c) {
            return c.status === 'open' && !!handle && (c.handle === handle || (!c.handle && savedHere[handle] === c.id));
        }) || null;
    }

    /** The shown element has no declaration to anchor a comment to, as the header's missing source link says. */
    function elementUnlinked(handle) {
        const shown = state.properties;
        return !!shown && shown.handle === handle && !(shown.source && shown.source.file);
    }

    /** Whether the comment a box was opened to edit has since been resolved or deleted. An unreadable store proves neither. */
    function commentBoxOrphaned(box) {
        if (!box || !box.id || state.commentStoreError) { return false; }
        return !state.comments.some(function (c) { return c.id === box.id && c.status === 'open'; });
    }

    function openCommentBox(handle) {
        const existing = elementComment(handle);
        // The box edits the comment it opened on, never whichever one is first later.
        state.commentBox = { handle: handle, editing: true, status: '', id: existing ? existing.id : null };
        renderProperties();
        const text = el.propsHeader.querySelector('.comment-box-text');
        if (text) { text.focus(); }
    }

    /** The window's comment box or saved-comment card for the shown element, or null for neither. */
    function buildCommentBlock(handle) {
        if (!state.caps.canEdit || !handle) { return null; }
        if (state.commentBox && state.commentBox.handle !== handle) { state.commentBox = null; }
        const draft = state.commentDrafts[handle];
        if (!state.commentBox && draft !== undefined) {
            state.commentBox = {
                handle: handle, editing: true, id: draft.id,
                status: 'Your unsaved comment is back. Press Enter to save it, or Esc to discard it.',
            };
        }
        // As in the window, resolving or deleting the comment being edited closes its box.
        if (commentBoxOrphaned(state.commentBox) && !(state.commentSaving && state.commentSaving.handle === handle)) {
            state.commentBox = null;
            delete state.commentDrafts[handle];
            setStatus('The comment you were editing was resolved or deleted, so your edit was not saved.', 'info');
        }
        const existing = elementComment(handle);
        if (state.commentBox && state.commentBox.editing) { return commentEditor(handle, state.commentBox, draft); }
        return existing ? commentCard(existing, handle) : null;
    }

    function commentEditor(handle, box, draft) {
        const target = box.id ? state.comments.find(function (c) { return c.id === box.id; }) : null;
        const host = document.createElement('div');
        host.className = 'comment-box';
        const text = document.createElement('textarea');
        text.className = 'comment-box-text';
        text.rows = 3;
        text.placeholder = 'Comment on this element\u2026';
        text.setAttribute('aria-label', 'Comment');
        text.dataset.draft = '#comment';
        text.value = draft !== undefined ? draft.text : target ? target.text : '';
        text.readOnly = !!state.commentSaving && state.commentSaving.handle === handle;
        text.addEventListener('input', function () { state.commentDrafts[handle] = { text: text.value, id: box.id }; });
        text.addEventListener('keydown', function (event) {
            if (event.key === 'Escape') {
                event.preventDefault();
                event.stopPropagation();
                delete state.commentDrafts[handle];
                state.commentBox = null;
                renderProperties();
                return;
            }
            if (event.key !== 'Enter' || event.shiftKey) { return; }
            event.preventDefault();
            const value = text.value;
            if (text.readOnly || !value.trim() || commentBoxOrphaned(box)) { return; }
            state.commentDrafts[handle] = { text: value, id: box.id };
            state.commentSaving = { requestId: ++state.commentRequest, handle: handle };
            box.status = 'Saving\u2026';
            vscode.postMessage({
                type: 'addComment', handle: handle, text: value.trim(),
                requestId: state.commentSaving.requestId, id: box.id || undefined,
            });
            renderProperties();
        });
        host.appendChild(text);
        const status = document.createElement('div');
        status.className = 'comment-box-status';
        status.setAttribute('role', 'status');
        status.setAttribute('aria-live', 'polite');
        status.textContent = box.status || (elementUnlinked(handle) ? NOT_LINKED_HINT + ' ' + COMMENT_HINT : COMMENT_HINT);
        host.appendChild(status);
        return host;
    }

    function commentCard(comment, handle) {
        const card = document.createElement('div');
        card.className = 'comment-card';

        const icon = document.createElement('span');
        icon.className = 'comment-card-icon';
        icon.setAttribute('aria-hidden', 'true');
        icon.textContent = '\uE90A';
        card.appendChild(icon);

        const main = document.createElement('div');
        main.className = 'comment-card-main';
        const text = document.createElement('div');
        text.className = 'comment-card-text';
        text.textContent = comment.text || '';
        main.appendChild(text);
        const meta = document.createElement('div');
        meta.className = 'comment-card-meta';
        meta.textContent = 'Open \u00B7 ' + comment.id + (comment.anchored === false ? ' \u00B7 not linked to source' : '');
        main.appendChild(meta);
        card.appendChild(main);

        const edit = document.createElement('button');
        edit.type = 'button';
        edit.className = 'plink';
        edit.textContent = 'Edit';
        edit.setAttribute('aria-label', 'Edit comment');
        edit.addEventListener('click', function () { openCommentBox(handle); });
        card.appendChild(edit);

        const resolve = document.createElement('button');
        resolve.type = 'button';
        resolve.className = 'pbtn';
        resolve.textContent = '\u2713 Resolve';
        resolve.setAttribute('aria-label', 'Resolve comment');
        resolve.addEventListener('click', function () { resolveComment(comment); });
        card.appendChild(resolve);
        return card;
    }

    const SAVE_FAILED = 'Couldn\u2019t save the comment: ';

    /** Answers a save from the comment box; another element's box may be open by now. */
    function commentSaved(requestId, failure, id) {
        const saving = state.commentSaving;
        if (!saving || saving.requestId !== requestId) { return; }
        state.commentSaving = null;
        const box = state.commentBox && state.commentBox.handle === saving.handle ? state.commentBox : null;
        if (failure) {
            if (box) { box.status = SAVE_FAILED + failure; }
            else { setStatus(SAVE_FAILED + failure, 'error'); }
        } else {
            delete state.commentDrafts[saving.handle];
            if (id) { savedHere[saving.handle] = id; }
            if (box) { state.commentBox = null; }
            if (elementUnlinked(saving.handle)) { setStatus('Saved. Not linked to source.', 'info', false, true); }
            else if (el.statusText.textContent.indexOf(SAVE_FAILED) === 0) { setStatus(''); }
        }
        renderProperties();
    }

    function nodeForHandle(handle) {
        let found = null;
        function walk(node) {
            if (found) { return; }
            if (node.handle === handle) { found = node; return; }
            for (const child of node.children || []) { walk(child); }
        }
        for (const root of state.roots) { walk(root); }
        return found;
    }

    function renderSurfaces() {
        el.surface.textContent = '';
        const active = state.surfaces.filter(function (s) { return s.active; })[0];
        el.surface.appendChild(dropdown(
            state.surfaces.map(function (s) {
                return { value: s.id, label: s.title || s.id };
            }),
            active ? active.id : '',
            'Window',
            function (picked) {
                vscode.postMessage({ type: 'setSurface', surface: picked });
            },
        ));
        // A single window needs no switcher, and showing one is noise.
        el.surface.classList.toggle('hidden', state.surfaces.length < 2);
    }

    window.addEventListener('resize', scheduleRender);`;
