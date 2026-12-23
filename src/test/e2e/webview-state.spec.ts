/**
 * Webview-level tests for the manifest editor.
 *
 * These render the real generated webview document in Chromium with a stubbed
 * `acquireVsCodeApi`, so layout, accessibility and state can be exercised
 * deterministically without launching VS Code.
 */

import { test, expect, type Locator, type Page } from '@playwright/test';
import * as fs from 'fs';
import * as path from 'path';
import { getWebviewContent } from '../../manifest-editor/webview-content';
import { parseManifest } from '../../manifest-editor/manifest-parser';
import { CAPABILITY_DESCRIPTIONS, type ValidationError } from '../../manifest-editor/manifest-types';

test.use({ viewport: { width: 900, height: 420 } });

const FIXTURE = path.resolve(__dirname, '..', 'fixtures', 'winui-gallery.appxmanifest');

// `cspSource` / `asWebviewUri` are the only Webview members the generator touches.
const webviewStub = { cspSource: '', asWebviewUri: (u: unknown) => u } as never;

/** The CSP meta blocks the test's stub script, and isn't what these tests cover. */
const EDITOR_HTML = getWebviewContent(webviewStub, 'test-nonce', 'https://manifest.test/dir')
    .replace(/<meta http-equiv="Content-Security-Policy"[^>]*>/, '');

const manifestXml = fs.readFileSync(FIXTURE, 'utf-8');
const manifestData = parseManifest(manifestXml);
const manifestDataWithCapability = parseManifest(
    manifestXml.replace('  </Capabilities>', '    <Capability Name="internetClient" />\n  </Capabilities>'),
);

// trustLevel and runtimeBehavior are optional fields, so they only render once they have values.
const dataWithAdvancedAttrs = parseManifest(
    manifestXml.replace('<Application ', '<Application TrustLevel="mediumIL" RuntimeBehavior="win32App" '),
);

/** Clones the fixture's single application into `n` cards so index-keyed state can be exercised. */
function withApplications(n: number): unknown {
    const data = JSON.parse(JSON.stringify(dataWithAdvancedAttrs));
    const base = data.applications[0];
    data.applications = Array.from({ length: n }, (_, i) => ({ ...base, id: `App${i + 1}` }));
    return data;
}

/** Loads the editor document with a stubbed VS Code webview API, optionally seeding persisted state. */
async function loadEditor(page: Page, seedState: unknown = null): Promise<void> {
    // Injected ahead of the editor script so `acquireVsCodeApi` exists when it runs.
    const stub = `<script>
        globalThis.__state = ${JSON.stringify(seedState)};
        globalThis.__posted = [];
        globalThis.acquireVsCodeApi = () => ({
            postMessage: (m) => globalThis.__posted.push(m),
            setState: (s) => { globalThis.__state = s; },
            getState: () => globalThis.__state,
        });
    </script>`;
    await page.setContent(EDITOR_HTML.replace('</head>', `${stub}</head>`));
    await page.waitForFunction(() =>
        ((globalThis as unknown as { __posted: { type: string }[] }).__posted ?? []).some(m => m.type === 'ready'));
}

/** Mimics the extension pushing new document state into the webview. */
async function postUpdate(page: Page, data: unknown, forceAll = false, errors: ValidationError[] = []): Promise<void> {
    await sendToWebview(page, { type: 'update', data, errors, forceAll });
    await page.waitForTimeout(150);
}

async function sendToWebview(page: Page, message: unknown): Promise<void> {
    await page.evaluate(m => {
        (globalThis as unknown as { postMessage(m: unknown, o: string): void }).postMessage(m, '*');
    }, message);
}

function postedMessages(page: Page): Promise<unknown[]> {
    return page.evaluate(() => (globalThis as unknown as { __posted: unknown[] }).__posted);
}

async function expectValidation(control: Locator, message: string, invalid = true): Promise<void> {
    await expect(control).toHaveAccessibleDescription(message);
    if (invalid) {
        await expect(control).toHaveAttribute('aria-invalid', 'true');
    } else {
        await expect(control).not.toHaveAttribute('aria-invalid', 'true');
    }
}

async function postParseError(page: Page, message: string): Promise<void> {
    await page.evaluate((m) => {
        (globalThis as unknown as { postMessage(msg: unknown, o: string): void })
            .postMessage({ type: 'parseError', message: m }, '*');
    }, message);
    await page.waitForTimeout(150);
}

/** True when focus sits inside the parse-error dialog. */
function focusIsInOverlay(page: Page): Promise<boolean> {
    return page.evaluate(() => {
        const el = (globalThis as unknown as {
            document: { activeElement: { closest(s: string): unknown } | null };
        }).document.activeElement;
        return !!el && el.closest('#parse-error-overlay') !== null;
    });
}

/** Reads the state the webview persisted through `vscode.setState`. */
function readPersistedState(page: Page): Promise<unknown> {    return page.evaluate(() => (globalThis as unknown as { __state: unknown }).__state);
}

test('external updates preserve the active tab, app sub-tab and scroll position', async ({ page }) => {
    await loadEditor(page);
    await postUpdate(page, manifestData);

    await page.click('.tab-btn[data-tab="applications"]');
    await page.locator('.app-card').first().locator('.app-sub-tab[data-subtab="visual"]').click();
    await expect(page.locator('.app-sub-content[data-subcontent="visual"]').first()).toBeVisible();

    const panel = page.locator('#tab-applications');
    expect(await panel.evaluate(el => el.scrollHeight > el.clientHeight)).toBe(true);
    await panel.evaluate(el => { el.scrollTop = 120; });
    await page.waitForTimeout(100);
    const scrollBefore = await panel.evaluate(el => el.scrollTop);
    expect(scrollBefore).toBeGreaterThan(0);

    // An external edit force-updates every field — that must not reset the view.
    await postUpdate(page, manifestDataWithCapability, true);

    await expect(page.locator('input[data-capability="internetClient"]')).toBeChecked();
    await expect(page.locator('.tab-btn[data-tab="applications"]')).toHaveClass(/active/);
    await expect(page.locator('.app-sub-tab[data-subtab="visual"]').first()).toHaveClass(/active/);
    await expect(page.locator('.app-sub-content[data-subcontent="visual"]').first()).toBeVisible();
    expect(await panel.evaluate(el => el.scrollTop)).toBe(scrollBefore);
});

test('Regenerate Assets is hidden until the workspace is trusted', async ({ page }) => {
    await loadEditor(page);
    await postUpdate(page, manifestData);
    await page.click('.tab-btn[data-tab="applications"]');
    await page.locator('.app-card').first().locator('.app-sub-tab[data-subtab="visual"]').click();
    const button = page.locator('.update-assets-btn').first();
    await expect(button).toBeVisible();

    const postTrust = (trusted: boolean) => page.evaluate((t) => {
        (globalThis as unknown as { postMessage(m: unknown, o: string): void })
            .postMessage({ type: 'workspaceTrust', trusted: t }, '*');
    }, trusted);
    await postTrust(false);
    await expect(button).toBeHidden();
    await postTrust(true);
    await expect(button).toBeVisible();
});

test('a parse error is shown as an overlay without discarding the editor or its state', async ({ page }) => {
    await loadEditor(page);
    await postUpdate(page, manifestData);
    await page.click('.tab-btn[data-tab="applications"]');

    await expect(page.locator('#parse-error-overlay')).toBeHidden();
    await postParseError(page, 'unclosed tag: Package');

    await expect(page.locator('#parse-error-overlay')).toBeVisible();
    await expect(page.locator('#parse-error-detail')).toHaveText('unclosed tag: Package');
    // The editor document itself is untouched behind the overlay.
    await expect(page.locator('.tab-btn[data-tab="applications"]')).toHaveClass(/active/);
    await expect(page.locator('.app-card')).not.toHaveCount(0);

    // Recovering clears the overlay and keeps the selected tab.
    await postUpdate(page, manifestData, true);
    await expect(page.locator('#parse-error-overlay')).toBeHidden();
    await expect(page.locator('.tab-btn[data-tab="applications"]')).toHaveClass(/active/);
});

test('UI state is restored after the webview document is rebuilt', async ({ page, context }) => {
    await loadEditor(page);
    await postUpdate(page, manifestData);

    await page.click('.tab-btn[data-tab="applications"]');
    await page.locator('.app-card').first().locator('.app-sub-tab[data-subtab="visual"]').click();
    await page.locator('#tab-applications').evaluate(el => { el.scrollTop = 100; });
    await page.waitForTimeout(150);

    const persisted = await readPersistedState(page);
    expect(persisted).toMatchObject({ activeTab: 'applications' });

    // A brand-new script context (VS Code reload / editor rebuild) seeded with the persisted state.
    const reloaded = await context.newPage();
    await reloaded.setViewportSize({ width: 900, height: 420 });
    await loadEditor(reloaded, persisted);
    await postUpdate(reloaded, manifestData);

    await expect(reloaded.locator('.tab-btn[data-tab="applications"]')).toHaveClass(/active/);
    await expect(reloaded.locator('.app-sub-content[data-subcontent="visual"]').first()).toBeVisible();
    expect(await reloaded.locator('#tab-applications').evaluate(el => el.scrollTop)).toBeGreaterThan(0);
    await reloaded.close();
});

test('a saved tab that is hidden on the first update is restored once it becomes available', async ({ page }) => {
    // Applications is hidden for a framework package, so the first update cannot restore it.
    // Restoration must stay pending rather than being consumed and lost.
    await loadEditor(page, { activeTab: 'applications', activeAppSubTabs: {}, userOpenedOptionalFields: [], scrollPositions: {} });

    const frameworkData = JSON.parse(JSON.stringify(manifestData));
    frameworkData.properties.framework = 'true';
    await postUpdate(page, frameworkData);
    await expect(page.locator('.tab-btn[data-tab="applications"]')).toHaveClass(/hidden-tab/);
    await expect(page.locator('.tab-btn[data-tab="identity"]')).toHaveClass(/active/);

    // A later update makes the tab available again — the saved selection should apply now.
    await postUpdate(page, manifestData, true);
    await expect(page.locator('.tab-btn[data-tab="applications"]')).toHaveClass(/active/);
});

test('the parse-error overlay is modal, so the form behind it is inert', async ({ page }) => {
    await loadEditor(page);
    await postUpdate(page, manifestData);
    // Select a tab so activateTab establishes the per-panel aria-hidden the overlay must not touch.
    await page.click('.tab-btn[data-tab="properties"]');
    await expect(page.locator('#tab-properties')).toHaveAttribute('aria-hidden', 'false');

    await expect(page.locator('.tab-bar')).not.toHaveAttribute('inert', '');
    await postParseError(page, 'unclosed tag: Package');

    // The overlay offers the same recovery action as the standalone parse-error page.
    await expect(page.locator('#parse-error-open-text')).toBeVisible();

    // Content behind the overlay must not remain keyboard- or AT-reachable. inert alone does
    // that, so the overlay must leave the aria-hidden that activateTab owns exactly as it was.
    await expect(page.locator('.tab-bar')).toHaveAttribute('inert', '');
    await expect(page.locator('.tab-bar')).not.toHaveAttribute('aria-hidden', 'true');
    await expect(page.locator('#tab-properties')).toHaveAttribute('aria-hidden', 'false');
    expect(await focusIsInOverlay(page)).toBe(false);

    await page.locator('#parse-error-open-text').click();
    expect(await page.evaluate(() =>
        (globalThis as unknown as { __posted: { type: string }[] }).__posted.some(m => m.type === 'openAsText'),
    )).toBe(true);

    // Recovery lifts the modality again and leaves the tab system's state intact.
    await postUpdate(page, manifestData, true);
    await expect(page.locator('.tab-bar')).not.toHaveAttribute('inert', '');
    await expect(page.locator('#identity-name')).toBeEditable();
    await expect(page.locator('.tab-bar')).not.toHaveAttribute('aria-hidden', 'true');
    await expect(page.locator('#tab-properties')).toHaveAttribute('aria-hidden', 'false');
    await expect(page.locator('#tab-identity')).toHaveAttribute('aria-hidden', 'true');
});

test('the overlay never moves focus, whether or not the webview is focused', async ({ page }) => {
    await loadEditor(page);
    await postUpdate(page, manifestData);
    await page.click('.tab-btn[data-tab="applications"]');

    // Inputs in the applications list are rebuilt wholesale by a forced re-render, so this is
    // also the case where a focus-restoring implementation would have to re-find the control.
    const appInput = page.locator('#tab-applications input[data-section="applications"][data-field-name="executable"]').first();
    await appInput.focus();

    await postParseError(page, 'unclosed tag: Package');
    // Inerting the form blurs the field, which is fine. What must not happen is focus landing in
    // the overlay: the XML usually breaks while the user types in the text editor, and taking
    // focus there pulls the caret out mid-keystroke.
    expect(await focusIsInOverlay(page)).toBe(false);

    // Recovery must not push focus anywhere either.
    await postUpdate(page, manifestData, true);
    expect(await focusIsInOverlay(page)).toBe(false);
    const afterTag = await page.evaluate(() =>
        (globalThis as unknown as { document: { activeElement: { tagName: string } | null } }).document.activeElement?.tagName);
    expect(afterTag).toBe('BODY');
});

test('a parse error discards input still sitting in the debounce', async ({ page }) => {
    await loadEditor(page);
    await postUpdate(page, manifestData);

    // Type without waiting out the 300 ms input debounce, then break the XML.
    await page.locator('#identity-name').fill('MidTypeValue');
    await postParseError(page, 'unclosed tag: Package');

    // The extension must never be asked to rewrite XML it cannot parse.
    await page.waitForTimeout(600);
    const posted = await page.evaluate(() =>
        (globalThis as unknown as { __posted: { type: string }[] }).__posted.filter(m => m.type === 'fieldChanged').length);
    expect(posted).toBe(0);
});

/** Types into an input that lives in a collapsed sub-tab, where `fill` cannot reach it. */
async function typeIntoHiddenInput(page: Page, selector: string, value: string): Promise<void> {
    await page.evaluate(([sel, val]) => {
        const doc = (globalThis as unknown as { document: { querySelector(s: string): unknown } }).document;
        const el = doc.querySelector(sel) as { value: string; dispatchEvent(e: unknown): void } | null;
        if (!el) { throw new Error('no element for ' + sel); }
        el.value = val;
        el.dispatchEvent(new (globalThis as unknown as { Event: new (t: string, o: unknown) => unknown })
            .Event('input', { bubbles: true }));
    }, [selector, value] as [string, string]);
}

/** Mimics the extension asking the webview to flush its debounce queue during a save. */
async function postFlush(page: Page, nonce: string): Promise<void> {
    await page.evaluate((n) => {
        (globalThis as unknown as { postMessage(m: unknown, o: string): void })
            .postMessage({ type: 'flushChanges', nonce: n }, '*');
    }, nonce);
    await page.waitForTimeout(100);
}

test('an external document change discards input still sitting in the debounce', async ({ page }) => {
    await loadEditor(page);
    await postUpdate(page, manifestData);

    // Typed against the pre-edit document, so replaying it would clobber the text-editor change.
    await page.locator('#identity-name').fill('MidTypeValue');
    await page.evaluate(() => {
        (globalThis as unknown as { postMessage(m: unknown, o: string): void })
            .postMessage({ type: 'externalChange' }, '*');
    });

    await page.waitForTimeout(600);
    const posted = await page.evaluate(() =>
        (globalThis as unknown as { __posted: { type: string }[] }).__posted.filter(m => m.type === 'fieldChanged').length);
    expect(posted).toBe(0);
});

test('a save flushes extension-field input still sitting in the debounce', async ({ page }) => {
    await loadEditor(page);
    await postUpdate(page, manifestData);

    await typeIntoHiddenInput(page, 'input[data-ext-field]', 'flushed.example.com');
    // Save before the 300 ms debounce elapses — the keystroke must not be lost.
    await postFlush(page, 'nonce-1');

    const flushed = await page.evaluate(() =>
        (globalThis as unknown as { __posted: { type: string; changes?: Record<string, unknown>[] }[] })
            .__posted.filter(m => m.type === 'changesFlushed').pop());
    const extChanges = (flushed?.changes ?? []).filter(c => c.kind === 'extField');
    expect(extChanges).toHaveLength(1);
    expect(extChanges[0].value).toBe('flushed.example.com');
    expect(extChanges[0].fieldPath).toBe('Host.Name');
});

/** Types into the nth match of a selector, for inputs a collapsed sub-tab hides from `fill`. */
async function typeIntoHiddenInputAt(page: Page, selector: string, nth: number, value: string): Promise<void> {
    await page.evaluate(([sel, idx, val]) => {
        const doc = (globalThis as unknown as { document: { querySelectorAll(s: string): unknown[] } }).document;
        const el = doc.querySelectorAll(sel)[idx as number] as { value: string; dispatchEvent(e: unknown): void } | undefined;
        if (!el) { throw new Error('no element ' + idx + ' for ' + sel); }
        el.value = val as string;
        el.dispatchEvent(new (globalThis as unknown as { Event: new (t: string, o: unknown) => unknown })
            .Event('input', { bubbles: true }));
    }, [selector, nth, value] as [string, number, string]);
}

test('two extension inputs sharing a field path queue independently', async ({ page }) => {
    await loadEditor(page);
    await postUpdate(page, manifestData);

    // Two <Host> elements render two inputs with the same data-ext-field, so a queue key built
    // only from the field path would let one keystroke silently drop the other. Each change
    // carries its own element path so the host writes it to the matching <Host> (#289).
    const count = await page.locator('input[data-ext-field="Host.Name"]').count();
    expect(count).toBeGreaterThan(1);

    await typeIntoHiddenInputAt(page, 'input[data-ext-field="Host.Name"]', 0, 'first.example.com');
    await typeIntoHiddenInputAt(page, 'input[data-ext-field="Host.Name"]', 1, 'second.example.com');
    await postFlush(page, 'nonce-2');

    const flushed = await page.evaluate(() =>
        (globalThis as unknown as { __posted: { type: string; changes?: Record<string, unknown>[] }[] })
            .__posted.filter(m => m.type === 'changesFlushed').pop());
    const extChanges = (flushed?.changes ?? []).filter(c => c.kind === 'extField');
    const byValue = Object.fromEntries(extChanges.map(c => [c.value as string, c.elementPath]));
    expect(byValue['first.example.com']).toEqual([0, 0]);
    expect(byValue['second.example.com']).toEqual([0, 1]);
    await expect(page.locator('label', { hasText: 'Host[2].Name' })).toHaveCount(1);
});

test('a background re-render keeps an open dropdown open', async ({ page }) => {
    await loadEditor(page);
    await postUpdate(page, manifestData);

    await page.locator('.tab-btn[data-tab="applications"]').click();
    await page.locator('.app-card').first().locator('.app-sub-tab[data-subtab="extensions"]').click();
    const menu = page.locator('.add-ext-menu').first();
    await page.locator('.add-ext-btn').first().click();
    await expect(menu).toHaveClass(/open/);

    // A force-update landing while the menu is open must not close it — otherwise the click the
    // user is about to make on a menu item lands on nothing.
    await postUpdate(page, manifestData, true);
    await expect(menu).toHaveClass(/open/);
});

test('a background re-render keeps an open custom select open', async ({ page }) => {
    await loadEditor(page);
    await postUpdate(page, dataWithAdvancedAttrs);

    await page.locator('.tab-btn[data-tab="applications"]').click();
    await page.locator('.app-card').first().locator('.app-sub-tab[data-subtab="info"]').click();

    // App cards are rebuilt wholesale on re-render, and these render as .custom-select-options —
    // a different class from .custom-dropdown-menu above, but the same .open contract.
    const options = page.locator('.app-card').first().locator('.custom-select-trigger[data-field-name="trustLevel"] ~ .custom-select-options');
    await page.locator('.app-card').first().locator('.custom-select-trigger[data-field-name="trustLevel"]').click();
    await expect(options).toHaveClass(/open/);

    await postUpdate(page, dataWithAdvancedAttrs, true);
    await expect(options).toHaveClass(/open/);
    // Reopening bypasses the click handler that normally sets this, so a screen reader would
    // otherwise be told the trigger is still collapsed.
    await expect(page.locator('.app-card').first().locator('.custom-select-trigger[data-field-name="trustLevel"]'))
        .toHaveAttribute('aria-expanded', 'true');
});

test('a re-render that changes the app count does not reopen a select on another card', async ({ page }) => {
    await loadEditor(page);
    await postUpdate(page, withApplications(3));
    await page.locator('.tab-btn[data-tab="applications"]').click();
    await page.locator('.app-card').nth(1).locator('.app-sub-tab[data-subtab="info"]').click();

    // Open the select on the middle card. Removing the first application keeps index 1 valid but
    // points it at different data, which is exactly when reopening by index picks the wrong card.
    await page.locator('.app-card').nth(1).locator('.custom-select-trigger[data-field-name="trustLevel"]').click();
    await expect(page.locator('.custom-select-options.open')).toHaveCount(1);

    await postUpdate(page, withApplications(2), true);
    await expect(page.locator('.custom-select-options.open')).toHaveCount(0);
});

test('only the select that was open is reopened after a re-render', async ({ page }) => {
    await loadEditor(page);
    await postUpdate(page, dataWithAdvancedAttrs);
    await page.locator('.tab-btn[data-tab="applications"]').click();
    await page.locator('.app-card').first().locator('.app-sub-tab[data-subtab="info"]').click();

    const runtime = page.locator('.app-card').first().locator('.custom-select-trigger[data-field-name="runtimeBehavior"] ~ .custom-select-options');
    await page.locator('.app-card').first().locator('.custom-select-trigger[data-field-name="runtimeBehavior"]').click();
    await expect(runtime).toHaveClass(/open/);

    // These sibling selects share a class and have no id, so they must key distinctly or
    // restoring reopens every select in the card.
    await postUpdate(page, dataWithAdvancedAttrs, true);
    await expect(runtime).toHaveClass(/open/);
    expect(await page.locator('.app-card').first().locator('.custom-select-options.open').count()).toBe(1);
});

test('the parse-error overlay is announced without taking focus', async ({ page }) => {
    await loadEditor(page);
    await postUpdate(page, manifestData);

    const live = page.locator('#parse-error-live');
    // The announcement region must stay outside the inert content, or it is silenced too.
    await expect(live).toHaveAttribute('aria-live', 'assertive');
    await expect(live).toBeEmpty();

    await postParseError(page, 'unclosed tag: Package');
    await expect(live).toContainText('Editing is paused');
    await expect(live).not.toHaveAttribute('aria-hidden', 'true');
    expect(await focusIsInOverlay(page)).toBe(false);

    await postUpdate(page, manifestData, true);
    await expect(live).toContainText('resumed');
});

test('a parse error discards extension-field input still sitting in the debounce', async ({ page }) => {
    await loadEditor(page);
    await postUpdate(page, manifestData);

    await typeIntoHiddenInput(page, 'input[data-ext-field]', 'discarded.example.com');
    await postParseError(page, 'unclosed tag: Package');

    await page.waitForTimeout(600);
    const posted = await page.evaluate(() =>
        (globalThis as unknown as { __posted: { type: string }[] }).__posted
            .filter(m => m.type === 'updateExtensionField').length);
    expect(posted).toBe(0);
});

test('Tab stays inside the parse-error dialog while it is open', async ({ page }) => {
    await loadEditor(page);
    await postUpdate(page, manifestData);
    await postParseError(page, 'unclosed tag: Package');

    const activeId = () => page.evaluate(() =>
        (globalThis as unknown as { document: { activeElement: { id: string } | null } }).document.activeElement?.id);

    // Focus starts outside the dialog now that the overlay never takes it, so the first Tab is
    // what brings the user in rather than letting them escape into the host chrome.
    expect(await activeId()).not.toBe('parse-error-box');
    await page.keyboard.press('Tab');
    expect(await activeId()).toBe('parse-error-box');
    await page.keyboard.press('Tab');
    expect(await activeId()).toBe('parse-error-open-text');
    // Wraps back to the dialog rather than escaping into the inert form behind it.
    await page.keyboard.press('Tab');
    expect(await activeId()).toBe('parse-error-box');
    await page.keyboard.press('Shift+Tab');
    expect(await activeId()).toBe('parse-error-open-text');
});

test('a saved tab that never becomes available leaves a valid fallback selected', async ({ page }) => {
    await loadEditor(page, { activeTab: 'applications', activeAppSubTabs: {}, userOpenedOptionalFields: [], scrollPositions: {} });

    const frameworkData = JSON.parse(JSON.stringify(manifestData));
    frameworkData.properties.framework = 'true';

    // Applications stays hidden across repeated updates; restoration keeps retrying.
    for (let i = 0; i < 3; i++) {
        await postUpdate(page, frameworkData, true);
    }

    await expect(page.locator('.tab-btn[data-tab="applications"]')).toHaveClass(/hidden-tab/);
    await expect(page.locator('.tab-btn[data-tab="applications"]')).not.toHaveClass(/active/);
    await expect(page.locator('.tab-btn.active')).toHaveCount(1);
    await expect(page.locator('.tab-content.active')).toHaveCount(1);
    await expect(page.locator('.tab-btn[data-tab="identity"]')).toHaveClass(/active/);

    // A manual selection while the saved tab is still unavailable must not be overridden.
    await page.click('.tab-btn[data-tab="properties"]');
    await postUpdate(page, frameworkData, true);
    await expect(page.locator('.tab-btn[data-tab="properties"]')).toHaveClass(/active/);
});

test('hiding a tab for a non-application package clears its button selection', async ({ page }) => {
    await loadEditor(page);
    await postUpdate(page, manifestData);
    await page.click('.tab-btn[data-tab="applications"]');
    await expect(page.locator('.tab-btn[data-tab="applications"]')).toHaveClass(/active/);

    const frameworkData = JSON.parse(JSON.stringify(manifestData));
    frameworkData.properties.framework = 'true';
    await postUpdate(page, frameworkData, true);

    await expect(page.locator('.tab-btn[data-tab="applications"]')).toHaveClass(/hidden-tab/);
    await expect(page.locator('.tab-btn.active')).toHaveCount(1);
    await expect(page.locator('.tab-content.active')).toHaveCount(1);
    await expect(page.locator('.tab-btn[data-tab="identity"]')).toHaveClass(/active/);
});

test('Supports Multiple Instances is only offered to UWP applications (#263)', async ({ page }) => {
    await loadEditor(page);
    // The same template manifest is UWP when its project file says so.
    await postUpdate(page, parseManifest(manifestXml, { projectKind: 'uwp' }));
    await page.click('.tab-btn[data-tab="applications"]');
    await expect(page.locator('#add-app-0-multiinstance')).toBeVisible();

    // Without a project file, $targetentrypoint$ plus runFullTrust reads as a WinUI 3 desktop app.
    await postUpdate(page, manifestData, true);
    await expect(page.locator('#add-app-0-multiinstance')).toBeHidden();

    // dataWithAdvancedAttrs sets RuntimeBehavior="win32App", a packaged desktop app.
    await postUpdate(page, dataWithAdvancedAttrs, true);
    await expect(page.locator('#add-app-0-multiinstance')).toBeHidden();
    await expect(page.locator('#app-0-multiinstance-group')).toBeHidden();

    // Console apps must declare it, so the option stays available for them.
    const consoleApp = JSON.parse(JSON.stringify(dataWithAdvancedAttrs));
    consoleApp.applications[0].isConsole = true;
    await postUpdate(page, consoleApp, true);
    await expect(page.locator('#add-app-0-multiinstance')).toBeVisible();

    // An existing attribute stays visible so the user can still change or remove it.
    const withAttr = JSON.parse(JSON.stringify(dataWithAdvancedAttrs));
    withAttr.applications[0].supportsMultipleInstances = 'true';
    await postUpdate(page, withAttr, true);
    await expect(page.locator('#app-0-multiinstance-group')).toBeVisible();
});

test('extension-field errors land on the matching repeated element', async ({ page }) => {
    await loadEditor(page);
    await postUpdate(page, manifestData);
    // The validator suffixes repeated-element errors with "@<elementPath>"; the second <Host> is 0.1.
    await page.evaluate(() => {
        (globalThis as unknown as { postMessage(m: unknown, o: string): void }).postMessage({
            type: 'validationErrors',
            errors: [{ field: 'applications.0.extensions.0.Host.Name@0.1', message: 'bad host', severity: 'error' }],
        }, '*');
    });

    const hosts = page.locator('input[data-ext-field="Host.Name"]');
    await expect(hosts.nth(1).locator('xpath=ancestor::div[contains(@class,"form-group")][1]')).toHaveClass(/has-error/);
    await expect(hosts.nth(0).locator('xpath=ancestor::div[contains(@class,"form-group")][1]')).not.toHaveClass(/has-error/);
});


for (const { width, fontSize } of [
    { width: 215, fontSize: 13 },
    { width: 215, fontSize: 22 },
    { width: 320, fontSize: 22 },
    { width: 480, fontSize: 13 },
    { width: 768, fontSize: 13 },
    { width: 1024, fontSize: 13 },
]) {
    test(`tabs and View XML are reachable at ${width}px with a ${fontSize}px font`, async ({ page }) => {
        await page.setViewportSize({ width, height: 225 });
        await loadEditor(page);
        await postUpdate(page, manifestData);
        await page.addStyleTag({ content: `:root { --vscode-font-size: ${fontSize}px; }` });

        const xml = page.getByRole('button', { name: 'View XML' });
        await expect(xml).toHaveAccessibleName('View XML');
        await expect(xml).toHaveAttribute('title', 'View XML');
        await expect(xml.locator('.view-xml-icon')).toBeVisible();
        await expect(xml.locator('.view-xml-icon')).toHaveText('{ }');
        const rect = (await xml.boundingBox())!;
        expect(rect.x + rect.width).toBeLessThanOrEqual(width);
        expect(rect.y + rect.height).toBeLessThan(225);

        const tabList = page.getByRole('tablist');
        if (width === 215) {
            const stripRect = (await tabList.boundingBox())!;
            expect(rect.y).toBe(stripRect.y);
            expect(await tabList.evaluate(el => el.scrollWidth)).toBeGreaterThan(stripRect.width);
        }
        const tabs = tabList.getByRole('tab');
        const names = ['Identity', 'Properties', 'Dependencies', 'Resources', 'Applications', 'Capabilities'];
        await expect(tabs).toHaveText(names);
        await tabs.first().focus();
        for (const [index, name] of names.entries()) {
            const tab = page.getByRole('tab', { name, exact: true });
            await expect(tab).toBeFocused();
            await expect(tab).toHaveAttribute('aria-selected', 'true');
            await expect.poll(() => tab.evaluate(el => {
                const strip = el.parentElement!;
                const bar = strip.getBoundingClientRect();
                const rect = el.getBoundingClientRect();
                return rect.left >= bar.left - 1 && rect.right <= bar.right + 1;
            })).toBe(true);
            if (index < names.length - 1) {
                await page.keyboard.press('ArrowRight');
            }
        }

        await page.keyboard.press('Tab');
        await expect(xml).toBeFocused();
        await page.keyboard.press('Enter');
        expect(await postedMessages(page)).toContainEqual({ type: 'openAsText' });

        await tabs.last().focus();
        await page.keyboard.press('ArrowRight');
        await expect(tabs.first()).toBeFocused();
        await page.keyboard.press('ArrowLeft');
        await expect(tabs.last()).toBeFocused();
        await expect(page.locator('#tab-capabilities')).toBeVisible();

        if (width === 215) {
            await tabList.hover();
            await page.mouse.wheel(-1000, 0);
            await expect.poll(() => tabList.evaluate(el => el.scrollLeft)).toBe(0);
            await tabs.first().click();
            await expect(page.locator('#tab-identity')).toBeVisible();
        }
        if (width === 1024) {
            expect(await tabList.evaluate(el => el.scrollWidth)).toBe(await tabList.evaluate(el => el.clientWidth));
        }
        expect(await tabList.evaluate(el => el.ownerDocument.body.scrollWidth)).toBe(width);
    });
}

test('View XML switches between an icon and a visible label as the editor resizes', async ({ page }) => {
    await page.setViewportSize({ width: 768, height: 225 });
    await loadEditor(page);
    await postUpdate(page, manifestData);
    await page.addStyleTag({ content: ':root { --vscode-focusBorder: #007acc; }' });

    const xml = page.getByRole('button', { name: 'View XML', exact: true });
    const icon = xml.locator('.view-xml-icon');
    await expect(xml).toHaveText('{ } View XML', { useInnerText: true });
    await expect(icon).toBeVisible();

    // A media-query em is 16 CSS px in this browser, so 18em is 288px.
    for (const [width, labelVisible] of [[289, true], [287, false], [215, false], [768, true]] as const) {
        await page.setViewportSize({ width, height: 225 });
        await expect(xml).toBeVisible();
        await expect(icon).toBeVisible();
        await expect(xml).toHaveText(labelVisible ? '{ } View XML' : '{ }', { useInnerText: true });
    }

    await page.setViewportSize({ width: 215, height: 225 });
    const tabs = page.getByRole('tablist').getByRole('tab');
    await tabs.first().focus();
    await page.keyboard.press('Tab');
    await expect(xml).toBeFocused();
    await expect(xml).toHaveCSS('outline-style', 'solid');
    await expect(xml).toHaveCSS('outline-width', '1px');

    const xmlMessageCount = async () => (await postedMessages(page))
        .filter(message => (message as { type: string }).type === 'openAsText').length;
    const initialCount = await xmlMessageCount();
    await page.keyboard.press('Enter');
    await expect.poll(xmlMessageCount).toBe(initialCount + 1);
    await page.keyboard.press('Space');
    await expect.poll(xmlMessageCount).toBe(initialCount + 2);
    await xml.click();
    await expect.poll(xmlMessageCount).toBe(initialCount + 3);
});

for (const width of [215, 1024]) {
    test(`the info banner follows fields and validation at ${width}px`, async ({ page }) => {
        await page.setViewportSize({ width, height: 220 });
        await loadEditor(page);
        await postUpdate(page, manifestData);
        const error = 'Version must be a DotQuadNumber in Major.Minor.Build.Revision format, with each part between 0 and 65535.';
        await sendToWebview(page, { type: 'validationErrors', errors: [
            { field: 'identity.version', severity: 'error', message: error },
        ] });
        const panel = page.locator('#tab-identity');
        const validation = panel.locator('[data-field="identity.version"] .validation-msg');
        await expect(validation).toHaveText(error);
        // Position Version near the bottom of the viewport, where the old fixed banner sat.
        await validation.evaluate(el => {
            const panel = el.closest('.tab-content')!;
            panel.scrollTop += el.getBoundingClientRect().bottom - panel.getBoundingClientRect().bottom + 24;
        });
        const banner = page.locator('.info-banner:visible');
        expect(await banner.evaluate(el => {
            const bannerRect = el.getBoundingClientRect();
            const fields = el.ownerDocument.getElementById('tab-identity')!
                .querySelectorAll('input, button, select, textarea, .validation-msg');
            return Array.from(fields as ArrayLike<typeof el>).some(field => {
                const rect = field.getBoundingClientRect();
                return !el.contains(field) && rect.height > 0 && rect.width > 0
                    && rect.top < bannerRect.bottom && rect.bottom > bannerRect.top
                    && rect.left < bannerRect.right && rect.right > bannerRect.left;
            });
        })).toBe(false);

        const toolbar = page.locator('.tab-bar');
        const toolbarBefore = await toolbar.boundingBox();
        await banner.scrollIntoViewIfNeeded();
        expect(await panel.evaluate(el => el.scrollTop)).toBeGreaterThan(0);
        expect(await toolbar.boundingBox()).toEqual(toolbarBefore);
        const footerXml = banner.getByRole('button', { name: 'open the XML source' });
        await footerXml.focus();
        await page.keyboard.press('Enter');
        expect(await postedMessages(page)).toContainEqual({ type: 'openAsText' });
        await page.keyboard.press('Tab');
        await expect(banner.getByRole('link', { name: 'File feedback' })).toBeFocused();
    });
}

test('validation adds distinct descriptions and clears them without losing field help', async ({ page }) => {
    await loadEditor(page);
    await postUpdate(page, manifestData);
    const version = page.getByRole('textbox', { name: 'Version:' });
    const name = page.getByRole('textbox', { name: 'Name:', exact: true });
    const help = await version.evaluate(el => {
        const help = el.parentElement!.querySelector('.description')!;
        help.id = 'test-version-help';
        el.setAttribute('aria-describedby', help.id);
        return help.textContent!.trim();
    });
    const invalidVersion = { field: 'identity.version', severity: 'error', message: 'Enter a four-part version.' };
    const invalidName = { field: 'identity.name', severity: 'error', message: 'Package name is required.' };
    await version.fill('bad');
    await sendToWebview(page, { type: 'validationErrors', errors: [invalidVersion, invalidName] });
    await expectValidation(version, `${help} ${invalidVersion.message}`);
    await expectValidation(name, invalidName.message);
    const versionRef = (await version.getAttribute('aria-describedby'))!.split(' ')[1];
    const nameRef = await name.getAttribute('aria-describedby');
    expect(versionRef).not.toBe(nameRef);
    await expect(page.locator(`[id="${versionRef}"]`)).toHaveText(invalidVersion.message);
    await expect(page.locator(`[id="${nameRef}"]`)).toHaveText(invalidName.message);
    await expect(page.locator('#validation-live')).toHaveText(invalidVersion.message);

    const warning = { field: 'identity.version', severity: 'warning', message: 'Check the version.' };
    await sendToWebview(page, { type: 'validationErrors', errors: [warning, invalidName] });
    await expectValidation(version, `${help} ${warning.message}`, false);
    await expect(version).toHaveAttribute('aria-describedby', `test-version-help ${versionRef}`);
    await expect(page.locator(`[id="${versionRef}"]`)).toHaveClass(/warning/);
    await version.fill(manifestData.identity.version);
    await sendToWebview(page, { type: 'validationErrors', errors: [invalidName] });
    await expect(version).not.toHaveAttribute('aria-invalid', 'true');
    await expect(version).toHaveAttribute('aria-describedby', 'test-version-help');
    await expect(version).toHaveAccessibleDescription(help);
    await expectValidation(name, invalidName.message);
});

test('the same validation error is announced for different focused fields', async ({ page }) => {
    await loadEditor(page);
    await postUpdate(page, manifestData);
    const live = page.locator('#validation-live');
    const error = { field: 'identity.version', severity: 'error', message: 'Value is required.' };
    await page.locator('#identity-version').focus();
    await sendToWebview(page, { type: 'validationErrors', errors: [error] });
    await expect(live).toHaveText(error.message);

    await page.locator('#identity-name').focus();
    await expect(live).toBeEmpty();
    await sendToWebview(page, { type: 'validationErrors', errors: [{ ...error, field: 'identity.name' }] });
    await expect(live).toHaveText(error.message);
});

test('optional and rerendered remove buttons identify what they remove', async ({ page }) => {
    await loadEditor(page);
    await postUpdate(page, manifestData);
    await expect(page.getByRole('button', { name: 'Remove Phone Identity', exact: true })).toBeVisible();
    await expect(page.getByRole('button', { name: 'Remove Phone Publisher ID' })).toBeVisible();

    const add = page.locator('#add-identity-resourceid');
    await add.click();
    const resourceId = page.getByRole('textbox', { name: 'Resource ID:' });
    const remove = page.getByRole('button', { name: 'Remove Resource ID' });
    await expectValidation(resourceId, 'Resource ID must be at least 1 character.');
    await expect(remove).not.toHaveAttribute('aria-invalid', 'true');
    await remove.click();
    await expect(resourceId).toBeHidden();
    await expect(page.locator('#identity-resourceid')).not.toHaveAttribute('aria-invalid', 'true');
    await expect(page.locator('#identity-resourceid')).not.toHaveAttribute('aria-describedby');
    await expect(add).toBeVisible();

    await page.getByRole('tab', { name: 'Dependencies' }).click();
    await expect(page.getByRole('button', { name: 'Remove target device family Windows.Desktop' })).toBeVisible();
    await page.getByRole('tab', { name: 'Resources' }).click();
    await expect(page.getByRole('button', { name: 'Remove resource x-generate' })).toBeVisible();

    const data = structuredClone(manifestData);
    data.applications.push({ ...data.applications[0], id: 'Other "App" <test>' });
    await postUpdate(page, data);
    await page.getByRole('tab', { name: 'Applications' }).click();
    const removeApp = page.getByRole('button', { name: 'Remove application Other "App" <test>' });
    await expect(removeApp).toBeVisible();
    await removeApp.click();
    expect(await postedMessages(page)).toContainEqual({ type: 'removeApplication', index: 1 });
});

test('validation follows recreated controls and includes extension and image status', async ({ page }) => {
    await loadEditor(page);
    const errors: ValidationError[] = [
        { field: 'dependencies.targetDeviceFamily.0.minVersion', severity: 'error', message: 'Enter a minimum version.' },
        { field: 'resources.0.scale', severity: 'error', message: 'Select another scale.' },
        { field: 'applications.0.executable', severity: 'error', message: 'Enter an executable.' },
        { field: 'applications.0.extensions.1.Protocol.Name', severity: 'error', message: 'Enter a protocol name.' },
        { field: 'properties.description', severity: 'warning', message: 'Check the package description.' },
    ];
    await postUpdate(page, manifestData, false, errors);
    await page.getByRole('tab', { name: 'Dependencies' }).click();
    const minVersion = page.locator('[data-field="dependencies.targetDeviceFamily.0.minVersion"] input');
    await minVersion.focus();
    await expectValidation(minVersion, errors[0].message);
    const oldRef = await minVersion.getAttribute('aria-describedby');
    await sendToWebview(page, { type: 'validationErrors', errors });
    const live = page.locator('#validation-live');
    await expect(live).toHaveText(errors[0].message);
    const announcement = await live.evaluateHandle(el => el.firstChild);
    await postUpdate(page, manifestData, false, errors);
    await expect(minVersion).toBeFocused();
    await expectValidation(minVersion, errors[0].message);
    expect(await live.evaluate((el, previous) => el.firstChild === previous, announcement)).toBe(true);
    await announcement.dispose();
    await expect(minVersion).not.toHaveAttribute('aria-describedby', oldRef!);
    await expect(page.locator(`[id="${oldRef}"]`)).toHaveCount(0);

    await page.getByRole('tab', { name: 'Resources' }).click();
    await expectValidation(page.locator('[data-field="resources.0.scale"] .custom-select-trigger'), errors[1].message);
    await page.getByRole('tab', { name: 'Applications' }).click();
    await expectValidation(page.locator('[data-field="applications.0.executable"] input'), errors[2].message);
    await expect(page.locator('.browse-exe-btn')).not.toHaveAttribute('aria-invalid', 'true');
    await page.locator('.app-sub-tab[data-subtab="extensions"]').click();
    await expectValidation(page.locator('input[data-ext-index="1"][data-ext-field="Protocol.Name"]'), errors[3].message);

    await page.getByRole('tab', { name: 'Properties' }).click();
    await expectValidation(page.locator('#props-description'), errors[4].message, false);
    await sendToWebview(page, { type: 'imagePathStatus', field: 'logo', status: 'external', copyToken: 'test-token' });
    const logo = page.locator('#props-logo');
    await expectValidation(logo, 'Image not in package directory. Copy to Assets folder?', false);
    await expect(page.getByRole('link', { name: 'Copy to Assets folder?' })).toBeVisible();
    await sendToWebview(page, { type: 'imagePathStatus', field: 'logo', status: 'found' });
    await expect(logo).not.toHaveAttribute('aria-describedby');
});

test('keyboard and mouse expose the same capability descriptions', async ({ page }) => {
    await loadEditor(page);
    await postUpdate(page, manifestData);
    await page.getByRole('tab', { name: 'Capabilities' }).click();
    const client = page.getByRole('checkbox', { name: 'Internet (Client)', exact: true });
    const server = page.getByRole('checkbox', { name: 'Internet (Client & Server)' });
    const panel = page.locator('#cap-description-text');
    await client.focus();
    await expect(panel).toHaveText(CAPABILITY_DESCRIPTIONS.internetClient);
    await expect(client).toHaveAccessibleDescription(CAPABILITY_DESCRIPTIONS.internetClient);
    await server.hover();
    await expect(panel).toHaveText(CAPABILITY_DESCRIPTIONS.internetClientServer);
    await expect(client).toHaveAccessibleDescription(CAPABILITY_DESCRIPTIONS.internetClient);
    await page.keyboard.press('Space');
    await expect(client).toBeChecked();
    expect(await postedMessages(page)).toContainEqual({ type: 'addCapability', capability: 'internetClient' });

    await page.setViewportSize({ width: 215, height: 225 });
    await page.keyboard.press('Tab');
    await expect(server).toBeFocused();
    const description = page.locator(`[id="${await server.getAttribute('aria-describedby')}"]`);
    await expect(description).toBeVisible();
    const rect = (await description.boundingBox())!;
    expect(rect.x + rect.width).toBeLessThanOrEqual(215);

    const data = structuredClone(manifestData);
    data.capabilities.push('Contoso.InvalidCapability');
    await postUpdate(page, data);
    const invalid = page.getByRole('checkbox', { name: 'Contoso.InvalidCapability' });
    await invalid.focus();
    await expectValidation(invalid, 'No description available. Invalid format. Expected: company.capabilityname_publisherId (e.g. Contoso.Devices.SerialCommunication_0wer1ey63g7b4)');
    await postUpdate(page, data);
    await expect(invalid).toBeFocused();
    await expect(invalid).toHaveAttribute('aria-invalid', 'true');

    const input = page.getByRole('textbox', { name: 'Custom capability name' });
    await input.focus();
    await page.keyboard.press('Enter');
    await expectValidation(input, 'Custom capability name is required.');
    await input.fill('Contoso.Devices.SerialCommunication_0wer1ey63g7b4');
    await expect(input).not.toHaveAttribute('aria-describedby');
    await expect(input).not.toHaveAttribute('aria-invalid', 'true');
});
