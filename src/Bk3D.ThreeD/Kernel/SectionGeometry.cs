// Section geometry of a cut part: exact section faces (with holes), logical
// section edges and corner vertices built from the B-rep intersection with a
// cutting plane. These are the entities section PMI measurements work on.

using System.Globalization;
using Bk3D.Core;
using Bk3D.ThreeD.Model;
using Bk3D.ThreeD.Render;
using OCC.Core.BRepAdaptor;
using OCC.Core.BRepAlgoAPI;
using OCC.Core.BRepBuilderAPI;
using OCC.Core.GCPnts;
using OCC.Core.gp;
using OCC.Core.TopoDS;
using Sh = OCC.Core.TopoDS.TopoDS_Shape;

namespace Bk3D.ThreeD.Kernel;

public sealed class SectionFaceInfo
{
    public int Index { get; set; }
    public string Name { get; set; } = "";
    public Vec3 Normal { get; set; }
    public Vec3 Center { get; set; }
    public double Area { get; set; }
    public Frame Frame { get; set; }
    /// <summary>Outer boundary in the section plane's local 2D coordinates.</summary>
    public Vec2[] OuterLoop { get; set; } = Array.Empty<Vec2>();
    public List<Vec2[]> Holes { get; set; } = new();
    /// <summary>World-space triangle vertices, 9 floats per triangle.</summary>
    public float[] Triangles { get; set; } = Array.Empty<float>();
    public Sh Shape { get; set; } = null!;
}

public sealed class SectionEdgeInfo
{
    public int Index { get; set; }
    public string Name { get; set; } = "";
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
    public IReadOnlyList<Vec3[]> Polylines { get; set; } = Array.Empty<Vec3[]>();
    public Sh Shape { get; set; } = null!;
}

public sealed class SectionVertexInfo
{
    public int Index { get; set; }
    public string Name { get; set; } = "";
    public Vec3 P { get; set; }
}

/// <summary>The part's intersection with a cutting plane, rebuilt when the plane or body changes.</summary>
public sealed class SectionModel
{
    public string Key { get; }
    public SectionPlane? Plane { get; }
    public Vec3 Normal { get; }
    public double Offset { get; }
    public Frame Frame { get; }
    public IReadOnlyList<SectionFaceInfo> Faces { get; }
    public IReadOnlyList<SectionEdgeInfo> Edges { get; }
    public IReadOnlyList<SectionVertexInfo> Vertices { get; }
    public bool HasGeometry => Faces.Count > 0 || Edges.Count > 0 || Vertices.Count > 0;

    private sealed class BuildResult
    {
        public int RawCount;
        public int Dangling;
        public int Skipped;
        public List<SectionFaceInfo> Faces = new();
        public List<SectionEdgeInfo> Edges = new();
        public List<SectionVertexInfo> Vertices = new();
        public bool Complete => RawCount > 0 && Dangling == 0 && Skipped == 0 && Faces.Count > 0;
        public int Issues => Dangling + Skipped + (Faces.Count == 0 ? 1 : 0);
        public double Area => Faces.Sum(f => f.Area);
    }

    private SectionModel(string key, SectionPlane? plane, Vec3 normal, double offset, Frame frame,
        List<SectionFaceInfo> faces, List<SectionEdgeInfo> edges, List<SectionVertexInfo> vertices)
    {
        Key = key;
        Plane = plane;
        Normal = normal;
        Offset = offset;
        Frame = frame;
        Faces = faces;
        Edges = edges;
        Vertices = vertices;
    }

    /// <summary>Normalised key of a cutting plane; identical planes built separately share a key.</summary>
    public static string KeyOf(SectionPlane? plane)
    {
        if (plane is null) return "";
        var len = Vec.Len(plane.Normal);
        if (!(len > 1e-12) || !double.IsFinite(len) || !double.IsFinite(plane.Offset)) return "";
        var n = Vec.Scale(plane.Normal, 1 / len);
        var offset = plane.Offset / len;
        return KeyOf(n, offset);
    }

    private static string KeyOf(Vec3 n, double offset) => string.Create(CultureInfo.InvariantCulture,
        $"{n.X:R}|{n.Y:R}|{n.Z:R}|{offset:R}");

    private static SectionModel Empty(SectionPlane? plane, Vec3 n = default, double offset = 0, Frame frame = default, string key = "") =>
        new(key, plane, n, offset, frame, new(), new(), new());

    public bool ContainsFace(SectionFaceInfo face, Vec3 p)
    {
        var lp = Vec.ToLocal(Frame, p);
        if (!PointInPoly(lp, face.OuterLoop, includeBoundary: true)) return false;
        foreach (var hole in face.Holes)
            if (PointInPoly(lp, hole, includeBoundary: false)) return false;
        return true;
    }

    public SectionFaceInfo? FaceAt(Vec3 p)
    {
        if (Faces.Count == 0) return null;
        foreach (var face in Faces)
            if (ContainsFace(face, p)) return face;
        return null;
    }

    public static SectionModel Build(Sh? body, SectionPlane? plane)
    {
        if (plane is null || body is null || body.IsNull()) return Empty(plane);
        var len = Vec.Len(plane.Normal);
        if (!(len > 1e-12) || !double.IsFinite(len) || !double.IsFinite(plane.Offset)) return Empty(plane);
        var n = Vec.Scale(plane.Normal, 1 / len);
        var offset = plane.Offset / len;
        var origin = Vec.Scale(n, offset);
        var frame = Planes.PlaneFrame(origin, n);
        var key = KeyOf(n, offset);
        var empty = Empty(plane, n, offset, frame, key);
        try
        {
            var diag = 1.0;
            var box = Occ.Bbox(body);
            if (box is { } b)
            {
                var d = Vec.Dist(b.Min, b.Max);
                if (d > 0 && double.IsFinite(d)) diag = d;
            }
            var joinTol = Math.Max(1e-6, diag * 1e-8);
            var sampleTol = Math.Max(1e-4, Math.Min(diag * 5e-4, 1.0));

            var first = BuildAt(body, n, offset, frame, joinTol, sampleTol, diag);
            if (first.RawCount == 0 || first.Complete)
                return new SectionModel(key, plane, n, offset, frame, first.Faces, first.Edges, first.Vertices);

            // OCC's section can drop an edge when the plane sits within the body tolerance of a
            // coincident face; a tolerance-sized nudge recovers the complete intersection.
            var best = first;
            var delta = Math.Max(joinTol * 4, diag * 1e-7);
            foreach (var off in new[] { offset + delta, offset - delta })
            {
                var cand = BuildAt(body, n, off, frame, joinTol, sampleTol, diag);
                if (cand.RawCount == 0) continue;
                if (cand.Complete) { best = cand; break; }
                if (cand.Issues < best.Issues || (cand.Issues == best.Issues && cand.Area > best.Area)) best = cand;
            }
            return new SectionModel(key, plane, n, offset, frame, best.Faces, best.Edges, best.Vertices);
        }
        catch (Exception err) when (err is not OutOfMemoryException)
        {
            Diagnostics.Report("OCCT: section geometry failed; the section is shown without PMI targets", err);
            return empty;
        }
    }

    private static BuildResult BuildAt(Sh body, Vec3 n, double offset, Frame frame, double joinTol, double sampleTol, double diag)
    {
        const double angular = 0.12;
        try
        {
            var pln = new gp_Pln(Occ.Pnt(Vec.Scale(n, offset)), Occ.Gdir(n));
            var section = new BRepAlgoAPI_Section(body, pln, true);
            section.Build();
            if (!section.IsDone()) return new BuildResult();
            var shape = section.Shape();
            if (shape == null || shape.IsNull()) return new BuildResult();
            var edgeShapes = Occ.SubShapes(shape, TopoKind.edge);
            if (edgeShapes.Count == 0) return new BuildResult();

            var raw = new List<RawEdge>();
            foreach (var esh in edgeShapes)
            {
                EdgeDesc desc;
                try { desc = Occ.DescribeEdge(esh); }
                catch (Exception err) when (err is not OutOfMemoryException)
                {
                    Diagnostics.Report("OCCT: section edge description failed; edge skipped", err);
                    continue;
                }
                if (!(desc.Length > joinTol * 0.1)) continue;
                var poly = SampleEdge(esh, desc, angular, sampleTol, joinTol);
                if (poly.Length < 2) continue;
                var cand = new RawEdge { Shape = esh, Desc = desc, Poly = poly };
                if (raw.Any(r => IsDuplicate(r, cand, joinTol))) continue;
                raw.Add(cand);
            }
            if (raw.Count == 0) return new BuildResult();

            var loops = BuildLoops(raw, frame, joinTol, diag, out var dangling);
            var faces = BuildFaces(raw, loops, frame, n, pln, sampleTol, joinTol, out var skipped);
            var edges = BuildEdges(raw, joinTol);
            var vertices = BuildVertices(edges, joinTol);
            return new BuildResult
            {
                RawCount = raw.Count,
                Dangling = dangling,
                Skipped = skipped,
                Faces = faces,
                Edges = edges,
                Vertices = vertices,
            };
        }
        catch (Exception err) when (err is not OutOfMemoryException)
        {
            Diagnostics.Report("OCCT: section geometry failed; the section is shown without PMI targets", err);
            return new BuildResult();
        }
    }

    // ---- raw edge sampling ----

    private sealed class RawEdge
    {
        public Sh Shape = null!;
        public EdgeDesc Desc = null!;
        public Vec3[] Poly = Array.Empty<Vec3>();
    }

    private static Vec3[] SampleEdge(Sh edgeShape, EdgeDesc d, double angular, double tolerance, double joinTol)
    {
        if (d.Type == "line") return new[] { d.A, d.B };
        try
        {
            var ad = new BRepAdaptor_Curve(TopoDS.Edge(edgeShape));
            var f = ad.FirstParameter();
            var l = ad.LastParameter();
            var td = new GCPnts_TangentialDeflection(ad, f, l, angular, tolerance, 2, 1e-9, 1e-7);
            var count = td.NbPoints();
            if (count >= 2)
            {
                var pts = new List<Vec3>(count);
                for (var i = 1; i <= count; i++) pts.Add(Occ.Xyz(td.Value(i)));
                if (d.Closed && pts.Count > 2 && Vec.Dist(pts[0], pts[^1]) <= Math.Max(joinTol * 10, tolerance * 0.1))
                    pts.RemoveAt(pts.Count - 1);
                return pts.ToArray();
            }
        }
        catch (Exception err) when (err is not OutOfMemoryException)
        {
            Diagnostics.Report("OCCT: section edge sampling failed; uniform fallback used", err);
        }
        if (d.Closed)
        {
            var pts = new List<Vec3>();
            const int segments = 48;
            var ad = new BRepAdaptor_Curve(TopoDS.Edge(edgeShape));
            var f = ad.FirstParameter();
            var l = ad.LastParameter();
            for (var i = 0; i < segments; i++)
            {
                var t = f + (l - f) * i / segments;
                pts.Add(Occ.Xyz(ad.Value(t)));
            }
            return pts.ToArray();
        }
        return new[] { d.A, d.Mid, d.B };
    }

    private static bool IsDuplicate(RawEdge a, RawEdge b, double tol)
    {
        if (a.Desc.Type != b.Desc.Type || Math.Abs(a.Desc.Length - b.Desc.Length) > tol) return false;
        var da = a.Desc;
        var db = b.Desc;
        var sameEnds = (Near(da.A, db.A, tol) && Near(da.B, db.B, tol))
            || (Near(da.A, db.B, tol) && Near(da.B, db.A, tol));
        if (da.Closed)
        {
            if (!a.Poly.Any(pa => b.Poly.Any(pb => Near(pa, pb, tol * 10)))) return false;
            if (da.Center is Vec3 ca && db.Center is Vec3 cb && !Near(ca, cb, tol * 10)) return false;
            if (da.Radius is double ra && db.Radius is double rb && Math.Abs(ra - rb) > tol * 10) return false;
            return true;
        }
        return sameEnds && Near(da.Mid, db.Mid, tol * 10);
    }

    private static bool Near(Vec3 a, Vec3 b, double tol) => Vec.Dist(a, b) <= tol;

    // ---- loops ----

    private sealed class RawLoop
    {
        public List<Vec3> Points = new();
        public List<int> Edges = new();
        public List<bool> Flips = new();
        public Vec2[] Local = Array.Empty<Vec2>();
        public double Area2;
        public double Area => Math.Abs(Area2) * 0.5;
        public int Depth;
    }

    private static List<RawLoop> BuildLoops(List<RawEdge> raw, Frame frame, double joinTol, double diag, out int dangling)
    {
        dangling = 0;
        var loops = new List<RawLoop>();
        var open = new List<int>();
        for (var i = 0; i < raw.Count; i++)
        {
            if (!raw[i].Desc.Closed) { open.Add(i); continue; }
            var pts = TrimClosed(new List<Vec3>(raw[i].Poly), joinTol);
            if (pts.Count >= 3) loops.Add(MakeLoop(pts, new List<int> { i }, new List<bool> { false }, frame));
        }
        if (open.Count > 0)
        {
            var endCount = open.Count * 2;
            var parent = new int[endCount];
            for (var i = 0; i < endCount; i++) parent[i] = i;
            int Find(int x)
            {
                while (parent[x] != x)
                {
                    parent[x] = parent[parent[x]];
                    x = parent[x];
                }
                return x;
            }
            void Union(int a, int b)
            {
                a = Find(a);
                b = Find(b);
                if (a != b) parent[b] = a;
            }
            var ends = new Vec3[endCount];
            for (var k = 0; k < open.Count; k++)
            {
                var d = raw[open[k]].Desc;
                ends[2 * k] = d.A;
                ends[2 * k + 1] = d.B;
            }
            for (var i = 0; i < endCount; i++)
                for (var j = i + 1; j < endCount; j++)
                    if (Near(ends[i], ends[j], joinTol)) Union(i, j);

            // Valid sections are closed; bridge tiny gaps between dangling ends left by OCC's
            // section approximation (typically far below the model tolerance).
            var bridgeTol = Math.Min(0.01, Math.Max(joinTol * 10, diag * 1e-5));
            while (true)
            {
                var degree = new Dictionary<int, int>();
                for (var i = 0; i < endCount; i++)
                {
                    var r = Find(i);
                    degree[r] = degree.GetValueOrDefault(r) + 1;
                }
                var best = double.MaxValue;
                var ba = -1;
                var bb = -1;
                for (var i = 0; i < endCount; i++)
                {
                    if (degree[Find(i)] != 1) continue;
                    for (var j = i + 1; j < endCount; j++)
                    {
                        if (degree[Find(j)] != 1 || Find(j) == Find(i)) continue;
                        var gap = Vec.Dist(ends[i], ends[j]);
                        if (gap <= bridgeTol && gap < best) { best = gap; ba = i; bb = j; }
                    }
                }
                if (ba < 0) break;
                Union(ba, bb);
            }

            var nodeIds = new Dictionary<int, int>();
            int NodeAt(int end)
            {
                var r = Find(end);
                if (!nodeIds.TryGetValue(r, out var id))
                {
                    id = nodeIds.Count;
                    nodeIds[r] = id;
                }
                return id;
            }
            var halfCount = open.Count * 2;
            var active = new bool[halfCount];
            var from = new int[halfCount];
            var to = new int[halfCount];
            var edgeOf = new int[halfCount];
            var flipOf = new bool[halfCount];
            var angle = new double[halfCount];
            for (var k = 0; k < open.Count; k++)
            {
                var rawIndex = open[k];
                var na = NodeAt(2 * k);
                var nb = NodeAt(2 * k + 1);
                if (na == nb)
                {
                    var pts = TrimClosed(new List<Vec3>(raw[rawIndex].Poly), joinTol);
                    if (pts.Count >= 3) loops.Add(MakeLoop(pts, new List<int> { rawIndex }, new List<bool> { false }, frame));
                    continue;
                }
                for (var side = 0; side < 2; side++)
                {
                    var h = 2 * k + side;
                    active[h] = true;
                    from[h] = side == 0 ? na : nb;
                    to[h] = side == 0 ? nb : na;
                    edgeOf[h] = rawIndex;
                    flipOf[h] = side == 1;
                    var poly = raw[rawIndex].Poly;
                    Vec3 p0, p1;
                    if (side == 0)
                    {
                        p0 = poly[0];
                        p1 = poly[1];
                    }
                    else
                    {
                        p0 = poly[^1];
                        p1 = poly[^2];
                    }
                    var l0 = Vec.ToLocal(frame, p0);
                    var l1 = Vec.ToLocal(frame, p1);
                    angle[h] = Math.Atan2(l1.Y - l0.Y, l1.X - l0.X);
                }
            }
            var outgoing = new List<int>[nodeIds.Count];
            for (var i = 0; i < outgoing.Length; i++) outgoing[i] = new List<int>();
            for (var h = 0; h < halfCount; h++)
                if (active[h]) outgoing[from[h]].Add(h);
            var pos = new int[halfCount];
            for (var i = 0; i < outgoing.Length; i++)
            {
                var list = outgoing[i];
                list.Sort((x, y) =>
                {
                    var c = angle[x].CompareTo(angle[y]);
                    return c != 0 ? c : x.CompareTo(y);
                });
                for (var j = 0; j < list.Count; j++) pos[list[j]] = j;
            }

            // Each bounded planar face is traversed with its interior on the left (positive area
            // in the right-handed plane frame); the reversed outer cycles are discarded.
            var visited = new bool[halfCount];
            dangling = outgoing.Count(o => o.Count == 1);
            for (var h0 = 0; h0 < halfCount; h0++)
            {
                if (!active[h0] || visited[h0]) continue;
                var cycle = new List<int>();
                var h = h0;
                var guard = 0;
                while (guard++ <= halfCount)
                {
                    if (!active[h] || visited[h]) break;
                    visited[h] = true;
                    cycle.Add(h);
                    var outs = outgoing[to[h]];
                    if (outs.Count == 0) break;
                    var next = (pos[h ^ 1] - 1 + outs.Count) % outs.Count;
                    h = outs[next];
                    if (h == h0) break;
                }
                if (guard > halfCount || cycle.Count == 0) continue;
                var pts = new List<Vec3>();
                var edges = new List<int>(cycle.Count);
                var flips = new List<bool>(cycle.Count);
                void Append(Vec3 p)
                {
                    if (pts.Count == 0 || !Near(pts[^1], p, joinTol)) pts.Add(p);
                }
                foreach (var he in cycle)
                {
                    var r = edgeOf[he];
                    var poly = raw[r].Poly;
                    edges.Add(r);
                    flips.Add(flipOf[he]);
                    if (!flipOf[he])
                        for (var k = 0; k < poly.Length; k++) Append(poly[k]);
                    else
                        for (var k = poly.Length - 1; k >= 0; k--) Append(poly[k]);
                }
                var trimmed = TrimClosed(pts, joinTol);
                if (trimmed.Count < 3) continue;
                var loop = MakeLoop(trimmed, edges, flips, frame);
                if (loop.Area2 > 0) loops.Add(loop);
            }
        }

        foreach (var loop in loops)
        {
            if (Math.Abs(loop.Area2) < 1e-12) continue;
            loop.Depth = 0;
            foreach (var other in loops)
            {
                if (ReferenceEquals(other, loop) || Math.Abs(other.Area2) < 1e-12) continue;
                if (PointInPoly(loop.Local[0], other.Local, includeBoundary: false)) loop.Depth++;
            }
        }
        loops.RemoveAll(l => Math.Abs(l.Area2) < 1e-12);
        return loops;
    }

    private static List<Vec3> TrimClosed(List<Vec3> pts, double joinTol)
    {
        while (pts.Count > 1 && Near(pts[0], pts[^1], joinTol * 10)) pts.RemoveAt(pts.Count - 1);
        return pts;
    }

    private static RawLoop MakeLoop(List<Vec3> points, List<int> edges, List<bool> flips, Frame frame)
    {
        var local = new Vec2[points.Count];
        for (var i = 0; i < points.Count; i++) local[i] = Vec.ToLocal(frame, points[i]);
        return new RawLoop { Points = points, Edges = edges, Flips = flips, Local = local, Area2 = SignedArea2(local) };
    }

    private static double SignedArea2(Vec2[] poly)
    {
        double sum = 0;
        for (var i = 0; i < poly.Length; i++)
        {
            var a = poly[i];
            var b = poly[(i + 1) % poly.Length];
            sum += a.X * b.Y - a.Y * b.X;
        }
        return sum;
    }

    internal static bool PointInPoly(Vec2 p, Vec2[] poly, bool includeBoundary)
    {
        var n = poly.Length;
        if (n < 3) return false;
        var inside = false;
        for (int i = 0, j = n - 1; i < n; j = i++)
        {
            var a = poly[j];
            var b = poly[i];
            if (includeBoundary && DistPointSegment(p, a, b) <= 1e-9) return true;
            if ((a.Y > p.Y) != (b.Y > p.Y))
            {
                var x = a.X + (p.Y - a.Y) * (b.X - a.X) / (b.Y - a.Y);
                if (p.X < x) inside = !inside;
            }
        }
        return inside;
    }

    private static double DistPointSegment(Vec2 p, Vec2 a, Vec2 b)
    {
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        var len2 = dx * dx + dy * dy;
        if (len2 <= 1e-30) return Math.Sqrt((p.X - a.X) * (p.X - a.X) + (p.Y - a.Y) * (p.Y - a.Y));
        var t = Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / len2, 0, 1);
        var qx = a.X + dx * t;
        var qy = a.Y + dy * t;
        return Math.Sqrt((p.X - qx) * (p.X - qx) + (p.Y - qy) * (p.Y - qy));
    }

    // ---- faces ----

    private static List<SectionFaceInfo> BuildFaces(List<RawEdge> raw, List<RawLoop> loops, Frame frame, Vec3 n,
        gp_Pln pln, double sampleTol, double joinTol, out int skipped)
    {
        skipped = 0;
        var faces = new List<SectionFaceInfo>();
        if (loops.Count == 0) return faces;
        var outers = loops.Where(l => l.Depth % 2 == 0).ToList();
        var holes = loops.Where(l => l.Depth % 2 == 1).ToList();
        var holesByOuter = new Dictionary<RawLoop, List<RawLoop>>();
        foreach (var outer in outers) holesByOuter[outer] = new List<RawLoop>();
        foreach (var hole in holes)
        {
            RawLoop? parent = null;
            foreach (var outer in outers)
            {
                if (!PointInPoly(hole.Local[0], outer.Local, includeBoundary: false)) continue;
                if (parent == null || outer.Area < parent.Area) parent = outer;
            }
            if (parent != null) holesByOuter[parent].Add(hole);
        }

        foreach (var outer in outers)
        {
            var attached = holesByOuter[outer];
            var expected = outer.Area - attached.Sum(h => h.Area);
            var threshold = Math.Max(outer.Area * 0.03, 1e-6);
            Sh? bestShape = null;
            var bestArea = 0.0;
            var bestCenter = default(Vec3);
            var bestErr = double.MaxValue;
            foreach (var holesPositive in attached.Count == 0 ? new[] { false } : new[] { false, true })
            {
                var sh = TryBuildExactFace(pln, raw, outer, attached, holesPositive);
                if (sh == null) continue;
                var (center, area) = Occ.FaceProps(sh);
                var err = Math.Abs(area - expected);
                if (err < bestErr)
                {
                    bestErr = err;
                    bestShape = sh;
                    bestArea = area;
                    bestCenter = center;
                }
                if (err <= threshold) break;
            }
            if (bestShape == null)
            {
                foreach (var holesPositive in attached.Count == 0 ? new[] { false } : new[] { false, true })
                {
                    var sh = TryBuildPolygonFace(pln, outer, attached, holesPositive);
                    if (sh == null) continue;
                    var (center, area) = Occ.FaceProps(sh);
                    var err = Math.Abs(area - expected);
                    if (err < bestErr)
                    {
                        bestErr = err;
                        bestShape = sh;
                        bestArea = area;
                        bestCenter = center;
                    }
                    if (err <= threshold) break;
                }
            }
            if (bestShape == null) { skipped++; continue; }
            faces.Add(new SectionFaceInfo
            {
                Normal = n,
                Center = bestCenter,
                Area = bestArea,
                Frame = frame,
                OuterLoop = outer.Local,
                Holes = attached.Select(h => h.Local).ToList(),
                Triangles = MeshTriangles(bestShape, sampleTol),
                Shape = bestShape,
            });
        }

        faces.Sort((a, b) =>
        {
            var c = a.Center.X.CompareTo(b.Center.X);
            if (c != 0) return c;
            c = a.Center.Y.CompareTo(b.Center.Y);
            if (c != 0) return c;
            return a.Center.Z.CompareTo(b.Center.Z);
        });
        for (var i = 0; i < faces.Count; i++)
        {
            faces[i].Index = i;
            faces[i].Name = "Section Face " + (i + 1).ToString(CultureInfo.InvariantCulture);
        }
        return faces;
    }

    private static TopoDS_Wire? BuildLoopWire(List<RawEdge> raw, RawLoop loop, bool wantPositive)
    {
        var reverseAll = wantPositive ? loop.Area2 < 0 : loop.Area2 > 0;
        try
        {
            var mw = new BRepBuilderAPI_MakeWire();
            for (var k = 0; k < loop.Edges.Count; k++)
            {
                var edge = TopoDS.Edge(raw[loop.Edges[k]].Shape);
                if (loop.Flips[k] ^ reverseAll) edge = TopoDS.Edge(edge.Reversed());
                mw.Add(edge);
                if (!mw.IsDone()) return null;
            }
            return mw.IsDone() ? mw.Wire() : null;
        }
        catch (Exception err) when (err is not OutOfMemoryException)
        {
            Diagnostics.Report("OCCT: section loop wire failed", err);
            return null;
        }
    }

    private static Sh? TryBuildExactFace(gp_Pln pln, List<RawEdge> raw, RawLoop outer, List<RawLoop> holes, bool holesPositive)
    {
        try
        {
            var outerWire = BuildLoopWire(raw, outer, wantPositive: true);
            if (outerWire == null) return null;
            var maker = new BRepBuilderAPI_MakeFace(pln, outerWire, true);
            if (!maker.IsDone()) return null;
            foreach (var hole in holes)
            {
                var holeWire = BuildLoopWire(raw, hole, wantPositive: holesPositive);
                if (holeWire == null) return null;
                maker.Add(holeWire);
                if (!maker.IsDone()) return null;
            }
            return maker.IsDone() ? maker.Face() : null;
        }
        catch (Exception err) when (err is not OutOfMemoryException)
        {
            Diagnostics.Report("OCCT: section face construction failed; polygon fallback used", err);
            return null;
        }
    }

    private static Sh? TryBuildPolygonFace(gp_Pln pln, RawLoop outer, List<RawLoop> holes, bool holesPositive)
    {
        try
        {
            var outerWire = BuildPolygonWire(outer, wantPositive: true);
            if (outerWire == null) return null;
            var maker = new BRepBuilderAPI_MakeFace(pln, outerWire, true);
            if (!maker.IsDone()) return null;
            foreach (var hole in holes)
            {
                var holeWire = BuildPolygonWire(hole, wantPositive: holesPositive);
                if (holeWire == null) return null;
                maker.Add(holeWire);
                if (!maker.IsDone()) return null;
            }
            return maker.IsDone() ? maker.Face() : null;
        }
        catch (Exception err) when (err is not OutOfMemoryException)
        {
            Diagnostics.Report("OCCT: section polygon face failed", err);
            return null;
        }
    }

    private static TopoDS_Wire? BuildPolygonWire(RawLoop loop, bool wantPositive)
    {
        var pts = loop.Points;
        if (pts.Count < 3) return null;
        var reverse = wantPositive ? loop.Area2 < 0 : loop.Area2 > 0;
        var pg = new BRepBuilderAPI_MakePolygon();
        if (!reverse)
        {
            foreach (var p in pts) pg.Add(Occ.Pnt(p));
        }
        else
        {
            for (var i = pts.Count - 1; i >= 0; i--) pg.Add(Occ.Pnt(pts[i]));
        }
        pg.Close();
        return pg.IsDone() ? pg.Wire() : null;
    }

    private static float[] MeshTriangles(Sh face, double tolerance)
    {
        try
        {
            var mesh = Occ.MeshShape(face, tolerance, 0.2, true);
            var P = mesh.Positions;
            var I = mesh.Indices;
            if (P.Length < 9 || I.Length < 3) return Array.Empty<float>();
            var outPos = new List<float>(I.Length * 3);
            for (var t = 0; t + 2 < I.Length; t += 3)
            {
                var i0 = (int)I[t] * 3;
                var i1 = (int)I[t + 1] * 3;
                var i2 = (int)I[t + 2] * 3;
                if (i0 < 0 || i1 < 0 || i2 < 0 || i0 + 2 >= P.Length || i1 + 2 >= P.Length || i2 + 2 >= P.Length) continue;
                outPos.Add(P[i0]); outPos.Add(P[i0 + 1]); outPos.Add(P[i0 + 2]);
                outPos.Add(P[i1]); outPos.Add(P[i1 + 1]); outPos.Add(P[i1 + 2]);
                outPos.Add(P[i2]); outPos.Add(P[i2 + 1]); outPos.Add(P[i2 + 2]);
            }
            return outPos.ToArray();
        }
        catch (Exception err) when (err is not OutOfMemoryException)
        {
            Diagnostics.Report("OCCT: section face mesh failed; highlight fill is omitted", err);
            return Array.Empty<float>();
        }
    }

    // ---- logical edges ----

    private sealed class TempEdge
    {
        public string Type = "other";
        public Vec3 A, B, Mid;
        public double Length;
        public Vec3? Dir, Center, Axis;
        public double? Radius;
        public bool Closed;
        public List<Vec3[]> Polylines = new();
        public Sh Shape = null!;
    }

    private static List<SectionEdgeInfo> BuildEdges(List<RawEdge> raw, double joinTol)
    {
        var temps = new List<TempEdge>();
        var lineIndex = new List<int>();
        for (var i = 0; i < raw.Count; i++)
            if (raw[i].Desc.Type == "line" && !raw[i].Desc.Closed && raw[i].Desc.Length > joinTol * 0.1) lineIndex.Add(i);
        var lineParent = lineIndex.ToDictionary(i => i, i => i);
        int Find(Dictionary<int, int> parent, int x)
        {
            while (parent[x] != x)
            {
                parent[x] = parent[parent[x]];
                x = parent[x];
            }
            return x;
        }
        void Union(Dictionary<int, int> parent, int a, int b)
        {
            var ra = Find(parent, a);
            var rb = Find(parent, b);
            if (ra != rb) parent[rb] = ra;
        }
        bool Touches(RawEdge a, RawEdge b)
        {
            static bool Any(Vec3 p, EdgeDesc d, double tol) => Near(p, d.A, tol) || Near(p, d.B, tol);
            return Any(a.Desc.A, b.Desc, joinTol) || Any(a.Desc.B, b.Desc, joinTol);
        }
        bool Collinear(RawEdge a, RawEdge b)
        {
            if (a.Desc.Dir is not Vec3 da || b.Desc.Dir is not Vec3 db) return false;
            var ua = Vec.Normalize(da);
            var ub = Vec.Normalize(db);
            if (Vec.Len(ua) < 0.5 || Vec.Len(ub) < 0.5) return false;
            if (Math.Abs(Vec.Dot(ua, ub)) < 1 - 1e-7) return false;
            double DistLine(Vec3 p)
            {
                var v = Vec.Sub(p, a.Desc.A);
                return Vec.Len(Vec.Cross(v, ua));
            }
            return DistLine(b.Desc.A) <= joinTol && DistLine(b.Desc.B) <= joinTol;
        }
        for (var i = 0; i < lineIndex.Count; i++)
            for (var j = i + 1; j < lineIndex.Count; j++)
                if (Touches(raw[lineIndex[i]], raw[lineIndex[j]]) && Collinear(raw[lineIndex[i]], raw[lineIndex[j]]))
                    Union(lineParent, lineIndex[i], lineIndex[j]);

        foreach (var group in lineIndex.GroupBy(i => Find(lineParent, i)))
        {
            var groupRaw = group.Select(i => raw[i]).ToList();
            if (groupRaw.Count == 1)
            {
                var r = groupRaw[0];
                temps.Add(new TempEdge
                {
                    Type = "line", A = r.Desc.A, B = r.Desc.B, Mid = r.Desc.Mid, Length = r.Desc.Length,
                    Dir = r.Desc.Dir, Closed = false, Polylines = { r.Poly }, Shape = r.Shape,
                });
                continue;
            }
            var pts = groupRaw.SelectMany(r => new[] { r.Desc.A, r.Desc.B }).ToList();
            Vec3 fa = pts[0], fb = pts[0];
            var best = -1.0;
            for (var i = 0; i < pts.Count; i++)
                for (var j = i + 1; j < pts.Count; j++)
                {
                    var d = Vec.Dist(pts[i], pts[j]);
                    if (d > best) { best = d; fa = pts[i]; fb = pts[j]; }
                }
            if (!(best > joinTol)) continue;
            temps.Add(new TempEdge
            {
                Type = "line", A = fa, B = fb, Mid = (fa + fb) * 0.5, Length = best,
                Dir = Vec.Normalize(fb - fa), Closed = false,
                Polylines = groupRaw.Select(r => r.Poly).ToList(),
                Shape = Occ.Compound(groupRaw.Select(r => r.Shape).ToList()),
            });
        }

        var circleIndex = new List<int>();
        for (var i = 0; i < raw.Count; i++)
        {
            var d = raw[i].Desc;
            if (d.Type == "circle" && !d.Closed && d.Center != null && d.Radius != null) circleIndex.Add(i);
        }
        var circleParent = circleIndex.ToDictionary(i => i, i => i);
        bool SameCircle(RawEdge a, RawEdge b)
        {
            if (!Touches(a, b)) return false;
            if (a.Desc.Center is not Vec3 ca || b.Desc.Center is not Vec3 cb) return false;
            if (a.Desc.Radius is not double ra || b.Desc.Radius is not double rb) return false;
            return Near(ca, cb, joinTol * 10) && Math.Abs(ra - rb) <= joinTol * 10;
        }
        for (var i = 0; i < circleIndex.Count; i++)
            for (var j = i + 1; j < circleIndex.Count; j++)
                if (SameCircle(raw[circleIndex[i]], raw[circleIndex[j]]))
                    Union(circleParent, circleIndex[i], circleIndex[j]);

        var consumed = new HashSet<int>();
        foreach (var group in circleIndex.GroupBy(i => Find(circleParent, i)))
        {
            var groupRaw = group.Select(i => raw[i]).ToList();
            foreach (var i in group) consumed.Add(i);
            var first = groupRaw[0].Desc;
            var center = first.Center!.Value;
            var radius = first.Radius!.Value;
            var total = groupRaw.Sum(r => r.Desc.Length);
            var closed = groupRaw.Count == 1 && groupRaw[0].Desc.Closed
                || Math.Abs(total - 2 * Math.PI * radius) <= Math.Max(joinTol * 10, radius * 1e-3);
            var longest = groupRaw.OrderByDescending(r => r.Desc.Length).First();
            var mid = longest.Desc.Mid;
            Vec3 a, b;
            if (closed)
            {
                a = mid;
                b = mid;
            }
            else
            {
                var ends = new List<Vec3>();
                foreach (var r in groupRaw)
                {
                    foreach (var p in new[] { r.Desc.A, r.Desc.B })
                    {
                        var count = groupRaw.Sum(r2 =>
                            (Near(r2.Desc.A, p, joinTol) ? 1 : 0) + (Near(r2.Desc.B, p, joinTol) ? 1 : 0));
                        if (count == 1) ends.Add(p);
                    }
                }
                if (ends.Count == 2)
                {
                    a = ends[0];
                    b = ends[1];
                }
                else if (ends.Count > 2)
                {
                    Vec3 ea = ends[0], eb = ends[0];
                    var best = -1.0;
                    for (var i = 0; i < ends.Count; i++)
                        for (var j = i + 1; j < ends.Count; j++)
                        {
                            var d = Vec.Dist(ends[i], ends[j]);
                            if (d > best) { best = d; ea = ends[i]; eb = ends[j]; }
                        }
                    a = ea;
                    b = eb;
                }
                else
                {
                    a = groupRaw[0].Desc.A;
                    b = groupRaw[0].Desc.B;
                }
            }
            temps.Add(new TempEdge
            {
                Type = "circle", A = a, B = b, Mid = mid, Length = closed ? 2 * Math.PI * radius : total,
                Center = center, Axis = first.Axis, Radius = radius, Dir = null, Closed = closed,
                Polylines = groupRaw.Select(r => r.Poly).ToList(),
                Shape = groupRaw.Count == 1 ? groupRaw[0].Shape : Occ.Compound(groupRaw.Select(r => r.Shape).ToList()),
            });
        }

        for (var i = 0; i < raw.Count; i++)
        {
            if (consumed.Contains(i)) continue;
            var r = raw[i];
            if (lineIndex.Contains(i)) continue;
            var d = r.Desc;
            if (d.Type == "line") continue;
            if (d.Type == "circle")
            {
                // Closed raw circles (and any circle edge not in the arc groups).
                temps.Add(new TempEdge
                {
                    Type = "circle", A = d.A, B = d.B, Mid = d.Mid, Length = d.Length,
                    Center = d.Center, Axis = d.Axis, Radius = d.Radius, Dir = null, Closed = d.Closed,
                    Polylines = { r.Poly }, Shape = r.Shape,
                });
                continue;
            }
            temps.Add(new TempEdge
            {
                Type = d.Type, A = d.A, B = d.B, Mid = d.Mid, Length = d.Length,
                Dir = d.Dir, Center = d.Center, Axis = d.Axis, Radius = d.Radius, Closed = d.Closed,
                Polylines = { r.Poly }, Shape = r.Shape,
            });
        }

        temps.Sort((x, y) =>
        {
            var c = x.Mid.X.CompareTo(y.Mid.X);
            if (c != 0) return c;
            c = x.Mid.Y.CompareTo(y.Mid.Y);
            if (c != 0) return c;
            c = x.Mid.Z.CompareTo(y.Mid.Z);
            if (c != 0) return c;
            c = string.CompareOrdinal(x.Type, y.Type);
            if (c != 0) return c;
            return x.Length.CompareTo(y.Length);
        });
        var result = new List<SectionEdgeInfo>(temps.Count);
        for (var i = 0; i < temps.Count; i++)
        {
            var t = temps[i];
            result.Add(new SectionEdgeInfo
            {
                Index = i,
                Name = "Section Edge " + (i + 1).ToString(CultureInfo.InvariantCulture),
                Type = t.Type,
                A = t.A, B = t.B, Mid = t.Mid, Length = t.Length,
                Dir = t.Dir, Center = t.Center, Axis = t.Axis, Radius = t.Radius, Closed = t.Closed,
                Polylines = t.Polylines, Shape = t.Shape,
            });
        }
        return result;
    }

    private static List<SectionVertexInfo> BuildVertices(List<SectionEdgeInfo> edges, double joinTol)
    {
        var points = new List<Vec3>();
        void Add(Vec3 p)
        {
            foreach (var q in points)
                if (Near(q, p, joinTol)) return;
            points.Add(p);
        }
        foreach (var e in edges)
        {
            if (e.Closed) continue;
            Add(e.A);
            Add(e.B);
        }
        points.Sort((a, b) =>
        {
            var c = a.X.CompareTo(b.X);
            if (c != 0) return c;
            c = a.Y.CompareTo(b.Y);
            if (c != 0) return c;
            return a.Z.CompareTo(b.Z);
        });
        var result = new List<SectionVertexInfo>(points.Count);
        for (var i = 0; i < points.Count; i++)
            result.Add(new SectionVertexInfo
            {
                Index = i,
                Name = "Section Vertex " + (i + 1).ToString(CultureInfo.InvariantCulture),
                P = points[i],
            });
        return result;
    }
}
