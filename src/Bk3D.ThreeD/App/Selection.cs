// Ported from reference/everything/src/parametric/src/app/selection.ts (AGPL-3.0-only).
// Selection and pre-selection (hover) of model entities and reference geometry.

using Bk3D.ThreeD.Kernel;
using Bk3D.ThreeD.Model;

namespace Bk3D.ThreeD.App;

public static class SelKinds
{
    public const string Face = "face";
    public const string Edge = "edge";
    public const string Vertex = "vertex";
    public const string Plane = "plane";
    public const string Origin = "origin";
    public const string SectionFace = "sectionFace";
    public const string SectionEdge = "sectionEdge";
    public const string SectionVertex = "sectionVertex";
    public const string DatumPlane = "datumPlane";
    public const string DatumAxis = "datumAxis";
    public const string DatumPoint = "datumPoint";
}

public sealed class SelItem
{
    public string Kind { get; set; } = SelKinds.Face;
    public int Index { get; set; }
    public string Name { get; set; } = "";
    public Vec3 P { get; set; }
    /// <summary>Plane items: base plane or planar face reference.</summary>
    public PlaneRef? Ref { get; set; }
    /// <summary>Section items: the build and cutting plane they were picked on.</summary>
    public string SectionKey { get; set; } = "";

    public static SelItem Face(int index, string name) => new() { Kind = SelKinds.Face, Index = index, Name = name };
    public static SelItem Edge(int index, string name) => new() { Kind = SelKinds.Edge, Index = index, Name = name };
    public static SelItem Vertex(Vec3 p) => new() { Kind = SelKinds.Vertex, P = p };
    public static SelItem Plane(PlaneRef planeRef) => new() { Kind = SelKinds.Plane, Ref = planeRef };
    public static SelItem Origin() => new() { Kind = SelKinds.Origin };
    public static SelItem SectionFace(int index, string name, string sectionKey, Vec3 p) =>
        new() { Kind = SelKinds.SectionFace, Index = index, Name = name, SectionKey = sectionKey, P = p };
    public static SelItem SectionEdge(int index, string name, string sectionKey, Vec3 p) =>
        new() { Kind = SelKinds.SectionEdge, Index = index, Name = name, SectionKey = sectionKey, P = p };
    public static SelItem SectionVertex(int index, string name, string sectionKey, Vec3 p) =>
        new() { Kind = SelKinds.SectionVertex, Index = index, Name = name, SectionKey = sectionKey, P = p };
    public static SelItem DatumPlane(string id, Vec3 p) => new() { Kind = SelKinds.DatumPlane, Name = id, P = p };
    public static SelItem DatumAxis(string id, Vec3 p) => new() { Kind = SelKinds.DatumAxis, Name = id, P = p };
    public static SelItem DatumPoint(string id, Vec3 p) => new() { Kind = SelKinds.DatumPoint, Name = id, P = p };

    public static bool IsSectionKind(string? kind) =>
        kind is SelKinds.SectionFace or SelKinds.SectionEdge or SelKinds.SectionVertex;
    public static bool IsDatumKind(string? kind) =>
        kind is SelKinds.DatumPlane or SelKinds.DatumAxis or SelKinds.DatumPoint;

    public SelItem WithIndex(int index) => new() { Kind = Kind, Index = index, Name = Name, P = P, Ref = Ref, SectionKey = SectionKey };

    public static bool SameItem(SelItem a, SelItem b)
    {
        if (a.Kind != b.Kind) return false;
        if (IsSectionKind(a.Kind)) return a.SectionKey == b.SectionKey && a.Index == b.Index;
        switch (a.Kind)
        {
            case SelKinds.Face:
            case SelKinds.Edge:
                return a.Index == b.Index;
            case SelKinds.Vertex:
                return Math.Abs(a.P.X - b.P.X) + Math.Abs(a.P.Y - b.P.Y) + Math.Abs(a.P.Z - b.P.Z) < 1e-9;
            case SelKinds.Plane:
            {
                if (a.Ref == null || b.Ref == null) return a.Ref == null && b.Ref == null;
                var r = b.Ref;
                return a.Ref.Kind == r.Kind && (a.Ref.Kind == "base" ? a.Ref.Plane == r.Plane : a.Ref.Face?.Name == r.Face?.Name);
            }
            case SelKinds.Origin:
                return true;
            case SelKinds.DatumPlane:
            case SelKinds.DatumAxis:
            case SelKinds.DatumPoint:
                return a.Name == b.Name;
            default:
                return false;
        }
    }

    public static FaceRef FaceRefOf(FaceInfo f) => new()
    {
        Name = f.Name,
        Sig = new FaceSig { Type = f.Type, C = f.Center, N = f.Normal, Area = f.Area },
    };

    /// <summary>A planar face as a plane reference, keeping the direction its frame's x axis comes from now.</summary>
    public static PlaneRef FacePlaneRef(FaceInfo f) => PlaneRef.OfFace(FaceRefOf(f), f.Normal is Vec3 n ? Planes.FaceFrameAxis(n) : null);

    public static EdgeRef EdgeRefOf(EdgeInfo e) => new()
    {
        Name = e.Name,
        Sig = new EdgeSig { Type = e.Type, M = e.Mid, Len = e.Length },
    };

    /// <summary>
    /// An item picked before a rebuild, on the rebuilt part: faces and edges are
    /// found again by name; a vertex stays only while an edge still ends there.
    /// Returns the same object when nothing changed and null when it vanished.
    /// </summary>
    public static SelItem? RemapItem(SelItem it, List<FaceInfo> faces, List<EdgeInfo> edges, float[]? vertices = null)
    {
        if (IsSectionKind(it.Kind)) return it;
        if (it.Kind == SelKinds.Vertex)
        {
            // Every vertex of the solid ends an edge; one that moved or went is no longer there to select.
            // (Picked vertices come from single-precision mesh data, hence the relative tolerance.)
            var p = it.P;
            var tol = 1e-5 * (1 + Math.Abs(p.X) + Math.Abs(p.Y) + Math.Abs(p.Z));
            if (vertices != null)
            {
                for (var i = 0; i + 2 < vertices.Length; i += 3)
                {
                    if (Math.Abs(vertices[i] - p.X) + Math.Abs(vertices[i + 1] - p.Y) + Math.Abs(vertices[i + 2] - p.Z) < tol) return it;
                }
                return null;
            }
            return edges.Any(e => Math.Abs(e.A.X - p.X) + Math.Abs(e.A.Y - p.Y) + Math.Abs(e.A.Z - p.Z) < tol
                || Math.Abs(e.B.X - p.X) + Math.Abs(e.B.Y - p.Y) + Math.Abs(e.B.Z - p.Z) < tol) ? it : null;
        }
        if (it.Kind == SelKinds.Face)
        {
            if (it.Index >= 0 && it.Index < faces.Count && faces[it.Index].Name == it.Name) return it;
            var i = faces.FindIndex(f => f.Name == it.Name);
            return i >= 0 ? it.WithIndex(i) : null;
        }
        if (it.Kind == SelKinds.Edge)
        {
            if (it.Index >= 0 && it.Index < edges.Count && edges[it.Index].Name == it.Name) return it;
            var i = edges.FindIndex(e => e.Name == it.Name);
            return i >= 0 ? it.WithIndex(i) : null;
        }
        return it;
    }
}

public sealed class Selection
{
    public List<SelItem> Items { get; private set; } = new();
    public SelItem? Hover { get; private set; }
    private readonly List<Action<bool>> listeners = new();

    /// <summary>Listeners learn whether only the pre-selection (hover) changed.</summary>
    public Action On(Action<bool> fn)
    {
        listeners.Add(fn);
        return () => listeners.Remove(fn);
    }

    private void Emit(bool hoverOnly = false)
    {
        foreach (var fn in listeners.ToList()) fn(hoverOnly);
    }

    public bool Has(SelItem it) => Items.Any(x => SelItem.SameItem(x, it));

    public void Set(List<SelItem> items)
    {
        Items = new List<SelItem>(items);
        Emit();
    }

    public void Add(SelItem it)
    {
        if (!Has(it))
        {
            Items.Add(it);
            Emit();
        }
    }

    public void Remove(SelItem it)
    {
        var n = Items.Count;
        Items = Items.Where(x => !SelItem.SameItem(x, it)).ToList();
        if (Items.Count != n) Emit();
    }

    public void Toggle(SelItem it)
    {
        if (Has(it)) Remove(it);
        else Add(it);
    }

    public void Clear()
    {
        if (Items.Count == 0) return;
        Items = new List<SelItem>();
        Emit();
    }

    public void SetHover(SelItem? it)
    {
        var same = (it == null && Hover == null) || (it != null && Hover != null && SelItem.SameItem(it, Hover));
        if (same) return;
        Hover = it;
        Emit(true);
    }

    public List<SelItem> OfKind(string kind) => Items.Where(x => x.Kind == kind).ToList();

    public bool RemoveWhere(Func<SelItem, bool> match)
    {
        var n = Items.Count;
        Items = Items.Where(x => !match(x)).ToList();
        if (Items.Count == n) return false;
        Emit();
        return true;
    }

    /// <summary>After a rebuild: re-map faces/edges by name, dropping items (and vertices) that vanished.</summary>
    public void Revalidate(List<FaceInfo> faces, List<EdgeInfo> edges, float[]? vertices = null)
    {
        var changed = false;
        SelItem? Remap(SelItem it)
        {
            var r = SelItem.RemapItem(it, faces, edges, vertices);
            if (!ReferenceEquals(r, it)) changed = true;
            return r;
        }
        Items = Items.Select(Remap).Where(x => x != null).Select(x => x!).ToList();
        if (Hover != null) Hover = Remap(Hover);
        if (changed) Emit();
    }
}
