using Mige.Codecs.Dng.Develop.Post;
using Mige.Core;

namespace Mige.Codecs.Dng.Develop.Detail;

/// <summary>
/// BT.601 full-range Y'CbCr planes of an 8-bit or 16-bit image: Y in 0..1, Cb and Cr centred on 0.
/// </summary>
public static class Luma
{
    public static (float[] Y, float[] Cb, float[] Cr) Split(DecodedImage image)
    {
        image.Validate();
        return image.BitDepth == 16
            ? SplitCore<ushort, Sample16>(image.Pixels16, image.Width, image.Height)
            : SplitCore<byte, Sample8>(image.Pixels, image.Width, image.Height);
    }

    private static (float[] Y, float[] Cb, float[] Cr) SplitCore<T, S>(T[] pixels, int width, int height)
        where T : unmanaged where S : struct, ISample<T>
    {
        var y = new float[width * height];
        var cb = new float[y.Length];
        var cr = new float[y.Length];
        Parallel.For(0, height, row =>
        {
            for (int n = row * width, end = n + width; n < end; n++)
            {
                double r = S.ToUnitDouble(pixels[3 * n]);
                double g = S.ToUnitDouble(pixels[3 * n + 1]);
                double b = S.ToUnitDouble(pixels[3 * n + 2]);
                y[n] = Weigh(r, g, b);
                cb[n] = (float)(-0.168736 * r - 0.331264 * g + 0.5 * b);
                cr[n] = (float)(0.5 * r - 0.418688 * g - 0.081312 * b);
            }
        });
        return (y, cb, cr);
    }

    /// <summary>The Y plane only.</summary>
    public static float[] Y(DecodedImage image)
    {
        image.Validate();
        return image.BitDepth == 16
            ? YCore<ushort, Sample16>(image.Pixels16, image.Width, image.Height)
            : YCore<byte, Sample8>(image.Pixels, image.Width, image.Height);
    }

    private static float[] YCore<T, S>(T[] pixels, int width, int height) where T : unmanaged where S : struct, ISample<T>
    {
        var y = new float[width * height];
        Parallel.For(0, height, row =>
        {
            for (int n = row * width, end = n + width; n < end; n++)
            {
                y[n] = Weigh(S.ToUnitDouble(pixels[3 * n]), S.ToUnitDouble(pixels[3 * n + 1]),
                    S.ToUnitDouble(pixels[3 * n + 2]));
            }
        });
        return y;
    }

    /// <summary>
    /// The inverse of <see cref="Split"/>, rounded and clamped into a new image of <paramref name="bitDepth"/> bits
    /// (8 or 16).
    /// </summary>
    public static DecodedImage Join(int width, int height, ReadOnlySpan<float> y, ReadOnlySpan<float> cb,
        ReadOnlySpan<float> cr, int bitDepth) =>
        // Spans cannot cross into the row lambda.
        Join(width, height, y.ToArray(), cb.ToArray(), cr.ToArray(), bitDepth);

    // Join without the copies, for callers that already hold arrays; they are only read.
    internal static DecodedImage Join(int width, int height, float[] y, float[] cb, float[] cr, int bitDepth)
    {
        Plane.CheckLength(y.Length, width, height, nameof(y));
        Plane.CheckLength(cb.Length, width, height, nameof(cb));
        Plane.CheckLength(cr.Length, width, height, nameof(cr));
        return bitDepth switch
        {
            8 => JoinCore<byte, Sample8>(width, height, y, cb, cr),
            16 => JoinCore<ushort, Sample16>(width, height, y, cb, cr),
            _ => throw new ArgumentOutOfRangeException(nameof(bitDepth), bitDepth, "The bit depth must be 8 or 16."),
        };
    }

    private static DecodedImage JoinCore<T, S>(int width, int height, float[] y, float[] cb, float[] cr)
        where T : unmanaged where S : struct, ISample<T>
    {
        var pixels = new T[checked(y.Length * 3)];
        Parallel.For(0, height, row =>
        {
            for (int n = row * width, end = n + width; n < end; n++)
            {
                double l = y[n], u = cb[n], v = cr[n];
                pixels[3 * n] = S.FromUnit(l + 1.402 * v);
                pixels[3 * n + 1] = S.FromUnit(l - 0.344136 * u - 0.714136 * v);
                pixels[3 * n + 2] = S.FromUnit(l + 1.772 * u);
            }
        });
        return S.Image(width, height, pixels);
    }

    private static float Weigh(double r, double g, double b) => (float)(0.299 * r + 0.587 * g + 0.114 * b);
}
