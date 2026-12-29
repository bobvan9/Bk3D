using Bk3D.ThreeD.Kernel;
using Bk3D.ThreeD.Render;

namespace Bk3D.ThreeD.Tests;

public class SectionPlacementTests
{
    private static void Near(double expected, double actual, double tol = 1e-9) =>
        Assert.True(Math.Abs(expected - actual) <= tol, $"expected {expected}, got {actual}");

    private static void Near(Vec3 expected, Vec3 actual, double tol = 1e-9) =>
        Assert.True(Vec.Dist(expected, actual) <= tol, $"expected {expected}, got {actual}");

    [Fact]
    public void FacePlaneKeepsTheExactOrientationAndPositionAndCanFlip()
    {
        var origin = new Vec3(1, 2, 3);
        var normal = new Vec3(2, 0, 2);
        Assert.True(SectionPlacement.TryFace(origin, normal, false, out var plane));
        var unit = Vec.Normalize(normal);
        Near(unit, plane.Normal);
        Near(1, Vec.Len(plane.Normal));
        Near(Vec.Dot(unit, origin), plane.Offset);
        Near(plane.Offset, Vec.Dot(plane.Normal, origin));

        Assert.True(SectionPlacement.TryFace(origin, normal, true, out var flipped));
        Near(-unit, flipped.Normal);
        Near(-Vec.Dot(unit, origin), flipped.Offset);

        Assert.False(SectionPlacement.TryFace(new Vec3(double.NaN, 0, 0), normal, false, out _));
        Assert.False(SectionPlacement.TryFace(origin, Vec3.Zero, false, out _));
    }

    [Fact]
    public void OffsetPlaneStaysOnItsBaseAxisAndCarriesFlip()
    {
        Assert.True(SectionPlacement.TryFromOffset(new Vec3(0, 0, 1), 2.5, false, out var plane));
        Near(new Vec3(0, 0, 1), plane.Normal);
        Near(2.5, plane.Offset);
        Assert.True(SectionPlacement.TryFromOffset(new Vec3(0, 0, 1), 2.5, true, out var flipped));
        Near(new Vec3(0, 0, -1), flipped.Normal);
        Near(-2.5, flipped.Offset);
        Assert.False(SectionPlacement.TryFromOffset(new Vec3(0, 0, 1), double.NaN, false, out _));
        Assert.False(SectionPlacement.TryFromOffset(Vec3.Zero, 1, false, out _));
    }

    [Fact]
    public void ParallelThroughPointKeepsBaseNormal()
    {
        var p = new Vec3(5, -3, 9);
        Assert.True(SectionPlacement.TryParallelThroughPoint(p, new Vec3(0, 1, 0), false, out var plane));
        Near(new Vec3(0, 1, 0), plane.Normal);
        Near(-3, plane.Offset);
        Near(0, Vec.Dot(plane.Normal, p - plane.Normal * plane.Offset));

        Assert.True(SectionPlacement.TryParallelThroughPoint(p, new Vec3(0, 1, 0), true, out var flipped));
        Near(new Vec3(0, -1, 0), flipped.Normal);
        Near(3, flipped.Offset);
        Assert.False(SectionPlacement.TryParallelThroughPoint(new Vec3(double.PositiveInfinity, 0, 0), new Vec3(0, 1, 0), false, out _));
    }

    [Fact]
    public void ParallelThroughAxisRejectsAxesCrossingThePlaneNormal()
    {
        var origin = new Vec3(2, 4, 6);
        Assert.True(SectionPlacement.TryParallelThroughAxis(origin, new Vec3(1, 0, 0), new Vec3(0, 0, 1), false, out var plane));
        Near(new Vec3(0, 0, 1), plane.Normal);
        Near(6, plane.Offset);
        Assert.True(SectionPlacement.TryParallelThroughAxis(origin, new Vec3(-3, 0, 0), new Vec3(0, 0, 1), true, out var flipped));
        Near(new Vec3(0, 0, -1), flipped.Normal);
        Near(-6, flipped.Offset);
        Assert.True(SectionPlacement.TryParallelThroughAxis(origin, new Vec3(0, -2, 0), new Vec3(0, 0, 1), false, out var yAxis));
        Near(6, yAxis.Offset);

        Assert.False(SectionPlacement.TryParallelThroughAxis(origin, new Vec3(1, 0, 1), new Vec3(0, 0, 1), false, out _));
        Assert.False(SectionPlacement.TryParallelThroughAxis(origin, new Vec3(0, 0, 1), new Vec3(0, 0, 1), false, out _));
        Assert.False(SectionPlacement.TryParallelThroughAxis(new Vec3(double.NaN, 0, 0), new Vec3(1, 0, 0), new Vec3(0, 0, 1), false, out _));
        Assert.False(SectionPlacement.IsAxisParallel(Vec3.Zero, new Vec3(0, 0, 1)));
        Assert.False(SectionPlacement.IsAxisParallel(new Vec3(1, 0, 0), Vec3.Zero));
    }
}
