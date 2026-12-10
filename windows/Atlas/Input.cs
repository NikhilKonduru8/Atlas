using System.Runtime.InteropServices;
using static Atlas.Native;

namespace Atlas;

/// <summary>
/// Mouse and keyboard actions via SendInput. Points are physical screen pixels.
/// Every event is tagged so Atlas's own hotkey hook ignores what Atlas types.
/// </summary>
internal static class Input
{
    public enum Button { Left, Right, Middle }

    private static readonly int InputSize = Marshal.SizeOf<INPUT>();

    public static POINT CursorPosition => CursorPos();

    // ── Keyboard primitives ───────────────────────────────────────────────

    private static readonly HashSet<int> ExtendedKeys =
    [
        0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27, 0x28, // PgUp PgDn End Home arrows
        0x2D, 0x2E, // Insert Delete
        0x5B, 0x5C, 0x5D, // Win keys, Apps
        0xA3, 0xA5, // RCtrl RAlt
        0x6F, 0x90, 0x2C, // Numpad /, NumLock, PrintScreen
        0xAD, 0xAE, 0xAF, 0xB0, 0xB1, 0xB2, 0xB3, // media keys
    ];

    private static INPUT KeyInput(int vk, bool down) => new()
    {
        type = INPUT_KEYBOARD,
        U = new InputUnion
        {
            ki = new KEYBDINPUT
            {
                wVk = (ushort)vk,
                wScan = (ushort)MapVirtualKey((uint)vk, 0),
                dwFlags = (down ? 0 : KEYEVENTF_KEYUP) | (ExtendedKeys.Contains(vk) ? KEYEVENTF_EXTENDEDKEY : 0),
                dwExtraInfo = AtlasInputTag,
            },
        },
    };

    private static INPUT UnicodeInput(char ch, bool down) => new()
    {
        type = INPUT_KEYBOARD,
        U = new InputUnion { ki = new KEYBDINPUT { wScan = ch, dwFlags = KEYEVENTF_UNICODE | (down ? 0 : KEYEVENTF_KEYUP), dwExtraInfo = AtlasInputTag } },
    };

    private static void Send(params INPUT[] inputs)
    {
        if (inputs.Length > 0) SendInput((uint)inputs.Length, inputs, InputSize);
    }

    public static void Key(int vk, bool down) => Send(KeyInput(vk, down));

    /// <summary>A harmless key that stops a lone Alt press from opening an app's menu bar.</summary>
    public static void MaskAltMenu() => Send(KeyInput(0xE8, true), KeyInput(0xE8, false));

    /// <summary>Presses modifiers + key and releases them, e.g. Ctrl+V.</summary>
    public static void Chord(IReadOnlyList<int> modifiers, int key)
    {
        var list = new List<INPUT>();
        foreach (var m in modifiers) list.Add(KeyInput(m, true));
        list.Add(KeyInput(key, true));
        list.Add(KeyInput(key, false));
        for (int i = modifiers.Count - 1; i >= 0; i--) list.Add(KeyInput(modifiers[i], false));
        Send([.. list]);
    }

    public static void Paste() => Chord([0xA2], 'V');   // Left Ctrl + V
    public static void Copy() => Chord([0xA2], 'C');

    // ── Mouse ─────────────────────────────────────────────────────────────

    private static INPUT MouseInput(uint flags, int data = 0, int dx = 0, int dy = 0) => new()
    {
        type = INPUT_MOUSE,
        U = new InputUnion { mi = new MOUSEINPUT { dx = dx, dy = dy, mouseData = data, dwFlags = flags, dwExtraInfo = AtlasInputTag } },
    };

    /// <summary>An absolute move over the whole virtual desktop (so it also produces WM_MOUSEMOVE while dragging).</summary>
    private static INPUT AbsoluteMove(POINT p)
    {
        int left = System.Windows.Forms.SystemInformation.VirtualScreen.Left;
        int top = System.Windows.Forms.SystemInformation.VirtualScreen.Top;
        int width = Math.Max(1, System.Windows.Forms.SystemInformation.VirtualScreen.Width - 1);
        int height = Math.Max(1, System.Windows.Forms.SystemInformation.VirtualScreen.Height - 1);
        int nx = (int)Math.Round((p.X - left) * 65535.0 / width);
        int ny = (int)Math.Round((p.Y - top) * 65535.0 / height);
        return MouseInput(MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK, 0, nx, ny);
    }

    public static void Move(POINT p)
    {
        SetCursorPos(p.X, p.Y);
        Send(AbsoluteMove(p));
    }

    public static async Task Click(Button button, int count, POINT? at, IReadOnlyList<int> modifiers)
    {
        var target = at ?? CursorPosition;
        if (at != null)
        {
            Move(target);
            await Task.Delay(40);
        }
        var (down, up) = button switch
        {
            Button.Right => (MOUSEEVENTF_RIGHTDOWN, MOUSEEVENTF_RIGHTUP),
            Button.Middle => (MOUSEEVENTF_MIDDLEDOWN, MOUSEEVENTF_MIDDLEUP),
            _ => (MOUSEEVENTF_LEFTDOWN, MOUSEEVENTF_LEFTUP),
        };
        foreach (var m in modifiers) Key(m, true);
        for (int i = 0; i < Math.Max(1, count); i++)
        {
            Send(MouseInput(down), MouseInput(up));
            await Task.Delay(30);
        }
        for (int i = modifiers.Count - 1; i >= 0; i--) Key(modifiers[i], false);
    }

    public static async Task Drag(POINT start, POINT end, IReadOnlyList<int> modifiers)
    {
        Move(start);
        await Task.Delay(50);
        foreach (var m in modifiers) Key(m, true);
        Send(MouseInput(MOUSEEVENTF_LEFTDOWN));
        const int steps = 20;
        for (int s = 1; s <= steps; s++)
        {
            double t = s / (double)steps;
            var p = new POINT((int)(start.X + (end.X - start.X) * t), (int)(start.Y + (end.Y - start.Y) * t));
            SetCursorPos(p.X, p.Y);
            Send(AbsoluteMove(p));
            await Task.Delay(12);
        }
        Send(MouseInput(MOUSEEVENTF_LEFTUP));
        for (int i = modifiers.Count - 1; i >= 0; i--) Key(modifiers[i], false);
    }

    public static void MouseDown() => Send(MouseInput(MOUSEEVENTF_LEFTDOWN));
    public static void MouseUp() => Send(MouseInput(MOUSEEVENTF_LEFTUP));

    public static void Scroll(string direction, int amount, POINT? at, IReadOnlyList<int> modifiers)
    {
        if (at is { } p) Move(p);
        int notches = Math.Max(1, amount);
        foreach (var m in modifiers) Key(m, true);
        for (int i = 0; i < notches; i++)
        {
            switch (direction.ToLowerInvariant())
            {
                case "up": Send(MouseInput(MOUSEEVENTF_WHEEL, 120)); break;
                case "down": Send(MouseInput(MOUSEEVENTF_WHEEL, -120)); break;
                case "left": Send(MouseInput(MOUSEEVENTF_HWHEEL, -120)); break;
                case "right": Send(MouseInput(MOUSEEVENTF_HWHEEL, 120)); break;
            }
        }
        for (int i = modifiers.Count - 1; i >= 0; i--) Key(modifiers[i], false);
    }

    // ── Typing ────────────────────────────────────────────────────────────

    /// <summary>Types any Unicode text, independent of keyboard layout. Stops promptly when cancelled.</summary>
    /// <remarks>
    /// One character per SendInput call with a few milliseconds between them: several apps (the Windows 11
    /// Notepad, some WinUI/XAML text boxes) garble characters that arrive in one burst. Runs on a background
    /// thread so the pauses are short and precise and the UI stays smooth.
    /// </remarks>
    public static Task Type(string text, CancellationToken token) => Task.Run(() =>
    {
        foreach (var ch in text.Replace("\r\n", "\n"))
        {
            if (token.IsCancellationRequested) return;
            switch (ch)
            {
                case '\n': Chord([], 0x0D); Thread.Sleep(12); continue;
                case '\t': Chord([], 0x09); Thread.Sleep(6); continue;
                case '\r': continue;
            }
            Send(UnicodeInput(ch, true), UnicodeInput(ch, false));
            Thread.Sleep(3);
        }
    }, token);

    // ── Combos ("ctrl+shift+t", "Return", "super") ────────────────────────

    public static async Task<bool> PressCombo(string combo, int repeat = 1, CancellationToken token = default)
    {
        var (mods, key) = ParseCombo(combo);
        if (key == null)
        {
            // A lone modifier ("super" opens Start).
            if (mods.Count == 0) return false;
            key = mods[^1];
            mods.RemoveAt(mods.Count - 1);
        }
        for (int i = 0; i < Math.Clamp(repeat, 1, 100); i++)
        {
            if (token.IsCancellationRequested) break;
            Chord(mods, key.Value);
            await Task.Delay(15);
        }
        return true;
    }

    public static async Task<bool> HoldCombo(string combo, double seconds, CancellationToken token)
    {
        var (mods, key) = ParseCombo(combo);
        var all = new List<int>(mods);
        if (key != null) all.Add(key.Value);
        if (all.Count == 0) return false;
        foreach (var k in all) Key(k, true);
        try { await Task.Delay(TimeSpan.FromSeconds(Math.Min(seconds, 30)), token); }
        catch (OperationCanceledException) { }
        finally { for (int i = all.Count - 1; i >= 0; i--) Key(all[i], false); }
        return true;
    }

    /// <summary>Modifier keys passed as the "text" of click/scroll actions ("shift", "ctrl+shift").</summary>
    public static List<int> ModifierKeys(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        var (mods, _) = ParseCombo(text);
        return mods;
    }

    private static readonly Dictionary<string, int> Named = new(StringComparer.OrdinalIgnoreCase)
    {
        ["return"] = 0x0D, ["enter"] = 0x0D, ["kp_enter"] = 0x0D, ["tab"] = 0x09, ["space"] = 0x20,
        ["backspace"] = 0x08, ["back_space"] = 0x08, ["delete"] = 0x2E, ["del"] = 0x2E, ["forwarddelete"] = 0x2E,
        ["escape"] = 0x1B, ["esc"] = 0x1B, ["insert"] = 0x2D,
        ["left"] = 0x25, ["up"] = 0x26, ["right"] = 0x27, ["down"] = 0x28,
        ["home"] = 0x24, ["end"] = 0x23, ["page_up"] = 0x21, ["pageup"] = 0x21, ["prior"] = 0x21,
        ["page_down"] = 0x22, ["pagedown"] = 0x22, ["next"] = 0x22,
        ["capslock"] = 0x14, ["caps_lock"] = 0x14, ["print"] = 0x2C, ["printscreen"] = 0x2C, ["menu"] = 0x5D,
        ["plus"] = 0xBB, ["minus"] = 0xBD, ["equal"] = 0xBB, ["comma"] = 0xBC, ["period"] = 0xBE, ["slash"] = 0xBF,
        ["semicolon"] = 0xBA, ["apostrophe"] = 0xDE, ["grave"] = 0xC0, ["bracketleft"] = 0xDB, ["bracketright"] = 0xDD, ["backslash"] = 0xDC,
        ["volumeup"] = 0xAF, ["volumedown"] = 0xAE, ["volumemute"] = 0xAD,
        ["xf86audioraisevolume"] = 0xAF, ["xf86audiolowervolume"] = 0xAE, ["xf86audiomute"] = 0xAD,
    };

    public static (List<int> Modifiers, int? Key) ParseCombo(string combo)
    {
        var mods = new List<int>();
        int? key = null;
        var parts = combo.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (combo.EndsWith("++")) parts = [.. parts, "plus"];
        foreach (var raw in parts)
        {
            switch (raw.ToLowerInvariant())
            {
                case "ctrl": case "control": case "cmd": case "command": mods.Add(0xA2); break;
                case "alt": case "option": case "opt": mods.Add(0xA4); break;
                case "shift": mods.Add(0xA0); break;
                case "super": case "win": case "windows": case "meta": mods.Add(0x5B); break;
                default:
                    key = KeyCode(raw) ?? key;
                    break;
            }
        }
        return (mods, key);
    }

    public static int? KeyCode(string name)
    {
        if (Named.TryGetValue(name, out var vk)) return vk;
        if (name.Length >= 2 && (name[0] == 'f' || name[0] == 'F') && int.TryParse(name[1..], out var f) && f is >= 1 and <= 24)
            return 0x70 + f - 1;
        if (name.Length == 1)
        {
            char c = name[0];
            if (c is >= 'a' and <= 'z') return char.ToUpperInvariant(c);
            if (c is >= 'A' and <= 'Z' or >= '0' and <= '9') return c;
            short scan = VkKeyScanEx(c, GetKeyboardLayout(0));
            if (scan != -1) return scan & 0xFF;
        }
        return null;
    }
}
