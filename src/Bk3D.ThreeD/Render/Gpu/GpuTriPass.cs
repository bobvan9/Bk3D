// The D3D11 translucent triangle overlay: the flat fills the host adds over the model, which are the
// PMI callout backs, the section's hovered and selected face fills and the datum plane preview.
//
// Renderer.DrawTriBatch draws them with vertex colours, no shading, no depth write, and an alpha
// blend it performs in linear light: StorePixel decodes the destination byte, mixes, and encodes the
// result. A fixed-function blend on the colour target would mix the encoded bytes instead, which on a
// bright fill over a dark background is tens of levels away from what the rasteriser draws. So the
// pass copies the target once into a shader-readable texture, reads the destination from it, mixes in
// linear light and writes the encoded result over the pixel with blending off.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Bk3D.ThreeD.Kernel;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;

namespace Bk3D.ThreeD.Render;

/// <summary>Per-frame constants of the triangle pass: the projection and the viewport metric.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct GpuTriConst
{
    public fixed float Vp[16];
    /// <summary>Half width, half height, unused, unused.</summary>
    public Vector4 Screen;

    public const int Size = 80;

    public static GpuTriConst From(Camera camera, int width, int height)
    {
        var c = new GpuTriConst();
        var m = camera.ViewProj();
        for (var i = 0; i < 16; i++) c.Vp[i] = (float)m[i];
        c.Screen = new Vector4(width / 2f, height / 2f, 0, 0);
        return c;
    }
}

internal sealed unsafe class GpuTriPass : IDisposable
{
    private const string Hlsl = """
        cbuffer U : register(b0)
        {
            float4 q0, q1, q2, q3;   // the view-projection as Bk3D stores it, see GpuTypes
            float4 uScreen;          // half width, half height
        };

        StructuredBuffer<float4> uPos : register(t0);   // xyz world, one record per vertex
        StructuredBuffer<float4> uCol : register(t1);   // linear rgb, alpha, one record per vertex
        Texture2D<float4> uDst : register(t2);          // the target as it stands, sRGB encoded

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
            float4 col : COLOR;
        };

        VOut VS_MAIN(uint vid : SV_VertexID)
        {
            VOut o;
            float4 p = uPos[vid];
            float4 cp = MulColumns(float4(p.xyz, 1.0), q0, q1, q2, q3);
            o.pos = float4(cp.x, cp.y, 0.5 * (cp.z + cp.w), cp.w);
            o.col = uCol[vid];
            return o;
        }

        // Srgb. ToLinear / Srgb.Encode, the same curves StorePixel mixes with.
        float Dec(float v)
        {
            if (v <= 0.0) return 0.0;
            if (v >= 1.0) return 1.0;
            return v <= 0.04045 ? v / 12.92 : pow((v + 0.055) / 1.055, 2.4);
        }

        float Enc(float v)
        {
            if (v <= 0.0) return 0.0;
            if (v >= 1.0) return 1.0;
            return v <= 0.0031308 ? v * 12.92 : 1.055 * pow(v, 1.0 / 2.4) - 0.055;
        }

        float4 PS_MAIN(VOut i) : SV_Target
        {
            float4 d = uDst.Load(int3((int2)i.pos.xy, 0));
            float inv = 1.0 - i.col.a;
            float3 c = i.col.rgb * i.col.a +
                float3(Dec(d.r), Dec(d.g), Dec(d.b)) * inv;
            return float4(Enc(c.r), Enc(c.g), Enc(c.b), 1.0);
        }
        """;

    private readonly ID3D11VertexShader vs;
    private readonly ID3D11PixelShader ps;
    private readonly ID3D11Buffer consts;
    private readonly ID3D11RasterizerState raster;
    private readonly ID3D11DepthStencilState depthTested;
    private readonly ID3D11DepthStencilState depthAlways;
    private readonly ID3D11BlendState opaque;
    private ID3D11Buffer? posBuf;
    private ID3D11ShaderResourceView? posView;
    private ID3D11Buffer? colBuf;
    private ID3D11ShaderResourceView? colView;
    private int cap;
    private float[]? boundPos;
    private Vector4[] posScratch = Array.Empty<Vector4>();

    public GpuTriPass(GpuDevice gpu)
    {
        var device = gpu.Device;
        var vsCode = Compiler.Compile(Hlsl, "VS_MAIN", "tripass.hlsl", "vs_5_0", ShaderFlags.None, EffectFlags.None);
        var psCode = Compiler.Compile(Hlsl, "PS_MAIN", "tripass.hlsl", "ps_5_0", ShaderFlags.None, EffectFlags.None);
        vs = device.CreateVertexShader(vsCode.Span);
        ps = device.CreatePixelShader(psCode.Span);
        consts = device.CreateBuffer((uint)GpuTriConst.Size, BindFlags.ConstantBuffer, ResourceUsage.Dynamic,
            CpuAccessFlags.Write, ResourceOptionFlags.None, 0u);
        raster = device.CreateRasterizerState(new RasterizerDescription
        {
            FillMode = FillMode.Solid,
            CullMode = CullMode.None,
            FrontCounterClockwise = true,
            DepthClipEnable = true,
            ScissorEnable = false,
        });
        // DrawSoftware draws the depth-tested batches with the depth mask off, then turns the test off
        // for the always-on-top ones without turning the mask back on.
        depthTested = device.CreateDepthStencilState(new DepthStencilDescription
        {
            DepthEnable = true,
            DepthWriteMask = DepthWriteMask.Zero,
            DepthFunc = ComparisonFunction.LessEqual,
            StencilEnable = false,
        });
        depthAlways = device.CreateDepthStencilState(new DepthStencilDescription
        {
            DepthEnable = false,
            DepthWriteMask = DepthWriteMask.Zero,
            DepthFunc = ComparisonFunction.Always,
            StencilEnable = false,
        });
        // The blend is the pixel shader's own, in linear light, so the fixed-function one is off.
        opaque = device.CreateBlendState(new BlendDescription(Blend.One, Blend.Zero, Blend.One, Blend.Zero));
    }

    /// <summary>Draws the triangles of <paramref name="positions"/> (three vertices each) with the
    /// vertex colours of <paramref name="cols"/> (linear rgb, alpha) over the target, mixing in linear
    /// light the way DrawTriBatch does. <paramref name="depthTest"/> false is a batch with "always"
    /// depth, which DrawSoftware draws with the test off.</summary>
    public void Render(GpuDevice gpu, float[] positions, Vector4[] cols, int vertices, GpuTriConst constants, bool depthTest)
    {
        if (vertices < 3 || positions.Length < 9) return;
        var ctx = gpu.Context;
        if (posBuf is null || vertices > cap)
        {
            cap = Math.Max(Round(vertices), cap * 2);
            posBuf?.Dispose(); posView?.Dispose();
            colBuf?.Dispose(); colView?.Dispose();
            posBuf = gpu.Structured(cap);
            posView = gpu.Device.CreateShaderResourceView(posBuf, null);
            colBuf = gpu.Structured(cap);
            colView = gpu.Device.CreateShaderResourceView(colBuf, null);
            boundPos = null;
        }
        if (!ReferenceEquals(boundPos, positions))
        {
            if (posScratch.Length < vertices) posScratch = new Vector4[Math.Max(vertices, 64)];
            for (var i = 0; i < vertices; i++)
                posScratch[i] = new Vector4(positions[i * 3], positions[i * 3 + 1], positions[i * 3 + 2], 0);
            gpu.Upload(posBuf!, MemoryMarshal.AsBytes(posScratch.AsSpan(0, vertices)));
            boundPos = positions;
        }
        gpu.Upload(colBuf!, MemoryMarshal.AsBytes(cols.AsSpan(0, Math.Min(cols.Length, cap))));
        var c = constants;
        gpu.Upload(consts, MemoryMarshal.CreateReadOnlySpan(ref Unsafe.As<GpuTriConst, byte>(ref c), GpuTriConst.Size));
        var dst = gpu.SnapshotTarget();
        ctx.OMSetRenderTargets(gpu.RenderTarget, gpu.Depth);
        ctx.OMSetDepthStencilState(depthTest ? depthTested : depthAlways, 0);
        ctx.OMSetBlendState(opaque);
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
        ctx.VSSetShaderResource(0, posView!);
        ctx.VSSetShaderResource(1, colView!);
        ctx.PSSetShaderResource(2, dst);
        ctx.Draw((uint)(vertices / 3 * 3), 0);
        ctx.VSSetShaderResource(0, (ID3D11ShaderResourceView?)null);
        ctx.VSSetShaderResource(1, (ID3D11ShaderResourceView?)null);
        ctx.PSSetShaderResource(2, (ID3D11ShaderResourceView?)null);
    }

    private static int Round(int v)
    {
        var p = 16;
        while (p < v) p <<= 1;
        return p;
    }

    public void Dispose()
    {
        posBuf?.Dispose(); posView?.Dispose();
        colBuf?.Dispose(); colView?.Dispose();
        consts.Dispose();
        ps.Dispose();
        vs.Dispose();
        raster.Dispose();
        depthTested.Dispose();
        depthAlways.Dispose();
        opaque.Dispose();
        posBuf = null; posView = null; colBuf = null; colView = null;
        boundPos = null;
    }
}
