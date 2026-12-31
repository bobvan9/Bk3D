// The vertex and constant-buffer layouts shared by the D3D11 passes. The matrices are copied out of
// Mat4.M unchanged, i.e. as the four column groups Bk3D stores, and the shader multiplies them
// column by column (MulColumns) rather than declaring them float4x4: which of M and M-transposed a
// float4x4 cbuffer member means is a packing default, and every axis-aligned view renders the same
// either way, so the mistake only shows up once the camera is rotated.

using System.Numerics;
using System.Runtime.InteropServices;

namespace Bk3D.ThreeD.Render;

/// <summary>One model vertex: position and normal. The face a triangle belongs to is no longer a
/// vertex attribute: GpuMeshPass uploads the vertices de-duplicated by (position, normal), and a
/// de-duplicated vertex is shared by triangles of different faces, so the face id comes from the
/// per-triangle table the pass binds as SV_PrimitiveID -> uTriFace instead.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct GpuVertex
{
    public float X, Y, Z;
    public float Nx, Ny, Nz;

    public const int Stride = 24;
}

/// <summary>One mesh face: linear base colour with its opacity (0 hidden, 1 opaque, in between a
/// ghost the pass blends over what is behind it), then the selection/hover tint and its mix.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct GpuFace
{
    public Vector4 Base;
    public Vector4 Tint;

    public const int Stride = 32;
}

/// <summary>The per-frame constants of the shaded pass.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct GpuFrame
{
    public fixed float Vp[16];
    public fixed float View[16];
    public Vector4 L1Ortho;
    public Vector4 L2Clip;
    public Vector4 ClipPlane;
    public Vector4 ClipPlane2;
    public Vector4 ClipPlane3;
    public Vector4 K1;
    public Vector4 K2;
    public Vector4 K3;
    public Vector4 K4;   // environment: sun lobe, hot lobe, scale, pad
    public Vector4 K5;   // environment sky radiance
    public Vector4 K6;   // environment ground radiance

    public const int Size = 304;

    /// <summary>Fills the matrices, the camera-fixed lights, the section plane and the material
    /// terms from the same constants the software rasteriser reads.</summary>
    public static GpuFrame From(Camera camera, double[]? clip)
    {
        var f = new GpuFrame();
        Copy(camera.ViewProj(), f.Vp);
        Copy(camera.View(), f.View);
        var l1 = Renderer.L1;
        var l2 = Renderer.L2;
        f.L1Ortho = new Vector4((float)l1[0], (float)l1[1], (float)l1[2], camera.Ortho ? 1 : 0);
        var count = clip != null ? Math.Min(3, clip.Length / 4) : 0;
        f.L2Clip = new Vector4((float)l2[0], (float)l2[1], (float)l2[2], count);
        f.ClipPlane = count > 0 ? At(clip!, 0) : Vector4.Zero;
        f.ClipPlane2 = count > 1 ? At(clip!, 1) : Vector4.Zero;
        f.ClipPlane3 = count > 2 ? At(clip!, 2) : Vector4.Zero;
        f.K1 = new Vector4((float)Renderer.AmbientK, (float)Renderer.HemiK, (float)Renderer.KeyK, (float)Renderer.FillK);
        f.K2 = new Vector4((float)Renderer.ContourK, (float)Renderer.Fresnel0, (float)Renderer.SheenK, (float)Renderer.GlintK);
        f.K3 = new Vector4((float)Renderer.TintSheenK, (float)Renderer.RimK, 0, 0);
        f.K4 = new Vector4((float)Renderer.EnvSunK, (float)Renderer.EnvHotK, (float)Renderer.EnvK, 0);
        f.K5 = new Vector4((float)Renderer.EnvSkyR, (float)Renderer.EnvSkyG, (float)Renderer.EnvSkyB, 0);
        f.K6 = new Vector4((float)Renderer.EnvGroundR, (float)Renderer.EnvGroundG, (float)Renderer.EnvGroundB, 0);
        return f;
    }

    private static Vector4 At(double[] clip, int plane)
    {
        var o = plane * 4;
        return new Vector4((float)clip[o], (float)clip[o + 1], (float)clip[o + 2], (float)clip[o + 3]);
    }

    // Vec.ToF32 allocates, and this runs once per frame.
    private static unsafe void Copy(Mat4 m, float* dst)
    {
        for (var i = 0; i < 16; i++) dst[i] = (float)m[i];
    }
}
