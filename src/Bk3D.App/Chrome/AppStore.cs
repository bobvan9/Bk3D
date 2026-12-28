// Small per-user state files under the app data directory: theme, language,
// idle-tab timeout and per-module keyboard shortcuts. Bk3D_DATA overrides the
// directory so a test profile never touches the real one.

using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bk3D.Editor;

namespace Bk3D.App.Chrome;

internal static class AppStore
{
    public static string Dir =>
        Environment.GetEnvironmentVariable("BK3D_DATA")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Bk3D");

    public static ThemeMode LoadTheme()
    {
        if (!TryReadText("theme.txt", out var text)) return ThemeMode.System;
        return text.Trim() switch
        {
            "light" => ThemeMode.Light,
            "dark" => ThemeMode.Dark,
            _ => ThemeMode.System,
        };
    }

    public static bool SaveTheme(ThemeMode mode) =>
        Write("theme.txt", mode switch
        {
            ThemeMode.Light => "light",
            ThemeMode.Dark => "dark",
            _ => "system",
        });

    public static Lang LoadLanguage()
    {
        // Follow the system UI language until the user picks one.
        if (!TryReadText("lang.txt", out var text))
            return CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh"
                ? Lang.Zh
                : Lang.En;
        return Loc.FromCode(text.Trim());
    }

    public static bool SaveLanguage(Lang lang) => Write("lang.txt", Loc.Code(lang));

    public const int DefaultIdleTabMinutes = 30;
    public const int MaxIdleTabMinutes = 7 * 24 * 60;

    public static int NormalizeIdleTabMinutes(int minutes) =>
        minutes <= 0 ? 0 : Math.Min(minutes, MaxIdleTabMinutes);

    public static int LoadIdleTabMinutes(ModuleKind module)
    {
        if (!TryReadText("idle-tabs.json", out var text)) return DefaultIdleTabMinutes;
        try
        {
            if (JsonNode.Parse(text) is not JsonObject saved) return DefaultIdleTabMinutes;
            return ReadIdleTabMinutes(saved[IdleTabKey(module)]) ?? DefaultIdleTabMinutes;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            AppLog.Warn("AppStore: idle-tabs.json is damaged; defaults used.", ex);
            return DefaultIdleTabMinutes;
        }
    }

    public static bool SaveIdleTabMinutes(IReadOnlyDictionary<ModuleKind, int> minutes)
    {
        var saved = new JsonObject();
        foreach (var module in new[] { ModuleKind.TwoD, ModuleKind.Pdf, ModuleKind.Pic, ModuleKind.ThreeD })
            if (minutes.TryGetValue(module, out var value))
                saved[IdleTabKey(module)] = NormalizeIdleTabMinutes(value);
        return Write("idle-tabs.json", saved.ToJsonString());
    }

    public static Dictionary<ModuleKind, Dictionary<ModuleShortcutAction, HotkeyGesture>> LoadModuleShortcuts()
    {
        if (!TryReadText("shortcuts.json", out var text)) return ModuleShortcuts.CreateDefaults();
        try
        {
            if (JsonNode.Parse(text) is JsonObject saved) return ModuleShortcuts.ParsePayload(saved);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            AppLog.Warn("AppStore: shortcuts.json is damaged; defaults used.", ex);
        }
        return ModuleShortcuts.CreateDefaults();
    }

    public static bool SaveModuleShortcuts(
        IReadOnlyDictionary<ModuleKind, Dictionary<ModuleShortcutAction, HotkeyGesture>> shortcuts)
    {
        var saved = new JsonObject();
        foreach (var module in ModuleShortcuts.ConfigurableModules)
        {
            shortcuts.TryGetValue(module, out var source);
            var normalized = ModuleShortcuts.Normalize(module, source);
            var group = new JsonObject();
            foreach (var action in ModuleShortcuts.ActionsFor(module))
                group[ModuleShortcuts.ActionKey(action)] = normalized[action].Format();
            saved[ModuleShortcuts.ModuleKey(module)] = group;
        }
        return Write("shortcuts.json", saved.ToJsonString());
    }

    private static string IdleTabKey(ModuleKind module) => module switch
    {
        ModuleKind.TwoD => "2d",
        ModuleKind.Pdf => "pdf",
        ModuleKind.Pic => "pic",
        ModuleKind.ThreeD => "3d",
        _ => module.ToString(),
    };

    private static int? ReadIdleTabMinutes(JsonNode? node)
    {
        if (node is not JsonValue value) return null;
        if (value.TryGetValue<int>(out var minutes)) return NormalizeIdleTabMinutes(minutes);
        if (value.TryGetValue<double>(out var number) && double.IsFinite(number))
            return NormalizeIdleTabMinutes((int)Math.Round(Math.Clamp(number, 0, MaxIdleTabMinutes)));
        return null;
    }

    private static bool TryReadText(string name, out string text)
    {
        text = "";
        try
        {
            text = File.ReadAllText(Path.Combine(Dir, name));
            return true;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
        catch (Exception ex)
        {
            AppLog.Warn($"AppStore: could not read {name}; defaults used.", ex);
            return false;
        }
    }

    private static bool Write(string name, string text)
    {
        var temp = Path.Combine(Dir, name + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(temp, text, Encoding.UTF8);
            File.Move(temp, Path.Combine(Dir, name), overwrite: true);
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Error($"AppStore: could not save {name}.", ex);
            try { if (File.Exists(temp)) File.Delete(temp); }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn($"AppStore: temporary file for {name} could not be removed.", cleanup);
            }
            return false;
        }
    }
}
