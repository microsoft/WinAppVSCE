#nullable enable

using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using WinUIXamlPreview.Logging;

namespace WinUIXamlPreview.UI
{
    /// <summary>
    /// The reparented surface window shares VS's input queue, so WinUI can pull keyboard focus into its input site when
    /// the preview is shown again (e.g. Ctrl+Tab back to a previewed page) or a new surface window attaches, leaving the
    /// editor without focus. For a short window after either event, focus that lands in the surface without the user
    /// pressing a mouse button is handed back to <see cref="ReclaimFocus"/>. A deliberate click into the preview keeps it.
    /// </summary>
    public partial class PreviewControl
    {
        private static readonly TimeSpan FocusGuardWindow = TimeSpan.FromSeconds(2);
        private DispatcherTimer? _focusGuard;
        private DateTime _focusGuardUntil;
        private bool _focusCheckQueued;

        /// <summary>Returns keyboard focus to the owner (the editor for a margin). Null disables the guard.</summary>
        internal Action? ReclaimFocus { get; set; }

        private void ArmFocusGuard()
        {
            if (ReclaimFocus == null || _disposed)
            {
                return;
            }

            _focusGuardUntil = DateTime.UtcNow + FocusGuardWindow;
            if (_focusGuard == null)
            {
                _focusGuard = new DispatcherTimer(DispatcherPriority.Input, Dispatcher) { Interval = TimeSpan.FromMilliseconds(50) };
                _focusGuard.Tick += OnFocusGuardTick;
            }
            // Clear the "pressed since last call" bits so only presses from now on count as user intent.
            GetAsyncKeyState(VK_LBUTTON);
            GetAsyncKeyState(VK_RBUTTON);
            GetAsyncKeyState(VK_MBUTTON);
            _focusGuard.Start();
            QueueFocusGuardCheck();
        }

        private void StopFocusGuard() => _focusGuard?.Stop();

        /// <summary>Schedules an immediate check on the next dispatcher pump so focus stolen by the surface is
        /// reclaimed before a fast tab switch or keystroke can race the 50 ms polling timer.</summary>
        private void QueueFocusGuardCheck()
        {
            if (_disposed || _focusGuard == null || !_focusGuard.IsEnabled || _focusCheckQueued)
            {
                return;
            }

            _focusCheckQueued = true;
            _ = Dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(() =>
            {
                _focusCheckQueued = false;
                OnFocusGuardTick(null, EventArgs.Empty);
            }));
        }

        private void OnFocusGuardTick(object? sender, EventArgs e)
        {
            if (_disposed || DateTime.UtcNow > _focusGuardUntil || !IsVisible)
            {
                StopFocusGuard();
                return;
            }

            if (MouseButtonPressed())
            {
                StopFocusGuard(); // the user is interacting; whatever gets focus now is theirs
                return;
            }

            var surface = _nativeHost?.SurfaceHwnd ?? IntPtr.Zero;
            var focus = GetFocus();
            if (surface != IntPtr.Zero && focus != IntPtr.Zero && (focus == surface || IsChild(surface, focus)))
            {
                Log.Write("Surface took keyboard focus without a click; returning it to the editor.");
                if (PresentationSource.FromVisual(this) is System.Windows.Interop.HwndSource source)
                {
                    NativeMethods.SetFocus(source.Handle);
                }
            }
            else if (focus != IntPtr.Zero && FocusStrandedInPane(focus, out var strandedTarget))
            {
                // The surface grabbed focus and dropped it between ticks: Win32 focus fell back to the VS window that
                // hosts this pane, but WPF focus landed on no usable element (or stayed inside the preview).
                Log.Write($"Keyboard focus was stranded on {strandedTarget} after the surface attached; returning it to the editor.");
            }
            else
            {
                return;
            }

            try { ReclaimFocus?.Invoke(); } catch (Exception ex) { Log.Write("ReclaimFocus failed: " + ex.Message); }
        }

        private bool FocusStrandedInPane(IntPtr focus, out string target)
        {
            target = string.Empty;
            if (PresentationSource.FromVisual(this) is not System.Windows.Interop.HwndSource source
                || focus != source.Handle)
            {
                return false;
            }

            var focused = System.Windows.Input.Keyboard.FocusedElement;
            if (focused == null)
            {
                target = "<null>";
                return true;
            }

            if (focused is SurfaceHwndHost
                || ReferenceEquals(focused, source.RootVisual)
                || focused is Window
                || focused is System.Windows.Controls.TabItem)
            {
                target = focused.GetType().Name;
                return true;
            }

            if (focused is UIElement ui)
            {
                if (!ui.IsVisible)
                {
                    target = $"hidden {ui.GetType().Name}";
                    return true;
                }

                if (IsVisualDescendantOf(ui, this))
                {
                    target = $"preview:{ui.GetType().Name}";
                    return true;
                }
            }

            return false;
        }

        private static bool IsVisualDescendantOf(DependencyObject? node, DependencyObject ancestor)
        {
            while (node != null)
            {
                if (ReferenceEquals(node, ancestor))
                {
                    return true;
                }

                node = node is System.Windows.Media.Visual || node is System.Windows.Media.Media3D.Visual3D
                    ? System.Windows.Media.VisualTreeHelper.GetParent(node)
                    : null;
            }

            return false;
        }

        private static bool MouseButtonPressed() =>
            (GetAsyncKeyState(VK_LBUTTON) & 0x8001) != 0
            || (GetAsyncKeyState(VK_RBUTTON) & 0x8001) != 0
            || (GetAsyncKeyState(VK_MBUTTON) & 0x8001) != 0;

        /// <summary>BB VS1: an IDE shortcut typed while the preview had focus. Hand focus back to the editor (or this
        /// pane's VS window) and replay the key there; Esc only returns focus.</summary>
        private void OnSurfaceForwardedKey(int vk, bool sysKey)
        {
            if (_disposed)
            {
                return;
            }

            StopFocusGuard();
            if (ReclaimFocus != null)
            {
                try { ReclaimFocus(); } catch (Exception ex) { Log.Write("ReclaimFocus failed: " + ex.Message); }
            }

            var surface = _nativeHost?.SurfaceHwnd ?? IntPtr.Zero;
            var focus = GetFocus();
            if (focus == IntPtr.Zero || (surface != IntPtr.Zero && (focus == surface || IsChild(surface, focus))))
            {
                if (PresentationSource.FromVisual(this) is System.Windows.Interop.HwndSource source)
                {
                    NativeMethods.SetFocus(source.Handle);
                }
            }

            if (vk != VK_ESCAPE)
            {
                SurfaceHwndHost.ReplayKey(vk, sysKey);
            }
        }

        private const int VK_ESCAPE = 0x1B;

        private const int VK_LBUTTON = 0x01;
        private const int VK_RBUTTON = 0x02;
        private const int VK_MBUTTON = 0x04;

        [DllImport("user32.dll")] private static extern IntPtr GetFocus();
        [DllImport("user32.dll")] private static extern bool IsChild(IntPtr hWndParent, IntPtr hWnd);
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
    }
}
