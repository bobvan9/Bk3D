// PropertyManager panels for creating datum planes, datum axes and datum points.

using Bk3D.Editor;
using Bk3D.ThreeD;
using Bk3D.ThreeD.App;
using Bk3D.ThreeD.Kernel;
using Bk3D.ThreeD.Model;

namespace Bk3D.App.ThreeD;

internal abstract class DatumPanelBase : PropertyPanel
{
    protected ThreeDWorkspace app;
    protected DatumPanelBase(ThreeDWorkspace app) { this.app = app; }
    internal override void Rebind(ThreeDWorkspace workspace) => app = workspace;

    public override void Dispose() => ReleaseOverlay();

    internal override void ReleaseOverlay()
    {
        DatumVisuals.ClearPreview(app.Renderer);
        app.Renderer.RequestRender();
    }

    protected void ShowPreview(DatumEntity? candidate)
    {
        DatumVisuals.DrawPreview(app.Renderer, candidate is { IsValid: true } ? new[] { candidate } : null, app.BBox);
        app.Renderer.RequestRender();
    }

    protected void ClearMessage() => SetMessage("", "");

    /// <summary>Hands the pick target to the next empty row once a row has been filled: after the
    /// first line of a two-line plane, or the face of a face + point plane, the next pick is meant
    /// for the other row, and asking the user to click that row in the pane first is pointless.</summary>
    protected void AdvancePick()
    {
        foreach (var box in Boxes)
        {
            if (box == ActiveBox || box.Items.Count > 0) continue;
            Activate(box);
            return;
        }
    }

    protected string AddDatum(DatumEntity candidate, string labelKey)
    {
        string? id = null;
        app.Store.Change(Loc.T(labelKey), doc =>
        {
            var occupied = new HashSet<string>(doc.Features.Select(f => f.Id));
            if (doc.Datums != null)
                foreach (var d in doc.Datums) occupied.Add(d.Id);
            id = Document.AllocateId(doc, "d", occupied);
            var copy = candidate.Clone();
            copy.Id = id;
            doc.Datums ??= new List<DatumEntity>();
            doc.Datums.Add(copy);
        }, reason: "datum");
        return id ?? "";
    }

    protected DatumEntity? FindDatum(string id, string kind)
    {
        if (app.Store.Doc.Datums is not { } list) return null;
        foreach (var d in list)
            if (d.Id == id && d.Kind == kind && d.IsValid) return d;
        return null;
    }

    protected string PointLabel(Vec3 p)
    {
        var u = Units.UNIT_SYSTEMS[app.Store.Doc.Units];
        var dec = Math.Max(4, app.Store.Doc.Decimals);
        return Loc.F("Point ({0}, {1}, {2})",
            Units.FormatNumber(p.X / u.Scale, dec),
            Units.FormatNumber(p.Y / u.Scale, dec),
            Units.FormatNumber(p.Z / u.Scale, dec));
    }

    protected SelBoxItem? ConvertPoint(SelItem it)
    {
        Vec3 p;
        switch (it.Kind)
        {
            case SelKinds.Vertex:
            case SelKinds.SectionVertex:
                p = it.P;
                break;
            case SelKinds.SectionFace:
            case SelKinds.SectionEdge:
                p = it.P;
                break;
            case SelKinds.Face:
            case SelKinds.Edge:
                if (app.LastPickPoint is not Vec3 lp) return null;
                p = lp;
                break;
            case SelKinds.DatumPoint:
                if (FindDatum(it.Name, DatumKind.Point) is not { } datum) return null;
                p = datum.Origin;
                break;
            default:
                return null;
        }
        if (!DatumGeometry.Finite(p)) return null;
        var vertex = SelItem.Vertex(p);
        return new SelBoxItem { Item = vertex, Data = vertex, Label = PointLabel(p) };
    }

    protected bool TryRefFrame(SelItem? item, out Frame frame)
    {
        frame = default;
        if (item == null) return false;
        switch (item.Kind)
        {
            case SelKinds.Plane:
                if (app.FrameOfPlane(item.Ref) is Frame f)
                {
                    frame = f;
                    return true;
                }
                return false;
            case SelKinds.Face:
            {
                if (item.Index < 0 || item.Index >= app.Faces.Count) return false;
                var face = app.Faces[item.Index];
                if (face.Normal is not Vec3 n || Vec.Len(n) < 0.5) return false;
                frame = Planes.PlaneFrame(face.Center, n, face.Frame?.X);
                return true;
            }
            case SelKinds.SectionFace:
            {
                if (app.SectionFaceOf(item) is not { } sf) return false;
                frame = Planes.PlaneFrame(sf.Center, sf.Normal, sf.Frame.X);
                return true;
            }
            case SelKinds.DatumPlane:
            {
                if (FindDatum(item.Name, DatumKind.Plane) is not { } d) return false;
                frame = DatumGeometry.PlaneFrame(d, null);
                return true;
            }
            default:
                return false;
        }
    }

    protected string RefPlaneLabel(SelItem it)
    {
        switch (it.Kind)
        {
            case SelKinds.Plane:
                if (it.Ref is { Kind: "base" } r && Planes.BASE_PLANE_NAMES.TryGetValue(r.Plane, out var baseName))
                    return Loc.T(baseName);
                return Loc.T("Plane");
            case SelKinds.Face:
                return Loc.F("Face <{0}> ({1})", it.Index + 1, Loc.T("plane"));
            case SelKinds.SectionFace:
                return Loc.F("Section Face <{0}> ({1})", it.Index + 1, Loc.T("plane"));
            case SelKinds.DatumPlane:
                return DatumVisuals.LabelForId(app.Store.Doc, it.Name);
            default:
                return Loc.T("Plane");
        }
    }

    protected SelBoxItem? ConvertRefPlane(SelItem it)
    {
        if (!TryRefFrame(it, out _)) return null;
        return new SelBoxItem { Item = it, Data = it, Label = RefPlaneLabel(it) };
    }

    protected bool TryAxis(SelItem? item, bool allowEdges, bool allowDatumAxis, out Vec3 origin, out Vec3 dir)
    {
        origin = default;
        dir = default;
        if (item == null) return false;
        switch (item.Kind)
        {
            case SelKinds.Face:
            {
                if (item.Index < 0 || item.Index >= app.Faces.Count) return false;
                var face = app.Faces[item.Index];
                if (face.Type != "cylinder" || face.Axis is not AxisInfo axis) return false;
                var d = DatumGeometry.CanonicalAxisDir(axis.D);
                if (Vec.Len(d) < 0.5 || !DatumGeometry.Finite(axis.P)) return false;
                origin = axis.P;
                dir = d;
                return true;
            }
            case SelKinds.Edge:
            {
                if (!allowEdges || item.Index < 0 || item.Index >= app.Edges.Count) return false;
                var edge = app.Edges[item.Index];
                if (edge.Radius is not double radius || radius <= 0 || edge.Center is not Vec3 center || edge.Axis is not Vec3 axis)
                    return false;
                var d = DatumGeometry.CanonicalAxisDir(axis);
                if (Vec.Len(d) < 0.5 || !DatumGeometry.Finite(center)) return false;
                origin = center;
                dir = d;
                return true;
            }
            case SelKinds.SectionEdge:
            {
                if (!allowEdges || app.SectionEdgeOf(item) is not { } edge) return false;
                if (edge.Radius is not double radius || radius <= 0 || edge.Center is not Vec3 center || edge.Axis is not Vec3 axis)
                    return false;
                var d = DatumGeometry.CanonicalAxisDir(axis);
                if (Vec.Len(d) < 0.5 || !DatumGeometry.Finite(center)) return false;
                origin = center;
                dir = d;
                return true;
            }
            case SelKinds.DatumAxis:
            {
                if (!allowDatumAxis || FindDatum(item.Name, DatumKind.Axis) is not { } datum || datum.Direction is not Vec3 axis)
                    return false;
                var d = DatumGeometry.CanonicalAxisDir(axis);
                if (Vec.Len(d) < 0.5 || !DatumGeometry.Finite(datum.Origin)) return false;
                origin = datum.Origin;
                dir = d;
                return true;
            }
            default:
                return false;
        }
    }

    /// <summary>Origin (midpoint) and unit direction of a straight line read off an edge or a datum axis.</summary>
    protected bool TryLine(SelItem? item, out Vec3 origin, out Vec3 dir)
    {
        origin = default;
        dir = default;
        if (item == null) return false;
        Vec3? raw;
        switch (item.Kind)
        {
            case SelKinds.Edge:
                if (item.Index < 0 || item.Index >= app.Edges.Count) return false;
                origin = app.Edges[item.Index].Mid;
                raw = app.Edges[item.Index].Dir;
                break;
            case SelKinds.SectionEdge:
                if (app.SectionEdgeOf(item) is not { } sectionEdge) return false;
                origin = sectionEdge.Mid;
                raw = sectionEdge.Dir;
                break;
            case SelKinds.DatumAxis:
                if (FindDatum(item.Name, DatumKind.Axis) is not { } axis || axis.Direction is not Vec3 axisDir) return false;
                origin = axis.Origin;
                raw = axisDir;
                break;
            default:
                return false;
        }
        if (raw is not Vec3 v || !DatumGeometry.Finite(origin)) return false;
        var len = Vec.Len(v);
        if (!double.IsFinite(len) || len < 1e-9) return false;
        dir = v * (1 / len);
        return true;
    }

    protected SelBoxItem? ConvertLine(SelItem it) =>
        TryLine(it, out _, out _) ? new SelBoxItem { Item = it, Data = it, Label = LineLabel(it) } : null;

    protected string LineLabel(SelItem it) => it.Kind switch
    {
        SelKinds.Edge => Loc.F("Edge <{0}>", it.Index + 1),
        SelKinds.SectionEdge => Loc.F("Section Edge <{0}>", it.Index + 1),
        SelKinds.DatumAxis => DatumVisuals.LabelForId(app.Store.Doc, it.Name),
        _ => Loc.T("Line"),
    };

    protected string AxisLabel(SelItem it)
    {
        switch (it.Kind)
        {
            case SelKinds.Face:
                return Loc.F("Face <{0}> ({1})", it.Index + 1, Loc.T("cylinder"));
            case SelKinds.Edge:
            {
                var type = it.Index >= 0 && it.Index < app.Edges.Count ? app.Edges[it.Index].Type : "circle";
                return Loc.F("Edge <{0}> ({1})", it.Index + 1, Loc.T(type));
            }
            case SelKinds.SectionEdge:
                return Loc.F("Section Edge <{0}> ({1})", it.Index + 1, Loc.T("circle"));
            case SelKinds.DatumAxis:
                return DatumVisuals.LabelForId(app.Store.Doc, it.Name);
            default:
                return Loc.T("Axis");
        }
    }

    protected SelBoxItem? ConvertAxis(SelItem it, bool allowEdges, bool allowDatumAxis)
    {
        if (!TryAxis(it, allowEdges, allowDatumAxis, out _, out _)) return null;
        return new SelBoxItem { Item = it, Data = it, Label = AxisLabel(it) };
    }
}

internal sealed class DatumPlanePanel : DatumPanelBase
{
    private const string ModeFace = "face";
    private const string ModeThreePoints = "threePoints";
    private const string ModePointParallel = "facePoint";
    private const string ModeFaceLine = "faceLine";
    private const string ModeTwoLines = "twoLines";
    private const string ModeAxisAngle = "axisAngle";
    private const string ModeAxisPoint = "axisPoint";

    // A picked face or plane is itself the datum plane, so that is the default: the other methods all
    // need a second pick, which is exactly what the user objected to after selecting a face.
    private string _mode = ModeFace;
    private SelBoxItem? _faceItem;
    private SelBoxItem? _flPlane;
    private SelBoxItem? _flLine;
    private SelBoxItem? _tlLineA;
    private SelBoxItem? _tlLineB;
    private List<SelBoxItem> _points = new();
    private SelBoxItem? _ppPoint;
    private SelBoxItem? _ppPlane;
    private SelBoxItem? _aaAxis;
    private SelBoxItem? _aaPlane;
    private double _aaAngle = 45;
    private SelBoxItem? _apAxis;
    private SelBoxItem? _apPoint;
    /// <summary>Parallel offset of the face method: 0 keeps the datum plane exactly on the picked
    /// face, any other value moves it along the face normal by that much.</summary>
    private double _faceOffset;

    public DatumPlanePanel(ThreeDWorkspace app) : base(app)
    {
        Icon = "datumPlane";
        Confirm = true;
    }

    public override string Title => Loc.T("Datum Plane");

    public override List<PmNode> Render()
    {
        var modes = new List<(string Value, string Label)>
        {
            (ModeFace, Loc.T("Face / Plane")),
            (ModeThreePoints, Loc.T("Three Points")),
            (ModePointParallel, Loc.T("Face + Point")),
            (ModeFaceLine, Loc.T("Face + Line (perpendicular)")),
            (ModeTwoLines, Loc.T("Two Lines")),
            (ModeAxisAngle, Loc.T("Axis + Angle to Plane")),
            (ModeAxisPoint, Loc.T("Axis + Point")),
        };
        var modeNode = new PmSelectNode(Loc.T("Method"), null, _mode, modes, value =>
        {
            _mode = value;
            ClearMessage();
            app.RefreshPanel();
        });
        var nodes = new List<PmNode>
        {
            PanelKit.Sec(Loc.T("Method"), new PmNode?[] { modeNode, new PmParaNode(ModeDescription()) }),
        };

        var pointFilter = new PickFilter { Face = true, Edge = true, Vertex = true };
        var planeFilter = new PickFilter { PlanarOnly = true, Plane = true, DatumPlane = true };
        var axisFilter = new PickFilter { Face = true, Edge = true, RadiusOnly = true, DatumAxis = true };
        var lineFilter = new PickFilter { Edge = true, LinearOnly = true, DatumAxis = true };

        switch (_mode)
        {
            case ModeFace:
            {
                var box = new SelectionBox(this, "Plane", planeFilter, ConvertRefPlane, items =>
                {
                    _faceItem = items.Count > 0 ? items[^1] : null;
                    ClearMessage();
                    UpdatePreview();
                }, single: true, placeholder: "Select a plane or planar face", icon: "datumPlane");
                if (_faceItem != null) box.SetItems(new List<SelBoxItem> { _faceItem });
                var offsetNode = new PmNumberNode("Offset", null, _faceOffset, "length", app.UnitCtx(), null, null, v =>
                {
                    _faceOffset = v;
                    ClearMessage();
                    UpdatePreview();
                })
                { Grow = true };
                nodes.Add(PanelKit.Sec(Loc.T("Selections"), new PmNode?[] { box.Node, offsetNode }));
                break;
            }
            case ModeThreePoints:
            {
                SelectionBox? box = null;
                box = new SelectionBox(this, "Points", pointFilter, ConvertPoint, items =>
                {
                    _points = items.TakeLast(3).ToList();
                    if (items.Count != _points.Count) box?.SetItems(new List<SelBoxItem>(_points));
                    ClearMessage();
                    UpdatePreview();
                }, placeholder: "Select three points on the model", icon: "datumPoint");
                box.SetItems(new List<SelBoxItem>(_points));
                nodes.Add(PanelKit.Sec(Loc.T("Selections"), new PmNode?[] { box.Node }));
                break;
            }
            case ModePointParallel:
            {
                var pointBox = new SelectionBox(this, "Point", pointFilter, ConvertPoint, items =>
                {
                    _ppPoint = items.Count > 0 ? items[^1] : null;
                    ClearMessage();
                    UpdatePreview();
                    AdvancePick();
                }, single: true, placeholder: "Select a point on the model", icon: "datumPoint", key: "pp-point");
                if (_ppPoint != null) pointBox.SetItems(new List<SelBoxItem> { _ppPoint });
                var planeBox = new SelectionBox(this, "Plane", planeFilter, ConvertRefPlane, items =>
                {
                    _ppPlane = items.Count > 0 ? items[^1] : null;
                    ClearMessage();
                    UpdatePreview();
                    AdvancePick();
                }, single: true, placeholder: "Select a plane or planar face", icon: "datumPlane", key: "pp-plane");
                if (_ppPlane != null) planeBox.SetItems(new List<SelBoxItem> { _ppPlane });
                nodes.Add(PanelKit.Sec(Loc.T("Selections"), new PmNode?[] { planeBox.Node, pointBox.Node }));
                break;
            }
            case ModeFaceLine:
            {
                var planeBox = new SelectionBox(this, "Plane", planeFilter, ConvertRefPlane, items =>
                {
                    _flPlane = items.Count > 0 ? items[^1] : null;
                    ClearMessage();
                    UpdatePreview();
                    AdvancePick();
                }, single: true, placeholder: "Select a plane or planar face", icon: "datumPlane", key: "fl-plane");
                if (_flPlane != null) planeBox.SetItems(new List<SelBoxItem> { _flPlane });
                var lineBox = new SelectionBox(this, "Line", lineFilter, ConvertLine, items =>
                {
                    _flLine = items.Count > 0 ? items[^1] : null;
                    ClearMessage();
                    UpdatePreview();
                    AdvancePick();
                }, single: true, placeholder: "Select a straight edge or datum axis", icon: "datumAxis", key: "fl-line");
                if (_flLine != null) lineBox.SetItems(new List<SelBoxItem> { _flLine });
                nodes.Add(PanelKit.Sec(Loc.T("Selections"), new PmNode?[] { planeBox.Node, lineBox.Node }));
                break;
            }
            case ModeTwoLines:
            {
                var lineA = new SelectionBox(this, "Line", lineFilter, ConvertLine, items =>
                {
                    _tlLineA = items.Count > 0 ? items[^1] : null;
                    ClearMessage();
                    UpdatePreview();
                    AdvancePick();
                }, single: true, placeholder: "Select a straight edge or datum axis", icon: "datumAxis", key: "tl-line-a");
                if (_tlLineA != null) lineA.SetItems(new List<SelBoxItem> { _tlLineA });
                var lineB = new SelectionBox(this, "Line", lineFilter, ConvertLine, items =>
                {
                    _tlLineB = items.Count > 0 ? items[^1] : null;
                    ClearMessage();
                    UpdatePreview();
                    AdvancePick();
                }, single: true, placeholder: "Select a straight edge or datum axis", icon: "datumAxis", key: "tl-line-b");
                if (_tlLineB != null) lineB.SetItems(new List<SelBoxItem> { _tlLineB });
                nodes.Add(PanelKit.Sec(Loc.T("Selections"), new PmNode?[] { lineA.Node, lineB.Node }));
                break;
            }
            case ModeAxisAngle:
            {
                var axisBox = new SelectionBox(this, "Axis", axisFilter, it => ConvertAxis(it, true, true), items =>
                {
                    _aaAxis = items.Count > 0 ? items[^1] : null;
                    ClearMessage();
                    UpdatePreview();
                    AdvancePick();
                }, single: true, placeholder: "Select a cylindrical face, circular edge or datum axis", icon: "datumAxis", key: "aa-axis");
                if (_aaAxis != null) axisBox.SetItems(new List<SelBoxItem> { _aaAxis });
                var planeBox = new SelectionBox(this, "Plane", planeFilter, ConvertRefPlane, items =>
                {
                    _aaPlane = items.Count > 0 ? items[^1] : null;
                    ClearMessage();
                    UpdatePreview();
                    AdvancePick();
                }, single: true, placeholder: "Select a plane or planar face", icon: "datumPlane", key: "aa-plane");
                if (_aaPlane != null) planeBox.SetItems(new List<SelBoxItem> { _aaPlane });
                var angleNode = new PmNumberNode(Loc.T("Angle"), null, _aaAngle, "angle", app.UnitCtx(), null, null, v =>
                {
                    _aaAngle = v;
                    ClearMessage();
                    UpdatePreview();
                });
                nodes.Add(PanelKit.Sec(Loc.T("Selections"), new PmNode?[] { axisBox.Node, planeBox.Node }));
                nodes.Add(PanelKit.Sec(Loc.T("Angle"), new PmNode?[] { angleNode }));
                break;
            }
            case ModeAxisPoint:
            {
                var axisBox = new SelectionBox(this, "Axis", axisFilter, it => ConvertAxis(it, true, true), items =>
                {
                    _apAxis = items.Count > 0 ? items[^1] : null;
                    ClearMessage();
                    UpdatePreview();
                    AdvancePick();
                }, single: true, placeholder: "Select a cylindrical face, circular edge or datum axis", icon: "datumAxis", key: "ap-axis");
                if (_apAxis != null) axisBox.SetItems(new List<SelBoxItem> { _apAxis });
                var pointBox = new SelectionBox(this, "Point", pointFilter, ConvertPoint, items =>
                {
                    _apPoint = items.Count > 0 ? items[^1] : null;
                    ClearMessage();
                    UpdatePreview();
                    AdvancePick();
                }, single: true, placeholder: "Select a point on the model", icon: "datumPoint", key: "ap-point");
                if (_apPoint != null) pointBox.SetItems(new List<SelBoxItem> { _apPoint });
                nodes.Add(PanelKit.Sec(Loc.T("Selections"), new PmNode?[] { axisBox.Node, pointBox.Node }));
                break;
            }
        }
        UpdatePreview();
        return nodes;
    }

    private string ModeDescription() => _mode switch
    {
        ModeFace => Loc.T("Pick a plane or planar face. The datum plane is that face, with no further pick; an offset moves it parallel to that face."),
        ModeThreePoints => Loc.T("Pick three non-collinear points on the model. The plane passes through all three points."),
        ModePointParallel => Loc.T("Pick a plane or planar face, then a point. The new plane is parallel to that face and passes through the point."),
        ModeFaceLine => Loc.T("Pick a plane or planar face, then a straight edge or datum axis. The new plane contains that line and is perpendicular to the face."),
        ModeTwoLines => Loc.T("Pick two straight edges or datum axes. The new plane contains both lines; skew lines have no common plane."),
        ModeAxisAngle => Loc.T("Pick an axis and a plane or planar face, then enter the angle. The new plane contains the axis and makes the given angle with the selected plane."),
        _ => Loc.T("Pick an axis and a point. The new plane contains both the axis and the point."),
    };

    private void UpdatePreview() => ShowPreview(BuildCandidate(out _));

    private DatumEntity? BuildCandidate(out string? error)
    {
        error = null;
        switch (_mode)
        {
            case ModeFace:
            {
                if (_faceItem?.Data is not SelItem face || !TryRefFrame(face, out var frame))
                {
                    error = Loc.T("Select a plane or planar face.");
                    return null;
                }
                var normal = Vec.Normalize(frame.N);
                if (Vec.Len(normal) < 0.5)
                {
                    error = Loc.T("The plane could not be created from these selections.");
                    return null;
                }
                return new DatumEntity
                {
                    Kind = DatumKind.Plane,
                    Origin = frame.O + normal * _faceOffset,
                    Direction = normal,
                    XDirection = frame.X,
                };
            }
            case ModeThreePoints:
            {
                var pts = _points
                    .Select(x => x.Data as SelItem)
                    .Where(x => x != null)
                    .Select(x => x!.P)
                    .ToList();
                if (pts.Count < 3)
                {
                    error = Loc.T("Select three points.");
                    return null;
                }
                if (!DatumGeometry.TryThreePoints(pts[0], pts[1], pts[2], out var origin, out var normal))
                {
                    error = Loc.T("The selected points are collinear.");
                    return null;
                }
                return new DatumEntity { Kind = DatumKind.Plane, Origin = origin, Direction = normal, XDirection = pts[1] - pts[0] };
            }
            case ModePointParallel:
            {
                if (_ppPoint?.Data is not SelItem point || _ppPlane?.Data is not SelItem plane)
                {
                    error = Loc.T("Select a point and a plane or planar face.");
                    return null;
                }
                if (!DatumGeometry.Finite(point.P) || !TryRefFrame(plane, out var frame))
                {
                    error = Loc.T("Select a point and a plane or planar face.");
                    return null;
                }
                var normal = Vec.Normalize(frame.N);
                if (Vec.Len(normal) < 0.5)
                {
                    error = Loc.T("The plane could not be created from these selections.");
                    return null;
                }
                return new DatumEntity { Kind = DatumKind.Plane, Origin = point.P, Direction = normal, XDirection = frame.X };
            }
            case ModeFaceLine:
            {
                if (_flPlane?.Data is not SelItem faceItem || !TryRefFrame(faceItem, out var faceFrame))
                {
                    error = Loc.T("Select a plane or planar face.");
                    return null;
                }
                if (!TryLine(_flLine?.Data as SelItem, out var lineOrigin, out var lineDir))
                {
                    error = Loc.T("Select a straight edge or datum axis.");
                    return null;
                }
                var faceNormal = Vec.Normalize(faceFrame.N);
                var planeNormal = Vec.Cross(lineDir, faceNormal);
                if (Vec.Len(faceNormal) < 0.5 || Vec.Len(planeNormal) < 1e-6)
                {
                    error = Loc.T("The line is normal to the face, so the plane is not unique.");
                    return null;
                }
                return new DatumEntity
                {
                    Kind = DatumKind.Plane,
                    Origin = lineOrigin,
                    Direction = Vec.Normalize(planeNormal),
                    XDirection = lineDir,
                };
            }
            case ModeTwoLines:
            {
                if (!TryLine(_tlLineA?.Data as SelItem, out var aOrigin, out var aDir)
                    || !TryLine(_tlLineB?.Data as SelItem, out var bOrigin, out var bDir))
                {
                    error = Loc.T("Select two straight edges or datum axes.");
                    return null;
                }
                var cross = Vec.Cross(aDir, bDir);
                if (Vec.Len(cross) > 1e-6)
                {
                    // Non-parallel: they share a plane only when they actually intersect or are coplanar.
                    var normalCand = Vec.Normalize(cross);
                    var gap = Math.Abs(Vec.Dot(Vec.Sub(bOrigin, aOrigin), normalCand));
                    if (gap > 1e-6 * (1 + Vec.Dist(aOrigin, bOrigin)))
                    {
                        error = Loc.T("The two lines do not lie in one plane.");
                        return null;
                    }
                    var w = Vec.Sub(aOrigin, bOrigin);
                    var bdot = Vec.Dot(aDir, bDir);
                    var denom = 1 - bdot * bdot;
                    var t = denom > 1e-9 ? (bdot * Vec.Dot(bDir, w) - Vec.Dot(aDir, w)) / denom : 0;
                    var common = aOrigin + aDir * t;
                    return new DatumEntity
                    {
                        Kind = DatumKind.Plane,
                        Origin = DatumGeometry.Finite(common) ? common : aOrigin,
                        Direction = normalCand,
                        XDirection = aDir,
                    };
                }
                var offset = Vec.Sub(bOrigin, aOrigin);
                var perpendicular = offset - aDir * Vec.Dot(offset, aDir);
                if (Vec.Len(perpendicular) < 1e-6 * (1 + Vec.Len(offset)))
                {
                    error = Loc.T("The two lines are collinear.");
                    return null;
                }
                return new DatumEntity
                {
                    Kind = DatumKind.Plane,
                    Origin = aOrigin,
                    Direction = Vec.Normalize(Vec.Cross(aDir, perpendicular)),
                    XDirection = aDir,
                };
            }
            case ModeAxisAngle:
            {
                if (!TryAxis(_aaAxis?.Data as SelItem, true, true, out var origin, out var axisDir))
                {
                    error = Loc.T("Select a cylindrical face, circular edge or datum axis.");
                    return null;
                }
                if (!TryRefFrame(_aaPlane?.Data as SelItem, out var frame))
                {
                    error = Loc.T("Select a plane or planar face.");
                    return null;
                }
                if (!DatumGeometry.TryAxisAngle(origin, axisDir, frame.N, _aaAngle, out var normal))
                {
                    error = Loc.T("The plane could not be created from these selections.");
                    return null;
                }
                return new DatumEntity { Kind = DatumKind.Plane, Origin = origin, Direction = normal, XDirection = axisDir };
            }
            default:
            {
                if (!TryAxis(_apAxis?.Data as SelItem, true, true, out var origin, out var axisDir))
                {
                    error = Loc.T("Select a cylindrical face, circular edge or datum axis.");
                    return null;
                }
                if (_apPoint?.Data is not SelItem point || !DatumGeometry.Finite(point.P))
                {
                    error = Loc.T("Select a point on the model.");
                    return null;
                }
                if (!DatumGeometry.TryAxisPoint(origin, axisDir, point.P, out var normal))
                {
                    error = Loc.T("The point lies on the axis.");
                    return null;
                }
                return new DatumEntity { Kind = DatumKind.Plane, Origin = origin, Direction = normal, XDirection = axisDir };
            }
        }
    }

    public override bool Ok()
    {
        var candidate = BuildCandidate(out var error);
        if (candidate == null)
        {
            SetMessage("error", error ?? Loc.T("The plane could not be created from these selections."));
            return false;
        }
        AddDatum(candidate, "Create Datum Plane");
        app.ShowInfoToast(Loc.T("Datum plane created."));
        return true;
    }
}

internal sealed class DatumAxisPanel : DatumPanelBase
{
    private SelBoxItem? _axisItem;

    public DatumAxisPanel(ThreeDWorkspace app) : base(app)
    {
        Icon = "datumAxis";
        Confirm = true;
    }

    public override string Title => Loc.T("Datum Axis");

    public override List<PmNode> Render()
    {
        var box = new SelectionBox(this, "Cylindrical Face",
            new PickFilter { Face = true, RadiusOnly = true },
            it => ConvertAxis(it, false, false),
            items =>
            {
                _axisItem = items.Count > 0 ? items[^1] : null;
                ClearMessage();
                UpdatePreview();
            },
            single: true, placeholder: "Select a cylindrical or arc face", icon: "datumAxis");
        if (_axisItem != null) box.SetItems(new List<SelBoxItem> { _axisItem });
        UpdatePreview();
        return new List<PmNode>
        {
            PanelKit.Sec(Loc.T("Selections"), new PmNode?[]
            {
                box.Node,
                new PmParaNode(Loc.T("Pick a cylindrical or arc face. The datum axis is the centre axis of the face.")),
            }),
        };
    }

    private void UpdatePreview()
    {
        if (!TryAxis(_axisItem?.Data as SelItem, false, false, out var origin, out var dir))
        {
            ShowPreview(null);
            return;
        }
        ShowPreview(new DatumEntity { Kind = DatumKind.Axis, Origin = origin, Direction = dir });
    }

    public override bool Ok()
    {
        if (!TryAxis(_axisItem?.Data as SelItem, false, false, out var origin, out var dir))
        {
            SetMessage("error", Loc.T("Select a cylindrical or arc face."));
            return false;
        }
        AddDatum(new DatumEntity { Kind = DatumKind.Axis, Origin = origin, Direction = dir }, "Create Datum Axis");
        app.ShowInfoToast(Loc.T("Datum axis created."));
        return true;
    }
}

internal sealed class DatumPointPanel : DatumPanelBase
{
    private SelBoxItem? _pointItem;

    public DatumPointPanel(ThreeDWorkspace app) : base(app)
    {
        Icon = "datumPoint";
        Confirm = true;
    }

    public override string Title => Loc.T("Datum Point");

    public override List<PmNode> Render()
    {
        var box = new SelectionBox(this, "Point",
            new PickFilter { Face = true, Edge = true, Vertex = true },
            ConvertPoint,
            items =>
            {
                _pointItem = items.Count > 0 ? items[^1] : null;
                ClearMessage();
                UpdatePreview();
            },
            single: true, placeholder: "Select a point on the model", icon: "datumPoint");
        if (_pointItem != null) box.SetItems(new List<SelBoxItem> { _pointItem });
        UpdatePreview();
        return new List<PmNode>
        {
            PanelKit.Sec(Loc.T("Selections"), new PmNode?[]
            {
                box.Node,
                new PmParaNode(Loc.T("Pick any point on the model to place a datum point.")),
            }),
        };
    }

    private void UpdatePreview()
    {
        if (_pointItem?.Data is SelItem it && DatumGeometry.Finite(it.P))
            ShowPreview(new DatumEntity { Kind = DatumKind.Point, Origin = it.P });
        else
            ShowPreview(null);
    }

    public override bool Ok()
    {
        if (_pointItem?.Data is not SelItem it || !DatumGeometry.Finite(it.P))
        {
            SetMessage("error", Loc.T("Select a point on the model."));
            return false;
        }
        AddDatum(new DatumEntity { Kind = DatumKind.Point, Origin = it.P }, "Create Datum Point");
        app.ShowInfoToast(Loc.T("Datum point created."));
        return true;
    }
}
