// Ported from reference/everything/src/parametric/src/kernel/occ.ts and stepfile.ts (AGPL-3.0-only).
// Thin wrappers over the OpenCascade bindings (NetOcc) used by the model builder.

using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.RegularExpressions;
using Bk3D.Core;
using Bk3D.ThreeD.Model;
using OCC.Core.BRep;
using OCC.Core.BRepAdaptor;
using OCC.Core.BRepAlgoAPI;
using OCC.Core.BRepBndLib;
using OCC.Core.BRepBuilderAPI;
using OCC.Core.BRepCheck;
using OCC.Core.BRepExtrema;
using OCC.Core.BRepGProp;
using OCC.Core.BRepMesh;
using OCC.Core.BRepOffsetAPI;
using OCC.Core.BRepPrimAPI;
using OCC.Core.BRepTools;
using OCC.Core.BinTools;
using OCC.Core.Bnd;
using OCC.Core.GC;
using OCC.Core.Geom;
using OCC.Core.GeomAbs;
using OCC.Core.GProp;
using OCC.Core.gp;
using OCC.Core.GCPnts;
using OCC.Core.IFSelect;
using OCC.Core.Interface;
using OCC.Core.Message;
using OCC.Core.Poly;
using OCC.Core.Quantity;
using OCC.Core.ShapeAnalysis;
using OCC.Core.ShapeFix;
using OCC.Core.STEPCAFControl;
using OCC.Core.STEPControl;
using OCC.Core.TColgp;
using OCC.Core.TDataStd;
using OCC.Core.TDocStd;
using OCC.Core.TopAbs;
using OCC.Core.TopExp;
using OCC.Core.TopLoc;
using OCC.Core.TopoDS;
using OCC.Core.TopTools;
using OCC.Core.XCAFDoc;
using OCC.Core.XSControl;
using Sh = OCC.Core.TopoDS.TopoDS_Shape;

namespace Bk3D.ThreeD.Kernel;

public enum TopoKind { face, edge, vertex, solid, shell, wire }

/// <summary>The two phases of a STEP read: parsing the file and converting it into geometry.</summary>
public enum ReadStage { Parsing, Transferring }

/// <summary>Surface of a face with everything the builder needs to recognize and describe it.</summary>
public sealed class SurfDesc
{
    public string Type { get; set; } = "other";
    public Vec3 P { get; set; }
    public Vec3 D { get; set; }
    public double R { get; set; }
    public Vec3 Center { get; set; }
    public double Area { get; set; }
    /// <summary>True for any geometrically flat face, including planar BSpline faces.</summary>
    public bool Planar { get; set; }
}

public sealed class EdgeDesc
{
    public string Type { get; set; } = "other";
    public Vec3 A { get; set; }
    public Vec3 B { get; set; }
    public Vec3 Mid { get; set; }
    public double Length { get; set; }
    public Vec3? Dir { get; set; }
    public Vec3? Center { get; set; }
    public Vec3? Axis { get; set; }
    public double? Radius { get; set; }
    public bool Closed { get; set; }
}

public sealed class RawMesh
{
    public float[] Positions { get; set; } = Array.Empty<float>();
    public float[] Normals { get; set; } = Array.Empty<float>();
    public uint[] Indices { get; set; } = Array.Empty<uint>();
    public int[] FaceGroups { get; set; } = Array.Empty<int>();
}

public sealed class EdgeMeshRaw
{
    public float[] Lines { get; set; } = Array.Empty<float>();
    public int[] Groups { get; set; } = Array.Empty<int>();
}

public static partial class Occ
{
    // ---------- basic conversions ----------

    public static gp_Pnt Pnt(Vec3 p) => new(p.X, p.Y, p.Z);
    public static gp_Dir Gdir(Vec3 v) => new(v.X, v.Y, v.Z);

    public static Vec3 Xyz(gp_Pnt p) => new(p.X(), p.Y(), p.Z());
    public static Vec3 Xyz(gp_Dir d) => new(d.X(), d.Y(), d.Z());
    public static Vec3 Xyz(gp_Vec v) => new(v.X(), v.Y(), v.Z());

    public static int HashOf(Sh shape) => shape.GetHashCode();

    // ---------- sewing / surface bounds (IGES import) ----------

    public readonly record struct SewResult(Sh Shape, int Free);

    /// <summary>Sews shapes along edges closer than tol.</summary>
    public static SewResult Sew(List<Sh> shapes, double tol)
    {
        var s = new BRepBuilderAPI_Sewing(tol, true, true, true, false);
        foreach (var x in shapes) s.Add(x);
        var p = new Message_ProgressRange();
        s.Perform(p);
        var outShape = s.SewedShape();
        if (outShape == null || outShape.IsNull()) throw new InvalidOperationException("sewing failed");
        return new SewResult(outShape, s.NbFreeEdges());
    }

    // ---------- automatic surface repair (imports) ----------

    public readonly record struct RepairResult(Sh Shape, bool Changed);

    /// <summary>
    /// One attempt to close broken surfaces: fixes wire and face gaps, sews the open
    /// faces at a small tolerance, caps small planar holes and turns closed shells into
    /// solids. Returns the original shape when the attempt does not close it.
    /// </summary>
    public static RepairResult Repair(Sh shape, CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested();
        if (shape is null || shape.IsNull()) return new RepairResult(shape!, false);
        try
        {
            // A closed shape needs no repair. The gate is asked at a default precision first, because
            // the tolerances below are scaled by the model size and measuring that costs seconds on a
            // few thousand faces - the price of a repair that most imports do not need.
            if (FreeEdgeCount(shape, 1e-3) == 0) return new RepairResult(shape, false);
            var box = Bbox(shape, cancel);
            var diag = box is { } b ? Vec.Dist(b.Min, b.Max) : 1;
            if (!(diag > 0) || !double.IsFinite(diag)) diag = 1;
            var tight = Math.Min(0.01, Math.Max(diag * 1e-4, 1e-5));
            var coarse = Math.Min(0.1, Math.Max(diag * 1e-3, 1e-4));
            if (FreeEdgeCount(shape, tight) == 0) return new RepairResult(shape, false);
            var beforeFaces = SubShapes(shape, TopoKind.face).Count;
            if (beforeFaces < 2) return new RepairResult(shape, false);
            var tries = coarse > tight * 1.0001 ? new[] { tight, coarse } : new[] { tight };
            foreach (var tol in tries)
            {
                cancel.ThrowIfCancellationRequested();
                var repaired = RepairOpenParts(shape, tol, cancel);
                if (repaired == null) continue;
                if (SubShapes(repaired, TopoKind.face).Count < beforeFaces) continue;
                if (FreeEdgeCount(repaired, tol) != 0) continue;
                return new RepairResult(repaired, true);
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (OutOfMemoryException) { throw; }
        catch (Exception err)
        {
            Diagnostics.Report("3D: automatic surface repair failed; keeping the imported shape", err);
        }
        return new RepairResult(shape, false);
    }

    private static int FreeEdgeCount(Sh shape, double tol)
    {
        var fb = new ShapeAnalysis_FreeBounds(shape, tol, false, false);
        var closed = fb.GetClosedWires();
        var open = fb.GetOpenWires();
        var count = 0;
        if (closed != null && !closed.IsNull()) count += SubShapes(closed, TopoKind.edge).Count;
        if (open != null && !open.IsNull()) count += SubShapes(open, TopoKind.edge).Count;
        return count;
    }

    private static double AreaOf(Sh shape)
    {
        var p = new GProp_GProps();
        BRepGProp.SurfaceProperties(shape, p, false, false);
        return Math.Abs(p.Mass());
    }

    private static Sh? RepairOpenParts(Sh shape, double tol, CancellationToken cancel)
    {
        var kept = new List<Sh>();
        var open = new List<Sh>();
        foreach (var solid in SubShapes(shape, TopoKind.solid))
        {
            cancel.ThrowIfCancellationRequested();
            if (FreeEdgeCount(solid, tol) == 0) kept.Add(solid);
            else open.AddRange(SubShapes(solid, TopoKind.face));
        }
        foreach (var shell in SubShapes(shape, TopoKind.shell, TopoKind.solid))
        {
            cancel.ThrowIfCancellationRequested();
            if (FreeEdgeCount(shell, tol) == 0 && BRep_Tool.IsClosed(TopoDS.Shell(shell))) kept.Add(shell);
            else open.AddRange(SubShapes(shell, TopoKind.face));
        }
        open.AddRange(SubShapes(shape, TopoKind.face, TopoKind.shell));
        if (open.Count < 2) return null;

        cancel.ThrowIfCancellationRequested();
        var openComp = open.Count == 1 ? open[0] : Compound(open);
        var fixedOpen = openComp;
        try
        {
            var fix = new ShapeFix_Shape(openComp);
            fix.SetPrecision(tol);
            fix.Perform();
            var s = fix.Shape();
            if (s != null && !s.IsNull() && !IsEmpty(s)) fixedOpen = s;
        }
        catch (Exception err) when (err is not OutOfMemoryException)
        {
            Diagnostics.Report("3D: shape fix did not finish; sewing the open faces", err);
        }

        cancel.ThrowIfCancellationRequested();
        var sewed = Sew(SubShapes(fixedOpen, TopoKind.face), tol);
        var sewedShape = sewed.Shape;
        var totalArea = AreaOf(sewedShape);
        var caps = new List<Sh>();
        var fb = new ShapeAnalysis_FreeBounds(sewedShape, tol, true, true);
        var closedWires = fb.GetClosedWires();
        if (closedWires != null && !closedWires.IsNull())
        {
            foreach (var wire in SubShapes(closedWires, TopoKind.wire))
            {
                cancel.ThrowIfCancellationRequested();
                var plane = new BRepBuilderAPI_FindPlane(wire, tol);
                if (!plane.Found()) continue;
                var mk = new BRepBuilderAPI_MakeFace(TopoDS.Wire(wire));
                if (!mk.IsDone()) continue;
                var cap = mk.Face();
                if (cap == null || cap.IsNull()) continue;
                var area = AreaOf(cap);
                if (!(area > tol * tol) || area > totalArea * 0.5) continue;
                caps.Add(cap);
            }
        }
        var finalSewed = sewedShape;
        if (caps.Count > 0)
        {
            cancel.ThrowIfCancellationRequested();
            var faces = SubShapes(sewedShape, TopoKind.face);
            faces.AddRange(caps);
            finalSewed = Sew(faces, tol).Shape;
        }

        var bodies = new List<Sh>();
        foreach (var shell in SubShapes(finalSewed, TopoKind.shell))
        {
            cancel.ThrowIfCancellationRequested();
            if (FreeEdgeCount(shell, tol) == 0 && BRep_Tool.IsClosed(TopoDS.Shell(shell)))
            {
                var solid = SolidOfClosedShell(shell, tol);
                if (solid != null) { bodies.Add(solid); continue; }
            }
            bodies.Add(shell);
        }
        bodies.AddRange(SubShapes(finalSewed, TopoKind.face, TopoKind.shell));
        if (bodies.Count == 0) return null;

        kept.AddRange(bodies);
        return kept.Count == 1 ? kept[0] : Compound(kept);
    }

    private static Sh? SolidOfClosedShell(Sh shell, double tol)
    {
        try
        {
            Sh fixedShell = shell;
            var fixShell = new ShapeFix_Shell(TopoDS.Shell(shell));
            fixShell.SetPrecision(tol);
            fixShell.Perform();
            var shellShape = fixShell.Shell();
            if (shellShape != null && !shellShape.IsNull()) fixedShell = shellShape;
            if (!BRep_Tool.IsClosed(TopoDS.Shell(fixedShell))) return null;
            var solid = new ShapeFix_Solid().SolidFromShell(TopoDS.Shell(fixedShell));
            if (solid == null || solid.IsNull()) return null;
            var volume = VolumeOf(solid);
            if (Math.Abs(volume) <= 1e-12) return null;
            if (volume > 0) return solid;
            var reversed = new ShapeFix_Solid().SolidFromShell(TopoDS.Shell(fixedShell.Reversed()));
            return reversed != null && !reversed.IsNull() && VolumeOf(reversed) > 0 ? reversed : null;
        }
        catch (Exception err) when (err is not OutOfMemoryException)
        {
            Diagnostics.Report("3D: could not turn a repaired shell into a solid", err);
            return null;
        }
    }

    public static void UVBounds(Sh face, out double uMin, out double uMax, out double vMin, out double vMax)
    {
        double a = 0, b = 0, c = 0, d = 0;
        BRepTools.UVBounds(TopoDS.Face(face), ref a, ref b, ref c, ref d);
        uMin = a; uMax = b; vMin = c; vMax = d;
    }

    private static TopAbs_ShapeEnum KindEnum(TopoKind k) => k switch
    {
        TopoKind.face => TopAbs_ShapeEnum.TopAbs_FACE,
        TopoKind.edge => TopAbs_ShapeEnum.TopAbs_EDGE,
        TopoKind.vertex => TopAbs_ShapeEnum.TopAbs_VERTEX,
        TopoKind.solid => TopAbs_ShapeEnum.TopAbs_SOLID,
        TopoKind.shell => TopAbs_ShapeEnum.TopAbs_SHELL,
        _ => TopAbs_ShapeEnum.TopAbs_WIRE,
    };

    private static Sh Downcast(TopoKind kind, Sh s) => kind switch
    {
        TopoKind.face => TopoDS.Face(s),
        TopoKind.edge => TopoDS.Edge(s),
        TopoKind.vertex => TopoDS.Vertex(s),
        TopoKind.solid => TopoDS.Solid(s),
        TopoKind.shell => TopoDS.Shell(s),
        _ => TopoDS.Wire(s),
    };

    /// <summary>Distinct sub-shapes of the given kind (the same topology reached twice is listed once).</summary>
    public static List<Sh> SubShapes(Sh shape, TopoKind kind, TopoKind? avoid = null)
    {
        var output = new List<Sh>();
        if (shape.IsNull()) return output;
        var buckets = new Dictionary<int, List<Sh>>();
        var ex = new TopExp_Explorer(shape, KindEnum(kind), avoid is { } a ? KindEnum(a) : TopAbs_ShapeEnum.TopAbs_SHAPE);
        while (ex.More())
        {
            var cur = ex.Current();
            var h = HashOf(cur);
            if (!buckets.TryGetValue(h, out var list)) buckets[h] = list = new List<Sh>();
            var dup = false;
            foreach (var s in list) if (s.IsSame(cur)) { dup = true; break; }
            if (!dup)
            {
                var w = Downcast(kind, cur);
                list.Add(w);
                output.Add(w);
            }
            ex.Next();
        }
        return output;
    }

    /// <summary>Finds a sub-shape's index in a list by topology.</summary>
    public sealed class ShapeIndex
    {
        private readonly Dictionary<int, List<(Sh S, int I)>> buckets = new();

        public ShapeIndex(IReadOnlyList<Sh> shapes)
        {
            for (var i = 0; i < shapes.Count; i++)
            {
                var h = HashOf(shapes[i]);
                if (!buckets.TryGetValue(h, out var list)) buckets[h] = list = new List<(Sh, int)>();
                list.Add((shapes[i], i));
            }
        }

        public int Find(Sh raw)
        {
            if (!buckets.TryGetValue(HashOf(raw), out var list)) return -1;
            if (list.Count == 1) return list[0].I;
            foreach (var e in list) if (e.S.IsSame(raw)) return e.I;
            return -1;
        }

        public List<int> FindHash(int h)
        {
            var result = new List<int>();
            if (!buckets.TryGetValue(h, out var list)) return result;
            foreach (var e in list) result.Add(e.I);
            return result;
        }
    }

    private sealed class RefComparer : IEqualityComparer<Sh>
    {
        public static readonly RefComparer Instance = new();
        public bool Equals(Sh? x, Sh? y) => ReferenceEquals(x, y);
        public int GetHashCode(Sh obj) => RuntimeHelpers.GetHashCode(obj);
    }

    // ---------- faces ----------

    public static (Vec3 Center, double Area) FaceProps(Sh face)
    {
        var props = new GProp_GProps();
        BRepGProp.SurfaceProperties(face, props, 1e-7, true);
        return (Xyz(props.CentreOfMass()), props.Mass());
    }

    public static Vec3 FaceMidPoint(Sh w)
    {
        var face = TopoDS.Face(w);
        var ad = new BRepAdaptor_Surface(face, true);
        var u = (ad.FirstUParameter() + ad.LastUParameter()) / 2;
        var v = (ad.FirstVParameter() + ad.LastVParameter()) / 2;
        return Xyz(ad.Value(u, v));
    }

    public static Vec3 FaceNormalAtCenter(TopoDS_Face face, BRepAdaptor_Surface ad)
    {
        try
        {
            var u = (ad.FirstUParameter() + ad.LastUParameter()) / 2;
            var v = (ad.FirstVParameter() + ad.LastVParameter()) / 2;
            var p = new gp_Pnt();
            var n = new gp_Vec();
            var gf = new BRepGProp_Face(face, false);
            gf.Normal(u, v, ref p, ref n);
            return Vec.Normalize(Xyz(n));
        }
        catch (Exception err) when (err is not OutOfMemoryException)
        {
            Diagnostics.Report("OCCT: face normal at center failed; using +Z", err);
            return new Vec3(0, 0, 1);
        }
    }

    public static SurfDesc CanonicalAxis(SurfDesc d)
    {
        var dir = Vec.Normalize(d.D);
        var k = Math.Abs(dir.X) > 1e-9 ? 0 : Math.Abs(dir.Y) > 1e-9 ? 1 : 2;
        if (dir[k] < 0) dir = Vec.Neg(dir);
        var p = Vec.Sub(d.P, Vec.Scale(dir, Vec.Dot(d.P, dir)));
        return new SurfDesc { Type = d.Type, P = p, D = dir, R = d.R, Center = d.Center, Area = d.Area };
    }

    private static string SurfaceTypeName(GeomAbs_SurfaceType t) => t switch
    {
        GeomAbs_SurfaceType.GeomAbs_Cone => "cone",
        GeomAbs_SurfaceType.GeomAbs_Torus => "torus",
        GeomAbs_SurfaceType.GeomAbs_BSplineSurface => "bspline",
        GeomAbs_SurfaceType.GeomAbs_BezierSurface => "bspline",
        GeomAbs_SurfaceType.GeomAbs_SurfaceOfRevolution => "revolution",
        GeomAbs_SurfaceType.GeomAbs_SurfaceOfExtrusion => "extrusion",
        _ => "other",
    };

    public static SurfDesc DescribeFace(Sh w)
    {
        var face = TopoDS.Face(w);
        var ad = new BRepAdaptor_Surface(face, true);
        var (center, area) = FaceProps(w);
        var reversed = face.Orientation() == TopAbs_Orientation.TopAbs_REVERSED;
        var kind = ad.GetType();
        if (kind == GeomAbs_SurfaceType.GeomAbs_Plane)
        {
            var pl = ad.Plane();
            var ax = pl.Axis();
            var pos = pl.Position();
            var d = Xyz(ax.Direction());
            if (reversed != !pos.Direct()) d = Vec.Neg(d);
            return new SurfDesc { Type = "plane", P = center, D = d, R = 0, Center = center, Area = area };
        }
        if (kind == GeomAbs_SurfaceType.GeomAbs_Cylinder)
        {
            var cy = ad.Cylinder();
            var ax = cy.Axis();
            return CanonicalAxis(new SurfDesc { Type = "cylinder", P = Xyz(ax.Location()), D = Xyz(ax.Direction()), R = cy.Radius(), Center = center, Area = area });
        }
        if (kind == GeomAbs_SurfaceType.GeomAbs_Sphere)
        {
            var sp = ad.Sphere();
            return new SurfDesc { Type = "sphere", P = Xyz(sp.Location()), D = new Vec3(0, 0, 1), R = sp.Radius(), Center = center, Area = area };
        }
        var free = new SurfDesc { Type = SurfaceTypeName(kind), P = center, D = FaceNormalAtCenter(face, ad), R = 0, Center = center, Area = area };
        if (kind != GeomAbs_SurfaceType.GeomAbs_Cone && kind != GeomAbs_SurfaceType.GeomAbs_Torus
            && TryPlanarFace(w, face, area, out var normal))
        {
            free.Planar = true;
            free.D = normal;
        }
        return free;
    }

    private static readonly double[] PlaneSamples = { 0.15, 0.5, 0.85 };

    /// <summary>Whether a face is flat to tolerance; returns its outward normal and a point on the plane.</summary>
    private static bool TryPlanarFace(Sh w, TopoDS_Face face, double area, out Vec3 normal)
    {
        normal = new Vec3(0, 0, 1);
        UVBounds(w, out var u0, out var u1, out var v0, out var v1);
        if (!(u1 > u0 && v1 > v0) || !double.IsFinite(u0) || !double.IsFinite(u1)
            || !double.IsFinite(v0) || !double.IsFinite(v1)) return false;
        var gf = new BRepGProp_Face(face, false);
        var pt = new gp_Pnt();
        var vec = new gp_Vec();
        var p0 = new Vec3();
        var n0 = new Vec3();
        var have = false;
        var maxDist = 0.0;
        foreach (var fu in PlaneSamples)
        {
            foreach (var fv in PlaneSamples)
            {
                var u = u0 + (u1 - u0) * fu;
                var v = v0 + (v1 - v0) * fv;
                try { gf.Normal(u, v, ref pt, ref vec); }
                catch (Exception err) when (err is not OutOfMemoryException)
                {
                    Diagnostics.Report("OCCT: face normal sampling failed; face is treated as non-planar", err);
                    return false;
                }
                var nv = Xyz(vec);
                var len = Vec.Len(nv);
                if (!(len > 1e-12)) return false;
                nv = Vec.Scale(nv, 1 / len);
                var pv = Xyz(pt);
                if (!have)
                {
                    n0 = nv;
                    p0 = pv;
                    have = true;
                    continue;
                }
                if (Math.Abs(Vec.Dot(n0, nv)) < 1 - 1e-6) return false;
                maxDist = Math.Max(maxDist, Math.Abs(Vec.Dot(Vec.Sub(pv, p0), n0)));
            }
        }
        if (!have || maxDist > Math.Max(1e-5, Math.Sqrt(Math.Max(area, 0)) * 1e-4)) return false;
        normal = n0;
        return true;
    }

    /// <summary>
    /// Describes the same face placed by a rigid motion: every point p moves to R*p + t.
    /// Mirrors and non-unit scaling are not supported (the caller checks the transform).
    /// </summary>
    public static SurfDesc MoveDesc(SurfDesc d, gp_Trsf t)
    {
        Vec3 P(Vec3 p) => Xyz(new gp_Pnt(p.X, p.Y, p.Z).Transformed(t));
        Vec3 V(Vec3 v) => Xyz(new gp_Vec(v.X, v.Y, v.Z).Transformed(t));
        var center = P(d.Center);
        if (d.Type == "plane")
            return new SurfDesc { Type = d.Type, P = center, D = V(d.D), Center = center, Area = d.Area };
        if (d.Type == "sphere")
            return new SurfDesc { Type = d.Type, P = P(d.P), D = new Vec3(0, 0, 1), R = d.R, Center = center, Area = d.Area };
        if (d.Type == "cylinder")
            return CanonicalAxis(new SurfDesc { Type = d.Type, P = P(d.P), D = V(d.D), R = d.R, Center = center, Area = d.Area });
        return new SurfDesc { Type = d.Type, P = center, D = Vec.Normalize(V(d.D)), Center = center, Area = d.Area, Planar = d.Planar };
    }

    public static bool SameSurface(SurfDesc a, SurfDesc b, double tol)
    {
        if (a.Type != b.Type) return false;
        if (a.Type == "plane")
            return Math.Abs(Vec.Dot(a.D, b.D)) >= 1 - 1e-9 && Math.Abs(Vec.Dot(Vec.Sub(b.P, a.P), a.D)) < tol;
        if (a.Type == "cylinder")
            return Math.Abs(a.R - b.R) < tol && Math.Abs(Math.Abs(Vec.Dot(a.D, b.D)) - 1) < 1e-9 && Vec.Len(Vec.Sub(a.P, b.P)) < tol;
        if (a.Type == "sphere")
            return Math.Abs(a.R - b.R) < tol && Vec.Len(Vec.Sub(a.P, b.P)) < tol;
        return Vec.Len(Vec.Sub(a.Center, b.Center)) < tol * 10 && Vec.Dot(a.D, b.D) > 0.999;
    }

    /// <summary>Caches the geometric surface of faces (two faces share a surface object: same underlying geometry).</summary>
    public sealed class SurfaceCache
    {
        private readonly Dictionary<Sh, Geom_Surface?> handles = new(RefComparer.Instance);

        public Geom_Surface? Get(Sh face)
        {
            if (handles.TryGetValue(face, out var s)) return s;
            try
            {
                var loc = new TopLoc_Location();
                s = BRep_Tool.Surface(TopoDS.Face(face), loc);
                if (!loc.IsIdentity()) s = null;
            }
            catch (Exception err) when (err is not OutOfMemoryException)
            {
                Diagnostics.Report("OCCT: face surface lookup failed", err);
                s = null;
            }
            handles[face] = s;
            return s;
        }
    }

    public static bool SharesSurface(Sh a, Sh b, SurfaceCache cache)
    {
        var sa = cache.Get(a);
        var sb = cache.Get(b);
        return sa != null && sb != null && (ReferenceEquals(sa, sb) || sa.Equals(sb));
    }

    public static Frame PlanarFaceFrame(SurfDesc d, Vec3? x = null) => Planes.PlaneFrame(d.P, d.D, x);

    // ---------- edges ----------

    public static EdgeDesc DescribeEdge(Sh w)
    {
        var edge = TopoDS.Edge(w);
        var ad = new BRepAdaptor_Curve(edge);
        var f = ad.FirstParameter();
        var l = ad.LastParameter();
        var a = Xyz(ad.Value(f));
        var b = Xyz(ad.Value(l));
        var mid = Xyz(ad.Value((f + l) / 2));
        var props = new GProp_GProps();
        BRepGProp.LinearProperties(edge, props, true, false);
        var length = props.Mass();
        var d = new EdgeDesc { A = a, B = b, Mid = mid, Length = length };
        var closed = Vec.Dist(a, b) < 1e-7 && length > 1e-7;
        var kind = ad.GetType();
        if (kind == GeomAbs_CurveType.GeomAbs_Line)
        {
            d.Type = "line";
            d.Dir = Vec.Normalize(Vec.Sub(b, a));
            d.Closed = false;
            return d;
        }
        if (kind == GeomAbs_CurveType.GeomAbs_Circle)
        {
            var c = ad.Circle();
            var ax = c.Axis();
            d.Type = "circle";
            d.Center = Xyz(ax.Location());
            d.Axis = Xyz(ax.Direction());
            d.Radius = c.Radius();
            d.Closed = closed;
            return d;
        }
        d.Type = kind == GeomAbs_CurveType.GeomAbs_Ellipse ? "ellipse"
            : kind is GeomAbs_CurveType.GeomAbs_BSplineCurve or GeomAbs_CurveType.GeomAbs_BezierCurve ? "bspline"
            : "other";
        d.Closed = closed;
        return d;
    }

    public static Vec3 VertexPoint(Sh w) => Xyz(BRep_Tool.Pnt(TopoDS.Vertex(w)));

    // ---------- booleans ----------

    /// <summary>A failed OpenCascade operation can return a null shape; calling ShapeType on it crashes natively in NetOcc.</summary>
    private static Sh Guard(Sh? shape)
    {
        if (shape == null || shape.IsNull()) throw new FeatureError("The feature could not be built");
        return shape;
    }

    private static Sh RunBoolean(BRepAlgoAPI_BuilderAlgo builder)
    {
        builder.Build();
        if (!builder.IsDone()) throw new FeatureError("The feature could not be built");
        builder.SimplifyResult(true, true, 1e-3);
        return Guard(builder.Shape());
    }

    public static bool IsCompound(Sh s) => !s.IsNull() && s.ShapeType() == TopAbs_ShapeEnum.TopAbs_COMPOUND;

    /// <summary>Solids, open shells and loose faces of a shape, as separate pieces.</summary>
    public static List<Sh> Pieces(List<Sh> shapes)
    {
        var result = new List<Sh>();
        foreach (var s in shapes)
        {
            if (IsCompound(s))
            {
                result.AddRange(SubShapes(s, TopoKind.solid));
                result.AddRange(SubShapes(s, TopoKind.shell, TopoKind.solid));
                result.AddRange(SubShapes(s, TopoKind.face, TopoKind.shell));
            }
            else
            {
                result.Add(s);
            }
        }
        return result;
    }

    public static Sh Fuse(Sh a, Sh b) => IsCompound(a) || IsCompound(b) ? FuseAll(new List<Sh> { a, b }) : RunBoolean(new BRepAlgoAPI_Fuse(a, b));

    public static Sh FuseAll(List<Sh> shapes)
    {
        if (shapes.Count == 1 && !IsCompound(shapes[0])) return shapes[0];
        shapes = Pieces(shapes);
        if (shapes.Count == 1) return shapes[0];
        var args = new TopTools_ListOfShape();
        var tools = new TopTools_ListOfShape();
        args.Append(shapes[0]);
        for (var i = 1; i < shapes.Count; i++) tools.Append(shapes[i]);
        var builder = new BRepAlgoAPI_Fuse();
        builder.SetArguments(args);
        builder.SetTools(tools);
        return RunBoolean(builder);
    }

    public static Sh Cut(Sh a, Sh b)
    {
        if (!IsCompound(b)) return RunBoolean(new BRepAlgoAPI_Cut(a, b));
        var args = new TopTools_ListOfShape();
        var tools = new TopTools_ListOfShape();
        args.Append(a);
        foreach (var t in Pieces(new List<Sh> { b })) tools.Append(t);
        var builder = new BRepAlgoAPI_Cut();
        builder.SetArguments(args);
        builder.SetTools(tools);
        return RunBoolean(builder);
    }

    public static Sh Common(Sh a, Sh b) => RunBoolean(new BRepAlgoAPI_Common(a, b));

    /// <summary>A compound of the shapes (which stay usable).</summary>
    public static Sh Compound(List<Sh> shapes)
    {
        var builder = new TopoDS_Builder();
        var c = new TopoDS_Compound();
        builder.MakeCompound(c);
        foreach (var s in shapes) builder.Add(c, s);
        return c;
    }

    public static bool IsEmpty(Sh? shape)
    {
        if (shape == null || shape.IsNull()) return true;
        return SubShapes(shape, TopoKind.face).Count == 0;
    }

    /// <summary>Signed volume of a shape (0 for shapes without solids, negative when inside out).</summary>
    public static double VolumeOf(Sh shape)
    {
        if (shape.IsNull()) return 0;
        var props = new GProp_GProps();
        BRepGProp.VolumeProperties(shape, props, true, false, false);
        return props.Mass();
    }

    /// <summary>Face count from which the optimal box is built face by face in parallel.</summary>
    private const int ParallelBoxFaces = 16;

    /// <summary>Runs the body for every index on all cores, one index per work item: with
    /// default range chunks the heavy faces pile up behind whichever worker took their
    /// stretch of the list.</summary>
    public static void ForAll(int count, Action<int> body, CancellationToken cancel = default)
    {
        if (count == 0) return;
        if (!cancel.CanBeCanceled)
        {
            try
            {
                Parallel.ForEach(System.Collections.Concurrent.Partitioner.Create(0, count, 1), range =>
                {
                    for (var i = range.Item1; i < range.Item2; i++) body(i);
                });
            }
            catch (AggregateException e) { ExceptionDispatchInfo.Capture(e.InnerException ?? e).Throw(); }
            return;
        }
        try
        {
            Parallel.ForEach(System.Collections.Concurrent.Partitioner.Create(0, count, 1), new ParallelOptions { CancellationToken = cancel }, range =>
            {
                for (var i = range.Item1; i < range.Item2; i++)
                {
                    cancel.ThrowIfCancellationRequested();
                    body(i);
                }
            });
        }
        catch (AggregateException e)
        {
            var inner = e.InnerException ?? e;
            if (inner is OperationCanceledException) throw new OperationCanceledException(cancel);
            ExceptionDispatchInfo.Capture(inner).Throw();
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancel);
        }
    }

    private static (Vec3 Min, Vec3 Max)? OptimalBox(Sh shape)
    {
        var box = new Bnd_Box();
        BRepBndLib.AddOptimal(shape, ref box, false, false);
        if (box.IsVoid()) return null;
        return (Xyz(box.CornerMin()), Xyz(box.CornerMax()));
    }

    public static (Vec3 Min, Vec3 Max)? Bbox(Sh shape, CancellationToken cancel = default)
    {
        if (shape.IsNull()) return null;
        // A face's own box: skip the sub-shape scans, callers bounding thousands of
        // faces each paid for three traversals per face.
        if (shape.ShapeType() == TopAbs_ShapeEnum.TopAbs_FACE) return OptimalBox(shape);
        // The optimal box of a shape is the union of the optimal boxes of its faces
        // (the edges of a solid lie on its faces); a shape with many faces splits
        // that work over the cores, where a single thread takes seconds.
        var faces = SubShapes(shape, TopoKind.face);
        if (faces.Count >= ParallelBoxFaces
            && SubShapes(shape, TopoKind.edge, TopoKind.face).Count == 0
            && SubShapes(shape, TopoKind.vertex, TopoKind.edge).Count == 0)
        {
            var parts = new (Vec3 Min, Vec3 Max)?[faces.Count];
            ForAll(faces.Count, i => parts[i] = OptimalBox(faces[i]), cancel);
            Vec3? min = null, max = null;
            foreach (var part in parts)
            {
                if (part is not { } p) continue;
                min = min is { } a ? new Vec3(Math.Min(a.X, p.Min.X), Math.Min(a.Y, p.Min.Y), Math.Min(a.Z, p.Min.Z)) : p.Min;
                max = max is { } b ? new Vec3(Math.Max(b.X, p.Max.X), Math.Max(b.Y, p.Max.Y), Math.Max(b.Z, p.Max.Z)) : p.Max;
            }
            return min is { } lo ? (lo, max!.Value) : null;
        }
        return OptimalBox(shape);
    }

    /// <summary>A translated copy of the shape.</summary>
    public static Sh Translate(Sh shape, Vec3 offset)
    {
        if (shape.IsNull() || (offset.X == 0 && offset.Y == 0 && offset.Z == 0)) return shape;
        var trsf = new gp_Trsf();
        trsf.SetTranslation(new gp_Vec(offset.X, offset.Y, offset.Z));
        return new BRepBuilderAPI_Transform(shape, trsf, true).Shape();
    }

    /// <summary>A rotated and translated copy of the shape: R * p + offset.</summary>
    public static Sh Transform(Sh shape, Quat rotation, Vec3 offset) => Transform(shape, rotation, offset, 1);

    /// <summary>A uniformly scaled, rotated and translated copy of the shape: R * (scale * p) + offset.</summary>
    public static Sh Transform(Sh shape, Quat rotation, Vec3 offset, double scale)
    {
        if (shape.IsNull()) return shape;
        if (PartTransform.IsIdentity(rotation) && offset.X == 0 && offset.Y == 0 && offset.Z == 0 && PartTransform.IsUnitScale(scale)) return shape;
        var trsf = Placement(rotation, offset, scale);
        return new BRepBuilderAPI_Transform(shape, trsf, true).Shape();
    }

    /// <summary>The placement as an OpenCascade transform: p -> R * (scale * p) + offset.</summary>
    public static gp_Trsf Placement(Quat rotation, Vec3 offset, double scale = 1)
    {
        var trsf = new gp_Trsf();
        if (PartTransform.IsUnitScale(scale))
        {
            trsf.SetTransformation(new gp_Quaternion(rotation.X, rotation.Y, rotation.Z, rotation.W), new gp_Vec(offset.X, offset.Y, offset.Z));
            return trsf;
        }
        var q = Vec.QNormalize(rotation);
        var x = Vec.QRotate(q, new Vec3(1, 0, 0)) * scale;
        var y = Vec.QRotate(q, new Vec3(0, 1, 0)) * scale;
        var z = Vec.QRotate(q, new Vec3(0, 0, 1)) * scale;
        trsf.SetValues(
            x.X, y.X, z.X, offset.X,
            x.Y, y.Y, z.Y, offset.Y,
            x.Z, y.Z, z.Z, offset.Z);
        return trsf;
    }

    // ---------- meshing ----------

    /// <summary>Triangulates the shape in place; a no-op when the faces already carry a mesh at least as fine.</summary>
    public static void EnsureMeshed(Sh shape, double tolerance, double angular, CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested();
        if (!cancel.CanBeCanceled)
        {
            _ = new BRepMesh_IncrementalMesh(shape, tolerance, false, angular, true);
            return;
        }
        // The shape constructor performs meshing immediately, so pass cancellation on the first run.
        var parameters = new OCC.Core.IMeshTools.IMeshTools_Parameters
        {
            Deflection = tolerance, Angle = angular, Relative = 0, InParallel = 1,
        };
        var relay = new ProgressRelay(_ => { }, cancel);
        try
        {
            _ = new BRepMesh_IncrementalMesh(shape, ref parameters, relay.Start());
            GC.KeepAlive(relay);
        }
        catch (Exception) when (cancel.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancel);
        }
        cancel.ThrowIfCancellationRequested();
    }

    /// <summary>Triangulates just these faces, leaving the rest of their body as it was.</summary>
    public static void MeshFaces(List<Sh> faces, double tolerance, double angular, CancellationToken cancel = default)
    {
        if (faces.Count == 0) return;
        if (faces.Count == 1) { EnsureMeshed(faces[0], tolerance, angular, cancel); return; }
        EnsureMeshed(Compound(faces), tolerance, angular, cancel);
    }

    public static RawMesh MeshShape(Sh shape, double tolerance, double angular, bool ensure = true, CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested();
        if (ensure) EnsureMeshed(shape, tolerance, angular, cancel);
        var positions = new List<float>();
        var normals = new List<float>();
        var indices = new List<uint>();
        var faceGroups = new List<int>();
        foreach (var fsh in SubShapes(shape, TopoKind.face))
        {
            cancel.ThrowIfCancellationRequested();
            var face = TopoDS.Face(fsh);
            Poly_Triangulation? tri = null;
            var loc = new TopLoc_Location();
            try { tri = BRep_Tool.Triangulation(face, loc); }
            catch (Exception err) when (err is not OutOfMemoryException and not OperationCanceledException)
            {
                Diagnostics.Report("OCCT: face triangulation lookup failed", err);
                tri = null;
            }
            var nbNodes = tri?.NbNodes() ?? 0;
            var nbTris = tri?.NbTriangles() ?? 0;
            if (tri == null || nbNodes == 0 || nbTris == 0)
            {
                var fallback = TriangulateFaceFallback(face, tolerance, angular);
                if (fallback is null || fallback.Points.Length == 0 || fallback.Triangles.Length == 0) continue;
                AppendFallbackFace(fallback, face, positions, normals, indices, faceGroups, HashOf(fsh));
                continue;
            }
            var hasTf = !loc.IsIdentity();
            var tf = hasTf ? loc.Transformation() : new gp_Trsf();
            var pts = new Vec3[nbNodes + 1];
            var baseIndex = positions.Count / 3;
            for (var i = 1; i <= nbNodes; i++)
            {
                var p = tri.Node(i);
                if (hasTf) p = p.Transformed(tf);
                var v = Xyz(p);
                pts[i] = v;
                positions.Add((float)v.X);
                positions.Add((float)v.Y);
                positions.Add((float)v.Z);
            }
            var flip = face.Orientation() == TopAbs_Orientation.TopAbs_REVERSED;
            var nsum = new Vec3[nbNodes + 1];
            var start = indices.Count;
            for (var t = 1; t <= nbTris; t++)
            {
                var tr = tri.Triangle(t);
                int i1 = tr.Value(1), i2 = tr.Value(2), i3 = tr.Value(3);
                var p1 = pts[i1];
                var p2 = pts[i2];
                var p3 = pts[i3];
                var n = Vec.Cross(Vec.Sub(p2, p1), Vec.Sub(p3, p1));
                if (flip) n = Vec.Neg(n);
                nsum[i1] = Vec.Add(nsum[i1], n);
                nsum[i2] = Vec.Add(nsum[i2], n);
                nsum[i3] = Vec.Add(nsum[i3], n);
                indices.Add((uint)(baseIndex + i1 - 1));
                if (flip)
                {
                    indices.Add((uint)(baseIndex + i3 - 1));
                    indices.Add((uint)(baseIndex + i2 - 1));
                }
                else
                {
                    indices.Add((uint)(baseIndex + i2 - 1));
                    indices.Add((uint)(baseIndex + i3 - 1));
                }
            }
            for (var i = 1; i <= nbNodes; i++)
            {
                var n = Vec.Len(nsum[i]) > 1e-20 ? Vec.Normalize(nsum[i]) : new Vec3(0, 0, 1);
                normals.Add((float)n.X);
                normals.Add((float)n.Y);
                normals.Add((float)n.Z);
            }
            faceGroups.Add(start);
            faceGroups.Add(indices.Count - start);
            faceGroups.Add(HashOf(fsh));
        }
        return new RawMesh
        {
            Positions = positions.ToArray(),
            Normals = normals.ToArray(),
            Indices = indices.ToArray(),
            FaceGroups = faceGroups.ToArray(),
        };
    }

    private sealed class FallbackFaceMesh
    {
        public Vec3[] Points { get; init; } = Array.Empty<Vec3>();
        public int[] Triangles { get; init; } = Array.Empty<int>();
    }

    private static long FaceEdgeKey(int a, int b) =>
        a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;

    private static double PolygonArea(List<(double U, double V)> pts)
    {
        double sum = 0;
        for (var i = 0; i < pts.Count; i++)
        {
            var j = (i + 1) % pts.Count;
            sum += pts[i].U * pts[j].V - pts[j].U * pts[i].V;
        }
        return sum * 0.5;
    }

    private static double TurnAngle(Vec3 a, Vec3 b, Vec3 c)
    {
        var u = Vec.Sub(b, a);
        var v = Vec.Sub(c, b);
        var lu = Vec.Len(u);
        var lv = Vec.Len(v);
        if (lu < 1e-12 || lv < 1e-12) return 0;
        var dot = (u.X * v.X + u.Y * v.Y + u.Z * v.Z) / (lu * lv);
        dot = Math.Max(-1, Math.Min(1, dot));
        return Math.Acos(dot);
    }

    private static List<(double U, double V)>? SampleFaceWire(
        TopoDS_Wire wire, TopoDS_Face face, BRepAdaptor_Surface surf, double tolerance, double angular)
    {
        var raw = new List<List<(double U, double V)>>();
        var ex = new TopExp_Explorer(wire, TopAbs_ShapeEnum.TopAbs_EDGE);
        while (ex.More())
        {
            var edge = TopoDS.Edge(ex.Current());
            double f = 0, l = 0;
            var c2 = BRep_Tool.CurveOnSurface(edge, face, ref f, ref l);
            if (c2 == null) return null;
            (double U, double V) Eval(double t)
            {
                var p = c2.Value(t);
                return (p.X(), p.Y());
            }
            var list = new List<(double U, double V)>();
            void Rec(double a, double b, (double U, double V) pa, (double U, double V) pb, int depth)
            {
                if (depth >= 14 || Math.Abs(b - a) <= 1e-12 * (1 + Math.Abs(a) + Math.Abs(b))) return;
                var m = 0.5 * (a + b);
                var pm = Eval(m);
                var qa = surf.Value(pa.U, pa.V);
                var qm = surf.Value(pm.U, pm.V);
                var qb = surf.Value(pb.U, pb.V);
                var va = new Vec3(qa.X(), qa.Y(), qa.Z());
                var vm = new Vec3(qm.X(), qm.Y(), qm.Z());
                var vb = new Vec3(qb.X(), qb.Y(), qb.Z());
                var mid = new Vec3((va.X + vb.X) * 0.5, (va.Y + vb.Y) * 0.5, (va.Z + vb.Z) * 0.5);
                if (Vec.Dist(vm, mid) <= tolerance && TurnAngle(va, vm, vb) <= angular) return;
                Rec(a, m, pa, pm, depth + 1);
                list.Add(pm);
                Rec(m, b, pm, pb, depth + 1);
            }
            var p0 = Eval(f);
            var p1 = Eval(l);
            list.Add(p0);
            Rec(f, l, p0, p1, 0);
            list.Add(p1);
            var clean = new List<(double U, double V)>();
            foreach (var p in list)
            {
                if (clean.Count == 0 || Math.Abs(clean[^1].U - p.U) > 1e-7 || Math.Abs(clean[^1].V - p.V) > 1e-7)
                    clean.Add(p);
            }
            if (clean.Count >= 2) raw.Add(clean);
            ex.Next();
        }
        if (raw.Count == 0) return null;
        // Edges may be inverted with respect to their pcurves; stitch the loop geometrically.
        var loop = new List<(double U, double V)>(raw[0]);
        raw.RemoveAt(0);
        double Gap((double U, double V) a, (double U, double V) b) =>
            Math.Sqrt((a.U - b.U) * (a.U - b.U) + (a.V - b.V) * (a.V - b.V));
        while (raw.Count > 0)
        {
            var end = loop[^1];
            var best = -1;
            var rev = false;
            var bestD = double.MaxValue;
            for (var i = 0; i < raw.Count; i++)
            {
                var d0 = Gap(end, raw[i][0]);
                if (d0 < bestD) { bestD = d0; best = i; rev = false; }
                var d1 = Gap(end, raw[i][^1]);
                if (d1 < bestD) { bestD = d1; best = i; rev = true; }
            }
            var seg = raw[best];
            if (rev) seg.Reverse();
            foreach (var p in seg)
                if (Gap(loop[^1], p) > 1e-7) loop.Add(p);
            raw.RemoveAt(best);
        }
        if (loop.Count > 1 && Gap(loop[0], loop[^1]) < 1e-5) loop.RemoveAt(loop.Count - 1);
        return loop.Count >= 3 ? loop : null;
    }

    private static FallbackFaceMesh? TriangulateFaceFallback(TopoDS_Face face, double tolerance, double angular)
    {
        try
        {
            var surf = new BRepAdaptor_Surface(face, true);
            var loops = new List<List<(double U, double V)>>();
            foreach (var wsh in SubShapes(face, TopoKind.wire))
            {
                var loop = SampleFaceWire(TopoDS.Wire(wsh), face, surf, tolerance, angular);
                if (loop is { Count: >= 3 }) loops.Add(loop);
            }
            if (loops.Count == 0) return null;
            loops.Sort((a, b) => Math.Abs(PolygonArea(b)).CompareTo(Math.Abs(PolygonArea(a))));
            var pln = new gp_Pln(new gp_Pnt(0, 0, 0), new gp_Dir(0, 0, 1));
            BRepBuilderAPI_MakeFace? maker = null;
            foreach (var loop in loops)
            {
                var poly = new BRepBuilderAPI_MakePolygon();
                foreach (var p in loop) poly.Add(new gp_Pnt(p.U, p.V, 0));
                poly.Close();
                if (!poly.IsDone()) continue;
                var wire = poly.Wire();
                if (maker == null) maker = new BRepBuilderAPI_MakeFace(pln, wire, true);
                else maker.Add(wire);
            }
            if (maker == null || !maker.IsDone()) return null;
            var planar = maker.Face();
            _ = new BRepMesh_IncrementalMesh(planar, 0.01, false, angular, false);
            var tloc = new TopLoc_Location();
            var tri = BRep_Tool.Triangulation(planar, tloc);
            if (tri == null || tri.NbNodes() < 3 || tri.NbTriangles() == 0) return null;

            var us = new List<double>();
            var vs = new List<double>();
            var pts = new List<Vec3>();
            var nodeCount = tri.NbNodes();
            for (var i = 1; i <= nodeCount; i++)
            {
                var p = tri.Node(i);
                us.Add(p.X());
                vs.Add(p.Y());
                var q = surf.Value(p.X(), p.Y());
                pts.Add(new Vec3(q.X(), q.Y(), q.Z()));
            }
            var tris = new List<int>();
            var triCount = tri.NbTriangles();
            for (var t = 1; t <= triCount; t++)
            {
                var tr = tri.Triangle(t);
                int a = tr.Value(1) - 1, b = tr.Value(2) - 1, c = tr.Value(3) - 1;
                var area2 = (us[b] - us[a]) * (vs[c] - vs[a]) - (us[c] - us[a]) * (vs[b] - vs[a]);
                if (Math.Abs(area2) < 1e-15) continue;
                if (area2 < 0) (b, c) = (c, b);
                tris.Add(a);
                tris.Add(b);
                tris.Add(c);
            }
            if (tris.Count == 0) return null;
            RefineFallbackMesh(surf, us, vs, pts, tris, tolerance, angular);
            return new FallbackFaceMesh { Points = pts.ToArray(), Triangles = tris.ToArray() };
        }
        catch (Exception err) when (err is not OutOfMemoryException and not OperationCanceledException)
        {
            Diagnostics.Report("OCCT: face fallback triangulation failed", err);
            return null;
        }
    }

    private static void RefineFallbackMesh(
        BRepAdaptor_Surface surf, List<double> us, List<double> vs, List<Vec3> pts, List<int> tris,
        double tolerance, double angular)
    {
        const int maxRounds = 12;
        const int maxTriangles = 200_000;
        var boundary = new HashSet<long>();
        var counts = new Dictionary<long, int>();
        for (var i = 0; i < tris.Count; i += 3)
        {
            for (var k = 0; k < 3; k++)
            {
                var key = FaceEdgeKey(tris[i + k], tris[i + (k + 1) % 3]);
                counts[key] = counts.GetValueOrDefault(key) + 1;
            }
        }
        foreach (var kv in counts) if (kv.Value == 1) boundary.Add(kv.Key);
        var splitCache = new Dictionary<long, bool>();
        for (var round = 0; round < maxRounds && tris.Count / 3 < maxTriangles; round++)
        {
            splitCache.Clear();
            bool EdgeNeedsSplit(int a, int b)
            {
                var key = FaceEdgeKey(a, b);
                if (boundary.Contains(key)) return false;
                if (splitCache.TryGetValue(key, out var cached)) return cached;
                var pa = pts[a];
                var pb = pts[b];
                var um = 0.5 * (us[a] + us[b]);
                var vm = 0.5 * (vs[a] + vs[b]);
                var q = surf.Value(um, vm);
                var pm = new Vec3(q.X(), q.Y(), q.Z());
                var mid = new Vec3((pa.X + pb.X) * 0.5, (pa.Y + pb.Y) * 0.5, (pa.Z + pb.Z) * 0.5);
                var need = Vec.Dist(pm, mid) > tolerance || TurnAngle(pa, pm, pb) > angular;
                splitCache[key] = need;
                return need;
            }
            var marked = new HashSet<long>();
            for (var i = 0; i < tris.Count; i += 3)
            {
                int a = tris[i], b = tris[i + 1], c = tris[i + 2];
                if (EdgeNeedsSplit(a, b)) marked.Add(FaceEdgeKey(a, b));
                if (EdgeNeedsSplit(b, c)) marked.Add(FaceEdgeKey(b, c));
                if (EdgeNeedsSplit(c, a)) marked.Add(FaceEdgeKey(c, a));
                var cu = (us[a] + us[b] + us[c]) / 3.0;
                var cv = (vs[a] + vs[b] + vs[c]) / 3.0;
                var qc = surf.Value(cu, cv);
                var expected = new Vec3(
                    (pts[a].X + pts[b].X + pts[c].X) / 3.0,
                    (pts[a].Y + pts[b].Y + pts[c].Y) / 3.0,
                    (pts[a].Z + pts[b].Z + pts[c].Z) / 3.0);
                if (Vec.Dist(new Vec3(qc.X(), qc.Y(), qc.Z()), expected) > tolerance)
                {
                    var k0 = FaceEdgeKey(a, b);
                    if (!boundary.Contains(k0)) marked.Add(k0);
                    var k1 = FaceEdgeKey(b, c);
                    if (!boundary.Contains(k1)) marked.Add(k1);
                    var k2 = FaceEdgeKey(c, a);
                    if (!boundary.Contains(k2)) marked.Add(k2);
                }
            }
            if (marked.Count == 0) break;
            if (tris.Count / 3 * 4 > maxTriangles) break;
            var midIds = new Dictionary<long, int>();
            foreach (var key in marked)
            {
                var a = (int)(key >> 32);
                var b = (int)(uint)key;
                var um = 0.5 * (us[a] + us[b]);
                var vm = 0.5 * (vs[a] + vs[b]);
                var q = surf.Value(um, vm);
                us.Add(um);
                vs.Add(vm);
                pts.Add(new Vec3(q.X(), q.Y(), q.Z()));
                midIds[key] = pts.Count - 1;
            }
            var next = new List<int>(tris.Count + marked.Count * 6);
            for (var i = 0; i < tris.Count; i += 3)
            {
                int a = tris[i], b = tris[i + 1], c = tris[i + 2];
                var m0 = midIds.TryGetValue(FaceEdgeKey(a, b), out var t0) ? t0 : -1;
                var m1 = midIds.TryGetValue(FaceEdgeKey(b, c), out var t1) ? t1 : -1;
                var m2 = midIds.TryGetValue(FaceEdgeKey(c, a), out var t2) ? t2 : -1;
                var cnt = (m0 >= 0 ? 1 : 0) + (m1 >= 0 ? 1 : 0) + (m2 >= 0 ? 1 : 0);
                if (cnt == 0)
                {
                    next.Add(a); next.Add(b); next.Add(c);
                }
                else if (cnt == 3)
                {
                    next.Add(a); next.Add(m0); next.Add(m2);
                    next.Add(m0); next.Add(b); next.Add(m1);
                    next.Add(m2); next.Add(m1); next.Add(c);
                    next.Add(m0); next.Add(m1); next.Add(m2);
                }
                else if (cnt == 1)
                {
                    if (m0 >= 0)
                    {
                        next.Add(a); next.Add(m0); next.Add(c);
                        next.Add(m0); next.Add(b); next.Add(c);
                    }
                    else if (m1 >= 0)
                    {
                        next.Add(b); next.Add(m1); next.Add(a);
                        next.Add(m1); next.Add(c); next.Add(a);
                    }
                    else
                    {
                        next.Add(c); next.Add(m2); next.Add(b);
                        next.Add(m2); next.Add(a); next.Add(b);
                    }
                }
                else if (m0 >= 0 && m1 >= 0)
                {
                    next.Add(m0); next.Add(b); next.Add(m1);
                    next.Add(a); next.Add(m0); next.Add(m1);
                    next.Add(a); next.Add(m1); next.Add(c);
                }
                else if (m1 >= 0 && m2 >= 0)
                {
                    next.Add(m1); next.Add(c); next.Add(m2);
                    next.Add(b); next.Add(m1); next.Add(m2);
                    next.Add(b); next.Add(m2); next.Add(a);
                }
                else
                {
                    next.Add(m2); next.Add(a); next.Add(m0);
                    next.Add(c); next.Add(m2); next.Add(m0);
                    next.Add(c); next.Add(m0); next.Add(b);
                }
            }
            tris.Clear();
            tris.AddRange(next);
        }
    }

    private static void AppendFallbackFace(
        FallbackFaceMesh mesh, TopoDS_Face face,
        List<float> positions, List<float> normals, List<uint> indices, List<int> faceGroups, int hash)
    {
        var pts = mesh.Points;
        var tris = mesh.Triangles;
        var baseIndex = positions.Count / 3;
        for (var i = 0; i < pts.Length; i++)
        {
            positions.Add((float)pts[i].X);
            positions.Add((float)pts[i].Y);
            positions.Add((float)pts[i].Z);
        }
        var flip = face.Orientation() == TopAbs_Orientation.TopAbs_REVERSED;
        var nsum = new Vec3[pts.Length];
        var start = indices.Count;
        for (var t = 0; t + 2 < tris.Length; t += 3)
        {
            int i1 = tris[t], i2 = tris[t + 1], i3 = tris[t + 2];
            var p1 = pts[i1];
            var p2 = pts[i2];
            var p3 = pts[i3];
            var n = Vec.Cross(Vec.Sub(p2, p1), Vec.Sub(p3, p1));
            if (flip) n = Vec.Neg(n);
            nsum[i1] = Vec.Add(nsum[i1], n);
            nsum[i2] = Vec.Add(nsum[i2], n);
            nsum[i3] = Vec.Add(nsum[i3], n);
            indices.Add((uint)(baseIndex + i1));
            if (flip)
            {
                indices.Add((uint)(baseIndex + i3));
                indices.Add((uint)(baseIndex + i2));
            }
            else
            {
                indices.Add((uint)(baseIndex + i2));
                indices.Add((uint)(baseIndex + i3));
            }
        }
        for (var i = 0; i < pts.Length; i++)
        {
            var n = Vec.Len(nsum[i]) > 1e-20 ? Vec.Normalize(nsum[i]) : new Vec3(0, 0, 1);
            normals.Add((float)n.X);
            normals.Add((float)n.Y);
            normals.Add((float)n.Z);
        }
        faceGroups.Add(start);
        faceGroups.Add(indices.Count - start);
        faceGroups.Add(hash);
    }

    public static EdgeMeshRaw MeshEdgesOf(Sh shape, double tolerance, double angular, CancellationToken cancel = default)
    {
        var lines = new List<float>();
        var groups = new List<int>();
        foreach (var esh in SubShapes(shape, TopoKind.edge))
        {
            cancel.ThrowIfCancellationRequested();
            try
            {
                var edge = TopoDS.Edge(esh);
                var ad = new BRepAdaptor_Curve(edge);
                var f = ad.FirstParameter();
                var l = ad.LastParameter();
                if (ad.GetType() == GeomAbs_CurveType.GeomAbs_Line)
                {
                    var a = Xyz(ad.Value(f));
                    var b = Xyz(ad.Value(l));
                    var lineStart = lines.Count / 3;
                    lines.Add((float)a.X);
                    lines.Add((float)a.Y);
                    lines.Add((float)a.Z);
                    lines.Add((float)b.X);
                    lines.Add((float)b.Y);
                    lines.Add((float)b.Z);
                    groups.Add(lineStart);
                    groups.Add(2);
                    groups.Add(HashOf(esh));
                    continue;
                }
                var td = new GCPnts_TangentialDeflection(ad, f, l, angular, tolerance, 2, 1e-9, 1e-7);
                var n = td.NbPoints();
                if (n < 2) continue;
                var start = lines.Count / 3;
                var prev = Xyz(td.Value(1));
                for (var i = 2; i <= n; i++)
                {
                    var cur = Xyz(td.Value(i));
                    lines.Add((float)prev.X);
                    lines.Add((float)prev.Y);
                    lines.Add((float)prev.Z);
                    lines.Add((float)cur.X);
                    lines.Add((float)cur.Y);
                    lines.Add((float)cur.Z);
                    prev = cur;
                }
                groups.Add(start);
                groups.Add((n - 1) * 2);
                groups.Add(HashOf(esh));
            }
            catch (Exception err) when (err is not OutOfMemoryException and not OperationCanceledException)
            {
                Diagnostics.Report("OCCT: edge sampling failed; edge is left out of the display mesh", err);
            }
        }
        return new EdgeMeshRaw { Lines = lines.ToArray(), Groups = groups.ToArray() };
    }

    public static Sh MakeVertex(Vec3 p)
    {
        var pp = Pnt(p);
        return new BRepBuilderAPI_MakeVertex(pp).Vertex();
    }

    /// <summary>Closest points between two shapes and the distance between them.</summary>
    public static (double Distance, Vec3 P1, Vec3 P2) DistShapeShape(Sh s1, Sh s2)
    {
        var ext = new BRepExtrema_DistShapeShape();
        var progress = new Message_ProgressRange();
        ext.LoadS1(s1);
        ext.LoadS2(s2);
        ext.Perform(progress);
        if (!ext.IsDone() || ext.NbSolution() < 1) throw new FeatureError("Distance could not be computed");
        return (ext.Value(), Xyz(ext.PointOnShape1(1)), Xyz(ext.PointOnShape2(1)));
    }

    // ---------- STEP ----------

    private static readonly object StepWriterLock = new();

    /// <summary>The shape in STEP text, optionally with its product named.</summary>
    public static byte[] WriteStepShape(Sh shape, string? name = null)
    {
        // OCC's STEP writer and Interface_Static settings share global state and crash when called together.
        lock (StepWriterLock)
        {
            var writer = new STEPControl_Writer();
            Interface_Static.SetIVal("write.step.schema", 5);
            Interface_Static.SetCVal("write.step.unit", "MM");
            var progress = new Message_ProgressRange();
            var tmp = TempPath("step");
            try
            {
                writer.Transfer(shape, STEPControl_StepModelType.STEPControl_AsIs, true, progress);
                if (writer.Write(tmp) != IFSelect_ReturnStatus.IFSelect_RetDone) throw new FeatureError("STEP export failed");
                var data = File.ReadAllBytes(tmp);
                return name != null ? NamedStep(data, name) : data;
            }
            finally
            {
                TryDelete(tmp);
            }
        }
    }

    /// <summary>A STEP string literal: quotes and backslashes doubled, other than printable ASCII as \X2\ (UTF-16) hex.</summary>
    private static string StepString(string s)
    {
        var sb = new StringBuilder();
        var wide = new StringBuilder();
        void Flush() { if (wide.Length > 0) { sb.Append("\\X2\\").Append(wide).Append("\\X0\\"); wide.Clear(); } }
        foreach (var ch in s)
        {
            var c = (int)ch;
            if (c >= 0x20 && c <= 0x7e)
            {
                Flush();
                sb.Append(c == 0x27 ? "''" : c == 0x5c ? "\\\\" : ch.ToString());
            }
            else if (c >= 0x20)
            {
                wide.Append(c.ToString("X4", CultureInfo.InvariantCulture));
            }
        }
        Flush();
        return "'" + sb + "'";
    }

    private static byte[] NamedStep(byte[] data, string name)
    {
        var text = Encoding.UTF8.GetString(data);
        var value = StepString(name);
        var named = Regex.Replace(text, "'Open CASCADE STEP translator [^']*'", _ => value);
        named = Regex.Replace(named, "FILE_NAME\\('Open CASCADE Shape Model',('[^']*'),\\('Author'\\)", m => $"FILE_NAME({value},{m.Groups[1].Value},('')");
        return Encoding.UTF8.GetBytes(named);
    }

    public static Sh ReadStep(string text, Action<double>? progress = null, CancellationToken cancel = default,
        Action<ReadStage, double>? stagedProgress = null)
    {
        cancel.ThrowIfCancellationRequested();
        var tmp = TempPath("step");
        try
        {
            File.WriteAllText(tmp, text, new UTF8Encoding(false));
            return ReadStepFile(tmp, progress, cancel, stagedProgress);
        }
        finally
        {
            TryDelete(tmp);
        }
    }

    /// <summary>
    /// Reads a STEP file in place. For a file the user just chose this avoids the
    /// copy a text read needs, which is a full write and read of a large file.
    /// <paramref name="progress"/> receives OCCT's overall transfer position (0..1).
    /// <paramref name="stagedProgress"/> receives the parse and transfer phases
    /// separately, and <paramref name="cancel"/> stops the read between chunks.
    /// </summary>
    public static Sh ReadStepFile(string path, Action<double>? progress = null, CancellationToken cancel = default,
        Action<ReadStage, double>? stagedProgress = null)
    {
        cancel.ThrowIfCancellationRequested();
        var reader = new STEPControl_Reader();
        stagedProgress?.Invoke(ReadStage.Parsing, 0);
        IFSelect_ReturnStatus status;
        if (cancel.CanBeCanceled || stagedProgress != null)
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var stream = new ProgressStream(file, file.Length, cancel,
                stagedProgress == null ? null : f => stagedProgress(ReadStage.Parsing, f));
            try
            {
                status = reader.ReadStream(path, stream);
            }
            catch (Exception) when (cancel.IsCancellationRequested)
            {
                throw new OperationCanceledException(cancel);
            }
        }
        else
        {
            status = reader.ReadFile(path);
        }
        cancel.ThrowIfCancellationRequested();
        if (status != IFSelect_ReturnStatus.IFSelect_RetDone) throw new FeatureError("The STEP file could not be read");
        if (stagedProgress != null)
        {
            stagedProgress(ReadStage.Parsing, 1);
            stagedProgress(ReadStage.Transferring, 0);
        }
        if (progress == null && stagedProgress == null)
        {
            reader.TransferRoots(new Message_ProgressRange());
        }
        else
        {
            var relay = new ProgressRelay(f =>
            {
                progress?.Invoke(f);
                stagedProgress?.Invoke(ReadStage.Transferring, f);
            }, cancel);
            try
            {
                reader.TransferRoots(relay.Start());
            }
            catch (Exception) when (cancel.IsCancellationRequested)
            {
                throw new OperationCanceledException(cancel);
            }
            GC.KeepAlive(relay);
            cancel.ThrowIfCancellationRequested();
        }
        var shape = reader.OneShape();
        if (IsEmpty(shape)) throw new FeatureError("The STEP file contains no geometry");
        cancel.ThrowIfCancellationRequested();
        return shape;
    }

    /// <summary>The shape as BREP text, for the lightweight stored import path.</summary>
    public static string WriteBrep(Sh shape)
    {
        var tmp = TempPath("brep");
        try
        {
            BRepTools.Write(shape, tmp);
            if (!File.Exists(tmp)) throw new FeatureError("BREP export failed");
            return File.ReadAllText(tmp, Encoding.UTF8);
        }
        finally
        {
            TryDelete(tmp);
        }
    }

    public static Sh ReadBrep(string text)
    {
        var tmp = TempPath("brep");
        try
        {
            File.WriteAllText(tmp, text, new UTF8Encoding(false));
            var shape = new TopoDS_Shape();
            var builder = new BRep_Builder();
            if (!BRepTools.Read(shape, tmp, builder)) throw new FeatureError("The BREP file could not be read");
            if (IsEmpty(shape)) throw new FeatureError("The BREP file contains no geometry");
            return shape;
        }
        finally
        {
            TryDelete(tmp);
        }
    }

    /// <summary>Writes the shape to a file in OCCT's binary BREP format: a third of the size of
    /// the text form and around five times faster to read back.</summary>
    public static void WriteBrepBinary(Sh shape, string path)
    {
        if (!BinTools.Write(shape, path) || !File.Exists(path)) throw new FeatureError("BREP export failed");
    }

    /// <summary>Reads a binary BREP file, as written by <see cref="WriteBrepBinary"/>.</summary>
    public static Sh ReadBrepBinary(string path)
    {
        var shape = new TopoDS_Shape();
        if (!BinTools.Read(shape, path)) throw new FeatureError("The BREP file could not be read");
        if (IsEmpty(shape)) throw new FeatureError("The BREP file contains no geometry");
        return shape;
    }

    private static string TempPath(string ext) => Path.Combine(Path.GetTempPath(), $"bk3d-{Guid.NewGuid():N}.{ext}");

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception err) { Diagnostics.Report($"OCCT: could not delete temporary file {path}", err); }
    }
}

/// <summary>
/// Relays OCCT's overall progress (0..1) to a callback. OCCT weighs progress by
/// entity rather than time, so the value can hold still while one large shape is
/// handled; only whole-percent changes are reported.
/// </summary>
internal sealed class ProgressRelay : Message_ProgressIndicator
{
    private readonly Action<double> _report;
    private readonly CancellationToken _cancel;
    private int _last = -1;

    public ProgressRelay(Action<double> report, CancellationToken cancel = default)
    {
        _report = report;
        _cancel = cancel;
    }

    protected override void Show(Message_ProgressScope theScope, bool isForce)
    {
        int pct;
        try { pct = (int)(GetPosition() * 100); }
        catch (Exception err) when (err is not OutOfMemoryException)
        {
            Diagnostics.Report("OCCT: progress query failed", err);
            return;
        }
        if (pct <= _last) return;
        _last = pct;
        _report(pct / 100.0);
    }

    protected override bool UserBreak() => _cancel.IsCancellationRequested;
}

/// <summary>
/// A read-only, seekable view of a file that reports how much of it the STEP
/// parser has consumed and turns a cancelled read into an early end of stream.
/// </summary>
internal sealed class ProgressStream : Stream
{
    private readonly Stream _inner;
    private readonly long _length;
    private readonly CancellationToken _cancel;
    private readonly Action<double>? _progress;
    private long _read;
    private int _lastPct = -1;

    public ProgressStream(Stream inner, long length, CancellationToken cancel, Action<double>? progress)
    {
        _inner = inner;
        _length = length;
        _cancel = cancel;
        _progress = progress;
    }

    public override bool CanRead => true;
    public override bool CanSeek => _inner.CanSeek;
    public override bool CanWrite => false;
    public override long Length => _length;

    public override long Position
    {
        get => _inner.Position;
        set => _inner.Position = value;
    }

    public override void Flush() { }

    public override int Read(byte[] buffer, int offset, int count)
    {
        if (_cancel.IsCancellationRequested) return 0;
        var n = _inner.Read(buffer, offset, count);
        if (n > 0) Track(n);
        return n;
    }

    public override int Read(Span<byte> buffer)
    {
        if (_cancel.IsCancellationRequested) return 0;
        var n = _inner.Read(buffer);
        if (n > 0) Track(n);
        return n;
    }

    public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        // The caller owns the underlying FileStream.
    }

    private void Track(int count)
    {
        _read += count;
        if (_progress == null) return;
        var pct = _length > 0 ? (int)(Math.Min(_read, _length) * 100 / _length) : 0;
        if (pct <= _lastPct) return;
        _lastPct = pct;
        _progress(pct / 100.0);
    }
}
