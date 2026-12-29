// Placement maths for the section planes: a section taken from the exact plane of a
// face, or a base plane kept parallel to XY/XZ/YZ while passing through an axis or a point.

using Bk3D.ThreeD.Kernel;

namespace Bk3D.ThreeD.Render;

public static class SectionPlacement
{
    public const double ParallelTolerance = 1e-5;

    public static bool IsAxisParallel(Vec3 axisDir, Vec3 baseNormal)
    {
        var d = Vec.Normalize(axisDir);
        var n = Vec.Normalize(baseNormal);
        if (Vec.Len(d) < 0.5 || Vec.Len(n) < 0.5) return false;
        return Math.Abs(Vec.Dot(d, n)) <= ParallelTolerance;
    }

    public static SectionPlane Flip(SectionPlane plane) => new(-plane.Normal, -plane.Offset);

    public static bool TryFace(Vec3 origin, Vec3 normal, bool flip, out SectionPlane plane)
    {
        plane = null!;
        if (!Finite(origin) || !Finite(normal)) return false;
        var n = Vec.Normalize(normal);
        if (Vec.Len(n) < 0.5) return false;
        var offset = Vec.Dot(n, origin);
        if (!double.IsFinite(offset)) return false;
        plane = flip ? new SectionPlane(-n, -offset) : new SectionPlane(n, offset);
        return true;
    }

    public static bool TryFromOffset(Vec3 baseNormal, double offset, bool flip, out SectionPlane plane)
    {
        plane = null!;
        var n = Vec.Normalize(baseNormal);
        if (Vec.Len(n) < 0.5 || !double.IsFinite(offset)) return false;
        plane = flip ? new SectionPlane(-n, -offset) : new SectionPlane(n, offset);
        return true;
    }

    public static bool TryParallelThroughPoint(Vec3 point, Vec3 baseNormal, bool flip, out SectionPlane plane)
    {
        plane = null!;
        if (!Finite(point)) return false;
        return TryFromOffset(baseNormal, Vec.Dot(Vec.Normalize(baseNormal), point), flip, out plane);
    }

    public static bool TryParallelThroughAxis(Vec3 axisOrigin, Vec3 axisDir, Vec3 baseNormal, bool flip, out SectionPlane plane)
    {
        plane = null!;
        if (!Finite(axisOrigin) || !IsAxisParallel(axisDir, baseNormal)) return false;
        return TryFromOffset(baseNormal, Vec.Dot(Vec.Normalize(baseNormal), axisOrigin), flip, out plane);
    }

    private static bool Finite(Vec3 v) =>
        double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);
}
