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
    private const string ModePointParallel = "pointParallel";
    private const string ModeAxisAngle = "axisAngle";
    private const string ModeAxisPoint = "axisPoint";

    // A picked face or plane is itself the datum plane, so that is the default: the other methods all
    // need a second pick, which is exactly what the user objected to after selecting a face.
    private string _mode = ModeFace;
    private SelBoxItem? _faceItem;
    private List<SelBoxItem> _points = new();
    private SelBoxItem? _ppPoint;
    private SelBoxItem? _ppPlane;
    private SelBoxItem? _aaAxis;
    private SelBoxItem? _aaPlane;
    private double _aaAngle = 45;
    private SelBoxItem? _apAxis;
    private SelBoxItem? _apPoint;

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
            (ModePointParallel, Loc.T("Point + Parallel Plane")),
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
                nodes.Add(PanelKit.Sec(Loc.T("Selections"), new PmNode?[] { box.Node }));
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
                }, single: true, placeholder: "Select a point on the model", icon: "datumPoint");
                if (_ppPoint != null) pointBox.SetItems(new List<SelBoxItem> { _ppPoint });
                var planeBox = new SelectionBox(this, "Plane", planeFilter, ConvertRefPlane, items =>
                {
                    _ppPlane = items.Count > 0 ? items[^1] : null;
                    ClearMessage();
                    UpdatePreview();
                }, single: true, placeholder: "Select a plane or planar face", icon: "datumPlane");
                if (_ppPlane != null) planeBox.SetItems(new List<SelBoxItem> { _ppPlane });
                nodes.Add(PanelKit.Sec(Loc.T("Selections"), new PmNode?[] { pointBox.Node, planeBox.Node }));
                break;
            }
            case ModeAxisAngle:
            {
                var axisBox = new SelectionBox(this, "Axis", axisFilter, it => ConvertAxis(it, true, true), items =>
                {
                    _aaAxis = items.Count > 0 ? items[^1] : null;
                    ClearMessage();
                    UpdatePreview();
                }, single: true, placeholder: "Select a cylindrical face, circular edge or datum axis", icon: "datumAxis");
                if (_aaAxis != null) axisBox.SetItems(new List<SelBoxItem> { _aaAxis });
                var planeBox = new SelectionBox(this, "Plane", planeFilter, ConvertRefPlane, items =>
                {
                    _aaPlane = items.Count > 0 ? items[^1] : null;
                    ClearMessage();
                    UpdatePreview();
                }, single: true, placeholder: "Select a plane or planar face", icon: "datumPlane");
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
                }, single: true, placeholder: "Select a cylindrical face, circular edge or datum axis", icon: "datumAxis");
                if (_apAxis != null) axisBox.SetItems(new List<SelBoxItem> { _apAxis });
                var pointBox = new SelectionBox(this, "Point", pointFilter, ConvertPoint, items =>
                {
                    _apPoint = items.Count > 0 ? items[^1] : null;
                    ClearMessage();
                    UpdatePreview();
                }, single: true, placeholder: "Select a point on the model", icon: "datumPoint");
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
        ModeFace => Loc.T("Pick a plane or planar face. The datum plane is that face, with no further pick."),
        ModeThreePoints => Loc.T("Pick three non-collinear points on the model. The plane passes through all three points."),
        ModePointParallel => Loc.T("Pick a point and a plane or planar face. The new plane passes through the point and is parallel to the selected plane."),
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
                return new DatumEntity { Kind = DatumKind.Plane, Origin = frame.O, Direction = normal, XDirection = frame.X };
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
