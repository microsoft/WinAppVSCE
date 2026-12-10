/**
 * Tests for the binding and resource inspection handlers. They are pure protocol-to-message
 * translations, so a hand-rolled stub client suffices; the transport is covered in devtools-client.test.
 */

import { test } from 'node:test';
import * as assert from 'assert';
import { DevToolsClient } from '../devtools/devtools-client';
import { BindingDiagnoseResult, bindingVerdict, diagnoseBinding, resolveResource, restoreBinding } from '../devtools/binding-handlers';
import { BindingPayload, ExtensionToWebviewMessage } from '../devtools/devtools-types';

type Replies = Record<string, unknown>;

/** Narrows a handler result to the binding message it is expected to be. */
function bindingOf(message: ExtensionToWebviewMessage): BindingPayload {
    assert.strictEqual(message.type, 'binding');
    return (message as Extract<ExtensionToWebviewMessage, { type: 'binding' }>).binding;
}

/** Narrows a handler result to the resource message it is expected to be. */
function resourceOf(message: ExtensionToWebviewMessage): { key: string; resolved?: string } {
    assert.strictEqual(message.type, 'resource');
    return (message as Extract<ExtensionToWebviewMessage, { type: 'resource' }>).resource;
}

/** Records calls and answers from a canned map; absent keys answer undefined. */
function stubClient(replies: Replies) {
    const calls: { method: string; params: Record<string, unknown> }[] = [];
    const client = {
        calls,
        trySend: async (method: string, params: Record<string, unknown>) => {
            calls.push({ method, params });
            return replies[method];
        },
    };
    return client as unknown as DevToolsClient & { calls: typeof calls };
}

// ───────────────────────────── diagnose ─────────────────────────────

test('a healthy binding is reported as ok with its path and mode', async () => {
    const client = stubClient({
        'Binding.diagnose': { state: 'ok', path: 'Vm.Title', source: 'ViewModel', mode: 'OneWay' },
        'Binding.walk': { segments: [{ path: 'Vm', value: 'MainViewModel' }, { path: 'Title', value: 'Hello' }] },
    });

    const message = await diagnoseBinding(client, 'h-title', 'Text');

    assert.strictEqual(message.type, 'binding');
    assert.ok('handle' in message && message.handle === 'h-title');
    const binding = bindingOf(message);
    assert.strictEqual(binding.ok, true);
    assert.strictEqual(binding.path, 'Vm.Title');
    assert.strictEqual(binding.mode, 'OneWay');
});

test('the engine reports a working binding as "evaluated", which is healthy', async () => {
    const client = stubClient({ 'Binding.diagnose': { state: 'evaluated' } });

    const message = await diagnoseBinding(client, 'h-title', 'Text');

    assert.strictEqual(bindingOf(message).ok, true);
});

test('a live binding is captured so Restore binding can put it back later', async () => {
    const client = stubClient({ 'Binding.diagnose': { state: 'evaluated' } });

    await diagnoseBinding(client, 'h-title', 'Text');

    const capture = client.calls.find((c) => c.method === 'Binding.capture');
    assert.deepStrictEqual(capture?.params, { handle: 'h-title', prop: 'Text' });
});

test('a binding counts as saved only when capture says what it can restore', async () => {
    const saved = bindingOf(await diagnoseBinding(stubClient({
        'Binding.diagnose': { state: 'evaluated' }, 'Binding.capture': { state: 'captured', restoreKind: 'binding' },
    }), 'h-title', 'Text'));
    assert.strictEqual(saved.captured, true);
    const nothing = bindingOf(await diagnoseBinding(stubClient({
        'Binding.diagnose': { state: 'evaluated' }, 'Binding.capture': { state: 'captured' },
    }), 'h-title', 'Text'));
    assert.strictEqual(nothing.captured, false, 'capture found no binding to save');
});

test('an x:Bind owner rebind counts as restored, though the engine cannot verify the one property', async () => {
    const outcome = await restoreBinding(stubClient({ 'Binding.restore': {
        state: 'unavailable', ownerUpdated: 'True',
        reason: "The owner's compiled bindings were updated, but restoration of the selected property could not be verified.",
    } }), 'h', 'Text', true);
    assert.strictEqual(outcome, undefined);
    const refused = await restoreBinding(stubClient({ 'Binding.restore': { state: 'unavailable', reason: 'no owner' } }), 'h', 'Text', true);
    assert.deepStrictEqual(refused, { failed: 'no owner' });
});

test('nothing is captured when no live binding was observed', async () => {
    const client = stubClient({ 'Binding.diagnose': { state: 'unavailable' } });

    await diagnoseBinding(client, 'h-title', 'Text');

    assert.ok(!client.calls.some((c) => c.method === 'Binding.capture'));
});

test('every binding state reads as the native window words it', () => {
    const cases: [BindingDiagnoseResult, string, boolean | undefined, string | undefined][] = [
        [{ state: 'none' }, 'Not bound', undefined, undefined],
        [{ state: 'silent', resolvedType: 'String', targetType: 'String' }, 'Works', true, undefined],
        [{ state: 'silent', resolvedType: 'String', targetType: 'Double', targetProperty: 'Width' }, 'Wrong type', false,
            'resolves to String, Width expects Double'],
        [{ state: 'null-link', path: 'Vm.Owner.Name', segment: 'Name' }, 'Broken at Name', false, 'the value before it is null'],
        [{ state: 'no-datacontext', path: 'Title' }, 'No DataContext', false, 'nothing to bind to'],
        [{ state: 'threw', path: 'Vm.Boom' }, 'Vm.Boom threw', false, 'its getter threw an exception'],
        [{ state: 'unavailable', reason: 'no managed binding host' }, 'Diagnosis unavailable', undefined, 'no managed binding host'],
        [{ state: 'garbled', reason: 'odd' }, 'Status unknown', undefined, 'odd'],
    ];
    for (const [result, status, ok, reason] of cases) {
        const verdict = bindingVerdict(result);
        assert.deepStrictEqual([verdict.status, verdict.ok, verdict.reason], [status, ok, reason], result.state ?? '');
    }
    assert.match(bindingVerdict({ state: 'evaluated' }).note ?? '', /freshness/, 'a working binding says what was not checked');
});

test('a restore confirmation carries what the restore does not undo', async () => {
    const outcome = await restoreBinding(stubClient({ 'Binding.restore': {
        state: 'confirmation-required', restoreOwner: 'MainPage', restoreDisclosure: 'Source/model changes are not undone.',
    } }), 'h', 'Text', false);
    assert.deepStrictEqual(outcome && 'disclosure' in outcome && outcome.disclosure, 'Source/model changes are not undone.');
});

test('a bad path names the failure in words, with the engine\'s reason and no fake value', async () => {
    const client = stubClient({ 'Binding.diagnose': {
        state: 'bad-segment', path: 'DoesNotExist', reason: "no public property or field 'DoesNotExist' on MainViewModel", targetValue: 'DoesNotExist',
    } });

    const binding = bindingOf(await diagnoseBinding(client, 'h-title', 'Text'));
    assert.strictEqual(binding.status, 'Broken at DoesNotExist');
    assert.strictEqual(binding.reason, 'not found on MainViewModel');
    assert.strictEqual(binding.value, undefined);
});

test('an app with no managed agent says so instead of showing an empty panel', async () => {
    // Native AOT and C++ apps answer nothing at all here.
    const client = stubClient({});

    const message = await diagnoseBinding(client, 'h-title', 'Text');

    const binding = bindingOf(message);
    assert.strictEqual(binding.unavailable, true);
    assert.match(String(binding.message), /managed/i);
});

test('the path walk is not attempted when diagnosis found nothing', async () => {
    const client = stubClient({});

    await diagnoseBinding(client, 'h-title', 'Text');

    assert.ok(!client.calls.some((c) => c.method === 'Binding.walk'));
});

test('walk segments are flattened into readable path = value lines', async () => {
    const client = stubClient({
        'Binding.diagnose': { state: 'ok' },
        'Binding.walk': {
            segments: [
                { path: 'Vm', value: 'MainViewModel' },
                { path: 'Missing' },
            ],
        },
    });

    const message = await diagnoseBinding(client, 'h-title', 'Text');

    // A segment with no value is where the chain broke, so it must render as a
    // bare path rather than "Missing = undefined".
    assert.deepStrictEqual(
        bindingOf(message).walk,
        ['Vm = MainViewModel', 'Missing'],
    );
});

test('a diagnosis without a walk still produces an empty chain, not undefined', async () => {
    const client = stubClient({ 'Binding.diagnose': { state: 'ok' } });

    const message = await diagnoseBinding(client, 'h-title', 'Text');

    assert.deepStrictEqual(bindingOf(message).walk, []);
});

test('the resolved value wins over the target value when both are present', async () => {
    const client = stubClient({
        'Binding.diagnose': { state: 'ok', resolvedValue: 'from source', targetValue: 'on element' },
    });

    const message = await diagnoseBinding(client, 'h-title', 'Text');

    assert.strictEqual(bindingOf(message).value, 'from source');
});

test('the target value is used when the source could not be resolved', async () => {
    const client = stubClient({
        'Binding.diagnose': { state: 'path-error', targetValue: 'on element' },
    });

    const message = await diagnoseBinding(client, 'h-title', 'Text');

    assert.strictEqual(bindingOf(message).value, 'on element');
});

// ───────────────────────────── restore ─────────────────────────────

test('restoring a binding the engine wants confirmed asks the user first', async () => {
    const client = stubClient({
        'Binding.restore': { state: 'confirmation-required', restoreScope: 'owner', restoreOwner: 'MainPage_obj1_Bindings' },
    });

    const message = await restoreBinding(client, 'h-title', 'Text', false);

    assert.ok(message && 'type' in message && message.type === 'bindingRestoreConfirm');
    assert.ok('handle' in message && message.handle === 'h-title');
    assert.strictEqual((message as Extract<ExtensionToWebviewMessage, { type: 'bindingRestoreConfirm' }>).scope, 'MainPage');
});

test('the confirmation falls back to the older rebindScope spelling', async () => {
    const client = stubClient({
        'Binding.restore': { state: 'confirmation-required', rebindScope: 'MainWindow' },
    });

    const message = await restoreBinding(client, 'h-title', 'Text', false);

    assert.strictEqual((message as Extract<ExtensionToWebviewMessage, { type: 'bindingRestoreConfirm' }>).scope, 'MainWindow');
});

test('an unconfirmed restore does not claim the user agreed', async () => {
    const client = stubClient({ 'Binding.restore': { state: 'ok' } });

    await restoreBinding(client, 'h-title', 'Text', false);

    // Sending the flag unasked would re-push every compiled binding on the page.
    assert.strictEqual(client.calls[0].params.confirmOwnerRebind, undefined);
});

test('a confirmed restore passes the flag the engine is waiting for', async () => {
    const client = stubClient({ 'Binding.restore': { state: 'ok' } });

    await restoreBinding(client, 'h-title', 'Text', true);

    assert.strictEqual(client.calls[0].params.confirmOwnerRebind, true);
});

test('a completed restore returns nothing so the caller reloads the grid', async () => {
    const client = stubClient({ 'Binding.restore': { state: 'restored', bound: 'True' } });

    const message = await restoreBinding(client, 'h-title', 'Text', true);

    assert.strictEqual(message, undefined);
});

test('a restore the engine refused reports its reason instead of looking done', async () => {
    const client = stubClient({
        'Binding.restore': { state: 'unavailable', reason: 'nothing was captured for Text on this element' },
    });

    const message = await restoreBinding(client, 'h-title', 'Text', false);

    assert.deepStrictEqual(message, { failed: 'nothing was captured for Text on this element' });
});

test('a restore the engine ignored entirely is not treated as completed', async () => {
    const client = stubClient({});

    const message = await restoreBinding(client, 'h-title', 'Text', false);

    assert.ok(message && 'failed' in message);
});

// ───────────────────────────── resources ─────────────────────────────

test('a resolved resource reports its key and value', async () => {
    const client = stubClient({
        'Resource.resolve': { prop: 'AccentFillColorDefaultBrush', value: '#FF0078D4' },
    });

    const message = await resolveResource(client, 'h-title', 'Foreground');

    const resource = resourceOf(message);
    assert.strictEqual(resource.key, 'AccentFillColorDefaultBrush');
    assert.strictEqual(resource.resolved, '#FF0078D4');
});

test('an unresolvable resource falls back to the property name as its key', async () => {
    const client = stubClient({});

    const message = await resolveResource(client, 'h-title', 'Foreground');

    const resource = resourceOf(message);
    assert.strictEqual(resource.key, 'Foreground');
    assert.strictEqual(resource.resolved, undefined);
});
