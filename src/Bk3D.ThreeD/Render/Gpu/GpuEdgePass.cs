// The D3D11 edge overlay: the analytic BRep edges that the shaded styles draw over the faces.
//
// Renderer.DrawSegs expands every segment into six corners (four triangles): a centre row and two
// side rows. It offsets the corners by half the device line width along and across the projected
// direction, moves the endpoints towards the viewer by the edge's pull distance (the mesh's chord
// tolerance for curved geometry, zero for an edge that is drawn exactly), and then rasterises the
// quad with screen-linear barycentrics and a hard fill rule. That is exactly what fixed-function
// rasterisation does, so this pass rebuilds the same corners in the vertex shader from the segment's
// two world endpoints — no CPU geometry per frame — and the pixel shader only encodes the colour,
// because the line's coverage is the quad's own area.
//
// The line is split down its centreline: the centre row stays on the pulled line's depth while a
// side row follows the face depth slope sampled from the face pass' depth buffer wherever the
// face comes closer towards the viewer (a compute shader precomputes the two slopes per segment),
// and the square cap's depth is extrapolated along the line. That keeps a visible edge on an
// oblique or curved face continuous over its whole width without pushing the faces themselves back,
// which would let hidden edges behind thin or grazing faces bleed through.
//
// The corners are generated from SV_VertexID (twelve vertices per segment, no input assembly) and the
// per-segment colour and pull distance come from a structured buffer the renderer fills, so a
// camera move uploads neither the segments nor the colours. The colours themselves are resolved on
// the CPU per segment rather than in the shader: they are a few thousand lookups against a frame's
// millions of pixels, and it keeps the state rules next to the rasteriser's copies of them.
//
// Deliberate differences from DrawSegs, none of which the two styles this pass serves can reach:
// the dash pattern stays on the CPU (only line batches are dashed), and per-segment colours are not
// read because only line batches use them. The section discard is here, because a sectioned body
// still wants its cut outline from the same quad expansion, with the plane turned off for it.

using System.Numerics;
using System.Runtime.CompilerServices;
using Vortice.D3DCompiler;
using System.Runtime.InteropServices;
using Bk3D.ThreeD.Kernel;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Bk3D.ThreeD.Render;

/// <summary>The per-frame constants of the edge pass: the projection and the line's device metrics.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct GpuEdgeConst
{
    public fixed float Vp[16];
    /// <summary>Half width, half height and the line width in device pixels; w is 1 when the line
    /// follows the face depth slope.</summary>
    public Vector4 Screen;
    /// <summary>The first section plane in world space.</summary>
    public Vector4 Clip;
    public Vector4 Clip2;
    public Vector4 Clip3;
    /// <summary>x: active section plane count; y: segment count.</summary>
    public Vector4 Active;
    /// <summary>The pull towards the viewer: xyz the unit ortho shift direction, w the fallback distance in world units.</summary>
    public Vector4 Pull;
    /// <summary>xyz: the eye the perspective pull moves towards; w: 1 when the camera is perspective.</summary>
    public Vector4 Eye;
    /// <summary>x: the flat depth push towards the viewer DrawSegs applies to a line batch; y: the
    /// dash length of that batch in device pixels, zero for a solid line.</summary>
    public Vector4 Bias;

    public const int Size = 192;

    public static GpuEdgeConst From(Camera camera, int width, int height, double lineWidth, double pull, double[]? clip, bool followDepth = true, double bias = 0, double dash = 0)
    {
        var c = new GpuEdgeConst();
        var m = camera.ViewProj();
        for (var i = 0; i < 16; i++) c.Vp[i] = (float)m[i];
        c.Screen = new Vector4(width / 2f, height / 2f, (float)lineWidth, followDepth ? 1f : 0f);
        var count = clip != null ? Math.Min(3, clip.Length / 4) : 0;
        c.Clip = count > 0 ? At(clip!, 0) : Vector4.Zero;
        c.Clip2 = count > 1 ? At(clip!, 1) : Vector4.Zero;
        c.Clip3 = count > 2 ? At(clip!, 2) : Vector4.Zero;
        c.Active = new Vector4(count, 0, 0, 0);
        var back = camera.Back;
        c.Pull = new Vector4((float)back.X, (float)back.Y, (float)back.Z, (float)pull);
        var eye = camera.Eye;
        c.Eye = new Vector4((float)eye.X, (float)eye.Y, (float)eye.Z, camera.Ortho ? 0f : 1f);
        c.Bias = new Vector4((float)bias, (float)dash, 0, 0);
        return c;
    }

    private static Vector4 At(double[] clip, int plane)
    {
        var o = plane * 4;
        return new Vector4((float)clip[o], (float)clip[o + 1], (float)clip[o + 2], (float)clip[o + 3]);
    }
}

internal sealed unsafe class GpuEdgePass : IDisposable
{
    private const string Hlsl = """
        cbuffer U : register(b0)
        {
            // The view-projection as the four column groups Bk3D stores, see GpuTypes.
            float4 q0, q1, q2, q3;
            float4 uScreen;      // half width, half height, device line width, depth-slope flag
            float4 uClip;        // section plane 1 in world space
            float4 uClip2;       // section plane 2 in world space
            float4 uClip3;       // section plane 3 in world space
            float4 uActive;      // x: active section plane count; y: segment count
            float4 uPull;        // xyz: unit ortho pull direction; w: pull distance for segments without their own
            float4 uEye;         // xyz: eye position for the perspective pull; w: 1 when perspective
            float4 uBias;        // x: flat depth push towards the viewer for a line batch, y: its dash length in device pixels
        };

        StructuredBuffer<float4> uSegs : register(t0);   // two records per segment: A.xyz, B.xyz; A.w the pull distance, <0 for uPull.w
        StructuredBuffer<float4> uCols : register(t1);   // per segment: linear rgb, alpha (0 depth only, <0 hidden)
        Texture2D<float> uDepth : register(t2);          // face pass depth, copied before any edge writes
        StructuredBuffer<float4> uSlopes : register(t3); // per segment: near-side slope, far-side slope
        RWStructuredBuffer<float4> uSlopesOut : register(u0);

        float4 MulColumns(float4 w, float4 g0, float4 g1, float4 g2, float4 g3)
        {
            return float4(
                dot(w, float4(g0.x, g1.x, g2.x, g3.x)),
                dot(w, float4(g0.y, g1.y, g2.y, g3.y)),
                dot(w, float4(g0.z, g1.z, g2.z, g3.z)),
                dot(w, float4(g0.w, g1.w, g2.w, g3.w)));
        }

        struct VOut
        {
            float4 pos : SV_Position;
            float3 wp : WORLDPOS;
            float dash : DASH;
            nointerpolation float4 col : COLOR;
        };

        // DrawSegs' pull towards the viewer: along the view axis for an ortho camera, where it
        // leaves the projection alone, or along each end's own view ray for a perspective one,
        // which does.
        float3 PullOffset(float3 p, float pl)
        {
            if (pl == 0.0) return float3(0, 0, 0);
            if (uEye.w <= 0.5) return uPull.xyz * pl;
            float3 d = uEye.xyz - p;
            return d * (pl * rsqrt(max(dot(d, d), 1e-24)));
        }

        bool SampleDepthAt(float x, float y, out float z)
        {
            z = 0.0;
            int w = (int)(uScreen.x * 2.0 + 0.5);
            int h = (int)(uScreen.y * 2.0 + 0.5);
            if (w <= 0 || h <= 0) return false;
            float gx = x - 0.5, gy = y - 0.5;
            float fx = floor(gx), fy = floor(gy);
            if (fx < 0.0 || fy < 0.0 || fx >= w || fy >= h) return false;
            int x0 = (int)fx, y0 = (int)fy;
            int x1 = min(x0 + 1, w - 1), y1 = min(y0 + 1, h - 1);
            float tx = clamp(gx - fx, 0.0, 1.0), ty = clamp(gy - fy, 0.0, 1.0);
            float z00 = uDepth.Load(int3(x0, y0, 0));
            float z10 = uDepth.Load(int3(x1, y0, 0));
            float z01 = uDepth.Load(int3(x0, y1, 0));
            float z11 = uDepth.Load(int3(x1, y1, 0));
            const float Far = 0.99999;
            if (z00 >= Far || z10 >= Far || z01 >= Far || z11 >= Far) return false;
            z = (z00 * (1 - tx) + z10 * tx) * (1 - ty) + (z01 * (1 - tx) + z11 * tx) * ty;
            return true;
        }

        float DepthSlope(float mx, float my, float ox, float oy)
        {
            float sd = 0.0, sz = 0.0, sdd = 0.0, sdz = 0.0;
            int n = 0;
            for (int k = 0; k < 3; k++)
            {
                float dist = 1.5 + (float)k;
                float vz;
                if (SampleDepthAt(mx + ox * dist, my + oy * dist, vz))
                {
                    sd += dist; sz += vz; sdd += dist * dist; sdz += dist * vz; n++;
                }
            }
            if (n < 2) return 0.0;
            float den = (float)n * sdd - sd * sd;
            return abs(den) > 1e-9 ? ((float)n * sdz - sd * sz) / den : 0.0;
        }

        [numthreads(64, 1, 1)]
        void CS_MAIN(uint3 id : SV_DispatchThreadID)
        {
            uint seg = id.x;
            if (seg >= (uint)uActive.y) return;
            uint s = seg * 2;
            float4 pa = uSegs[s];
            float4 pb = uSegs[s + 1];
            float pl = pa.w < 0.0 ? uPull.w : pa.w;
            float4 ca = MulColumns(float4(pa.xyz + PullOffset(pa.xyz, pl), 1.0), q0, q1, q2, q3);
            float4 cb = MulColumns(float4(pb.xyz + PullOffset(pb.xyz, pl), 1.0), q0, q1, q2, q3);
            if (ca.w <= 1e-9 || cb.w <= 1e-9) { uSlopesOut[seg] = float4(0, 0, 0, 0); return; }
            float halfW = uScreen.x, halfH = uScreen.y;
            float sax = ca.x / ca.w * halfW, say = ca.y / ca.w * halfH;
            float sbx = cb.x / cb.w * halfW, sby = cb.y / cb.w * halfH;
            float dx = sbx - sax, dy = sby - say;
            float l = sqrt(dx * dx + dy * dy);
            if (l <= 1e-6) { uSlopesOut[seg] = float4(0, 0, 0, 0); return; }
            float dirx = dx / l, diry = dy / l;
            float mx = (sax + sbx) * 0.5 + halfW;
            float my = halfH - (say + sby) * 0.5;
            // Only a face that comes closer towards the viewer can hide the outer half of the line; a
            // face that recedes outwards is already behind the centreline, so leave that side there.
            float neg = min(DepthSlope(mx, my, diry, dirx), 0.0);
            float pos = min(DepthSlope(mx, my, -diry, -dirx), 0.0);
            uSlopesOut[seg] = float4(neg, pos, 0, 0);
        }

        // The six corners Renderer.DrawSegs builds are (along 0..1, across -1, 0, +1), drawn as the
        // four triangles (0,1,3), (3,1,4), (1,2,4), (4,2,5).
        VOut VS_MAIN(uint vid : SV_VertexID)
        {
            VOut o;
            uint seg = vid / 12;
            uint k = vid % 12;
            uint c;
            if (k == 0) c = 0;
            else if (k == 1 || k == 4 || k == 6) c = 1;
            else if (k == 7 || k == 10) c = 2;
            else if (k == 2 || k == 3) c = 3;
            else if (k == 5 || k == 8 || k == 9) c = 4;
            else c = 5;
            uint s = seg * 2;
            float4 pa = uSegs[s];
            float4 pb = uSegs[s + 1];
            float pl = pa.w < 0.0 ? uPull.w : pa.w;
            float3 sa = PullOffset(pa.xyz, pl), sb = PullOffset(pb.xyz, pl);
            float4 ca = MulColumns(float4(pa.xyz + sa, 1.0), q0, q1, q2, q3);
            float4 cb = MulColumns(float4(pb.xyz + sb, 1.0), q0, q1, q2, q3);
            // DrawSegs skips a segment with an endpoint behind the camera; a collapsed triangle
            // covers nothing, which is the same result.
            if (ca.w <= 1e-9 || cb.w <= 1e-9) { o.pos = float4(0, 0, 0, 1); o.wp = 0; o.dash = 0; o.col = float4(0, 0, 0, -1); return o; }

            float halfW = uScreen.x, halfH = uScreen.y, wDev = uScreen.z;
            float sax = ca.x / ca.w * halfW, say = ca.y / ca.w * halfH;
            float sbx = cb.x / cb.w * halfW, sby = cb.y / cb.w * halfH;
            float dx = sbx - sax, dy = sby - say;
            float l = sqrt(dx * dx + dy * dy);
            float dirx = l > 1e-6 ? dx / l : 1;
            float diry = l > 1e-6 ? dy / l : 0;
            float dzAlong = l > 1e-6 ? (cb.z / cb.w - ca.z / ca.w) * 0.5 / l : 0.0;
            float along = c >= 3 ? 1.0 : 0.0;
            float side = (float)(c % 3) - 1.0;
            // Across the line by half its width, and past the end by half its width for a square cap.
            float ext = (along * 2 - 1) * wDev * 0.5;
            float ox = -diry * side * wDev * 0.5 + dirx * ext;
            float oy = dirx * side * wDev * 0.5 + diry * ext;
            float4 p = ca + (cb - ca) * along;
            p.x += ox / halfW * p.w;
            p.y += oy / halfH * p.w;
            p.z += dzAlong * ext * 2.0 * p.w;
            // DrawSegs pushes every corner of a line batch towards the viewer by the batch bias.
            p.z -= uBias.x * p.w;
            if (uScreen.w > 0.5 && side != 0.0 && wDev > 0.0)
            {
                float4 sl = uSlopes[seg];
                float slope = side < 0.0 ? sl.x : sl.y;
                p.z += slope * wDev * 0.5 * 2.0 * p.w;
            }
            // The GL clip range DrawSegs works in, mapped onto the rasteriser's 0..1 depth.
            o.pos = float4(p.x, p.y, 0.5 * (p.z + p.w), p.w);
            // DrawSegs' fragment test reads the world point at the screen sample, i.e. the segment
            // point the quad corner stands for interpolated the way the rasteriser's own barycentrics
            // do it, which is what a varying is.
            o.wp = lerp(pa.xyz, pb.xyz, along);
            // DrawSegs' dash test reads the distance along the segment from its first end, in device
            // pixels, which the corner's along parameter scales onto.
            o.dash = along * l;
            o.col = uCols[seg];
            return o;
        }

        // Srgb.Encode: the target is an ordinary UNorm render target, and Renderer.Pack stores the
        // encoded byte, which is what the host paints and the tests compare.
        float Enc(float v)
        {
            if (v <= 0.0) return 0.0;
            if (v >= 1.0) return 1.0;
            return v <= 0.0031308 ? v * 12.92 : 1.055 * pow(v, 1.0 / 2.4) - 0.055;
        }

        float4 PS_MAIN(VOut i) : SV_Target
        {
            // A hidden edge neither shades nor writes depth, which is what Renderer.DrawMesh's skip
            // of STATE_HIDDEN means; an unselected edge in the shaded style has alpha 0 and still
            // writes depth, so it has to survive here to be blended over unchanged.
            if (i.col.a < 0.0) discard;
            // DrawSegs' dash rule: the first `dash` device pixels of every twice-`dash` run draw.
            if (uBias.y > 0.0 && fmod(i.dash, uBias.y * 2.0) > uBias.y) discard;
            // DrawSegs' clip test: the fragment's world point in front of the plane writes nothing.
            if (uActive.x > 0.5 && dot(i.wp, uClip.xyz) + uClip.w > 0.0) discard;
            if (uActive.x > 1.5 && dot(i.wp, uClip2.xyz) + uClip2.w > 0.0) discard;
            if (uActive.x > 2.5 && dot(i.wp, uClip3.xyz) + uClip3.w > 0.0) discard;
            return float4(Enc(i.col.r), Enc(i.col.g), Enc(i.col.b), i.col.a);
        }
        """;

    private readonly ID3D11VertexShader vs;
    private readonly ID3D11PixelShader ps;
    private readonly ID3D11ComputeShader cs;
    private readonly ID3D11Buffer consts;
    private readonly ID3D11RasterizerState raster;
    private readonly ID3D11DepthStencilState depthState;
    private readonly ID3D11DepthStencilState depthStateNoTest;
    private readonly ID3D11BlendState blend;
    private ID3D11Buffer? segBuf;
    private ID3D11ShaderResourceView? segView;
    private ID3D11Buffer? colBuf;
    private ID3D11ShaderResourceView? colView;
    private ID3D11Buffer? slopeBuf;
    private ID3D11ShaderResourceView? slopeView;
    private ID3D11UnorderedAccessView? slopeUav;
    private int segCap;
    private int colCap;
    private int slopeCap;
    private float[]? boundSegs;
    private float[]? boundPulls;
    private Vector4[] segScratch = Array.Empty<Vector4>();

    public GpuEdgePass(GpuDevice gpu)
    {
        var device = gpu.Device;
        var vsCode = Compiler.Compile(Hlsl, "VS_MAIN", "edgepass.hlsl", "vs_5_0", ShaderFlags.None, EffectFlags.None);
        var psCode = Compiler.Compile(Hlsl, "PS_MAIN", "edgepass.hlsl", "ps_5_0", ShaderFlags.None, EffectFlags.None);
        var csCode = Compiler.Compile(Hlsl, "CS_MAIN", "edgepass.hlsl", "cs_5_0", ShaderFlags.None, EffectFlags.None);
        vs = device.CreateVertexShader(vsCode.Span);
        ps = device.CreatePixelShader(psCode.Span);
        cs = device.CreateComputeShader(csCode.Span);
        consts = device.CreateBuffer((uint)GpuEdgeConst.Size, BindFlags.ConstantBuffer, ResourceUsage.Dynamic,
            CpuAccessFlags.Write, ResourceOptionFlags.None, 0u);
        // No slope-scaled bias here: DrawSegs carries its own depth in the corner position, and
        // DrawSoftware has already turned the polygon offset off by the time it reaches the overlay.
        raster = device.CreateRasterizerState(new RasterizerDescription
        {
            FillMode = FillMode.Solid,
            CullMode = CullMode.None,
            FrontCounterClockwise = true,
            SlopeScaledDepthBias = 0f,
            DepthBias = 0,
            DepthClipEnable = true,
            ScissorEnable = false,
        });
        depthState = device.CreateDepthStencilState(new DepthStencilDescription
        {
            DepthEnable = true,
            DepthWriteMask = DepthWriteMask.All,
            DepthFunc = ComparisonFunction.LessEqual,
            StencilEnable = false,
        });
        // An always-on-top batch skips the test but still writes depth, which is what DrawSoftware
        // does for those batches once it turns the depth test off.
        depthStateNoTest = device.CreateDepthStencilState(new DepthStencilDescription
        {
            DepthEnable = false,
            DepthWriteMask = DepthWriteMask.All,
            DepthFunc = ComparisonFunction.Always,
            StencilEnable = false,
        });
        // Source alpha over destination, the same blend the rasteriser's ghost pass does on the
        // encoded bytes; the alpha channel keeps the target's byte, so the frame stays opaque.
        blend = device.CreateBlendState(
            new BlendDescription(Blend.SourceAlpha, Blend.InverseSourceAlpha, Blend.Zero, Blend.One));
    }

    /// <summary>Draws every segment of <paramref name="positions"/> with the colour of the matching
    /// record in <paramref name="cols"/> and the pull towards the viewer of the matching record in
    /// <paramref name="pulls"/> (null or short: the uniform <paramref name="constants"/> pull), over
    /// whatever the face pass left in the target. <paramref name="ghostDepth"/> runs the draw on the
    /// ghost pass' depth instead of the opaque one, which is what the ghosted edge overlay does.</summary>
    public void Render(GpuDevice gpu, float[] positions, Vector4[] cols, int segCount, GpuEdgeConst constants, float[]? pulls = null, bool ghostDepth = false, bool depthTest = true)
    {
        if (segCount == 0 || positions.Length < 6) return;
        var ctx = gpu.Context;
        if (segBuf is null || segCount > segCap)
        {
            segCap = Math.Max(Round(segCount), segCap * 2);
            segBuf?.Dispose(); segView?.Dispose();
            segBuf = gpu.Structured(segCap * 2);
            segView = gpu.Device.CreateShaderResourceView(segBuf, null);
            boundSegs = null;
            boundPulls = null;
        }
        if (colBuf is null || segCount > colCap)
        {
            colCap = Math.Max(Round(segCount), colCap * 2);
            colBuf?.Dispose(); colView?.Dispose();
            colBuf = gpu.Structured(colCap);
            colView = gpu.Device.CreateShaderResourceView(colBuf, null);
        }
        // The segment ends are the model's own and never edited after import, so a reference match
        // means the buffer already holds them; the padded copy exists because three floats a record
        // do not split into structured-buffer records. The pull distances share the records and the
        // same rule, so the buffer is rebuilt when either changes or comes up short.
        if (!ReferenceEquals(boundSegs, positions) || !ReferenceEquals(boundPulls, pulls))
        {
            if (segScratch.Length < segCount * 2) segScratch = new Vector4[segCount * 2];
            for (var i = 0; i < segCount; i++)
            {
                var o = i * 6;
                var pl = pulls != null && i < pulls.Length ? pulls[i] : -1f;
                segScratch[i * 2] = new Vector4(positions[o], positions[o + 1], positions[o + 2], pl);
                segScratch[i * 2 + 1] = new Vector4(positions[o + 3], positions[o + 4], positions[o + 5], 0f);
            }
            gpu.Upload(segBuf, MemoryMarshal.AsBytes(segScratch.AsSpan(0, segCount * 2)));
            boundSegs = positions;
            boundPulls = pulls;
        }
        gpu.Upload(colBuf!, MemoryMarshal.AsBytes(cols.AsSpan(0, Math.Min(cols.Length, colCap))));
        var c = constants;
        c.Active.Y = segCount;
        gpu.Upload(consts, MemoryMarshal.CreateReadOnlySpan(ref Unsafe.As<GpuEdgeConst, byte>(ref c), GpuEdgeConst.Size));
        var follow = constants.Screen.W > 0.5f;
        if (follow)
        {
            if (slopeBuf is null || segCount > slopeCap)
            {
                slopeCap = Math.Max(Round(segCount), slopeCap * 2);
                slopeBuf?.Dispose(); slopeView?.Dispose(); slopeUav?.Dispose();
                slopeBuf = gpu.Device.CreateBuffer((uint)(slopeCap * 16),
                    BindFlags.ShaderResource | BindFlags.UnorderedAccess, ResourceUsage.Default,
                    CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, 16u);
                slopeView = gpu.Device.CreateShaderResourceView(slopeBuf, null);
                slopeUav = gpu.Device.CreateUnorderedAccessView(slopeBuf, null);
            }
            gpu.CopyDepthForEdges(ghostDepth);
            ctx.CSSetShader(cs, null, 0);
            ctx.CSSetConstantBuffer(0, consts);
            ctx.CSSetShaderResource(0, segView!);
            ctx.CSSetShaderResource(2, gpu.EdgeDepthView);
            ctx.CSSetUnorderedAccessView(0, slopeUav!);
            ctx.Dispatch((uint)((segCount + 63) / 64), 1, 1);
            ctx.CSSetUnorderedAccessView(0, (ID3D11UnorderedAccessView?)null);
            ctx.CSSetShaderResource(2, (ID3D11ShaderResourceView?)null);
            ctx.CSSetShaderResource(0, (ID3D11ShaderResourceView?)null);
            ctx.CSSetConstantBuffer(0, (ID3D11Buffer?)null);
            ctx.CSSetShader((ID3D11ComputeShader?)null, null, 0);
        }

        ctx.OMSetRenderTargets(gpu.RenderTarget, ghostDepth ? gpu.GhostDepth : gpu.Depth);
        ctx.OMSetDepthStencilState(depthTest ? depthState : depthStateNoTest, 0);
        ctx.OMSetBlendState(blend);
        ctx.RSSetState(raster);
        ctx.RSSetViewport(new Vortice.Mathematics.Viewport
        {
            X = 0, Y = 0, Width = gpu.Width, Height = gpu.Height, MinDepth = 0, MaxDepth = 1,
        });
        ctx.IASetInputLayout(null!);
        ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        ctx.VSSetShader(vs, null, 0);
        ctx.PSSetShader(ps, null, 0);
        ctx.VSSetConstantBuffer(0, consts);
        ctx.PSSetConstantBuffer(0, consts);
        // The structured buffers are read in the vertex shader, so the pixel stage binds nothing.
        ctx.VSSetShaderResource(0, segView!);
        ctx.VSSetShaderResource(1, colView!);
        ctx.VSSetShaderResource(3, follow ? slopeView! : (ID3D11ShaderResourceView?)null);
        ctx.Draw((uint)(segCount * 12), 0);
        ctx.VSSetShaderResource(3, (ID3D11ShaderResourceView?)null);
    }

    private static int Round(int v)
    {
        var p = 16;
        while (p < v) p <<= 1;
        return p;
    }

    public void Dispose()
    {
        segBuf?.Dispose();
        segView?.Dispose();
        colBuf?.Dispose();
        colView?.Dispose();
        slopeBuf?.Dispose();
        slopeView?.Dispose();
        slopeUav?.Dispose();
        consts.Dispose();
        ps.Dispose();
        vs.Dispose();
        cs.Dispose();
        raster.Dispose();
        depthState.Dispose();
        depthStateNoTest.Dispose();
        blend.Dispose();
        segBuf = null; segView = null; colBuf = null; colView = null;
        slopeBuf = null; slopeView = null; slopeUav = null;
        boundSegs = null;
        boundPulls = null;
    }
}
