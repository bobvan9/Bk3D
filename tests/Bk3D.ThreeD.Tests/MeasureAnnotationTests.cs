using System.Text.Json.Nodes;
using Bk3D.ThreeD.Model;

namespace Bk3D.ThreeD.Tests;

public class MeasureAnnotationTests
{
    private static void Near(double expected, double actual, double tol = 1e-9) =>
        Assert.True(Math.Abs(expected - actual) <= tol, $"expected {expected}, got {actual}");

    private static void Near(Vec3 expected, Vec3 actual, double tol = 1e-9) =>
        Assert.True(Vec.Dist(expected, actual) <= tol, $"expected {expected}, got {actual}");

    private static MeasureAnnotation Distance(double value, Vec3 a, Vec3 b) =>
        new() { Kind = MeasureAnnotationKind.Distance, Value = value, A = a, B = b };

    private static MeasureAnnotation Angle(double value, Vec3 anchor) =>
        new() { Kind = MeasureAnnotationKind.Angle, Value = value, A = anchor, B = anchor };

    [Fact]
    public void AnnotationsSurvivePartTextAndWithUsedBlobs()
    {
        var doc = Document.NewDocument("Marked");
        doc.Features.Add(new ImportFeature { Id = "i1", Name = "i1", Format = "step", Blob = "b1", FileName = "x.step" });
        doc.Blobs["b1"] = "used blob";
        doc.Blobs["gone"] = "unused blob";
        doc.MeasureAnnotations = new()
        {
            Distance(10.5, new Vec3(1, 2, 3), new Vec3(4, 5, 6)),
            new MeasureAnnotation { Kind = MeasureAnnotationKind.Radius, Value = 2.5, A = new Vec3(10, 0, 0), B = new Vec3(12.5, 0, 0) },
            new MeasureAnnotation { Kind = MeasureAnnotationKind.Diameter, Value = 5, A = new Vec3(10, 2.5, 0), B = new Vec3(10, -2.5, 0) },
            Angle(45, new Vec3(0, 5, 0)),
        };

        var trimmed = Document.WithUsedBlobs(doc);
        Assert.NotSame(doc, trimmed);
        Assert.Equal(new[] { "b1" }, trimmed.Blobs.Keys.ToArray());
        var copied = Assert.IsType<List<MeasureAnnotation>>(trimmed.MeasureAnnotations);
        Assert.NotSame(doc.MeasureAnnotations, copied);
        Assert.NotSame(doc.MeasureAnnotations![0], copied[0]);
        copied[0].Value = 99;
        Assert.Equal(10.5, doc.MeasureAnnotations[0].Value);

        foreach (var back in new[]
        {
            Document.ParsePart(Document.SerializePart(doc)),
            Document.ParseDocument(Document.SerializeDocument(doc)),
        })
        {
            Assert.Equal(4, back.MeasureAnnotations!.Count);
            Assert.Equal(MeasureAnnotationKind.Distance, back.MeasureAnnotations[0].Kind);
            Near(10.5, back.MeasureAnnotations[0].Value);
            Near(new Vec3(1, 2, 3), back.MeasureAnnotations[0].A);
            Near(new Vec3(4, 5, 6), back.MeasureAnnotations[0].B);
            Assert.Equal(MeasureAnnotationKind.Radius, back.MeasureAnnotations[1].Kind);
            Near(2.5, back.MeasureAnnotations[1].Value);
            Assert.Equal(MeasureAnnotationKind.Diameter, back.MeasureAnnotations[2].Kind);
            Near(5, back.MeasureAnnotations[2].Value);
            Assert.Equal(MeasureAnnotationKind.Angle, back.MeasureAnnotations[3].Kind);
            Near(45, back.MeasureAnnotations[3].Value);
            Near(new Vec3(0, 5, 0), back.MeasureAnnotations[3].A);
            Near(new Vec3(0, 5, 0), back.MeasureAnnotations[3].B);
        }
    }

    [Fact]
    public void OlderFilesWithoutAnnotationsOpenAndMalformedOnesAreDropped()
    {
        var fresh = Document.ParseDocument(Document.SerializeDocument(Document.NewDocument("Old")));
        Assert.Null(fresh.MeasureAnnotations);

        var doc = Document.NewDocument("Mixed");
        var obj = (JsonObject)JsonNode.Parse(Document.SerializeDocument(doc))!;
        obj["measureAnnotations"] = JsonNode.Parse("""
            [
              {"kind":"distance","value":0,"a":[0,0,0],"b":[1,0,0]},
              {"kind":"angle","value":181,"a":[0,0,0],"b":[0,0,0]},
              {"kind":"bogus","value":2,"a":[0,0,0],"b":[1,0,0]},
              {"kind":"distance","value":2,"a":[0,0],"b":[1,0,0]},
              {"kind":"distance","value":2,"a":[0,0,0],"b":[1,0,"x"]},
              "junk",
              {"kind":"diameter","value":4,"a":[1,2,3],"b":[0,2,3]},
              {"kind":"angle","value":90,"a":[1,1,1],"b":[1,1,1]}
            ]
            """)!;
        var parsed = Document.ParseDocument(obj.ToJsonString());
        Assert.NotNull(parsed.MeasureAnnotations);
        Assert.Equal(2, parsed.MeasureAnnotations!.Count);
        Assert.Equal(MeasureAnnotationKind.Diameter, parsed.MeasureAnnotations[0].Kind);
        Near(4, parsed.MeasureAnnotations[0].Value);
        Near(new Vec3(1, 2, 3), parsed.MeasureAnnotations[0].A);
        Assert.Equal(MeasureAnnotationKind.Angle, parsed.MeasureAnnotations[1].Kind);
        Near(90, parsed.MeasureAnnotations[1].Value);

        obj["measureAnnotations"] = JsonNode.Parse("""[{"kind":"distance","value":-1,"a":[0,0,0],"b":[1,0,0]}]""")!;
        Assert.Null(Document.ParseDocument(obj.ToJsonString()).MeasureAnnotations);
    }

    [Fact]
    public void ValidityChecksFollowMeasurementKind()
    {
        Assert.True(Distance(1, Vec3.Zero, new Vec3(1, 0, 0)).IsValid);
        Assert.False(Distance(0, Vec3.Zero, new Vec3(1, 0, 0)).IsValid);
        Assert.False(Distance(double.NaN, Vec3.Zero, new Vec3(1, 0, 0)).IsValid);
        Assert.False(Distance(1, new Vec3(double.NaN, 0, 0), Vec3.Zero).IsValid);
        Assert.False(new MeasureAnnotation { Kind = "bogus", Value = 1, A = Vec3.Zero, B = Vec3.Zero }.IsValid);
        Assert.True(Angle(0, Vec3.Zero).IsValid);
        Assert.True(Angle(180, Vec3.Zero).IsValid);
        Assert.False(Angle(180.1, Vec3.Zero).IsValid);
        Assert.False(Angle(-1, Vec3.Zero).IsValid);
    }

    [Fact]
    public void StoreAddUndoRedoKeepsAnnotations()
    {
        var store = new DocStore(Document.NewDocument("Store"));
        var reasons = new List<string>();
        store.On(reasons.Add);
        var annotation = Distance(12, new Vec3(0, 0, 0), new Vec3(12, 0, 0));
        store.Change("Add Measurement", doc =>
        {
            doc.MeasureAnnotations ??= new();
            doc.MeasureAnnotations.Add(annotation.Clone());
        }, reason: "annotation");
        Assert.Contains("annotation", reasons);
        Assert.True(store.Dirty);
        Assert.Single(store.Doc.MeasureAnnotations!);

        store.Undo();
        Assert.True(store.Doc.MeasureAnnotations is null || store.Doc.MeasureAnnotations.Count == 0);
        store.Redo();
        var back = Assert.Single(store.Doc.MeasureAnnotations!);
        Assert.Equal(MeasureAnnotationKind.Distance, back.Kind);
        Near(12, back.Value);
        Near(new Vec3(12, 0, 0), back.B);
    }

    [Fact]
    public void TransformsMoveAnchorsAndScaleLengthsOnly()
    {
        var doc = Document.NewDocument("Transform");
        doc.Features.Add(new ImportFeature { Id = "i1", Name = "i1", Format = "step", Blob = "b", FileName = "x.step" });
        var distance = Distance(10, new Vec3(0, 0, 0), new Vec3(10, 0, 0));
        var angle = Angle(60, new Vec3(1, 2, 0));
        doc.MeasureAnnotations = new() { distance, angle };

        var delta = new Vec3(5, -2, 3);
        PartTransform.TranslatePart(doc, delta);
        Near(new Vec3(5, -2, 3), distance.A);
        Near(new Vec3(15, -2, 3), distance.B);
        Near(delta, Assert.IsType<ImportFeature>(doc.Features[0]).Offset!.Value);

        var pivot = new Vec3(2, 0, 0);
        var q = PartTransform.RotationAboutZ(90);
        var expectedDistanceA = pivot + Vec.QRotate(q, distance.A - pivot);
        var expectedDistanceB = pivot + Vec.QRotate(q, distance.B - pivot);
        var expectedAngle = pivot + Vec.QRotate(q, angle.A - pivot);
        PartTransform.RotatePart(doc, q, pivot);
        Near(expectedDistanceA, distance.A);
        Near(expectedDistanceB, distance.B);
        Near(expectedAngle, angle.A);
        Near(expectedAngle, angle.B);
        Near(10, distance.Value);
        Near(60, angle.Value);

        Assert.True(PartTransform.ScalePart(doc, 2));
        Near(expectedDistanceA * 2, distance.A);
        Near(expectedDistanceB * 2, distance.B);
        Near(expectedAngle * 2, angle.A);
        Near(20, distance.Value);
        Near(60, angle.Value);
    }

    [Fact]
    public void DimensionLayoutsRaysAndEnvelopeSurviveRoundTripAndAreSanitized()
    {
        var doc = Document.NewDocument("Layout");
        doc.EnvelopeBox = true;
        var distance = Distance(20, new Vec3(0, 0, 0), new Vec3(20, 0, 0));
        distance.LabelOffset = new Vec2(18, -9);
        var angle = new MeasureAnnotation
        {
            Kind = MeasureAnnotationKind.Angle,
            Value = 90,
            A = new Vec3(1, 2, 3),
            B = new Vec3(1, 2, 3),
            RayA = new Vec3(1, 0, 0),
            RayB = new Vec3(0, 1, 0),
            LabelOffset = new Vec2(-12, 6),
        };
        doc.MeasureAnnotations = new() { distance, angle };

        foreach (var back in new[]
        {
            Document.ParsePart(Document.SerializePart(doc)),
            Document.ParseDocument(Document.SerializeDocument(doc)),
        })
        {
            Assert.True(back.EnvelopeBox);
            var annotations = back.MeasureAnnotations!;
            Assert.Equal(2, annotations.Count);
            Assert.Equal(new Vec2(18, -9), annotations[0].LabelOffset!.Value);
            Assert.Null(annotations[0].RayA);
            Assert.Null(annotations[0].RayB);
            Assert.Equal(new Vec2(-12, 6), annotations[1].LabelOffset!.Value);
            Near(new Vec3(1, 0, 0), annotations[1].RayA!.Value);
            Near(new Vec3(0, 1, 0), annotations[1].RayB!.Value);
        }

        var raw = Document.NewDocument("Raw");
        var obj = (JsonObject)JsonNode.Parse(Document.SerializeDocument(raw))!;
        obj["envelopeBox"] = true;
        obj["measureAnnotations"] = JsonNode.Parse("""
            [
              {"kind":"distance","value":10,"a":[0,0,0],"b":[10,0,0],"labelOffset":[30,40]},
              {"kind":"distance","value":12,"a":[0,0,0],"b":[12,0,0],"labelOffset":[0,0]},
              {"kind":"distance","value":14,"a":[0,0,0],"b":[14,0,0],"labelOffset":["x",2]},
              {"kind":"angle","value":90,"a":[0,0,0],"b":[0,0,0],"rayA":[2,0,0],"rayB":[0,0,4]},
              {"kind":"angle","value":45,"a":[0,0,0],"b":[0,0,0],"rayA":[1,0,0],"rayB":[0,0,0]}
            ]
            """)!;
        var parsed = Document.ParseDocument(obj.ToJsonString());
        Assert.True(parsed.EnvelopeBox);
        var list = parsed.MeasureAnnotations!;
        Assert.Equal(5, list.Count);
        Assert.Equal(new Vec2(30, 40), list[0].LabelOffset!.Value);
        Assert.Null(list[1].LabelOffset);
        Assert.Null(list[2].LabelOffset);
        Near(new Vec3(1, 0, 0), list[3].RayA!.Value);
        Near(new Vec3(0, 0, 1), list[3].RayB!.Value);
        Assert.Null(list[4].RayA);
        Assert.Null(list[4].RayB);

        obj["envelopeBox"] = "yes";
        Assert.False(Document.ParseDocument(obj.ToJsonString()).EnvelopeBox);
    }

    [Fact]
    public void LayoutFieldsCloneIndependentlyAndEnvelopeSurvivesWithUsedBlobs()
    {
        var doc = Document.NewDocument("Clone");
        doc.Features.Add(new ImportFeature { Id = "i1", Name = "i1", Format = "step", Blob = "b1", FileName = "x.step" });
        doc.Blobs["b1"] = "used blob";
        doc.Blobs["gone"] = "unused blob";
        doc.EnvelopeBox = true;
        var source = new MeasureAnnotation
        {
            Kind = MeasureAnnotationKind.Angle,
            Value = 90,
            A = new Vec3(1, 2, 0),
            B = new Vec3(1, 2, 0),
            LabelOffset = new Vec2(5, -2),
            RayA = new Vec3(1, 0, 0),
            RayB = new Vec3(0, 1, 0),
        };
        doc.MeasureAnnotations = new() { source };

        var trimmed = Document.WithUsedBlobs(doc);
        Assert.NotSame(doc, trimmed);
        Assert.True(trimmed.EnvelopeBox);
        var copy = Assert.Single(trimmed.MeasureAnnotations!);
        Assert.NotSame(source, copy);
        Assert.Equal(new Vec2(5, -2), copy.LabelOffset!.Value);
        Near(new Vec3(1, 0, 0), copy.RayA!.Value);
        Near(new Vec3(0, 1, 0), copy.RayB!.Value);
        copy.LabelOffset = new Vec2(99, 99);
        copy.RayA = new Vec3(0, 0, 1);
        Assert.Equal(new Vec2(5, -2), source.LabelOffset!.Value);
        Near(new Vec3(1, 0, 0), source.RayA!.Value);
        var clone = source.Clone();
        Assert.Equal(source.LabelOffset, clone.LabelOffset);
        Near(source.RayA!.Value, clone.RayA!.Value);
        Near(source.RayB!.Value, clone.RayB!.Value);
    }

    [Fact]
    public void TransformsRotateRaysAndKeepLabelOffsets()
    {
        var doc = Document.NewDocument("TransformLayout");
        doc.Features.Add(new ImportFeature { Id = "i1", Name = "i1", Format = "step", Blob = "b", FileName = "x.step" });
        doc.EnvelopeBox = true;
        var distance = Distance(10, new Vec3(0, 0, 0), new Vec3(10, 0, 0));
        distance.LabelOffset = new Vec2(-4, 6);
        var angle = new MeasureAnnotation
        {
            Kind = MeasureAnnotationKind.Angle,
            Value = 90,
            A = new Vec3(1, 2, 0),
            B = new Vec3(1, 2, 0),
            RayA = new Vec3(1, 0, 0),
            RayB = new Vec3(0, 1, 0),
            LabelOffset = new Vec2(12, -7),
        };
        doc.MeasureAnnotations = new() { distance, angle };

        var pivot = new Vec3(2, 0, 0);
        var q = PartTransform.RotationAboutZ(90);
        PartTransform.RotatePart(doc, q, pivot);
        Near(Vec.QRotate(q, new Vec3(1, 0, 0)), angle.RayA!.Value);
        Near(Vec.QRotate(q, new Vec3(0, 1, 0)), angle.RayB!.Value);
        Near(1, Vec.Len(angle.RayA!.Value));
        Near(1, Vec.Len(angle.RayB!.Value));
        Assert.Equal(new Vec2(12, -7), angle.LabelOffset!.Value);
        Assert.Equal(new Vec2(-4, 6), distance.LabelOffset!.Value);

        PartTransform.TranslatePart(doc, new Vec3(5, 5, 5));
        Near(new Vec3(5, 4, 5), angle.A);
        Near(Vec.QRotate(q, new Vec3(1, 0, 0)), angle.RayA!.Value);
        Assert.Equal(new Vec2(12, -7), angle.LabelOffset!.Value);

        Assert.True(PartTransform.ScalePart(doc, 2));
        Near(new Vec3(10, 8, 10), angle.A);
        Near(new Vec3(14, 26, 10), distance.B);
        Near(Vec.QRotate(q, new Vec3(1, 0, 0)), angle.RayA!.Value);
        Assert.Equal(new Vec2(12, -7), angle.LabelOffset!.Value);
        Assert.Equal(new Vec2(-4, 6), distance.LabelOffset!.Value);
        Assert.True(doc.EnvelopeBox);
    }

    [Fact]
    public void LayoutOffsetChangeIsUndoable()
    {
        var store = new DocStore(Document.NewDocument("Move"));
        store.Change("Add Measurement", doc =>
        {
            doc.MeasureAnnotations = new() { Distance(12, Vec3.Zero, new Vec3(12, 0, 0)) };
        }, reason: "annotation");
        store.Change("Move Dimension", doc =>
        {
            doc.MeasureAnnotations![0].LabelOffset = new Vec2(20, -6);
        }, reason: "annotation");
        Assert.Equal(new Vec2(20, -6), store.Doc.MeasureAnnotations![0].LabelOffset!.Value);
        store.Undo();
        Assert.Null(store.Doc.MeasureAnnotations![0].LabelOffset);
        store.Redo();
        Assert.Equal(new Vec2(20, -6), store.Doc.MeasureAnnotations![0].LabelOffset!.Value);
    }

    [Fact]
    public void SectionFlagSurvivesRoundTripAndOnlySectionDimensionsGo()
    {
        var doc = Document.NewDocument("Section");
        var onCut = Distance(10, Vec3.Zero, new Vec3(10, 0, 0));
        onCut.OnSection = true;
        var onSolid = Distance(20, Vec3.Zero, new Vec3(20, 0, 0));
        doc.MeasureAnnotations = new() { onCut, onSolid };

        foreach (var back in new[]
        {
            Document.ParsePart(Document.SerializePart(doc)),
            Document.ParseDocument(Document.SerializeDocument(doc)),
        })
        {
            Assert.True(back.MeasureAnnotations![0].OnSection);
            Assert.False(back.MeasureAnnotations[1].OnSection);
        }

        var store = new DocStore(doc);
        Assert.Equal(1, MeasureAnnotations.RemoveOnSection(store.Doc.MeasureAnnotations));
        var left = Assert.Single(store.Doc.MeasureAnnotations!);
        Near(20, left.Value);
        Assert.Equal(0, MeasureAnnotations.RemoveOnSection(store.Doc.MeasureAnnotations));
        Assert.Equal(0, MeasureAnnotations.RemoveOnSection(null));
    }

    [Fact]
    public void LabelsFollowDocumentUnitsAndPrecision()
    {
        var doc = Document.NewDocument("Labels");
        doc.Decimals = 2;
        string Label(string kind, double value) =>
            MeasureAnnotation.FormatLabel(new MeasureAnnotation { Kind = kind, Value = value, A = Vec3.Zero, B = new Vec3(1, 0, 0) }, doc);

        Assert.Equal("12.50 mm", Label(MeasureAnnotationKind.Distance, 12.5));
        Assert.Equal("R2.50 mm", Label(MeasureAnnotationKind.Radius, 2.5));
        Assert.Equal("Ø5.00 mm", Label(MeasureAnnotationKind.Diameter, 5));
        Assert.Equal("45.00°", Label(MeasureAnnotationKind.Angle, 45));
        Assert.Equal("0.0500 mm", Label(MeasureAnnotationKind.Distance, 0.05));

        doc.Units = UnitSystem.IPS;
        doc.Decimals = 3;
        Assert.Equal("1.000 in", Label(MeasureAnnotationKind.Distance, 25.4));
        Assert.Equal("45.00°", Label(MeasureAnnotationKind.Angle, 45));
    }
}
