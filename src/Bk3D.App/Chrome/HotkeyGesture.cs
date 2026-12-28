// Keyboard shortcut model shared by Options, local storage and the workspace.

using System.Globalization;

namespace Bk3D.App.Chrome;

/// <summary>Modifier flags (RegisterHotKey MOD_*) plus a virtual-key code.</summary>
internal readonly record struct HotkeyGesture(uint Modifiers, uint Key)
{
    public const uint ModAlt = 0x1;
    public const uint ModControl = 0x2;
    public const uint ModShift = 0x4;
    public const uint ModWin = 0x8;

    private static readonly Dictionary<string, uint> NamedKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Space"] = 0x20, ["Tab"] = 0x09, ["Enter"] = 0x0D, ["Backspace"] = 0x08,
        ["Insert"] = 0x2D, ["Delete"] = 0x2E, ["Home"] = 0x24, ["End"] = 0x23,
        ["PageUp"] = 0x21, ["PageDown"] = 0x22,
        ["Left"] = 0x25, ["Up"] = 0x26, ["Right"] = 0x27, ["Down"] = 0x28,
        ["PrintScreen"] = 0x2C, ["Pause"] = 0x13, ["ScrollLock"] = 0x91,
        ["Num0"] = 0x60, ["Num1"] = 0x61, ["Num2"] = 0x62, ["Num3"] = 0x63, ["Num4"] = 0x64,
        ["Num5"] = 0x65, ["Num6"] = 0x66, ["Num7"] = 0x67, ["Num8"] = 0x68, ["Num9"] = 0x69,
        [";"] = 0xBA, ["="] = 0xBB, [","] = 0xBC, ["-"] = 0xBD, ["."] = 0xBE, ["/"] = 0xBF,
        ["`"] = 0xC0, ["["] = 0xDB, ["\\"] = 0xDC, ["]"] = 0xDD, ["'"] = 0xDE,
    };

    private static readonly Dictionary<uint, string> KeyNames =
        NamedKeys.ToDictionary(p => p.Value, p => char.IsLetter(p.Key[0]) ? char.ToUpperInvariant(p.Key[0]) + p.Key[1..] : p.Key);

    public bool IsEmpty => Key == 0;

    /// <summary>
    /// RegisterHotKey accepts it: a known non-modifier key plus Ctrl, Alt or Win.
    /// Shift alone is rejected because Shift+letter would swallow normal typing.
    /// </summary>
    public bool IsValid => Key != 0 && (Modifiers & (ModAlt | ModControl | ModWin)) != 0 && !IsModifierKey(Key) && KeyName(Key) != null;

    public string Format()
    {
        var parts = new List<string>(5);
        if ((Modifiers & ModControl) != 0) parts.Add("Ctrl");
        if ((Modifiers & ModAlt) != 0) parts.Add("Alt");
        if ((Modifiers & ModShift) != 0) parts.Add("Shift");
        if ((Modifiers & ModWin) != 0) parts.Add("Win");
        parts.Add(KeyName(Key) ?? Key.ToString("X2", CultureInfo.InvariantCulture));
        return string.Join("+", parts);
    }

    public static bool TryParse(string? text, out HotkeyGesture gesture)
    {
        gesture = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var parts = text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return false;
        uint mods = 0;
        for (var i = 0; i < parts.Length - 1; i++)
        {
            switch (parts[i].ToUpperInvariant())
            {
                case "CTRL":
                case "CONTROL":
                    mods |= ModControl;
                    break;
                case "ALT":
                    mods |= ModAlt;
                    break;
                case "SHIFT":
                    mods |= ModShift;
                    break;
                case "WIN":
                case "WINDOWS":
                    mods |= ModWin;
                    break;
                default:
                    return false;
            }
        }
        var key = ParseKey(parts[^1]);
        if (key == 0) return false;
        var g = new HotkeyGesture(mods, key);
        if (!g.IsValid) return false;
        gesture = g;
        return true;
    }

    public static uint FromModifierKeys(System.Windows.Input.ModifierKeys mods)
    {
        uint bits = 0;
        if ((mods & System.Windows.Input.ModifierKeys.Control) != 0) bits |= ModControl;
        if ((mods & System.Windows.Input.ModifierKeys.Alt) != 0) bits |= ModAlt;
        if ((mods & System.Windows.Input.ModifierKeys.Shift) != 0) bits |= ModShift;
        if ((mods & System.Windows.Input.ModifierKeys.Windows) != 0) bits |= ModWin;
        return bits;
    }

    public static bool IsModifierKey(uint vk) =>
        vk is 0x10 or 0x11 or 0x12 or 0x5B or 0x5C || vk is >= 0xA0 and <= 0xA5;

    internal static string? KeyName(uint key)
    {
        if (key is >= 0x41 and <= 0x5A) return ((char)key).ToString();
        if (key is >= 0x30 and <= 0x39) return ((char)key).ToString();
        if (key is >= 0x70 and <= 0x87) return "F" + (key - 0x70 + 1).ToString(CultureInfo.InvariantCulture);
        return KeyNames.TryGetValue(key, out var name) ? name : null;
    }

    private static uint ParseKey(string token)
    {
        if (token.Length == 1)
        {
            var c = char.ToUpperInvariant(token[0]);
            if (c is >= 'A' and <= 'Z') return c;
            if (c is >= '0' and <= '9') return c;
        }
        if (token.Length is 2 or 3 && (token[0] is 'F' or 'f') &&
            int.TryParse(token[1..], NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n is >= 1 and <= 24)
            return (uint)(0x70 + n - 1);
        return NamedKeys.TryGetValue(token, out var vk) ? vk : 0;
    }
}
