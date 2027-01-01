// User-created reference geometry (datum plane, datum axis and datum point).
// Stored in world millimetres like the rest of the document model.

using System.Text.Json.Serialization;

namespace Bk3D.ThreeD.Model;

public static class DatumKind
{
    public const string Plane = "plane";
    public const string Axis = "axis";
    public const string Point = "point";

    public static bool IsKnown(string? kind) => kind is Plane or Axis or Point;
}

public sealed class DatumEntity
{
    public string Id { get; set; } = "";
    public string Kind { get; set; } = DatumKind.Plane;
    public Vec3 Origin { get; set; }
    /// <summary>Unit normal for a plane or unit direction for an axis; null for a point.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Vec3? Direction { get; set; }
    /// <summary>Optional in-plane x direction hint for a plane.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Vec3? XDirection { get; set; }

    [JsonIgnore]
    public bool IsValid
    {
        get
        {
            if (!DatumKind.IsKnown(Kind) || !DatumGeometry.Finite(Origin)) return false;
            if (Kind == DatumKind.Point) return true;
            return Direction is { } d && DatumGeometry.Finite(d) && Vec.Len(d) > Vec.EPS;
        }
    }

    public DatumEntity Clone() => new()
    {
        Id = Id, Kind = Kind, Origin = Origin, Direction = Direction, XDirection = XDirection,
    };
}

/// <summary>The reference set a part is normally started with: the three origin planes (X-Y, Y-Z,
/// X-Z) and the three origin axes (X, Y, Z). Anything already in the document is left alone, so
/// asking for the default set twice adds nothing.</summary>
public static class DefaultDatums
{
    /// <summary>Normal and in-plane x direction of the three origin planes, in X-Y, Y-Z, X-Z order.</summary>
    public static readonly (Vec3 Normal, Vec3 X)[] Planes =
    {
        (new Vec3(0, 0, 1), new Vec3(1, 0, 0)),
        (new Vec3(1, 0, 0), new Vec3(0, 1, 0)),
        (new Vec3(0, 1, 0), new Vec3(1, 0, 0)),
    };

    /// <summary>Directions of the three origin axes, in X, Y, Z order.</summary>
    public static readonly Vec3[] Axes =
    {
        new(1, 0, 0), new(0, 1, 0), new(0, 0, 1),
    };

    /// <summary>The entities of the default set that the document does not carry yet. They come back
    /// without an id: the caller allocates one as it adds them.</summary>
    public static List<DatumEntity> Missing(IEnumerable<DatumEntity>? existing)
    {
        var have = existing == null
            ? new List<DatumEntity>()
            : existing.Where(d => d.IsValid).ToList();
        var missing = new List<DatumEntity>();
        foreach (var (normal, x) in Planes)
        {
            if (have.Any(d => d.Kind == DatumKind.Plane && IsOriginPlane(d, normal))) continue;
            missing.Add(new DatumEntity
            {
                Kind = DatumKind.Plane, Origin = Vec3.Zero, Direction = normal, XDirection = x,
            });
        }
        foreach (var dir in Axes)
        {
            if (have.Any(d => d.Kind == DatumKind.Axis && IsOriginAxis(d, dir))) continue;
            missing.Add(new DatumEntity { Kind = DatumKind.Axis, Origin = Vec3.Zero, Direction = dir });
        }
        return missing;
    }

    /// <summary>Same plane as the origin plane with that normal: parallel to it and not offset from
    /// the origin.</summary>
    private static bool IsOriginPlane(DatumEntity d, Vec3 normal)
    {
        if (d.Direction is not Vec3 n || Vec.Len(n) < Vec.EPS) return false;
        if (Vec.Len(Vec.Cross(Vec.Normalize(n), normal)) > 1e-6) return false;
        return Math.Abs(Vec.Dot(d.Origin, normal)) <= 1e-6 * (1 + Vec.Len(d.Origin));
    }

    /// <summary>Same line as the origin axis with that direction.</summary>
    private static bool IsOriginAxis(DatumEntity d, Vec3 dir)
    {
        if (d.Direction is not Vec3 n || Vec.Len(n) < Vec.EPS) return false;
        if (Vec.Len(Vec.Cross(Vec.Normalize(n), dir)) > 1e-6) return false;
        var offset = d.Origin - dir * Vec.Dot(d.Origin, dir);
        return Vec.Len(offset) <= 1e-6 * (1 + Vec.Len(d.Origin));
    }
}

public static class DatumGeometry
{
    public static bool Finite(Vec3 v) => double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);

    /// <summary>Stable axis sign: the first non-zero component (x, then y, then z) points positive.</summary>
    public static Vec3 CanonicalAxisDir(Vec3 dir)
    {
        var d = Vec.Normalize(dir);
        if (Vec.Len(d) < 0.5) return d;
        var first = Math.Abs(d.X) > 1e-9 ? d.X : Math.Abs(d.Y) > 1e-9 ? d.Y : d.Z;
        return first < 0 ? -d : d;
    }

    /// <summary>Plane through three non-collinear points; the origin is the first point.</summary>
    public static bool TryThreePoints(Vec3 a, Vec3 b, Vec3 c, out Vec3 origin, out Vec3 normal)
    {
        origin = a;
        normal = Vec3.Zero;
        if (!Finite(a) || !Finite(b) || !Finite(c)) return false;
        var u = b - a;
        var v = c - a;
        var scale = Math.Max(Vec.Len(u), Vec.Len(v));
        if (!(scale > 1e-12)) return false;
        var n = Vec.Cross(u, v);
        if (!(Vec.Len(n) > 1e-9 * scale * scale)) return false;
        normal = Vec.Normalize(n);
        return Vec.Len(normal) > 0.5 && Finite(normal);
    }

    /// <summary>Plane through the axis point, containing the axis and making the given angle with the reference plane.</summary>
    public static bool TryAxisAngle(Vec3 axisPoint, Vec3 axisDir, Vec3 refNormal, double angleDeg, out Vec3 normal)
    {
        normal = Vec3.Zero;
        var d = CanonicalAxisDir(axisDir);
        var rn = Vec.Normalize(refNormal);
        if (Vec.Len(d) < 0.5 || Vec.Len(rn) < 0.5 || !double.IsFinite(angleDeg)) return false;
        var rad = angleDeg * Math.PI / 180;
        if (!double.IsFinite(rad)) return false;
        var cos = Math.Cos(rad);
        var proj = rn - d * Vec.Dot(rn, d);
        var k = Vec.Len(proj);
        if (k < 1e-9)
        {
            // The axis is normal to the reference plane: every plane containing it is
            // perpendicular to the reference plane, so no other angle is possible.
            if (Math.Abs(cos) > 1e-6) return false;
            var perp = Vec.Normalize(Vec.Perpendicular(d));
            if (Vec.Len(perp) < 0.5 || !Finite(perp)) return false;
            normal = perp;
            return true;
        }
        // n = a*u + b*v with u along the reference normal projected perpendicular to the
        // axis and v perpendicular to both; requiring n·rn = cos(angle) gives a.
        var a = cos / k;
        if (Math.Abs(a) > 1 + 1e-9) return false;
        a = Math.Clamp(a, -1, 1);
        var b = Math.Sqrt(Math.Max(0, 1 - a * a));
        var u = proj * (1 / k);
        var v = Vec.Normalize(Vec.Cross(d, u));
        if (Vec.Len(v) < 0.5) return false;
        var n = Vec.Normalize(u * a + v * b);
        if (Vec.Len(n) < 0.5 || !Finite(n)) return false;
        normal = n;
        return true;
    }

    /// <summary>Plane through the axis and the point; false when the point lies on the axis.</summary>
    public static bool TryAxisPoint(Vec3 axisPoint, Vec3 axisDir, Vec3 point, out Vec3 normal)
    {
        normal = Vec3.Zero;
        var d = CanonicalAxisDir(axisDir);
        if (Vec.Len(d) < 0.5 || !Finite(point)) return false;
        var v = point - axisPoint;
        var n = Vec.Cross(d, v);
        var scale = Vec.Len(v);
        if (!(scale > 1e-12) || !(Vec.Len(n) > 1e-9 * scale)) return false;
        normal = Vec.Normalize(n);
        return Vec.Len(normal) > 0.5 && Finite(normal);
    }

    /// <summary>Display frame of a datum plane, optionally re-centred near the viewport content.</summary>
    public static Frame PlaneFrame(DatumEntity d, Vec3? around = null)
    {
        var n = Vec.Normalize(d.Direction ?? new Vec3(0, 0, 1));
        if (Vec.Len(n) < 0.5) n = new Vec3(0, 0, 1);
        var o = d.Origin;
        // Slide the frame origin inside the datum's own plane, towards the given point. Moving it the
        // other way (o -= n * dot(c - o, n)) would put the origin on the plane through c instead, i.e.
        // shift the whole datum plane along its normal until it reaches the middle of the part.
        if (around is Vec3 c) o = c - n * Vec.Dot(c - o, n);
        var x = Vec3.Zero;
        if (d.XDirection is Vec3 xd) x = xd - n * Vec.Dot(xd, n);
        if (Vec.Len(x) < 0.05) x = Planes.FaceFrameAxis(n);
        return Vec.FrameFrom(o, x, n);
    }

    /// <summary>Display segment of a datum axis, centred on the projection of the viewport content.</summary>
    public static (Vec3 A, Vec3 B) AxisSpan(DatumEntity d, double half, Vec3? around = null)
    {
        var dir = Vec.Normalize(d.Direction ?? Vec3.Zero);
        if (Vec.Len(dir) < 0.5) return (d.Origin, d.Origin);
        var c = d.Origin;
        if (around is Vec3 r) c += dir * Vec.Dot(r - c, dir);
        half = Math.Max(half, 1e-3);
        return (c - dir * half, c + dir * half);
    }
}
