// Ported from reference/everything/src/parametric/src/app/dialogs.ts (AGPL-3.0-only).
// The Measure and Section View tool panels: evaluation tools docked in the
// PropertyManager pane.

using Bk3D.Editor;
using Bk3D.ThreeD;
using Bk3D.ThreeD.App;
using Bk3D.ThreeD.Kernel;
using Bk3D.ThreeD.Model;
using Bk3D.ThreeD.Render;

namespace Bk3D.App.ThreeD;

internal sealed class MeasurePanel : PropertyPanel
{
    private ThreeDWorkspace app;
    internal override void Rebind(ThreeDWorkspace workspace) => app = workspace;
    private SelectionBox? _box;
    private PmTableNode? _out;

    public MeasurePanel(ThreeDWorkspace app)
    {
        this.app = app;
        Icon = "measure";
        Confirm = false;
    }

    public override string Title => "Measure";

    public override List<PmNode> Render()
    {
        _box = new SelectionBox(this, "Entities", new PickFilter { Face = true, Edge = true, Vertex = true, Plane = true },
            Convert, items =>
            {
                if (items.Count > 2) _box!.SetItems(items.Skip(items.Count - 2).ToList());
                MeasureNow(commit: true);
            }, placeholder: "Select one or two faces, edges, vertices or planes", icon: "measure");
        var pre = app.Sel.Items.Select(Convert).Where(x => x != null).Select(x => x!).Take(2).ToList();
        if (pre.Count > 0) _box.SetItems(pre);
        _out = new PmTableNode();
        MeasureNow();
        return new List<PmNode>
        {
            PanelKit.Sec("Selections", new PmNode?[] { _box.Node }),
            new PmBodySectionNode(_out),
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
            case SelKinds.Plane:
            {
                var r = it.Ref;
                var label = r != null && r.Kind == "base"
                    ? r.Plane switch
                    {
                        BasePlane.front => Loc.T("Front Plane"),
                        BasePlane.top => Loc.T("Top Plane"),
                        BasePlane.right => Loc.T("Right Plane"),
                        _ => Loc.T("Plane"),
                    }
                    : Loc.T("Plane");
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
            default:
                return null;
        }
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
        var items = _box.Items
            .Select(b => b.Data is SelItem it
                ? SelItem.IsSectionKind(it.Kind)
                    ? (app.SectionItemValid(it) ? it : null)
                    : SelItem.RemapItem(it, app.Faces, app.Edges, app.MeshOnly ? app.Mesh?.Vertices : null)
                : null)
            .Where(it => it != null)
            .Select(it => Convert(it!))
            .Where(x => x != null)
            .Select(x => x!)
            .ToList();
        _box.SetItems(items);
        MeasureNow();
    }

    private void MeasureNow(bool commit = false)
    {
        var doc = app.Store.Doc;
        var u = Units.UNIT_SYSTEMS[doc.Units];
        var dec = Math.Max(2, doc.Decimals);
        string Xyz(Vec3 p) => string.Join(", ", ThreeDWorkspace.FormatGroup(new[] { p.X / u.Scale, p.Y / u.Scale, p.Z / u.Scale }, dec));
        string L(double v) => ThreeDWorkspace.FormatGroup(new[] { v / u.Scale }, dec)[0] + " " + u.Length;
        string A(double v) => ThreeDWorkspace.FormatGroup(new[] { v / (u.Scale * u.Scale) }, dec)[0] + " " + u.Length + "²";
        var items = _box?.Items.Select(i => i.Data as SelItem).Where(x => x != null).Select(x => x!).ToList() ?? new List<SelItem>();
        var lines = new List<(string Key, string Value)>();
        MeasureAnnotation? candidate = null;
        Vec3? NormalOf(SelItem it)
        {
            if (it.Kind == SelKinds.Face) return it.Index >= 0 && it.Index < app.Faces.Count ? app.Faces[it.Index].Normal : null;
            if (it.Kind == SelKinds.SectionFace) return app.SectionFaceOf(it)?.Normal;
            if (it.Kind == SelKinds.Plane) return app.FrameOfPlane(it.Ref)?.N;
            return null;
        }
        Vec3? DirOf(SelItem it)
        {
            if (it.Kind == SelKinds.Edge && it.Index >= 0 && it.Index < app.Edges.Count) return app.Edges[it.Index].Dir;
            if (it.Kind == SelKinds.SectionEdge) return app.SectionEdgeOf(it)?.Dir;
            return null;
        }
        foreach (var it in items)
        {
            if (it.Kind == SelKinds.Edge)
            {
                if (it.Index < 0 || it.Index >= app.Edges.Count) continue;
                var e = app.Edges[it.Index];
                lines.Add(("Edge length", L(e.Length)));
                if (e.Radius is double er && er != 0)
                {
                    lines.Add(("Radius", L(er)));
                    lines.Add(("Diameter", L(er * 2)));
                }
                if (e.Center is Vec3 ec) lines.Add(("Center", Xyz(ec)));
            }
            else if (it.Kind == SelKinds.SectionEdge)
            {
                if (app.SectionEdgeOf(it) is not { } e) continue;
                lines.Add(("Edge length", L(e.Length)));
                if (e.Radius is double er && er != 0)
                {
                    lines.Add(("Radius", L(er)));
                    lines.Add(("Diameter", L(er * 2)));
                }
                if (e.Center is Vec3 ec) lines.Add(("Center", Xyz(ec)));
            }
            else if (it.Kind == SelKinds.Face)
            {
                if (it.Index < 0 || it.Index >= app.Faces.Count) continue;
                var f = app.Faces[it.Index];
                lines.Add(("Face area", A(f.Area)));
                if (f.Radius is double fr && fr != 0)
                {
                    lines.Add(("Radius", L(fr)));
                    lines.Add(("Diameter", L(fr * 2)));
                }
            }
            else if (it.Kind == SelKinds.SectionFace)
            {
                if (app.SectionFaceOf(it) is not { } f) continue;
                lines.Add(("Face area", A(f.Area)));
            }
            else if (it.Kind == SelKinds.Vertex)
            {
                lines.Add(("X, Y, Z", Xyz(it.P)));
            }
            else if (it.Kind == SelKinds.SectionVertex)
            {
                lines.Add(("X, Y, Z", Xyz(app.SectionVertexOf(it)?.P ?? it.P)));
            }
        }
        if (items.Count == 2)
        {
            var a = items[0];
            var b = items[1];
            var na = NormalOf(a);
            var nb = NormalOf(b);
            var da = DirOf(a);
            var db = DirOf(b);
            var va = na ?? da;
            var vb = nb ?? db;
            if (va is Vec3 vav && vb is Vec3 vbv)
            {
                var c = Math.Min(1, Math.Abs(Vec.Dot(Vec.Normalize(vav), Vec.Normalize(vbv))));
                // Between an edge and a face or plane, the angle is to the surface, not to its normal.
                var mixed = (na != null) != (nb != null);
                var ang = (mixed ? Math.Asin(c) : Math.Acos(c)) * 180 / Math.PI;
                lines.Add(("Angle", Units.FormatNumber(ang, 2) + "°"));
            }
            MeasureTarget? target(SelItem it) =>
                it.Kind == SelKinds.Face ? MeasureTarget.Face(it.Index)
                : it.Kind == SelKinds.Edge ? MeasureTarget.Edge(it.Index)
                : it.Kind == SelKinds.Vertex ? MeasureTarget.Vertex(it.P)
                : it.Kind == SelKinds.SectionFace ? MeasureTarget.SectionFace(it.Index, it.SectionKey)
                : it.Kind == SelKinds.SectionEdge ? MeasureTarget.SectionEdge(it.Index, it.SectionKey)
                : it.Kind == SelKinds.SectionVertex ? MeasureTarget.SectionVertex(it.Index, app.SectionVertexOf(it)?.P ?? it.P, it.SectionKey)
                : null;
            var ta = target(a);
            var tb = target(b);
            if (a.Kind == SelKinds.Plane || b.Kind == SelKinds.Plane)
            {
                // No leader: the previous pair's would otherwise stay drawn.
                ShowLeader(null, null);
                var pl = a.Kind == SelKinds.Plane ? a : b;
                var other = a.Kind == SelKinds.Plane ? b : a;
                var fr = pl.Kind == SelKinds.Plane ? app.FrameOfPlane(pl.Ref) : null;
                // One point stands for the whole entity only when it is parallel to the
                // plane; a tilted face, plane or edge is at no single distance from it.
                double Cos(Vec3? v) => fr is Frame ff && v is Vec3 vv ? Math.Abs(Vec.Dot(Vec.Normalize(vv), ff.N)) : double.NaN;
                bool AlongNormal(Vec3? v) => Cos(v) > 1 - 1e-6;
                var e = other.Kind == SelKinds.Edge && other.Index >= 0 && other.Index < app.Edges.Count ? app.Edges[other.Index] : null;
                var f = other.Kind == SelKinds.Face && other.Index >= 0 && other.Index < app.Faces.Count ? app.Faces[other.Index] : null;
                var se = other.Kind == SelKinds.SectionEdge ? app.SectionEdgeOf(other) : null;
                var sf = other.Kind == SelKinds.SectionFace ? app.SectionFaceOf(other) : null;
                var op = other.Kind == SelKinds.Plane ? app.FrameOfPlane(other.Ref) : null;
                Vec3? p = other.Kind == SelKinds.Vertex || other.Kind == SelKinds.SectionVertex
                    ? (other.Kind == SelKinds.SectionVertex ? (app.SectionVertexOf(other)?.P ?? other.P) : other.P)
                    : f != null ? (AlongNormal(f.Normal) ? f.Center : null)
                    : sf != null ? (AlongNormal(sf.Normal) ? sf.Center : null)
                    : e != null ? (((e.Dir is Vec3 ed && Cos(ed) < 1e-6) || AlongNormal(e.Axis)) ? e.Mid : (Vec3?)null)
                    : se != null ? (((se.Dir is Vec3 sed && Cos(sed) < 1e-6) || AlongNormal(se.Axis)) ? se.Mid : (Vec3?)null)
                    : (op is Frame opf && AlongNormal(opf.N)) ? opf.O : null;
                if (fr is Frame first && p is Vec3 pp)
                {
                    var normal = Vec.Normalize(first.N);
                    if (Vec.Len(normal) > 0.5)
                    {
                        var signed = Vec.Dot(pp - first.O, normal);
                        var distance = Math.Abs(signed);
                        lines.Add(("Normal distance", L(distance)));
                        if (distance > 1e-9)
                            candidate = new MeasureAnnotation { Kind = MeasureAnnotationKind.Distance, Value = distance, A = pp, B = pp - normal * signed };
                    }
                }
            }
            else if (ta != null && tb != null)
            {
                try
                {
                    var r = app.Measure(ta, tb);
                    lines.Add(("Distance", L(r.Distance)));
                    var d = r.P2 - r.P1;
                    lines.Add(("dX, dY, dZ", Xyz(new Vec3(Math.Abs(d.X), Math.Abs(d.Y), Math.Abs(d.Z)))));
                    ShowLeader(r.P1, r.P2);
                    if (r.Distance > 1e-9)
                        candidate = new MeasureAnnotation { Kind = MeasureAnnotationKind.Distance, Value = r.Distance, A = r.P1, B = r.P2 };
                }
                catch (Exception ex)
                {
                    ShowLeader(null, null);
                    lines.Add(("Distance", ThreeDText.Error(ex.Message)));
                }
            }
        }
        else
        {
            ShowLeader(null, null);
        }
        _out?.SetRows(lines);
        if (commit && candidate is { IsValid: true }) _ = app.AddMeasureAnnotation(candidate);
    }

    private void ShowLeader(Vec3? a, Vec3? b) => MeasureUi.ShowLeader(app, a, b);

    public override bool Ok() => true;

    public override void Dispose() => ReleaseOverlay();
    internal override void ReleaseOverlay() => ShowLeader(null, null);
}

internal sealed class QuickMeasurePanel : PropertyPanel
{
    private const string NoneText = "Not applicable: the part has no closed solid";
    private const string WeightHint = "Select a material to calculate the weight.";

    private ThreeDWorkspace app;
    internal override void Rebind(ThreeDWorkspace workspace) => app = workspace;
    private PmTableNode? _out;

    public QuickMeasurePanel(ThreeDWorkspace app)
    {
        this.app = app;
        Icon = "quickMeasure";
        Confirm = false;
    }

    public override string Title => "Quick Measure";

    public override List<PmNode> Render()
    {
        _out = new PmTableNode();
        MeasureNow();
        return new List<PmNode> { new PmBodySectionNode(_out) };
    }

    public override void OnBuild(BuildResult res) => MeasureNow();

    private void MeasureNow()
    {
        var doc = app.Store.Doc;
        var u = Units.UNIT_SYSTEMS[doc.Units];
        var dec = Math.Max(2, doc.Decimals);
        string Fmt(double v) => ThreeDWorkspace.FormatGroup(new[] { v }, dec)[0];
        var rows = new List<(string Key, string Value)>();
        var b = app.BBox;
        if (b == null)
        {
            ShowBox(null);
            rows.Add(("There is no solid body yet.", ""));
            _out?.SetRows(rows);
            return;
        }
        ShowBox(b);
        rows.Add(("Length (X)", Fmt((b.Max.X - b.Min.X) / u.Scale) + " " + u.Length));
        rows.Add(("Width (Y)", Fmt((b.Max.Y - b.Min.Y) / u.Scale) + " " + u.Length));
        rows.Add(("Height (Z)", Fmt((b.Max.Z - b.Min.Z) / u.Scale) + " " + u.Length));

        MassProperties? mp = null;
        string? error = null;
        try { mp = app.GetMassProperties(); }
        catch (Exception ex) { error = ThreeDText.Error(ex.Message); }
        var solid = mp?.Solid == true;
        var none = NoneText;
        if (error != null) rows.Add(("Volume", error));
        else rows.Add(("Volume", solid ? Fmt(mp!.Volume / 1000) + " cm³" : none));

        var mat = doc.Material;
        rows.Add(("Material", mat != null
            ? ThreeDText.MaterialName(mat.Name) + " (" + ThreeDText.Density(mat.Density) + ")"
            : "Not specified"));
        if (mat == null) rows.Add(("Weight", WeightHint));
        else if (error != null) rows.Add(("Weight", error));
        else if (!solid) rows.Add(("Weight", none));
        else
        {
            var grams = mp!.Volume / 1000 * mat.Density / 1000;
            rows.Add(("Weight", grams >= 1000 ? Fmt(grams / 1000) + " kg" : Fmt(grams) + " g"));
        }
        _out?.SetRows(rows);
    }

    private void ShowBox(BBox? b)
    {
        var r = app.Renderer;
        if (b == null)
        {
            r.SetLines("quickMeasure", null);
            return;
        }
        var x0 = (float)b.Min.X;
        var y0 = (float)b.Min.Y;
        var z0 = (float)b.Min.Z;
        var x1 = (float)b.Max.X;
        var y1 = (float)b.Max.Y;
        var z1 = (float)b.Max.Z;
        var pos = new float[12 * 6];
        var i = 0;
        void Seg(float ax, float ay, float az, float bx, float by, float bz)
        {
            pos[i++] = ax; pos[i++] = ay; pos[i++] = az;
            pos[i++] = bx; pos[i++] = by; pos[i++] = bz;
        }
        Seg(x0, y0, z0, x1, y0, z0);
        Seg(x0, y1, z0, x1, y1, z0);
        Seg(x0, y0, z1, x1, y0, z1);
        Seg(x0, y1, z1, x1, y1, z1);
        Seg(x0, y0, z0, x0, y1, z0);
        Seg(x1, y0, z0, x1, y1, z0);
        Seg(x0, y0, z1, x0, y1, z1);
        Seg(x1, y0, z1, x1, y1, z1);
        Seg(x0, y0, z0, x0, y0, z1);
        Seg(x1, y0, z0, x1, y0, z1);
        Seg(x0, y1, z0, x0, y1, z1);
        Seg(x1, y1, z0, x1, y1, z1);
        var colors = new byte[12 * 4];
        for (var c = 0; c < 12; c++)
        {
            colors[c * 4] = 240;
            colors[c * 4 + 1] = 130;
            colors[c * 4 + 2] = 30;
            colors[c * 4 + 3] = 255;
        }
        r.SetLines("quickMeasure", new LineBatch
        {
            Positions = pos,
            Colors = colors,
            Width = 2,
            Depth = "always",
            Order = 18,
        });
    }

    public override bool Ok() => true;

    public override void Dispose() => ReleaseOverlay();
    internal override void ReleaseOverlay() => ShowBox(null);
}

internal sealed class AlignPanel : PropertyPanel
{
    private ThreeDWorkspace app;
    internal override void Rebind(ThreeDWorkspace workspace) => app = workspace;

    public AlignPanel(ThreeDWorkspace app)
    {
        this.app = app;
        Icon = "alignToXy";
        Confirm = false;
    }

    public override string Title => "Align to XY Plane";

    public override List<PmNode> Render()
    {
        var box = new SelectionBox(this, "Face", new PickFilter { PlanarOnly = true }, Convert, OnSelected,
            single: true, placeholder: "Select a planar face to align to the XY plane", icon: "alignToXy");
        return new List<PmNode>
        {
            PanelKit.Sec("Selections", new PmNode?[] { box.Node }),
            new PmParaNode("Pick a planar face. The part rotates so the face is parallel to the XY plane."),
        };
    }

    private SelBoxItem? Convert(SelItem it)
    {
        if (it.Kind != SelKinds.Face || it.Index < 0 || it.Index >= app.Faces.Count) return null;
        var face = app.Faces[it.Index];
        if (face.Normal == null) return null;
        return new SelBoxItem
        {
            Item = it,
            Data = it,
            Label = Loc.F("Face <{0}> ({1})", it.Index + 1, Loc.T("plane")),
        };
    }

    private void OnSelected(List<SelBoxItem> items)
    {
        if (items.Count == 0 || items[^1].Data is not SelItem item) return;
        if (item.Kind != SelKinds.Face || item.Index < 0 || item.Index >= app.Faces.Count) return;
        var face = app.Faces[item.Index];
        if (face.Normal is not Vec3 normal || app.BBox is not BBox b) return;
        var pivot = new Vec3((b.Min.X + b.Max.X) / 2, (b.Min.Y + b.Max.Y) / 2, (b.Min.Z + b.Max.Z) / 2);
        var rotation = PartTransform.AlignNormalToXy(normal);
        var already = PartTransform.IsIdentity(rotation);
        app.ClosePanel(false);
        if (already)
        {
            app.SetStatus(Loc.T("The selected face is already parallel to the XY plane."), true);
            return;
        }
        app.Store.Change(Loc.T("Align to XY Plane"), doc => PartTransform.RotatePart(doc, rotation, pivot));
        app.SetStatus(Loc.T("Aligned the selected face to the XY plane."), true);
    }

    public override bool Ok() => true;
}

internal sealed class RotateZPanel : PropertyPanel
{
    private ThreeDWorkspace app;
    internal override void Rebind(ThreeDWorkspace workspace) => app = workspace;
    private double _angle = 90;

    public RotateZPanel(ThreeDWorkspace app)
    {
        this.app = app;
        Icon = "rotate";
    }

    public override string Title => "Rotate About Z Axis";

    public override List<PmNode> Render()
    {
        var ctx = app.UnitCtx();
        return new List<PmNode>
        {
            PanelKit.Sec("Rotation", new PmNode?[]
            {
                new PmNumberNode("Angle", null, _angle, "angle", ctx, null, null, v => { _angle = v; }),
                new PmParaNode("Enter the angle in degrees. The part rotates about the Z axis through its center; positive angles are counterclockwise when viewed from +Z."),
            }),
        };
    }

    public override bool Ok()
    {
        var rotation = PartTransform.RotationAboutZ(_angle);
        if (PartTransform.IsIdentity(rotation))
        {
            SetMessage("warn", Loc.T("The angle leaves the part unchanged."));
            return false;
        }
        if (app.BBox is not { } b) return true;
        var pivot = new Vec3((b.Min.X + b.Max.X) / 2, (b.Min.Y + b.Max.Y) / 2, (b.Min.Z + b.Max.Z) / 2);
        app.Store.Change(Loc.T("Rotate About Z Axis"), doc => PartTransform.RotatePart(doc, rotation, pivot));
        app.ShowInfoToast(Loc.T("Rotated the part about the Z axis."));
        return true;
    }
}

internal sealed class ScalePanel : PropertyPanel
{
    private ThreeDWorkspace app;
    internal override void Rebind(ThreeDWorkspace workspace) => app = workspace;
    private double _ratio = 2;

    public ScalePanel(ThreeDWorkspace app)
    {
        this.app = app;
        Icon = "scale";
    }

    public override string Title => "Scale by Ratio";

    public override List<PmNode> Render()
    {
        var ctx = app.UnitCtx();
        return new List<PmNode>
        {
            PanelKit.Sec("Scale", new PmNode?[]
            {
                new PmNumberNode("Scale Ratio", null, _ratio, "number", ctx, 1e-6, null, v => { _ratio = v; }),
                new PmParaNode("Enter a scale ratio. A ratio greater than 1 enlarges the part; between 0 and 1 shrinks it. The part scales uniformly about the world origin."),
            }),
        };
    }

    public override bool Ok()
    {
        if (!double.IsFinite(_ratio) || _ratio <= 0)
        {
            SetMessage("error", Loc.T("The ratio must be greater than 0."));
            return false;
        }
        if (PartTransform.IsUnitScale(_ratio))
        {
            SetMessage("warn", Loc.T("The ratio leaves the part unchanged."));
            return false;
        }
        if (app.BBox == null) return true;
        if (!PartTransform.CanScale(app.Store.Doc, _ratio))
        {
            SetMessage("error", Loc.T("The part cannot be scaled by that ratio."));
            return false;
        }
        app.FitOnNextBuild();
        app.Store.Change(Loc.T("Scale by Ratio"), doc => PartTransform.ScalePart(doc, _ratio));
        app.ShowInfoToast(Loc.F("Scaled the part by {0} times.", Js.Num(_ratio)));
        return true;
    }
}

internal sealed class SectionPanel : PropertyPanel
{
    private sealed class PlaneState
    {
        public int Axis;
        public string Label = "";
        public Vec3 BaseNormal;
        public bool Enabled;
        public double Offset;
        public bool Flip;
        public double Step;
        public bool StepUserSet;
    }

    private ThreeDWorkspace app;
    internal override void Rebind(ThreeDWorkspace workspace) => app = workspace;
    private readonly PlaneState[] _planes =
    {
        new() { Axis = 2, Label = "XY Plane", BaseNormal = new Vec3(0, 0, 1) },
        new() { Axis = 1, Label = "XZ Plane", BaseNormal = new Vec3(0, 1, 0) },
        new() { Axis = 0, Label = "YZ Plane", BaseNormal = new Vec3(1, 0, 0) },
    };

    public SectionPanel(ThreeDWorkspace app)
    {
        this.app = app;
        Icon = "sectionView";
        Confirm = false;
        var b = app.BBox;
        foreach (var state in _planes)
            state.Offset = b != null ? MidOffset(b, state.Axis) : 0;
        var active = app.Renderer.Sections;
        var restored = false;
        foreach (var plane in active)
        {
            var len = Vec.Len(plane.Normal);
            if (!(len > 1e-12) || !double.IsFinite(len)) continue;
            var n = Vec.Scale(plane.Normal, 1 / len);
            var off = plane.Offset / len;
            var axis = SectionPalette.AxisOf(n);
            var state = StateFor(axis);
            if (state.Enabled) continue;
            var s = Vec.Dot(n, state.BaseNormal) >= 0 ? 1 : -1;
            state.Enabled = true;
            state.Offset = s * off;
            state.Flip = s < 0;
            restored = true;
        }
        if (!restored)
        {
            var rf = app.SelectedPlaneRef();
            var fr = rf != null ? app.FrameOfPlane(rf) : null;
            if (fr is Frame f)
            {
                var len = Vec.Len(f.N);
                if (len > 1e-12 && double.IsFinite(len))
                {
                    var n = Vec.Scale(f.N, 1 / len);
                    var state = StateFor(SectionPalette.AxisOf(n));
                    var s = Vec.Dot(n, state.BaseNormal) >= 0 ? 1 : -1;
                    state.Enabled = true;
                    state.Offset = s * Vec.Dot(n, f.O);
                    state.Flip = s < 0;
                }
            }
            if (!_planes.Any(p => p.Enabled)) StateFor(2).Enabled = true;
        }
    }

    public override string Title => "Section View";

    private PlaneState StateFor(int axis) => _planes.First(p => p.Axis == axis);

    private static double At(Vec3 v, int i) => i == 0 ? v.X : i == 1 ? v.Y : v.Z;

    private static double MidOffset(BBox b, int axis)
    {
        var lo = At(b.Min, axis);
        var hi = At(b.Max, axis);
        var mid = (lo + hi) / 2;
        return Math.Abs(mid) <= Math.Max(1e-6, (hi - lo) * 1e-6) ? 0 : mid;
    }

    private double DefaultStep(int axis, UnitContext ctx)
    {
        var fallback = Units.UNIT_SYSTEMS[ctx.Units].Scale;
        if (app.BBox is not BBox b) return fallback;
        var extent = At(b.Max, axis) - At(b.Min, axis);
        if (!(extent > 0) || !double.IsFinite(extent)) return fallback;
        return Math.Max(extent * 0.01, 1e-6);
    }

    private (double Min, double Max) SliderRange(PlaneState state)
    {
        double lo, hi;
        var n = state.BaseNormal;
        if (app.BBox is BBox b)
        {
            var cx = (b.Min.X + b.Max.X) / 2;
            var cy = (b.Min.Y + b.Max.Y) / 2;
            var cz = (b.Min.Z + b.Max.Z) / 2;
            var c = Vec.Dot(new Vec3(cx, cy, cz), n);
            var half = Math.Abs(n.X) * (b.Max.X - b.Min.X) / 2
                + Math.Abs(n.Y) * (b.Max.Y - b.Min.Y) / 2
                + Math.Abs(n.Z) * (b.Max.Z - b.Min.Z) / 2;
            lo = c - half;
            hi = c + half;
            var pad = Math.Max(Math.Max(0.5, (hi - lo) * 0.02), Vec.Dist(b.Min, b.Max) * 0.01);
            lo -= pad;
            hi += pad;
        }
        else
        {
            lo = state.Offset - 50;
            hi = state.Offset + 50;
        }
        if (hi - lo < 1e-6)
        {
            var mid = (lo + hi) / 2;
            lo = mid - 0.5;
            hi = mid + 0.5;
        }
        lo = Math.Min(lo, state.Offset);
        hi = Math.Max(hi, state.Offset);
        if (hi - lo < 1e-6) hi = lo + 1;
        return (lo, hi);
    }

    private List<SectionPlane> ActivePlanes()
    {
        var list = new List<SectionPlane>(3);
        foreach (var state in _planes)
        {
            if (!state.Enabled) continue;
            var n = state.Flip ? -state.BaseNormal : state.BaseNormal;
            var off = state.Flip ? -state.Offset : state.Offset;
            list.Add(new SectionPlane(n, off));
        }
        return list;
    }

    private void Apply()
    {
        app.Renderer.SetSections(ActivePlanes());
        app.SyncSectionState();
    }

    private void Preview() => app.PreviewSections(ActivePlanes());

    public override List<PmNode> Render()
    {
        // Mount after the previous panel cancels, so its cleanup cannot clear these planes.
        var ctx = app.UnitCtx();
        foreach (var state in _planes)
            if (!state.StepUserSet)
                state.Step = DefaultStep(state.Axis, ctx);
        Apply();
        var roots = new List<PmNode>();
        foreach (var state in _planes)
        {
            var s = state;
            var accent = ThreeDTheme.Color(SectionPalette.TokenOf(s.Axis));
            var (min, max) = SliderRange(s);
            PmSliderNode? offsetSlider = null;
            var offsetField = new PmNumberNode("Offset", null, s.Offset, "length", ctx, null, null,
                v =>
                {
                    s.Offset = v;
                    offsetSlider?.SyncValue(v);
                    Apply();
                }, accent)
            { Grow = true };
            var stepField = new PmNumberNode("Step", null, s.Step, "length", ctx, 1e-6, null,
                v =>
                {
                    s.Step = v;
                    s.StepUserSet = true;
                    offsetSlider?.SetStep(v);
                }, accent)
            { Grow = true };
            offsetSlider = new PmSliderNode(min, max, s.Step, s.Offset,
                v =>
                {
                    s.Offset = v;
                    offsetField.SetValue(v);
                    Preview();
                },
                () => Apply(),
                "Drag to move the section plane", accent);
            roots.Add(PanelKit.Sec(s.Label, new PmNode?[]
            {
                new PmRow(offsetField, stepField),
                offsetSlider,
                PanelKit.Check("Flip side", s.Flip, v => { s.Flip = v; Apply(); }, accent),
            }, collapsed: !s.Enabled, hasCheck: true, isChecked: s.Enabled, onCheck: v => { s.Enabled = v; Apply(); }, accent: accent));
        }
        roots.Add(new PmParaNode("Check one or more planes to cut the part. Each plane has its own offset, step and slider. Step is the distance per slider step; it defaults to 1% of the part size along that plane and can be changed."));
        return roots;
    }

    public override bool Ok() => true;
}
