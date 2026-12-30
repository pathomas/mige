using System.Buffers.Binary;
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

    // Only to recognise a space. They never leave this class, where a caller could dispose them.
    private static readonly SKColorSpace[] Spaces = Array.ConvertAll(Enum.GetValues<RgbColorSpace>(), Skia);

    /// <summary>
    /// Skia's object for <paramref name="space"/>, a new one per call. Only sRGB is one object for everybody, which
    /// CreateSrgb protects: disposing it does nothing.
    /// </summary>
    public static SKColorSpace Skia(RgbColorSpace space) =>
        space == RgbColorSpace.Srgb ? SKColorSpace.CreateSrgb() : SKColorSpace.CreateIcc(IccProfile.For(space));

    /// <summary>
    /// Converts <paramref name="image"/>, whose numbers are in <paramref name="from"/> (its own
    /// <see cref="DecodedImage.ColorSpace"/> is not looked at). Colours outside <paramref name="to"/> are clipped.
    /// Equal spaces keep the same array.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="from"/> is an HDR space (PQ, HLG).</exception>
    public static DecodedImage Convert(DecodedImage image, SKColorSpace from, RgbColorSpace to) =>
        Convert(image, Numbers(from) ?? throw new ArgumentException("An HDR colour space cannot be converted.", nameof(from)), to);

    /// <summary>
    /// Gives <paramref name="image"/>, a 16-bit one that has the primaries of <paramref name="space"/> but the curve of
    /// sRGB, the curve of the space, at 8 or 16 bits. Each sample is rounded once.
    /// </summary>
    public static DecodedImage FromSrgbCurve(DecodedImage image, RgbColorSpace space, int bitDepth) => bitDepth == 16
        ? new DecodedImage(image.Width, image.Height, ChangeCurve<ushort>(image, space, ushort.MaxValue)) { ColorSpace = space }
        : new DecodedImage(image.Width, image.Height, ChangeCurve<byte>(image, space, byte.MaxValue)) { ColorSpace = space };

    private static T[] ChangeCurve<T>(DecodedImage image, RgbColorSpace space, int max) where T : struct, IBinaryInteger<T>
    {
        RgbNumbers from = RgbNumbers.Of(RgbColorSpace.Srgb), to = RgbNumbers.Of(space);
        var table = new T[ushort.MaxValue + 1];
        for (int i = 0; i < table.Length; i++)
        {
            table[i] = T.CreateSaturating(max * to.Encode(from.Decode(i / (double)ushort.MaxValue)) + 0.5);
        }

        ushort[] source = image.Pixels16;
        var result = new T[source.Length];
        int stride = image.Width * 3;
        Parallel.For(0, image.Height, y =>
        {
            for (int i = y * stride, end = i + stride; i < end; i++) result[i] = table[source[i]];
        });
        return result;
    }

    /// <summary>Gives a decoded image, with the numbers of its file, in the space that is wanted.</summary>
    /// <param name="tagged">
    /// The space of the file's profile; null without one, which means sRGB. An HDR one (PQ, HLG) cannot be used, nor
    /// one with impossible numbers: those of the image stay as they are, as sRGB, with a note.
    /// </param>
    /// <param name="wanted">
    /// The space wanted. Null keeps that of the file when it is an <see cref="RgbColorSpace"/>; any other becomes
    /// sRGB, with a note.
    /// </param>
    /// <param name="note">Takes a note, without the name of the file. Null when nobody listens.</param>
    public static DecodedImage FromTagged(DecodedImage image, SKColorSpace? tagged, RgbColorSpace? wanted, Action<string>? note)
    {
        tagged ??= Skia(RgbColorSpace.Srgb);
        if (Problem(tagged) is { } reason) return NotUsed(image, reason, note);
        RgbNumbers from = Numbers(tagged)!;

        if (wanted is null)
        {
            foreach (RgbColorSpace space in Enum.GetValues<RgbColorSpace>())
            {
                if (from.IsNear(RgbNumbers.Of(space))) return image with { ColorSpace = space };
            }

            note?.Invoke("the colour space of the source is none that mige can keep: converted to sRGB");
        }

        return Convert(image, from, wanted ?? RgbColorSpace.Srgb);
    }

    /// <summary>
    /// Like <see cref="FromTagged"/>, with the ICC profile of the file as it is stored; null without one. One that
    /// cannot be used leaves the numbers as they are, as sRGB, with a note.
    /// </summary>
    /// <param name="grey">Whether the image is a grey one, which a profile for grey fits too.</param>
    public static DecodedImage FromIcc(DecodedImage image, byte[]? icc, RgbColorSpace? wanted, Action<string>? note, bool grey = false)
    {
        SKColorSpace? tagged;
        try
        {
            tagged = icc is null ? null : ReadIcc(icc, grey);
        }
        catch (InvalidDataException ex)
        {
            return NotUsed(image, ex.Message, note);
        }

        return FromTagged(image, tagged, wanted, note);
    }

    /// <summary>
    /// The colour space of the CICP codes for the primaries and the curve (ITU-T H.273), or null when they say none
    /// that is known. The codes of PQ and HLG give an HDR one. Rec.709 with the curve of a camera is sRGB: such pictures
    /// are meant for a display, and without that curve they would be too light.
    /// </summary>
    public static SKColorSpace? FromCicp(byte primaries, byte curve)
    {
        // Skia takes gamma 2.4 for these codes. Mige's Rec2020 has the curve of the standard,
        // and must be the same space as its codes.
        bool standard = curve is 1 or 6 or 14 or 15;
        if (primaries == 1 && standard) return Skia(RgbColorSpace.Srgb);
        SKColorSpace? space = SKColorSpace.CreateCicp(
            (SKColorspacePrimariesCicp)primaries, standard ? SKColorspaceTransferFnCicp.Iec6196621 : (SKColorspaceTransferFnCicp)curve);
        return space is null || !standard ? space
            : SKColorSpace.CreateRgb(Spaces[(int)RgbColorSpace.Rec2020].GetNumericalTransferFunction(), space.ToColorSpaceXyz());
    }

    /// <summary>The colour space of an ICC profile.</summary>
    /// <param name="grey">Whether the image is a grey one, which a profile for grey fits too.</param>
    /// <exception cref="InvalidDataException">It cannot be used. The message is the reason, for a note.</exception>
    internal static SKColorSpace ReadIcc(byte[] icc, bool grey)
    {
        // The header has the length at 0, the kind of the numbers at 16 and a signature at 36.
        if (icc.Length < 128 || BinaryPrimitives.ReadUInt32BigEndian(icc) > icc.Length || !icc.AsSpan(36, 4).SequenceEqual("acsp"u8))
        {
            throw new InvalidDataException(DamagedProfile);
        }

        ReadOnlySpan<byte> kind = icc.AsSpan(16, 4);
        if (kind.SequenceEqual("CMYK"u8)) throw new InvalidDataException("it is a CMYK one");
        bool greyProfile = kind.SequenceEqual("GRAY"u8);
        if (greyProfile ? !grey : !kind.SequenceEqual("RGB "u8)) throw new InvalidDataException("it does not fit the numbers of the image");

        using SKColorSpaceIccProfile profile = SKColorSpaceIccProfile.Create(icc) ?? throw new InvalidDataException("it is damaged or incomplete");
        SKColorSpace space = SKColorSpace.CreateIcc(profile) ?? throw new InvalidDataException(TableProfile);

        // Skia gives a grey profile a matrix without colours. Of a grey image only the curve matters.
        // Mige's own digits, not Skia's, or some greys come out one code off in one channel.
        return greyProfile && space.GetNumericalTransferFunction(out var curve)
            ? SKColorSpace.CreateRgb(curve, new SKColorSpaceXyz(Array.ConvertAll(RgbNumbers.Of(RgbColorSpace.Srgb).ToXyz, v => (float)v)))
            : space;
    }

    /// <summary>Why no image can be converted from this space, for a note; null when one can.</summary>
    internal static string? Problem(SKColorSpace space) =>
        Numbers(space) is not { } numbers ? "it is an HDR one (PQ or HLG)" : numbers.IsPossible ? null : DamagedProfile;

    /// <summary>Whether the numbers of a space are linear light.</summary>
    internal static bool IsLinear(SKColorSpace space) =>
        Numbers(space) is { } numbers && Enumerable.Range(0, 65).All(i => Math.Abs(numbers.Decode(i / 64.0) - i / 64.0) <= 0.0005);

    internal const string DamagedProfile = "it is damaged";

    /// <summary>The reason for a good profile whose curves or colours are tables, or whose curves differ.</summary>
    internal const string TableProfile = "it is not a simple one, with a matrix and one curve";

    /// <summary>
    /// Leaves the numbers as they are, as sRGB, with a note that gives the reason. Without a <paramref name="note"/>
    /// nobody is told, so the image does not say <see cref="DecodedImage.ColorSpaceNoted"/>.
    /// </summary>
    public static DecodedImage NotUsed(DecodedImage image, string reason, Action<string>? note)
    {
        note?.Invoke($"colour profile not used: {reason}; the numbers are kept as they are, as sRGB");
        return image with { ColorSpace = RgbColorSpace.Srgb, ColorSpaceNoted = note is not null };
    }

    // A space of mige's own has more digits in RgbNumbers than in Skia's object.
    private static RgbNumbers? Numbers(SKColorSpace space)
    {
        int own = Array.FindIndex(Spaces, s => SKColorSpace.Equal(s, space));
        RgbNumbers? numbers = own >= 0 ? RgbNumbers.Of((RgbColorSpace)own) : RgbNumbers.Of(space);
        GC.KeepAlive(space); // often nobody else holds it, and its finalizer frees what Skia is reading
        return numbers;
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
