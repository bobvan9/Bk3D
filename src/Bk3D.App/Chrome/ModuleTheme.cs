// The Bk3D accent: a pastel wash for the title bar, ribbon, status bar and
// window tabs, plus a matching darker ink for labels. Kept faint on purpose so
// the workspace stays recognisable without loud colour.

using System.Drawing;

namespace Bk3D.App.Chrome;

internal enum ModuleKind
{
    ThreeD,
}

internal static class ModuleTheme
{
    // Light theme: soft pastel backdrop with readable ink on top (contrast >= 4.5:1).
    private static readonly Color[] LightSoft =
    {
        Color.FromArgb(0xe6, 0xde, 0xf8), // 3D — lavender
    };

    private static readonly Color[] LightInk =
    {
        Color.FromArgb(0x4f, 0x36, 0x9e),
    };

    // Dark theme: muted low-luminance backdrop with light ink on top.
    private static readonly Color[] DarkSoft =
    {
        Color.FromArgb(0x34, 0x2e, 0x4f),
    };

    private static readonly Color[] DarkInk =
    {
        Color.FromArgb(0xc6, 0xb4, 0xfa),
    };

    private const float LightAppMix = 0.46f;
    private const float DarkAppMix = 0.30f;
    private const float LightChromeMix = 0.36f;
    private const float DarkChromeMix = 0.26f;

    public static Color Soft(ModuleKind kind, bool dark) =>
        (dark ? DarkSoft : LightSoft)[(int)kind];

    public static Color Ink(ModuleKind kind, bool dark) =>
        (dark ? DarkInk : LightInk)[(int)kind];

    /// <summary>Linear channel blend; t=0 is a, t=1 is b.</summary>
    public static Color Mix(Color a, Color b, float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        static int Ch(int x, int y, float k) => (int)Math.Round(x + (y - x) * k);
        return Color.FromArgb(Ch(a.R, b.R, t), Ch(a.G, b.G, t), Ch(a.B, b.B, t));
    }

    /// <summary>Washes a neutral surface with the 3D accent colour.</summary>
    public static Color Surface(Color surface, ModuleKind kind, bool dark, bool chrome = false)
    {
        var mix = dark
            ? (chrome ? DarkChromeMix : DarkAppMix)
            : (chrome ? LightChromeMix : LightAppMix);
        return Mix(surface, Soft(kind, dark), mix);
    }

    private static readonly object UiGate = new();
    private static readonly Dictionary<(UiTheme Source, ModuleKind Kind), UiTheme> UiCache = new();

    /// <summary>The app palette tinted for the 3D workspace (based on the active app theme).</summary>
    public static UiTheme Ui(ModuleKind kind) => Ui(kind, ThemeManager.Active);

    /// <summary>A tinted copy of the given palette; the source palette is never modified.</summary>
    public static UiTheme Ui(ModuleKind kind, UiTheme source)
    {
        lock (UiGate)
        {
            if (UiCache.TryGetValue((source, kind), out var cached)) return cached;
            var dark = source.IsDark;
            var tinted = source.ShallowCopy();
            tinted.BgApp = Surface(source.BgApp, kind, dark);
            tinted.BgChrome = Surface(source.BgChrome, kind, dark, chrome: true);
            tinted.BgHover = Mix(source.BgHover, Soft(kind, dark), dark ? 0.22f : 0.35f);
            tinted.BgActive = Mix(source.BgActive, Soft(kind, dark), dark ? 0.28f : 0.40f);
            if (UiCache.Count > 32) UiCache.Clear();
            UiCache[(source, kind)] = tinted;
            return tinted;
        }
    }
}
