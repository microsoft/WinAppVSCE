/**
 * Capabilities chunk for the AppxManifest editor webview script.
 * Returns raw JavaScript to be concatenated into the webview IIFE.
 */
export function getCapabilitiesScript(): string {
    return `
        // ─── Capability toggles ─────────────────────────────
        document.querySelectorAll('input[data-capability]').forEach(cb => {
            wireCapabilityDescription(cb);
            cb.addEventListener('change', () => {
                const cap = cb.getAttribute('data-capability');
                if (cb.checked) {
                    vscode.postMessage({ type: 'addCapability', capability: cap });
                } else {
                    vscode.postMessage({ type: 'removeCapability', capability: cap });
                }
            });
        });

        // Custom capability
        const customCapInput = document.getElementById('custom-cap-input');
        const customCapGroup = customCapInput.closest('.custom-cap-add');
        // Validate format: company.capabilityname_publisherId (13-char base32)
        const customCapRegex = /^[a-zA-Z0-9]+(\\.[a-zA-Z0-9]+)+_[a-z0-9]{13}$/;
        document.getElementById('add-custom-cap').addEventListener('click', () => {
            const cap = customCapInput.value.trim();
            if (!customCapRegex.test(cap)) {
                setGroupValidation(customCapGroup, 'error', cap
                    ? 'Custom capability must follow the format company.capabilityname_publisherId (e.g. Contoso.Devices.SerialCommunication_0wer1ey63g7b4).'
                    : 'Custom capability name is required.');
                customCapInput.focus();
                return;
            }
            setGroupValidation(customCapGroup);
            vscode.postMessage({ type: 'addCapability', capability: cap });
            customCapInput.value = '';
        });
        customCapInput.addEventListener('keydown', (e) => {
            if (e.key === 'Enter') {
                document.getElementById('add-custom-cap').click();
            }
        });
        customCapInput.addEventListener('input', () => setGroupValidation(customCapGroup));

        // Each checkbox has its own description so hovering one never changes another's accessible text.
        function wireCapabilityDescription(checkbox, customName) {
            const label = checkbox.closest('.cap-item');
            const option = label.parentElement;
            const knownName = checkbox.dataset.capability?.split(':').pop();
            const description = document.createElement('div');
            description.id = 'capability-description-' + (knownName ? checkbox.dataset.capability : 'custom-' + customName);
            description.className = 'cap-inline-description';
            description.textContent = knownName && Object.hasOwn(capabilityDescriptions, knownName)
                ? capabilityDescriptions[knownName]
                : 'No description available.';
            label.after(description);
            checkbox.setAttribute('aria-describedby', description.id);

            function showDescription() {
                document.getElementById('cap-description-name').textContent = label.querySelector('span').textContent;
                document.getElementById('cap-description-text').textContent = description.textContent;
            }
            option.addEventListener('mouseenter', showDescription);
            checkbox.addEventListener('focus', () => {
                showDescription();
                const panel = option.closest('.tab-content');
                if (description.offsetHeight && option.offsetHeight <= panel.clientHeight) {
                    option.scrollIntoView({ block: 'nearest', inline: 'nearest' });
                }
            });
        }

        function updateCapabilityCheckboxes(capabilities) {
            const capContainer = document.getElementById('tab-capabilities');
            // Check matching known capabilities
            const knownCapNames = new Set();
            capContainer.querySelectorAll('input[data-capability]').forEach(cb => {
                const cap = cb.getAttribute('data-capability');
                knownCapNames.add(cap);
                cb.checked = capabilities.includes(cap);
            });

            // Render custom capabilities (not in known list)
            const customCaps = capabilities.filter(c => !knownCapNames.has(c));
            const customList = document.getElementById('custom-caps-list');
            customList.innerHTML = '';
            customCaps.forEach((cap, index) => {
                const wrapper = document.createElement('div');
                wrapper.className = 'custom-cap-entry cap-option';
                const label = document.createElement('label');
                label.className = 'cap-item';
                label.innerHTML = \`<input type="checkbox" checked data-custom-cap="\${escapeHtml(cap)}" /><span>\${escapeHtml(cap)}</span>\`;
                wrapper.appendChild(label);
                customList.appendChild(wrapper);
                const checkbox = label.querySelector('input');
                wireCapabilityDescription(checkbox, index);
                if (!customCapRegex.test(cap)) {
                    const errSpan = document.createElement('span');
                    errSpan.className = 'validation-msg';
                    wrapper.appendChild(errSpan);
                    setGroupValidation(wrapper, 'error', 'Invalid format. Expected: company.capabilityname_publisherId (e.g. Contoso.Devices.SerialCommunication_0wer1ey63g7b4)');
                }
                checkbox.addEventListener('change', (e) => {
                    if (!e.target.checked) {
                        vscode.postMessage({ type: 'removeCapability', capability: cap });
                    }
                });
            });
        }
`;
}
