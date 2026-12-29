// The D3D11 section-cap pass. The host hands the renderer the exact cut-face triangles from its
// section geometry, so the cap can be drawn like any other surface instead of running the software
// parity pass over the whole mesh. The triangles already lie on the cutting plane in world space
// and need only the same view-projection and depth mapping as the face pass; the fill is the flat
// cap colour, written after the ghost pass and before the edge overlay, with the same depth state
// and polygon bias the rasteriser uses.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Bk3D.ThreeD.Render;

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct GpuCapConst
{
    public fixed float Vp[16];
    public Vector4 Color;   // final sRGB bytes / 255, what the UNorm target stores

    public const int Size = 80;

    public static GpuCapConst From(Camera camera, double[] capSrgb)
    {
        var c = new GpuCapConst();
        var m = camera.ViewProj();
        for (var i = 0; i < 16; i++) c.Vp[i] = (float)m[i];
        var lin = Srgb.ToLinear(capSrgb);
        c.Color = new Vector4(
            Srgb.Encode(lin[0]) / 255f,
            Srgb.Encode(lin[1]) / 255f,
            Srgb.Encode(lin[2]) / 255f,
            1f);
        return c;
    }
}

internal sealed unsafe class GpuCapPass : IDisposable
{
    private const string Hlsl = """
        cbuffer U : register(b0)
        {
            // The view-projection as the four column groups Bk3D stores, see GpuTypes.
            float4 p0, p1, p2, p3;
            float4 uColor;
        };

        float4 MulColumns(float4 w, float4 g0, float4 g1, float4 g2, float4 g3)
        {
            return float4(
                dot(w, float4(g0.x, g1.x, g2.x, g3.x)),
                dot(w, float4(g0.y, g1.y, g2.y, g3.y)),
                dot(w, float4(g0.z, g1.z, g2.z, g3.z)),
                dot(w, float4(g0.w, g1.w, g2.w, g3.w)));
        }

        struct VIn
        {
            float3 p : POSITION;
        };

        struct VOut
        {
            float4 pos : SV_Position;
        };

        VOut VS_MAIN(VIn i)
        {
            VOut o;
            float4 w = float4(i.p, 1.0);
            o.pos = MulColumns(w, p0, p1, p2, p3);
            // The same GL-to-raster depth remap the face and edge passes apply.
            o.pos.z = 0.5 * (o.pos.z + o.pos.w);
            return o;
        }

        float4 PS_MAIN(VOut i) : SV_Target
        {
            return float4(uColor.rgb, 1.0);
        }
        """;

    private const int Stride = 12;

    private struct Slot
    {
        public ID3D11Buffer? Verts;
        public int VertCap;
        public float[]? Tris;
    }

    private readonly ID3D11VertexShader vs;
    private readonly ID3D11PixelShader ps;
    private readonly ID3D11InputLayout layout;
    private readonly ID3D11Buffer consts;
    private readonly ID3D11RasterizerState raster;
    private readonly ID3D11DepthStencilState depthState;
    private readonly Slot[] slots = new Slot[3];

    public GpuCapPass(GpuDevice gpu)
    {
        var device = gpu.Device;
        var vsCode = Compiler.Compile(Hlsl, "VS_MAIN", "cappass.hlsl", "vs_5_0", ShaderFlags.None, EffectFlags.None);
        var psCode = Compiler.Compile(Hlsl, "PS_MAIN", "cappass.hlsl", "ps_5_0", ShaderFlags.None, EffectFlags.None);
        vs = device.CreateVertexShader(vsCode.Span);
        ps = device.CreatePixelShader(psCode.Span);
        layout = device.CreateInputLayout(
            new[]
            {
                new InputElementDescription("POSITION", 0, Format.R32G32B32_Float,
                    offset: 0, slot: 0, slotClass: InputClassification.PerVertexData, stepRate: 0),
            },
            vsCode.Span);
        consts = device.CreateBuffer((uint)GpuCapConst.Size, BindFlags.ConstantBuffer, ResourceUsage.Dynamic,
            CpuAccessFlags.Write, ResourceOptionFlags.None, 0u);
        raster = device.CreateRasterizerState(new RasterizerDescription
        {
            FillMode = FillMode.Solid,
            CullMode = CullMode.None,
            FrontCounterClockwise = true,
            SlopeScaledDepthBias = 0f,
            DepthBias = (int)(Renderer.FacePolyOffset * (1 << 24)),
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
    }

    /// <summary>Draws the cap triangles over the current target, testing and writing depth.</summary>
    public void Render(GpuDevice gpu, float[] triangles, GpuCapConst constants)
    {
        Begin(gpu);
        DrawSlot(gpu, 0, triangles, constants);
    }

    /// <summary>Draws one cut-face group per active section plane, each in its palette colour.</summary>
    public void Render(GpuDevice gpu, IReadOnlyList<SectionCapGroup> groups, Camera camera, RenderTheme theme)
    {
        Begin(gpu);
        var count = Math.Min(groups.Count, slots.Length);
        for (var i = 0; i < count; i++)
        {
            var group = groups[i];
            if (group?.Triangles is not { Length: >= 9 } triangles) continue;
            DrawSlot(gpu, i, triangles, GpuCapConst.From(camera, SectionPalette.ColorOf(theme, group.Plane)));
        }
    }

    private void Begin(GpuDevice gpu)
    {
        var ctx = gpu.Context;
        ctx.OMSetRenderTargets(gpu.RenderTarget, gpu.Depth);
        ctx.OMSetDepthStencilState(depthState, 0);
        ctx.OMSetBlendState(null);
        ctx.RSSetState(raster);
        ctx.RSSetViewport(new Vortice.Mathematics.Viewport
        {
            X = 0, Y = 0, Width = gpu.Width, Height = gpu.Height, MinDepth = 0, MaxDepth = 1,
        });
        ctx.IASetInputLayout(layout);
        ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        ctx.VSSetShader(vs, null, 0);
        ctx.PSSetShader(ps, null, 0);
        ctx.VSSetConstantBuffer(0, consts);
        ctx.PSSetConstantBuffer(0, consts);
    }

    private void DrawSlot(GpuDevice gpu, int index, float[] triangles, GpuCapConst constants)
    {
        var count = triangles.Length - triangles.Length % 9;
        var vertices = count / 3;
        if (vertices < 3) return;
        ref var slot = ref slots[index];
        if (slot.Verts is null || vertices > slot.VertCap)
        {
            slot.VertCap = Math.Max(Round(vertices), slot.VertCap * 2);
            slot.Verts?.Dispose();
            slot.Verts = gpu.Device.CreateBuffer((uint)(slot.VertCap * Stride), BindFlags.VertexBuffer,
                ResourceUsage.Dynamic, CpuAccessFlags.Write, ResourceOptionFlags.None, 0u);
            slot.Tris = null;
        }
        if (!ReferenceEquals(slot.Tris, triangles))
        {
            gpu.Upload(slot.Verts!, MemoryMarshal.AsBytes(triangles.AsSpan(0, count)));
            slot.Tris = triangles;
        }
        var c = constants;
        gpu.Upload(consts, MemoryMarshal.CreateReadOnlySpan(ref Unsafe.As<GpuCapConst, byte>(ref c), GpuCapConst.Size));
        var ctx = gpu.Context;
        ctx.IASetVertexBuffers(0, new[] { slot.Verts! }, new uint[] { Stride }, new uint[] { 0 });
        ctx.Draw((uint)vertices, 0);
    }

    private static int Round(int v)
    {
        var p = 16;
        while (p < v) p <<= 1;
        return p;
    }

    public void Dispose()
    {
        for (var i = 0; i < slots.Length; i++)
        {
            slots[i].Verts?.Dispose();
            slots[i] = default;
        }
        layout.Dispose();
        ps.Dispose();
        vs.Dispose();
        consts.Dispose();
        raster.Dispose();
        depthState.Dispose();
    }
}
