/**
 * Binding and resource inspection handlers. They are pure translations of protocol results into
 * webview messages and touch no panel state beyond the client, so they live outside the panel.
 */

import { DevToolsClient } from './devtools-client';
import { ExtensionToWebviewMessage } from './devtools-types';

/**
 * Shapes of the parity-domain results we consume. These mirror the bundled
 * schema's `$defs`; only the fields the panel renders are declared.
 */
export interface BindingDiagnoseResult {
    state?: string;
    reason?: string;
    path?: string;
    source?: string;
    mode?: string;
    segment?: string;
    resolvedValue?: string;
    resolvedType?: string;
    targetProperty?: string;
    targetType?: string;
    targetValue?: string;
    /** Binding.restore: what a restore does not undo, for the confirmation. */
    restoreDisclosure?: string;
    restoreScope?: string;
    restoreOwner?: string;
    rebindScope?: string;
    bound?: string;
    /** An x:Bind owner rebind ran; the engine can't confirm the one property, but the reload shows it. */
    ownerUpdated?: string;
    /** Binding.capture: `binding` or `rebind` when it saved something Binding.restore can put back. */
    restoreKind?: string;
}

export interface BindingWalkResult {
    segments?: { path: string; value?: string }[];
}

/** Engine states the native window reads as a working binding. */
const WORKING_STATES = new Set(['evaluated', 'ok', 'silent']);
/** Engine states for a live binding that resolved badly; still worth capturing. */
const BROKEN_STATES = new Set(['bad-segment', 'null-link', 'no-datacontext', 'threw']);
/** The native window's binding summary: a status, whether it is healthy, and why (DevToolsBindingRow.cpp). */
export function bindingVerdict(result: BindingDiagnoseResult): { status: string; ok?: boolean; reason?: string; note?: string } {
    const state = result.state ?? '';
    const step = result.segment || result.path || '';
    switch (state) {
        case 'none': return { status: 'Not bound' };
        case 'evaluated': case 'ok':
            return { status: 'Works', ok: true, note: result.reason || 'Target freshness and change notifications were not checked.' };
        case 'silent':
            if (result.resolvedType && result.targetType && result.resolvedType !== result.targetType) {
                return { status: 'Wrong type', ok: false,
                    reason: `resolves to ${result.resolvedType}, ${result.targetProperty ?? 'the property'} expects ${result.targetType}` };
            }
            return { status: 'Works', ok: true };
        case 'bad-segment': {
            const on = (result.reason ?? '').lastIndexOf(' on ');
            return { status: `Broken at ${step}`, ok: false,
                reason: on >= 0 ? 'not found on ' + (result.reason ?? '').slice(on + 4) : 'not found on the source' };
        }
        case 'null-link': return { status: `Broken at ${step}`, ok: false, reason: 'the value before it is null' };
        case 'no-datacontext': return { status: 'No DataContext', ok: false, reason: 'nothing to bind to' };
        case 'threw': return { status: `${step} threw`, ok: false, reason: 'its getter threw an exception' };
        case 'unavailable': return { status: 'Diagnosis unavailable', reason: result.reason || 'this app could not answer' };
        default: return { status: 'Status unknown', reason: result.reason };
    }
}

/** The bound properties whose binding fails, read with Binding.diagnose alone (no walk, no capture). */
export async function brokenBindings(client: DevToolsClient, handle: string, names: string[]): Promise<string[]> {
    const results = await Promise.all(names.map(prop =>
        client.trySend('Binding.diagnose', { handle, prop }) as Promise<BindingDiagnoseResult | undefined>));
    return names.filter((_, i) => BROKEN_STATES.has(results[i]?.state ?? ''));
}

/** Outcome of a restore the engine did not apply, or `undefined` once it did. */
export type RestoreOutcome = ExtensionToWebviewMessage | { failed: string } | undefined;

/**
 * Diagnoses one bound property, following up with a path walk when the engine
 * answered at all.
 */
export async function diagnoseBinding(
    client: DevToolsClient,
    handle: string,
    name: string,
): Promise<ExtensionToWebviewMessage> {
    const result = await client.trySend('Binding.diagnose', {
        handle,
        prop: name,
    }) as BindingDiagnoseResult | undefined;

    if (!result) {
        // Native AOT and C++ apps have no managed agent to ask.
        return {
            type: 'binding',
            handle,
            name,
            binding: { unavailable: true, message: 'Binding diagnosis needs a managed (.NET) app.' },
        };
    }

    const walk = await client.trySend('Binding.walk', {
        handle,
        prop: name,
    }) as BindingWalkResult | undefined;

    const state = result.state ?? '';
    // As the native window does, save a live binding so Restore binding has
    // something to put back after a literal edit replaces it.
    let captured = false;
    if (WORKING_STATES.has(state) || BROKEN_STATES.has(state)) {
        const saved = await client.trySend('Binding.capture', { handle, prop: name }) as BindingDiagnoseResult | undefined;
        captured = saved?.restoreKind === 'binding' || saved?.restoreKind === 'rebind';
    }

    const verdict = bindingVerdict(result);
    return {
        type: 'binding',
        handle,
        name,
        binding: {
            ...verdict,
            captured,
            source: result.source,
            path: result.path,
            mode: result.mode,
            // A broken binding resolved nothing; the target's text is not its value.
            value: BROKEN_STATES.has(state) ? result.resolvedValue : result.resolvedValue ?? result.targetValue,
            walk: (walk?.segments ?? []).map((segment) =>
                segment.path + (segment.value === undefined ? '' : ' = ' + segment.value)),
        },
    };
}

/**
 * Re-establishes a binding the user overwrote. Returns a confirmation message when the engine wants
 * the user warned first, or `undefined` once applied (the caller then reloads the property grid).
 */
export async function restoreBinding(
    client: DevToolsClient,
    handle: string,
    name: string,
    confirm: boolean | undefined,
): Promise<RestoreOutcome> {
    const restored = await client.trySend('Binding.restore', {
        handle,
        prop: name,
        // An {x:Bind} restore re-pushes every compiled binding on the owning
        // page, so the engine refuses until the user has been told that.
        // Without this the button does nothing.
        ...(confirm ? { confirmOwnerRebind: true } : {}),
    }) as BindingDiagnoseResult | undefined;

    if (restored?.state === 'confirmation-required') {
        return {
            type: 'bindingRestoreConfirm',
            handle,
            name,
            scope: ownerName(restored.restoreOwner) ?? restored.rebindScope,
            disclosure: restored.restoreDisclosure,
        };
    }
    if (restored?.ownerUpdated === 'True') { return undefined; }
    // The app can drop the binding again while it is reattached, so check it held.
    if (!restored || restored.state !== 'restored' || restored.bound === 'False') {
        return { failed: restored?.reason ?? 'the engine did not answer' };
    }

    return undefined;
}

/** "MainWindow_obj1_Bindings" is the generated class; the reader knows it as MainWindow. */
function ownerName(owner: string | undefined): string | undefined {
    return owner ? owner.replace(/_obj\d+_Bindings$/, '') : undefined;
}

/** Resolves a `{StaticResource}` or `{ThemeResource}` key to its current value. */
export async function resolveResource(
    client: DevToolsClient,
    handle: string,
    name: string,
): Promise<ExtensionToWebviewMessage> {
    const resource = await client.trySend('Resource.resolve', {
        handle,
        prop: name,
    }) as { prop?: string; value?: string } | undefined;

    return {
        type: 'resource',
        handle,
        name,
        resource: { key: resource?.prop ?? name, resolved: resource?.value },
    };
}
