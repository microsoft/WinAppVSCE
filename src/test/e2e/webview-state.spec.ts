/**
 * Webview-level tests for the manifest editor UI state (issue #192).
 *
 * These render the real generated webview document in Chromium with a stubbed
 * `acquireVsCodeApi`, so the state-preservation behaviour can be exercised
 * deterministically without launching VS Code.
 */

import { test, expect, type Page } from '@playwright/test';
import * as fs from 'fs';
import * as path from 'path';
import { getWebviewContent } from '../../manifest-editor/webview-content';
import { parseManifest } from '../../manifest-editor/manifest-parser';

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
async function postUpdate(page: Page, data: unknown, forceAll = false): Promise<void> {
    await page.evaluate(([d, f]) => {
        (globalThis as unknown as { postMessage(m: unknown, o: string): void })
            .postMessage({ type: 'update', data: d, errors: [], forceAll: f }, '*');
    }, [data, forceAll] as [unknown, boolean]);
    await page.waitForTimeout(150);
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

test('package type labels use the MSIX names, with Main as the default (issue #262)', async ({ page }) => {
    await loadEditor(page);
    await postUpdate(page, manifestData);
    await page.click('.tab-btn[data-tab="properties"]');
    await expect(page.locator('#pkg-type-select-trigger')).toHaveText('Main (default)');
    await expect(page.locator('#pkg-type-select-options .custom-select-option'))
        .toHaveText(['Main (default)', 'Framework', 'Resource', 'Modification']);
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