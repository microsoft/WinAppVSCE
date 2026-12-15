using System.Runtime.InteropServices;

namespace Surface;

/// <summary>
/// BB VS1: once the reparented render window has keyboard focus, keystrokes go to this process's queue and the IDE
/// never sees them, so its shortcuts (Ctrl+S, Alt+F, F5, Esc…) stop working. A thread message hook swallows IDE
/// shortcuts aimed at the render window and posts them to the IDE parent window as <see cref="MessageName"/>
/// (wParam = virtual key | <see cref="SysKeyFlag"/>, lParam = the render window). The IDE returns focus to the
/// editor and replays the key there. Text-editing keys stay in the preview so its controls remain usable.
/// </summary>
internal static partial class KeyboardForwarder
{
    // Must match SurfaceHwndHost.ForwardKeyMessageName in the VS extension.
    internal const string MessageName = "WinUIXamlPreview.ForwardKey";
    internal const int SysKeyFlag = 0x10000;

    private static Func<IntPtr>? s_renderHwnd;
    private static Func<bool>? s_hasOpenFlyout;
    private static HookProc? s_proc; // rooted: the hook calls it for the life of the process
    private static uint s_message;

    /// <summary>Install on the UI thread (the thread that owns the render window).</summary>
    internal static void Install(Func<IntPtr> renderHwnd, Func<bool>? hasOpenFlyout = null)
    {
        if (s_proc != null)
        {
            return;
        }

        s_renderHwnd = renderHwnd;
        s_hasOpenFlyout = hasOpenFlyout;
        s_message = RegisterWindowMessage(MessageName);
        s_proc = GetMsgProc;
        if (s_message == 0 || SetWindowsHookEx(WH_GETMESSAGE, s_proc, IntPtr.Zero, GetCurrentThreadId()) == IntPtr.Zero)
        {
            App.Log($"KeyboardForwarder: install failed ({Marshal.GetLastWin32Error()}); IDE shortcuts won't reach the IDE from the preview.");
        }
    }

    private static IntPtr GetMsgProc(int code, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (code >= 0 && wParam == (IntPtr)PM_REMOVE)
            {
                var msg = Marshal.PtrToStructure<MSG>(lParam);
                if ((msg.message == WM_KEYDOWN || msg.message == WM_SYSKEYDOWN) && TryForward(msg))
                {
                    msg.message = WM_NULL;
                    Marshal.StructureToPtr(msg, lParam, false);
                }
            }
        }
        catch
        {
            // never break the message loop
        }

        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    private static bool TryForward(MSG msg)
    {
        var root = s_renderHwnd?.Invoke() ?? IntPtr.Zero;
        if (root == IntPtr.Zero || (msg.hwnd != root && !IsChild(root, msg.hwnd)))
        {
            return false;
        }

        if ((GetWindowLongPtr(root, GWL_STYLE).ToInt64() & WS_CHILD) == 0)
        {
            return false; // not hosted in the IDE
        }

        var parent = GetAncestor(root, GA_PARENT);
        int vk = (int)msg.wParam & 0xFFFF;
        // Let Escape dismiss/cancel our own Zoom/Size/Actions flyouts inside WinUI instead of
        // returning focus to VS (which would light-dismiss the flyout and commit on close).
        if (vk == VK_ESCAPE && s_hasOpenFlyout?.Invoke() == true)
        {
            return false;
        }
        bool ctrl = GetKeyState(VK_CONTROL) < 0;
        bool alt = msg.message == WM_SYSKEYDOWN || GetKeyState(VK_MENU) < 0;
        if (parent == IntPtr.Zero || !ShouldForward(vk, ctrl, alt))
        {
            return false;
        }

        var flags = msg.message == WM_SYSKEYDOWN ? SysKeyFlag : 0;
        return PostMessage(parent, s_message, (IntPtr)(vk | flags), root);
    }

    private const int WH_GETMESSAGE = 3;
    private const int PM_REMOVE = 1;
    private const uint WM_NULL = 0, WM_KEYDOWN = 0x0100, WM_SYSKEYDOWN = 0x0104;
    private const int GWL_STYLE = -16;
    private const long WS_CHILD = 0x40000000L;
    private const uint GA_PARENT = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public int ptX;
        public int ptY;
    }

    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessage(string lpString);
    [DllImport("user32.dll")] private static extern bool IsChild(IntPtr hWndParent, IntPtr hWnd);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);
    [DllImport("user32.dll")] private static extern short GetKeyState(int nVirtKey);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);
}
