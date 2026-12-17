using System.Runtime.InteropServices;
using System.Text;

namespace Atlas;

/// <summary>Readable names for any virtual key, for shortcuts the user picks ("Right Ctrl", "F8", "Caps Lock").</summary>
internal static class KeyNames
{
    private static readonly Dictionary<int, string> Known = new()
    {
        [0xA0] = "Left Shift", [0xA1] = "Right Shift", [0xA2] = "Left Ctrl", [0xA3] = "Right Ctrl",
        [0xA4] = "Left Alt", [0xA5] = "Right Alt", [0x5B] = "Left Win", [0x5C] = "Right Win", [0x5D] = "Menu",
        [0x1B] = "Esc", [0x08] = "Backspace", [0x09] = "Tab", [0x0D] = "Enter", [0x20] = "Space",
        [0x13] = "Pause", [0x14] = "Caps Lock", [0x90] = "Num Lock", [0x91] = "Scroll Lock", [0x2C] = "Print Screen",
        [0x21] = "Page Up", [0x22] = "Page Down", [0x23] = "End", [0x24] = "Home",
        [0x25] = "Left", [0x26] = "Up", [0x27] = "Right", [0x28] = "Down", [0x2D] = "Insert", [0x2E] = "Delete",
        [0x6A] = "Num *", [0x6B] = "Num +", [0x6D] = "Num -", [0x6E] = "Num .", [0x6F] = "Num /",
        [0xAD] = "Mute", [0xAE] = "Volume Down", [0xAF] = "Volume Up",
        [0xB0] = "Next Track", [0xB1] = "Previous Track", [0xB2] = "Stop Media", [0xB3] = "Play/Pause",
        [0xA6] = "Browser Back", [0xA7] = "Browser Forward", [0xAA] = "Search", [0xAC] = "Browser Home",
        [0xB4] = "Mail", [0xB6] = "App 1", [0xB7] = "App 2",
    };

    public static string Of(int vk)
    {
        if (Known.TryGetValue(vk, out var name)) return name;
        if (vk is >= 0x70 and <= 0x87) return $"F{vk - 0x6F}";
        if (vk is >= 0x60 and <= 0x69) return $"Num {vk - 0x60}";
        if (vk is >= 0x30 and <= 0x39 or >= 0x41 and <= 0x5A) return ((char)vk).ToString();
        // Punctuation and anything layout-specific: ask Windows for the key's label.
        uint scan = MapVirtualKey((uint)vk, 0 /* MAPVK_VK_TO_VSC */);
        if (scan != 0)
        {
            var sb = new StringBuilder(64);
            if (GetKeyNameText((int)(scan << 16), sb, sb.Capacity) > 0) return sb.ToString();
        }
        return $"Key {vk}";
    }

    /// <summary>Keys you type with: as a dictation key they'd stop typing while Atlas runs.</summary>
    public static bool IsTypingKey(int vk) =>
        vk is 0x08 or 0x09 or 0x0D or 0x20 or (>= 0x30 and <= 0x39) or (>= 0x41 and <= 0x5A) or (>= 0x60 and <= 0x6F) or (>= 0xBA and <= 0xC0) or (>= 0xDB and <= 0xDF) or 0xE2;

    [DllImport("user32.dll")] private static extern uint MapVirtualKey(uint code, uint mapType);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetKeyNameText(int lParam, StringBuilder name, int size);
}
