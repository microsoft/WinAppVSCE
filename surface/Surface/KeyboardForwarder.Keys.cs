namespace Surface;

internal static partial class KeyboardForwarder
{
    private const int VK_BACK = 0x08, VK_TAB = 0x09, VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12, VK_ESCAPE = 0x1B;
    private const int VK_END = 0x23, VK_HOME = 0x24, VK_LEFT = 0x25, VK_UP = 0x26, VK_RIGHT = 0x27, VK_DOWN = 0x28;
    private const int VK_INSERT = 0x2D, VK_DELETE = 0x2E, VK_LWIN = 0x5B, VK_RWIN = 0x5C, VK_F1 = 0x70, VK_F24 = 0x87;
    private const int VK_LSHIFT = 0xA0, VK_RMENU = 0xA5;

    /// <summary>Whether a key-down belongs to the IDE rather than the previewed controls.</summary>
    internal static bool ShouldForward(int vk, bool ctrl, bool alt)
    {
        if (vk is VK_SHIFT or VK_CONTROL or VK_MENU or VK_LWIN or VK_RWIN || (vk >= VK_LSHIFT && vk <= VK_RMENU))
        {
            return false; // decide on the chord's real key
        }

        if (vk == VK_ESCAPE || (vk >= VK_F1 && vk <= VK_F24))
        {
            return true;
        }

        if (ctrl && alt)
        {
            return false; // AltGr types characters on many layouts
        }

        if (alt)
        {
            return vk != VK_TAB; // Alt+Tab belongs to the shell
        }

        if (ctrl)
        {
            // Clipboard, undo and caret movement keep working inside a previewed TextBox.
            return vk is not ('A' or 'C' or 'V' or 'X' or 'Y' or 'Z' or VK_BACK or VK_DELETE or VK_INSERT
                or VK_LEFT or VK_RIGHT or VK_UP or VK_DOWN or VK_HOME or VK_END);
        }

        return false;
    }
}
