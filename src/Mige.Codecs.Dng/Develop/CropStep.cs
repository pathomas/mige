using System.Globalization;
using Mige.Core;

namespace Mige.Codecs.Dng.Develop;

/// <summary>
/// Camera Raw's crop rectangle: fractions of the upright image, measured from its top-left.
/// The crop angle is not applied.
/// </summary>
public sealed class CropStep : IPostRenderStep
{
    private readonly double _top, _left, _bottom, _right;

    public CropStep(double top, double left, double bottom, double right)
    {
        static bool InRange(double v) => v >= 0 && v <= 1; // false for NaN too
        if (!InRange(top)) throw new ArgumentOutOfRangeException(nameof(top), top, "must be within 0..1");
        if (!InRange(left)) throw new ArgumentOutOfRangeException(nameof(left), left, "must be within 0..1");
        if (!InRange(bottom)) throw new ArgumentOutOfRangeException(nameof(bottom), bottom, "must be within 0..1");
        if (!InRange(right)) throw new ArgumentOutOfRangeException(nameof(right), right, "must be within 0..1");
        if (right <= left) throw new ArgumentOutOfRangeException(nameof(right), right, "must be greater than left");
        if (bottom <= top) throw new ArgumentOutOfRangeException(nameof(bottom), bottom, "must be greater than top");
        (_top, _left, _bottom, _right) = (top, left, bottom, right);
    }

    public string Name => "crop";

    /// <summary>The crop in <paramref name="s"/>, or null with a <paramref name="problem"/> when it is unusable.</summary>
    public static CropStep? TryCreate(DevelopSettings s, out string? problem)
    {
        problem = null;
        if (!Read(s, "CropTop", 0, out double top, ref problem) | !Read(s, "CropLeft", 0, out double left, ref problem)
            | !Read(s, "CropBottom", 1, out double bottom, ref problem) | !Read(s, "CropRight", 1, out double right, ref problem))
        {
            return null;
        }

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

    // A missing value is the full-frame default; a present one must be a finite number.
    private static bool Read(DevelopSettings s, string name, double fallback, out double value, ref string? problem)
    {
        value = fallback;
        if (s.GetString(name) is null) return true;
        if (s.TryGetDouble(name, out value) && double.IsFinite(value)) return true;
        problem = $"crop ignored: {name} is not a number";
        return false;
    }

    /// <summary>
    /// The pixels <see cref="Apply"/> keeps of an image of this size: columns <c>[X0, X1)</c> and rows
    /// <c>[Y0, Y1)</c>. Either range is empty when the crop is smaller than a pixel.
    /// </summary>
    public (int X0, int Y0, int X1, int Y1) PixelRect(int width, int height) =>
        (Px(_left, width), Px(_top, height), Px(_right, width), Px(_bottom, height));

    public DecodedImage Apply(DecodedImage image, Action<string> note)
    {
        var (x0, y0, x1, y1) = PixelRect(image.Width, image.Height);
        int w = x1 - x0, h = y1 - y0;
        if (w <= 0 || h <= 0)
        {
            note("crop ignored: smaller than one pixel");
            return image;
        }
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
