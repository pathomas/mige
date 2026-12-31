using System.Globalization;
using Mige.Codecs.Dng.Develop.Post;
using Mige.Core;

namespace Mige.Codecs.Dng.Develop;

/// <summary>
/// Camera Raw's crop rectangle: fractions of the upright image, measured from its top-left, and its crop
/// angle. With an angle, <c>CropLeft</c>/<c>CropTop</c> and <c>CropRight</c>/<c>CropBottom</c> are still the
/// top-left and bottom-right corners of the crop, and the crop is the rectangle between them whose sides are
/// turned by the angle (its width runs along (cos, sin) in the image, y down), so a positive angle turns the
/// content counter-clockwise on screen. The output has that rectangle's size, not the straight crop's:
/// width <c>dx cos + dy sin</c>, height <c>dy cos - dx sin</c> for a diagonal (dx, dy), each rounded down. The
/// size and the sign are from Camera Raw 19.1's export of the middle half of a 6000x4000 file at -10 degrees,
/// which is 2607x2490 (2607.1 and 2490.6 before rounding).
/// </summary>
public sealed class CropStep : IPostRenderStep
{
    private const double MaxAngle = 45;

    private readonly double _top, _left, _bottom, _right;

    public CropStep(double top, double left, double bottom, double right, double angleDegrees = 0)
    {
        static bool InRange(double v) => v >= 0 && v <= 1; // false for NaN too
        if (!InRange(top)) throw new ArgumentOutOfRangeException(nameof(top), top, "must be within 0..1");
        if (!InRange(left)) throw new ArgumentOutOfRangeException(nameof(left), left, "must be within 0..1");
        if (!InRange(bottom)) throw new ArgumentOutOfRangeException(nameof(bottom), bottom, "must be within 0..1");
        if (!InRange(right)) throw new ArgumentOutOfRangeException(nameof(right), right, "must be within 0..1");
        if (right <= left) throw new ArgumentOutOfRangeException(nameof(right), right, "must be greater than left");
        if (bottom <= top) throw new ArgumentOutOfRangeException(nameof(bottom), bottom, "must be greater than top");
        if (!IsValidAngle(angleDegrees)) throw new ArgumentOutOfRangeException(nameof(angleDegrees), angleDegrees, "must be within -45..45");
        (_top, _left, _bottom, _right) = (top, left, bottom, right);
        AngleDegrees = angleDegrees;
    }

    public string Name => "crop";

    public double AngleDegrees { get; }

    private static bool IsValidAngle(double degrees) => degrees >= -MaxAngle && degrees <= MaxAngle; // false for NaN

    /// <summary>
    /// The crop in <paramref name="s"/>, or null with a <paramref name="problem"/> when it is unusable. An unusable
    /// <c>CropAngle</c> gives the straight crop, with a <paramref name="problem"/> saying so.
    /// </summary>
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

        double angle = ReadAngle(s, out problem);
        return new CropStep(top, left, bottom, right, angle);
    }

    /// <summary>The <c>CropAngle</c> in <paramref name="s"/>; 0 when absent, or with a <paramref name="problem"/> when unusable.</summary>
    internal static double ReadAngle(DevelopSettings s, out string? problem)
    {
        problem = null;
        if (s.GetString("CropAngle") is not { } text) return 0;
        if (!s.TryGetDouble("CropAngle", out double angle) || double.IsNaN(angle))
        {
            problem = $"crop angle ignored: '{text}' is not a number";
            return 0;
        }

        if (IsValidAngle(angle)) return angle;
        problem = $"crop angle ignored: {text} is outside -45..45";
        return 0;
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

    /// <summary>
    /// The size <see cref="Apply"/> gives an image of this size: the straight crop's without an angle, the turned
    /// rectangle's with one. The image's own size when the crop is smaller than a pixel, and the straight crop's
    /// when the angle leaves the rectangle no area.
    /// </summary>
    public (int Width, int Height) OutputSize(int width, int height)
    {
        var (x0, y0, x1, y1) = PixelRect(width, height);
        if (x1 - x0 <= 0 || y1 - y0 <= 0) return (width, height);
        return IsTurned && TurnedSize(width, height) is { Width: > 0, Height: > 0 } turned ? turned : (x1 - x0, y1 - y0);
    }

    private bool IsTurned => Math.Abs(AngleDegrees * Math.PI / 180) >= 1e-9;

    // The crop's diagonal, from its top-left to its bottom-right corner, in axes turned by the angle.
    private (int Width, int Height) TurnedSize(int width, int height)
    {
        double theta = AngleDegrees * Math.PI / 180, cos = Math.Cos(theta), sin = Math.Sin(theta);
        double dx = (_right - _left) * width, dy = (_bottom - _top) * height;
        // Rounded down, as Camera Raw's export is; the margin keeps a whole number that came out a hair short.
        return ((int)Math.Floor(dx * cos + dy * sin + 1e-6), (int)Math.Floor(dy * cos - dx * sin + 1e-6));
    }

    public DecodedImage Apply(DecodedImage image, Action<string> note)
    {
        var (x0, y0, x1, y1) = PixelRect(image.Width, image.Height);
        int w = x1 - x0, h = y1 - y0;
        if (w <= 0 || h <= 0)
        {
            note("crop ignored: smaller than one pixel");
            return image;
        }

        if (IsTurned)
        {
            var (tw, th) = TurnedSize(image.Width, image.Height);
            if (tw > 0 && th > 0)
            {
                double theta = AngleDegrees * Math.PI / 180;
                double cx = (_left + _right) / 2 * image.Width, cy = (_top + _bottom) / 2 * image.Height;
                return image.BitDepth == 16
                    ? Rotated<ushort, Sample16>(image.Pixels16, image.Width, image.Height, cx, cy, tw, th, theta, note)
                    : Rotated<byte, Sample8>(image.Pixels, image.Width, image.Height, cx, cy, tw, th, theta, note);
            }

            note(string.Create(CultureInfo.InvariantCulture, $"crop angle ignored: the crop has no area at {AngleDegrees} degrees"));
        }

        if (w == image.Width && h == image.Height) return image;
        return image.BitDepth == 16
            ? Straight<ushort, Sample16>(image.Pixels16, image.Width, x0, y0, w, h)
            : Straight<byte, Sample8>(image.Pixels, image.Width, x0, y0, w, h);
    }

    // Offsets count samples, not bytes: twice the samples of a large 16-bit image would not fit an int.
    private static DecodedImage Straight<T, S>(T[] source, int sourceWidth, int x0, int y0, int w, int h)
        where T : unmanaged where S : struct, ISample<T>
    {
        var pixels = new T[checked(w * h * 3)];
        for (int y = 0; y < h; y++)
        {
            source.AsSpan(((y0 + y) * sourceWidth + x0) * 3, w * 3).CopyTo(pixels.AsSpan(y * w * 3));
        }

        return S.Image(w, h, pixels);
    }

    // Output pixel (u, v) of a w x h output is d = (u + 0.5 - w / 2, v + 0.5 - h / 2) from its centre and samples
    // the source at c + [[cos, -sin], [sin, cos]] d, where c is the crop's centre: bilinear on pixel centres,
    // clamped to the edge.
    private static DecodedImage Rotated<T, S>(T[] source, int width, int height, double cx, double cy, int w, int h,
        double theta, Action<string> note)
        where T : unmanaged where S : struct, ISample<T>
    {
        double cos = Math.Cos(theta), sin = Math.Sin(theta);

        (double X, double Y) Source(int u, int v)
        {
            double du = u + 0.5 - w / 2.0, dv = v + 0.5 - h / 2.0;
            return (cx + cos * du - sin * dv, cy + sin * du + cos * dv);
        }

        // The source of the output is a rectangle too, so its corners reach furthest.
        bool Outside((double X, double Y) s) => s.X < -1 || s.Y < -1 || s.X > width + 1 || s.Y > height + 1;
        if (Outside(Source(0, 0)) || Outside(Source(w - 1, 0)) || Outside(Source(0, h - 1)) || Outside(Source(w - 1, h - 1)))
        {
            note("crop extends outside the rotated image; edges repeated");
        }

        var pixels = new T[checked(w * h * 3)];
        Parallel.For(0, h, v =>
        {
            for (int u = 0; u < w; u++)
            {
                var (sx, sy) = Source(u, v);
                double fx = Math.Clamp(sx - 0.5, 0, width - 1), fy = Math.Clamp(sy - 0.5, 0, height - 1);
                int left = (int)fx, top = (int)fy;
                int right = Math.Min(left + 1, width - 1), bottom = Math.Min(top + 1, height - 1);
                double tx = fx - left, ty = fy - top;
                int i00 = (top * width + left) * 3, i10 = (top * width + right) * 3;
                int i01 = (bottom * width + left) * 3, i11 = (bottom * width + right) * 3;
                int o = (v * w + u) * 3;
                for (int c = 0; c < 3; c++)
                {
                    int s00 = S.ToCode(source[i00 + c]), s01 = S.ToCode(source[i01 + c]);
                    double upper = s00 + tx * (S.ToCode(source[i10 + c]) - s00);
                    double lower = s01 + tx * (S.ToCode(source[i11 + c]) - s01);
                    pixels[o + c] = S.FromCode((int)(upper + ty * (lower - upper) + 0.5));
                }
            }
        });

        return S.Image(w, h, pixels);
    }

    private static int Px(double fraction, int size) =>
        (int)Math.Round(fraction * size, MidpointRounding.AwayFromZero);
}
