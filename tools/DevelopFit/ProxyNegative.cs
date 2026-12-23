using DngSharp.Dng.Sdk.Imaging;
using DngSharp.Dng.Sdk.Primitives;
using DngSharp.Dng.Sdk.Render;
using DngSharp.Dng.Sdk.Pixels;
using Mige.Core;

namespace Mige.DevelopFit;

/// <summary>
/// Downscaled negatives and references, so that fitting can render a file many times quickly.
/// Both sides drop the rows and columns left over at the bottom and right.
/// </summary>
public static class ProxyNegative
{
    /// <summary>
    /// The negative with its Stage 3 image box-averaged by <paramref name="factor"/>, at origin (0, 0).
    /// Everything else is shared with <paramref name="n"/>, so what is positioned in Stage 3 pixels (a
    /// gain map, masks) no longer lines up: a proxy render of such a file is only approximate.
    /// Returns <paramref name="n"/> itself for a factor of 1.
    /// </summary>
    public static PreparedNegative Downscale(PreparedNegative n, int factor)
    {
        ArgumentNullException.ThrowIfNull(n);
        ArgumentOutOfRangeException.ThrowIfLessThan(factor, 1);
        if (factor == 1) return n;

        SimpleImage source = n.Stage3;
        if (source.PixelType != PixelType.Float32)
            throw new NotSupportedException($"A proxy needs a Float32 Stage 3 image, not {source.PixelType}.");

        int width = (int)source.Bounds.W / factor;
        int height = (int)source.Bounds.H / factor;
        var target = new SimpleImage(new DngRect(0, 0, height, width), source.Planes, PixelType.Float32);
        int top = source.Bounds.T, left = source.Bounds.L;
        double samples = (double)factor * factor;

        Parallel.For(0, height, row =>
        {
            ReadOnlySpan<float> from = source.Buffer.AsTypedSpan<float>();
            Span<float> to = target.Buffer.AsTypedSpan<float>();
            for (uint plane = 0; plane < source.Planes; plane++)
            for (int col = 0; col < width; col++)
            {
                double sum = 0;
                for (int dy = 0; dy < factor; dy++)
                {
                    // Stage 3 is planar, so the samples of one row are adjacent.
                    int at = (int)(source.Buffer.OffsetBytes(top + row * factor + dy, left + col * factor, plane) / sizeof(float));
                    for (int dx = 0; dx < factor; dx++) sum += from[at + dx * (int)source.Buffer.ColStep];
                }

                to[(int)(target.Buffer.OffsetBytes(row, col, plane) / sizeof(float))] = (float)(sum / samples);
            }
        });

        return n.WithStage3(target);
    }

    /// <summary>
    /// The reference image box-averaged by <paramref name="factor"/>, rounding half up.
    /// Returns <paramref name="jpeg"/> itself for a factor of 1.
    /// </summary>
    public static DecodedImage DownscaleReference(DecodedImage jpeg, int factor)
    {
        ArgumentNullException.ThrowIfNull(jpeg);
        ArgumentOutOfRangeException.ThrowIfLessThan(factor, 1);
        jpeg.Validate();
        if (factor == 1) return jpeg;

        int width = jpeg.Width / factor;
        int height = jpeg.Height / factor;
        var pixels = new byte[width * height * 3];
        long samples = (long)factor * factor;

        Parallel.For(0, height, row =>
        {
            for (int i = 0; i < width * 3; i++)
            {
                int col = i / 3, channel = i % 3;
                long sum = 0;
                for (int dy = 0; dy < factor; dy++)
                for (int dx = 0; dx < factor; dx++)
                {
                    sum += jpeg.Pixels[((row * factor + dy) * jpeg.Width + col * factor + dx) * 3 + channel];
                }

                pixels[row * width * 3 + i] = (byte)((2 * sum + samples) / (2 * samples));
            }
        });

        return new DecodedImage(width, height, pixels);
    }
}
