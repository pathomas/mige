using System.Runtime.InteropServices;
using DngSharp.Dng.Sdk.Imaging;

namespace Mige.Codecs.Dng;

/// <summary>
/// Makes a render with an HDR profile fit an SDR picture. In linear light, where such a render has values above white
/// (1), all three channels of a pixel are scaled so that the brightest one follows a curve: straight up to the knee,
/// then flatter and flatter, until the brightest value of the image is white.
/// </summary>
internal static class HdrRollOff
{
    private const double Knee = 0.8;

    /// <summary>Rolls off <paramref name="linear"/>, a Float32 image with three planes, in place.</summary>
    public static SimpleImage Apply(SimpleImage linear)
    {
        var tile = linear.GetTile(linear.Bounds);
        int width = (int)linear.Bounds.W, height = (int)linear.Bounds.H, step = (int)tile.ColStep;
        int Start(int row, uint plane) => (int)(tile.OffsetBytes(linear.Bounds.T + row, linear.Bounds.L, plane) / sizeof(float));

        var peaks = new float[height];
        Parallel.For(0, height, row =>
        {
            var samples = MemoryMarshal.Cast<byte, float>(tile.AsByteSpan());
            for (uint plane = 0; plane < 3; plane++)
            {
                for (int x = 0, i = Start(row, plane); x < width; x++, i += step)
                {
                    if (samples[i] > peaks[row] && float.IsFinite(samples[i])) peaks[row] = samples[i];
                }
            }
        });

        // The curve is g(t) = t (1 + t / T^2) / (1 + t), with t and T the value and the peak above the knee, in units
        // of the room from the knee to white. Its slope is 1 at the knee, it always rises, and g(T) = 1. At a peak of
        // white it is t itself. However high the peak, white keeps half of that room, so one hot pixel darkens nothing
        // by more than a tenth.
        double peak = peaks.Max();
        if (peak <= 1) return linear;
        const double Room = 1 - Knee;
        double top = (peak - Knee) / Room;
        Parallel.For(0, height, row =>
        {
            var samples = MemoryMarshal.Cast<byte, float>(tile.AsByteSpan());
            int r = Start(row, 0), g = Start(row, 1), b = Start(row, 2);
            for (int x = 0; x < width; x++, r += step, g += step, b += step)
            {
                double brightest = Math.Max(samples[r], Math.Max(samples[g], samples[b]));
                if (!(brightest > Knee) || !double.IsFinite(brightest)) continue;
                double t = (brightest - Knee) / Room;
                double scale = (Knee + Room * t * (1 + t / (top * top)) / (1 + t)) / brightest;
                samples[r] = (float)(samples[r] * scale);
                samples[g] = (float)(samples[g] * scale);
                samples[b] = (float)(samples[b] * scale);
            }
        });

        return linear;
    }
}
