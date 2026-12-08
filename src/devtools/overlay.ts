/**
 * Chooses what the app's overlay highlights. `Overlay.hide` hides the user's DevTools toolbar, not the
 * highlight adorner, and no event says why it vanished, so the panel never calls `Overlay.hide`.
 */

/**
 * The engine's null handle. Highlighting it clears the adorner and leaves
 * `toolbarVisible` untouched — verified against the live engine.
 */
export const NO_HIGHLIGHT = '0';

/**
 * The handle to box: a hovered tree row, else the element focus tracking follows, else none.
 * Outside Pick element and Track keyboard focus, nothing stays boxed once the pointer leaves the tree.
 */
export function highlightTarget(
    hovered: string | undefined,
    tracked: string | undefined,
): string {
    if (hovered) { return hovered; }
    if (tracked) { return tracked; }
    return NO_HIGHLIGHT;
}
