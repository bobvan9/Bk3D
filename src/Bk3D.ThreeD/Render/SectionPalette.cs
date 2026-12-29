// The colours that tell the three orthogonal section planes apart. Both the renderer's cut
// faces and the Section View panel use the same palette slot, selected by the dominant normal
// axis of the plane, so a plane's colour in the viewport matches its controls in the panel.

namespace Bk3D.ThreeD.Render;

/// <summary>The exact cut-face triangles (9 floats per triangle) of one section plane.</summary>
public sealed record SectionCapGroup(SectionPlane Plane, float[] Triangles);

public static class SectionPalette
{
    public const int AxisX = 0;
    public const int AxisY = 1;
    public const int AxisZ = 2;

    public static int AxisOf(SectionPlane plane) => AxisOf(plane.Normal);

    public static int AxisOf(Vec3 normal)
    {
        var ax = Math.Abs(normal.X);
        var ay = Math.Abs(normal.Y);
        var az = Math.Abs(normal.Z);
        if (az >= ax && az >= ay) return AxisZ;
        return ay >= ax ? AxisY : AxisX;
    }

    public static string TokenOf(int axis) => axis switch
    {
        AxisX => "--axis-x",
        AxisY => "--axis-y",
        _ => "--axis-z",
    };

    public static string TokenOf(SectionPlane plane) => TokenOf(AxisOf(plane));

    public static double[] ColorOf(RenderTheme theme, int axis) => axis switch
    {
        AxisX => theme.CapX,
        AxisY => theme.CapY,
        _ => theme.CapZ,
    };

    public static double[] ColorOf(RenderTheme theme, SectionPlane plane) => ColorOf(theme, AxisOf(plane));
}
