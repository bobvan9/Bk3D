// Per-frame stage timing for the interactive path, written to the file named by BK3D_PROF. It answers
// the one question the gesture summary cannot: which stage of a drag frame the milliseconds went to
// when two raster settings differ by a fraction of a millisecond per frame.
//
// The file gets one line per drawn frame; a drag of eighty frames is eighty lines, which a diff of two
// runs reads directly. Off by default: with no BK3D_PROF nothing here runs but a null check.

using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Bk3D.ThreeD.Render;

public sealed partial class Renderer
{
    private readonly string? _profPath =
        Environment.GetEnvironmentVariable("BK3D_PROF") is { Length: > 0 } p ? p : null;

    private readonly StringBuilder _profLine = new(160);

    /// <summary>Ticks spent in the overlay passes (<c>ov</c>) and in the readback that brings the frame
    /// back for the host (<c>rb</c>), cleared by the next frame.</summary>
    private long _profOverlayTicks, _profReadbackTicks;

    private static string Ticks(long t) =>
        (t * 1000.0 / Stopwatch.Frequency).ToString("F2", CultureInfo.InvariantCulture);

    /// <summary>Called at the end of a frame with the stage boundaries it measured, in ticks.</summary>
    private void RecordProfLocked(long start, long faces, long composite, long published)
    {
        if (_profPath is null || faces == 0) return;
        var f = Stopwatch.Frequency;
        double Ms(long a, long b) => (b - a) * 1000.0 / f;
        _profLine.Clear();
        _profLine.Append("prof ss=").Append(_ss)
            .Append(" raster=").Append(_width).Append('x').Append(_height)
            .Append(" faces=").Append(Ms(start, faces).ToString("F2", CultureInfo.InvariantCulture))
            .Append(" comp=").Append(Ms(faces, composite).ToString("F2", CultureInfo.InvariantCulture))
            .Append(" ov=").Append(Ticks(_profOverlayTicks))
            .Append(" rb=").Append(Ticks(_profReadbackTicks))
            .Append(" pub=").Append(Ms(composite, published).ToString("F2", CultureInfo.InvariantCulture))
            .Append(" total=").Append(Ms(start, published).ToString("F2", CultureInfo.InvariantCulture))
            .Append(" composited=").Append(GpuComposited ? 1 : 0)
            .Append(" gpuFxaa=").Append(WantsGpuFxaa() ? 1 : 0)
            .Append(" overlays=").Append(_lines.Count + _points.Count + _tris.Count);
        try { File.AppendAllText(_profPath, _profLine.Append('\n').ToString()); }
        catch (IOException) { /* a profiler must never break a frame */ }
    }
}
