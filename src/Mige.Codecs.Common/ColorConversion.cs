using System.Numerics;
using Mige.Core;
using SkiaSharp;

namespace Mige.Codecs.Common;

/// <summary>Changes the numbers of an image from one colour space to another, at 8 and at 16 bits.</summary>
/// <remarks>
/// With a matrix and tables, not with Skia: Skia is up to 44 codes of 65535 off, because it rounds the matrices and
/// a gamma near 2.2, and works out the powers approximately.
/// </remarks>
public static class ColorConversion
{
    // The curve back from linear light is a table over the square root, with straight lines between the entries:
    // the steps are fine near black, where the curves are steep.
    private const int EncodeSteps = 4096;

    // Skia has only one sRGB object. CreateSrgb protects it; one made in another way is gone for everybody as soon
    // as somebody disposes the sRGB space of a file.
    private static readonly SKColorSpace[] Spaces = Array.ConvertAll(Enum.GetValues<RgbColorSpace>(), space =>
        space == RgbColorSpace.Srgb ? SKColorSpace.CreateSrgb() : SKColorSpace.CreateIcc(IccProfile.For(space)));

    /// <summary>Skia's object for <paramref name="space"/>. It is shared: do not dispose it.</summary>
    public static SKColorSpace Skia(RgbColorSpace space) => Spaces[(int)space];

    /// <summary>
    /// Converts <paramref name="image"/>, whose numbers are in <paramref name="from"/> (its own
    /// <see cref="DecodedImage.ColorSpace"/> is not looked at). Colours outside <paramref name="to"/> are clipped.
    /// Equal spaces keep the same array.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="from"/> is an HDR space (PQ, HLG).</exception>
    public static DecodedImage Convert(DecodedImage image, SKColorSpace from, RgbColorSpace to) =>
        Convert(image, Numbers(from) ?? throw new ArgumentException("An HDR colour space cannot be converted.", nameof(from)), to);

    /// <summary>Gives a decoded image, with the numbers of its file, in the space that is wanted.</summary>
    /// <param name="tagged">
    /// The space of the file's profile; null without one, which means sRGB. An HDR one (PQ, HLG) cannot be used:
    /// the numbers stay as they are, as sRGB, with a note.
    /// </param>
    /// <param name="wanted">
    /// The space wanted. Null keeps that of the file when it is an <see cref="RgbColorSpace"/>; any other becomes
    /// sRGB, with a note.
    /// </param>
    /// <param name="note">Takes a note, without the name of the file.</param>
    public static DecodedImage FromTagged(DecodedImage image, SKColorSpace? tagged, RgbColorSpace? wanted, Action<string> note)
    {
        RgbNumbers? from = Numbers(tagged ?? Skia(RgbColorSpace.Srgb));
        if (from is null)
        {
            note("colour profile not used: it is an HDR one (PQ or HLG); the numbers are kept as they are, as sRGB");
            return image with { ColorSpace = RgbColorSpace.Srgb };
        }

        if (wanted is null)
        {
            foreach (RgbColorSpace space in Enum.GetValues<RgbColorSpace>())
            {
                if (from.IsNear(RgbNumbers.Of(space))) return image with { ColorSpace = space };
            }

            note("the colour space of the source is none that mige can keep: converted to sRGB");
        }

        return Convert(image, from, wanted ?? RgbColorSpace.Srgb);
    }

    // A space of mige's own has more digits in RgbNumbers than in Skia's object.
    private static RgbNumbers? Numbers(SKColorSpace space)
    {
        int own = Array.FindIndex(Spaces, s => SKColorSpace.Equal(s, space));
        return own >= 0 ? RgbNumbers.Of((RgbColorSpace)own) : RgbNumbers.Of(space);
    }

    private static DecodedImage Convert(DecodedImage image, RgbNumbers from, RgbColorSpace to)
    {
        RgbNumbers target = RgbNumbers.Of(to);
        if (from.IsNear(target)) return image with { ColorSpace = to };

        float[] matrix = Array.ConvertAll(from.MatrixTo(target), v => (float)v);
        return image.BitDepth == 16
            ? image with { Pixels16 = Convert(image.Pixels16, image.Width, from, matrix, target, ushort.MaxValue), ColorSpace = to }
            : image with { Pixels = Convert(image.Pixels, image.Width, from, matrix, target, byte.MaxValue), ColorSpace = to };
    }

    private static T[] Convert<T>(T[] samples, int width, RgbNumbers from, float[] matrix, RgbNumbers target, int max)
        where T : struct, IBinaryInteger<T>
    {
        var decode = new float[max + 1];
        for (int i = 0; i < decode.Length; i++) decode[i] = (float)from.Decode(i / (double)max);

        // One entry more than the steps need, so that white has a next one.
        var encode = new float[EncodeSteps + 2];
        for (int i = 0; i < encode.Length; i++)
        {
            double root = Math.Min(1, i / (double)EncodeSteps);
            encode[i] = (float)(max * target.Encode(root * root));
        }

        var result = new T[samples.Length];
        int stride = width * 3;
        Parallel.For(0, samples.Length / stride, y =>
            ConvertRow(samples.AsSpan(y * stride, stride), result.AsSpan(y * stride, stride), decode, matrix, encode));
        return result;
    }

    private static void ConvertRow<T>(ReadOnlySpan<T> source, Span<T> result, float[] decode, float[] matrix, float[] encode)
        where T : struct, IBinaryInteger<T>
    {
        float m0 = matrix[0], m1 = matrix[1], m2 = matrix[2], m3 = matrix[3], m4 = matrix[4], m5 = matrix[5],
            m6 = matrix[6], m7 = matrix[7], m8 = matrix[8];
        for (int i = 0; i + 2 < source.Length && i + 2 < result.Length; i += 3)
        {
            float r = decode[int.CreateTruncating(source[i])];
            float g = decode[int.CreateTruncating(source[i + 1])];
            float b = decode[int.CreateTruncating(source[i + 2])];
            result[i] = T.CreateTruncating(Encode(encode, m0 * r + m1 * g + m2 * b));
            result[i + 1] = T.CreateTruncating(Encode(encode, m3 * r + m4 * g + m5 * b));
            result[i + 2] = T.CreateTruncating(Encode(encode, m6 * r + m7 * g + m8 * b));
        }
    }

    private static int Encode(float[] table, float linear)
    {
        float place = MathF.Sqrt(Math.Clamp(linear, 0, 1)) * EncodeSteps;
        int index = (int)place;
        float low = table[index];
        return (int)(low + (table[index + 1] - low) * (place - index) + 0.5f);
    }
}
