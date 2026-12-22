/**
 * Webview script fragment: property editors (dropdown, colour picker, text, number, enum and
 * multi-field) and the staged commit path that posts an edit back to the host.
 */

export const EDITORS_FRAGMENT = `    /* ── Dropdown ───────────────────────────────────────────────────────
       A native select renders its popup through the OS, which ignores the
       VS Code theme, so the manifest editor replaced it with plain elements
       long ago. This is that control, as a value picker: the shared classes
       give the popup, and the trigger carries the current value.
       ─────────────────────────────────────────────────────────────────── */

    /** The menu currently open, so opening one closes the last. */
    let openDrop = null;
    let propsRenderPending = false;
    let dropSeq = 0;

    function closeDrop() {
        if (!openDrop) { return; }
        openDrop.menu.classList.remove('open');
        openDrop.btn.setAttribute('aria-expanded', 'false');
        openDrop.btn.removeAttribute('aria-activedescendant');
        openDrop = null;
        // Flush a refresh held while the menu was open, unless another menu opened meanwhile.
        if (propsRenderPending) {
            queueMicrotask(function () { if (!openDrop && propsRenderPending) { renderProperties(); } });
        }
    }

    document.addEventListener('click', function (ev) {
        if (openDrop && !openDrop.root.contains(ev.target)) { closeDrop(); }
    });

    /**
     * options: array of strings, or of { value, label } pairs.
     * onPick receives the chosen value. Returns the root element.
     */
    function dropdown(options, value, ariaLabel, onPick) {
        const items = options.map(function (o) {
            return typeof o === 'string' ? { value: o, label: o } : o;
        });
        const current = items.filter(function (i) { return i.value === value; })[0];

        const root = document.createElement('div');
        root.className = 'custom-dropdown pdrop';

        const btn = document.createElement('button');
        btn.type = 'button';
        btn.className = 'pdrop-btn';
        btn.setAttribute('aria-haspopup', 'listbox');
        btn.setAttribute('aria-expanded', 'false');
        // A select-only combobox: the label names its purpose and the shown value is read as its value.
        btn.setAttribute('role', 'combobox');
        btn.setAttribute('aria-label', ariaLabel);
        const shown = current ? current.label : (value || '');
        const menuId = 'pdrop-' + (++dropSeq);
        btn.setAttribute('aria-controls', menuId);

        const label = document.createElement('span');
        label.className = 'pdrop-label';
        label.textContent = shown;
        btn.appendChild(label);

        const chev = document.createElement('span');
        chev.className = 'pdrop-chev';
        chev.textContent = '\\uE70D';
        chev.setAttribute('aria-hidden', 'true');
        btn.appendChild(chev);
        root.appendChild(btn);

        const menu = document.createElement('div');
        menu.className = 'custom-dropdown-menu';
        menu.id = menuId;
        menu.setAttribute('role', 'listbox');
        menu.setAttribute('aria-label', ariaLabel);

        const rows = items.map(function (item, i) {
            const row = document.createElement('div');
            row.id = menuId + '-' + i;
            row.className = 'custom-dropdown-item'
                + (item.value === value ? ' selected' : '')
                + (item.disabled ? ' disabled' : '');
            row.setAttribute('role', 'option');
            row.setAttribute('data-value', item.value);
            row.setAttribute('aria-selected', item.value === value ? 'true' : 'false');
            if (item.disabled) { row.setAttribute('aria-disabled', 'true'); }
            if (item.title) { row.title = item.title; }
            row.textContent = item.label;
            row.addEventListener('click', function (ev) {
                ev.stopPropagation();
                if (item.disabled) { return; }
                closeDrop();
                btn.focus();
                if (item.value === value) { return; }
                // Show the pick at once; a caller that keeps this dropdown (binding mode) never rebuilds it.
                value = item.value;
                label.textContent = item.label;
                focused = i;
                rows.forEach(function (other, j) {
                    const on = items[j].value === value;
                    other.classList.toggle('selected', on);
                    other.setAttribute('aria-selected', on ? 'true' : 'false');
                });
                onPick(item.value);
            });
            menu.appendChild(row);
            return row;
        });
        root.appendChild(menu);

        // Tracks the keyboard cursor, which starts on the current value.
        let focused = Math.max(0, items.map(function (i) { return i.value; }).indexOf(value));

        function paintFocus() {
            rows.forEach(function (row, i) { row.classList.toggle('focused', i === focused); });
            const row = rows[focused];
            if (row) { btn.setAttribute('aria-activedescendant', row.id); }
            if (row && row.scrollIntoView) { row.scrollIntoView({ block: 'nearest' }); }
        }

        function open() {
            closeDrop();
            menu.classList.add('open');
            btn.setAttribute('aria-expanded', 'true');
            openDrop = { root: root, menu: menu, btn: btn };
            paintFocus();
        }

        btn.addEventListener('click', function (ev) {
            ev.stopPropagation();
            if (menu.classList.contains('open')) { closeDrop(); } else { open(); }
        });

        root.addEventListener('keydown', function (ev) {
            const isOpen = menu.classList.contains('open');
            if (ev.key === 'Escape') {
                if (!isOpen) { return; }
                closeDrop();
                btn.focus();
            } else if (ev.key === 'ArrowDown' || ev.key === 'ArrowUp') {
                if (!isOpen) { open(); return; }
                const step = ev.key === 'ArrowDown' ? 1 : rows.length - 1;
                for (let n = 0; n < rows.length; n++) {
                    focused = (focused + step) % rows.length;
                    if (!items[focused].disabled) { break; }
                }
                paintFocus();
            } else if (ev.key === 'Enter' || ev.key === ' ') {
                if (!isOpen) { open(); } else if (rows[focused]) { rows[focused].click(); }
            } else {
                // Tab moves on: an open list left behind would cover the next field.
                if (ev.key === 'Tab' && isOpen) { closeDrop(); }
                return;
            }
            ev.preventDefault();
        });
        root.addEventListener('focusout', function (ev) {
            if (openDrop && openDrop.root === root && ev.relatedTarget && !root.contains(ev.relatedTarget)) { closeDrop(); }
        });

        return root;
    }

    /** A cleared Object property (Content) reports no edit kind; keep editing it the way it was edited. */
    function expansionProp(liveProp, payload) {
        const record = state.edited[editKey(payload.handle, liveProp.name)];
        return record && record.editKind && READONLY_EDIT_KINDS.has(liveProp.editKind || '')
            && !READONLY_EDIT_KINDS.has(record.editKind)
            ? Object.assign({}, liveProp, { editKind: record.editKind, writeType: liveProp.writeType || record.writeType })
            : liveProp;
    }

    /** A brush edits as a whole colour; a value the engine can't show (a gradient, null) still takes one of writeType. */
    function propEditable(prop, payload) {
        const writableWhenMissing = !!prop.writeType && valueIsMissing(prop);
        return payload.canEdit
            && state.caps.canEdit
            && !prop.redacted
            && !prop.parent
            && !isReadOnlyProp(prop)
            && (!READONLY_EDIT_KINDS.has(prop.editKind || '') || writableWhenMissing)
            && (!(prop.children && prop.children.length) || prop.editKind === 'color' || writableWhenMissing);
    }

    function readOnlyNoted(prop, payload) {
        return payload.canEdit && state.caps.canEdit && !prop.redacted && !prop.parent && isReadOnlyProp(prop);
    }

    /** Whether the expansion card would show anything; a row with an empty card gets no chevron. */
    function hasExpansion(liveProp, payload) {
        const prop = expansionProp(liveProp, payload);
        return propEditable(prop, payload) || readOnlyNoted(prop, payload)
            || !!authoredOrigin(prop) || !!(prop.chain && prop.chain.length > 1)
            || !!prop.binding || bindingReplacedHere(payload.handle, prop);
    }

    /**
     * The expansion card. Block order mirrors the native window exactly:
     * KIND, the selected kind's editor, any staged change, EDITED, then
     * DIAGNOSIS.
     */
    function buildExpansion(liveProp, payload) {
        const card = document.createElement('div');
        card.className = 'pexpand';
        const prop = expansionProp(liveProp, payload);

        if (propEditable(prop, payload)) {
            const kind = activeKind(prop);

            card.appendChild(caption('KIND'));
            // Choosing a kind stages it; nothing reaches the app until Apply, as in the window.
            // An x:Bind is compiled into the app, so it is listed but cannot be picked.
            card.appendChild(dropdown(
                KIND_CHOICES.map(function (c) {
                    return c.value === 'xbind'
                        ? Object.assign({ disabled: true, title: '{x:Bind} is compiled into the app and cannot be created or changed at run time.' }, c)
                        : c;
                }),
                kindChoiceOf(kind, prop, payload.handle),
                'Kind of value for ' + prop.name,
                function (picked) {
                    if (picked === 'themeResource' || picked === 'staticResource') {
                        const key = editKey(payload.handle, prop.name);
                        (state.editorChoice[key] || (state.editorChoice[key] = {})).theme = picked === 'themeResource';
                        picked = 'resource';
                    } else if (picked === 'literal') {
                        picked = literalKind(prop);
                    }
                    if (picked === currentKind(prop) || ['binding', 'xbind', 'resource'].includes(picked)) {
                        delete state.staged[prop.name];
                        state.applied[prop.name] = picked;
                    } else {
                        state.staged[prop.name] = { kind: picked };
                    }
                    renderProperties();
                },
            ));

            const staged = state.staged[prop.name];
            if (LITERAL_KINDS.includes(kind)) { card.appendChild(caption(literalCaption(kind, prop), true)); }
            card.appendChild(buildEditor(kind,
                staged && staged.value !== undefined ? Object.assign({}, prop, { value: staged.value }) : prop,
                payload));
            if (animationWins(prop)) {
                card.appendChild(note('An active animation or visual state supplies this value; your edit shows when it ends.'));
            }
            if (staged) { card.appendChild(buildStaged(prop, staged)); }
            const refused = state.editErrors[editKey(payload.handle, prop.name)];
            if (refused) {
                const error = note(refused);
                error.classList.add('perror');
                error.setAttribute('role', 'alert');
                card.appendChild(error);
            }
            if (prop.reactor && prop.reactor.warning) { card.appendChild(note(prop.reactor.warning)); }

            if (isEdited(payload.handle, prop.name)) {
                const record = state.edited[editKey(payload.handle, prop.name)];
                card.appendChild(caption('EDITED', true));
                const was = document.createElement('div');
                was.className = 'pwit-text';
                const before = record.replaced || glyphLabel(record.value) || record.value || 'empty';
                was.textContent = record.wasSet ? 'was ' + before : 'was ' + before + ' (not set on this element)';
                card.appendChild(was);
                if (record.engine && record.undoable === false) {
                    card.appendChild(note('Restore original is not available: '
                        + (record.undoReason || 'the app could not save what this edit replaced') + '.'));
                } else if (record.unwritable) {
                    card.appendChild(note('Restore original is not available: the previous local value cannot be written back as text.'));
                }
            }

            // Only a literal over the resource loses it; a live key (or the restored authored one) still follows the theme.
            // A remembered authored key is assigned again by Restore original, so nothing is lost.
            const restoresKey = !!(state.edited[editKey(payload.handle, prop.name)] || {}).resource;
            if (prop.valueSource === 'DevTools' && isResourceAuthored(prop) && !prop.liveResourceKey && !restoresKey) {
                card.appendChild(note('A live value replaced ' + (prop.authored || 'the resource reference')
                    + '. Restore original writes the old value back but cannot reconnect the resource; restart the app for that.'));
            }

            card.appendChild(buildValueActions(prop, payload));
        } else if (readOnlyNoted(prop, payload)) {
            card.appendChild(note('Read-only: ' + prop.name + ' can\\u2019t be set on this element.'));
        }

        const derived = buildDerived(prop, payload);
        if (derived) { card.appendChild(derived); }
        if (prop.binding || bindingReplacedHere(payload.handle, prop)) { card.appendChild(buildDiagnosis(prop, payload)); }
        return card;
    }

    /** The window's DERIVED FROM line: a Reactor element's C#, else what the XAML authored. */
    function authoredOrigin(prop) {
        if (prop.reactor) { return prop.reactor.origin; }
        const authored = prop.authored || '';
        const inner = /^\\{.*\\}$/.test(authored.trim()) ? authored.trim().slice(1, -1).trim() : '';
        if (prop.authoredKind && prop.authoredKind !== 'literal' && authored) {
            return (ORIGIN_CHIPS[prop.authoredKind] || 'BIND') + '  \\u00B7  ' + (inner || prop.authoredKey || authored);
        }
        if (prop.authoredKind === 'literal') { return 'LITERAL  \\u00B7  ' + authored; }
        if (prop.binding) {
            const live = /^\\{.*\\}$/.test(prop.binding.trim()) ? prop.binding.trim().slice(1, -1).trim() : prop.binding;
            return 'BIND  \\u00B7  ' + live + '   (read from the live element)';
        }
        if (prop.valueSource === 'Binding') { return 'Binding expression unavailable.'; }
        return '';
    }

    /**
     * DERIVED FROM, as the native window lays it out: the app's source, then every source competing
     * for the value with the winner marked. Absent when there is neither.
     */
    function buildDerived(prop, payload) {
        const origin = authoredOrigin(prop);
        const chain = prop.chain && prop.chain.length > 1 ? prop.chain : null;
        if (!origin && !chain) { return null; }
        const host = document.createElement('div');
        host.className = 'pchain';
        host.appendChild(caption('DERIVED FROM', true));
        const who = function (text) {
            const line = document.createElement('div');
            line.className = 'pwit-who';
            line.textContent = text;
            host.appendChild(line);
        };
        if (origin) {
            who('the app\\u2019s source');
            const line = document.createElement('div');
            line.className = 'pwit-text';
            line.textContent = origin;
            host.appendChild(line);
        }
        if (!chain) { return host; }
        const kind = currentKind(prop);
        who(kind === 'resource' ? 'the runtime\\u2019s precedence chain - a resolved resource keeps no key'
            : kind === 'xbind' ? 'the runtime\\u2019s precedence chain - a compiled binding lands as a plain local value'
                : 'the runtime\\u2019s precedence chain');
        const edited = isEdited(payload.handle, prop.name);
        for (const entry of chain) {
            const line = document.createElement('div');
            line.className = 'pwit-text' + (entry.winner ? ' winner' : '');
            // A bare handle number means nothing to a reader; name the type instead.
            const value = /^\\d{10,}$/.test(entry.value || '') ? shortTypeName(prop.valueType || '') : (glyphLabel(entry.value) || entry.value);
            let text = (entry.winner ? '\\u25B8 ' : '   ') + entry.source + '  ' + value;
            if (entry.winner && entry.source === 'Local' && edited) {
                text += '   set by DevTools';
            } else if (entry.file && entry.line) {
                text += '   ' + String(entry.file).split(/[\\\\/]/).pop() + ':' + entry.line;
            }
            line.textContent = text;
            host.appendChild(line);
        }
        return host;
    }

    /** Restore original and Clear value, offered only where they can act. */
    function buildValueActions(prop, payload) {
        const actions = document.createElement('div');
        actions.className = 'prow-actions';

        if (isEdited(payload.handle, prop.name)) {
            const record = state.edited[editKey(payload.handle, prop.name)];
            const restore = document.createElement('button');
            restore.type = 'button';
            restore.className = 'pbtn';
            restore.textContent = 'Restore original';
            restore.setAttribute('aria-label', 'Restore original value of ' + prop.name);
            // An engine edit can be restored only once the app has answered every edit sent for this property.
            restore.disabled = !!(record && (record.unwritable || (record.engine
                && (record.pending || record.undoable === false || state.editsInFlight[editKey(payload.handle, prop.name)]))));
            restore.addEventListener('click', function () { restoreOriginal(payload.handle, prop); });
            actions.appendChild(restore);
        } else if (state.appChanged[editKey(payload.handle, prop.name)]) {
            actions.appendChild(note('The app changed ' + prop.name + ' since your edit, so there\u2019s nothing to restore.'));
        }

        if (canClear(prop, payload)) {
            const clear = document.createElement('button');
            clear.type = 'button';
            clear.className = 'pbtn';
            clear.textContent = 'Clear value';
            clear.setAttribute('aria-label', 'Clear value of ' + prop.name);
            clear.addEventListener('click', function () { clearValue(payload.handle, prop); });
            actions.appendChild(clear);
        }
        return actions;
    }

    /** What a literal write costs when the value currently follows a binding or resource. */
    function linkLossWarning(prop, nextKind) {
        if (nextKind === 'binding' || nextKind === 'xbind' || nextKind === 'resource') { return ''; }
        const now = currentKind(prop);
        if (now === 'binding' || now === 'xbind') {
            return 'It replaces the binding, so its source stops updating this property until you use Restore binding.';
        }
        if (now === 'resource') {
            return 'It replaces ' + (prop.authored || 'the resource reference') + ', which cannot be reconnected live; restart the app to get it back.';
        }
        return '';
    }

    function buildStaged(prop, staged) {
        const box = document.createElement('div');
        box.className = 'pstaged';

        const head = document.createElement('div');
        head.className = 'pstaged-head';
        head.textContent = 'Staged, not applied';
        box.appendChild(head);

        const body = document.createElement('div');
        body.className = 'pstaged-body';
        body.textContent = 'This will write the value as a Literal.';
        const warning = linkLossWarning(prop, staged.kind);
        if (warning) { body.textContent += ' ' + warning; }
        box.appendChild(body);

        const actions = document.createElement('div');
        actions.className = 'prow-actions';

        const apply = document.createElement('button');
        apply.type = 'button';
        apply.className = 'pbtn primary';
        apply.textContent = 'Apply';
        apply.addEventListener('click', function () {
            commit(state.properties.handle, prop,
                staged.value === undefined ? prop.value : staged.value, { apply: true });
        });
        actions.appendChild(apply);

        const cancel = document.createElement('button');
        cancel.type = 'button';
        cancel.className = 'pbtn';
        cancel.textContent = 'Cancel';
        cancel.addEventListener('click', function () {
            delete state.staged[prop.name];
            renderProperties();
        });
        actions.appendChild(cancel);

        box.appendChild(actions);
        return box;
    }

    /** BINDING: status, source, path and mode, current value, and the walk. */
    function buildDiagnosis(prop, payload) {
        const host = document.createElement('div');
        host.appendChild(caption('BINDING', true));

        // A live write leaves nothing to diagnose; only Restore applies, as in the native window.
        const replaced = bindingReplacedHere(payload.handle, prop);
        const info = replaced ? null : state.bindings[prop.name];
        if (replaced) {
            host.appendChild(note('A live edit replaced this binding; its source no longer updates ' + prop.name + '.'));
        } else if (!info) {
            host.appendChild(note('Diagnosing...'));
            return host;
        } else if (info.unavailable) {
            host.appendChild(note(info.message || 'Binding diagnosis is not available for this app.'));
            return host;
        }
        if (info) { appendDiagnosis(host, info); }
        if (!replaced) { return host; }

        const actions = document.createElement('div');
        actions.className = 'prow-actions';
        const restore = document.createElement('button');
        restore.type = 'button';
        restore.className = 'pbtn';
        restore.textContent = 'Restore binding';
        restore.addEventListener('click', function () {
            vscode.postMessage({
                type: 'restoreBinding',
                handle: payload.handle,
                name: prop.name,
                // Second press is the consent the engine asks for.
                confirm: state.restoreConfirm === prop.name,
            });
        });
        actions.appendChild(restore);
        host.appendChild(actions);

        if (state.restoreConfirm === prop.name) {
            restore.textContent = 'Restore binding (confirm)';
            restore.classList.add('needs-confirm');
            host.appendChild(note(
                'This re-pushes every compiled binding on '
                + (state.restoreConfirmScope || 'the owning page')
                + ' and can undo other live edits there.'
                + (state.restoreConfirmDisclosure ? ' ' + state.restoreConfirmDisclosure : '')
                + ' Press again to go ahead.'));
        } else if (prop.authoredKind === 'xBind') {
            host.appendChild(note('Re-applies every x:Bind on this page.'));
        }
        return host;
    }

    /** Status, source, path and mode, value, and the path walk of a live binding. */
    function appendDiagnosis(host, info) {
        const grid = document.createElement('div');
        grid.className = 'pbind-grid';
        addPair(grid, 'Status', info.status || 'unknown', info.ok === false);
        if (info.reason) { addPair(grid, 'Reason', info.reason, info.ok === false); }
        addPair(grid, 'Source', info.source || '(none)', false);
        addPair(grid, 'Path \\u00B7 Mode', (info.path || '') + ' \\u00B7 ' + (info.mode || ''), false);
        // As the native window shows it: a broken binding produced nothing, a working one an empty string.
        const value = info.value === undefined || info.value === null ? '' : String(info.value);
        addPair(grid, 'Value', value || (info.ok === false ? '(none)' : '(empty)'), false);
        host.appendChild(grid);
    }

    function addPair(grid, key, value, bad) {
        const k = document.createElement('div');
        k.className = 'pbind-key';
        k.textContent = key;
        grid.appendChild(k);

        const v = document.createElement('div');
        if (bad) { v.className = 'pbind-bad'; }
        v.textContent = value;
        grid.appendChild(v);
    }

    /**
     * Exactly one editor is shown at a time, selected by KIND. This mirrors the
     * native window, where all eight editors exist in the template and
     * visibility — not construction — picks the live one.
     */
    function buildEditor(kind, prop, payload) {
        switch (kind) {
            case 'bool': return boolEditor(prop, payload);
            case 'enum': return enumEditor(prop, payload);
            case 'color': return colorEditor(prop, payload);
            case 'fields': return fieldsEditor(prop, payload);
            case 'resource': return resourceEditor(prop, payload);
            case 'binding': return bindingEditor(prop, payload);
            case 'xbind': return xbindEditor(prop, payload);
            default: return textEditor(prop, payload);
        }
    }

    function textEditor(prop, payload) {
        // An unset, null or unreadable value is a state, not text to edit; the box starts empty and says so.
        // An icon glyph is seeded as XAML writes it (&#xE721;), since the character itself can't be drawn here.
        const seed = valueIsMissing(prop) ? '' : (glyphMarkup(prop.value) || String(prop.value ?? ''));
        // A single-line box keeps only the first line, so a multi-line value gets a multi-line editor.
        const multiline = /[\\r\\n]/.test(seed);
        const input = document.createElement(multiline ? 'textarea' : 'input');
        const wasStaged = !!state.staged[prop.name];
        if (!multiline) { input.type = 'text'; }
        input.className = 'pfield' + (multiline ? ' pfield-multiline' : '');
        input.value = seed;
        // A textarea reads \\r and \\r\\n back as \\n, so compare with what the box shows, not the raw value.
        const shown = input.value;
        const placeholder = missingValuePlaceholder(prop);
        if (placeholder) { input.placeholder = placeholder; }
        if (multiline) { input.title = 'Enter applies. Shift+Enter adds a new line'; }
        // 'number' is a distinct engine editKind; keep the text box but ask
        // touch keyboards for digits.
        if (prop.editKind === 'number') { input.inputMode = 'decimal'; }
        input.setAttribute('aria-label', prop.name);
        input.dataset.draft = prop.name;
        // Lets a re-render for another element save this draft where it was typed.
        input.saveDraft = function (value) {
            if (!wasStaged && value !== shown) { commit(payload.handle, prop, value); }
        };
        input.addEventListener('keydown', function (event) {
            if (event.key === 'Enter' && !(multiline && event.shiftKey && !event.ctrlKey)) {
                event.preventDefault();
                // As in the native window, an unchanged value is not written: it would replace a Style or resource value.
                if (!wasStaged && input.value === shown) { return; }
                input.dataset.committed = '1';
                commit(payload.handle, prop, input.value);
            } else if (event.key === 'Escape') {
                input.value = seed;
                input.blur();
            }
        });
        input.addEventListener('input', function () {
            delete input.dataset.committed;
            if (state.staged[prop.name]) { state.staged[prop.name].value = input.value; }
        });
        input.addEventListener('blur', function () {
            // A re-render replaces this box; that is not the user leaving it.
            if (propsRendering) { return; }
            // A committed box may still show the pre-edit payload; never write that back.
            if (input.dataset.committed === '1') { return; }
            if (input.value !== shown) { commit(payload.handle, prop, input.value); }
        });
        return input;
    }

    function boolEditor(prop, payload) {
        const label = document.createElement('label');
        label.className = 'pnote';

        const box = document.createElement('input');
        box.type = 'checkbox';
        box.checked = /^true$/i.test(String(prop.value));
        box.setAttribute('aria-label', prop.name);
        box.addEventListener('change', function () {
            commit(payload.handle, prop, box.checked ? 'True' : 'False');
        });
        label.appendChild(box);
        label.appendChild(document.createTextNode(box.checked ? ' True' : ' False'));
        return label;
    }

    function enumEditor(prop, payload) {
        return dropdown(
            enumOptionsFor(prop) || [],
            prop.value,
            prop.name,
            function (picked) { commit(payload.handle, prop, picked); },
        );
    }

    function colorEditor(prop, payload) {
        const host = document.createElement('div');
        host.className = 'pcolor';

        const hex = normalizeHex(prop.value);

        const swatch = document.createElement('input');
        swatch.type = 'color';
        swatch.className = 'pswatch';
        // Chromium names a colour input by RGB only; the label carries the full value, alpha included.
        swatch.setAttribute('aria-label', prop.name + ' color ' + (prop.value || ''));
        if (hex) { swatch.value = hex; }
        host.appendChild(swatch);

        const text = document.createElement('input');
        text.type = 'text';
        text.className = 'pfield';
        // A gradient or null has no colour text; the box starts empty and says so, as the text editor does.
        text.value = valueIsMissing(prop) ? '' : prop.value;
        const placeholder = missingValuePlaceholder(prop);
        if (placeholder) { text.placeholder = placeholder; }
        text.setAttribute('aria-label', prop.name);
        text.dataset.draft = prop.name;
        host.appendChild(text);
        const seedText = text.value;

        let originalText;
        swatch.addEventListener('coloropen', function () { originalText = text.value; });
        swatch.addEventListener('colorcancel', function () { text.value = originalText; });
        swatch.addEventListener('input', function () {
            text.value = swatch.value;
        });
        swatch.addEventListener('change', function () {
            commit(payload.handle, prop, text.value);
        });
        text.addEventListener('keydown', function (event) {
            if (event.key === 'Enter') {
                event.preventDefault();
                if (!state.staged[prop.name] && text.value === seedText) { return; }
                commit(payload.handle, prop, text.value);
            }
        });
        text.addEventListener('input', function () {
            delete text.dataset.committed;
            if (state.staged[prop.name]) { state.staged[prop.name].value = text.value; }
        });

        // One-click common values; each goes through commit, so staging still applies.
        const presets = document.createElement('div');
        presets.className = 'pcolor-presets';
        presets.setAttribute('role', 'group');
        presets.setAttribute('aria-label', prop.name + ' color presets');
        for (const preset of COLOR_PRESETS) {
            const chip = document.createElement('button');
            chip.type = 'button';
            const transparent = preset.value === '#00000000';
            chip.className = 'pcolor-preset' + (transparent ? ' transparent' : '');
            chip.style.backgroundColor = transparent ? 'transparent' : '#' + preset.value.slice(3);
            chip.title = preset.name + ' (' + preset.value + ')';
            chip.setAttribute('aria-label', 'Set ' + prop.name + ' to ' + preset.name);
            chip.addEventListener('click', function () {
                text.value = preset.value;
                if (preset.value !== '#00000000') { swatch.value = '#' + preset.value.slice(3); }
                commit(payload.handle, prop, preset.value);
            });
            presets.appendChild(chip);
        }
        host.appendChild(presets);
        return host;
    }

    /** The Windows default palette, plus the values people reach for when debugging layout. */
    const COLOR_PRESETS = [
        { name: 'Transparent', value: '#00000000' },
        { name: 'Black', value: '#FF000000' },
        { name: 'White', value: '#FFFFFFFF' },
        { name: 'Gray', value: '#FF808080' },
        { name: 'Red', value: '#FFE81123' },
        { name: 'Orange', value: '#FFF7630C' },
        { name: 'Yellow', value: '#FFFFB900' },
        { name: 'Green', value: '#FF107C10' },
        { name: 'Blue', value: '#FF0078D4' },
        { name: 'Purple', value: '#FF881798' },
    ];

    /** Accepts #RGB, #RRGGBB and #AARRGGBB; the picker only understands the middle one. */
    function normalizeHex(value) {
        const match = /^#([0-9a-f]{3,8})$/i.exec(String(value || '').trim());
        if (!match) { return null; }
        const digits = match[1];
        if (digits.length === 8) { return '#' + digits.slice(2); }
        if (digits.length === 6) { return '#' + digits; }
        if (digits.length === 3) {
            return '#' + digits[0] + digits[0] + digits[1] + digits[1] + digits[2] + digits[2];
        }
        return null;
    }

    function fieldsEditor(prop, payload) {
        const names = fieldNamesFor(prop) || [];
        const parts = String(prop.value || '').split(',');

        const host = document.createElement('div');
        host.className = 'pfields';
        const inputs = [];

        for (let i = 0; i < names.length; i++) {
            const input = document.createElement('input');
            input.type = 'text';
            input.className = 'pfield';
            input.value = (parts[i] === undefined ? (parts[0] || '') : parts[i]).trim();
            input.setAttribute('aria-label', prop.name + ' ' + names[i]);
            input.dataset.draft = prop.name + '/' + i;
            input.dataset.draftGroup = prop.name;
            input.title = names[i];
            inputs.push(input);
            host.appendChild(input);
        }

        // XAML writes a Thickness as 10, 10,20 or 1,2,3,4; one field holding that is the whole value, not one side.
        function joined() {
            const values = inputs.map(function (field) { return field.value.trim(); });
            const whole = values.find(function (v) { return /[,\\s]/.test(v); });
            if (whole === undefined) { return values.join(','); }
            const typed = whole.split(/[\\s,]+/).filter(Boolean);
            if (typed.length === 1) { return names.map(function () { return typed[0]; }).join(','); }
            if (typed.length === 2 && names[0] === 'Left') { return [typed[0], typed[1], typed[0], typed[1]].join(','); }
            return typed.join(',');
        }
        const unchanged = joined();
        function send() {
            if (!state.staged[prop.name] && joined() === unchanged) { return; }
            commit(payload.handle, prop, joined());
        }
        for (const input of inputs) {
            input.addEventListener('input', function () {
                inputs.forEach(function (field) { delete field.dataset.committed; });
                if (state.staged[prop.name]) {
                    state.staged[prop.name].value = joined();
                }
            });
            input.addEventListener('keydown', function (event) {
                if (event.key === 'Enter') { event.preventDefault(); send(); }
            });
        }
        return host;
    }

    /** Keys seen on this element, shown until Resource.list answers. */
    function resourceKeySuggestions(prop) {
        const keys = new Set();
        for (const row of (state.properties && state.properties.props) || []) {
            if (isResourceAuthored(row) && row.authoredKey) { keys.add(row.authoredKey); }
        }
        for (const key of Object.keys(state.assigned)) { keys.add(state.assigned[key].key); }
        return Array.from(keys).sort();
    }

    /**
     * Sends a resource or binding edit, remembering the original so Restore original can undo it.
     * One at a time per property: the host keeps undo steps only from the first edit, so a second
     * edit sent before the first is answered could not tell which one that was.
     */
    function applyEdit(handle, prop, type, fields, previousAssigned) {
        const key = editKey(handle, prop.name);
        if (state.editsInFlight[key]) { return; }
        state.editsInFlight[key] = { assigned: previousAssigned };
        delete state.editErrors[key];
        const firstEdit = recordOriginal(handle, prop, true);
        if (firstEdit) {
            const record = state.edited[editKey(handle, prop.name)];
            record.pending = true;
            // A new binding replaces the old expression, not its value, so that is what "was" names.
            if (type === 'installBinding') { record.replaced = prop.binding || (record.bound ? prop.authored : undefined); }
        }
        noteOwnWrite(handle, prop);
        vscode.postMessage(Object.assign({ type: type, handle: handle, name: prop.name, firstEdit: firstEdit }, fields));
        renderProperties();
    }

    /** Enter in the box applies, and so does the primary button under it. */
    function applyControls(box, apply, label, ariaLabel, disabled) {
        box.addEventListener('keydown', function (event) {
            if (event.key === 'Enter') { event.preventDefault(); apply(); }
        });
        const actions = document.createElement('div');
        actions.className = 'prow-actions';
        const button = document.createElement('button');
        button.type = 'button';
        button.className = 'pbtn primary';
        button.textContent = label;
        button.setAttribute('aria-label', ariaLabel);
        button.disabled = disabled;
        button.addEventListener('click', apply);
        actions.appendChild(button);
        return actions;
    }

    /** Enough to choose from; listing all ~2,000 framework keys blocked every render for seconds. */
    const MAX_KEY_SUGGESTIONS = 100;

    function fillKeyList(list, keys, typed) {
        list.textContent = '';
        const needle = typed.toLowerCase();
        let shown = 0;
        for (const key of keys) {
            if (shown >= MAX_KEY_SUGGESTIONS) { break; }
            if (needle && !key.toLowerCase().includes(needle)) { continue; }
            const option = document.createElement('option');
            option.value = key;
            list.appendChild(option);
            shown++;
        }
    }

    function resourceEditor(prop, payload) {
        const host = document.createElement('div');
        const key = editKey(payload.handle, prop.name);
        const assigned = state.assigned[key];
        const theme = resourceTheme(prop, payload.handle);

        host.appendChild(caption(theme ? 'THEME RESOURCE KEY' : 'STATIC RESOURCE KEY', true));
        const input = document.createElement('input');
        input.type = 'text';
        input.className = 'pfield';
        input.value = assigned ? assigned.key
            : prop.liveResourceKey || (isResourceAuthored(prop) ? prop.authoredKey || '' : '');
        input.placeholder = 'type a key';
        input.setAttribute('aria-label', prop.name + ' resource key');
        input.dataset.draft = prop.name + '/key';
        const listId = 'reskeys-' + prop.name.replace(/[^A-Za-z0-9_-]/g, '_');
        input.setAttribute('list', listId);
        // The engine's own list, in the window's order; keys seen on this element stand in until it answers.
        const listed = state.resourceKeys[key];
        if (!listed) {
            state.resourceKeys[key] = { pending: true, keys: [] };
            vscode.postMessage({ type: 'listResourceKeys', handle: payload.handle, name: prop.name });
        }
        const suggestions = listed && listed.keys && listed.keys.length ? listed.keys : resourceKeySuggestions(prop);
        const list = document.createElement('datalist');
        list.id = listId;
        // Untouched, the box shows the key in effect, so the list starts unfiltered; typing narrows it.
        const startValue = input.value;
        const refillKeys = function () {
            fillKeyList(list, suggestions, input.value === startValue ? '' : input.value.trim());
        };
        refillKeys();
        input.addEventListener('input', refillKeys);
        input.addEventListener('focus', refillKeys);
        host.appendChild(input);
        host.appendChild(list);
        if (listed && listed.partial) {
            host.appendChild(note('Some resource dictionaries could not be read, so this list may be missing keys. You can still type any key.'));
        }

        const resolved = document.createElement('div');
        resolved.className = 'pnote';
        const found = state.resources[prop.name];
        // Under a winning animation the element shows the animated value, not the key's.
        const live = animationWins(prop) ? valueUnderAnimation(prop) : prop.value;
        // Resource.resolve returns the concrete value, not a key, and a bare object handle for brushes.
        if (!assigned && found && found.resolved && isResourceAuthored(prop)) {
            const value = /^\\d{10,}$/.test(found.resolved) ? live : found.resolved;
            resolved.textContent = 'currently ' + (prop.authoredKey || found.key) + (value ? ' = ' + value : '');
        } else if (assigned) {
            resolved.textContent = 'currently ' + assigned.key + (live ? ' = ' + live : '');
        }
        host.appendChild(resolved);

        // The key the value follows now, in the flavour it follows it; applying that again changes nothing.
        const following = currentKind(prop) === 'resource' ? input.value : '';
        const followsTheme = assigned ? !!assigned.theme
            : prop.liveResourceKey ? /theme/i.test(prop.liveResourceKind || '') : prop.authoredKind === 'themeResource';
        const apply = function () {
            const value = input.value.trim();
            if (!value || state.editsInFlight[key]) { return; }
            if (value === following && theme === followsTheme) { return; }
            const previous = state.assigned[key];
            state.assigned[key] = { key: value, theme: theme };
            state.applied[prop.name] = 'resource';
            applyEdit(payload.handle, prop, 'assignResource', { key: value, theme: theme }, previous);
        };
        host.appendChild(applyControls(input, apply, 'Apply key', 'Apply resource key to ' + prop.name, !!state.editsInFlight[key]));

        host.appendChild(note('Applied to the running app only. Your .xaml is not changed.'));
        return host;
    }

    const BINDING_MODES = ['OneWay', 'OneTime', 'TwoWay'];
    /** How long the window waits after typing stops before checking a path. */
    const PATH_CHECK_DELAY_MS = 400;

    /** The live mode, falling back to what the markup says; Default means OneWay for {Binding}. */
    function bindingModeOf(prop) {
        const live = state.bindings[prop.name];
        const mode = (live && live.mode && live.mode !== 'Default' ? live.mode : '')
            || /Mode\\s*=\\s*([A-Za-z]+)/.exec(prop.binding || '')?.[1]
            || authoredMode(prop);
        return BINDING_MODES.includes(mode) ? mode : 'OneWay';
    }

    /** The path of a live {Binding}: its first bare argument or its Path=, and '' when it has none (Mode=OneWay alone). */
    function installedBindingPath(binding) {
        if (!binding) { return undefined; }
        const bare = /\\{Binding\\s+([^,}\\s=]+)\\s*[,}]/.exec(binding);
        if (bare) { return bare[1]; }
        const named = /[{,\\s]Path\\s*=\\s*([^,}\\s]+)/.exec(binding);
        return named ? named[1] : '';
    }

    /** PATH and MODE install a new {Binding}; on TwoWay a test value can be written to the source. */
    function bindingEditor(prop, payload) {
        const host = document.createElement('div');
        const seed = state.bindingSeed[prop.name];
        const live = !seed && (prop.binding || prop.valueSource === 'Binding');

        const choice = state.editorChoice[editKey(payload.handle, prop.name)] || (state.editorChoice[editKey(payload.handle, prop.name)] = {});

        host.appendChild(caption('PATH'));
        const path = document.createElement('input');
        path.type = 'text';
        path.className = 'pfield';
        path.placeholder = 'a path on the DataContext';
        // What was typed survives a re-render, so its verdict can be matched to it.
        path.value = choice.path !== undefined ? choice.path : seed !== undefined ? seed
            : (installedBindingPath(prop.binding) ?? authoredPath(prop));
        path.setAttribute('aria-label', prop.name + ' binding path');
        path.dataset.draft = prop.name + '/path';
        host.appendChild(path);

        // The window checks the path once typing stops, then shows its verdict under the box.
        const verdictKey = editKey(payload.handle, prop.name);
        const checkPath = function (text) {
            if (!text) { delete state.pathVerdict[verdictKey]; return; }
            state.pathVerdict[verdictKey] = { path: text, checking: true };
            vscode.postMessage({ type: 'checkBindingPath', handle: payload.handle, name: prop.name, path: text });
        };
        path.addEventListener('input', function () {
            choice.path = path.value;
            if (state.pathTimer) { clearTimeout(state.pathTimer); }
            const text = path.value.trim();
            state.pathTimer = setTimeout(function () {
                state.pathTimer = null;
                checkPath(text);
                renderProperties();
            }, PATH_CHECK_DELAY_MS);
        });
        const current = path.value.trim();
        // An x:Bind path starts at the page, so it is checked right away instead of on the first keystroke.
        if (seed !== undefined && current && !state.pathVerdict[verdictKey]) { checkPath(current); }
        const refused = state.bindingProblem[verdictKey];
        if (refused && refused.path === current) {
            const line = document.createElement('div');
            line.className = 'pnote ppath-verdict bad';
            line.setAttribute('role', 'alert');
            line.textContent = refused.text;
            host.appendChild(line);
        }
        const verdict = state.pathVerdict[verdictKey];
        const unresolved = !!verdict && verdict.path === current && verdict.resolves === false;
        if (verdict && verdict.path === current) {
            const line = document.createElement('div');
            line.className = 'pnote ppath-verdict' + (unresolved ? ' bad' : '');
            line.setAttribute('role', 'status');
            line.textContent = verdict.checking ? 'Checking\\u2026' : verdict.verdict;
            if (unresolved && seed !== undefined) {
                line.textContent += ' This path was copied from x:Bind, which starts at the page. {Binding} starts at the'
                    + ' DataContext, so you may need to remove the first part (for example, ViewModel.).';
            }
            host.appendChild(line);
        }

        host.appendChild(caption('MODE', true));
        let mode = choice.mode || bindingModeOf(prop);
        host.appendChild(dropdown(
            BINDING_MODES.map(function (m) { return { value: m, label: m }; }),
            mode,
            prop.name + ' binding mode',
            function (picked) { mode = choice.mode = picked; },
        ));

        const apply = function () {
            const value = path.value.trim();
            if (!value || state.editsInFlight[verdictKey]) { return; }
            delete state.bindingSeed[prop.name];
            delete choice.mode;
            delete choice.path;
            delete state.pathVerdict[verdictKey];
            delete state.bindingProblem[verdictKey];
            state.applied[prop.name] = 'binding';
            applyEdit(payload.handle, prop, 'installBinding', { path: value, mode: mode }, state.assigned[verdictKey]);
        };
        // A path that does not resolve is a warning, not a refusal: the window still lets it apply.
        host.appendChild(applyControls(path, apply, unresolved ? 'Apply anyway' : 'Apply binding',
            'Apply binding to ' + prop.name, !!state.editsInFlight[verdictKey]));

        if (seed !== undefined && !unresolved) {
            host.appendChild(note('An x:Bind path starts at the page; a {Binding} path starts at the DataContext.'));
        }

        // Writing through exists only because the live binding is TwoWay, so it is gated on that mode.
        if (live) {
            const twoWay = bindingModeOf(prop) === 'TwoWay';
            host.appendChild(caption('WRITE A TEST VALUE', true));
            // A Boolean target takes True or False, so it gets the checkbox the literal editor uses, not free text.
            const isBool = /boolean/i.test(prop.valueType || prop.writeType || '');
            const testValue = document.createElement('input');
            testValue.type = isBool ? 'checkbox' : 'text';
            testValue.className = isBool ? '' : 'pfield';
            if (isBool) { testValue.checked = /^true$/i.test(String(prop.value)); } else { testValue.value = prop.value; }
            testValue.disabled = !twoWay;
            testValue.setAttribute('aria-label', prop.name + ' test value');
            if (!isBool) { testValue.dataset.draft = prop.name + '/test'; }
            host.appendChild(testValue);
            const writeActions = document.createElement('div');
            writeActions.className = 'prow-actions';
            const write = document.createElement('button');
            write.type = 'button';
            write.className = 'pbtn';
            write.textContent = twoWay ? 'Write to source' : 'OneWay: can\\u2019t write';
            write.disabled = !twoWay;
            write.setAttribute('aria-label', twoWay
                ? 'Write ' + prop.name + ' to its source'
                : 'Write ' + prop.name + ' to its source - OneWay, the source cannot be written');
            write.addEventListener('click', function () {
                // Not an undoable edit: the binding may point at another record by the time an undo would run.
                vscode.postMessage({ type: 'writeSource', handle: payload.handle, name: prop.name,
                    value: isBool ? (testValue.checked ? 'True' : 'False') : testValue.value });
            });
            writeActions.appendChild(write);
            host.appendChild(writeActions);

            const written = state.sourceWrites[verdictKey];
            if (written && written.error) {
                const refused = note(written.error);
                refused.classList.add('perror');
                refused.setAttribute('role', 'alert');
                host.appendChild(refused);
            } else if (written) {
                const where = written.target ? 'Wrote to ' + written.target + '.' : 'Wrote to the source.';
                const was = written.before === null || written.before === undefined
                    ? ' The old value has no text form or is too long to show, so it cannot be written back from here.'
                    : ' It was \\u201C' + written.before + '\\u201D. There is no undo; to put it back, write that value'
                        + ' again (it goes to whatever record the binding points at now).';
                const line = note(where + was);
                line.setAttribute('role', 'status');
                host.appendChild(line);
            }
        }

        host.appendChild(note(live && bindingModeOf(prop) === 'TwoWay'
            ? 'A test value goes through the binding to its source; the binding stays installed. Applied to the running app only.'
            : 'Apply replaces the binding with a new {Binding} using only this path and mode. Your .xaml is not changed.'));
        return host;
    }

    /** x:Bind is compiled, so the expression itself is fixed; switching installs a runtime {Binding} instead. */
    function xbindEditor(prop, payload) {
        const host = document.createElement('div');

        const expr = document.createElement('div');
        expr.className = 'pwit-text';
        expr.textContent = prop.binding || prop.authored || prop.value;
        host.appendChild(expr);

        host.appendChild(note('x:Bind is compiled into the app, so its expression cannot change. Switch to a {Binding} to try another path or mode.'));

        const actions = document.createElement('div');
        actions.className = 'prow-actions';
        const exit = document.createElement('button');
        exit.type = 'button';
        exit.className = 'pbtn';
        exit.textContent = 'Switch to {Binding}...';
        exit.setAttribute('aria-label', 'Switch ' + prop.name + ' to a Binding');
        exit.addEventListener('click', function () {
            state.bindingSeed[prop.name] = authoredPath(prop);
            state.applied[prop.name] = 'binding';
            renderProperties();
        });
        actions.appendChild(exit);
        host.appendChild(actions);
        return host;
    }
    /** Enum-like properties render as a dropdown; booleans are treated as one. */
    function enumOptionsFor(prop) {
        if (prop.enumValues && prop.enumValues.length) { return prop.enumValues; }
        const type = (prop.valueType || '').toLowerCase();
        if (type.indexOf('boolean') !== -1) { return ['True', 'False']; }
        return null;
    }

    function commit(handle, prop, value, opts) {
        // A string is written as XAML would read it: &#xE8BB; is one character, not eight.
        if (!(opts && opts.restore) && (/^string$/i.test(prop.writeType || '') || prop.name === 'Glyph')) { value = decodeTypedText(prop, value); }
        const staged = state.properties && state.properties.handle === handle && state.staged[prop.name];
        if (staged && !(opts && opts.apply)) {
            staged.value = String(value);
            return;
        }
        const key = editKey(handle, prop.name);
        delete state.editErrors[key];
        if (opts && opts.restore) {
            delete state.edited[key];
        } else {
            // Captured before the write so "Restore original" has somewhere to
            // go back to; the engine does not keep this for us.
            recordOriginal(handle, prop);
            noteOwnWrite(handle, prop);
        }
        delete state.assigned[key];
        if (staged) {
            state.applied[prop.name] = staged.kind;
            delete state.staged[prop.name];
        }
        for (const box of Array.from(el.propsViewport.querySelectorAll('[data-draft]'))) {
            if ((box.dataset.draftGroup || box.dataset.draft) === prop.name) { box.dataset.committed = '1'; }
        }
        vscode.postMessage({
            type: 'setProperty',
            handle: handle,
            name: prop.name,
            value: String(value),
            // The engine wants the writable type ("Double"), not the full
            // runtime type name reported in valueType.
            writeType: prop.writeType || prop.valueType,
        });
        // Reflect the edit immediately; the host round-trip only confirms it.
        renderProperties();
    }`;
