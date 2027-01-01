using System.Text.Json.Nodes;
using Bk3D.ThreeD.App;
using Bk3D.ThreeD.Kernel;
using Bk3D.ThreeD.Model;

namespace Bk3D.ThreeD.Tests;

public class DatumTests
{
    private static void Near(double expected, double actual, double tol = 1e-9) =>
        Assert.True(Math.Abs(expected - actual) <= tol, $"expected {expected}, got {actual}");

    private static void Near(Vec3 expected, Vec3 actual, double tol = 1e-9) =>
        Assert.True(Vec.Dist(expected, actual) <= tol, $"expected {expected}, got {actual}");

    [Fact]
    public void ThreePointsBuildsANormalAndRejectsCollinearInputs()
    {
        Assert.True(DatumGeometry.TryThreePoints(new Vec3(1, 0, 0), new Vec3(1, 1, 0), new Vec3(1, 0, 1), out var origin, out var normal));
        Near(new Vec3(1, 0, 0), origin);
        Near(new Vec3(1, 0, 0), normal);
        Assert.True(normal.X > 0.99);

        Assert.False(DatumGeometry.TryThreePoints(new Vec3(0, 0, 0), new Vec3(1, 1, 1), new Vec3(2, 2, 2), out _, out _));
        Assert.False(DatumGeometry.TryThreePoints(new Vec3(0, 0, 0), new Vec3(0, 0, 0), new Vec3(1, 0, 0), out _, out _));
        Assert.False(DatumGeometry.TryThreePoints(new Vec3(double.NaN, 0, 0), new Vec3(1, 0, 0), new Vec3(0, 1, 0), out _, out _));
    }

    [Fact]
    public void AxisAngleAndAxisPointPlanesContainTheAxis()
    {
        var axisPoint = new Vec3(1, 2, 3);
        var axisDir = new Vec3(2, 0, 0);
        var refNormal = new Vec3(0, 0, -3);
        Assert.True(DatumGeometry.TryAxisAngle(axisPoint, axisDir, refNormal, 45, out var normal));
        Near(0, Vec.Dot(normal, Vec.Normalize(axisDir)));
        Near(Math.Sqrt(0.5), Math.Abs(Vec.Dot(normal, Vec.Normalize(refNormal))), 1e-9);
        Assert.True(DatumGeometry.TryAxisAngle(axisPoint, axisDir, refNormal, 0, out var samePlane));
        Near(1, Math.Abs(samePlane.Z));
        Assert.False(DatumGeometry.TryAxisAngle(axisPoint, new Vec3(0, 0, 1), new Vec3(0, 0, 1), 30, out _));
        Assert.True(DatumGeometry.TryAxisAngle(axisPoint, new Vec3(0, 0, 1), new Vec3(0, 0, 1), 90, out var vertical));
        Near(0, Vec.Dot(vertical, new Vec3(0, 0, 1)));
        var tiltedRef = Vec.Normalize(new Vec3(1, 0, 1));
        Assert.False(DatumGeometry.TryAxisAngle(axisPoint, new Vec3(1, 0, 0), tiltedRef, 30, out _));
        Assert.True(DatumGeometry.TryAxisAngle(axisPoint, new Vec3(1, 0, 0), tiltedRef, 60, out var angled));
        Near(0, Vec.Dot(angled, new Vec3(1, 0, 0)));
        Near(Math.Cos(Math.PI / 3), Vec.Dot(angled, tiltedRef), 1e-9);
        Assert.False(DatumGeometry.TryAxisAngle(axisPoint, Vec3.Zero, refNormal, 45, out _));

        Assert.True(DatumGeometry.TryAxisPoint(axisPoint, axisDir, new Vec3(5, 5, 3), out var throughPoint));
        Near(0, Vec.Dot(throughPoint, new Vec3(0, 1, 0)));
        Near(0, Vec.Dot(throughPoint, new Vec3(1, 0, 0)));
        Near(1, Math.Abs(throughPoint.Z));
        Assert.False(DatumGeometry.TryAxisPoint(axisPoint, axisDir, new Vec3(9, 2, 3), out _));
    }

    [Fact]
    public void CanonicalAxisDirIsUnitAndStable()
    {
        Near(new Vec3(1, 0, 0), DatumGeometry.CanonicalAxisDir(new Vec3(-3, 0, 0)));
        var d = DatumGeometry.CanonicalAxisDir(new Vec3(0, -2, 0));
        Near(new Vec3(0, 1, 0), d);
        var z = DatumGeometry.CanonicalAxisDir(new Vec3(0, 0, -0.5));
        Near(new Vec3(0, 0, 1), z);
        Near(1, Vec.Len(DatumGeometry.CanonicalAxisDir(new Vec3(0.3, -0.4, 0.5))));
    }

    [Fact]
    public void DefaultSetIsTheThreeOriginPlanesAndAxesAndIsNotDuplicated()
    {
        var missing = DefaultDatums.Missing(null);
        Assert.Equal(3, missing.Count(d => d.Kind == DatumKind.Plane));
        Assert.Equal(3, missing.Count(d => d.Kind == DatumKind.Axis));
        foreach (var d in missing) Near(Vec3.Zero, d.Origin);

        var normals = missing.Where(d => d.Kind == DatumKind.Plane).Select(d => d.Direction!.Value).ToList();
        Assert.Contains(normals, n => Math.Abs(Math.Abs(n.Z) - 1) < 1e-9);   // X-Y
        Assert.Contains(normals, n => Math.Abs(Math.Abs(n.X) - 1) < 1e-9);   // Y-Z
        Assert.Contains(normals, n => Math.Abs(Math.Abs(n.Y) - 1) < 1e-9);   // X-Z
        var axes = missing.Where(d => d.Kind == DatumKind.Axis).Select(d => d.Direction!.Value).ToList();
        Assert.Contains(axes, a => Math.Abs(a.X - 1) < 1e-9);
        Assert.Contains(axes, a => Math.Abs(a.Y - 1) < 1e-9);
        Assert.Contains(axes, a => Math.Abs(a.Z - 1) < 1e-9);

        // Adding the set once and asking again adds nothing.
        var doc = Document.NewDocument("Defaults");
        doc.Datums = new();
        var occupied = new HashSet<string>();
        var added = DefaultDatums.Missing(doc.Datums);
        foreach (var m in added)
        {
            var copy = m.Clone();
            copy.Id = Document.AllocateId(doc, "d", occupied);
            doc.Datums.Add(copy);
        }
        Assert.Empty(DefaultDatums.Missing(doc.Datums));
        Assert.Equal(6, doc.Datums.Count);

        // A plane flipped about the origin, or moved off it, only fills its own slot.
        doc.Datums[0].Direction = new Vec3(0, 0, -3);
        doc.Datums[0].Origin = new Vec3(0, 0, 5);
        var again = DefaultDatums.Missing(doc.Datums);
        Assert.Single(again);
        Assert.Equal(DatumKind.Plane, again[0].Kind);
        Near(new Vec3(0, 0, 1), again[0].Direction!.Value);
        Assert.True(again[0].IsValid);
    }

    [Fact]
    public void DatumsSurviveDocumentRoundTripsAndMalformedEntriesAreDropped()
    {
        var doc = Document.NewDocument("Datums");
        doc.Datums = new List<DatumEntity>
        {
            new() { Id = "d1", Kind = DatumKind.Plane, Origin = new Vec3(1, 2, 3), Direction = new Vec3(0, 0, 1), XDirection = new Vec3(1, 0, 0) },
            new() { Id = "d2", Kind = DatumKind.Axis, Origin = new Vec3(4, 5, 6), Direction = new Vec3(1, 0, 0) },
            new() { Id = "d3", Kind = DatumKind.Point, Origin = new Vec3(7, 8, 9) },
        };

        foreach (var back in new[]
        {
            Document.ParsePart(Document.SerializePart(doc)),
            Document.ParseDocument(Document.SerializeDocument(doc)),
            Document.ParsePart(Document.SerializePart(Document.WithUsedBlobs(doc))),
        })
        {
            Assert.Equal(3, back.Datums!.Count);
            Assert.Equal("d1", back.Datums[0].Id);
            Near(new Vec3(1, 2, 3), back.Datums[0].Origin);
            Near(new Vec3(0, 0, 1), back.Datums[0].Direction!.Value);
            Near(new Vec3(1, 0, 0), back.Datums[0].XDirection!.Value);
            Assert.Equal("d2", back.Datums[1].Id);
            Near(new Vec3(1, 0, 0), back.Datums[1].Direction!.Value);
            Assert.Null(back.Datums[1].XDirection);
            Assert.Equal("d3", back.Datums[2].Id);
            Near(new Vec3(7, 8, 9), back.Datums[2].Origin);
            Assert.Null(back.Datums[2].Direction);
        }

        var obj = (JsonObject)JsonNode.Parse(Document.SerializeDocument(Document.NewDocument("Mixed")))!;
        obj["datums"] = JsonNode.Parse("""
            [
              {"id":"d4","kind":"plane","origin":[1,2,3],"direction":[0,0,2],"xDirection":[3,0,0]},
              {"id":"d4","kind":"point","origin":[5,6,7],"direction":[1,0,0]},
              {"id":"d2","kind":"axis","origin":[0,0,0],"direction":[0,1,0]},
              {"id":"","kind":"plane","origin":[0,0,0],"direction":[0,0,1]},
              {"kind":"plane","origin":[0,0,0],"direction":[0,0,1]},
              {"id":"bad1","kind":"cone","origin":[0,0,0],"direction":[0,0,1]},
              {"id":"bad2","kind":"plane","origin":[0,0,0]},
              {"id":"bad3","kind":"axis","origin":[0,0,0],"direction":[0,0,0]},
              {"id":"bad4","kind":"point","origin":[0,0]},
              {"id":"bad5","kind":"point","origin":[0,0,"x"]},
              "junk"
            ]
            """)!;
        var parsed = Document.ParseDocument(obj.ToJsonString());
        Assert.NotNull(parsed.Datums);
        Assert.Equal(5, parsed.Datums!.Count);
        var ids = parsed.Datums.Select(d => d.Id).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.Equal("d4", parsed.Datums[0].Id);
        Near(new Vec3(0, 0, 1), parsed.Datums[0].Direction!.Value);
        Near(new Vec3(1, 0, 0), parsed.Datums[0].XDirection!.Value);
        Assert.Equal(DatumKind.Point, parsed.Datums[1].Kind);
        Assert.Null(parsed.Datums[1].Direction);
        Assert.Equal("d2", parsed.Datums[2].Id);
        Assert.Equal(DatumKind.Plane, parsed.Datums[3].Kind);
        Assert.Equal(DatumKind.Plane, parsed.Datums[4].Kind);
        Assert.True(parsed.NextId >= 5);
    }

    [Fact]
    public void StoreUndoRedoKeepsDatumsAndTransformMovesThem()
    {
        var store = new DocStore(Document.NewDocument("Store"));
        var reasons = new List<string>();
        store.On(reasons.Add);
        store.Change("Create Datum Plane", d =>
        {
            d.Datums ??= new();
            d.Datums.Add(new DatumEntity { Id = "d1", Kind = DatumKind.Plane, Origin = new Vec3(1, 0, 0), Direction = new Vec3(0, 0, 1), XDirection = new Vec3(1, 0, 0) });
        }, reason: "datum");
        Assert.Contains("datum", reasons);
        Assert.Single(store.Doc.Datums!);

        store.Undo();
        Assert.True(store.Doc.Datums is null || store.Doc.Datums.Count == 0);
        store.Redo();
        var datum = Assert.Single(store.Doc.Datums!);
        Assert.Equal("d1", datum.Id);

        var doc = Document.NewDocument("Transform");
        doc.Features.Add(new ImportFeature { Id = "i1", Name = "i1", Format = "step", Blob = "b", FileName = "x.step" });
        doc.Datums = new();
        var axis = new DatumEntity { Id = "d2", Kind = DatumKind.Axis, Origin = new Vec3(1, 2, 0), Direction = new Vec3(1, 0, 0) };
        var plane = new DatumEntity { Id = "d3", Kind = DatumKind.Plane, Origin = new Vec3(1, 0, 0), Direction = new Vec3(0, 0, 1), XDirection = new Vec3(1, 0, 0) };
        doc.Datums.Add(axis);
        doc.Datums.Add(plane);

        var delta = new Vec3(3, -1, 2);
        PartTransform.TranslatePart(doc, delta);
        Near(new Vec3(4, 1, 2), axis.Origin);
        Near(new Vec3(4, -1, 2), plane.Origin);

        var q = PartTransform.RotationAboutZ(90);
        PartTransform.RotatePart(doc, q, Vec3.Zero);
        Near(new Vec3(-1, 4, 2), axis.Origin, 1e-9);
        Near(new Vec3(0, 1, 0), axis.Direction!.Value);
        Near(new Vec3(1, 4, 2), plane.Origin, 1e-9);
        Near(new Vec3(0, 0, 1), plane.Direction!.Value);
        Near(new Vec3(0, 1, 0), plane.XDirection!.Value);

        Assert.True(PartTransform.ScalePart(doc, 2));
        Near(new Vec3(-2, 8, 4), axis.Origin);
        Near(new Vec3(2, 8, 4), plane.Origin);
        Near(new Vec3(0, 1, 0), axis.Direction!.Value);
        Near(new Vec3(0, 0, 1), plane.Direction!.Value);
    }

    [Fact]
    public void DatumSelectionItemsCompareAndSurviveRebuild()
    {
        var p = new Vec3(1, 2, 3);
        var a = SelItem.DatumPlane("d1", p);
        var b = SelItem.DatumPlane("d1", new Vec3(9, 9, 9));
        var c = SelItem.DatumPlane("d2", p);
        Assert.True(SelItem.SameItem(a, b));
        Assert.False(SelItem.SameItem(a, c));
        Assert.False(SelItem.SameItem(a, SelItem.DatumAxis("d1", p)));
        Assert.True(SelItem.IsDatumKind(a.Kind));
        Assert.False(SelItem.IsSectionKind(a.Kind));
        Assert.Same(a, SelItem.RemapItem(a, new List<FaceInfo>(), new List<EdgeInfo>()));

        var s = new Selection();
        s.Set(new List<SelItem> { a, SelItem.DatumAxis("d2", p), SelItem.DatumPoint("d3", p) });
        s.Revalidate(new List<FaceInfo>(), new List<EdgeInfo>());
        Assert.Equal(3, s.Items.Count);
        Assert.True(s.Has(SelItem.DatumPoint("d3", p)));
    }
}
