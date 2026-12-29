// Drawing and preview of user-created datum planes, axes and points.

using Bk3D.Editor;
using Bk3D.ThreeD;
using Bk3D.ThreeD.Kernel;
using Bk3D.ThreeD.Model;
using Bk3D.ThreeD.Render;

namespace Bk3D.App.ThreeD;

internal static class DatumVisuals
{
    public const string PlaneTrisKey = "datumPlanes";
    public const string PlaneLinesKey = "datumPlaneEdges";
    public const string AxesKey = "datumAxes";
    public const string PointsKey = "datumPoints";
    public const string PreviewPlaneTrisKey = "datumPreviewPlanes";
    public const string PreviewPlaneLinesKey = "datumPreviewPlaneEdges";
    public const string PreviewAxesKey = "datumPreviewAxes";
    public const string PreviewPointsKey = "datumPreviewPoints";

    private static readonly double[] PlaneBase = { 0.96, 0.62, 0.14 };
    private static readonly double[] AxisBase = { 0.13, 0.60, 0.93 };
    private static readonly double[] PointBase = { 0.90, 0.32, 0.55 };

    public static double DisplayHalf(BBox? b)
    {
        if (b == null) return 40;
        var dx = b.Max.X - b.Min.X;
        var dy = b.Max.Y - b.Min.Y;
        var dz = b.Max.Z - b.Min.Z;
        return Math.Max(20, Math.Sqrt(dx * dx + dy * dy + dz * dz) * 0.6);
    }

    public static Vec3? CenterOf(BBox? b) => b == null
        ? null
        : new Vec3((b.Min.X + b.Max.X) / 2, (b.Min.Y + b.Max.Y) / 2, (b.Min.Z + b.Max.Z) / 2);

    public static string Label(DatumEntity d, PartDocument doc)
    {
        var kindName = d.Kind switch
        {
            DatumKind.Plane => Loc.T("Datum Plane"),
            DatumKind.Axis => Loc.T("Datum Axis"),
            DatumKind.Point => Loc.T("Datum Point"),
            _ => "",
        };
        var n = 1;
        if (doc.Datums != null)
        {
            foreach (var x in doc.Datums)
            {
                if (x.Id == d.Id) break;
                if (x.Kind == d.Kind) n++;
            }
        }
        return kindName.Length > 0 ? kindName + " " + n : d.Id;
    }

    public static string LabelForId(PartDocument doc, string id)
    {
        if (doc.Datums != null)
        {
            foreach (var x in doc.Datums)
                if (x.Id == id) return Label(x, doc);
        }
        return Loc.T("Datum");
    }

    public static void Draw(Renderer renderer, IEnumerable<DatumEntity>? datums, BBox? bbox,
        IReadOnlySet<string>? selectedIds = null, string? hoverId = null)
    {
        DrawCore(renderer, datums, bbox, selectedIds, hoverId, preview: false);
    }

    public static void DrawPreview(Renderer renderer, IEnumerable<DatumEntity>? datums, BBox? bbox)
    {
        DrawCore(renderer, datums, bbox, null, null, preview: true);
    }

    public static void ClearPreview(Renderer renderer)
    {
        renderer.SetTris(PreviewPlaneTrisKey, null);
        renderer.SetLines(PreviewPlaneLinesKey, null);
        renderer.SetLines(PreviewAxesKey, null);
        renderer.SetPoints(PreviewPointsKey, null);
    }

    private static void DrawCore(Renderer renderer, IEnumerable<DatumEntity>? datums, BBox? bbox,
        IReadOnlySet<string>? selectedIds, string? hoverId, bool preview)
    {
        var triKey = preview ? PreviewPlaneTrisKey : PlaneTrisKey;
        var planeLineKey = preview ? PreviewPlaneLinesKey : PlaneLinesKey;
        var axisKey = preview ? PreviewAxesKey : AxesKey;
        var pointKey = preview ? PreviewPointsKey : PointsKey;

        var triPos = new List<float>();
        var triCol = new List<byte>();
        var planeLinePos = new List<float>();
        var planeLineCol = new List<byte>();
        var axisPos = new List<float>();
        var axisCol = new List<byte>();
        var pointPos = new List<float>();
        var pointCol = new List<byte>();
        var pointStyle = new List<float>();

        var half = DisplayHalf(bbox);
        var center = CenterOf(bbox);
        var theme = renderer.Theme;

        void AddPoint(Vec3 p, double[] color, byte alpha, float size, float style)
        {
            pointPos.Add((float)p.X); pointPos.Add((float)p.Y); pointPos.Add((float)p.Z);
            pointCol.Add((byte)Math.Round(color[0] * 255));
            pointCol.Add((byte)Math.Round(color[1] * 255));
            pointCol.Add((byte)Math.Round(color[2] * 255));
            pointCol.Add(alpha);
            pointStyle.Add(size); pointStyle.Add(style);
        }
        static void AddLine(List<float> pos, List<byte> col, Vec3 a, Vec3 b, double[] color, byte alpha)
        {
            pos.Add((float)a.X); pos.Add((float)a.Y); pos.Add((float)a.Z);
            pos.Add((float)b.X); pos.Add((float)b.Y); pos.Add((float)b.Z);
            col.Add((byte)Math.Round(color[0] * 255));
            col.Add((byte)Math.Round(color[1] * 255));
            col.Add((byte)Math.Round(color[2] * 255));
            col.Add(alpha);
        }

        if (datums != null)
        {
            foreach (var d in datums)
            {
                if (d == null || !d.IsValid) continue;
                var selected = !preview && selectedIds != null && selectedIds.Contains(d.Id);
                var hovered = !preview && !selected && hoverId != null && hoverId == d.Id;
                var emphasized = selected || hovered;
                var baseColor = d.Kind switch
                {
                    DatumKind.Plane => PlaneBase,
                    DatumKind.Axis => AxisBase,
                    _ => PointBase,
                };
                var color = selected ? theme.Selection : hovered ? theme.Hover : baseColor;
                switch (d.Kind)
                {
                    case DatumKind.Plane:
                    {
                        var frame = DatumGeometry.PlaneFrame(d, center);
                        var corners = new[]
                        {
                            Vec.ToWorld(frame, new Vec2(-half, -half)),
                            Vec.ToWorld(frame, new Vec2(half, -half)),
                            Vec.ToWorld(frame, new Vec2(half, half)),
                            Vec.ToWorld(frame, new Vec2(-half, half)),
                        };
                        var alpha = (byte)(preview ? 34 : emphasized ? 46 : 24);
                        foreach (var i in new[] { 0, 1, 2, 0, 2, 3 })
                        {
                            var p = corners[i];
                            triPos.Add((float)p.X); triPos.Add((float)p.Y); triPos.Add((float)p.Z);
                            triCol.Add((byte)Math.Round(color[0] * 255));
                            triCol.Add((byte)Math.Round(color[1] * 255));
                            triCol.Add((byte)Math.Round(color[2] * 255));
                            triCol.Add(alpha);
                        }
                        for (var i = 0; i < 4; i++)
                            AddLine(planeLinePos, planeLineCol, corners[i], corners[(i + 1) % 4], color, 255);
                        break;
                    }
                    case DatumKind.Axis:
                    {
                        var span = DatumGeometry.AxisSpan(d, half * 1.15, center);
                        AddLine(axisPos, axisCol, span.A, span.B, color, 255);
                        AddPoint(span.A, color, 255, emphasized ? 9 : 7, 1);
                        AddPoint(span.B, color, 255, emphasized ? 9 : 7, 1);
                        break;
                    }
                    case DatumKind.Point:
                    {
                        AddPoint(d.Origin, color, 255, emphasized ? 16 : 14, 2);
                        AddPoint(d.Origin, color, 255, emphasized ? 9 : 7, 1);
                        break;
                    }
                }
            }
        }

        renderer.SetTris(triKey, triPos.Count > 0
            ? new TriBatch { Positions = triPos.ToArray(), Colors = triCol.ToArray(), Depth = "test", Order = 1 }
            : null);
        renderer.SetLines(planeLineKey, planeLinePos.Count > 0
            ? new LineBatch
            {
                Positions = planeLinePos.ToArray(), Colors = planeLineCol.ToArray(),
                Width = 1.4, Depth = "test", Order = 1, Clip = false,
            }
            : null);
        renderer.SetLines(axisKey, axisPos.Count > 0
            ? new LineBatch
            {
                Positions = axisPos.ToArray(), Colors = axisCol.ToArray(),
                Width = preview ? 2.0 : 2.2, Depth = "always", Order = 17, Dash = 6, Clip = false,
            }
            : null);
        renderer.SetPoints(pointKey, pointPos.Count > 0
            ? new PointBatch
            {
                Positions = pointPos.ToArray(), Colors = pointCol.ToArray(), SizeStyle = pointStyle.ToArray(),
                Depth = "always", Order = 20,
            }
            : null);
    }
}
