namespace Surface;

/// <summary>
/// Scroll-offset maths for zooming the centred design board. While the zoomed board is smaller than the
/// viewport, the ScrollViewer centres it (offset 0, padding on both sides); the anchor maths has to account
/// for that padding or a zoom-in lands far from the anchor and pushes the page out of view.
/// </summary>
internal static class ZoomMath
{
    /// <summary>
    /// The scroll offset (one axis) that keeps the content point under <paramref name="anchor"/> (viewport
    /// coordinates) fixed when zooming from <paramref name="oldZoom"/> to <paramref name="newZoom"/>.
    /// </summary>
    public static double AnchoredOffset(double offset, double viewport, double canvas, double oldZoom, double newZoom, double anchor)
    {
        if (oldZoom <= 0) { oldZoom = 1.0; }
        if (viewport <= 0 || canvas <= 0) { return 0; }

        double padOld = Math.Max(0, (viewport - canvas * oldZoom) / 2.0);
        double padNew = Math.Max(0, (viewport - canvas * newZoom) / 2.0);

        // Content coordinate under the anchor, clamped onto the page (an anchor in the padding pins the edge).
        double content = (offset + anchor - padOld) / oldZoom;
        content = Math.Max(0, Math.Min(canvas, content));

        double target = content * newZoom + padNew - anchor;
        double max = Math.Max(0, canvas * newZoom - viewport);
        return Math.Max(0, Math.Min(max, target));
    }

    /// <summary>
    /// LV2: the selection chip's top-left for a selection at (<paramref name="selLeft"/>, <paramref name="selTop"/>):
    /// just above it, or inside its top when there's no room above, then clamped so the whole chip
    /// (<paramref name="chipWidth"/> x <paramref name="chipHeight"/>) stays within the viewport.
    /// </summary>
    public static (double Left, double Top) ChipPosition(
        double selLeft, double selTop, double chipWidth, double chipHeight, double viewportWidth, double viewportHeight)
    {
        double top = selTop - chipHeight - 2;
        if (top < 0)
        {
            top = selTop + 2;
        }
        double left = selLeft;
        if (viewportWidth > 0)
        {
            left = Math.Min(left, viewportWidth - chipWidth);
        }
        if (viewportHeight > 0)
        {
            top = Math.Min(top, viewportHeight - chipHeight);
        }
        return (Math.Max(0, left), Math.Max(0, top));
    }

    /// <summary>
    /// True when the selection adorner bounds and chrome viewport are unchanged within sub-pixel tolerance,
    /// avoiding redundant Canvas mutations during LayoutUpdated passes.
    /// </summary>
    public static bool SameChromeLayout(
        double ax, double ay, double aw, double ah, double acw, double ach,
        double bx, double by, double bw, double bh, double bcw, double bch,
        double epsilon = 0.25) =>
        Math.Abs(ax - bx) <= epsilon &&
        Math.Abs(ay - by) <= epsilon &&
        Math.Abs(aw - bw) <= epsilon &&
        Math.Abs(ah - bh) <= epsilon &&
        Math.Abs(acw - bcw) <= epsilon &&
        Math.Abs(ach - bch) <= epsilon;
}
