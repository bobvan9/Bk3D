// Edge overlay depth against oblique faces: the quad follows the face depth slope on each side so
// curved/oblique rims stay solid, while a hidden parallel edge still stays behind a covering face.

using Bk3D.ThreeD.Kernel;
using Bk3D.ThreeD.Render;

namespace Bk3D.ThreeD.Tests;

public class EdgeOverlayDepthTests
{
    private static RenderTheme Theme() => new()
    {
        Background = new[] { 0.92, 0.92, 0.92 },
        Model = new[] { 0.86, 0.86, 0.86 },
        Edge = new[] { 0.08, 0.08, 0.08 },
    };

    private static MeshData DiskRim(int segs, double radius)
    {
        var pos = new List<float> { 0, 0, 0 };
        var nrm = new List<float> { 0, 1, 0 };
        var vf = new List<float> { 0 };
        var idx = new List<uint>();
        var edges = new List<float>();
        var ids = new List<float>();
        var rim = new (double X, double Z)[segs + 1];
        for (var i = 0; i <= segs; i++)
        {
            var a = 2 * Math.PI * i / segs;
            rim[i] = (radius * Math.Cos(a), radius * Math.Sin(a));
        }
        for (var i = 0; i < segs; i++)
        {
            pos.Add((float)rim[i].X); pos.Add(0); pos.Add((float)rim[i].Z);
            nrm.Add(0); nrm.Add(1); nrm.Add(0);
            vf.Add(0);
            idx.Add(0); idx.Add((uint)(1 + i)); idx.Add((uint)(1 + (i + 1) % segs));
            edges.Add((float)rim[i].X); edges.Add(0); edges.Add((float)rim[i].Z);
            edges.Add((float)rim[i + 1].X); edges.Add(0); edges.Add((float)rim[i + 1].Z);
            ids.Add(0); ids.Add(0);
        }
        return new MeshData
        {
            Positions = pos.ToArray(),
            Normals = nrm.ToArray(),
            Indices = idx.ToArray(),
            VertexFace = vf.ToArray(),
            EdgePositions = edges.ToArray(),
            EdgeIds = ids.ToArray(),
            ChordTolerance = 0.03f,
        };
    }

    [Theory]
    [InlineData(BackendMode.Cpu)]
    [InlineData(BackendMode.Gpu)]
    public void ObliqueDiskRimEdgesStayContinuous(BackendMode mode)
    {
        const int W = 800, H = 600, Segs = 120;
        const double R = 60;
        var r = new Renderer(Theme()) { Backend = mode };
        if (mode == BackendMode.Gpu) r.GpuTierOverride = GpuTier.Warp;
        r.Camera.SetState(new CameraState(Vec3.Zero, 300, Camera.Views[ViewNames.Trimetric], true));
        r.Resize(W, H, 1);
        r.DisplayStyle = DisplayStyles.ShadedEdges;
        r.SetModel(DiskRim(Segs, R), 1, 1);
        r.SuperSample = 2;
        r.Draw();
        Assert.Equal(mode == BackendMode.Gpu ? "gpu" : "cpu", r.ActiveBackend);
        if (mode == BackendMode.Gpu) Assert.True(r.EdgesOnGpu, "the overlay stayed on the rasteriser");

        var vp = r.Camera.ViewProj();
        var mins = new List<int>();
        for (var i = 0; i < 360; i++)
        {
            var a = 2 * Math.PI * i / 360;
            var p = Vec.TransformPoint(vp, new Vec3(R * Math.Cos(a), 0, R * Math.Sin(a)));
            var px = (int)Math.Round((p.X + 1) / 2 * r.Width);
            var py = (int)Math.Round((1 - p.Y) / 2 * r.Height);
            var best = 999;
            for (var dy = -2; dy <= 2; dy++)
                for (var dx = -2; dx <= 2; dx++)
                {
                    var x = px + dx; var y = py + dy;
                    if (x < 0 || y < 0 || x >= r.Width || y >= r.Height) continue;
                    var c = r.Pixels[y * r.Width + x];
                    var lum = (int)((((c >> 16) & 255) + ((c >> 8) & 255) + (c & 255)) / 3);
                    if (lum < best) best = lum;
                }
            mins.Add(best);
        }
        var dark = mins.Count(v => v <= 35);
        Assert.True(dark >= 330, $"{mode}: only {dark} of 360 rim samples are fully dark (max {mins.Max()})");
        Assert.True(mins.Max() <= 110, $"{mode}: the rim has a background gap, worst sample {mins.Max()}");
        r.Dispose();
    }

    private static MeshData TiltedPlate(double degrees, double gap, bool hiddenLine)
    {
        var th = degrees * Math.PI / 180;
        var n = new Vec3(Math.Sin(th), 0, Math.Cos(th));
        var t = new Vec3(Math.Cos(th), 0, -Math.Sin(th));
        Vec3 P(double u, double y, double z) => new(t.X * u, y, t.Z * u + z);
        var p0 = P(-300, 15, 0); var p1 = P(300, 15, 0);
        var p2 = P(300, -15, 0); var p3 = P(-300, -15, 0);
        var pos = new[] { p0, p1, p2, p3 }.SelectMany(p => new[] { (float)p.X, (float)p.Y, (float)p.Z }).ToArray();
        var nr = Enumerable.Repeat(new[] { (float)n.X, (float)n.Y, (float)n.Z }, 4).SelectMany(x => x).ToArray();
        var c = P(-280, 14, 0); var d = P(280, 14, 0);
        var edges = new List<float>
        {
            (float)c.X, (float)c.Y, (float)c.Z, (float)d.X, (float)d.Y, (float)d.Z,
        };
        var ids = new List<float> { 1, 1 };
        if (hiddenLine)
        {
            var a = P(-280, 0, -gap); var b = P(280, 0, -gap);
            edges.InsertRange(0, new[]
            {
                (float)a.X, (float)a.Y, (float)a.Z, (float)b.X, (float)b.Y, (float)b.Z,
            });
            ids.InsertRange(0, new[] { 0f, 0f });
        }
        return new MeshData
        {
            Positions = pos,
            Normals = nr,
            Indices = new uint[] { 0, 1, 2, 0, 2, 3 },
            VertexFace = new float[] { 0, 0, 0, 0 },
            EdgePositions = edges.ToArray(),
            EdgeIds = ids.ToArray(),
            Vertices = pos,
            ChordTolerance = 0f,
        };
    }

    [Theory]
    [InlineData(BackendMode.Cpu, 60.0, 1.0)]
    [InlineData(BackendMode.Cpu, 75.0, 1.0)]
    [InlineData(BackendMode.Gpu, 60.0, 1.0)]
    [InlineData(BackendMode.Gpu, 75.0, 1.0)]
    public void HiddenEdgeStaysOccludedByTiltedFace(BackendMode mode, double angle, double gap)
    {
        const int W = 400, H = 300;
        var theme = new RenderTheme
        {
            Background = new[] { 0.92, 0.92, 0.92 },
            Model = new[] { 0.86, 0.5, 0.5 },
            Edge = new[] { 0.08, 0.08, 0.08 },
        };
        uint[] Render(MeshData mesh)
        {
            var r = new Renderer(theme) { Backend = mode };
            if (mode == BackendMode.Gpu) r.GpuTierOverride = GpuTier.Warp;
            r.Camera.SetState(new CameraState(Vec3.Zero, 250, Camera.Views[ViewNames.Front], true));
            r.Resize(W, H, 1);
            r.DisplayStyle = DisplayStyles.ShadedEdges;
            r.SetModel(mesh, 1, 2);
            r.SuperSample = 1;
            r.Draw();
            Assert.Equal(mode == BackendMode.Gpu ? "gpu" : "cpu", r.ActiveBackend);
            var pixels = r.Pixels.ToArray();
            r.Dispose();
            return pixels;
        }

        var withLine = Render(TiltedPlate(angle, gap, true));
        var without = Render(TiltedPlate(angle, gap, false));
        var changed = 0;
        var firstX = -1; var firstY = -1;
        for (var y = 135; y <= 165; y++)
            for (var x = 80; x <= 320; x++)
            {
                var i = y * W + x;
                if (withLine[i] == without[i]) continue;
                changed++;
                if (firstX < 0) { firstX = x; firstY = y; }
            }
        var topEdge = without.Count(p => (((p >> 16) & 255) + ((p >> 8) & 255) + (p & 255)) / 3 <= 35);
        Assert.True(topEdge > 50, $"{mode}: the visible top edge was not drawn ({topEdge} dark pixels)");
        var at = firstX < 0 ? "" : $" first at {firstX},{firstY}";
        Assert.True(changed == 0, $"{mode} ang={angle} gap={gap}: {changed} pixels differ{at}");
    }
}
