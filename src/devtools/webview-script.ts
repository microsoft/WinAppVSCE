/**
 * Client-side DevTools webview script: one IIFE assembled from the webview-script-*.ts fragments, which
 * share one closure, so order matters (core first, messages last). The tree is virtualized for large apps,
 * and every app-sourced value is written with textContent, never innerHTML, so it cannot inject markup.
 */

import { CORE_FRAGMENT } from './webview-script-core';
import { TREE_FRAGMENT } from './webview-script-tree';
import { PROPERTIES_FRAGMENT } from './webview-script-properties';
import { SECTIONS_FRAGMENT } from './webview-script-sections';
import { EDITORS_FRAGMENT } from './webview-script-editors';
import { CONTROLS_FRAGMENT } from './webview-script-controls';
import { COMMENTS_FRAGMENT } from './webview-script-comments';
import { MESSAGES_FRAGMENT } from './webview-script-messages';

const FRAGMENTS = [
    CORE_FRAGMENT,
    TREE_FRAGMENT,
    PROPERTIES_FRAGMENT,
    SECTIONS_FRAGMENT,
    EDITORS_FRAGMENT,
    CONTROLS_FRAGMENT,
    COMMENTS_FRAGMENT,
    MESSAGES_FRAGMENT,
];

export function getDevToolsScript(nonce: string): string {
    return /*html*/`<script nonce="${nonce}">
(function () {
    'use strict';
${FRAGMENTS.join('\n')}
}());
</script>`;
}
