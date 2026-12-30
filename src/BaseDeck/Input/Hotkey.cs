using System.Globalization;
using System.Runtime.InteropServices;

namespace BaseDeck.Input;

/// <summary>The numbers are Windows' own (MOD_ALT, MOD_CONTROL, MOD_SHIFT).</summary>
[Flags]
internal enum HotkeyModifiers { None = 0, Alt = 1, Ctrl = 2, Shift = 4 }

/// <summary>Keys that do something in BaseDeck whichever program is in front, like "Ctrl+Alt+M".</summary>
/// <param name="Key">Windows' virtual key code.</param>
internal readonly record struct Hotkey(HotkeyModifiers Modifiers, int Key)
{
    private const int F1 = 0x70, F4 = 0x73, F12 = 0x7B, F13 = 0x7C, F24 = 0x87, Num0 = 0x60, Num9 = 0x69;

    /// <summary>The keys that can be used, by the name they have in the settings file and on screen. Each means the same on every keyboard.</summary>
    private static readonly Dictionary<int, string> Names = new(
        Enumerable.Range('A', 26).Concat(Enumerable.Range('0', 10)).Select(k => KeyValuePair.Create(k, ((char)k).ToString()))
        .Concat(Enumerable.Range(1, 24).Select(n => KeyValuePair.Create(F1 + n - 1, "F" + n.ToString(CultureInfo.InvariantCulture))))
        .Concat(Enumerable.Range(0, 10).Select(n => KeyValuePair.Create(Num0 + n, "Num" + n.ToString(CultureInfo.InvariantCulture))))
        .Concat(new Dictionary<int, string>
        {
            [0x20] = "Space", [0x21] = "PageUp", [0x22] = "PageDown", [0x23] = "End", [0x24] = "Home", [0x25] = "Left", [0x26] = "Up", [0x27] = "Right", [0x28] = "Down",
            [0x2D] = "Insert", [0x2E] = "Delete", [0x6A] = "NumMultiply", [0x6B] = "NumPlus", [0x6D] = "NumMinus", [0x6F] = "NumDivide",
            [0xBB] = "Plus", [0xBC] = "Comma", [0xBD] = "Minus", [0xBE] = "Period",
        }));

    /// <summary>Why these keys can't be a hotkey, for the user; null when they can.</summary>
    public string? Problem
    {
        get
        {
            if (!Names.ContainsKey(Key) || (Modifiers & ~(HotkeyModifiers.Alt | HotkeyModifiers.Ctrl | HotkeyModifiers.Shift)) != 0) return "That key can't be used for a hotkey.";
            if (Key == F12) return "Windows reserves F12.";
            if (this == new Hotkey(HotkeyModifiers.Alt, F4)) return "Alt+F4 closes windows.";
            if (Key is >= F13 and <= F24) return null; // on no usual keyboard, so there is nothing to take away
            if (Key is >= Num0 and <= Num9 && Modifiers.HasFlag(HotkeyModifiers.Shift)) return "Windows turns number pad keys into arrow keys while Shift is held. Leave out Shift.";
            if (Key is >= F1 and < F12) return Modifiers == 0 ? "Hold Ctrl, Alt, or Shift too, so the key keeps working in other apps." : null;
            // One is what other programs use, like Ctrl+C: it would stop working everywhere.
            return System.Numerics.BitOperations.PopCount((uint)Modifiers) < 2 ? "Hold at least two of Ctrl, Alt, and Shift, so shortcuts in other apps keep working." : null;
        }
    }

    /// <summary>What these keys type on this keyboard: Ctrl and Alt together are AltGr, which many languages need for € or @. Null for nothing.</summary>
    public string? Types()
    {
        if (!Modifiers.HasFlag(HotkeyModifiers.Ctrl | HotkeyModifiers.Alt)) return null;
        var state = new byte[256];
        state[0x11] = state[0x12] = state[0xA2] = state[0xA5] = 0x80;
        if (Modifiers.HasFlag(HotkeyModifiers.Shift)) state[0x10] = state[0xA0] = 0x80;
        var text = new char[8];
        // 4: leaves alone what the keyboard remembers, such as an accent waiting for its letter.
        int n = ToUnicodeEx((uint)Key, MapVirtualKeyW((uint)Key, 0), state, text, text.Length, 4, GetKeyboardLayout(0));
        return n > 0 && !char.IsControl(text[0]) && !char.IsWhiteSpace(text[0]) ? new string(text, 0, n) : null;
    }

    public override string ToString() =>
        (Modifiers.HasFlag(HotkeyModifiers.Ctrl) ? "Ctrl+" : "") + (Modifiers.HasFlag(HotkeyModifiers.Alt) ? "Alt+" : "") + (Modifiers.HasFlag(HotkeyModifiers.Shift) ? "Shift+" : "")
        + (Names.TryGetValue(Key, out var name) ? name : $"0x{Key:X2}");

    /// <summary>False for anything that isn't a usable hotkey, such as a line in the settings file that was edited by hand.</summary>
    public static bool TryParse(string? text, out Hotkey hotkey)
    {
        hotkey = default;
        var parts = (text ?? "").Split('+', StringSplitOptions.TrimEntries);
        var modifiers = HotkeyModifiers.None;
        foreach (var p in parts[..^1])
        {
            HotkeyModifiers? m = p.ToLowerInvariant() switch { "ctrl" or "control" => HotkeyModifiers.Ctrl, "alt" => HotkeyModifiers.Alt, "shift" => HotkeyModifiers.Shift, _ => null };
            if (m == null || modifiers.HasFlag(m.Value)) return false;
            modifiers |= m.Value;
        }
        var key = Names.FirstOrDefault(n => n.Value.Equals(parts[^1], StringComparison.OrdinalIgnoreCase));
        if (key.Value == null) return false;
        hotkey = new(modifiers, key.Key);
        return hotkey.Problem == null;
    }

    [DllImport("user32.dll")] private static extern uint MapVirtualKeyW(uint code, uint type);
    [DllImport("user32.dll")] private static extern IntPtr GetKeyboardLayout(uint thread);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int ToUnicodeEx(uint key, uint scan, byte[] state, [Out] char[] text, int length, uint flags, IntPtr layout);
}
