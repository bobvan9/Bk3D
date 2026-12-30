// Mesh cache on disk for a single imported part.
//
// Tessellating a large import costs about a second, and the result depends only on the imported
// geometry, the mesh quality and the import's placement. The kernel keeps the last one in memory
// per builder, which does nothing across opens because every document gets a fresh builder; this
// keeps it across opens, keyed by the content the build was made from.

using System.Security.Cryptography;
using System.Text;
using Bk3D.Core;

namespace Bk3D.ThreeD.Kernel;

internal static class MeshDiskCache
{
    /// <summary>Bumped when the mesh layout or the way it is built changes: older files are never read.</summary>
    private const int Version = 1;
    private const string Folder = "StepMesh";
    private const long MaxTotalBytes = 1024L << 20;
    private const int MaxFiles = 24;
    private static readonly byte[] Magic = "BKMSH"u8.ToArray();

    private static string Directory_ =>
        Path.Combine(
            Environment.GetEnvironmentVariable("BK3D_DATA") ??
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Bk3D"),
            "Cache", Folder);

    /// <summary>Content digest of an import, or null where it cannot be named reliably.</summary>
    public static string? DigestOf(string? text, string? sourcePath)
    {
        try
        {
            byte[] hash;
            if (!string.IsNullOrEmpty(text)) hash = SHA256.HashData(Encoding.UTF8.GetBytes(text));
            else if (!string.IsNullOrWhiteSpace(sourcePath))
            {
                using var stream = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024);
                hash = SHA256.HashData(stream);
            }
            else return null;
            return Convert.ToHexString(hash);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    private static string FileFor(string key) => Path.Combine(Directory_, key + ".bv" + Version + ".mesh");

    public static bool TryLoad(string key, out ModelBuilder.MeshCache cache)
    {
        cache = new ModelBuilder.MeshCache();
        var path = FileFor(key);
        try
        {
            if (!File.Exists(path)) return false;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024);
            using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: false);
            var magic = reader.ReadBytes(Magic.Length);
            if (magic.Length != Magic.Length || !magic.AsSpan().SequenceEqual(Magic)) return Miss(path);
            if (reader.ReadInt32() != Version) return Miss(path);
            cache = ReadCache(reader);
            if (stream.Position != stream.Length) return Miss(path);
            return cache.Mesh != null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or EndOfStreamException or ArgumentException)
        {
            return Miss(path);
        }
    }

    public static void Save(string key, ModelBuilder.MeshCache cache)
    {
        if (cache.Mesh == null) return;
        string? temp = null;
        try
        {
            var dir = Directory_;
            System.IO.Directory.CreateDirectory(dir);
            var path = FileFor(key);
            temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024))
            using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: false))
            {
                writer.Write(Magic);
                writer.Write(Version);
                WriteCache(writer, cache);
            }
            File.Move(temp, path, true);
            temp = null;
            Prune(dir);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            Diagnostics.Report("3D mesh cache write skipped", e);
        }
        finally
        {
            if (temp != null)
            {
                try { File.Delete(temp); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    private static bool Miss(string path)
    {
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return false;
    }

    private static void Prune(string dir)
    {
        try
        {
            long total = 0;
            var files = new DirectoryInfo(dir).EnumerateFiles("*.mesh").OrderByDescending(f => f.LastWriteTimeUtc).ToList();
            for (var i = 0; i < files.Count; i++)
            {
                total += files[i].Length;
                if (i < MaxFiles && total <= MaxTotalBytes) continue;
                try { files[i].Delete(); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    // ---- binary layout ----

    private static void WriteCache(BinaryWriter w, ModelBuilder.MeshCache cache)
    {
        var m = cache.Mesh!;
        WriteFloats(w, m.Positions);
        WriteFloats(w, m.Normals);
        WriteUints(w, m.Indices);
        WriteFloats(w, m.VertexFace);
        WriteFloats(w, m.EdgePositions);
        WriteFloats(w, m.EdgeIds);
        WriteFloats(w, m.Vertices);
        WriteFloats(w, m.EdgePull);
        w.Write(m.ChordTolerance);
        w.Write(cache.Faces.Count);
        foreach (var f in cache.Faces)
        {
            w.Write(f.Name);
            w.Write(f.Type);
            WriteVec(w, f.Center);
            w.Write(f.Area);
            WriteOptVec(w, f.Normal);
            w.Write(f.Frame.HasValue);
            if (f.Frame is { } frame)
            {
                WriteVec(w, frame.O);
                WriteVec(w, frame.X);
                WriteVec(w, frame.Y);
                WriteVec(w, frame.N);
            }
            w.Write(f.Axis != null);
            if (f.Axis is { } axis)
            {
                WriteVec(w, axis.P);
                WriteVec(w, axis.D);
            }
            w.Write(f.Radius.HasValue);
            if (f.Radius is { } radius) w.Write(radius);
            w.Write(f.Feature);
            WriteBytesOpt(w, f.Color);
        }
        w.Write(cache.Edges.Count);
        foreach (var e in cache.Edges)
        {
            w.Write(e.Name);
            w.Write(e.Type);
            WriteVec(w, e.A);
            WriteVec(w, e.B);
            WriteVec(w, e.Mid);
            w.Write(e.Length);
            w.Write(e.Faces.Count);
            foreach (var fi in e.Faces) w.Write(fi);
            WriteOptVec(w, e.Dir);
            WriteOptVec(w, e.Center);
            WriteOptVec(w, e.Axis);
            w.Write(e.Radius.HasValue);
            if (e.Radius is { } radius) w.Write(radius);
        }
    }

    private static ModelBuilder.MeshCache ReadCache(BinaryReader r)
    {
        var cache = new ModelBuilder.MeshCache
        {
            Mesh = new MeshData
            {
                Positions = ReadFloats(r),
                Normals = ReadFloats(r),
                Indices = ReadUints(r),
                VertexFace = ReadFloats(r),
                EdgePositions = ReadFloats(r),
                EdgeIds = ReadFloats(r),
                Vertices = ReadFloats(r),
                EdgePull = ReadFloats(r),
                ChordTolerance = r.ReadDouble(),
            },
        };
        var faceCount = r.ReadInt32();
        if (faceCount < 0 || faceCount > 5_000_000) throw new EndOfStreamException();
        for (var i = 0; i < faceCount; i++)
        {
            var f = new FaceInfo { Name = r.ReadString(), Type = r.ReadString(), Center = ReadVec(r), Area = r.ReadDouble() };
            f.Normal = ReadOptVec(r);
            if (r.ReadBoolean())
            {
                var o = ReadVec(r);
                var x = ReadVec(r);
                var y = ReadVec(r);
                var n = ReadVec(r);
                f.Frame = new Frame(o, x, y, n);
            }
            if (r.ReadBoolean()) f.Axis = new AxisInfo { P = ReadVec(r), D = ReadVec(r) };
            if (r.ReadBoolean()) f.Radius = r.ReadDouble();
            f.Feature = r.ReadString();
            f.Color = ReadBytesOpt(r);
            cache.Faces.Add(f);
        }
        var edgeCount = r.ReadInt32();
        if (edgeCount < 0 || edgeCount > 5_000_000) throw new EndOfStreamException();
        for (var i = 0; i < edgeCount; i++)
        {
            var e = new EdgeInfo
            {
                Name = r.ReadString(),
                Type = r.ReadString(),
                A = ReadVec(r),
                B = ReadVec(r),
                Mid = ReadVec(r),
                Length = r.ReadDouble(),
            };
            var faces = r.ReadInt32();
            if (faces < 0 || faces > 5_000_000) throw new EndOfStreamException();
            for (var k = 0; k < faces; k++) e.Faces.Add(r.ReadInt32());
            e.Dir = ReadOptVec(r);
            e.Center = ReadOptVec(r);
            e.Axis = ReadOptVec(r);
            if (r.ReadBoolean()) e.Radius = r.ReadDouble();
            cache.Edges.Add(e);
        }
        return cache;
    }

    private static void WriteVec(BinaryWriter w, Vec3 v)
    {
        w.Write(v.X);
        w.Write(v.Y);
        w.Write(v.Z);
    }

    private static Vec3 ReadVec(BinaryReader r) => new(r.ReadDouble(), r.ReadDouble(), r.ReadDouble());

    private static void WriteOptVec(BinaryWriter w, Vec3? v)
    {
        w.Write(v.HasValue);
        if (v is { } value) WriteVec(w, value);
    }

    private static Vec3? ReadOptVec(BinaryReader r) => r.ReadBoolean() ? ReadVec(r) : null;

    private static void WriteFloats(BinaryWriter w, float[] a)
    {
        w.Write(a.Length);
        foreach (var v in a) w.Write(v);
    }

    private static float[] ReadFloats(BinaryReader r)
    {
        var n = r.ReadInt32();
        if (n < 0 || n > 40_000_000) throw new EndOfStreamException();
        var a = new float[n];
        for (var i = 0; i < n; i++) a[i] = r.ReadSingle();
        return a;
    }

    private static void WriteUints(BinaryWriter w, uint[] a)
    {
        w.Write(a.Length);
        foreach (var v in a) w.Write(v);
    }

    private static uint[] ReadUints(BinaryReader r)
    {
        var n = r.ReadInt32();
        if (n < 0 || n > 40_000_000) throw new EndOfStreamException();
        var a = new uint[n];
        for (var i = 0; i < n; i++) a[i] = r.ReadUInt32();
        return a;
    }

    private static void WriteBytesOpt(BinaryWriter w, byte[]? a)
    {
        w.Write(a != null);
        if (a == null) return;
        w.Write(a.Length);
        w.Write(a);
    }

    private static byte[]? ReadBytesOpt(BinaryReader r)
    {
        if (!r.ReadBoolean()) return null;
        var n = r.ReadInt32();
        if (n < 0 || n > 64) throw new EndOfStreamException();
        return r.ReadBytes(n);
    }
}
