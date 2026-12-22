#nullable enable

using System;
using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace WinUIXamlPreview.UI
{
    /// <summary>
    /// Hosts the surface's live WinUI window as a WPF child via <c>SetParent</c> — the "native"
    /// preview path (a real, interactive WinUI surface reparented into the tool window, not a
    /// streamed image). Proven cross-process by <c>vs-extension\tools\ReparentHarness</c>.
    /// </summary>
    internal sealed class SurfaceHwndHost : HwndHost
    {
        private IntPtr _surfaceHwnd;
        private int _pixelW;
        private int _pixelH;
        private bool _surfaceAlive = true;

        /// <param name="pixelW">Initial child width in device pixels — the PANE's size, not the preview canvas.
        /// WPF re-sizes the child to the host's arranged rect on every layout pass; starting at the pane size
        /// avoids a visible jump (and an overdraw into neighboring VS panes) before that first pass.</param>
        /// <param name="pixelH">Initial child height in device pixels (see <paramref name="pixelW"/>).</param>
        public SurfaceHwndHost(IntPtr surfaceHwnd, int pixelW, int pixelH)
        {
            _surfaceHwnd = surfaceHwnd;
            _pixelW = Math.Max(1, pixelW);
            _pixelH = Math.Max(1, pixelH);
            LayoutUpdated += OnLayoutUpdated;
        }

        // ---- airspace clip --------------------------------------------------
        //
        // A native child ignores WPF clipping, so if any ancestor is laid out smaller than this host (e.g. an
        // editor margin wider than its tab) the WinUI window would paint over neighboring VS panes. Clip the
        // child with a window region to the part of the host that lies inside every ancestor's bounds.

        private (int l, int t, int r, int b)? _appliedClip; // null = no region (fully visible)
        private bool _clipKnown;
        private bool _clipUpdatedInPosChange;

        private void OnLayoutUpdated(object? sender, EventArgs e)
        {
            if (_clipUpdatedInPosChange)
            {
                _clipUpdatedInPosChange = false;
                return;
            }
            UpdateClip();
        }

        protected override void OnWindowPositionChanged(System.Windows.Rect rcBoundingBox)
        {
            base.OnWindowPositionChanged(rcBoundingBox);
            _clipUpdatedInPosChange = true;
            UpdateClip();
        }

        private void UpdateClip()
        {
            if (!_surfaceAlive || _surfaceHwnd == IntPtr.Zero || !IsVisible || ActualWidth <= 0 || ActualHeight <= 0)
            {
                return;
            }

            try
            {
                var source = System.Windows.PresentationSource.FromVisual(this);
                if (source?.RootVisual == null || source.CompositionTarget == null)
                {
                    return;
                }

                var full = new System.Windows.Rect(0, 0, ActualWidth, ActualHeight);
                var visible = full;
                for (var node = System.Windows.Media.VisualTreeHelper.GetParent(this); node != null;
                     node = System.Windows.Media.VisualTreeHelper.GetParent(node))
                {
                    if (node is System.Windows.UIElement ancestor)
                    {
                        var bounds = ancestor.TransformToDescendant(this)
                            .TransformBounds(new System.Windows.Rect(ancestor.RenderSize));
                        visible.Intersect(bounds);
                        if (visible.IsEmpty)
                        {
                            break;
                        }
                    }

                    if (node == source.RootVisual)
                    {
                        break;
                    }
                }

                (int l, int t, int r, int b)? clip = null;
                if (visible.IsEmpty)
                {
                    clip = (0, 0, 0, 0);
                }
                else if (!ClipCovers(visible, full))
                {
                    var m = source.CompositionTarget.TransformToDevice;
                    clip = ((int)Math.Floor(visible.Left * m.M11), (int)Math.Floor(visible.Top * m.M22),
                            (int)Math.Ceiling(visible.Right * m.M11), (int)Math.Ceiling(visible.Bottom * m.M22));
                }

                if (_clipKnown && Nullable.Equals(clip, _appliedClip))
                {
                    return;
                }

                // The system owns the region after a successful SetWindowRgn; only free it on failure.
                // bRedraw: false avoids a synchronous cross-process GDI repaint during live resize; DWM/WinUI
                // composites the clipped region on its own frame.
                var rgn = clip is { } c ? NativeMethods.CreateRectRgn(c.l, c.t, c.r, c.b) : IntPtr.Zero;
                if (NativeMethods.SetWindowRgn(_surfaceHwnd, rgn, false) == 0 && rgn != IntPtr.Zero)
                {
                    NativeMethods.DeleteObject(rgn);
                    return;
                }

                _appliedClip = clip;
                _clipKnown = true;
            }
            catch
            {
                // best-effort: a clip failure must never break hosting
            }
        }

        // Half-DIP tolerance so layout rounding doesn't toggle a region on an unclipped host.
        internal static bool ClipCovers(System.Windows.Rect visible, System.Windows.Rect full) =>
            visible.Left <= full.Left + 0.5 && visible.Top <= full.Top + 0.5 &&
            visible.Right >= full.Right - 0.5 && visible.Bottom >= full.Bottom - 0.5;

        public IntPtr SurfaceHwnd => _surfaceHwnd;

        /// <summary>
        /// Mark the surface window as gone (process killed). Prevents <see cref="DestroyWindowCore"/>
        /// from reparenting a dead/soon-dead handle back to the desktop (which would flash on screen).
        /// </summary>
        public void MarkSurfaceDead()
        {
            _surfaceAlive = false;
            _surfaceHwnd = IntPtr.Zero;
        }

        // Stand-in child returned from BuildWindowCore when there's no live surface to host (see there).
        private IntPtr _placeholderHwnd;

        protected override HandleRef BuildWindowCore(HandleRef hwndParent)
        {
            // Mixed-mode DPI hosting so a PerMonitorV2 WinUI child composes crisply inside VS's host;
            // restore VS's UI-thread behavior once reparenting completes.
            var previousDpiBehavior = NativeMethods.SetThreadDpiHostingBehavior(NativeMethods.DPI_HOSTING_BEHAVIOR.MIXED);
            try
            {
                // HwndHost.BuildWindow throws (and that exception takes down devenv) unless we return a live child of
                // hwndParent. WPF defers the build while the host is collapsed, so by the time it runs the surface may
                // have been retired (MarkSurfaceDead after a spare promotion) or its process may have exited. Either
                // way the replacement surface (or crash recovery) re-hosts into a new SurfaceHwndHost.
                if (!_surfaceAlive || _surfaceHwnd == IntPtr.Zero || !NativeMethods.IsWindow(_surfaceHwnd))
                {
                    return BuildPlaceholder(hwndParent, "surface already retired or gone");
                }

                var priorFocus = NativeMethods.GetFocus();

                // Turn the surface's top-level window into a borderless child of the tool window.
                long style = NativeMethods.GetWindowLongPtr(_surfaceHwnd, NativeMethods.GWL_STYLE).ToInt64();
                style &= ~(NativeMethods.WS_POPUP | NativeMethods.WS_CAPTION | NativeMethods.WS_THICKFRAME |
                           NativeMethods.WS_MINIMIZEBOX | NativeMethods.WS_MAXIMIZEBOX | NativeMethods.WS_SYSMENU);
                style |= NativeMethods.WS_CHILD | NativeMethods.WS_VISIBLE;
                NativeMethods.SetWindowLongPtr(_surfaceHwnd, NativeMethods.GWL_STYLE, new IntPtr(style));

                NativeMethods.SetParent(_surfaceHwnd, hwndParent.Handle);
                if (NativeMethods.GetParent(_surfaceHwnd) != hwndParent.Handle)
                {
                    return BuildPlaceholder(hwndParent, "SetParent failed");
                }

                // Place the child where the holder actually is BEFORE showing it. hwndParent is the VS (main or
                // floating) window's HwndSource, so (0,0) is VS's top-left corner: the child would flash there until
                // WPF's first layout pass moved it into the pane (visible on every new HWND, e.g. a theme swap).
                var (x, y) = GetInitialChildOrigin();
                NativeMethods.MoveWindow(_surfaceHwnd, x, y, _pixelW, _pixelH, true);
                NativeMethods.ShowWindow(_surfaceHwnd, NativeMethods.SW_SHOWNA);
                HookParent(hwndParent.Handle);

                // Reparenting attaches the surface's thread input queue to VS's UI thread, so WinUI's
                // InputSiteWindowClass can immediately claim Win32 focus during SetParent/ShowWindow.
                // Restore the prior HWND synchronously before layout completes and notify the focus guard.
                var nowFocus = NativeMethods.GetFocus();
                if (nowFocus != IntPtr.Zero
                    && (nowFocus == _surfaceHwnd || NativeMethods.IsChild(_surfaceHwnd, nowFocus))
                    && priorFocus != IntPtr.Zero
                    && priorFocus != _surfaceHwnd
                    && !NativeMethods.IsChild(_surfaceHwnd, priorFocus))
                {
                    NativeMethods.SetFocus(priorFocus);
                }
                SurfaceFocused?.Invoke();
                return new HandleRef(this, _surfaceHwnd);
            }
            finally
            {
                if (previousDpiBehavior != NativeMethods.DPI_HOSTING_BEHAVIOR.INVALID)
                {
                    NativeMethods.SetThreadDpiHostingBehavior(previousDpiBehavior);
                }
            }
        }

        // ---- IDE shortcuts typed while the preview has focus (BB VS1) ----------
        //
        // Keys pressed while the WinUI window is focused go to the surface process, so VS never sees its shortcuts.
        // The surface's KeyboardForwarder posts IDE shortcuts to this parent window as ForwardKeyMessageName instead.

        internal const string ForwardKeyMessageName = "WinUIXamlPreview.ForwardKey";
        internal const int ForwardKeySysFlag = 0x10000;
        private static readonly uint ForwardKeyMessage = NativeMethods.RegisterWindowMessage(ForwardKeyMessageName);

        /// <summary>Raised on the UI thread with (virtual key, was a WM_SYSKEYDOWN) for a shortcut typed in the preview.</summary>
        public event Action<int, bool>? ForwardedKey;

        /// <summary>Raised on the UI thread after the child window is hosted or when Win32 focus moves from the parent
        /// HwndSource into the surface window (or one of its children, e.g. WinUI's InputSiteWindowClass).</summary>
        public event Action? SurfaceFocused;

        private HwndSource? _hookedSource;

        private void HookParent(IntPtr parent)
        {
            if (HwndSource.FromHwnd(parent) is not { } source)
            {
                return;
            }

            _hookedSource = source;
            source.AddHook(ParentHook);
        }

        private void UnhookParent()
        {
            try { _hookedSource?.RemoveHook(ParentHook); } catch { }
            _hookedSource = null;
        }

        private IntPtr ParentHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (ForwardKeyMessage != 0 && (uint)msg == ForwardKeyMessage)
            {
                if (!_surfaceAlive || lParam != _surfaceHwnd)
                {
                    return IntPtr.Zero;
                }

                handled = true;
                var value = wParam.ToInt64();
                try { ForwardedKey?.Invoke((int)(value & 0xFFFF), (value & ForwardKeySysFlag) != 0); }
                catch (Exception ex) { Logging.Log.Write("Forwarded key failed: " + ex.Message); }
                return IntPtr.Zero;
            }

            if ((uint)msg == NativeMethods.WM_KILLFOCUS
                && _surfaceAlive && _surfaceHwnd != IntPtr.Zero && IsVisible
                && wParam != IntPtr.Zero
                && (wParam == _surfaceHwnd || NativeMethods.IsChild(_surfaceHwnd, wParam)))
            {
                SurfaceFocused?.Invoke();
                return IntPtr.Zero;
            }

            // Win32 routes WM_MOUSEWHEEL / WM_MOUSEHWHEEL to GetFocus() — which is usually VS's XAML
            // editor when the user hovers over the preview to zoom (Ctrl+Wheel) or pan (Shift+Wheel / Wheel).
            // Without cursor-based forwarding, Ctrl+Wheel over the preview zooms the XAML text editor and
            // Shift+Wheel never reaches the preview surface.
            if (((uint)msg == NativeMethods.WM_MOUSEWHEEL || (uint)msg == NativeMethods.WM_MOUSEHWHEEL)
                && _surfaceAlive && _surfaceHwnd != IntPtr.Zero && IsVisible)
            {
                long lp = lParam.ToInt64();
                int x = unchecked((short)(lp & 0xFFFF));
                int y = unchecked((short)((lp >> 16) & 0xFFFF));
                var underCursor = NativeMethods.WindowFromPoint(new NativeMethods.POINT { X = x, Y = y });
                if (underCursor != IntPtr.Zero && (underCursor == _surfaceHwnd || NativeMethods.IsChild(_surfaceHwnd, underCursor)))
                {
                    // Guard against bounce loops if the surface itself already had focus and DefWindowProc
                    // bubbled an unhandled wheel message up to this parent HWND: still consume it here so
                    // it never leaks into the XAML editor, but don't re-post it back to the surface.
                    var focus = NativeMethods.GetFocus();
                    bool surfaceHasFocus = focus != IntPtr.Zero && (focus == _surfaceHwnd || NativeMethods.IsChild(_surfaceHwnd, focus));
                    if (!surfaceHasFocus)
                    {
                        NativeMethods.PostMessage(underCursor, (uint)msg, wParam, lParam);
                    }
                    handled = true;
                }
            }

            return IntPtr.Zero;
        }

        /// <summary>Replay a forwarded key to the window that has focus now, through the normal message loop so the
        /// IDE's accelerators and key bindings see it. Modifiers come from the shared keyboard state.</summary>
        internal static void ReplayKey(int vk, bool sysKey)
        {
            var target = NativeMethods.GetFocus();
            if (target == IntPtr.Zero)
            {
                return;
            }

            var scan = NativeMethods.MapVirtualKey((uint)vk, 0 /* MAPVK_VK_TO_VSC */);
            long lParam = 1 | ((long)(scan & 0xFF) << 16);
            if (sysKey)
            {
                lParam |= 1L << 29; // context code: Alt is down
            }

            NativeMethods.PostMessage(target, sysKey ? NativeMethods.WM_SYSKEYDOWN : NativeMethods.WM_KEYDOWN,
                new IntPtr(vk), new IntPtr(lParam));
        }

        private HandleRef BuildPlaceholder(HandleRef hwndParent, string reason)
        {
            _surfaceAlive = false;
            _surfaceHwnd = IntPtr.Zero;
            _placeholderHwnd = NativeMethods.CreateWindowEx(0, "STATIC", null,
                (int)(NativeMethods.WS_CHILD | NativeMethods.WS_VISIBLE), 0, 0, _pixelW, _pixelH,
                hwndParent.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            Logging.Log.Write($"Native host built with a placeholder ({reason}).");
            return new HandleRef(this, _placeholderHwnd);
        }

        /// <summary>The holder's top-left in parent-HWND device pixels; far off-screen if not yet resolvable (WPF's
        /// layout then positions the child — off-screen it's clipped by the parent, so nothing flashes).</summary>
        private (int x, int y) GetInitialChildOrigin()
        {
            try
            {
                var anchor = System.Windows.Media.VisualTreeHelper.GetParent(this) as System.Windows.Media.Visual ?? this;
                var source = System.Windows.PresentationSource.FromVisual(anchor);
                if (source?.RootVisual != null && source.CompositionTarget != null)
                {
                    var dip = anchor.TransformToAncestor(source.RootVisual).Transform(new System.Windows.Point(0, 0));
                    var px = source.CompositionTarget.TransformToDevice.Transform(dip);
                    return ((int)Math.Round(px.X), (int)Math.Round(px.Y));
                }
            }
            catch
            {
                // fall through to off-screen
            }
            return (-32000, -32000);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                LayoutUpdated -= OnLayoutUpdated;
                UnhookParent();
            }
            base.Dispose(disposing);
        }

        protected override void DestroyWindowCore(HandleRef hwnd)
        {
            LayoutUpdated -= OnLayoutUpdated;
            UnhookParent();
            if (_placeholderHwnd != IntPtr.Zero)
            {
                NativeMethods.DestroyWindow(_placeholderHwnd);
                _placeholderHwnd = IntPtr.Zero;
                return;
            }

            // Detach only when the surface is still alive (mode switch / control unload); the surface
            // owns the window and re-cloaks it on ExitNative. If the process is dead, do nothing.
            if (_surfaceAlive && _surfaceHwnd != IntPtr.Zero)
            {
                // Park the child far off-screen BEFORE detaching: SetParent(null) keeps the child's
                // parent-relative coordinates as screen coordinates, so a child at (0,0) would flash at the
                // desktop's top-left (e.g. the old window during a theme swap) until the surface re-cloaks it.
                NativeMethods.MoveWindow(_surfaceHwnd, -32000, -32000, _pixelW, _pixelH, false);
                if (_clipKnown && _appliedClip != null)
                {
                    // The surface reuses this window (warm re-host / spare): don't leave it clipped.
                    NativeMethods.SetWindowRgn(_surfaceHwnd, IntPtr.Zero, false);
                }
                NativeMethods.SetParent(_surfaceHwnd, IntPtr.Zero);
            }
        }
    }

    internal static class NativeMethods
    {
        public const int GWL_STYLE = -16;
        public const long WS_CHILD = 0x40000000L;
        public const long WS_POPUP = 0x80000000L;
        public const long WS_VISIBLE = 0x10000000L;
        public const long WS_CAPTION = 0x00C00000L;
        public const long WS_THICKFRAME = 0x00040000L;
        public const long WS_MINIMIZEBOX = 0x00020000L;
        public const long WS_MAXIMIZEBOX = 0x00010000L;
        public const long WS_SYSMENU = 0x00080000L;
        public const int SW_SHOWNA = 8; // show without activating: the editor keeps focus
        public const uint WM_KILLFOCUS = 0x0008;
        public const uint WM_KEYDOWN = 0x0100;
        public const uint WM_SYSKEYDOWN = 0x0104;
        public const uint WM_MOUSEWHEEL = 0x020A;
        public const uint WM_MOUSEHWHEEL = 0x020E;

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT { public int X; public int Y; }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern uint RegisterWindowMessage(string lpString);
        [DllImport("user32.dll")] public static extern IntPtr GetFocus();
        [DllImport("user32.dll")] public static extern IntPtr SetFocus(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(POINT point);
        [DllImport("user32.dll")] public static extern bool IsChild(IntPtr hWndParent, IntPtr hWnd);
        [DllImport("user32.dll")] public static extern uint MapVirtualKey(uint uCode, uint uMapType);
        [DllImport("user32.dll", SetLastError = true)] public static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        public enum DPI_HOSTING_BEHAVIOR { INVALID = -1, DEFAULT = 0, MIXED = 1 }

        [DllImport("user32.dll", SetLastError = true)] public static extern IntPtr SetParent(IntPtr hWndChild, IntPtr hWndNewParent);
        [DllImport("user32.dll", SetLastError = true)] public static extern IntPtr GetParent(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll", SetLastError = true)] public static extern bool MoveWindow(IntPtr hWnd, int X, int Y, int nWidth, int nHeight, bool bRepaint);
        [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr hWnd);
        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "CreateWindowExW")]
        public static extern IntPtr CreateWindowEx(int dwExStyle, string lpClassName, string? lpWindowName, int dwStyle,
            int x, int y, int nWidth, int nHeight, IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);
        [DllImport("user32.dll", SetLastError = true)] public static extern bool DestroyWindow(IntPtr hWnd);
        [DllImport("user32.dll", SetLastError = true, EntryPoint = "GetWindowLongPtrW")] public static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);
        [DllImport("user32.dll", SetLastError = true, EntryPoint = "SetWindowLongPtrW")] public static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);
        [DllImport("user32.dll")] public static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool bRedraw);
        [DllImport("gdi32.dll")] public static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);
        [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr hObject);
        [DllImport("user32.dll")] public static extern DPI_HOSTING_BEHAVIOR SetThreadDpiHostingBehavior(DPI_HOSTING_BEHAVIOR value);
    }
}
