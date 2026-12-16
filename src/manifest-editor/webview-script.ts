/**
 * Client-side JavaScript for the AppxManifest editor webview.
 * Extracted from webview-content.ts for maintainability.
 */

import { CAPABILITY_DESCRIPTIONS, EXTENSION_TEMPLATES, OPTIONAL_VISUAL_ASSETS, SHOW_NAME_ON_TILES_OPTIONS } from './manifest-types';
import { getIdentityScript } from './webview-script-identity';
import { getCapabilitiesScript } from './webview-script-capabilities';
import { getDependenciesScript } from './webview-script-dependencies';
import { getApplicationsScript } from './webview-script-applications';
import { getResourcesScript } from './webview-script-resources';

export function getEditorScript(nonce: string, manifestDirUri: string): string {
    const safeManifestDirUri = JSON.stringify(manifestDirUri);
    return `    <script nonce="${nonce}">
    (function() {
        const vscode = acquireVsCodeApi();
        const manifestDirUri = ${safeManifestDirUri};
        let currentData = null;
        const capabilityDescriptions = ${JSON.stringify(CAPABILITY_DESCRIPTIONS)};
        const extensionTemplates = ${JSON.stringify(EXTENSION_TEMPLATES)};
        const optionalVisualAssets = ${JSON.stringify(OPTIONAL_VISUAL_ASSETS)};
        const showNameOnTilesOptions = ${JSON.stringify(SHOW_NAME_ON_TILES_OPTIONS)};

        // ─── Persisted UI state ─────────────────────────────
        // Kept in vscode.setState so the view survives a webview reload (tab switch away and back,
        // window reload, or a full editor rebuild).
        const persistedState = vscode.getState() || {};
        const activeAppSubTabs = persistedState.activeAppSubTabs || {};
        // Track optional fields the user has explicitly opened (to prevent re-parse from hiding them)
        const userOpenedOptionalFields = new Set(persistedState.userOpenedOptionalFields || []);
        const scrollPositions = persistedState.scrollPositions || {};
        let activeTabId = persistedState.activeTab || 'identity';
        let uiStateRestored = false;

        function saveUiState() {
            vscode.setState({
                activeTab: activeTabId,
                activeAppSubTabs: activeAppSubTabs,
                userOpenedOptionalFields: Array.from(userOpenedOptionalFields),
                scrollPositions: scrollPositions,
            });
        }

        function currentScrollPositions() {
            const snapshot = {};
            document.querySelectorAll('.tab-content').forEach(c => { snapshot[c.id] = c.scrollTop; });
            return snapshot;
        }

        function applyScrollPositions(snapshot) {
            document.querySelectorAll('.tab-content').forEach(c => {
                const top = snapshot[c.id];
                if (typeof top === 'number' && top > 0) { c.scrollTop = top; }
            });
        }

        document.querySelectorAll('.tab-content').forEach(c => {
            c.addEventListener('scroll', () => {
                scrollPositions[c.id] = c.scrollTop;
                saveUiState();
            }, { passive: true });
        });

        // ─── Tab switching ──────────────────────────────────
        const tabList = document.querySelector('.tab-list');
        function revealTab(btn) {
            btn?.scrollIntoView({ block: 'nearest', inline: 'nearest' });
        }
        new ResizeObserver(() => revealTab(tabList.querySelector('.tab-btn.active'))).observe(tabList);
        tabList.addEventListener('focusin', (e) => revealTab(e.target));

        function activateTab(btn, moveFocus) {
            document.querySelectorAll('.tab-btn').forEach(b => {
                b.classList.remove('active');
                b.setAttribute('aria-selected', 'false');
                b.setAttribute('tabindex', '-1');
            });
            document.querySelectorAll('.tab-content').forEach(c => {
                c.classList.remove('active');
                c.setAttribute('aria-hidden', 'true');
            });
            btn.classList.add('active');
            btn.setAttribute('aria-selected', 'true');
            btn.setAttribute('tabindex', '0');
            const tab = btn.getAttribute('data-tab');
            const panel = document.getElementById('tab-' + tab);
            panel.classList.add('active');
            panel.setAttribute('aria-hidden', 'false');
            activeTabId = tab;
            saveUiState();
            revealTab(btn);
            if (moveFocus === false) { return; }
            // Move focus into the tab panel's first focusable element
            const focusable = panel.querySelector('input, select, button, textarea, [tabindex="0"]');
            if (focusable) { focusable.focus(); } else { btn.focus(); }
        }

        document.querySelectorAll('.tab-btn').forEach(btn => {
            btn.addEventListener('click', () => activateTab(btn, true));
        });

        // WAI-ARIA Tabs: ArrowLeft/ArrowRight to cycle visible tabs
        tabList.addEventListener('keydown', (e) => {
            if (e.key !== 'ArrowLeft' && e.key !== 'ArrowRight') return;
            const tabs = Array.from(document.querySelectorAll('.tab-btn:not(.hidden-tab)'));
            if (!tabs.length) return;
            const current = document.querySelector('.tab-btn.active');
            let idx = tabs.indexOf(current);
            if (e.key === 'ArrowRight') { idx = (idx + 1) % tabs.length; }
            else { idx = idx <= 0 ? tabs.length - 1 : idx - 1; }
            activateTab(tabs[idx], false);
            tabs[idx].focus({ preventScroll: true });
            e.preventDefault();
        });

        // Set initial tabindex: 0 on active, -1 on others
        document.querySelectorAll('.tab-btn').forEach(btn => {
            btn.setAttribute('tabindex', btn.classList.contains('active') ? '0' : '-1');
        });

        // ─── View XML / Open as text ────────────────────────
        document.getElementById('view-xml-btn').addEventListener('click', () => {
            vscode.postMessage({ type: 'openAsText' });
        });
        document.querySelectorAll('.open-xml-link').forEach(btn => {
            btn.addEventListener('click', () => vscode.postMessage({ type: 'openAsText' }));
        });
        document.getElementById('parse-error-open-text').addEventListener('click', () => {
            // Open beside the overlay: replacing this tab would close the editor the message
            // promises to keep intact.
            vscode.postMessage({ type: 'openAsText', beside: true });
        });

        // ─── Validation helper ──────────────────────────────
        const validationLive = document.getElementById('validation-live');
        document.addEventListener('focusout', (event) => {
            // Reset between fields. A render that removes the focused control has no new target.
            if (event.relatedTarget) validationLive.textContent = '';
        });
        let nextValidationId = 0;
        function setGroupValidation(group, level, message = '') {
            if (!group) return;
            const msg = group.querySelector('.validation-msg');
            if (!msg) return;

            const invalid = level === 'error';
            const warning = level === 'warning';
            const text = typeof message === 'string' ? message : message.textContent;
            group.classList.toggle('has-error', invalid);
            group.classList.toggle('has-warning', warning);
            msg.classList.toggle('error', invalid);
            msg.classList.toggle('warning', warning);

            // Retain the same ID for the life of this element, including repeated updates.
            if (text && !msg.id) msg.id = 'manifest-validation-' + ++nextValidationId;
            if (typeof message !== 'string') {
                msg.replaceChildren(message);
            } else if (msg.textContent !== text || msg.childElementCount) {
                msg.textContent = text;
            }

            // Only the text field in a color-picker pair accepts invalid colors.
            const controls = group.querySelectorAll('input:not([type="hidden"]):not([type="color"]):not([readonly]), select, textarea, .custom-select-trigger, [role="combobox"]');
            controls.forEach(control => {
                if (!invalid) control.removeAttribute('aria-invalid');
                else if (control.getAttribute('aria-invalid') !== 'true') control.setAttribute('aria-invalid', 'true');

                if (msg.id) {
                    const descriptions = (control.getAttribute('aria-describedby') || '').split(/\\s+/).filter(id => id && id !== msg.id);
                    if (text) descriptions.push(msg.id);
                    const value = descriptions.join(' ');
                    if (!value) control.removeAttribute('aria-describedby');
                    else if (control.getAttribute('aria-describedby') !== value) control.setAttribute('aria-describedby', value);
                }

                // Announce changes on the focused field. Other fields are read when focused.
                if (control === document.activeElement) {
                    const announcement = invalid ? text : '';
                    if (validationLive.textContent !== announcement) validationLive.textContent = announcement;
                }
            });
        }

        // ─── Field change handler ───────────────────────────
        function onFieldChange(el) {
            const section = el.getAttribute('data-section');
            const field = el.getAttribute('data-field-name');
            const value = el.value;
            const index = parseInt(el.getAttribute('data-index') || '0', 10);

            vscode.postMessage({ type: 'fieldChanged', section, field, value, index });
        }

        // Debounce helper for text inputs
        let debounceTimers = {};
        let pendingElements = {};

        /**
         * Queues a debounced edit. describe() returns the descriptor used when a save flushes the
         * queue; send() posts the edit when the debounce elapses. All debounced edits must use this.
         */
        function queueDebouncedChange(key, describe, send) {
            clearTimeout(debounceTimers[key]);
            pendingElements[key] = describe;
            debounceTimers[key] = setTimeout(() => {
                send();
                delete pendingElements[key];
                delete debounceTimers[key];
            }, 300);
        }

        function debouncedFieldChange(el) {
            const field = el.getAttribute('data-field-name') || '';
            const idx = el.getAttribute('data-index') || '';
            const key = el.id || (field + ':' + idx);
            queueDebouncedChange(key, () => ({
                kind: 'field',
                section: el.getAttribute('data-section'),
                field: el.getAttribute('data-field-name'),
                value: el.value,
                index: parseInt(el.getAttribute('data-index') || '0', 10),
            }), () => onFieldChange(el));
        }

        function flushPendingChanges() {
            const changes = [];
            for (const key in pendingElements) {
                clearTimeout(debounceTimers[key]);
                changes.push(pendingElements[key]());
            }
            debounceTimers = {};
            pendingElements = {};
            return changes;
        }

        /**
         * Drops input still in the 300 ms debounce without sending it. Used when the document stops
         * parsing, since the extension can't safely rewrite unparseable XML.
         */
        function discardPendingChanges() {
            for (const key in debounceTimers) {
                clearTimeout(debounceTimers[key]);
            }
            debounceTimers = {};
            pendingElements = {};
        }

        // ─── Shared custom-select wiring helper ────────────────
        function wireCustomSelect(triggerEl, optionsEl, onChange) {
            // ARIA setup
            triggerEl.setAttribute('role', 'combobox');
            triggerEl.setAttribute('aria-haspopup', 'listbox');
            triggerEl.setAttribute('aria-expanded', 'false');
            optionsEl.setAttribute('role', 'listbox');
            optionsEl.querySelectorAll('.custom-select-option').forEach(opt => {
                opt.setAttribute('role', 'option');
            });

            // Click to toggle
            triggerEl.addEventListener('click', (e) => {
                e.stopPropagation();
                const isOpen = optionsEl.classList.toggle('open');
                triggerEl.setAttribute('aria-expanded', String(isOpen));
            });

            // Keyboard navigation
            triggerEl.addEventListener('keydown', (e) => {
                const options = Array.from(optionsEl.querySelectorAll('.custom-select-option'));
                if (!options.length) return;

                if (e.key === 'Enter' || e.key === ' ') {
                    e.preventDefault();
                    if (!optionsEl.classList.contains('open')) {
                        optionsEl.classList.add('open');
                        triggerEl.setAttribute('aria-expanded', 'true');
                        const sel = optionsEl.querySelector('.custom-select-option.selected') || options[0];
                        if (sel) sel.classList.add('focused');
                    } else {
                        const focused = optionsEl.querySelector('.custom-select-option.focused');
                        if (focused) focused.click();
                    }
                } else if (e.key === 'Escape') {
                    optionsEl.classList.remove('open');
                    triggerEl.setAttribute('aria-expanded', 'false');
                    options.forEach(o => o.classList.remove('focused'));
                } else if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
                    e.preventDefault();
                    if (!optionsEl.classList.contains('open')) {
                        optionsEl.classList.add('open');
                        triggerEl.setAttribute('aria-expanded', 'true');
                    }
                    const cur = optionsEl.querySelector('.custom-select-option.focused');
                    let idx = cur ? options.indexOf(cur) : -1;
                    options.forEach(o => o.classList.remove('focused'));
                    idx = e.key === 'ArrowDown' ? (idx + 1) % options.length : (idx <= 0 ? options.length - 1 : idx - 1);
                    options[idx].classList.add('focused');
                    options[idx].scrollIntoView({ block: 'nearest' });
                }
            });

            // Option click
            optionsEl.querySelectorAll('.custom-select-option').forEach(opt => {
                opt.addEventListener('click', () => {
                    const val = opt.getAttribute('data-value');
                    triggerEl.textContent = opt.textContent;
                    optionsEl.classList.remove('open');
                    triggerEl.setAttribute('aria-expanded', 'false');
                    optionsEl.querySelectorAll('.custom-select-option').forEach(o => {
                        o.classList.remove('selected');
                        o.classList.remove('focused');
                    });
                    opt.classList.add('selected');
                    onChange(val, triggerEl);
                });
            });
        }

        // ─── Generic custom-select initialization ─────────────
        function initCustomSelects(container) {
            (container || document).querySelectorAll('.custom-select').forEach(wrapper => {
                const trigger = wrapper.querySelector('.custom-select-trigger');
                const options = wrapper.querySelector('.custom-select-options');
                if (!trigger || !options) return;
                // Skip if already initialized or if trigger has no data-section (special selects like pkg-type)
                if (trigger.hasAttribute('data-cs-init')) return;
                const section = trigger.getAttribute('data-section');
                if (!section) return;
                trigger.setAttribute('data-cs-init', '1');

                wireCustomSelect(trigger, options, (val, triggerEl) => {
                    triggerEl.setAttribute('data-current-value', val);
                    const field = triggerEl.getAttribute('data-field-name');
                    const index = parseInt(triggerEl.getAttribute('data-index') || '0', 10);
                    vscode.postMessage({ type: 'fieldChanged', section, field, value: val, index });
                });
            });
        }

        // Global click to close all open custom selects
        document.addEventListener('click', () => {
            document.querySelectorAll('.custom-select-options.open').forEach(o => {
                o.classList.remove('open');
                o.querySelectorAll('.custom-select-option').forEach(opt => opt.classList.remove('focused'));
                const trigger = o.closest('.custom-select')?.querySelector('.custom-select-trigger');
                if (trigger) trigger.setAttribute('aria-expanded', 'false');
            });
        });

        // Bind change events to static inputs
        document.querySelectorAll('input[data-section], textarea[data-section]').forEach(el => {
            el.addEventListener('input', () => debouncedFieldChange(el));
        });

        // Initialize all custom selects in the static DOM (arch, properties, etc.)
        initCustomSelects(document);

        // ─── Package Type custom select ─────────────────────
        const pkgTypeTrigger = document.getElementById('pkg-type-select-trigger');
        const pkgTypeOptions = document.getElementById('pkg-type-select-options');
        if (pkgTypeTrigger && pkgTypeOptions) {
            wireCustomSelect(pkgTypeTrigger, pkgTypeOptions, (val) => {
                vscode.postMessage({ type: 'packageTypeChanged', value: val });
            });
            // Close on outside click (the global handler covers generic selects)
            document.addEventListener('click', () => {
                pkgTypeOptions.classList.remove('open');
                pkgTypeTrigger.setAttribute('aria-expanded', 'false');
            });
        }

        // ─── Image browse buttons (static) ──────────────────
        document.querySelectorAll('.browse-image-btn').forEach(btn => {
            btn.addEventListener('click', () => {
                const msg = {
                    type: 'browseImage',
                    section: btn.getAttribute('data-section'),
                    field: btn.getAttribute('data-field-name'),
                };
                const idx = btn.getAttribute('data-index');
                if (idx !== null) { msg.index = parseInt(idx, 10); }
                vscode.postMessage(msg);
            });
        });
` + getIdentityScript() + getCapabilitiesScript() + getDependenciesScript() + getApplicationsScript() + getResourcesScript() + `

        // ─── Populate form from data ────────────────────────
        function populateForm(data, forceAll) {
            currentData = data;

            // Preserve scroll offsets across the list re-renders below: clearing a list collapses
            // the scroll container's height and the browser clamps scrollTop to 0.
            const scrollSnapshot = currentScrollPositions();

            // A background re-render must not close a dropdown the user just opened, and
            // renderApplications rebuilds the menus wholesale.
            const openMenus = openDropdownKeys();

            // Save focused element info before DOM rebuild. Skipped for forceAll (external edits)
            // so a re-render never pulls focus away from the text editor.
            const focused = forceAll ? null : document.activeElement;
            let focusInfo = null;
            if (focused && (focused.tagName === 'INPUT' || focused.tagName === 'TEXTAREA' || focused.tagName === 'SELECT' || focused.classList.contains('custom-select-trigger'))) {
                focusInfo = {
                    section: focused.getAttribute('data-section'),
                    fieldName: focused.getAttribute('data-field-name'),
                    index: focused.getAttribute('data-index'),
                    id: focused.id,
                    customCapability: focused.getAttribute('data-custom-cap'),
                    selectionStart: focused.selectionStart,
                    selectionEnd: focused.selectionEnd,
                    type: focused.type,
                    extField: focused.getAttribute('data-ext-field'),
                    extElementPath: focused.getAttribute('data-ext-element-path'),
                    appIndex: focused.getAttribute('data-app-index'),
                    extIndex: focused.getAttribute('data-ext-index')
                };
            }

            // Identity
            setValueIfNotFocused('identity-name', data.identity.name, focused);
            setValueIfNotFocused('identity-publisher', data.identity.publisher, focused);
            setValueIfNotFocused('identity-version', data.identity.version, focused);

            // Identity - optional ResourceId
            toggleOptionalField('identity-resourceid-group', 'add-identity-resourceid', data.identity.resourceId);
            setValueIfNotFocused('identity-resourceid', data.identity.resourceId || '', focused);

            // Update architecture custom select
            setCustomSelectValue('arch-select', data.identity.processorArchitecture);

            // Phone Identity
            const phoneSection = document.getElementById('phone-identity-section');
            const addPhoneBtn = document.getElementById('add-phone-identity-btn');
            if (data.phoneIdentity) {
                if (phoneSection) phoneSection.style.display = '';
                if (addPhoneBtn) addPhoneBtn.style.display = 'none';
                setValueIfNotFocused('phone-product-id', data.phoneIdentity.phoneProductId, focused);
                // PhonePublisherId is optional
                toggleOptionalField('phone-publisherid-group', 'add-phone-publisherid', data.phoneIdentity.phonePublisherId);
                setValueIfNotFocused('phone-publisher-id', data.phoneIdentity.phonePublisherId || '', focused);
            } else {
                if (phoneSection) phoneSection.style.display = 'none';
                if (addPhoneBtn) addPhoneBtn.style.display = '';
            }

            // Properties
            setValueIfNotFocused('props-displayname', data.properties.displayName, focused);
            setValueIfNotFocused('props-pubdisplayname', data.properties.publisherDisplayName, focused);
            setValueIfNotFocused('props-description', data.properties.description, focused);
            setValueIfNotFocused('props-logo', data.properties.logo, focused);

            updateLogoPreview(
                document.getElementById('store-logo-preview'),
                data.properties.logo,
                document.getElementById('store-logo-caption')
            );
            checkImagePathWarning(
                document.getElementById('props-logo')?.closest('.form-group'),
                data.properties.logo,
                'logo',
                undefined
            );

            // Properties - select fields
            // Package type (derived from framework/resourcePackage/modificationPackage)
            const pkgTypeTrigger = document.getElementById('pkg-type-select-trigger');
            if (pkgTypeTrigger) {
                let pkgType = 'application';
                if (data.properties.framework === 'true') pkgType = 'framework';
                else if (data.properties.resourcePackage === 'true') pkgType = 'resource';
                else if (data.properties.modificationPackage === 'true') pkgType = 'modification';
                const pkgTypeOpts = document.querySelectorAll('#pkg-type-select-options .custom-select-option');
                pkgTypeOpts.forEach(opt => {
                    const isMatch = opt.getAttribute('data-value') === pkgType;
                    opt.classList.toggle('selected', isMatch);
                    if (isMatch) pkgTypeTrigger.textContent = opt.textContent;
                });
            }
            setCustomSelectValue('props-supportedUsers', data.properties.supportedUsers);
            setCustomSelectValue('props-allowExecution', data.properties.allowExecution);
            setCustomSelectValue('props-allowExternalContent', data.properties.allowExternalContent);
            setCustomSelectValue('props-fsWriteVirt', data.properties.fileSystemWriteVirtualization);
            setCustomSelectValue('props-regWriteVirt', data.properties.registryWriteVirtualization);

            // Properties - optional new fields
            toggleOptionalField('props-autoupdate-group', 'add-props-autoupdate', data.properties.autoUpdateUri);
            setValueIfNotFocused('props-autoUpdateUri', data.properties.autoUpdateUri || '', focused);
            toggleOptionalField('props-pkgintegrity-group', 'add-props-pkgintegrity', data.properties.packageIntegrityEnforcement);
            setCustomSelectValue('props-packageIntegrityEnforcement', data.properties.packageIntegrityEnforcement);
            toggleOptionalField('props-updatewhileinuse-group', 'add-props-updatewhileinuse', data.properties.updateWhileInUse);
            setCustomSelectValue('props-updateWhileInUse', data.properties.updateWhileInUse);

            // Dependencies - Target Device Families
            renderTargetDeviceFamilies(data.dependencies.targetDeviceFamilies);
            renderPackageDependencies(data.dependencies.packageDependencies);
            renderMainPackageDependencies(data.dependencies.mainPackageDependencies);
            renderDriverConstraints(data.dependencies.driverConstraints);
            renderOSPackageDependencies(data.dependencies.osPackageDependencies);
            renderHostRuntimeDependencies(data.dependencies.hostRuntimeDependencies);
            renderExternalDependencies(data.dependencies.externalDependencies);

            // Hide tabs based on package type
            const isNonAppPackage = data.properties.framework === 'true' || data.properties.resourcePackage === 'true' || data.properties.modificationPackage === 'true';
            const isResourcePackage = data.properties.resourcePackage === 'true';

            // Keep the tab button and its panel in sync: hiding a tab must clear the button's
            // selected state, otherwise two tabs can look selected at once.
            function setTabHidden(name, shouldHide) {
                const btn = document.querySelector('.tab-btn[data-tab="' + name + '"]');
                const content = document.getElementById('tab-' + name);
                if (btn) { btn.classList.toggle('hidden-tab', shouldHide); }
                if (!shouldHide) { return; }
                if (content) {
                    content.classList.remove('active');
                    content.setAttribute('aria-hidden', 'true');
                }
                if (btn) {
                    btn.classList.remove('active');
                    btn.setAttribute('aria-selected', 'false');
                    btn.setAttribute('tabindex', '-1');
                }
            }

            // Applications and Capabilities — hidden for all non-application packages
            setTabHidden('applications', isNonAppPackage);
            setTabHidden('capabilities', isNonAppPackage);
            // Dependencies — hidden for resource packages
            setTabHidden('dependencies', isResourcePackage);

            // If the active tab was hidden, switch to Identity
            if (!document.querySelector('.tab-content.active')) {
                activateTab(document.querySelector('.tab-btn[data-tab="identity"]'), false);
            }
            renderApplications(data.applications);

            // Capabilities
            updateCapabilityCheckboxes(data.capabilities);

            // Resources
            renderResources(data.resources);

            // Restore focus after DOM rebuild
            if (focusInfo) {
                restoreFocus(focusInfo);
            }

            applyScrollPositions(scrollSnapshot);
            reopenDropdowns(openMenus);
        }

        // Menus that a re-render can destroy. Both classes use .open to show.
        // Reopening them after any re-render is intentional (see #294).
        const DROPDOWN_SELECTOR = '.custom-dropdown-menu, .custom-select-options';

        function appCardCount() {
            return document.querySelectorAll('.app-card').length;
        }

        /**
         * Keys every dropdown stably enough to survive its card being re-rendered. A card can hold
         * several same-class menus, so an ordinal disambiguates what the class alone cannot.
         */
        function dropdownEntries() {
            const seen = {};
            const entries = [];
            document.querySelectorAll(DROPDOWN_SELECTOR).forEach(menu => {
                let key = menu.id;
                if (!key) {
                    const owner = menu.closest('[data-app-index], [data-app-idx]');
                    const appIdx = owner
                        ? (owner.getAttribute('data-app-index') || owner.getAttribute('data-app-idx'))
                        : '';
                    const base = menu.className.replace('open', '').trim() + '#' + appIdx;
                    seen[base] = (seen[base] || 0) + 1;
                    key = base + '@' + seen[base];
                }
                entries.push({ el: menu, key: key });
            });
            return entries;
        }

        function openDropdownKeys() {
            // Unkeyed menus are identified by application index, so that index has to still mean
            // the same application after the re-render. If the count changed, an app was added or
            // removed and the snapshot would reopen a menu on the wrong card.
            return {
                appCount: appCardCount(),
                keys: dropdownEntries()
                    .filter(e => e.el.classList.contains('open'))
                    .map(e => e.key),
            };
        }

        function reopenDropdowns(snapshot) {
            if (!snapshot || !snapshot.keys.length || snapshot.appCount !== appCardCount()) { return; }
            dropdownEntries().forEach(e => {
                if (snapshot.keys.indexOf(e.key) === -1) { return; }
                e.el.classList.add('open');
                // Reopening bypasses wireCustomSelect's click handler, so mirror the state it
                // would have set or the trigger keeps reporting collapsed to a screen reader.
                const trigger = e.el.closest('.custom-select')
                    ? e.el.closest('.custom-select').querySelector('.custom-select-trigger')
                    : null;
                if (trigger) { trigger.setAttribute('aria-expanded', 'true'); }
            });
        }

        function setValueIfNotFocused(elementId, value, focusedEl) {
            const el = document.getElementById(elementId);
            if (el && el !== focusedEl) {
                el.value = value;
            }
        }

        function setCustomSelectValue(selectId, value) {
            const wrapper = document.getElementById(selectId);
            if (!wrapper) return;
            const trigger = wrapper.querySelector('.custom-select-trigger');
            if (!trigger) return;
            const normalizedValue = value || '';
            trigger.setAttribute('data-current-value', normalizedValue);
            const options = wrapper.querySelectorAll('.custom-select-option');
            let label = '(select)';
            options.forEach(opt => {
                const isMatch = opt.getAttribute('data-value') === normalizedValue;
                opt.classList.toggle('selected', isMatch);
                if (isMatch) label = opt.textContent;
            });
            trigger.textContent = label;
        }

        function toggleOptionalField(groupId, addBtnId, value) {
            const group = document.getElementById(groupId);
            const addBtn = document.getElementById(addBtnId);
            if (!group) return;
            if (value || userOpenedOptionalFields.has(groupId)) {
                group.classList.remove('hidden-optional');
                if (addBtn) addBtn.classList.add('hidden-optional');
            } else {
                group.classList.add('hidden-optional');
                if (addBtn) addBtn.classList.remove('hidden-optional');
            }
        }

        function restoreFocus(info) {
            let target = null;
            // Try by ID first (for static inputs)
            if (info.id) {
                target = document.getElementById(info.id);
            }
            if (!target && info.customCapability !== null) {
                target = document.querySelector('input[data-custom-cap="' + CSS.escape(info.customCapability) + '"]');
            }
            // Try extension field match
            if (!target && info.extField) {
                document.querySelectorAll('input[data-ext-field]').forEach(el => {
                    if (el.getAttribute('data-ext-field') === info.extField &&
                        el.getAttribute('data-app-index') === info.appIndex &&
                        el.getAttribute('data-ext-index') === info.extIndex &&
                        el.getAttribute('data-ext-element-path') === info.extElementPath) {
                        target = el;
                    }
                });
            }
            // Fall back to data attributes (for dynamically rendered inputs)
            if (!target && info.section && info.fieldName) {
                const selector = (info.type === 'color' ? 'input[type="color"]' : 'input:not([type="color"]), textarea, select, .custom-select-trigger');
                document.querySelectorAll(selector).forEach(el => {
                    if (el.getAttribute('data-section') === info.section &&
                        el.getAttribute('data-field-name') === info.fieldName &&
                        el.getAttribute('data-index') === info.index) {
                        target = el;
                    }
                });
            }
            if (target) {
                target.focus();
                // Restore cursor position for text inputs
                if (info.selectionStart !== null &&
                    typeof target.setSelectionRange === 'function') {
                    try { target.setSelectionRange(info.selectionStart, info.selectionEnd); } catch(e) {}
                }
            }
        }

        // ─── Validation display ─────────────────────────────
        function showValidationErrors(errors) {
            const validation = new Map();
            errors.forEach(err => {
                // Extension field error: applications.N.extensions.M.FieldLabel[@elementPath]
                const extMatch = err.field.match(/^applications\\.(\\d+)\\.extensions\\.(\\d+)\\.([^@]+)(?:@([0-9.]*))?$/);
                let group;
                if (extMatch) {
                    const [, appIdx, extIdx, fieldLabel, path] = extMatch;
                    const pathSelector = path !== undefined ? '[data-ext-element-path="' + path + '"]' : '';
                    const input = document.querySelector('input[data-app-index="' + appIdx + '"][data-ext-index="' + extIdx + '"][data-ext-field="' + CSS.escape(fieldLabel) + '"]' + pathSelector);
                    group = input?.closest('.form-group');
                } else {
                    group = document.querySelector('.form-group[data-field="' + CSS.escape(err.field) + '"]');
                }
                if (group && (err.severity === 'error' || validation.get(group)?.severity !== 'error')) {
                    validation.set(group, err);
                }
            });

            // Re-apply required errors for user-opened optional text fields that are still empty
            userOpenedOptionalFields.forEach(groupId => {
                const group = document.getElementById(groupId);
                if (!group || group.classList.contains('hidden-optional') || validation.has(group)) return;
                const input = group.querySelector('input[data-section]');
                if (input && !input.value) {
                    const message = group.getAttribute('data-field') === 'identity.resourceId'
                        ? 'Resource ID must be at least 1 character.'
                        : 'This field is required. Enter a value or remove the field.';
                    validation.set(group, { severity: 'error', message });
                }
            });

            document.querySelectorAll('.form-group[data-field], .form-group:has(input[data-ext-field])').forEach(group => {
                const status = validation.get(group);
                setGroupValidation(group, status?.severity, status?.message);
            });
        }

        // ─── Parse-error overlay ────────────────────────────
        // Covers the form while the XML is unparseable. Inerts the content behind it so keyboard
        // and screen-reader users cannot tab into paused fields. It never moves focus itself:
        // the XML usually breaks while the user types in the text editor.
        function setEditorContentInert(isInert) {
            const overlay = document.getElementById('parse-error-overlay');
            const live = document.getElementById('parse-error-live');
            Array.from(document.body.children).forEach(el => {
                if (el === overlay || el === live || el.tagName === 'SCRIPT') { return; }
                // inert already removes the subtree from the accessibility tree, so no aria-hidden
                // is set here: managing it too would fight activateTab, which owns it on panels.
                if (isInert) {
                    el.setAttribute('inert', '');
                } else {
                    el.removeAttribute('inert');
                }
            });
        }

        function setParseError(message) {
            const overlay = document.getElementById('parse-error-overlay');
            if (!overlay) { return; }
            const detail = document.getElementById('parse-error-detail');
            const live = document.getElementById('parse-error-live');
            const wasShowing = !overlay.hidden;
            if (message) {
                if (detail) { detail.textContent = message; }
                overlay.hidden = false;
                if (!wasShowing) {
                    // Editing is paused, so anything still in the input debounce must not be
                    // sent: the extension would be asked to rewrite XML it cannot parse.
                    discardPendingChanges();
                    setEditorContentInert(true);
                    // The overlay never takes focus, so announce it instead.
                    if (live) { live.textContent = 'Unable to read the manifest. Editing is paused until the XML is fixed in the text editor.'; }
                }
            } else {
                overlay.hidden = true;
                if (wasShowing) {
                    setEditorContentInert(false);
                    if (live) { live.textContent = 'Manifest is readable again. Editing has resumed.'; }
                }
            }
        }

        // The inert attribute keeps the form behind the dialog unreachable, but Tab from the last
        // control inside the dialog would still escape into the host chrome, so cycle it manually.
        document.addEventListener('keydown', e => {
            if (e.key !== 'Tab') { return; }
            const overlay = document.getElementById('parse-error-overlay');
            if (!overlay || overlay.hidden) { return; }
            const box = document.getElementById('parse-error-box');
            if (!box) { return; }
            const stops = [box].concat(Array.from(box.querySelectorAll('button, [href], input, select, textarea, [tabindex]:not([tabindex="-1"])')));
            const current = stops.indexOf(document.activeElement);
            const next = e.shiftKey
                ? (current <= 0 ? stops.length - 1 : current - 1)
                : (current === -1 || current === stops.length - 1 ? 0 : current + 1);
            e.preventDefault();
            stops[next].focus();
        });

        // ─── Restore persisted UI state ─────────────────────
        // Returns false when the saved tab exists but is still hidden (e.g. Applications
        // before the first update that carries applications), so the caller can retry.
        function restoreUiState() {
            const btn = document.querySelector('.tab-btn[data-tab="' + activeTabId + '"]');
            if (!btn || btn.classList.contains('hidden-tab')) {
                applyScrollPositions(scrollPositions);
                return false;
            }
            if (!btn.classList.contains('active')) { activateTab(btn, false); }
            // Must run after the tab is active: a hidden panel can't take a scroll offset.
            applyScrollPositions(scrollPositions);
            return true;
        }

        // ─── Message handler ────────────────────────────────
        window.addEventListener('message', event => {
            const msg = event.data;
            switch (msg.type) {
                case 'update':
                    setParseError(null);
                    populateForm(msg.data, msg.forceAll);
                    showValidationErrors(msg.errors || []);
                    if (!uiStateRestored) {
                        uiStateRestored = restoreUiState();
                    }
                    break;
                case 'parseError':
                    setParseError(msg.message || 'The manifest XML could not be parsed.');
                    break;
                case 'externalChange':
                    // The document changed underneath us. Anything still queued was typed against
                    // the previous text, so sending it would clobber the incoming edit.
                    discardPendingChanges();
                    break;
                case 'validationErrors':
                    showValidationErrors(msg.errors || []);
                    break;
                case 'refreshImages':
                    document.querySelectorAll('.logo-preview').forEach(img => {
                        if (img.src) img.src = img.src.split('?')[0] + '?t=' + Date.now();
                    });
                    break;
                case 'workspaceTrust':
                    document.body.classList.toggle('workspace-untrusted', !msg.trusted);
                    break;
                case 'flushChanges': {
                    const changes = flushPendingChanges();
                    vscode.postMessage({ type: 'changesFlushed', changes, nonce: msg.nonce });
                    break;
                }
                case 'imagePathStatus': {
                    // When MRT resolved the reference to a qualified variant, point the
                    // preview at that variant — the unqualified path itself 404s.
                    if (msg.status === 'found' && msg.previewPath) {
                        applyResolvedPreview(msg.field, msg.index, msg.previewPath);
                    }
                    // Find the form-group for this field
                    let fg = null;
                    if (msg.field === 'logo') {
                        fg = document.getElementById('props-logo')?.closest('.form-group');
                    } else {
                        const selector = msg.index !== undefined
                            ? '.form-group[data-field="applications.' + msg.index + '.' + msg.field + '"]'
                            : '.form-group[data-field*="' + msg.field + '"]';
                        fg = document.querySelector(selector);
                    }
                    if (!fg) break;
                    const vmsg = fg.querySelector('.validation-msg');
                    if (!vmsg || vmsg.classList.contains('error')) break;

                    if (msg.status === 'found') {
                        setGroupValidation(fg, msg.aspectWarning ? 'warning' : undefined, msg.aspectWarning);
                    } else if (msg.status === 'external') {
                        const link = document.createElement('a');
                        link.href = '#';
                        link.className = 'copy-to-assets-link';
                        link.dataset.copyToken = msg.copyToken;
                        link.dataset.field = msg.field;
                        link.dataset.index = msg.index ?? '';
                        link.textContent = 'Copy to Assets folder?';
                        const warning = document.createDocumentFragment();
                        warning.append('Image not in package directory. ', link);
                        setGroupValidation(fg, 'warning', warning);
                    } else if (msg.status === 'outsideRoots') {
                        setGroupValidation(fg, 'warning', '⚠ Image is outside the package and workspace. Use Choose file to copy it into Assets.');
                    } else {
                        setGroupValidation(fg, 'warning', '⚠ Image not found in package directory');
                    }
                    break;
                }
            }
        });

        // ─── Helpers ────────────────────────────────────────
        function escapeHtml(str) {
            if (!str) return '';
            return str.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;');
        }

        function isImagePath(path) {
            return /\.(png|jpg|jpeg|gif|bmp|ico|svg|tiff?|webp)$/i.test(path);
        }

        function updateLogoPreview(imgEl, logoPath, captionEl) {
            if (logoPath && manifestDirUri && imgEl) {
                // An MRT variant outside the manifest folder arrives as a ready-made
                // webview URI; anything else is relative to the manifest folder.
                const isAbsoluteUri = logoPath.indexOf('://') !== -1;
                imgEl.classList.remove('loaded');
                imgEl.removeAttribute('alt');
                if (captionEl) { captionEl.textContent = ''; }
                imgEl.onload = function() {
                    imgEl.classList.add('loaded');
                    if (captionEl) {
                        const parts = logoPath.split('?')[0].replace(/\\\\/g, '/').split('/');
                        captionEl.textContent = decodeURIComponent(parts[parts.length - 1]);
                    }
                };
                imgEl.onerror = function() { imgEl.classList.remove('loaded'); if (captionEl) captionEl.textContent = ''; };
                imgEl.src = isAbsoluteUri
                    ? logoPath + (logoPath.indexOf('?') !== -1 ? '&' : '?') + 't=' + Date.now()
                    : manifestDirUri + '/' + encodeURI(logoPath.replace(/\\\\/g, '/')) + '?t=' + Date.now();
            } else if (imgEl) {
                imgEl.classList.remove('loaded');
                imgEl.removeAttribute('alt');
                if (captionEl) { captionEl.textContent = ''; }
            }
        }

        // Repoints a logo preview at the file MRT actually resolved to
        // (e.g. Square150x150Logo.scale-200.png for a Square150x150Logo.png reference).
        function applyResolvedPreview(field, index, previewPath) {
            let imgEl = null;
            let captionEl = null;
            if (field === 'logo') {
                imgEl = document.getElementById('store-logo-preview');
                captionEl = document.getElementById('store-logo-caption');
            } else if (field === 'visualElements.square150x150Logo' && index !== undefined) {
                imgEl = document.querySelector('.app-logo-preview[data-app-idx="' + index + '"]');
                captionEl = document.querySelector('.app-logo-caption[data-app-idx="' + index + '"]');
            }
            if (imgEl) { updateLogoPreview(imgEl, previewPath, captionEl); }
        }

        function checkImagePathWarning(formGroup, logoPath, fieldName, fieldIndex) {
            if (!formGroup) return;
            const msg = formGroup.querySelector('.validation-msg');
            if (!msg) return;
            // Drop any previous found/not-found status right away — the round-trip below is
            // debounced, so a stale warning would otherwise sit under a path the user just retyped.
            if (!msg.classList.contains('error')) setGroupValidation(formGroup);
            if (!logoPath || !isImagePath(logoPath)) { return; }
            vscode.postMessage({ type: 'checkImagePath', imagePath: logoPath, field: fieldName || '', index: fieldIndex });
        }

        function toColorValue(str) {
            if (!str || str === 'transparent') return '#000000';
            if (/^#[0-9a-fA-F]{6}$/.test(str)) return str;
            return '#000000';
        }

        // Delegated click handler for "Copy to Assets" links
        document.addEventListener('click', (e) => {
            const link = e.target.closest('.copy-to-assets-link');
            if (!link) return;
            e.preventDefault();
            const copyToken = link.getAttribute('data-copy-token');
            const field = link.getAttribute('data-field');
            const idx = link.getAttribute('data-index');
            const section = field === 'logo' ? 'properties' : 'applications';
            vscode.postMessage({
                type: 'copyToAssets',
                copyToken: copyToken,
                section: section,
                field: field,
                index: idx !== '' ? parseInt(idx, 10) : undefined
            });
        });

        // Signal ready
        vscode.postMessage({ type: 'ready' });
    })();
    </script>`;
}
