// Colour and stroke-weight accents for the ribbon command icons. The literal
// glyphs stay currentColor so menus, trees and chrome keep their single-ink
// look; the ribbon adds a semantic palette plus one tone letter per shape.

using Bk3D.App.Chrome;

namespace Bk3D.App.ThreeD;

internal static class ThreeDIconStyle
{
    /// <summary>Lighter weight for the 30px ribbon icons (about 1.25px on screen).</summary>
    public const float RibbonLargeStrokeScale = 0.4f;

    private static readonly SvgIconPalette LightPalette = new(
        Blue: Color.FromArgb(0x25, 0x63, 0xEB),
        Teal: Color.FromArgb(0x0E, 0x8C, 0x86),
        Amber: Color.FromArgb(0xC4, 0x74, 0x0B),
        Violet: Color.FromArgb(0x7A, 0x4D, 0xD8),
        Rose: Color.FromArgb(0xC9, 0x42, 0x7A),
        Green: Color.FromArgb(0x25, 0x8A, 0x55));

    private static readonly SvgIconPalette DarkPalette = new(
        Blue: Color.FromArgb(0x7E, 0xB2, 0xFF),
        Teal: Color.FromArgb(0x4C, 0xD0, 0xC4),
        Amber: Color.FromArgb(0xF2, 0xB2, 0x5C),
        Violet: Color.FromArgb(0xB7, 0x9B, 0xFF),
        Rose: Color.FromArgb(0xF5, 0x8C, 0xB6),
        Green: Color.FromArgb(0x66, 0xD8, 0xA0));

    public static SvgIconPalette PaletteFor(UiTheme theme) => theme.IsDark ? DarkPalette : LightPalette;

    // One tone per SVG shape in document order:
    // b blue, t teal, a amber, v violet, r rose, g green, . caller ink.
    private static readonly Dictionary<string, string> Tones = new(StringComparer.Ordinal)
    {
        // Position
        ["centerOrigin"] = "baa",
        ["alignToXy"] = "ba",
        ["rotate"] = "abt",
        // Scale
        ["scaleUp"] = "baa",
        ["scaleDown"] = "baa",
        ["scale"] = "baaa",
        // Appearance
        ["material"] = "abt",
        ["appearance"] = "vratb",
        // Datum
        ["datumPlane"] = "aab",
        ["datumAxis"] = "bat",
        ["datumPoint"] = "rra",
        ["datumDefault"] = "abbb",
        // Measure
        ["measure"] = "ba",
        ["quickMeasure"] = "btarr",
        ["envelopeBox"] = "bta",
        ["measurePointToPoint"] = "bba",
        ["measurePointToLine"] = "bba",
        ["measurePointToFace"] = "bba",
        ["measureLineToLine"] = "bta",
        ["measureLineToFace"] = "bta",
        ["measureFaceToFace"] = "btaa",
        ["measureRadius"] = "bbaa",
        ["measureDiameter"] = "baa",
        ["measureAngle"] = "btaa",
        // Analysis
        ["massProperties"] = "vaa",
        ["sectionView"] = "btar",
        // Navigate
        ["zoomFit"] = "ba",
        ["zoomIn"] = "bbaa",
        ["zoomOut"] = "bba",
        ["previousView"] = "bta",
        // Orientation
        ["normalTo"] = "ba",
        ["viewFront"] = "bta",
        ["viewBack"] = "btat",
        ["viewLeft"] = "btaa",
        ["viewRight"] = "bta",
        ["viewTop"] = "bta",
        ["viewBottom"] = "bbta",
        ["viewIso"] = "bta",
        // Display
        ["shadedEdges"] = "bta",
        ["shaded"] = "bta",
        ["wireframe"] = "btav",
        ["hiddenRemoved"] = "bta",
        ["hiddenVisible"] = "btav",
        ["perspective"] = "ba",
        // Components, structure and assembly
        ["part"] = "bta",
        ["eye"] = "ba",
        ["assembly"] = "btabta",
        ["chevronDown"] = "v",
        ["chevronRight"] = "v",
        ["chevronLeft"] = "v",
    };

    public static string? TonesFor(string? icon)
    {
        if (string.IsNullOrEmpty(icon)) return null;
        var name = icon.StartsWith("3d:", StringComparison.Ordinal) ? icon[3..] : icon;
        return Tones.GetValueOrDefault(name);
    }
}
