using Mige.Core;
using SkiaSharp;

namespace Mige.Codecs.Common;

/// <summary>
/// A colour space in numbers: the curve to linear light, x >= D ? (A x + B)^G + E : C x + F, and the matrix from
/// there to XYZ with the white D50, row by row.
/// </summary>
internal sealed record RgbNumbers(double[] ToXyz, double G, double A, double B, double C, double D, double E = 0, double F = 0)
{
    // From the published primaries and white points, adapted to D50 (0.3457, 0.3585) with Bradford. More digits than
    // a profile holds: near black the rounding of a profile is up to a hundred codes of 65535.
    private static readonly RgbNumbers[] Spaces = Array.ConvertAll(Enum.GetValues<RgbColorSpace>(), space => space switch
    {
        RgbColorSpace.Srgb => SrgbCurve([
            0.436065747, 0.385151510, 0.143078420,
            0.222493177, 0.716887013, 0.060619810,
            0.013923921, 0.097081324, 0.714099357]),
        RgbColorSpace.DisplayP3 => SrgbCurve([
            0.515146443, 0.292009982, 0.157139251,
            0.241200322, 0.692222541, 0.066577137,
            -0.001050139, 0.041878270, 0.784276471]),
        RgbColorSpace.AdobeRgb => new RgbNumbers([
            0.609775042, 0.205300003, 0.149220632,
            0.311124612, 0.625653231, 0.063222157,
            0.019470596, 0.060879086, 0.744754920],
            563 / 256.0, 1, 0, 0, 0),
        RgbColorSpace.ProPhotoRgb => new RgbNumbers([
            0.797760490, 0.135185837, 0.031349350,
            0.288071128, 0.711843218, 0.000085654,
            0, 0, 0.825104603],
            1.8, 1, 0, 1 / 16.0, 1 / 32.0),
        RgbColorSpace.Rec2020 => new RgbNumbers([
            0.673515463, 0.165697264, 0.125082950,
            0.279059005, 0.675318006, 0.045622989,
            -0.001932427, 0.029977827, 0.797059203],
            1 / 0.45, 1 / 1.09929682680944, 0.09929682680944 / 1.09929682680944, 1 / 4.5, 4.5 * 0.018053968510807),
        _ => throw new ArgumentOutOfRangeException(nameof(space), space, null),
    });

    public static RgbNumbers Of(RgbColorSpace space) => Spaces[(int)space];

    /// <summary>The numbers of Skia's space; null for an HDR one, whose curve has another form.</summary>
    public static RgbNumbers? Of(SKColorSpace space)
    {
        if (!space.GetNumericalTransferFunction(out var c) || !space.ToColorSpaceXyz(out var toXyz)) return null;

        // Skia rounds a gamma near 2.2 to it. A profile stores 563/256, the nearest it can.
        double g = c.G == 2.2f ? 563 / 256.0 : c.G;
        return new RgbNumbers(Array.ConvertAll(toXyz.Values, v => (double)v), g, c.A, c.B, c.C, c.D, c.E, c.F);
    }

    /// <summary>
    /// Whether an image can be in this space. Damaged files give numbers that are infinite, or that make every image
    /// black or white. The limits are wide: a gamma from 0.2 to 5, and a white of about 1.
    /// </summary>
    public bool IsPossible =>
        ToXyz.All(v => Math.Abs(v) <= 2) && ToXyz[3] + ToXyz[4] + ToXyz[5] is >= 0.5 and <= 1.5
        && Decode(0) is >= -0.1 and <= 0.1 && Decode(0.5) is >= 0.03 and <= 0.88 && Decode(1) is >= 0.5 and <= 1.5;

    /// <summary>The linear light of a sample from 0 to 1.</summary>
    public double Decode(double value) => value >= D ? Math.Pow(Math.Max(0, A * value + B), G) + E : C * value + F;

    /// <summary>The sample of a linear light from 0 to 1. Only for a space of mige's own: E and F are 0.</summary>
    public double Encode(double linear) => linear >= C * D ? (Math.Pow(linear, 1 / G) - B) / A : linear / C;

    /// <summary>The matrix from the linear light of this space to that of <paramref name="other"/>, row by row.</summary>
    public double[] MatrixTo(RgbNumbers other)
    {
        double[] m = other.ToXyz, inverse = new double[9], result = new double[9];

        // The cofactors, whose signs come from the indices that wrap around.
        double Cofactor(int r, int c) =>
            m[(r + 1) % 3 * 3 + (c + 1) % 3] * m[(r + 2) % 3 * 3 + (c + 2) % 3]
            - m[(r + 1) % 3 * 3 + (c + 2) % 3] * m[(r + 2) % 3 * 3 + (c + 1) % 3];
        double determinant = m[0] * Cofactor(0, 0) + m[1] * Cofactor(0, 1) + m[2] * Cofactor(0, 2);
        for (int i = 0; i < 9; i++) inverse[i] = Cofactor(i % 3, i / 3) / determinant;
        for (int i = 0; i < 9; i++)
        {
            for (int k = 0; k < 3; k++) result[i] += inverse[i / 3 * 3 + k] * ToXyz[k * 3 + i % 3];
        }

        return result;
    }

    /// <summary>
    /// Whether the two are the same space: no number of the matrix differs by more than 0.0003 and no value of the
    /// curve by more than 0.0005. That allows for the rounding of other vendors (0.0002) and for a ProPhoto profile
    /// without the straight start of the curve (0.0004), and tells gamma 2.2 from sRGB (0.0036). These are
    /// differences in linear light: near black, where the curves are steep, a sample can differ by some codes.
    /// </summary>
    public bool IsNear(RgbNumbers other) =>
        ToXyz.Zip(other.ToXyz).All(v => Math.Abs(v.First - v.Second) <= 0.0003)
        && Enumerable.Range(0, 65).All(i => Math.Abs(Decode(i / 64.0) - other.Decode(i / 64.0)) <= 0.0005);

    private static RgbNumbers SrgbCurve(double[] toXyz) => new(toXyz, 2.4, 1 / 1.055, 0.055 / 1.055, 1 / 12.92, 0.04045);
}
