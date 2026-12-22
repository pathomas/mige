using System.Globalization;
using Mige.Core;

namespace Mige.Codecs.Dng.Develop;

/// <summary>
/// Camera Raw's crop rectangle: fractions of the upright image, measured from its top-left.
/// The crop angle is not applied.
/// </summary>
public sealed class CropStep(double top, double left, double bottom, double right) : IPostRenderStep
{
    public string Name => "crop";

    /// <summary>The crop in <paramref name="s"/>, or null with a <paramref name="problem"/> when it is unusable.</summary>
    public static CropStep? TryCreate(DevelopSettings s, out string? problem)
    {
        double top = s.GetDouble("CropTop", 0);
        double left = s.GetDouble("CropLeft", 0);
        double bottom = s.GetDouble("CropBottom", 1);
        double right = s.GetDouble("CropRight", 1);

        static bool InRange(double v) => v >= 0 && v <= 1; // false for NaN too
        if (!InRange(top) || !InRange(left) || !InRange(bottom) || !InRange(right) || right <= left || bottom <= top)
        {
            problem = string.Create(CultureInfo.InvariantCulture,
                $"crop ignored: invalid rectangle (top {top}, left {left}, bottom {bottom}, right {right})");
            return null;
        }

        problem = null;
        return new CropStep(top, left, bottom, right);
    }

    public DecodedImage Apply(DecodedImage image)
    {
        int x0 = Px(left, image.Width), x1 = Px(right, image.Width);
        int y0 = Px(top, image.Height), y1 = Px(bottom, image.Height);
        int w = x1 - x0, h = y1 - y0;
        if (w <= 0 || h <= 0) return image;
        if (w == image.Width && h == image.Height) return image;

        var pixels = new byte[checked(w * h * 3)];
        for (int y = 0; y < h; y++)
        {
            Buffer.BlockCopy(image.Pixels, ((y0 + y) * image.Width + x0) * 3, pixels, y * w * 3, w * 3);
        }

        return new DecodedImage(w, h, pixels);
    }

    private static int Px(double fraction, int size) =>
        (int)Math.Round(fraction * size, MidpointRounding.AwayFromZero);
}
