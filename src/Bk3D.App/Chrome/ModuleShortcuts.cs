// The 3D workspace's keyboard shortcuts, shared by Options, local storage and
// roaming. Defaults are always valid.

using System.Text.Json.Nodes;

namespace Bk3D.App.Chrome;

internal enum ModuleShortcutAction
{
    Undo,
    Redo,
    Save,
    SaveAs,
}

internal static class ModuleShortcuts
{
    public static readonly ModuleKind[] ConfigurableModules =
    {
        ModuleKind.ThreeD,
    };

    private static readonly ModuleShortcutAction[] AllActions =
    {
        ModuleShortcutAction.Undo, ModuleShortcutAction.Redo, ModuleShortcutAction.Save, ModuleShortcutAction.SaveAs,
    };

    public static IReadOnlyList<ModuleShortcutAction> ActionsFor(ModuleKind module) => AllActions;

    public static HotkeyGesture Default(ModuleKind module, ModuleShortcutAction action) => action switch
    {
        ModuleShortcutAction.Undo => new HotkeyGesture(HotkeyGesture.ModControl, 0x5A),
        ModuleShortcutAction.Redo => new HotkeyGesture(HotkeyGesture.ModControl, 0x59),
        ModuleShortcutAction.Save => new HotkeyGesture(HotkeyGesture.ModControl, 0x53),
        ModuleShortcutAction.SaveAs => new HotkeyGesture(HotkeyGesture.ModControl | HotkeyGesture.ModShift, 0x53),
        _ => default,
    };

    public static string Label(ModuleShortcutAction action) => action switch
    {
        ModuleShortcutAction.Undo => "Undo",
        ModuleShortcutAction.Redo => "Redo",
        ModuleShortcutAction.Save => "Save",
        ModuleShortcutAction.SaveAs => "Save as",
        _ => "",
    };

    public static string ModuleKey(ModuleKind module) => "3d";

    public static string ActionKey(ModuleShortcutAction action) =>
        action == ModuleShortcutAction.SaveAs ? "saveAs" : action.ToString().ToLowerInvariant();

    public static Dictionary<ModuleKind, Dictionary<ModuleShortcutAction, HotkeyGesture>> CreateDefaults()
    {
        var map = new Dictionary<ModuleKind, Dictionary<ModuleShortcutAction, HotkeyGesture>>();
        foreach (var module in ConfigurableModules)
        {
            var actions = new Dictionary<ModuleShortcutAction, HotkeyGesture>();
            foreach (var action in ActionsFor(module)) actions[action] = Default(module, action);
            map[module] = actions;
        }
        return map;
    }

    /// <summary>Returns a complete, valid and collision-free set for the 3D workspace; bad entries fall back to defaults.</summary>
    public static Dictionary<ModuleShortcutAction, HotkeyGesture> Normalize(
        ModuleKind module, IReadOnlyDictionary<ModuleShortcutAction, HotkeyGesture>? saved)
    {
        var actions = ActionsFor(module);
        var result = new Dictionary<ModuleShortcutAction, HotkeyGesture>();
        var used = new HashSet<HotkeyGesture>();
        foreach (var action in actions)
        {
            var candidate = saved != null && saved.TryGetValue(action, out var gesture) && gesture.IsValid
                ? gesture
                : Default(module, action);
            if (!used.Add(candidate))
            {
                candidate = Default(module, action);
                if (!used.Add(candidate))
                {
                    foreach (var alt in actions)
                    {
                        var fallback = Default(module, alt);
                        if (used.Add(fallback))
                        {
                            candidate = fallback;
                            break;
                        }
                    }
                }
            }
            result[action] = candidate;
        }
        return result;
    }

    public static Dictionary<string, string> ToPayload(
        IReadOnlyDictionary<ModuleShortcutAction, HotkeyGesture> shortcuts)
    {
        var result = new Dictionary<string, string>();
        foreach (var action in AllActions)
            if (shortcuts.TryGetValue(action, out var gesture) && gesture.IsValid)
                result[ActionKey(action)] = gesture.Format();
        return result;
    }

    public static Dictionary<ModuleKind, Dictionary<string, string>> PayloadForAll(
        IReadOnlyDictionary<ModuleKind, Dictionary<ModuleShortcutAction, HotkeyGesture>> shortcuts)
    {
        var result = new Dictionary<ModuleKind, Dictionary<string, string>>();
        foreach (var module in ConfigurableModules)
        {
            shortcuts.TryGetValue(module, out var source);
            result[module] = ToPayload(Normalize(module, source));
        }
        return result;
    }

    public static bool TryGetGesture(Keys keyData, out HotkeyGesture gesture)
    {
        uint mods = 0;
        if ((keyData & Keys.Control) != 0) mods |= HotkeyGesture.ModControl;
        if ((keyData & Keys.Alt) != 0) mods |= HotkeyGesture.ModAlt;
        if ((keyData & Keys.Shift) != 0) mods |= HotkeyGesture.ModShift;
        var key = keyData & Keys.KeyCode;
        gesture = new HotkeyGesture(mods, (uint)key);
        return gesture.IsValid;
    }

    public static bool Matches(HotkeyGesture gesture, Keys keyData) =>
        TryGetGesture(keyData, out var pressed) && pressed == gesture;

    public static bool Matches(
        IReadOnlyDictionary<ModuleShortcutAction, HotkeyGesture> shortcuts,
        ModuleShortcutAction action, Keys keyData) =>
        shortcuts.TryGetValue(action, out var gesture) && Matches(gesture, keyData);

    public static Dictionary<ModuleKind, Dictionary<ModuleShortcutAction, HotkeyGesture>> ParsePayload(
        JsonObject payload)
    {
        var map = new Dictionary<ModuleKind, Dictionary<ModuleShortcutAction, HotkeyGesture>>();
        foreach (var module in ConfigurableModules)
        {
            var raw = new Dictionary<ModuleShortcutAction, HotkeyGesture>();
            if (payload[ModuleKey(module)] is JsonObject group)
            {
                foreach (var action in ActionsFor(module))
                {
                    var text = group[ActionKey(action)] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
                    if (HotkeyGesture.TryParse(text, out var gesture)) raw[action] = gesture;
                }
            }
            map[module] = Normalize(module, raw);
        }
        return map;
    }
}
