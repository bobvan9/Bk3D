// S4: the tail of a GPU frame stays on the GPU. At supersample 2 the face and edge passes cost about
// a millisecond at 3200x1800, and the two readbacks that follow them - colour and depth, 23 MB each -
// cost nine. Those arrays only exist because the software passes after the faces need them: the cut
// face of a section without GPU cap triangles, the tool solids, the line and point batches, the
// translucent preview. A frame with none of them, which is the plain shaded model this workspace
// shows most of the time, can have its box filter and its over-budget FXAA fallback run as pixel
// shaders and come back once, at output size, so the frame pays for a fifth of the bytes and none
// of the CPU's downsample pass.
//
// The shaders are the rasteriser's own arithmetic moved, so the picture is the one that was approved
// for supersampling and for the FXAA fallback: the same sample positions, the same edge-direction
// estimate and taps. It is not bit-identical: the CPU accumulates integers and rounds a division half
// up, a float sum rounds half to even, so a resolved pixel can differ by one step.
//
// What this costs in bookkeeping is the depth array's freshness. Renderer.Gpu used to guarantee that
// _pixels and _depth held the frame the device drew; when a frame is composited here they hold the
// previous frame's contents, and GpuComposited is how the caller of a draw finds out which happened.

using Bk3D.ThreeD.Kernel;

namespace Bk3D.ThreeD.Render;

public sealed partial class Renderer
{
    private GpuResolvePass? _gpuResolve;

    // Pipelined readback bookkeeping: the frame handed to the device last time, waiting to be
    // collected. One in flight at a time, because a second copy would queue behind the first on the
    // context anyway and only add latency.
    private bool _rbPendingValid;
    private int _rbPendingRing;
    private uint[]? _rbPendingPixels;
    private int _rbPendingSlot;
    // The camera that frame was drawn with: it is published together with the pixels, so overlays
    // projected for that frame line up with it.
    private CameraState? _rbPendingCam;

    /// <summary>Set by a frame that deferred its own publication, so DrawCore leaves the published
    /// frame alone instead of swapping in a slot whose pixels are still on the device.</summary>
    private bool _skipPublish;

    /// <summary>BK3D_PIPE=0 restores the blocking readback, the A/B this needs.</summary>
    private readonly bool _pipeEnv = Environment.GetEnvironmentVariable("BK3D_PIPE") != "0";

    /// <summary>Set by the tests that read the raster arrays a composited frame no longer fills, which
    /// is the contract the software overlay passes depend on.</summary>
    internal bool GpuReadbackForced;

    /// <summary>BK3D_READBACK=1 keeps every frame on the readback path, which is the A/B the bench
    /// needs to compare a composited overlay frame against the software one, and the escape hatch a
    /// picture that looks wrong can be checked with.</summary>
    private readonly bool _readbackEnv = Environment.GetEnvironmentVariable("BK3D_READBACK") == "1";

    /// <summary>Whether the last frame was finished by the device, so its raster arrays are stale.</summary>
    internal bool GpuComposited { get; private set; }

    /// <summary>
    /// Finishes a GPU frame without the rasteriser, and reports whether it did. Every clause that
    /// declines is one of the blocks in DrawSoftware that would have run after the faces: the section's
    /// cap when the GPU did not draw one, the preview body or tool mesh, and the solid and triangle
    /// batches. The edge overlay is not a clause of its own, because GpuEdgeOverlay declines a frame
    /// exactly when DrawSoftware's edge conditions are empty too, and GpuOverlayBatches draws the line
    /// and point batches the way DrawLineBatch and DrawPointBatch would.
    /// </summary>
    private bool TryGpuComposite()
    {
        if (GpuReadbackForced || _readbackEnv || !_facesOnGpu) return false;
        // A cut face the GPU could not draw only blocks the composite when the frame wanted one and
        // the cap is still unavailable: the pass that rebuilt it may have run since, and drawing it
        // here is cheaper than sending the whole 2x frame back through the rasteriser.
        if (_previewMesh != null) return false;
        if (_capMissingOnGpu && !TryDrawLateCap())
        {
            // No cap to draw yet. When the host supplies exact caps the one for this plane is only
            // late, and a frame without it is exactly the preview the drag was showing, so it goes
            // out on the device and the next pump turn, asked for here, carries the cap. When it
            // never has, the parity count is the cap and only the rasteriser can draw it.
            if (!_capEverSupplied) return false;
            _capRepairPending = true;
            RequestRender();
        }
        // The solid, line, point and triangle batches are overlays the passes replace; a frame that
        // carries them no longer has to come back at raster size. GpuOverlayBatches draws them with
        // the same arithmetic DrawSoftware's passes use, in the same order.
        if (!OverlaysStayOnGpu()) return false;
        var gpu = _gpu!;
        var ss = _ss;
        // The device has a filter for each factor the setter can reach: the 2x2 box, the 1.5x box
        // and FXAA for a frame that stayed at 1x. Anything else would average the wrong taps, so it
        // stays with the rasteriser.
        if (ss > 2.0001) return false;
        var profStart = _profPath is not null ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        if (_lines.Count != 0 || _points.Count != 0 || _tris.Count != 0) GpuOverlayBatches(ClipVec());
        if (profStart != 0)
            _profOverlayTicks = System.Diagnostics.Stopwatch.GetTimestamp() - profStart;
        var profAfterOverlay = _profPath is not null ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        if (ss <= 1.0001 && !WantsGpuFxaa())
        {
            // Nothing to filter and nothing to smooth: the raster target is the frame, so this is the
            // one readback and the depth stays where it is.
            // The pipeline costs a frame of latency, so only a gesture takes it: while the pointer is
            // dragging, frames arrive back to back and the next one collects this one. A frame asked
            // for on its own (the first at a size, the one that ends a gesture, an export, a test)
            // publishes immediately, because nothing would follow to collect it.
            if (_pump is null || !_pipeEnv || !_interactive
                || Volatile.Read(ref _pubW) != _outW || Volatile.Read(ref _pubH) != _outH)
            {
                gpu.Readback(_outPixels);
                _rbPendingValid = false;
                GpuComposited = true;
                if (profAfterOverlay != 0)
                    _profReadbackTicks = System.Diagnostics.Stopwatch.GetTimestamp() - profAfterOverlay;
                return true;
            }
            // Pipelined: the frame handed over here is collected by the next frame, so neither pays
            // the wait the blocking readback pays. A frame not yet finished leaves the picture as it
            // was rather than stalling the drag.
            if (_rbPendingValid && (_rbPendingPixels is null || _rbPendingPixels.Length < gpu.Width * gpu.Height))
                _rbPendingValid = false;   // the target was resized under it; the frame is lost
            if (_rbPendingValid)
            {
                if (!gpu.TryReadbackPipelined(_rbPendingRing, _rbPendingPixels))
                {
                    _skipPublish = true;
                    GpuComposited = true;
                    return true;
                }
                _rbPendingValid = false;
                PublishSlot(_rbPendingSlot, _rbPendingCam);
            }
            _rbPendingRing = gpu.BeginReadbackPipelined();
            _rbPendingPixels = _outPixels;
            _rbPendingSlot = _next;
            _rbPendingCam = Camera.State();
            _rbPendingValid = true;
            _skipPublish = true;
            GpuComposited = true;
            if (profAfterOverlay != 0)
                _profReadbackTicks = System.Diagnostics.Stopwatch.GetTimestamp() - profAfterOverlay;
            return true;
        }
        // The resolve path below reads back what this frame drew, so nothing may still be in flight.
        _rbPendingValid = false;
        _gpuResolve ??= new GpuResolvePass(gpu);
        gpu.ResizeResolve(_outW, _outH);
        if (ss >= 1.9999)
        {
            _gpuResolve.Box(gpu);
            gpu.ReadbackResolve(_outPixels);
        }
        else if (ss >= 1.4999)
        {
            _gpuResolve.Box15(gpu);
            gpu.ReadbackResolve(_outPixels);
        }
        else
        {
            _gpuResolve.Fxaa(gpu);
            gpu.ReadbackResolve(_outPixels);
        }
        GpuComposited = true;
        if (profAfterOverlay != 0)
            _profReadbackTicks = System.Diagnostics.Stopwatch.GetTimestamp() - profAfterOverlay;
        return true;
    }

    /// <summary>The rule Renderer.Fxaa applies, in the form the composited frame needs: a frame whose
    /// supersampled target exceeded the raster budget stayed at 1x and takes the fallback. Below three
    /// pixels there is no neighbourhood to smooth.</summary>
    private bool WantsGpuFxaa() =>
        _fxaaFallback && _ss <= 1.0001 && _outW >= 3 && _outH >= 3 &&
        _superSample > 1 && (long)_outW * _outH * _superSample * _superSample > MaxRasterPixels;

    private void ReleaseGpuResolve()
    {
        _gpuResolve?.Dispose();
        _gpuResolve = null;
    }
}
