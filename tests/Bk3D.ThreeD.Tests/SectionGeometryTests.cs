// Section geometry extraction and section PMI measurement targets.

using System.Text;
using Bk3D.ThreeD.Kernel;
using Bk3D.ThreeD.Model;
using Bk3D.ThreeD.Render;
using OCC.Core.BRepPrimAPI;
using OCC.Core.gp;
using Sh = OCC.Core.TopoDS.TopoDS_Shape;

namespace Bk3D.ThreeD.Tests;

public class SectionGeometryTests
{
    private static Sh Box(double x, double y, double z, double dx, double dy, double dz) =>
        new BRepPrimAPI_MakeBox(new gp_Pnt(x, y, z), dx, dy, dz).Shape();

    private static Sh Cylinder(double x, double y, double z, double radius, double height) =>
        new BRepPrimAPI_MakeCylinder(new gp_Ax2(new gp_Pnt(x, y, z), new gp_Dir(0, 0, 1)), radius, height).Shape();

    private static readonly SectionPlane MidZ = new(new Vec3(0, 0, 1), 3);

    [Fact]
    public void BoxSectionHasOneFaceFourEdgesAndFourVertices()
    {
        var box = Box(0, 0, 0, 20, 10, 6);
        var section = SectionModel.Build(box, MidZ);

        Assert.True(section.HasGeometry);
        var face = Assert.Single(section.Faces);
        Assert.Equal(200, face.Area, 4);
        Assert.Equal(20, face.OuterLoop.Max(p => p.X) - face.OuterLoop.Min(p => p.X), 4);
        Assert.Equal(10, face.OuterLoop.Max(p => p.Y) - face.OuterLoop.Min(p => p.Y), 4);
        Assert.Empty(face.Holes);
        Assert.Equal(4, section.Edges.Count);
        Assert.All(section.Edges, e => Assert.Equal("line", e.Type));
        Assert.Equal(4, section.Vertices.Count);
        Assert.NotNull(section.FaceAt(new Vec3(10, 5, 3)));
        Assert.Null(section.FaceAt(new Vec3(30, 5, 3)));
        Assert.True(face.Triangles.Length > 0);
    }

    [Fact]
    public void CylinderSectionHasCircularEdgeAndArea()
    {
        var cylinder = Cylinder(0, 0, 0, 5, 10);
        var section = SectionModel.Build(cylinder, new SectionPlane(new Vec3(0, 0, 1), 5));

        var face = Assert.Single(section.Faces);
        Assert.Equal(Math.PI * 25, face.Area, 2);
        var edge = Assert.Single(section.Edges);
        Assert.Equal("circle", edge.Type);
        Assert.True(edge.Closed);
        Assert.Equal(5, edge.Radius!.Value, 4);
        Assert.NotNull(edge.Center);
        Assert.Equal(5, edge.Center!.Value.Z, 4);
        Assert.Equal("top", edge.Axis is Vec3 axis && Math.Abs(axis.Z) > 0.99 ? "top" : "other");
    }

    [Fact]
    public void PlateWithHoleKeepsTheHoleInTheFaceAndOuterLoopArea()
    {
        var box = Box(0, 0, 0, 20, 20, 4);
        var hole = Cylinder(10, 10, 0, 4, 4);
        var plate = Occ.Cut(box, hole);
        var section = SectionModel.Build(plate, new SectionPlane(new Vec3(0, 0, 1), 2));

        var face = Assert.Single(section.Faces);
        Assert.Equal(400 - Math.PI * 16, face.Area, 2);
        Assert.Single(face.Holes);
        Assert.NotNull(section.FaceAt(new Vec3(2, 2, 2)));
        Assert.Null(section.FaceAt(new Vec3(10, 10, 2)));
        Assert.Contains(section.Edges, e => e.Type == "circle" && e.Radius is double r && Math.Abs(r - 4) < 1e-3);
        Assert.Equal(4, section.Edges.Count(e => e.Type == "line"));
        Assert.Equal(4, section.Vertices.Count);
    }

    [Fact]
    public void ObliqueCylinderSectionIsAnEllipse()
    {
        var cylinder = Cylinder(0, 0, 0, 5, 20);
        var section = SectionModel.Build(cylinder, new SectionPlane(new Vec3(1, 0, 1), 10));

        var face = Assert.Single(section.Faces);
        Assert.Equal(Math.PI * 25 * Math.Sqrt(2), face.Area, 1);
        var edge = Assert.Single(section.Edges);
        Assert.True(edge.Closed);
        Assert.NotEqual("line", edge.Type);
        Assert.Empty(section.Vertices);
    }

    [Fact]
    public void MultiSolidSectionHasOneFacePerSolid()
    {
        var compound = Occ.Compound(new List<Sh>
        {
            Box(0, 0, 0, 10, 10, 6),
            Box(20, 0, 0, 10, 10, 6),
        });
        var section = SectionModel.Build(compound, MidZ);

        Assert.Equal(2, section.Faces.Count);
        Assert.All(section.Faces, f => Assert.Equal(100, f.Area, 3));
        Assert.Equal(8, section.Vertices.Count);
    }

    [Fact]
    public void EmptyAndInvalidInputsGiveNoSectionGeometry()
    {
        var box = Box(0, 0, 0, 10, 10, 10);
        Assert.False(SectionModel.Build(null, MidZ).HasGeometry);
        Assert.False(SectionModel.Build(box, null).HasGeometry);
        Assert.False(SectionModel.Build(box, new SectionPlane(new Vec3(0, 0, 1), 20)).HasGeometry);
        Assert.False(SectionModel.Build(box, new SectionPlane(new Vec3(0, 0, 0), 1)).HasGeometry);
    }

    [Fact]
    public void PlaneKeyIgnoresNormalScaleAndSignNormalization()
    {
        var a = SectionModel.KeyOf(new SectionPlane(new Vec3(0, 0, 2), 6));
        var b = SectionModel.KeyOf(new SectionPlane(new Vec3(0, 0, 1), 3));
        Assert.Equal(a, b);
        Assert.Equal("", SectionModel.KeyOf(null));
        Assert.Equal("", SectionModel.KeyOf(new SectionPlane(new Vec3(0, 0, 0), 3)));
    }

    private static ModelBuilder BoxBuilder(Sh box)
    {
        var doc = Document.NewDocument("Box");
        doc.Features = new() { new ImportFeature { Id = "f1", Name = "f1", Format = "step", Blob = "b", FileName = "box.step" } };
        doc.Blobs["b"] = Encoding.UTF8.GetString(Occ.WriteStepShape(box, "Box"));
        var builder = new ModelBuilder();
        builder.Build(new BuildRequest { Features = doc.Features, Blobs = doc.Blobs, Quality = 0 });
        return builder;
    }

    [Fact]
    public void SectionTargetsMeasureAgainstEachOtherAndTheBody()
    {
        var box = Box(0, 0, 0, 20, 10, 6);
        var builder = BoxBuilder(box);
        var section = SectionModel.Build(box, MidZ);
        var v0 = section.Vertices[0];
        var v1 = section.Vertices.OrderByDescending(v => Vec.Dist(v.P, v0.P)).First();

        var diagonal = builder.MeasureSection(section,
            MeasureTarget.SectionVertex(v0.Index, v0.P),
            MeasureTarget.SectionVertex(v1.Index, v1.P));
        Assert.Equal(Math.Sqrt(20 * 20 + 10 * 10), diagonal.Distance, 4);

        var edge = builder.MeasureSection(section,
            MeasureTarget.SectionEdge(0),
            MeasureTarget.SectionFace(0));
        Assert.Equal(0, edge.Distance, 4);

        var height = builder.MeasureSection(section,
            MeasureTarget.Vertex(new Vec3(10, 5, 10)),
            MeasureTarget.SectionFace(0));
        Assert.Equal(7, height.Distance, 4);

        var bodyFace = builder.MeasureSection(section,
            MeasureTarget.Face(0),
            MeasureTarget.SectionFace(0));
        Assert.True(double.IsFinite(bodyFace.Distance));
    }

    [Fact]
    public void SeparateSectionModelsMeasureAcrossPlanes()
    {
        var box = Box(0, 0, 0, 20, 10, 6);
        var builder = BoxBuilder(box);
        var low = SectionModel.Build(box, new SectionPlane(new Vec3(0, 0, 1), 1));
        var high = SectionModel.Build(box, new SectionPlane(new Vec3(0, 0, 1), 5));
        var side = SectionModel.Build(box, new SectionPlane(new Vec3(1, 0, 0), 4));
        var lowKey = SectionModel.KeyOf(new SectionPlane(new Vec3(0, 0, 1), 1));
        var highKey = SectionModel.KeyOf(new SectionPlane(new Vec3(0, 0, 1), 5));
        var sideKey = SectionModel.KeyOf(new SectionPlane(new Vec3(1, 0, 0), 4));
        Assert.Equal(200, low.Faces[0].Area, 3);
        Assert.Equal(60, side.Faces[0].Area, 3);

        var parallel = builder.MeasureSection(low, high,
            MeasureTarget.SectionFace(0, lowKey),
            MeasureTarget.SectionFace(0, highKey));
        Assert.Equal(4, parallel.Distance, 4);

        var crossing = builder.MeasureSection(low, side,
            MeasureTarget.SectionFace(0, lowKey),
            MeasureTarget.SectionFace(0, sideKey));
        Assert.Equal(0, crossing.Distance, 4);
    }

    [Fact]
    public void SectionTargetWithoutSectionIsRejected()
    {
        var builder = BoxBuilder(Box(0, 0, 0, 10, 10, 6));
        var ex = Assert.Throws<FeatureError>(() => builder.Measure(
            MeasureTarget.SectionFace(0), MeasureTarget.Vertex(new Vec3(0, 0, 0))));
        Assert.Contains("section", ex.Message, StringComparison.OrdinalIgnoreCase);
    }
}
