/**
 * Webview script fragment: the property pane's Reactor component and References sections.
 */

export const SECTIONS_FRAGMENT = `
    /**
     * The window's Reactor component section: where the component is, its props, hooks (state hooks
     * are edited live with Enter), contexts and handlers (each with Run), and why an edit did not take.
     */
    function buildReactorComponent(payload) {
        const view = payload.reactor.component;
        const section = document.createElement('div');
        section.className = 'prop-reactor';
        section.setAttribute('role', 'group');
        section.setAttribute('aria-label', 'Reactor component');
        section.appendChild(caption('REACTOR COMPONENT'));
        const line = function (text, cls) {
            const div = document.createElement('div');
            div.className = 'preact-line' + (cls ? ' ' + cls : '');
            div.textContent = text;
            section.appendChild(div);
            return div;
        };
        const heading = function (text) { line(text, 'preact-heading'); };
        if (view.problem) { line(view.problem, 'preact-dim'); return section; }

        line(view.where, 'preact-dim');
        if (view.stale) { line('The source file changed since the app was built; lines may have moved.', 'preact-caution'); }
        if (view.themes.length) {
            heading('Theme resources');
            for (const theme of view.themes) { line(theme); }
        }
        if (view.propsHeading) {
            heading(view.propsHeading);
            if (!view.props.length) { line('No props.', 'preact-dim'); }
            for (const prop of view.props) { line(prop); }
        }
        heading('Hooks');
        if (!view.hooks.length) { line('No hooks.', 'preact-dim'); }
        const editable = payload.reactor.canEdit;
        for (const hook of view.hooks) {
            if (!hook.editable || !editable) {
                line(hook.value ? hook.label + ' = ' + hook.value : hook.label);
                continue;
            }
            const row = document.createElement('div');
            row.className = 'preact-edit';
            const text = document.createElement('span');
            text.textContent = hook.label;
            row.appendChild(text);
            const input = document.createElement('input');
            input.type = 'text';
            input.className = 'pfield';
            input.value = hook.editText || '';
            input.title = 'Enter applies the value live; the C# is unchanged.';
            input.setAttribute('aria-label', 'State ' + hook.label);
            input.dataset.draft = 'reactor-hook/' + hook.index;
            // A new keystroke after Enter is a new draft, so a redraw must keep it.
            input.addEventListener('input', function () { delete input.dataset.committed; });
            input.addEventListener('keydown', function (event) {
                if (event.key !== 'Enter') { return; }
                event.preventDefault();
                input.dataset.committed = '1';
                vscode.postMessage({ type: 'setReactorState', handle: payload.handle, hook: hook.index, value: input.value });
            });
            row.appendChild(input);
            section.appendChild(row);
        }
        if (view.contexts.length) {
            heading('Contexts');
            for (const context of view.contexts) { line(context); }
        }
        if (view.handlers.length) {
            heading('Handlers');
            for (const handler of view.handlers) {
                if (!handler.invokable || !editable) { line(handler.line); continue; }
                const row = document.createElement('div');
                row.className = 'preact-edit';
                const text = document.createElement('span');
                text.textContent = handler.line;
                row.appendChild(text);
                const run = document.createElement('button');
                run.type = 'button';
                run.className = 'pbtn';
                run.textContent = 'Run';
                run.setAttribute('aria-label', 'Run ' + handler.event);
                run.addEventListener('click', function () {
                    vscode.postMessage({ type: 'runReactorHandler', handle: payload.handle, event: handler.event });
                });
                row.appendChild(run);
                section.appendChild(row);
            }
        }
        const problem = state.reactorProblem;
        if (problem && problem.handle === payload.handle) {
            const status = line(problem.text, 'preact-caution');
            status.setAttribute('role', 'status');
        }
        return section;
    }

    /** The window's References section: one line per accessibility or XY focus link, or nothing when there are none. */
    function buildReferences(references) {
        const edges = (references && references.edges) || [];
        if (edges.length === 0) { return null; }
        const section = document.createElement('div');
        section.className = 'prop-references';
        section.setAttribute('role', 'list');
        section.setAttribute('aria-label', 'References');
        const head = document.createElement('div');
        head.className = 'pcap';
        head.textContent = 'REFERENCES';
        head.title = 'Accessibility relations and XY keyboard focus targets that point at or from this element. '
            + 'A cycle means following the same property comes back here; (not shown) means the target is not in the live tree.';
        section.appendChild(head);
        for (const edge of edges) {
            const line = document.createElement('div');
            line.setAttribute('role', 'listitem');
            line.className = 'pref' + (edge.cycle ? ' cycle' : edge.pending ? ' pending' : '');
            let text = edge.direction === 'in'
                ? edge.element + ' \\u2192 this (' + edge.kind + ')'
                : edge.kind + ' \\u2192 ' + edge.element;
            if (edge.pending) { text += ' (not shown)'; }
            if (edge.cycle) { text += '  \\u21BA cycle'; }
            line.textContent = text;
            section.appendChild(line);
        }
        if (references.incomingTruncated) {
            const more = document.createElement('div');
            more.className = 'pnote';
            more.textContent = 'Only part of the tree was searched for elements pointing here.';
            section.appendChild(more);
        }
        return section;
    }
`;
