namespace Bk3D.ThreeD.Render;

// Frame supersampling: a frame is rasterised at SuperSample× the output size and box-filtered down
// into the output buffer, which is what the host presents. The factor is 1, 1.5 or 2: a 1.5× frame is
// the 1.5 × 1.5 box average, which the host asks for when a 2× frame costs more than the display can
// wait for — sharper edges than 1× for a little over half of the fill. Moving and settled frames
// behave the same; when the supersampled target would exceed MaxRasterPixels the frame stays at 1×
// and may use the FXAA fallback in Renderer.Fxaa.
public sealed partial class Renderer
{
    // Largest raster target the supersampled frame may use (colour + depth + stencil + ghost
    // buffers ≈ 14 bytes per raster pixel): 1080p × 2 and a 3542-wide view × 2 (15.0M) both fit, and
    // a full-screen 2560 × 1440 view at 2× (14.8M) fits too; 4K × 2 (33M) does not. Past the budget
    // for 2× the frame drops to 1.5×, and past that to 1×, which may use the FXAA fallback. The host
    // also drops a running gesture to 1.5× and then 1× when that gesture's frames turn out too slow
    // (ThreeDViewport.WatchGestureCost). BK3D_SS_CAP overrides the budget on a machine that would
    // rather have the cheapest drag.
    private static readonly long MaxRasterPixels =
        long.TryParse(Environment.GetEnvironmentVariable("BK3D_SS_CAP"), out var cap) && cap > 0
            ? cap
            : 16_000_000;

    private double _superSample = 1;
    // Active factor for the current size; workers receive it through CopyFrameState.
    private double _ss = 1;
    private int _outW = 1, _outH = 1;
    private uint[] _outPixels = new uint[1];

    /// <summary>Supersampling factor (1, 1.5 or 2) applied to frames that fit the raster budget.</summary>
    public double SuperSample
    {
        get => _superSample;
        set
        {
            var v = Math.Clamp(value, 1, 2);
            if (Math.Abs(v - _superSample) < 0.0005) return;
            _superSample = v;
            // A gesture flips this between frames, so it must not block the host's thread waiting
            // for a frame at the new size: the frame the pump already has is shown stretched for
            // one frame instead, which no gesture can see.
            if (!_isWorker) ApplySize(waitForFrame: false);
        }
    }

    private double EffectiveSuperSample(long outPixels)
    {
        if (_superSample <= 1) return 1;
        // The largest factor at or below the request that fits the budget: 2x, then 1.5x, then 1x.
        if (outPixels * 4 <= MaxRasterPixels) return Math.Min(_superSample, 2);
        if (outPixels * 2.25 <= MaxRasterPixels) return Math.Min(_superSample, 1.5);
        return 1;
    }

    /// <summary>Raster pixels for an output extent at a factor: rounded, so 1.5 stays whole pixels.</summary>
    private static int RasterSize(int output, double scale) =>
        scale <= 1 ? output : Math.Max(output, (int)Math.Round(output * scale));

    private void Downsample()
    {
        if (ReferenceEquals(_outPixels, _pixels)) return;
        var s = _ss;
        var sw = _width;
        var sh = _height;
        var ow = _outW;
        var oh = _outH;
        var src = _pixels;
        var dst = _outPixels;
        if (s <= 1.0001)
        {
            Array.Copy(src, dst, (long)ow * oh);
            return;
        }
        var two = Math.Abs(s - 2) < 0.001;
        // Rows are independent and this is the last serial pass of a frame: at 2x on a
        // 1600x900 view it costs 8 ms of the 18 ms that frame takes. Same threshold as FXAA,
        // because below it the pool costs more than the rows.
        void Row(int y)
        {
            var row = y * ow;
            for (var x = 0; x < ow; x++)
            {
                uint r, g, b, n;
                if (two)
                {
                    r = 0; g = 0; b = 0;
                    for (var j = 0; j < 2; j++)
                    {
                        var o = (y * 2 + j) * sw + x * 2;
                        for (var i = 0; i < 2; i++)
                        {
                            var p = src[o + i];
                            r += (p >> 16) & 255;
                            g += (p >> 8) & 255;
                            b += p & 255;
                        }
                    }
                    n = 4;
                }
                else
                {
                    // 1.5×: the source span starts at 1.5x and is 1.5 texels wide, so each axis
                    // covers one whole texel and the half of its neighbour — taps weighing 2:1 of
                    // nine, which is the same box filter 2× applies to its four samples.
                    var i0 = (3 * x) >> 1;
                    var i1 = Math.Min(i0 + 1, sw - 1);
                    var j0 = (3 * y) >> 1;
                    var j1 = Math.Min(j0 + 1, sh - 1);
                    var wx = (x & 1) == 0 ? 2u : 1u;
                    var wy = (y & 1) == 0 ? 2u : 1u;
                    var w00 = wx * wy;
                    var w01 = (3 - wx) * wy;
                    var w10 = wx * (3 - wy);
                    var w11 = (3 - wx) * (3 - wy);
                    var a0 = j0 * sw;
                    var a1 = j1 * sw;
                    var p00 = src[a0 + i0];
                    var p01 = src[a0 + i1];
                    var p10 = src[a1 + i0];
                    var p11 = src[a1 + i1];
                    r = (((p00 >> 16) & 255) * w00 + ((p01 >> 16) & 255) * w01
                        + ((p10 >> 16) & 255) * w10 + ((p11 >> 16) & 255) * w11);
                    g = (((p00 >> 8) & 255) * w00 + ((p01 >> 8) & 255) * w01
                        + ((p10 >> 8) & 255) * w10 + ((p11 >> 8) & 255) * w11);
                    b = ((p00 & 255) * w00 + (p01 & 255) * w01
                        + (p10 & 255) * w10 + (p11 & 255) * w11);
                    n = 9;
                }
                var half = n / 2;
                dst[row + x] = 0xFF000000u | (((r + half) / n) << 16) | (((g + half) / n) << 8) | ((b + half) / n);
            }
        }
        if ((long)ow * oh >= ParallelMinPixels)
            System.Threading.Tasks.Parallel.For(0, oh, Row);
        else
            for (var y = 0; y < oh; y++) Row(y);
    }
}
