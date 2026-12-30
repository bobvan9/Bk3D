// Dedicated measurement tools: each tool accepts only the entity kinds it measures
// and reports the quantity it is named for. The general Measure panel keeps its
// mixed selection for one-off measurements.

using Bk3D.Editor;
using Bk3D.ThreeD;
using Bk3D.ThreeD.App;
using Bk3D.ThreeD.Kernel;
using Bk3D.ThreeD.Model;
using Bk3D.ThreeD.Render;

namespace Bk3D.App.ThreeD;

internal enum MeasureTool
{
    PointToPoint,
    PointToLine,
    PointToFace,
    LineToLine,
    LineToFace,
    FaceToFace,
    Radius,
    Diameter,
    Angle,
}

internal static class MeasureToolInfo
{
    public static string Title(MeasureTool tool) => tool switch
    {
        MeasureTool.PointToPoint => "Point to Point",
        MeasureTool.PointToLine => "Point to Line",
        MeasureTool.PointToFace => "Point to Face",
        MeasureTool.LineToLine => "Line to Line",
        MeasureTool.LineToFace => "Line to Face",
        MeasureTool.FaceToFace => "Face to Face",
        MeasureTool.Radius => "Radius",
        MeasureTool.Diameter => "Diameter",
        MeasureTool.Angle => "Angle",
        _ => "Measure",
    };

    public static string Icon(MeasureTool tool) => tool switch
    {
        MeasureTool.PointToPoint => "measurePointToPoint",
        MeasureTool.PointToLine => "measurePointToLine",
        MeasureTool.PointToFace => "measurePointToFace",
        MeasureTool.LineToLine => "measureLineToLine",
        MeasureTool.LineToFace => "measureLineToFace",
        MeasureTool.FaceToFace => "measureFaceToFace",
        MeasureTool.Radius => "measureRadius",
        MeasureTool.Diameter => "measureDiameter",
        MeasureTool.Angle => "measureAngle",
        _ => "measure",
    };

    public static string Hint(MeasureTool tool) => tool switch
    {
        MeasureTool.PointToPoint or MeasureTool.PointToLine or MeasureTool.PointToFace
            or MeasureTool.LineToLine or MeasureTool.LineToFace or MeasureTool.FaceToFace =>
            "Pick a point, an edge or a planar face; the second pick sets the measurement: point to point, point to line, point to face, line to line, line to face or face to face.",
        MeasureTool.Radius => "Radius of a circular edge or a cylindrical or spherical face.",
        MeasureTool.Diameter => "Diameter of a circular edge or a cylindrical or spherical face.",
        MeasureTool.Angle => "Angle between two line edges, two planar faces, or a line edge and a planar face.",
        _ => "",
    };

    public static PickFilter Filter(MeasureTool tool) => tool switch
    {
        MeasureTool.PointToPoint or MeasureTool.PointToLine or MeasureTool.PointToFace
            or MeasureTool.LineToLine or MeasureTool.LineToFace or MeasureTool.FaceToFace => PairFilter(),
        MeasureTool.Radius or MeasureTool.Diameter => new PickFilter { Face = true, Edge = true, RadiusOnly = true },
        MeasureTool.Angle => new PickFilter { Edge = true, PlanarOnly = true, LinearOnly = true, DatumAxis = true, DatumPlane = true },
        _ => new PickFilter(),
    };

    /// <summary>The pair tools share one pick set: the two entities the user picks decide which of the
    /// six measurements is taken, so narrowing the filter per tool would only ask for mode switching.</summary>
    public static PickFilter PairFilter() => new()
    {
        Vertex = true, Edge = true, PlanarOnly = true, DatumAxis = true, DatumPlane = true,
    };

    /// <summary>Entity class of a pick as the pair tools see it: a point, a line or a plane.</summary>
    public static string KindGroup(string kind) => kind switch
    {
        SelKinds.Vertex or SelKinds.SectionVertex => "point",
        SelKinds.Edge or SelKinds.SectionEdge or SelKinds.DatumAxis => "line",
        SelKinds.Face or SelKinds.SectionFace or SelKinds.DatumPlane => "face",
        _ => "",
    };

    /// <summary>The measurement two picks of these classes make, if the pair is one of the six.</summary>
    public static MeasureTool? PairOf(string a, string b) => (a, b) switch
    {
        ("point", "point") => MeasureTool.PointToPoint,
        ("point", "line") or ("line", "point") => MeasureTool.PointToLine,
        ("point", "face") or ("face", "point") => MeasureTool.PointToFace,
        ("line", "line") => MeasureTool.LineToLine,
        ("line", "face") or ("face", "line") => MeasureTool.LineToFace,
        ("face", "face") => MeasureTool.FaceToFace,
        _ => null,
    };

    public static bool IsPair(MeasureTool tool) =>
        tool is MeasureTool.PointToPoint or MeasureTool.PointToLine or MeasureTool.PointToFace
            or MeasureTool.LineToLine or MeasureTool.LineToFace or MeasureTool.FaceToFace;

    public static bool Single(MeasureTool tool) => tool is MeasureTool.Radius or MeasureTool.Diameter;

    /// <summary>Tools that pair two different entity kinds: the second pick of a kind replaces the first.</summary>
    public static bool Mixed(MeasureTool tool) =>
        tool is MeasureTool.PointToLine or MeasureTool.PointToFace or MeasureTool.LineToFace;
}

internal static class MeasureUi
{
    public static void ShowLeader(ThreeDWorkspace app, Vec3? a, Vec3? b)
    {
        var r = app.Renderer;
        if (a is not Vec3 va || b is not Vec3 vb || Vec.Dist(va, vb) < 1e-9)
        {
            r.SetLines("measure", null);
            r.SetPoints("measure", null);
            return;
        }
        float[] Pos() => new[] { (float)va.X, (float)va.Y, (float)va.Z, (float)vb.X, (float)vb.Y, (float)vb.Z };
        r.SetLines("measure", new LineBatch
        {
            Positions = Pos(),
            Colors = new byte[] { 240, 130, 30, 255 },
            Width = 2,
            Depth = "always",
            Order = 20,
        });
        r.SetPoints("measure", new PointBatch
        {
            Positions = Pos(),
            Colors = new byte[] { 240, 130, 30, 255, 240, 130, 30, 255 },
            SizeStyle = new float[] { 7, 1, 7, 1 },
            Depth = "always",
            Order = 20,
        });
    }
}

internal sealed class MeasureToolPanel : PropertyPanel
{
    private ThreeDWorkspace app;
    internal override void Rebind(ThreeDWorkspace workspace) => app = workspace;
    private readonly MeasureTool tool;
    private SelectionBox? _box;
    private PmTableNode? _out;

    public MeasureToolPanel(ThreeDWorkspace app, MeasureTool tool)
    {
        this.app = app;
        this.tool = tool;
        Icon = MeasureToolInfo.Icon(tool);
        Confirm = false;
    }

    public MeasureTool Tool => tool;

    public override string Title => MeasureToolInfo.Title(tool);

    public override List<PmNode> Render()
    {
        var filter = MeasureToolInfo.Filter(tool);
        _box = new SelectionBox(this, "Selections", filter, Convert, items =>
        {
            if (!MeasureToolInfo.Single(tool) && items.Count > 2)
                _box!.SetItems(items.Skip(items.Count - 2).ToList());
            MeasureNow();
        }, single: MeasureToolInfo.Single(tool), placeholder: FirstPrompt(), icon: MeasureToolInfo.Icon(tool));
        var valid = app.Sel.Items.Where(Allowed).ToList();
        if (MeasureToolInfo.Single(tool))
        {
            valid = valid.TakeLast(1).ToList();
        }
        else if (MeasureToolInfo.IsPair(tool))
        {
            valid = valid.Take(2).ToList();
        }
        else if (MeasureToolInfo.Mixed(tool))
        {
            var picked = new List<SelItem>();
            foreach (var it in valid)
            {
                if (picked.Count == 0) picked.Add(it);
                else if (picked[0].Kind != it.Kind) { picked.Add(it); break; }
                else picked[0] = it;
            }
            valid = picked;
        }
        else
        {
            valid = valid.Take(2).ToList();
        }
        var pre = valid.Select(Convert).Where(x => x != null).Select(x => x!).ToList();
        if (pre.Count > 0) _box.SetItems(pre);
        _out = new PmTableNode();
        MeasureNow();
        return new List<PmNode>
        {
            PanelKit.Sec("Selections", new PmNode?[] { _box.Node }),
            new PmBodySectionNode(_out, new PmParaNode(MeasureToolInfo.Hint(tool))),
        };
    }

    private static string TypeAt<T>(List<T> list, int index) where T : class
    {
        if (index < 0 || index >= list.Count) return "undefined";
        return list[index] switch
        {
            FaceInfo f => f.Type,
            EdgeInfo e => e.Type,
            _ => "undefined",
        };
    }

    private SelBoxItem? Convert(SelItem it)
    {
        switch (it.Kind)
        {
            case SelKinds.Face:
                return new SelBoxItem { Item = it, Data = it, Label = Loc.F("Face <{0}> ({1})", it.Index + 1, Loc.T(TypeAt(app.Faces, it.Index))) };
            case SelKinds.Edge:
                return new SelBoxItem { Item = it, Data = it, Label = Loc.F("Edge <{0}> ({1})", it.Index + 1, Loc.T(TypeAt(app.Edges, it.Index))) };
            case SelKinds.Vertex:
            {
                var u = Units.UNIT_SYSTEMS[app.Store.Doc.Units];
                var dec = app.Store.Doc.Decimals;
                var p = it.P;
                var label = Loc.F("Vertex ({0}, {1}, {2})",
                    Units.FormatNumber(p.X / u.Scale, dec), Units.FormatNumber(p.Y / u.Scale, dec), Units.FormatNumber(p.Z / u.Scale, dec));
                return new SelBoxItem { Item = it, Data = it, Label = label };
            }
            case SelKinds.SectionFace:
                return new SelBoxItem { Item = it, Data = it, Label = Loc.F("Section Face <{0}> ({1})", it.Index + 1, Loc.T("plane")) };
            case SelKinds.SectionEdge:
            {
                var e = app.SectionEdgeOf(it);
                return new SelBoxItem { Item = it, Data = it, Label = Loc.F("Section Edge <{0}> ({1})", it.Index + 1, Loc.T(e?.Type ?? "undefined")) };
            }
            case SelKinds.SectionVertex:
            {
                var u = Units.UNIT_SYSTEMS[app.Store.Doc.Units];
                var dec = app.Store.Doc.Decimals;
                var p = app.SectionVertexOf(it)?.P ?? it.P;
                var label = Loc.F("Section Vertex ({0}, {1}, {2})",
                    Units.FormatNumber(p.X / u.Scale, dec), Units.FormatNumber(p.Y / u.Scale, dec), Units.FormatNumber(p.Z / u.Scale, dec));
                return new SelBoxItem { Item = it, Data = it, Label = label };
            }
            case SelKinds.DatumAxis:
                return new SelBoxItem { Item = it, Data = it, Label = Loc.F("{0} {1}", Loc.T("Datum Axis"), it.Name) };
            case SelKinds.DatumPlane:
                return new SelBoxItem { Item = it, Data = it, Label = Loc.F("{0} {1}", Loc.T("Datum Plane"), it.Name) };
            default:
                return null;
        }
    }

    private DatumEntity? DatumOf(SelItem it)
    {
        if (!SelItem.IsDatumKind(it.Kind)) return null;
        if (app.Store.Doc.Datums is not { } list) return null;
        foreach (var d in list)
            if (d.Id == it.Name && d.IsValid) return d;
        return null;
    }

    private Vec3? NormalOf(SelItem it)
    {
        if (it.Kind == SelKinds.Face && it.Index >= 0 && it.Index < app.Faces.Count) return app.Faces[it.Index].Normal;
        if (it.Kind == SelKinds.SectionFace) return app.SectionFaceOf(it)?.Normal;
        if (it.Kind == SelKinds.DatumPlane) return DatumOf(it)?.Direction;
        return null;
    }

    private Vec3? DirOf(SelItem it)
    {
        if (it.Kind == SelKinds.Edge && it.Index >= 0 && it.Index < app.Edges.Count) return app.Edges[it.Index].Dir;
        if (it.Kind == SelKinds.SectionEdge) return app.SectionEdgeOf(it)?.Dir;
        if (it.Kind == SelKinds.DatumAxis) return DatumOf(it)?.Direction;
        return null;
    }

    private double? RadiusOf(SelItem it)
    {
        double? r = null;
        if (it.Kind == SelKinds.Face && it.Index >= 0 && it.Index < app.Faces.Count) r = app.Faces[it.Index].Radius;
        else if (it.Kind == SelKinds.Edge && it.Index >= 0 && it.Index < app.Edges.Count) r = app.Edges[it.Index].Radius;
        else if (it.Kind == SelKinds.SectionEdge) r = app.SectionEdgeOf(it)?.Radius;
        return r is double v && v != 0 ? v : null;
    }

    private bool Allowed(SelItem it)
    {
        if (MeasureToolInfo.IsPair(tool)) return PairAllowed(it);
        if (it.Kind == SelKinds.Vertex)
            return tool is MeasureTool.PointToPoint or MeasureTool.PointToLine or MeasureTool.PointToFace;
        if (it.Kind == SelKinds.SectionVertex)
            return tool is MeasureTool.PointToPoint or MeasureTool.PointToLine or MeasureTool.PointToFace
                && app.SectionVertexOf(it) != null;
        if (it.Kind == SelKinds.Edge)
        {
            if (it.Index < 0 || it.Index >= app.Edges.Count) return false;
            return tool switch
            {
                MeasureTool.PointToLine or MeasureTool.LineToLine => true,
                MeasureTool.LineToFace => DirOf(it) != null,
                MeasureTool.Radius or MeasureTool.Diameter => RadiusOf(it) != null,
                MeasureTool.Angle => DirOf(it) != null,
                _ => false,
            };
        }
        if (it.Kind == SelKinds.SectionEdge)
        {
            if (app.SectionEdgeOf(it) == null) return false;
            return tool switch
            {
                MeasureTool.PointToLine or MeasureTool.LineToLine => true,
                MeasureTool.LineToFace => DirOf(it) != null,
                MeasureTool.Radius or MeasureTool.Diameter => RadiusOf(it) != null,
                MeasureTool.Angle => DirOf(it) != null,
                _ => false,
            };
        }
        if (it.Kind == SelKinds.Face)
        {
            if (it.Index < 0 || it.Index >= app.Faces.Count) return false;
            return tool switch
            {
                MeasureTool.PointToFace or MeasureTool.LineToFace or MeasureTool.FaceToFace => NormalOf(it) != null,
                MeasureTool.Radius or MeasureTool.Diameter => RadiusOf(it) != null,
                MeasureTool.Angle => NormalOf(it) != null,
                _ => false,
            };
        }
        if (it.Kind == SelKinds.SectionFace)
        {
            if (app.SectionFaceOf(it) == null) return false;
            return tool switch
            {
                MeasureTool.PointToFace or MeasureTool.LineToFace or MeasureTool.FaceToFace => NormalOf(it) != null,
                MeasureTool.Angle => NormalOf(it) != null,
                _ => false,
            };
        }
        if (it.Kind == SelKinds.DatumAxis)
        {
            if (DirOf(it) == null) return false;
            return tool is MeasureTool.PointToLine or MeasureTool.LineToLine or MeasureTool.LineToFace or MeasureTool.Angle;
        }
        if (it.Kind == SelKinds.DatumPlane)
        {
            if (NormalOf(it) == null) return false;
            return tool is MeasureTool.PointToFace or MeasureTool.LineToFace or MeasureTool.FaceToFace or MeasureTool.Angle;
        }
        return false;
    }

    /// <summary>A pair tool takes any vertex, any edge and any planar face or datum plane: which of
    /// the six measurements is taken follows from the two picks, not from the tool it was opened as.</summary>
    private bool PairAllowed(SelItem it)
    {
        switch (it.Kind)
        {
            case SelKinds.Vertex:
                return true;
            case SelKinds.SectionVertex:
                return app.SectionVertexOf(it) != null;
            case SelKinds.Edge:
                return it.Index >= 0 && it.Index < app.Edges.Count;
            case SelKinds.SectionEdge:
                return app.SectionEdgeOf(it) != null;
            case SelKinds.Face:
                return it.Index >= 0 && it.Index < app.Faces.Count && NormalOf(it) != null;
            case SelKinds.SectionFace:
                return app.SectionFaceOf(it) != null && NormalOf(it) != null;
            case SelKinds.DatumAxis:
                return DirOf(it) != null;
            case SelKinds.DatumPlane:
                return NormalOf(it) != null;
            default:
                return false;
        }
    }

    private MeasureTool Resolved(IReadOnlyList<SelItem> items)
    {
        if (!MeasureToolInfo.IsPair(tool) || items.Count < 2) return tool;
        var a = MeasureToolInfo.KindGroup(items[0].Kind);
        var b = MeasureToolInfo.KindGroup(items[1].Kind);
        return MeasureToolInfo.PairOf(a, b) ?? tool;
    }

    public override bool OnPick(SelItem item, bool additive)
    {
        var box = ActiveBox;
        if (box == null || !Allowed(item)) return false;
        var conv = Convert(item);
        if (conv == null) return false;
        var cur = box.Items.Select(i => i.Data as SelItem).Where(x => x != null).Select(x => x!).ToList();
        var next = new List<SelItem>();
        if (MeasureToolInfo.Single(tool))
        {
            if (cur.Count != 1 || !SelItem.SameItem(cur[0], item)) next.Add(item);
        }
        else
        {
            var sameAt = cur.FindIndex(x => SelItem.SameItem(x, item));
            if (sameAt >= 0)
            {
                cur.RemoveAt(sameAt);
                next = cur;
            }
            else
            {
                next = new List<SelItem>(cur);
                if (MeasureToolInfo.Mixed(tool) && !MeasureToolInfo.IsPair(tool))
                {
                    var sameKind = next.FindIndex(x => x.Kind == item.Kind);
                    if (sameKind >= 0) next[sameKind] = item;
                    else next.Add(item);
                }
                else
                {
                    next.Add(item);
                    if (next.Count > 2) next.RemoveRange(0, next.Count - 2);
                }
            }
        }
        _ = additive;
        box.SetItems(next.Select(Convert).Where(x => x != null).Select(x => x!).ToList());
        MeasureNow(commit: true);
        return true;
    }

    public override void OnBuild(BuildResult res) => RemapSelection();
    public override void OnSectionChanged() => RemapSelection();

    private void RemapSelection()
    {
        if (_box == null)
        {
            MeasureNow();
            return;
        }
        var remapped = _box.Items
            .Select(b => b.Data is SelItem it
                ? SelItem.IsSectionKind(it.Kind)
                    ? (app.SectionItemValid(it) ? it : null)
                    : SelItem.RemapItem(it, app.Faces, app.Edges, app.MeshOnly ? app.Mesh?.Vertices : null)
                : null)
            .Where(it => it != null && Allowed(it!))
            .Select(it => Convert(it!))
            .Where(x => x != null)
            .Select(x => x!)
            .ToList();
        if (MeasureToolInfo.Single(tool) && remapped.Count > 1)
            remapped = remapped.TakeLast(1).ToList();
        else if (!MeasureToolInfo.Single(tool) && remapped.Count > 2)
            remapped = remapped.TakeLast(2).ToList();
        _box.SetItems(remapped);
        MeasureNow();
    }

    private static string FirstPrompt(MeasureTool tool) => tool switch
    {
        MeasureTool.PointToPoint or MeasureTool.PointToLine or MeasureTool.PointToFace
            or MeasureTool.LineToLine or MeasureTool.LineToFace or MeasureTool.FaceToFace =>
            "Select a point, an edge or a planar face",
        MeasureTool.Radius or MeasureTool.Diameter => "Select a circular edge or a round face",
        MeasureTool.Angle => "Select a line edge or a planar face",
        _ => "Select in the graphics area",
    };

    private string FirstPrompt() => FirstPrompt(tool);

    private string PromptFor(List<SelItem> items)
    {
        if (MeasureToolInfo.Single(tool))
            return items.Count == 0 ? FirstPrompt() : "";
        if (MeasureToolInfo.IsPair(tool))
        {
            if (items.Count >= 2) return "";
            if (items.Count == 0) return Loc.T("Select a point, an edge or a planar face");
            return MeasureToolInfo.KindGroup(items[0].Kind) switch
            {
                "point" => Loc.T("Select a second point, an edge or a planar face"),
                "line" => Loc.T("Select a point, another edge or a planar face"),
                "face" => Loc.T("Select a point, an edge or another planar face"),
                _ => Loc.T("Select a point, an edge or a planar face"),
            };
        }
        if (items.Count == 0) return FirstPrompt();
        if (items.Count >= 2) return "";
        var kind = items[0].Kind;
        var vertex = kind is SelKinds.Vertex or SelKinds.SectionVertex;
        var edge = kind is SelKinds.Edge or SelKinds.SectionEdge;
        return tool switch
        {
            MeasureTool.PointToPoint => "Select the second vertex",
            MeasureTool.PointToLine => vertex ? "Select an edge" : "Select a vertex",
            MeasureTool.PointToFace => vertex ? "Select a planar face" : "Select a vertex",
            MeasureTool.LineToLine => "Select the second edge",
            MeasureTool.LineToFace => edge ? "Select a planar face" : "Select an edge",
            MeasureTool.FaceToFace => "Select the second planar face",
            MeasureTool.Angle => "Select a second line edge or planar face",
            _ => "",
        };
    }

    private double? AngleOf(SelItem a, SelItem b)
    {
        var na = NormalOf(a);
        var nb = NormalOf(b);
        var va = na ?? DirOf(a);
        var vb = nb ?? DirOf(b);
        if (va is not Vec3 vav || vb is not Vec3 vbv) return null;
        var c = Math.Min(1, Math.Abs(Vec.Dot(Vec.Normalize(vav), Vec.Normalize(vbv))));
        // Between an edge and a face, the angle is to the surface, not to its normal.
        var mixed = (na != null) != (nb != null);
        return (mixed ? Math.Asin(c) : Math.Acos(c)) * 180 / Math.PI;
    }

    /// <summary>Point of a line segment closest to the plane along its normal; its middle when parallel.</summary>
    private static Vec3 NearestOnEdgeToPlane(Vec3 a, Vec3 b, Vec3 mid, Vec3 origin, Vec3 n)
    {
        var sa = Vec.Dot(Vec.Sub(a, origin), n);
        var sb = Vec.Dot(Vec.Sub(b, origin), n);
        var delta = sb - sa;
        if (Math.Abs(delta) < 1e-9) return mid;
        return Vec.Lerp(a, b, Math.Clamp(-sa / delta, 0, 1));
    }

    private static MeasureTarget? TargetOf(SelItem it) =>
        it.Kind == SelKinds.Face ? MeasureTarget.Face(it.Index)
        : it.Kind == SelKinds.Edge ? MeasureTarget.Edge(it.Index)
        : it.Kind == SelKinds.Vertex ? MeasureTarget.Vertex(it.P)
        : it.Kind == SelKinds.SectionFace ? MeasureTarget.SectionFace(it.Index, it.SectionKey)
        : it.Kind == SelKinds.SectionEdge ? MeasureTarget.SectionEdge(it.Index, it.SectionKey)
        : it.Kind == SelKinds.SectionVertex ? MeasureTarget.SectionVertex(it.Index, it.P, it.SectionKey) : null;

    private static bool Finite(Vec3 p) => double.IsFinite(p.X) && double.IsFinite(p.Y) && double.IsFinite(p.Z);

    private (Vec3 Center, Vec3 Rim)? CircleAnchor(SelItem it, double radius)
    {
        if (!double.IsFinite(radius) || radius <= 0) return null;
        if (it.Kind == SelKinds.Edge && it.Index >= 0 && it.Index < app.Edges.Count)
        {
            var edge = app.Edges[it.Index];
            if (edge.Center is not Vec3 center) return null;
            var axis = edge.Axis is Vec3 ax && Vec.Len(ax) > 1e-9 ? Vec.Normalize(ax) : new Vec3(0, 0, 1);
            var radial = Vec.Sub(edge.Mid, center);
            var dir = Vec.Len(radial) > 1e-9 ? Vec.Normalize(radial) : Vec.Perpendicular(axis);
            if (!Finite(center) || !Finite(dir)) return null;
            return (center, center + dir * radius);
        }
        if (it.Kind == SelKinds.SectionEdge && app.SectionEdgeOf(it) is { } se)
        {
            if (se.Center is not Vec3 center) return null;
            var axis = se.Axis is Vec3 ax && Vec.Len(ax) > 1e-9 ? Vec.Normalize(ax) : new Vec3(0, 0, 1);
            var radial = Vec.Sub(se.Mid, center);
            var dir = Vec.Len(radial) > 1e-9 ? Vec.Normalize(radial) : Vec.Perpendicular(axis);
            if (!Finite(center) || !Finite(dir)) return null;
            return (center, center + dir * radius);
        }
        if (it.Kind == SelKinds.Face && it.Index >= 0 && it.Index < app.Faces.Count)
        {
            var face = app.Faces[it.Index];
            if (face.Axis is not AxisInfo ax) return null;
            var axisDir = Vec.Normalize(ax.D);
            if (Vec.Len(axisDir) < 0.5) axisDir = new Vec3(0, 0, 1);
            Vec3 center;
            Vec3 radial;
            if (face.Type == "sphere")
            {
                center = ax.P;
                radial = Vec.Sub(face.Center, center);
            }
            else
            {
                center = ax.P + axisDir * Vec.Dot(Vec.Sub(face.Center, ax.P), axisDir);
                radial = Vec.Sub(face.Center, center);
                radial = Vec.Sub(radial, axisDir * Vec.Dot(radial, axisDir));
            }
            var dir = Vec.Len(radial) > 1e-9 ? Vec.Normalize(radial) : Vec.Perpendicular(axisDir);
            if (!Finite(center) || !Finite(dir)) return null;
            return (center, center + dir * radius);
        }
        return null;
    }

    private MeasureAnnotation? RadiusAnnotation(SelItem it, double radius)
    {
        if (CircleAnchor(it, radius) is not { } circle) return null;
        var center = circle.Center;
        var rim = circle.Rim;
        if (tool == MeasureTool.Diameter)
            return new MeasureAnnotation { Kind = MeasureAnnotationKind.Diameter, Value = radius * 2, A = rim, B = center * 2 - rim };
        return new MeasureAnnotation { Kind = MeasureAnnotationKind.Radius, Value = radius, A = center, B = rim };
    }

    private Vec3? AngleAnchor(SelItem a, SelItem b)
    {
        if (TargetOf(a) is MeasureTarget ta && TargetOf(b) is MeasureTarget tb)
        {
            try
            {
                var r = app.Measure(ta, tb);
                if (Finite(r.P1) && Finite(r.P2)) return Vec.Lerp(r.P1, r.P2, 0.5);
            }
            catch (Exception)
            {
            }
        }
        Vec3? Rep(SelItem it) =>
            it.Kind == SelKinds.Face && it.Index >= 0 && it.Index < app.Faces.Count ? app.Faces[it.Index].Center
            : it.Kind == SelKinds.Edge && it.Index >= 0 && it.Index < app.Edges.Count ? app.Edges[it.Index].Mid
            : it.Kind == SelKinds.SectionFace ? app.SectionFaceOf(it)?.Center
            : it.Kind == SelKinds.SectionEdge ? app.SectionEdgeOf(it)?.Mid
            : it.Kind == SelKinds.SectionVertex ? (app.SectionVertexOf(it)?.P ?? it.P)
            : null;
        if (Rep(a) is Vec3 pa && Rep(b) is Vec3 pb && Finite(pa) && Finite(pb)) return (pa + pb) * 0.5;
        return null;
    }

    private bool EdgeGeom(SelItem it, out Vec3 point, out Vec3 dir, out Vec3 mid)
    {
        point = default; dir = default; mid = default;
        if (it.Kind == SelKinds.DatumAxis)
        {
            // A datum axis is an infinite line: the segment used by the layout is just long enough to
            // behave like one next to the part.
            if (DatumOf(it) is not { } datum || datum.Direction is not Vec3 adir || !UnitDir(adir, out dir)) return false;
            var half = Math.Max(1.0, DatumVisuals.DisplayHalf(app.BBox) * 4);
            point = datum.Origin;
            mid = datum.Origin;
            return Finite(point);
        }
        Vec3 a, b, m;
        if (it.Kind == SelKinds.Edge && it.Index >= 0 && it.Index < app.Edges.Count)
        {
            var e = app.Edges[it.Index];
            a = e.A; b = e.B; m = e.Mid;
        }
        else if (it.Kind == SelKinds.SectionEdge && app.SectionEdgeOf(it) is { } se)
        {
            a = se.A; b = se.B; m = se.Mid;
        }
        else return false;
        if (!Finite(a) || !Finite(b) || !Finite(m)) return false;
        if (DirOf(it) is not Vec3 dv || !UnitDir(dv, out dir)) return false;
        point = Vec.Dist(a, b) > 1e-9 ? a : m;
        mid = m;
        return true;
    }

    private bool FaceGeom(SelItem it, out Vec3 point, out Vec3 normal, out Vec3 center)
    {
        point = default; normal = default; center = default;
        if (it.Kind == SelKinds.DatumPlane)
        {
            if (DatumOf(it) is not { } datum || datum.Direction is not Vec3 dnormal || !UnitDir(dnormal, out normal)) return false;
            point = datum.Origin;
            center = datum.Origin;
            return Finite(point);
        }
        if (it.Kind == SelKinds.SectionFace)
        {
            if (app.SectionFaceOf(it) is not { } sf) return false;
            if (NormalOf(it) is not Vec3 snv || !UnitDir(snv, out normal)) return false;
            point = Finite(sf.Center) ? sf.Center : sf.Frame.O;
            center = point;
            return Finite(point) && Finite(center);
        }
        if (it.Kind != SelKinds.Face || it.Index < 0 || it.Index >= app.Faces.Count) return false;
        var f = app.Faces[it.Index];
        if (NormalOf(it) is not Vec3 nv || !UnitDir(nv, out normal)) return false;
        point = f.Frame?.O ?? f.Center;
        center = Finite(f.Center) ? f.Center : point;
        return Finite(point) && Finite(center);
    }

    /// <summary>
    /// Distance, and the pair of points a leader spans, between a point, an infinite line or a plane
    /// read off the selected items. Used when a datum axis or plane takes part, because the kernel's
    /// measure targets only exist for the model's own faces, edges and vertices.
    /// </summary>
    private bool DatumMeasure(SelItem a, SelItem b, out double distance, out Vec3 p1, out Vec3 p2)
    {
        distance = 0;
        p1 = p2 = default;
        if (!GeomOf(a, out var ao, out var ad, out var aPoint) || !GeomOf(b, out var bo, out var bd, out var bPoint))
            return false;
        var aPlane = !aPoint && NormalOf(a) != null;
        var bPlane = !bPoint && NormalOf(b) != null;
        var aLine = !aPoint && !aPlane;
        var bLine = !bPoint && !bPlane;
        if (aPoint && bPoint)
        {
            p1 = ao; p2 = bo;
        }
        else if (aPoint && bLine)
        {
            p1 = ao;
            p2 = bo + bd * Vec.Dot(ao - bo, bd);
        }
        else if (bPoint && aLine)
        {
            p1 = ao + ad * Vec.Dot(bo - ao, ad);
            p2 = bo;
        }
        else if (aPoint && bPlane)
        {
            p1 = ao;
            p2 = ao - bd * Vec.Dot(ao - bo, bd);
        }
        else if (bPoint && aPlane)
        {
            p1 = bo - ad * Vec.Dot(bo - ao, ad);
            p2 = bo;
        }
        else if (aLine && bLine)
        {
            var cross = Vec.Cross(ad, bd);
            var denom = Vec.Dot(cross, cross);
            if (denom > 1e-12)
            {
                var w0 = ao - bo;
                var bdot = Vec.Dot(ad, bd);
                var d0 = Vec.Dot(ad, w0);
                var e0 = Vec.Dot(bd, w0);
                p1 = ao + ad * ((bdot * e0 - d0) / denom);
                p2 = bo + bd * ((e0 - bdot * d0) / denom);
            }
            else
            {
                // Parallel: the second line's origin projected onto the first.
                p1 = ao + ad * Vec.Dot(bo - ao, ad);
                p2 = bo;
            }
        }
        else if (aLine && bPlane)
        {
            var denom = Vec.Dot(ad, bd);
            if (Math.Abs(denom) < 1e-9)
            {
                p1 = ao;
                p2 = ao - bd * Vec.Dot(ao - bo, bd);
            }
            else
            {
                p1 = p2 = ao + ad * (Vec.Dot(bo - ao, bd) / denom);
            }
        }
        else if (bLine && aPlane)
        {
            var denom = Vec.Dot(bd, ad);
            if (Math.Abs(denom) < 1e-9)
            {
                p1 = bo - ad * Vec.Dot(bo - ao, ad);
                p2 = bo;
            }
            else
            {
                p1 = p2 = bo + bd * (Vec.Dot(ao - bo, ad) / denom);
            }
        }
        else if (aPlane && bPlane)
        {
            var cross = Vec.Cross(ad, bd);
            if (Vec.Dot(cross, cross) > 1e-12) return false;
            p1 = bo;
            p2 = bo - ad * Vec.Dot(bo - ao, ad);
        }
        else return false;
        if (!Finite(p1) || !Finite(p2)) return false;
        distance = Vec.Dist(p1, p2);
        return double.IsFinite(distance);
    }

    /// <summary>Origin and direction of a point (direction unused), a line or a plane.</summary>
    private bool GeomOf(SelItem it, out Vec3 origin, out Vec3 dir, out bool isPoint)
    {
        origin = default; dir = default; isPoint = false;
        if (it.Kind is SelKinds.Vertex or SelKinds.SectionVertex)
        {
            origin = it.Kind == SelKinds.Vertex ? it.P : (app.SectionVertexOf(it)?.P ?? it.P);
            isPoint = true;
            return Finite(origin);
        }
        if (NormalOf(it) is Vec3 n && UnitDir(n, out dir))
        {
            if (FaceGeom(it, out origin, out _, out _)) return true;
            if (DatumOf(it)?.Origin is Vec3 o) { origin = o; return Finite(origin); }
        }
        if (EdgeGeom(it, out _, out dir, out var mid))
        {
            origin = mid;
            return Finite(origin);
        }
        return false;
    }

    private static bool UnitDir(Vec3 v, out Vec3 unit)
    {
        var len = Vec.Len(v);
        if (!double.IsFinite(len) || len < 1e-9) { unit = default; return false; }
        unit = v * (1 / len);
        return Finite(unit);
    }

    private static Vec3 OrientRay(Vec3 dir, Vec3 toward) =>
        Vec.Len(toward) > 1e-9 && Vec.Dot(dir, toward) < 0 ? -dir : dir;

    private static Vec3 MatchAngleRay(Vec3 candidate, Vec3 reference, double angle)
    {
        var c = Math.Cos(angle * Math.PI / 180);
        var d = Vec.Dot(candidate, reference);
        return Math.Abs(d - c) <= Math.Abs(-d - c) ? candidate : -candidate;
    }

    private (Vec3 Anchor, Vec3? RayA, Vec3? RayB)? AngleGeometry(SelItem a, SelItem b, double angle)
    {
        if (AngleAnchor(a, b) is not Vec3 fallback || !Finite(fallback)) return null;

        var aEdge = EdgeGeom(a, out var ep, out var ed, out var em);
        var bEdge = EdgeGeom(b, out var fp, out var fd, out var fm);
        if (aEdge && bEdge)
        {
            var cross = Vec.Cross(ed, fd);
            var denom = Vec.Dot(cross, cross);
            if (denom > 1e-12)
            {
                var w0 = ep - fp;
                var bdot = Vec.Dot(ed, fd);
                var d = Vec.Dot(ed, w0);
                var e = Vec.Dot(fd, w0);
                var s = (bdot * e - d) / denom;
                var t = (e - bdot * d) / denom;
                var vertex = (ep + ed * s + fp + fd * t) * 0.5;
                if (Finite(vertex))
                {
                    var r1 = OrientRay(ed, em - vertex);
                    var r2 = MatchAngleRay(OrientRay(fd, fm - vertex), r1, angle);
                    return (vertex, r1, r2);
                }
            }
        }
        else if (FaceGeom(a, out var ap, out var an, out var ac)
            && FaceGeom(b, out var bp, out var bn, out var bc))
        {
            var cross = Vec.Cross(an, bn);
            var len = Vec.Len(cross);
            if (len > 1e-9)
            {
                var dir = cross * (1 / len);
                var d1 = Vec.Dot(an, ap);
                var d2 = Vec.Dot(bn, bp);
                var x0 = (Vec.Cross(bn, dir) * d1 + Vec.Cross(dir, an) * d2) * (1 / len);
                var vertex = x0 + dir * Vec.Dot((ac + bc) * 0.5 - x0, dir);
                if (Finite(vertex) && UnitDir(Vec.Cross(an, dir), out var ta) && UnitDir(Vec.Cross(bn, dir), out var tb))
                {
                    var r1 = OrientRay(ta, ac - vertex);
                    var r2 = MatchAngleRay(OrientRay(tb, bc - vertex), r1, angle);
                    return (vertex, r1, r2);
                }
            }
        }
        else if (aEdge && FaceGeom(b, out var bp2, out var bn2, out var bc2))
        {
            var denom = Vec.Dot(bn2, ed);
            if (Math.Abs(denom) > 1e-9)
            {
                var s = Vec.Dot(bn2, bp2 - ep) / denom;
                var vertex = ep + ed * s;
                if (Finite(vertex))
                {
                    var r1 = OrientRay(ed, em - vertex);
                    var projected = ed - bn2 * Vec.Dot(ed, bn2);
                    if (Vec.Dot(projected, projected) > 4e-4 && UnitDir(projected, out var proj))
                    {
                        var ray2 = Vec.Dot(r1, proj) >= 0 ? proj : -proj;
                        return (vertex, r1, ray2);
                    }
                    var toward = bc2 - vertex;
                    var inPlane = toward - bn2 * Vec.Dot(toward, bn2);
                    if (Vec.Dot(inPlane, inPlane) < 1e-8 || !UnitDir(inPlane, out var r2))
                    {
                        if (!UnitDir(Vec.Perpendicular(bn2), out r2)) return (fallback, null, null);
                    }
                    if (Vec.Dot(r2, toward) < 0) r2 = -r2;
                    return (vertex, r1, r2);
                }
            }
        }
        else if (FaceGeom(a, out var ap3, out var an3, out var ac3))
        {
            var denom = Vec.Dot(an3, fd);
            if (Math.Abs(denom) > 1e-9)
            {
                var s = Vec.Dot(an3, ap3 - fp) / denom;
                var vertex = fp + fd * s;
                if (Finite(vertex))
                {
                    var r2 = OrientRay(fd, fm - vertex);
                    var projected = fd - an3 * Vec.Dot(fd, an3);
                    if (Vec.Dot(projected, projected) > 4e-4 && UnitDir(projected, out var proj))
                    {
                        var ray1 = Vec.Dot(r2, proj) >= 0 ? proj : -proj;
                        return (vertex, ray1, r2);
                    }
                    var toward = ac3 - vertex;
                    var inPlane = toward - an3 * Vec.Dot(toward, an3);
                    if (Vec.Dot(inPlane, inPlane) < 1e-8 || !UnitDir(inPlane, out var r1))
                    {
                        if (!UnitDir(Vec.Perpendicular(an3), out r1)) return (fallback, null, null);
                    }
                    if (Vec.Dot(r1, toward) < 0) r1 = -r1;
                    return (vertex, r1, r2);
                }
            }
        }
        return (fallback, null, null);
    }

    private MeasureAnnotation? AngleAnnotation(double angle, SelItem a, SelItem b)
    {
        if (!double.IsFinite(angle) || angle < 0 || angle > 180) return null;
        if (AngleGeometry(a, b, angle) is not { } g || !Finite(g.Anchor)) return null;
        return new MeasureAnnotation
        {
            Kind = MeasureAnnotationKind.Angle, Value = angle, A = g.Anchor, B = g.Anchor,
            RayA = g.RayA, RayB = g.RayB,
        };
    }

    /// <summary>Two lines or two faces that are parallel only have a distance; as soon as they are not,
    /// the angle is what the dimension is. A line that is not parallel to a face crosses it, so the
    /// angle is the measurement there too. A pair with a point at one end always measures a distance.</summary>
    private MeasureAnnotation? PairDimension(MeasureTool mode, SelItem a, SelItem b, double distance, Vec3 p1, Vec3 p2)
    {
        if (mode is MeasureTool.LineToLine or MeasureTool.FaceToFace or MeasureTool.LineToFace
            && AngleOf(a, b) is double angle && !NearlyParallel(angle)
            && AngleAnnotation(angle, a, b) is { IsValid: true } annotation)
            return annotation;
        return distance > 1e-9
            ? new MeasureAnnotation { Kind = MeasureAnnotationKind.Distance, Value = distance, A = p1, B = p2 }
            : null;
    }

    /// <summary>Parallel means 0 or 180 degrees, give or take the noise in two picked directions.</summary>
    private static bool NearlyParallel(double angle) =>
        Math.Min(Math.Abs(angle), Math.Abs(180 - Math.Abs(angle))) <= 0.05;

    private void MeasureNow(bool commit = false)
    {
        var doc = app.Store.Doc;
        var u = Units.UNIT_SYSTEMS[doc.Units];
        var dec = Math.Max(2, doc.Decimals);
        string Xyz(Vec3 p) => string.Join(", ", ThreeDWorkspace.FormatGroup(new[] { p.X / u.Scale, p.Y / u.Scale, p.Z / u.Scale }, dec));
        string L(double v) => ThreeDWorkspace.FormatGroup(new[] { v / u.Scale }, dec)[0] + " " + u.Length;
        var items = _box?.Items.Select(i => i.Data as SelItem).Where(x => x != null).Select(x => x!).ToList() ?? new List<SelItem>();
        if (items.Count > 2) items = items.Skip(items.Count - 2).ToList();
        var mode = Resolved(items);
        var rows = new List<(string Key, string Value)>();
        MeasureAnnotation? candidate = null;
        if (MeasureToolInfo.Single(tool))
        {
            ShowLeader(null, null);
            if (items.Count == 1)
            {
                var it = items[0];
                var r = RadiusOf(it);
                if (r is double rad)
                {
                    var radius = ("Radius", L(rad));
                    var diameter = ("Diameter", L(rad * 2));
                    if (tool == MeasureTool.Diameter)
                    {
                        rows.Add(diameter);
                        rows.Add(radius);
                    }
                    else
                    {
                        rows.Add(radius);
                        rows.Add(diameter);
                    }
                    Vec3? center = null;
                    if (it.Kind == SelKinds.Edge && it.Index >= 0 && it.Index < app.Edges.Count && app.Edges[it.Index].Center is Vec3 ec)
                        center = ec;
                    else if (it.Kind == SelKinds.SectionEdge && app.SectionEdgeOf(it)?.Center is Vec3 sc)
                        center = sc;
                    if (center is Vec3 c)
                        rows.Add(("Center", Xyz(c)));
                    candidate = RadiusAnnotation(it, rad);
                }
                else
                {
                    rows.Add((tool == MeasureTool.Diameter ? "Diameter" : "Radius", Loc.T("Not applicable")));
                }
            }
        }
        else if (items.Count == 2)
        {
            var a = items[0];
            var b = items[1];
            if (mode == MeasureTool.Angle)
            {
                ShowLeader(null, null);
                if (AngleOf(a, b) is double ang)
                {
                    rows.Add(("Angle", Units.FormatNumber(ang, 2) + "°"));
                    candidate = AngleAnnotation(ang, a, b);
                }
                else
                {
                    rows.Add(("Angle", Loc.T("Not applicable")));
                }
            }
            else if (mode is MeasureTool.PointToFace or MeasureTool.LineToFace)
            {
                var faceItem = a.Kind == SelKinds.Face || a.Kind == SelKinds.SectionFace || a.Kind == SelKinds.DatumPlane ? a : b;
                var otherItem = ReferenceEquals(faceItem, a) ? b : a;
                Vec3? onEntity = null;
                if (FaceGeom(faceItem, out var origin, out var n, out _))
                {
                    if (mode == MeasureTool.PointToFace && otherItem.Kind is SelKinds.Vertex or SelKinds.SectionVertex)
                        onEntity = otherItem.Kind == SelKinds.SectionVertex
                            ? (app.SectionVertexOf(otherItem)?.P ?? otherItem.P)
                            : otherItem.P;
                    else if (mode == MeasureTool.LineToFace && EdgeGeom(otherItem, out var lp, out var ld, out var lm))
                    {
                        // A line that crosses the plane touches it, so the distance is zero there; a
                        // parallel line is measured at its middle.
                        var denom = Vec.Dot(ld, n);
                        onEntity = Math.Abs(denom) > 1e-9
                            ? lp + ld * (Vec.Dot(Vec.Sub(origin, lp), n) / denom)
                            : lm;
                    }
                    if (onEntity is Vec3 p)
                    {
                        var signed = Vec.Dot(Vec.Sub(p, origin), n);
                        var foot = Vec.Sub(p, Vec.Scale(n, signed));
                        rows.Add(("Distance", L(Math.Abs(signed))));
                        var d = Vec.Sub(foot, p);
                        rows.Add(("dX, dY, dZ", Xyz(new Vec3(Math.Abs(d.X), Math.Abs(d.Y), Math.Abs(d.Z)))));
                        if (mode == MeasureTool.LineToFace && AngleOf(a, b) is double ang)
                            rows.Add(("Angle", Units.FormatNumber(ang, 2) + "°"));
                        ShowLeader(p, foot);
                        candidate = PairDimension(mode, a, b, Math.Abs(signed), p, foot);
                    }
                }
                if (onEntity == null)
                {
                    ShowLeader(null, null);
                    rows.Add(("Distance", Loc.T("Not applicable")));
                }
            }
            else
            {
                var ta = TargetOf(a);
                var tb = TargetOf(b);
                // A datum plane or axis has no build target under it, so the pair is measured from the
                // geometry the datum states.
                if ((ta == null || tb == null) && (DatumOf(a) != null || DatumOf(b) != null)
                    && DatumMeasure(a, b, out var dd, out var dp1, out var dp2))
                {
                    rows.Add(("Distance", L(dd)));
                    var dv = dp2 - dp1;
                    rows.Add(("dX, dY, dZ", Xyz(new Vec3(Math.Abs(dv.X), Math.Abs(dv.Y), Math.Abs(dv.Z)))));
                    if (mode is MeasureTool.LineToLine or MeasureTool.FaceToFace && AngleOf(a, b) is double dang)
                        rows.Add(("Angle", Units.FormatNumber(dang, 2) + "°"));
                    ShowLeader(dp1, dp2);
                    candidate = PairDimension(mode, a, b, dd, dp1, dp2);
                }
                else if (ta != null && tb != null)
                {
                    try
                    {
                        var r = app.Measure(ta, tb);
                        rows.Add(("Distance", L(r.Distance)));
                        var d = r.P2 - r.P1;
                        rows.Add(("dX, dY, dZ", Xyz(new Vec3(Math.Abs(d.X), Math.Abs(d.Y), Math.Abs(d.Z)))));
                        if (mode is MeasureTool.LineToLine or MeasureTool.FaceToFace
                            && AngleOf(a, b) is double ang)
                            rows.Add(("Angle", Units.FormatNumber(ang, 2) + "°"));
                        ShowLeader(r.P1, r.P2);
                        candidate = PairDimension(mode, a, b, r.Distance, r.P1, r.P2);
                    }
                    catch (Exception ex)
                    {
                        ShowLeader(null, null);
                        rows.Add(("Distance", ThreeDText.Error(ex.Message)));
                    }
                }
                else
                {
                    ShowLeader(null, null);
                }
            }
        }
        else
        {
            ShowLeader(null, null);
        }
        // When the dimension is the angle, it is also the first line of the table.
        if (candidate is { Kind: MeasureAnnotationKind.Angle })
        {
            var at = rows.FindIndex(r => r.Key == "Angle");
            if (at > 0)
            {
                var row = rows[at];
                rows.RemoveAt(at);
                rows.Insert(0, row);
            }
        }
        _out?.SetRows(rows);
        var prompt = PromptFor(items);
        // Name the measurement the picks turned into, so an adaptive tool is never a surprise.
        if (prompt.Length == 0 && items.Count >= 2 && MeasureToolInfo.IsPair(tool))
            prompt = Loc.T(candidate is { Kind: MeasureAnnotationKind.Angle } ? "Angle" : MeasureToolInfo.Title(mode));
        SetMessage("", prompt);
        if (commit && candidate is { IsValid: true })
        {
            // A dimension anchored on the cut belongs to the cut: keep it only while the section exists.
            candidate.OnSection = items.Any(it => SelItem.IsSectionKind(it.Kind));
            _ = app.AddMeasureAnnotation(candidate);
        }
    }

    private void ShowLeader(Vec3? a, Vec3? b) => MeasureUi.ShowLeader(app, a, b);

    public override bool Ok() => true;

    public override void Dispose() => ReleaseOverlay();
    internal override void ReleaseOverlay() => ShowLeader(null, null);
}
