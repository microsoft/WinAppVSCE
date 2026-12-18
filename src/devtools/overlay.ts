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
 * The handle the overlay should highlight as the pointer moves over the tree.
 *
 * @param hovered the row under the pointer, if any.
 * @param selected the currently selected element, if any.
 */
export function highlightTarget(
    hovered: string | undefined,
    selected: string | undefined,
): string {
    if (hovered) { return hovered; }
    // Falling back to the selection stops the adorner flickering off every
    // time the pointer crosses a gap between rows.
    if (selected) { return selected; }
    return NO_HIGHLIGHT;
}
