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

    /// <summary>Formats DIP dimensions as e.g. "320×48", or empty when non-positive/non-finite.</summary>
    public static string FormatDimensions(double width, double height)
    {
        if (double.IsNaN(width) || double.IsInfinity(width) || width <= 0 ||
            double.IsNaN(height) || double.IsInfinity(height) || height <= 0)
        {
            return string.Empty;
        }

        return $"{Math.Round(width):0}\u00d7{Math.Round(height):0}";
    }

    /// <summary>
    /// Parses a user-entered zoom percentage string (e.g. "125", "125%", " 75 % ") into a clamped zoom factor.
    /// </summary>
    public static bool TryParseZoomPercent(string? text, double minZoom, double maxZoom, out double factor)
    {
        factor = 1.0;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var trimmed = text.Trim().TrimEnd('%').Trim();
        if (!double.TryParse(trimmed, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double pct) &&
            !double.TryParse(trimmed, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.CurrentCulture, out pct))
        {
            return false;
        }

        if (double.IsNaN(pct) || double.IsInfinity(pct) || pct <= 0)
        {
            return false;
        }

        factor = Math.Max(minZoom, Math.Min(maxZoom, pct / 100.0));
        return true;
    }

    /// <summary>
    /// Parses a user-entered canvas dimension in DIP (e.g. "1280", " 768 "), clamped to [minDip, maxDip].
    /// </summary>
    public static bool TryParseCanvasDimension(string? text, out double value, double minDip = 100, double maxDip = 4096)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var trimmed = text.Trim();
        if (!double.TryParse(trimmed, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v) &&
            !double.TryParse(trimmed, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.CurrentCulture, out v))
        {
            return false;
        }

        if (double.IsNaN(v) || double.IsInfinity(v) || v <= 0)
        {
            return false;
        }

        value = Math.Round(Math.Max(minDip, Math.Min(maxDip, v)));
        return true;
    }

    /// <summary>
    /// Computes the zoom factor and scroll offsets that frame a content-space rectangle comfortably inside the viewport.
    /// </summary>
    public static (double Zoom, double OffsetX, double OffsetY) FitRectView(
        double rectX, double rectY, double rectW, double rectH,
        double viewportW, double viewportH, double canvasW, double canvasH,
        double minZoom, double maxZoom)
    {
        if (rectW <= 0 || rectH <= 0 || viewportW <= 0 || viewportH <= 0 || canvasW <= 0 || canvasH <= 0)
        {
            return (1.0, 0.0, 0.0);
        }

        double zoom = Math.Min(viewportW / rectW, viewportH / rectH) * 0.80;
        zoom = Math.Max(minZoom, Math.Min(maxZoom, zoom));

        double padX = Math.Max(0, (viewportW - canvasW * zoom) / 2.0);
        double padY = Math.Max(0, (viewportH - canvasH * zoom) / 2.0);

        double centerX = (rectX + rectW / 2.0) * zoom + padX;
        double centerY = (rectY + rectH / 2.0) * zoom + padY;

        double maxX = Math.Max(0, canvasW * zoom - viewportW);
        double maxY = Math.Max(0, canvasH * zoom - viewportH);
        double offX = Math.Max(0, Math.Min(maxX, centerX - viewportW / 2.0));
        double offY = Math.Max(0, Math.Min(maxY, centerY - viewportH / 2.0));
        return (zoom, offX, offY);
    }
}
