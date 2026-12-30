// The hardware end of the render seam: a D3D11 device, an offscreen target and a BGRA
// readback into the buffer the host already paints. Vortice types stop at this file, so the
// renderer contract stays "fill a Span<uint> with 0xAABBGGRR" for both backends.
//
// The target is shader-readable because the finished raster is meant to be resolvable here rather
// than in the renderer's own arrays: at supersample 2 the readback of that target costs more than
// everything else in the frame, and the filtered-down image costs a fifth of it.
//
// An immediate context belongs to one thread, so an instance is owned by whoever renders;
// the CPU rasteriser remains the default path and this class only serves an opted-in backend.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace Bk3D.ThreeD.Render;

internal enum GpuTier
{
    /// <summary>The operating system's software rasteriser: no adapter required, used over RDP.</summary>
    Warp = 0,
    Hardware = 1,
}

internal sealed unsafe class GpuDevice : IDisposable
{
    private readonly ID3D11Device device;
    private readonly ID3D11DeviceContext ctx;
    private ID3D11Texture2D? target;
    private ID3D11Texture2D? staging;
    private ID3D11Texture2D? depthTex;
    private ID3D11Texture2D? ghostDepthTex;
    private ID3D11Texture2D? edgeDepthTex;
    private ID3D11ShaderResourceView? edgeDepthSrv;
    private ID3D11Texture2D? stagingDepth;
    private ID3D11RenderTargetView? view;
    private ID3D11DepthStencilView? dsv;
    private ID3D11DepthStencilView? ghostDsv;
    private ID3D11ShaderResourceView? targetSrv;
    private ID3D11Texture2D? snapTex;
    private ID3D11ShaderResourceView? snapSrv;
    private int snapWidth;
    private int snapHeight;
    private ID3D11Texture2D? resolveTex;
    private ID3D11RenderTargetView? resolveView;
    private ID3D11Texture2D? resolveStaging;
    private readonly ID3D11SamplerState point;
    private readonly ID3D11SamplerState linear;

    private GpuDevice(ID3D11Device device, ID3D11DeviceContext ctx, GpuTier tier)
    {
        this.device = device;
        this.ctx = ctx;
        Tier = tier;
        AdapterInfo = DescribeAdapter(device, tier);
        // The resolve picks single texels; the FXAA pass' bilinear taps are the one place where the
        // hardware's filtering is wanted, and clamped addressing is what the rasteriser's own
        // border handling does.
        point = device.CreateSamplerState(new SamplerDescription
        {
            Filter = Filter.MinMagMipPoint,
            AddressU = TextureAddressMode.Clamp,
            AddressV = TextureAddressMode.Clamp,
            AddressW = TextureAddressMode.Clamp,
        });
        linear = device.CreateSamplerState(new SamplerDescription
        {
            Filter = Filter.MinMagMipLinear,
            AddressU = TextureAddressMode.Clamp,
            AddressV = TextureAddressMode.Clamp,
            AddressW = TextureAddressMode.Clamp,
        });
    }

    public GpuTier Tier { get; }
    /// <summary>Adapter name, tier, D3D feature level, VRAM and PCI ids for the diagnostic log.</summary>
    public string AdapterInfo { get; }
    public int Width { get; private set; }
    public int Height { get; private set; }
    public int ResolveWidth { get; private set; }
    public int ResolveHeight { get; private set; }

    internal ID3D11Device Device => device;
    internal ID3D11DeviceContext Context => ctx;
    internal ID3D11RenderTargetView RenderTarget => view ?? throw new InvalidOperationException("The target was released.");
    internal ID3D11DepthStencilView Depth => dsv ?? throw new InvalidOperationException("The target was released.");
    internal ID3D11DepthStencilView GhostDepth => ghostDsv ?? throw new InvalidOperationException("The target was released.");
    internal ID3D11ShaderResourceView EdgeDepthView => edgeDepthSrv ?? throw new InvalidOperationException("The target was released.");
    internal ID3D11ShaderResourceView SourceSrv => targetSrv ?? throw new InvalidOperationException("The target was released.");
    internal ID3D11RenderTargetView ResolveView => resolveView ?? throw new InvalidOperationException("The resolve target was released.");
    internal ID3D11SamplerState Point => point;
    internal ID3D11SamplerState Linear => linear;

    /// <summary>Hardware adapter first, then WARP; null when D3D11 cannot be started at all.
    /// Pass a tier to pin one, which is how the tests get a deterministic software rasteriser.</summary>
    public static GpuDevice? TryCreate(int width, int height, GpuTier? want = null) =>
        TryCreate(width, height, want, out _);

    internal static GpuDevice? TryCreate(int width, int height, GpuTier? want, out string? failure)
    {
        var ladder = want switch
        {
            GpuTier.Hardware => new[] { (DriverType.Hardware, GpuTier.Hardware) },
            GpuTier.Warp => new[] { (DriverType.Warp, GpuTier.Warp) },
            _ => new[] { (DriverType.Hardware, GpuTier.Hardware), (DriverType.Warp, GpuTier.Warp) },
        };
        var errors = new List<string>();
        foreach (var (driver, tier) in ladder)
        {
            var hr = D3D11.D3D11CreateDevice(IntPtr.Zero, driver, DeviceCreationFlags.BgraSupport, null!,
                out ID3D11Device? device, out _, out ID3D11DeviceContext? ctx);
            if (!hr.Success || device is null || ctx is null)
            {
                errors.Add($"{tier.ToString().ToLowerInvariant()}: {hr}");
                continue;
            }
            var gpu = new GpuDevice(device, ctx, tier);
            gpu.Resize(width, height);
            failure = null;
            return gpu;
        }
        failure = errors.Count > 0 ? string.Join("; ", errors) : "no D3D11 driver";
        return null;
    }

    private static string DescribeAdapter(ID3D11Device device, GpuTier tier)
    {
        var tierText = tier == GpuTier.Warp ? "warp" : "hardware";
        var level = device.FeatureLevel.ToString();
        try
        {
            using var dxgiDevice = device.QueryInterface<IDXGIDevice>();
            using var adapter = dxgiDevice.GetAdapter();
            var desc = adapter.Description;
            var name = (desc.Description ?? "").Trim('\0', ' ');
            if (name.Length == 0) name = "unknown";
            var vram = (ulong)desc.DedicatedVideoMemory;
            var vramText = vram >= 1024UL * 1024 ? $"{vram / (1024UL * 1024)} MB" : $"{vram} B";
            return $"{name} | {tierText}, D3D {level}, VRAM {vramText}, PCI {desc.VendorId:X4}:{desc.DeviceId:X4}";
        }
        catch (Exception)
        {
            return $"unknown | {tierText}, D3D {level}";
        }
    }

    /// <summary>Reallocates the offscreen target; a no-op when the size is unchanged.</summary>
    public void Resize(int width, int height)
    {
        if (width < 1) width = 1;
        if (height < 1) height = 1;
        if (target is not null && width == Width && height == Height) return;

        view?.Dispose();
        dsv?.Dispose();
        target?.Dispose();
        staging?.Dispose();
        stagingB?.Dispose();
        stagingB = null;
        ringBusy[0] = false;
        ringBusy[1] = false;
        ringNext = 0;
        stagingDepth?.Dispose();
        depthTex?.Dispose();
        ghostDsv?.Dispose();
        ghostDepthTex?.Dispose();
        edgeDepthSrv?.Dispose();
        edgeDepthTex?.Dispose();
        targetSrv?.Dispose();
        snapSrv?.Dispose();
        snapTex?.Dispose();
        snapWidth = 0;
        snapHeight = 0;
        view = null;
        dsv = null;
        target = null;
        staging = null;
        stagingDepth = null;
        depthTex = null;
        ghostDsv = null;
        ghostDepthTex = null;
        edgeDepthSrv = null;
        edgeDepthTex = null;
        targetSrv = null;
        Width = width;
        Height = height;

        var desc = new Texture2DDescription
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
            CPUAccessFlags = CpuAccessFlags.None,
        };
        target = device.CreateTexture2D(desc);
        view = device.CreateRenderTargetView(target);
        // A B8G8R8A8 view hands the shader (r,g,b,a) in that order, the same reading the renderer's
        // 0xAARRGGBB words get unpacked into, so a pass that copies a pixel copies its colour. The
        // view takes the resource's format by default; naming it here is rejected outright.
        targetSrv = device.CreateShaderResourceView(target, null!);

        desc.Usage = ResourceUsage.Staging;
        desc.BindFlags = BindFlags.None;
        desc.CPUAccessFlags = CpuAccessFlags.Read;
        staging = device.CreateTexture2D(desc);

        // Float depth matches the rasteriser's float buffer, so the two backends resolve
        // coincident faces the same way (both keep the later draw on an exact tie). It is allocated
        // as R32_TYPELESS with a D32_FLOAT view so that a plain R32_FLOAT staging copy is a format
        // match: a depth resource cannot be mapped, and the CPU edge overlay needs these values.
        var dd = new Texture2DDescription
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.R32_Typeless,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.DepthStencil,
            CPUAccessFlags = CpuAccessFlags.None,
        };
        depthTex = device.CreateTexture2D(dd);
        dsv = device.CreateDepthStencilView(depthTex, new DepthStencilViewDescription
        {
            ViewDimension = DepthStencilViewDimension.Texture2D,
            Format = Format.D32_Float,
            Flags = DepthStencilViewFlags.None,
        });
        // The ghost pass' depth keeps the opaque depth and then the nearest ghost surface, leaving
        // the opaque depth the edge overlay and the CPU passes test against untouched.
        ghostDepthTex = device.CreateTexture2D(dd);
        ghostDsv = device.CreateDepthStencilView(ghostDepthTex, new DepthStencilViewDescription
        {
            ViewDimension = DepthStencilViewDimension.Texture2D,
            Format = Format.D32_Float,
            Flags = DepthStencilViewFlags.None,
        });
        var edd = dd;
        edd.Format = Format.R32_Float;
        edd.BindFlags = BindFlags.ShaderResource;
        edgeDepthTex = device.CreateTexture2D(edd);
        edgeDepthSrv = device.CreateShaderResourceView(edgeDepthTex, null!);

        dd.Usage = ResourceUsage.Staging;
        dd.Format = Format.R32_Float;
        dd.BindFlags = BindFlags.None;
        dd.CPUAccessFlags = CpuAccessFlags.Read;
        stagingDepth = device.CreateTexture2D(dd);
    }

    /// <summary>
    /// Fills the target with a colour and clears depth to the far value the software rasteriser
    /// starts a frame at. Binds the pair, so a pass that wants the depth buffer only has to set
    /// its depth-stencil state after this. The colour is sRGB 0..1, not linear: an UNORM target
    /// stores what it is handed, and the byte <c>Renderer.Pack</c> keeps is the encoded one.
    /// </summary>
    public void Clear(double r, double g, double b, double a = 1)
    {
        if (view is null) return;
        ctx.OMSetRenderTargets(view, dsv);
        ctx.ClearRenderTargetView(view, new Color4((float)r, (float)g, (float)b, (float)a));
        if (dsv is not null) ctx.ClearDepthStencilView(dsv, DepthStencilClearFlags.Depth, 1f, 0);
    }

    /// <summary>Copies the target back into BGRA pixels, honouring the mapped row pitch.</summary>
    public void Readback(Span<uint> pixels)
    {
        if (target is null || staging is null) throw new InvalidOperationException("The target was released.");
        if (pixels.Length < Width * Height) throw new ArgumentException($"Need {Width * Height} pixels.", nameof(pixels));

        ringBusy[0] = false;
        ctx.CopyResource(staging, target);
        var box = ctx.Map(staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
        try
        {
            var basePtr = (byte*)box.DataPointer;
            var pitch = (int)box.RowPitch;
            for (var y = 0; y < Height; y++)
                new ReadOnlySpan<uint>(basePtr + y * pitch, Width).CopyTo(pixels.Slice(y * Width, Width));
        }
        finally
        {
            ctx.Unmap(staging, 0);
        }
    }

    // ---- pipelined readback ----
    //
    // The blocking Readback above waits for the frame to finish on the device before it copies a
    // byte, which on a slow GPU is most of a drag frame. These two entry points split it: Begin
    // copies the finished target into one of two staging textures and returns whose it is, and Try
    // maps that staging with DoNotWait, so a frame that is not ready yet reports so instead of
    // stalling the caller. The caller pairs this with its own publication ring: the frame begun now
    // is collected one frame later, which is why it costs no wait at all.

    private ID3D11Texture2D? stagingB;
    private readonly bool[] ringBusy = new bool[2];
    private int ringNext;

    /// <summary>Hands the device a copy of the target for collection by a later frame.</summary>
    public int BeginReadbackPipelined()
    {
        if (target is null || staging is null) throw new InvalidOperationException("The target was released.");
        var ring = ringNext;
        ringNext = (ring + 1) % ringBusy.Length;
        var tex = RingTexture(ring);
        ctx.CopyResource(tex, target);
        ringBusy[ring] = true;
        return ring;
    }

    /// <summary>
    /// Collects a copy begun by <see cref="BeginReadbackPipelined"/> when the device has finished it.
    /// False means "still drawing": nothing was written and the caller keeps waiting.
    /// </summary>
    public bool TryReadbackPipelined(int ring, Span<uint> pixels)
    {
        if (ring < 0 || ring >= ringBusy.Length || !ringBusy[ring]) return false;
        if (pixels.Length < Width * Height) throw new ArgumentException($"Need {Width * Height} pixels.", nameof(pixels));
        var tex = RingTexture(ring);
        Vortice.Direct3D11.MappedSubresource box;
        try
        {
            box = ctx.Map(tex, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.DoNotWait);
        }
        catch (Exception e) when (IsStillDrawing(e))
        {
            return false;
        }
        try
        {
            var basePtr = (byte*)box.DataPointer;
            var pitch = (int)box.RowPitch;
            for (var y = 0; y < Height; y++)
                new ReadOnlySpan<uint>(basePtr + y * pitch, Width).CopyTo(pixels.Slice(y * Width, Width));
        }
        finally
        {
            ctx.Unmap(tex, 0);
            ringBusy[ring] = false;
        }
        return true;
    }

    /// <summary>DXGI_ERROR_WAS_STILL_DRAWING, which a DoNotWait map reports as an exception.</summary>
    private static bool IsStillDrawing(Exception e) =>
        (uint)e.HResult == 0x887A000A;

    private ID3D11Texture2D RingTexture(int ring)
    {
        if (ring == 0) return staging!;
        stagingB ??= CreateStaging(Width, Height);
        return stagingB;
    }

    private ID3D11Texture2D CreateStaging(int width, int height)
    {
        var desc = new Texture2DDescription
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Staging,
            BindFlags = BindFlags.None,
            CPUAccessFlags = CpuAccessFlags.Read,
            MiscFlags = ResourceOptionFlags.None,
        };
        return device.CreateTexture2D(desc);
    }

    /// <summary>Starts the ghost depth from the opaque depth the face pass wrote, so a ghost pass
    /// only ever keeps a surface in front of opaque geometry and the nearest one at that.</summary>
    public void CopyDepthToGhost()
    {
        if (depthTex is null || ghostDepthTex is null)
            throw new InvalidOperationException("The target was released.");
        ctx.CopyResource(ghostDepthTex, depthTex);
    }

    /// <summary>Copies the face depth buffer into the shader-readable texture the edge pass samples
    /// for its local face slope, before that pass writes any edge depth into it.</summary>
    public void CopyDepthForEdges(bool ghost)
    {
        if (depthTex is null || ghostDepthTex is null || edgeDepthTex is null)
            throw new InvalidOperationException("The target was released.");
        ctx.CopyResource(edgeDepthTex, ghost ? ghostDepthTex : depthTex);
    }

    /// <summary>
    /// Copies the colour target into a shader-readable texture and hands that back. The translucent
    /// triangle pass blends in linear light the way <c>Renderer.StorePixel</c> does, which needs the
    /// destination colour, and a target cannot be sampled while it is bound as one. One copy of the
    /// frame per translucent batch, on the device, is a fraction of the readback it replaces.
    /// </summary>
    public ID3D11ShaderResourceView SnapshotTarget()
    {
        if (target is null) throw new InvalidOperationException("The target was released.");
        if (snapTex is null || snapWidth != Width || snapHeight != Height)
        {
            snapSrv?.Dispose();
            snapTex?.Dispose();
            var desc = new Texture2DDescription
            {
                Width = (uint)Width,
                Height = (uint)Height,
                MipLevels = 1,
                ArraySize = 1,
                Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.ShaderResource,
                CPUAccessFlags = CpuAccessFlags.None,
            };
            snapTex = device.CreateTexture2D(desc);
            snapSrv = device.CreateShaderResourceView(snapTex, null!);
            snapWidth = Width;
            snapHeight = Height;
        }
        ctx.CopyResource(snapTex, target);
        return snapSrv!;
    }

    /// <summary>
    /// Copies the depth buffer back as the normalised 0..1 values the software rasteriser keeps in
    /// its own depth array, which is what lets the CPU edge overlay depth-test against faces the GPU
    /// rasterised. A depth resource cannot be mapped, so this goes through a castable staging copy.
    /// </summary>
    public void ReadbackDepth(Span<float> depth)
    {
        if (depthTex is null || stagingDepth is null) throw new InvalidOperationException("The target was released.");
        if (depth.Length < Width * Height) throw new ArgumentException($"Need {Width * Height} floats.", nameof(depth));

        ctx.CopyResource(stagingDepth, depthTex);
        var box = ctx.Map(stagingDepth, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
        try
        {
            var basePtr = (float*)box.DataPointer;
            var pitch = (int)(box.RowPitch / 4);
            for (var y = 0; y < Height; y++)
                new ReadOnlySpan<float>(basePtr + y * pitch, Width).CopyTo(depth.Slice(y * Width, Width));
        }
        finally
        {
            ctx.Unmap(stagingDepth, 0);
        }
    }

    /// <summary>
    /// Allocates the output-size target the resolve pass writes into, plus the staging copy its readback
    /// goes through. A no-op when the size is unchanged, which is every frame but the first after a
    /// resize.
    /// </summary>
    public void ResizeResolve(int width, int height)
    {
        if (width < 1) width = 1;
        if (height < 1) height = 1;
        if (resolveTex is not null && width == ResolveWidth && height == ResolveHeight) return;

        resolveView?.Dispose();
        resolveTex?.Dispose();
        resolveStaging?.Dispose();
        resolveView = null;
        resolveTex = null;
        resolveStaging = null;
        var desc = new Texture2DDescription
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
            CPUAccessFlags = CpuAccessFlags.None,
        };
        resolveTex = device.CreateTexture2D(desc);
        resolveView = device.CreateRenderTargetView(resolveTex);
        desc.Usage = ResourceUsage.Staging;
        desc.BindFlags = BindFlags.None;
        desc.CPUAccessFlags = CpuAccessFlags.Read;
        resolveStaging = device.CreateTexture2D(desc);
        ResolveWidth = width;
        ResolveHeight = height;
    }

    /// <summary>Copies the resolved frame back into BGRA pixels: a quarter of the bytes a readback of a
    /// supersampled raster target moves, and the only one a composited frame needs. The buffer is the
    /// renderer's output array, which the pump then hands to its host by reference.</summary>
    public void ReadbackResolve(Span<uint> pixels)
    {
        if (resolveTex is null || resolveStaging is null)
            throw new InvalidOperationException("The resolve target was released.");
        if (pixels.Length < ResolveWidth * ResolveHeight)
            throw new ArgumentException($"Need {ResolveWidth * ResolveHeight} pixels.", nameof(pixels));
        ctx.CopyResource(resolveStaging, resolveTex);
        var box = ctx.Map(resolveStaging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
        try
        {
            var basePtr = (byte*)box.DataPointer;
            var pitch = (int)box.RowPitch;
            for (var y = 0; y < ResolveHeight; y++)
                new ReadOnlySpan<uint>(basePtr + y * pitch, ResolveWidth)
                    .CopyTo(pixels.Slice(y * ResolveWidth, ResolveWidth));
        }
        finally
        {
            ctx.Unmap(resolveStaging, 0);
        }
    }

    /// <summary>A dynamic buffer of 16-byte records that a shader reads as a structured buffer.</summary>
    internal ID3D11Buffer Structured(int records) =>
        device.CreateBuffer((uint)(records * 16), BindFlags.ShaderResource, ResourceUsage.Dynamic,
            CpuAccessFlags.Write, ResourceOptionFlags.BufferStructured, 16u);

    /// <summary>Copies a dynamic buffer's contents in, discarding the previous frame's.</summary>
    public void Upload<T>(ID3D11Buffer buffer, ReadOnlySpan<T> data) where T : unmanaged
    {
        var box = ctx.Map(buffer, 0u, MapMode.WriteDiscard, Vortice.Direct3D11.MapFlags.None);
        try
        {
            Unsafe.CopyBlock((void*)box.DataPointer, Unsafe.AsPointer(ref MemoryMarshal.GetReference(data)),
                (uint)Unsafe.SizeOf<T>() * (uint)data.Length);
        }
        finally
        {
            ctx.Unmap(buffer, 0);
        }
    }

    public void Dispose()
    {
        view?.Dispose();
        dsv?.Dispose();
        staging?.Dispose();
        depthTex?.Dispose();
        ghostDsv?.Dispose();
        ghostDepthTex?.Dispose();
        edgeDepthSrv?.Dispose();
        edgeDepthTex?.Dispose();
        target?.Dispose();
        targetSrv?.Dispose();
        resolveView?.Dispose();
        resolveTex?.Dispose();
        resolveStaging?.Dispose();
        snapSrv?.Dispose();
        snapTex?.Dispose();
        point.Dispose();
        linear.Dispose();
        ctx.Dispose();
        device.Dispose();
        view = null;
        dsv = null;
        staging = null;
        depthTex = null;
        ghostDsv = null;
        ghostDepthTex = null;
        edgeDepthSrv = null;
        edgeDepthTex = null;
        target = null;
        targetSrv = null;
        snapTex = null;
        snapSrv = null;
        snapWidth = 0;
        snapHeight = 0;
        resolveView = null;
        resolveTex = null;
        resolveStaging = null;
    }
}
