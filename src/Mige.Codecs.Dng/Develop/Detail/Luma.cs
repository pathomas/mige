using Mige.Core;

namespace Mige.Codecs.Dng.Develop.Detail;

/// <summary>
/// BT.601 full-range Y'CbCr planes of an RGB24 image: Y in 0..1, Cb and Cr centred on 0.
/// </summary>
public static class Luma
{
    public static (float[] Y, float[] Cb, float[] Cr) Split(DecodedImage image)
    {
        image.Validate();
        int width = image.Width;
        byte[] pixels = image.Pixels;
        var y = new float[width * image.Height];
        var cb = new float[y.Length];
        var cr = new float[y.Length];
        Parallel.For(0, image.Height, row =>
        {
            for (int n = row * width, end = n + width; n < end; n++)
            {
                double r = pixels[3 * n] / 255.0, g = pixels[3 * n + 1] / 255.0, b = pixels[3 * n + 2] / 255.0;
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
        int width = image.Width;
        byte[] pixels = image.Pixels;
        var y = new float[width * image.Height];
        Parallel.For(0, image.Height, row =>
        {
            for (int n = row * width, end = n + width; n < end; n++)
            {
                y[n] = Weigh(pixels[3 * n] / 255.0, pixels[3 * n + 1] / 255.0, pixels[3 * n + 2] / 255.0);
            }
        });
        return y;
    }

    /// <summary>The inverse of <see cref="Split"/>, rounded and clamped into a new image.</summary>
    public static DecodedImage Join(int width, int height, ReadOnlySpan<float> y, ReadOnlySpan<float> cb,
        ReadOnlySpan<float> cr) =>
        // Spans cannot cross into the row lambda.
        Join(width, height, y.ToArray(), cb.ToArray(), cr.ToArray());

    // Join without the copies, for callers that already hold arrays; they are only read.
    internal static DecodedImage Join(int width, int height, float[] y, float[] cb, float[] cr)
    {
        Plane.CheckLength(y.Length, width, height, nameof(y));
        Plane.CheckLength(cb.Length, width, height, nameof(cb));
        Plane.CheckLength(cr.Length, width, height, nameof(cr));

        var pixels = new byte[checked(y.Length * 3)];
        Parallel.For(0, height, row =>
        {
            for (int n = row * width, end = n + width; n < end; n++)
            {
                double l = y[n], u = cb[n], v = cr[n];
                pixels[3 * n] = ToByte(l + 1.402 * v);
                pixels[3 * n + 1] = ToByte(l - 0.344136 * u - 0.714136 * v);
                pixels[3 * n + 2] = ToByte(l + 1.772 * u);
            }
        });
        return new DecodedImage(width, height, pixels);
    }

    private static float Weigh(double r, double g, double b) => (float)(0.299 * r + 0.587 * g + 0.114 * b);

    private static byte ToByte(double value) =>
        (byte)Math.Clamp(Math.Round(value * 255, MidpointRounding.AwayFromZero), 0, 255);
}
