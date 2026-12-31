// The GPU end of the render seam: which frames the D3D11 mesh pass draws, and how the renderer
// decides whether to use it.
//
// The decision is about availability, not speed: whenever a D3D11 hardware device can be created it
// draws the faces, whatever adapter it is. Only a machine that cannot start D3D11 (or a forced
// software run) stays on the rasteriser. Both backends agree per pixel (GpuShadingTests), so the
// choice only affects speed.
//
// What the GPU takes over is the model's face batches, the edge overlay that sits on them and,
// when the host supplies them, the exact section cut-face triangles: the faces discard in front of
// the plane, the cap pass fills and depth-tests the exact cut face, and the overlay carries its own
// cut outline. What stays on the CPU rasteriser is everything else, depth-testing against the depth
// this pass reads back: the line and point batches, the tool solids, the translucent preview, the
// pick pass. Mesh-only bodies and previews without exact cap triangles fall back to the parity count
// over the mesh, which is why the host hands them over whenever it has section geometry. The line
// styles still fill the body flat instead of shading it, and a feature preview needs the model drawn
// as tint only, neither of which these passes implement yet. The remaining passes then run on one
// thread, since the band pool would be rasterising faces the frame already has.

using System.Numerics;
using Bk3D.Core;
using Bk3D.ThreeD.Kernel;

namespace Bk3D.ThreeD.Render;

public enum BackendMode
{
    /// <summary>Use the GPU whenever a D3D11 hardware device can be created, otherwise the rasteriser.</summary>
    Auto,
    /// <summary>The software rasteriser, always.</summary>
    Cpu,
    /// <summary>D3D11 for the face batches, whatever the adapter.</summary>
    Gpu,
}

public sealed partial class Renderer
{
    /// <summary>Below this raster area a frame is cheap enough that a device and a readback are the
    /// slower option; it also keeps thumbnails and the small render tests off the GPU.</summary>
    private const int GpuMinPixels = 250_000;
    /// <summary>The triangle count under which rasterising the faces is not worth the handoff.</summary>
    private const int GpuMinTris = 8_000;

    private static readonly string GpuEnv = Environment.GetEnvironmentVariable("BK3D_GPU") ?? "";

    /// <summary>Which backend may draw the faces. `BK3D_GPU` = 0 forces the rasteriser, 1 the GPU,
    /// and `warp` the GPU on the operating system's software rasteriser, which is how an A/B is run
    /// on a machine whose adapter is unavailable.</summary>
    public BackendMode Backend { get; set; } = GpuEnv switch
    {
        "0" => BackendMode.Cpu,
        "1" or "warp" => BackendMode.Gpu,
        _ => BackendMode.Auto,
    };

    /// <summary>Which backend drew the faces of the last frame, for a host's status readout.</summary>
    public string ActiveBackend => _facesOnGpu ? "gpu" : "cpu";

    /// <summary>Whether the edge overlay of the last frame was drawn by the GPU pass too, which is what
    /// makes the rasteriser's own overlay block skip.</summary>
    internal bool EdgesOnGpu => _edgesOnGpu;

    /// <summary>Whether the exact section cap of the last frame was drawn by the GPU pass.</summary>
    internal bool CapOnGpu => _capOnGpu;

    /// <summary>Set by the tests, which need a deterministic rasteriser rather than the fastest one.</summary>
    internal GpuTier? GpuTierOverride;

    private GpuDevice? _gpu;
    private GpuMeshPass? _gpuPass;
    private GpuEdgePass? _gpuEdges;
    private GpuCapPass? _gpuCap;
    private GpuGradientPass? _gpuGradient;
    private GpuFace[] _gpuFaces = Array.Empty<GpuFace>();
    /// <summary>The FaceTableVersion and the face count the cached <see cref="_gpuFaces"/> was built
    /// from, and whether this frame rebuilt it.</summary>
    private int _gpuFacesVersion = -1;
    private int _gpuFacesCount = -1;
    private bool _gpuFacesRebuilt = true;
    private Vector4[] _edgeCols = Array.Empty<Vector4>();
    private float[] _edgePulls = Array.Empty<float>();
    private bool _facesOnGpu;
    private bool _edgesOnGpu;
    private bool _capOnGpu;
    /// <summary>
    /// Captured by the face pass: this frame wanted a section cut face and the GPU had none to draw.
    /// The composite reads this rather than the live state, because the exact caps are rebuilt on the
    /// UI thread and may arrive between the face pass and the composite of the same frame; deciding
    /// on the live state sent that frame down the software path, which re-rasterises and re-filters
    /// the whole 2x frame (a quarter of a second at 3244x2122).
    /// </summary>
    private bool _capMissingOnGpu;
    /// <summary>Set when a frame went out without its cap and asked for the one that has it.</summary>
    private bool _capRepairPending;
    private volatile bool _gpuUnavailable;
    private int _gpuThread = -1;
    private bool _gpuAttempted;
    private string? _gpuFailure;
    private MeshData? _faceCountMesh;
    private int _faceCount;

    /// <summary>Draws this frame's faces and edge overlay into the device's raster target and reports
    /// whether it did. The overlay is optional: a frame with no edges, or no edge states to show, leaves
    /// <see cref="_edgesOnGpu"/> false and the rasteriser's own edge block runs, which draws nothing in
    /// exactly the same circumstances. Nothing here comes back to the CPU: that is the composited
    /// frame's whole point, and Renderer.ReadbackGpuFaces is what the overlay passes wait for.</summary>
    private bool TryGpuFaces()
    {
        _facesOnGpu = false;
        _edgesOnGpu = false;
        _capOnGpu = false;
        if (!WantsGpu()) return false;
        var mesh = _modelMesh!;
        if (!EnsureGpu()) return false;

        // Renderer.Pack stores the background as Encode(ToLinear(theme)), and an UNORM target keeps
        // whatever it is handed, so the clear gets that same final byte rather than the theme's. A
        // theme with a viewport gradient fills the same bytes as rows through the gradient pass.
        var clip = ClipVec();
        _gpu!.Resize(_width, _height);
        if (Theme.BackgroundTop is { } top && Theme.BackgroundBottom is { } bottom)
        {
            _gpuGradient!.Fill(_gpu, top, bottom);
        }
        else
        {
            var bg = Srgb.ToLinear(Theme.Background);
            _gpu.Clear(Srgb.Encode(bg[0]) / 255.0, Srgb.Encode(bg[1]) / 255.0, Srgb.Encode(bg[2]) / 255.0);
        }
        _gpuPass!.Render(_gpu, mesh, BuildGpuFaces(mesh), GpuFrame.From(_cam, clip), FaceCount(mesh),
            _gpuFacesRebuilt);
        if (HasSection)
        {
            if (_sectionCaps.Length > 0)
            {
                _gpuCap!.Render(_gpu, _sectionCaps, _cam, Theme);
                _capOnGpu = true;
            }
            else if (_sectionCap is { Length: >= 9 } cap)
            {
                var color = _sections.Length > 0 ? SectionPalette.ColorOf(Theme, _sections[0]) : Theme.CapZ;
                _gpuCap!.Render(_gpu, cap, GpuCapConst.From(_cam, color));
                _capOnGpu = true;
            }
        }
        if (GpuEdgeOverlay(mesh, clip)) _edgesOnGpu = true;
        // A cap is only missing when the plane cuts something: the outline of the cut answers that,
        // and it is cached per plane key, so a plane parked outside the part (or one that only
        // grazes a void) costs the composite nothing. Without this a plane dragged past the part
        // left every following frame on the software path, which re-filters the whole 2x frame.
        _capMissingOnGpu = HasSection && !_capOnGpu && !SectionCapHidden
            && SectionOutline(_modelMesh) is { Length: > 0 };
        _facesOnGpu = true;
        return true;
    }

    /// <summary>
    /// Draws the cap this frame's face pass went without, if the UI thread has built one since, and
    /// reports whether the composite can go ahead. The exact caps arrive between the face and the
    /// composite of the same frame when a drag ends; the cap pass writes the same depth-tested
    /// triangles, so finishing it here keeps that frame on the device instead of re-rasterising.
    /// </summary>
    private bool TryDrawLateCap()
    {
        if (!HasSection || SectionCapHidden || _gpuCap is null || _gpu is null) return true;
        if (_sectionCaps.Length > 0)
        {
            _gpuCap.Render(_gpu, _sectionCaps, _cam, Theme);
            _capOnGpu = true;
        }
        else if (_sectionCap is { Length: >= 9 } cap)
        {
            var color = _sections.Length > 0 ? SectionPalette.ColorOf(Theme, _sections[0]) : Theme.CapZ;
            _gpuCap.Render(_gpu, cap, GpuCapConst.From(_cam, color));
            _capOnGpu = true;
        }
        if (!_capOnGpu) return false;
        _capMissingOnGpu = false;
        return true;
    }

    /// <summary>Brings the device's raster target back as the arrays the software passes read and
    /// write: the colour they blend over and the depth they test against.</summary>
    private void ReadbackGpuFaces()
    {
        _gpu!.Readback(_pixels);
        _gpu.ReadbackDepth(_depth);
    }

    /// <summary>Draws the analytic edge overlay the shaded styles put over the faces, if this frame
    /// has one, and reports whether it did. The rules are Renderer.DrawSoftware's: ShadedEdges shows
    /// every edge that is not hidden, Shaded shows only the selected and hovered ones.</summary>
    private bool GpuEdgeOverlay(MeshData mesh, double[]? clip)
    {
        var segs = mesh.EdgePositions.Length / 6;
        if (segs == 0) return false;
        var onlyStates = DisplayStyle == DisplayStyles.Shaded;
        if (onlyStates && !EdgeStateAny()) return false;
        if (onlyStates == false && !ShowEdges) return false;
        var k = GpuEdgeConst.From(_cam, _width, _height, EdgeWidth * RasterDpr, EdgePull(mesh), clip);
        _gpuEdges!.Render(_gpu!, mesh.EdgePositions, BuildEdgeCols(mesh, segs, onlyStates, 0), segs, k, BuildEdgePulls(mesh, segs));
        // Ghost edges blend in a second draw after the opaque ones, which is DrawSoftware's pass
        // order: the opaque overlay is in the target first and the ghost quads blend over it. They
        // test against the ghost depth, so only edges on the surface that won the blend show.
        if (!onlyStates && GhostEdgeAny())
        {
            _gpuEdges.Render(_gpu!, mesh.EdgePositions, BuildEdgeCols(mesh, segs, onlyStates, 1), segs, k,
                BuildEdgePulls(mesh, segs), ghostDepth: true);
        }
        // Where the section plane cuts the body, drawn like an edge and only for this style, which is
        // the block's own rule in DrawSoftware. Its points lie in the plane, so no discard applies.
        if (onlyStates) return true;
        var cut = SectionOutline(mesh);
        if (cut != null)
        {
            var n = cut.Length / 6;
            _gpuEdges.Render(_gpu!, cut, FillEdgeCols(n, Linear(Theme.Edge, 1f)), n,
                GpuEdgeConst.From(_cam, _width, _height, EdgeWidth * RasterDpr, EdgePull(mesh), null, false));
        }
        return true;
    }

    /// <summary>Reuses the segment colour scratch for a run that is one flat colour, which is what the
    /// section outline is.</summary>
    private Vector4[] FillEdgeCols(int segs, Vector4 col)
    {
        if (_edgeCols.Length < segs) _edgeCols = new Vector4[Math.Max(segs, 64)];
        for (var i = 0; i < segs; i++) _edgeCols[i] = col;
        return _edgeCols;
    }

    /// <summary>The per-segment colour DrawSegs' Frag resolves: the theme's edge colour, a state
    /// override, or nothing but depth. Hidden edges and the segments a pass leaves to the other draw
    /// get a negative alpha so the shader discards them, because the rasteriser skips those before it
    /// writes colour or depth. Pass 0 is the opaque draw (ghost segments left out), pass 1 the ghost
    /// segments alone.</summary>
    private Vector4[] BuildEdgeCols(MeshData mesh, int segs, bool onlyStates, int pass = 0)
    {
        if (_edgeCols.Length < segs) _edgeCols = new Vector4[Math.Max(segs, 64)];
        var ids = mesh.EdgeIds;
        var state = _edgeStateData;
        var baseCol = Linear(Theme.Edge, 1f);
        var ghostCol = Linear(Theme.Edge, (float)DimAlpha);
        var sel = Linear(Theme.Selection, 1f);
        var hover = Linear(Theme.Hover, 1f);
        for (var i = 0; i < segs; i++)
        {
            var id = ids != null && i * 2 < ids.Length ? (int)(ids[i * 2] + 0.5f) : 0;
            var st = id >= 0 && id < state.Length ? state[id] : (byte)0;
            var ghost = (st & STATE_HIDDEN) == 0 && (st & (STATE_SELECTED | STATE_HOVER)) == 0 &&
                (st & STATE_DIMMED) != 0;
            if (pass == 1)
            {
                _edgeCols[i] = ghost ? ghostCol : HiddenEdge;
                continue;
            }
            _edgeCols[i] = (st & STATE_HIDDEN) != 0 ? HiddenEdge
                : (st & STATE_SELECTED) != 0 ? sel
                : (st & STATE_HOVER) != 0 ? hover
                : onlyStates ? DepthOnly
                : ghost ? HiddenEdge
                : baseCol;
        }
        return _edgeCols;
    }

    /// <summary>The per-segment pull DrawSegs resolves from the edge ids, or null when the mesh
    /// carries no per-edge amounts and every segment takes the uniform chord tolerance.</summary>
    private float[]? BuildEdgePulls(MeshData mesh, int segs)
    {
        var pulls = mesh.EdgePull;
        if (pulls.Length == 0) return null;
        if (_edgePulls.Length < segs) _edgePulls = new float[Math.Max(segs, 64)];
        var ids = mesh.EdgeIds;
        var fallback = (float)EdgePull(mesh);
        for (var i = 0; i < segs; i++)
        {
            var pl = fallback;
            if (ids != null && i * 2 < ids.Length)
            {
                var id = (int)(ids[i * 2] + 0.5f);
                if ((uint)id < (uint)pulls.Length) pl = pulls[id];
            }
            _edgePulls[i] = pl;
        }
        return _edgePulls;
    }

    private static readonly Vector4 HiddenEdge = new(0, 0, 0, -1);
    private static readonly Vector4 DepthOnly = new(0, 0, 0, 0);

    private static Vector4 Linear(double[] srgb, float a)
    {
        var l = Srgb.ToLinear(srgb);
        return new Vector4((float)l[0], (float)l[1], (float)l[2], a);
    }

    private bool _partialModel;

    private bool WantsGpu()
    {
        if (Backend == BackendMode.Cpu) return false;
        if (Backend == BackendMode.Auto && _gpuUnavailable) return false;
        return GpuEligible();
    }

    private bool GpuEligible()
    {
        if (Lost || _isWorker || _bandActive) return false;
        if (HasPreviewBody) return false;
        if (DisplayStyle != DisplayStyles.ShadedEdges && DisplayStyle != DisplayStyles.Shaded) return false;
        var m = _modelMesh;
        if (m is null || m.Indices.Length < 3 || m.Positions.Length < 9) return false;
        // The cost floor is a heuristic about whether the handoff is worth it, so it does not apply
        // when the host has asked for the GPU outright.
        if (Backend == BackendMode.Auto &&
            (m.Indices.Length / 3 < GpuMinTris || (long)_width * _height < GpuMinPixels)) return false;
        // An immediate context belongs to the thread that renders with it.
        var thread = Environment.CurrentManagedThreadId;
        if (_gpuThread < 0) _gpuThread = thread;
        return _gpuThread == thread;
    }

    private bool EnsureGpu()
    {
        if (_gpu is not null) return _gpuPass is not null && _gpuEdges is not null && _gpuCap is not null && _gpuGradient is not null;
        _gpuAttempted = true;
        try
        {
            var want = GpuTierOverride ?? (GpuEnv == "warp" ? GpuTier.Warp : GpuTier.Hardware);
            var gpu = GpuDevice.TryCreate(_width, _height, want, out var failure);
            if (gpu is null)
            {
                _gpuFailure = failure ?? "D3D11 device creation failed";
                _gpuUnavailable = true;
                return false;
            }
            _gpuFailure = null;
            _gpu = gpu;
            _gpuPass = new GpuMeshPass(gpu);
            _gpuEdges = new GpuEdgePass(gpu);
            _gpuCap = new GpuCapPass(gpu);
            _gpuGradient = new GpuGradientPass(gpu);
            return true;
        }        catch (Exception err)
        {
            _gpuFailure = err.Message;
            Diagnostics.Report("3D GPU: device initialisation failed; software rasteriser is used", err);
            ReleaseGpu();
            _gpuUnavailable = true;
            return false;
        }
    }

    /// <summary>The face records DrawMesh resolves per triangle: base colour, then the selection or
    /// hover tint. The base alpha is the face's opacity: 0 skips it as hidden, 1 draws it opaque and
    /// an in-between value is a ghost face that the pass blends over what is behind it.
    ///
    /// The table is rebuilt only when one of its inputs changed (a colour, a selection state, the
    /// theme), because the pass uploads it and nine megabytes a frame is a real cost on a tessellated
    /// body. <see cref="_gpuFacesRebuilt"/> says whether this frame has a new table.</summary>
    private GpuFace[] BuildGpuFaces(MeshData mesh)
    {
        var count = FaceCount(mesh);
        if (_gpuFaces.Length < count) _gpuFaces = new GpuFace[Math.Max(count, 16)];
        if (_gpuFacesVersion == FaceTableVersion && _gpuFacesCount == count)
        {
            _gpuFacesRebuilt = false;
            return _gpuFaces;
        }
        _gpuFacesVersion = FaceTableVersion;
        _gpuFacesCount = count;
        _gpuFacesRebuilt = true;
        var model = Srgb.ToLinear(ModelColor ?? Theme.Model);
        var sel = Srgb.ToLinear(Theme.Selection);
        var hover = Srgb.ToLinear(Theme.Hover);
        for (var f = 0; f < count; f++)
        {
            var r = model[0]; var g = model[1]; var b = model[2];
            var key = f * 4;
            if (key + 3 < _faceColorData.Length && _faceColorData[key + 3] > 0)
            {
                r = Srgb.ToLinear(_faceColorData[key]);
                g = Srgb.ToLinear(_faceColorData[key + 1]);
                b = Srgb.ToLinear(_faceColorData[key + 2]);
            }
            var st = f < _faceStateData.Length ? _faceStateData[f] : (byte)0;
            var tint = (st & STATE_SELECTED) != 0
                ? new Vector4((float)sel[0], (float)sel[1], (float)sel[2], 0.62f)
                : (st & STATE_HOVER) != 0
                    ? new Vector4((float)hover[0], (float)hover[1], (float)hover[2], 0.45f)
                    : Vector4.Zero;
            var ghost = (st & STATE_DIMMED) != 0 && tint.W == 0;
            _gpuFaces[f] = new GpuFace
            {
                Base = new Vector4((float)r, (float)g, (float)b,
                    (st & STATE_HIDDEN) != 0 ? 0f : ghost ? (float)DimAlpha : 1f),
                Tint = tint,
            };
        }
        return _gpuFaces;
    }

    private int FaceCount(MeshData mesh)
    {
        if (ReferenceEquals(_faceCountMesh, mesh)) return _faceCount;
        var c = 1;
        foreach (var vf in mesh.VertexFace) if (vf + 1 > c) c = (int)(vf + 1);
        _faceCountMesh = mesh;
        _faceCount = c;
        return c;
    }

    // ---- the device ----

    /// <summary>Whether this frame's overlay batches can be reproduced by GpuOverlayBatches. Width,
    /// bias, dash, the section clip and the depth test all have an argument on the overlay passes, and
    /// the triangle batches blend in linear light on the device, so the only clause left is the tool
    /// solids, which are drawn with a face polygon offset the passes do not carry.</summary>
    private bool OverlaysStayOnGpu() => _solids.Count == 0;

    private GpuEdgePass? _gpuLines;
    private GpuPointPass? _gpuPoints;
    private GpuTriPass? _gpuTris;
    private Vector4[] _lineCols = Array.Empty<Vector4>();
    private Vector4[] _ptCols = Array.Empty<Vector4>();
    private Vector4[] _triCols = Array.Empty<Vector4>();

    /// <summary>
    /// Draws this frame's overlay batches with the device's overlay passes, into the supersampled
    /// target the face and edge passes left, so a frame carrying annotations is resolved on the GPU
    /// instead of read back at raster size. The order is DrawSoftware's exactly: the depth-tested line
    /// and point batches, then the translucent triangles in both depth modes, then the always-on-top
    /// lines and points. The rules are DrawLineBatch, DrawPointBatch and DrawTriBatch: a line batch
    /// takes its own width, bias and dash with no pull, a point batch its own size and style with the
    /// flat 1e-4 depth push, a triangle batch its vertex colours with no depth write.
    /// </summary>
    private void GpuOverlayBatches(double[]? clip)
    {
        var gpu = _gpu!;
        if (_lines.Count != 0)
            foreach (var b in Ordered(_lines, "test")) DrawLineBatchOnGpu(gpu, b, clip, true);
        if (_points.Count != 0)
            foreach (var b in Ordered(_points, "test")) DrawPointBatchOnGpu(gpu, b, clip, true);
        if (_tris.Count != 0)
        {
            foreach (var b in Ordered(_tris, "test")) DrawTriBatchOnGpu(gpu, b, true);
            foreach (var b in Ordered(_tris, "always")) DrawTriBatchOnGpu(gpu, b, false);
        }
        if (_lines.Count != 0)
            foreach (var b in Ordered(_lines, "always")) DrawLineBatchOnGpu(gpu, b, clip, false);
        if (_points.Count == 0) return;
        foreach (var b in Ordered(_points, "always")) DrawPointBatchOnGpu(gpu, b, clip, false);
    }

    private void DrawTriBatchOnGpu(GpuDevice gpu, TriBatch b, bool depthTest)
    {
        var vertices = b.Positions.Length / 3;
        if (vertices < 3) return;
        _gpuTris ??= new GpuTriPass(gpu);
        _gpuTris.Render(gpu, b.Positions, TriCols(b, vertices), vertices,
            GpuTriConst.From(_cam, _width, _height), depthTest);
    }

    private Vector4[] TriCols(TriBatch b, int vertices)
    {
        if (_triCols.Length < vertices) _triCols = new Vector4[Math.Max(vertices, 64)];
        var c = b.Colors;
        for (var i = 0; i < vertices; i++)
        {
            var o = i * 4;
            _triCols[i] = c != null && o + 3 < c.Length
                ? new Vector4((float)Srgb.ToLinear(c[o]), (float)Srgb.ToLinear(c[o + 1]),
                    (float)Srgb.ToLinear(c[o + 2]), c[o + 3] / 255f)
                : new Vector4(0, 0, 0, 1);
        }
        return _triCols;
    }

    private void DrawLineBatchOnGpu(GpuDevice gpu, LineBatch b, double[]? clip, bool depthTest)
    {
        var segs = b.Positions.Length / 6;
        if (segs == 0) return;
        _gpuLines ??= new GpuEdgePass(gpu);
        var k = GpuEdgeConst.From(_cam, _width, _height, b.Width * RasterDpr, 0,
            b.Clip == false ? null : clip, false, b.Bias ?? 4e-5, (b.Dash ?? 0) * RasterDpr);
        _gpuLines.Render(gpu, b.Positions, LineCols(b, segs), segs, k, depthTest: depthTest);
    }

    private void DrawPointBatchOnGpu(GpuDevice gpu, PointBatch b, double[]? clip, bool depthTest)
    {
        var count = b.Positions.Length / 3;
        if (count == 0) return;
        _gpuPoints ??= new GpuPointPass(gpu);
        _gpuPoints.Render(gpu, b.Positions, b.SizeStyle, PointCols(b, count), count,
            GpuPointConst.From(_cam, _width, _height, RasterDpr, 1e-4, clip), depthTest);
    }

    /// <summary>The per-segment colour Col resolves for a batch: the caller's bytes in linear light,
    /// or the opaque black DrawSegs falls back to when the batch carries none.</summary>
    private Vector4[] LineCols(LineBatch b, int segs)
    {
        if (_lineCols.Length < segs) _lineCols = new Vector4[Math.Max(segs, 64)];
        var c = b.Colors;
        for (var i = 0; i < segs; i++)
        {
            var o = i * 4;
            _lineCols[i] = c != null && o + 3 < c.Length
                ? new Vector4((float)Srgb.ToLinear(c[o]), (float)Srgb.ToLinear(c[o + 1]),
                    (float)Srgb.ToLinear(c[o + 2]), c[o + 3] / 255f)
                : new Vector4(0, 0, 0, 1);
        }
        return _lineCols;
    }

    private Vector4[] PointCols(PointBatch b, int count)
    {
        if (_ptCols.Length < count) _ptCols = new Vector4[Math.Max(count, 64)];
        var c = b.Colors;
        for (var i = 0; i < count; i++)
        {
            var o = i * 4;
            _ptCols[i] = c != null && o + 3 < c.Length
                ? new Vector4((float)Srgb.ToLinear(c[o]), (float)Srgb.ToLinear(c[o + 1]),
                    (float)Srgb.ToLinear(c[o + 2]), c[o + 3] / 255f)
                : new Vector4(0, 0, 0, 1);
        }
        return _ptCols;
    }

    private void ReleaseGpu()
    {
        ReleaseGpuResolve();
        _gpuPass?.Dispose();
        _gpuEdges?.Dispose();
        _gpuCap?.Dispose();
        _gpuGradient?.Dispose();
        _gpuLines?.Dispose();
        _gpuPoints?.Dispose();
        _gpuTris?.Dispose();
        _gpu?.Dispose();
        _gpuPass = null;
        _gpuEdges = null;
        _gpuCap = null;
        _gpuGradient = null;
        _gpuLines = null;
        _gpuPoints = null;
        _gpuTris = null;
        _gpu = null;
        _facesOnGpu = false;
        _edgesOnGpu = false;
        _capOnGpu = false;
        _edgeCols = Array.Empty<Vector4>();
        _edgePulls = Array.Empty<float>();
    }
}
