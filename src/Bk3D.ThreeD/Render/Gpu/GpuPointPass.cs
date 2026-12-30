// The D3D11 point overlay: the small markers the renderer draws for an origin, a datum point or a
// measured vertex.
//
// Renderer.DrawPoints turns every point into one quad of `size` device pixels centred on it, pulls
// it towards the viewer by a flat depth bias, and keeps the fragment only where the interpolated
// corner coordinates put it inside the marker's style: a square keeps them all, a disc drops the
// corners outside the unit circle, a ring also drops the middle below 0.55. The vertex shader below
// expands the same quad from SV_VertexID, the pixel shader applies the same style test, and the
// colour is encoded the way Renderer.Pack stores it, so the composited frame is the frame the
// software path would have written.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Bk3D.ThreeD.Kernel;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;

namespace Bk3D.ThreeD.Render;

/// <summary>Per-frame constants of the point pass: the projection, the viewport metric and the section planes.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct GpuPointConst
{
    public fixed float Vp[16];
    /// <summary>Half width, half height, the device pixel scale and the depth bias.</summary>
    public Vector4 Screen;
    public Vector4 Clip;
    public Vector4 Clip2;
    public Vector4 Clip3;
    /// <summary>x: active section plane count; y: point count.</summary>
    public Vector4 Active;

    public const int Size = 144;

    public static GpuPointConst From(Camera camera, int width, int height, double dpr, double bias, double[]? clip)
    {
        var c = new GpuPointConst();
        var m = camera.ViewProj();
        for (var i = 0; i < 16; i++) c.Vp[i] = (float)m[i];
        c.Screen = new Vector4(width / 2f, height / 2f, (float)dpr, (float)bias);
        var count = clip != null ? Math.Min(3, clip.Length / 4) : 0;
        c.Clip = count > 0 ? At(clip!, 0) : Vector4.Zero;
        c.Clip2 = count > 1 ? At(clip!, 1) : Vector4.Zero;
        c.Clip3 = count > 2 ? At(clip!, 2) : Vector4.Zero;
        c.Active = new Vector4(count, 0, 0, 0);
        return c;
    }

    private static Vector4 At(double[] clip, int plane)
    {
        var o = plane * 4;
        return new Vector4((float)clip[o], (float)clip[o + 1], (float)clip[o + 2], (float)clip[o + 3]);
    }
}

internal sealed unsafe class GpuPointPass : IDisposable
{
    private const string Hlsl = """
        cbuffer U : register(b0)
        {
            float4 q0, q1, q2, q3;   // the view-projection as Bk3D stores it, see GpuTypes
            float4 uScreen;          // half width, half height, device pixel scale, depth bias
            float4 uClip, uClip2, uClip3;
            float4 uActive;          // x: active section plane count; y: point count
        };

        StructuredBuffer<float4> uPts : register(t0);    // xyz world, w unused
        StructuredBuffer<float4> uStyle : register(t1);  // x: size in CSS pixels, y: style 0 square 1 disc 2 ring
        StructuredBuffer<float4> uCols : register(t2);   // linear rgb, alpha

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
            float2 uv : UV;
            nointerpolation float4 col : COLOR;
            nointerpolation float4 style : STYLE;
        };

        // The two triangles of the quad: (0,1,2) = bottom-left, bottom-right, top-left and
        // (3,4,5) = top-left, bottom-right, top-right.
        float2 Corner(uint k)
        {
            if (k == 0) return float2(-1.0, -1.0);
            if (k == 1) return float2(1.0, -1.0);
            if (k == 2 || k == 3) return float2(-1.0, 1.0);
            if (k == 4) return float2(1.0, -1.0);
            return float2(1.0, 1.0);
        }

        // One quad per point: six vertices, two triangles of the four corners.
        VOut VS_MAIN(uint vid : SV_VertexID)
        {
            VOut o;
            uint i = vid / 6;
            float2 c = Corner(vid % 6);
            float4 p = uPts[i];
            float4 s = uStyle[i];
            float4 cp = MulColumns(float4(p.xyz, 1.0), q0, q1, q2, q3);
            if (cp.w <= 1e-9)
            {
                o.pos = float4(0, 0, 0, 1);
                o.wp = 0; o.uv = 0; o.col = float4(0, 0, 0, -1); o.style = 0;
                return o;
            }
            float size = s.x * uScreen.z;
            float4 q = cp;
            q.x += c.x * size * 0.5 / uScreen.x * cp.w;
            q.y += c.y * size * 0.5 / uScreen.y * cp.w;
            q.z -= uScreen.w * cp.w;
            o.pos = float4(q.x, q.y, 0.5 * (q.z + q.w), q.w);
            o.wp = p.xyz;
            o.uv = c;
            o.col = uCols[i];
            o.style = s;
            return o;
        }

        float Enc(float v)
        {
            if (v <= 0.0) return 0.0;
            if (v >= 1.0) return 1.0;
            return v <= 0.0031308 ? v * 12.92 : 1.055 * pow(v, 1.0 / 2.4) - 0.055;
        }

        float4 PS_MAIN(VOut i) : SV_Target
        {
            if (i.col.a < 0.0) discard;
            if (uActive.x > 0.5 && dot(i.wp, uClip.xyz) + uClip.w > 0.0) discard;
            if (uActive.x > 1.5 && dot(i.wp, uClip2.xyz) + uClip2.w > 0.0) discard;
            if (uActive.x > 2.5 && dot(i.wp, uClip3.xyz) + uClip3.w > 0.0) discard;
            float r = length(i.uv);
            int style = (int)(i.style.y + 0.5);
            if (style == 1 && r > 1.0) discard;
            if (style == 2 && (r > 1.0 || r < 0.55)) discard;
            return float4(Enc(i.col.r), Enc(i.col.g), Enc(i.col.b), i.col.a);
        }
        """;

    private readonly ID3D11VertexShader vs;
    private readonly ID3D11PixelShader ps;
    private readonly ID3D11Buffer consts;
    private readonly ID3D11RasterizerState raster;
    private readonly ID3D11DepthStencilState depthState;
    private readonly ID3D11DepthStencilState depthStateNoTest;
    private readonly ID3D11BlendState blend;
    private ID3D11Buffer? ptBuf;
    private ID3D11ShaderResourceView? ptView;
    private ID3D11Buffer? styleBuf;
    private ID3D11ShaderResourceView? styleView;
    private ID3D11Buffer? colBuf;
    private ID3D11ShaderResourceView? colView;
    private int cap;
    private float[]? boundPts;
    private float[]? boundStyle;
    private Vector4[] ptScratch = Array.Empty<Vector4>();
    private Vector4[] styleScratch = Array.Empty<Vector4>();

    public GpuPointPass(GpuDevice gpu)
    {
        var device = gpu.Device;
        var vsCode = Compiler.Compile(Hlsl, "VS_MAIN", "pointpass.hlsl", "vs_5_0", ShaderFlags.None, EffectFlags.None);
        var psCode = Compiler.Compile(Hlsl, "PS_MAIN", "pointpass.hlsl", "ps_5_0", ShaderFlags.None, EffectFlags.None);
        vs = device.CreateVertexShader(vsCode.Span);
        ps = device.CreatePixelShader(psCode.Span);
        consts = device.CreateBuffer((uint)GpuPointConst.Size, BindFlags.ConstantBuffer, ResourceUsage.Dynamic,
            CpuAccessFlags.Write, ResourceOptionFlags.None, 0u);
        raster = device.CreateRasterizerState(new RasterizerDescription
        {
            FillMode = FillMode.Solid,
            CullMode = CullMode.None,
            FrontCounterClockwise = true,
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
        depthStateNoTest = device.CreateDepthStencilState(new DepthStencilDescription
        {
            DepthEnable = false,
            DepthWriteMask = DepthWriteMask.All,
            DepthFunc = ComparisonFunction.Always,
            StencilEnable = false,
        });
        blend = device.CreateBlendState(
            new BlendDescription(Blend.SourceAlpha, Blend.InverseSourceAlpha, Blend.Zero, Blend.One));
    }

    /// <summary>Draws every point of <paramref name="positions"/> with its size and style from
    /// <paramref name="sizeStyle"/> and its colour from <paramref name="cols"/> over the frame the face
    /// and edge passes left. <paramref name="cols"/> is linear rgb with alpha in w, one record per point.</summary>
    public void Render(GpuDevice gpu, float[] positions, float[] sizeStyle, Vector4[] cols, int count,
        GpuPointConst constants, bool depthTest = true)
    {
        if (count == 0 || positions.Length < 3) return;
        var ctx = gpu.Context;
        if (ptBuf is null || count > cap)
        {
            cap = Math.Max(Round(count), cap * 2);
            ptBuf?.Dispose(); ptView?.Dispose();
            styleBuf?.Dispose(); styleView?.Dispose();
            colBuf?.Dispose(); colView?.Dispose();
            ptBuf = gpu.Structured(cap);
            ptView = gpu.Device.CreateShaderResourceView(ptBuf, null);
            styleBuf = gpu.Structured(cap);
            styleView = gpu.Device.CreateShaderResourceView(styleBuf, null);
            colBuf = gpu.Structured(cap);
            colView = gpu.Device.CreateShaderResourceView(colBuf, null);
            boundPts = null;
            boundStyle = null;
        }
        // Points and their sizes are batch data that outlives a frame, so a reference match skips the
        // upload; colours change with the selection and are uploaded every frame.
        if (!ReferenceEquals(boundPts, positions))
        {
            if (ptScratch.Length < count) ptScratch = new Vector4[Math.Max(count, 16)];
            for (var i = 0; i < count; i++)
                ptScratch[i] = new Vector4(positions[i * 3], positions[i * 3 + 1], positions[i * 3 + 2], 0);
            gpu.Upload(ptBuf!, MemoryMarshal.AsBytes(ptScratch.AsSpan(0, count)));
            boundPts = positions;
        }
        if (!ReferenceEquals(boundStyle, sizeStyle))
        {
            if (styleScratch.Length < count) styleScratch = new Vector4[Math.Max(count, 16)];
            for (var i = 0; i < count; i++)
            {
                var o = i * 2;
                var size = o < sizeStyle.Length ? sizeStyle[o] : 6;
                var style = o + 1 < sizeStyle.Length ? sizeStyle[o + 1] : 0;
                styleScratch[i] = new Vector4(size, style, 0, 0);
            }
            gpu.Upload(styleBuf!, MemoryMarshal.AsBytes(styleScratch.AsSpan(0, count)));
            boundStyle = sizeStyle;
        }
        gpu.Upload(colBuf!, MemoryMarshal.AsBytes(cols.AsSpan(0, Math.Min(cols.Length, cap))));
        var c = constants;
        c.Active.Y = count;
        gpu.Upload(consts, MemoryMarshal.CreateReadOnlySpan(ref Unsafe.As<GpuPointConst, byte>(ref c), GpuPointConst.Size));
        ctx.OMSetRenderTargets(gpu.RenderTarget, gpu.Depth);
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
        ctx.VSSetShaderResource(0, ptView!);
        ctx.VSSetShaderResource(1, styleView!);
        ctx.VSSetShaderResource(2, colView!);
        ctx.Draw((uint)(count * 6), 0);
        ctx.VSSetShaderResource(0, (ID3D11ShaderResourceView?)null);
        ctx.VSSetShaderResource(1, (ID3D11ShaderResourceView?)null);
        ctx.VSSetShaderResource(2, (ID3D11ShaderResourceView?)null);
    }

    private static int Round(int v)
    {
        var p = 16;
        while (p < v) p <<= 1;
        return p;
    }

    public void Dispose()
    {
        ptBuf?.Dispose(); ptView?.Dispose();
        styleBuf?.Dispose(); styleView?.Dispose();
        colBuf?.Dispose(); colView?.Dispose();
        consts.Dispose();
        ps.Dispose();
        vs.Dispose();
        raster.Dispose();
        depthState.Dispose();
        depthStateNoTest.Dispose();
        blend.Dispose();
        ptBuf = null; ptView = null; styleBuf = null; styleView = null; colBuf = null; colView = null;
        boundPts = null;
        boundStyle = null;
    }
}
