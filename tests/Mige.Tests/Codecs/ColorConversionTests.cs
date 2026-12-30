using Mige.Codecs.Common;
using Mige.Core;
using SkiaSharp;
using Xunit.Abstractions;

namespace Mige.Tests.Codecs;

/// <summary>
/// Conversions between the colour spaces, against matrices and curves worked out here from the published
/// primaries, white points and formulas, in double precision.
/// </summary>
public class ColorConversionTests(ITestOutputHelper output)
{
    private static readonly RgbColorSpace[] Spaces = Enum.GetValues<RgbColorSpace>();

    // Primaries, greys (also the darkest), skin tones, saturated greens, and other mixed colours.
    // Then a few thousand colours spread over the whole space, a third of them dark.
    private static readonly double[][] Chart =
    [
        [1, 0, 0], [0, 1, 0], [0, 0, 1], [1, 1, 0], [0, 1, 1], [1, 0, 1],
        [0, 0, 0], [0.004, 0.004, 0.004], [0.02, 0.02, 0.02], [0.05, 0.05, 0.05], [0.18, 0.18, 0.18],
        [0.37, 0.37, 0.37], [0.5, 0.5, 0.5], [0.75, 0.75, 0.75], [0.96, 0.96, 0.96], [1, 1, 1],
        [0.95, 0.80, 0.70], [0.78, 0.57, 0.44], [0.55, 0.36, 0.26], [0.29, 0.18, 0.13],
        [60 / 255.0, 160 / 255.0, 70 / 255.0], [0.1, 0.6, 0.15], [0.3, 0.9, 0.2], [0.05, 0.25, 0.08],
        [0.2, 0.3, 0.7], [0.8, 0.2, 0.25], [0.9, 0.7, 0.1], [0.45, 0.5, 0.4], [0.03, 0.05, 0.04],
        .. Enumerable.Range(0, 6000).Select(i => Enumerable.Range(1, 3).Select(c => i * Math.Sqrt(c * 2 + 1) % 1 * (i % 3 == 0 ? 0.1 : 1)).ToArray()),
    ];

    public static TheoryData<RgbColorSpace, RgbColorSpace> Pairs()
    {
        var pairs = new TheoryData<RgbColorSpace, RgbColorSpace>();
        foreach (RgbColorSpace from in Spaces)
        {
            foreach (RgbColorSpace to in Spaces.Where(to => to != from)) pairs.Add(from, to);
        }

        return pairs;
    }

    [Theory, MemberData(nameof(Pairs))]
    public void A_chart_converts_as_the_formulas_say(RgbColorSpace from, RgbColorSpace to)
    {
        byte[] eight = [.. Chart.SelectMany(c => c).Select(v => (byte)Math.Round(v * 255))];
        ushort[] sixteen = [.. Chart.SelectMany(c => c).Select(v => (ushort)Math.Round(v * 65535))];

        DecodedImage small = ColorConversion.Convert(new DecodedImage(Chart.Length, 1, eight), ColorConversion.Skia(from), to);
        DecodedImage large = ColorConversion.Convert(new DecodedImage(Chart.Length, 1, sixteen), ColorConversion.Skia(from), to);

        Assert.Equal((to, 8), (small.ColorSpace, small.BitDepth));
        Assert.Equal((to, 16), (large.ColorSpace, large.BitDepth));
        int worst8 = Worst(Expected(eight, 255, from, to), small.Pixels);
        int worst16 = Worst(Expected(sixteen, 65535, from, to), large.Pixels16);
        output.WriteLine($"{from} to {to}: {worst8} of 255, {worst16} of 65535");
        Assert.True(worst8 <= 1, $"{worst8} codes of 255");
        Assert.True(worst16 <= 16, $"{worst16} codes of 65535");
    }

    [Fact]
    public void A_P3_green_becomes_the_sRGB_green_that_looks_the_same()
    {
        var image = new DecodedImage(1, 1, [60, 160, 70]);
        Assert.Equal([0, 163, 55], ColorConversion.Convert(image, ColorConversion.Skia(RgbColorSpace.DisplayP3), RgbColorSpace.Srgb).Pixels);
    }

    [Fact]
    public void Colours_outside_the_space_are_clipped()
    {
        // The green of ProPhoto has negative red and blue in sRGB, and more than full green.
        SKColorSpace proPhoto = ColorConversion.Skia(RgbColorSpace.ProPhotoRgb);
        Assert.Equal([0, 255, 0], ColorConversion.Convert(new DecodedImage(1, 1, [0, 255, 0]), proPhoto, RgbColorSpace.Srgb).Pixels);
        Assert.Equal([0, 65535, 0], ColorConversion.Convert(new DecodedImage(1, 1, new ushort[] { 0, 65535, 0 }), proPhoto, RgbColorSpace.Srgb).Pixels16);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(1, 1000)]
    [InlineData(70_001, 3)]
    [InlineData(301, 211)]
    public void Every_pixel_of_any_size_is_converted_in_its_place(int width, int height)
    {
        var sixteen = new ushort[width * height * 3];
        for (int i = 0; i < sixteen.Length; i++) sixteen[i] = (ushort)(i * 40503L);
        byte[] eight = [.. sixteen.Select(v => (byte)(v >> 8))];
        SKColorSpace p3 = ColorConversion.Skia(RgbColorSpace.DisplayP3);

        byte[] small = ColorConversion.Convert(new DecodedImage(width, height, eight), p3, RgbColorSpace.Srgb).Pixels;
        ushort[] large = ColorConversion.Convert(new DecodedImage(width, height, sixteen), p3, RgbColorSpace.Srgb).Pixels16;

        Assert.True(Worst(Expected(eight, 255, RgbColorSpace.DisplayP3, RgbColorSpace.Srgb), small) <= 1);
        Assert.True(Worst(Expected(sixteen, 65535, RgbColorSpace.DisplayP3, RgbColorSpace.Srgb), large) <= 16);
    }

    [Fact]
    public void The_input_is_not_changed()
    {
        byte[] pixels = [60, 160, 70];
        ColorConversion.Convert(new DecodedImage(1, 1, pixels), ColorConversion.Skia(RgbColorSpace.DisplayP3), RgbColorSpace.Srgb);
        Assert.Equal([60, 160, 70], pixels);
    }

    [Fact]
    public void Equal_spaces_keep_the_array()
    {
        byte[] eight = [60, 160, 70];
        ushort[] sixteen = [60, 160, 70];
        foreach (RgbColorSpace space in Spaces)
        {
            DecodedImage small = ColorConversion.Convert(new DecodedImage(1, 1, eight), ColorConversion.Skia(space), space);
            Assert.Same(eight, small.Pixels);
            Assert.Equal(space, small.ColorSpace);
            Assert.Same(sixteen, ColorConversion.Convert(new DecodedImage(1, 1, sixteen), ColorConversion.Skia(space), space).Pixels16);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData(RgbColorSpace.Srgb)]
    public void Without_a_profile_the_image_is_sRGB(RgbColorSpace? wanted)
    {
        var image = new DecodedImage(1, 1, [60, 160, 70]);
        DecodedImage result = ColorConversion.FromTagged(image, null, wanted, NoNote);
        Assert.Same(image.Pixels, result.Pixels);
        Assert.Equal(RgbColorSpace.Srgb, result.ColorSpace);
    }

    [Fact]
    public void An_image_whose_profile_is_not_used_says_that_there_is_a_note()
    {
        var image = new DecodedImage(1, 1, [60, 160, 70]);
        var notes = new List<string>();
        Assert.True(ColorConversion.FromIcc(image, [1, 2, 3], RgbColorSpace.DisplayP3, notes.Add).ColorSpaceNoted);
        Assert.Single(notes);
        Assert.False(ColorConversion.FromTagged(image, null, RgbColorSpace.DisplayP3, NoNote).ColorSpaceNoted);
    }

    [Fact]
    public void Without_a_profile_another_wanted_space_is_converted_from_sRGB()
    {
        var image = new DecodedImage(1, 1, [60, 160, 70]);
        DecodedImage result = ColorConversion.FromTagged(image, null, RgbColorSpace.DisplayP3, NoNote);
        Assert.Equal(ColorConversion.Convert(image, SKColorSpace.CreateSrgb(), RgbColorSpace.DisplayP3).Pixels, result.Pixels);
        Assert.NotEqual(image.Pixels, result.Pixels);
        Assert.Equal(RgbColorSpace.DisplayP3, result.ColorSpace);
    }

    [Fact]
    public void A_tagged_image_is_converted_to_the_wanted_space()
    {
        var image = new DecodedImage(1, 1, [60, 160, 70]);
        SKColorSpace p3 = ColorConversion.Skia(RgbColorSpace.DisplayP3);
        DecodedImage result = ColorConversion.FromTagged(image, p3, RgbColorSpace.Srgb, NoNote);
        Assert.Equal([0, 163, 55], result.Pixels);
        Assert.Equal(RgbColorSpace.Srgb, result.ColorSpace);
        Assert.Same(image.Pixels, ColorConversion.FromTagged(image, p3, RgbColorSpace.DisplayP3, NoNote).Pixels);
    }

    [Fact]
    public void Source_keeps_each_of_the_five_spaces()
    {
        var image = new DecodedImage(1, 1, [60, 160, 70]);
        foreach (RgbColorSpace space in Spaces)
        {
            DecodedImage result = ColorConversion.FromTagged(image, ColorConversion.Skia(space), null, NoNote);
            Assert.Same(image.Pixels, result.Pixels);
            Assert.Equal(space, result.ColorSpace);
        }
    }

    [Fact]
    public void The_same_space_in_the_numbers_of_another_vendor_is_kept()
    {
        var image = new DecodedImage(1, 1, [60, 160, 70]);

        // Display P3 as Apple's profile rounds it, Adobe RGB (1998), sRGB as in the profile of HP and Windows, and
        // ProPhoto as Adobe's has it: plain gamma 1.8.
        SKColorSpace p3 = SKColorSpace.CreateRgb(SKColorSpaceTransferFn.Srgb,
            new SKColorSpaceXyz(0.51512f, 0.29198f, 0.15710f, 0.24120f, 0.69225f, 0.06657f, -0.00105f, 0.04189f, 0.78407f));
        SKColorSpace adobe = SKColorSpace.CreateRgb(new SKColorSpaceTransferFn(563 / 256f, 1, 0, 0, 0, 0, 0),
            new SKColorSpaceXyz(0.60974f, 0.20528f, 0.14919f, 0.31111f, 0.62567f, 0.06322f, 0.01947f, 0.06087f, 0.74457f));
        SKColorSpace srgb = SKColorSpace.CreateRgb(SKColorSpaceTransferFn.Srgb,
            new SKColorSpaceXyz(0.43607f, 0.38515f, 0.14307f, 0.22249f, 0.71687f, 0.06061f, 0.01392f, 0.09708f, 0.71410f));
        SKColorSpace proPhoto = SKColorSpace.CreateRgb(new SKColorSpaceTransferFn(1.8f, 1, 0, 0, 0, 0, 0),
            new SKColorSpaceXyz(0.79767f, 0.13519f, 0.03134f, 0.28804f, 0.71188f, 0.00009f, 0, 0, 0.82491f));

        foreach (var (tagged, space) in new[]
        {
            (p3, RgbColorSpace.DisplayP3), (adobe, RgbColorSpace.AdobeRgb), (srgb, RgbColorSpace.Srgb), (proPhoto, RgbColorSpace.ProPhotoRgb),
        })
        {
            DecodedImage result = ColorConversion.FromTagged(image, tagged, null, NoNote);
            Assert.Same(image.Pixels, result.Pixels);
            Assert.Equal(space, result.ColorSpace);
        }
    }

    [Fact]
    public void A_space_close_to_one_of_the_five_is_another_space()
    {
        // A monitor whose primaries are nearly those of P3: one number is 0.0008 off.
        SKColorSpace monitor = SKColorSpace.CreateRgb(SKColorSpaceTransferFn.Srgb,
            new SKColorSpaceXyz(0.51515f, 0.29201f, 0.15714f, 0.24120f, 0.69222f, 0.06658f, -0.00105f, 0.04268f, 0.78428f));
        var image = new DecodedImage(1, 1, [60, 160, 70]);
        var notes = new List<string>();

        Assert.Equal(RgbColorSpace.Srgb, ColorConversion.FromTagged(image, monitor, null, notes.Add).ColorSpace);
        Assert.Single(notes);
        Assert.NotSame(image.Pixels, ColorConversion.FromTagged(image, monitor, RgbColorSpace.DisplayP3, NoNote).Pixels);
    }

    [Fact]
    public void Disposing_a_space_leaves_the_next_one_usable()
    {
        var image = new DecodedImage(1, 1, [60, 160, 70]);
        foreach (RgbColorSpace space in Spaces)
        {
            ColorConversion.Skia(space).Dispose();
            using (var bitmap = new SKBitmap(new SKImageInfo(1, 1, SKColorType.Rgba8888, SKAlphaType.Opaque, ColorConversion.Skia(space))))
            {
                bitmap.ColorSpace!.Dispose();
            }

            // First the handle: using a disposed space ends the whole test run.
            Assert.NotEqual(0, ColorConversion.Skia(space).Handle);
            Assert.Same(image.Pixels, ColorConversion.Convert(image, ColorConversion.Skia(space), space).Pixels);
        }
    }

    [Fact]
    public void Source_converts_any_other_space_to_sRGB_with_a_note()
    {
        // sRGB primaries, but gamma 2.2.
        SKColorSpace gamma = SKColorSpace.CreateRgb(SKColorSpaceTransferFn.TwoDotTwo, SKColorSpaceXyz.Srgb);
        var image = new DecodedImage(1, 1, [10, 10, 10]);
        var notes = new List<string>();
        DecodedImage result = ColorConversion.FromTagged(image, gamma, null, notes.Add);
        Assert.Contains("sRGB", Assert.Single(notes));
        Assert.Equal(RgbColorSpace.Srgb, result.ColorSpace);
        int expected = (int)Math.Round(255 * Curves(RgbColorSpace.Srgb).Encode(Math.Pow(10 / 255.0, 2.2)));
        Assert.All(result.Pixels, v => Assert.InRange(v, expected - 1, expected + 1));

        // Asked for by name, sRGB needs no note.
        Assert.Equal(result.Pixels, ColorConversion.FromTagged(image, gamma, RgbColorSpace.Srgb, NoNote).Pixels);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(RgbColorSpace.Srgb)]
    [InlineData(RgbColorSpace.DisplayP3)]
    public void An_HDR_profile_leaves_the_numbers_with_a_note(RgbColorSpace? wanted)
    {
        var image = new DecodedImage(1, 1, [60, 160, 70]);
        foreach (SKColorSpaceTransferFn curve in new[] { SKColorSpaceTransferFn.Pq, SKColorSpaceTransferFn.Hlg })
        {
            var notes = new List<string>();
            DecodedImage result = ColorConversion.FromTagged(image, SKColorSpace.CreateRgb(curve, SKColorSpaceXyz.Rec2020), wanted, notes.Add);
            Assert.Contains("HDR", Assert.Single(notes));
            Assert.Same(image.Pixels, result.Pixels);
            Assert.Equal(RgbColorSpace.Srgb, result.ColorSpace);
        }
    }

    private static void NoNote(string note) => Assert.Fail(note);

    private static int Worst<T>(int[] expected, T[] actual) where T : IConvertible
    {
        Assert.Equal(expected.Length, actual.Length);
        return expected.Zip(actual, (e, a) => Math.Abs(e - a.ToInt32(null))).Max();
    }

    private static int[] Expected<T>(T[] samples, int max, RgbColorSpace from, RgbColorSpace to) where T : IConvertible
    {
        double[,] matrix = Multiply(Invert(ToXyzD50(to)), ToXyzD50(from));
        Func<double, double> decode = Curves(from).Decode, encode = Curves(to).Encode;
        var result = new int[samples.Length];
        var linear = new double[3];
        for (int i = 0; i < samples.Length; i += 3)
        {
            for (int c = 0; c < 3; c++) linear[c] = decode(samples[i + c].ToDouble(null) / max);
            for (int c = 0; c < 3; c++)
            {
                double value = matrix[c, 0] * linear[0] + matrix[c, 1] * linear[1] + matrix[c, 2] * linear[2];
                result[i + c] = (int)Math.Round(max * encode(Math.Clamp(value, 0, 1)));
            }
        }

        return result;
    }

    private static (Func<double, double> Decode, Func<double, double> Encode) Curves(RgbColorSpace space)
    {
        const double Alpha = 1.09929682680944, Beta = 0.018053968510807; // BT.2020
        return space switch
        {
            RgbColorSpace.AdobeRgb => (v => Math.Pow(v, 563 / 256.0), l => Math.Pow(l, 256 / 563.0)),
            RgbColorSpace.ProPhotoRgb => (v => v < 1 / 32.0 ? v / 16 : Math.Pow(v, 1.8), l => l < 1 / 512.0 ? l * 16 : Math.Pow(l, 1 / 1.8)),
            RgbColorSpace.Rec2020 => (
                v => v < 4.5 * Beta ? v / 4.5 : Math.Pow((v + Alpha - 1) / Alpha, 1 / 0.45),
                l => l < Beta ? l * 4.5 : Alpha * Math.Pow(l, 0.45) - (Alpha - 1)),
            _ => (
                v => v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4),
                l => l <= 0.0031308 ? l * 12.92 : 1.055 * Math.Pow(l, 1 / 2.4) - 0.055),
        };
    }

    /// <summary>The matrix from linear light to XYZ with the white D50 (0.3457, 0.3585).</summary>
    internal static double[,] ToXyzD50(RgbColorSpace space)
    {
        double[] p = space switch
        {
            RgbColorSpace.Srgb => [0.64, 0.33, 0.30, 0.60, 0.15, 0.06],
            RgbColorSpace.DisplayP3 => [0.68, 0.32, 0.265, 0.69, 0.15, 0.06],
            RgbColorSpace.AdobeRgb => [0.64, 0.33, 0.21, 0.71, 0.15, 0.06],
            RgbColorSpace.ProPhotoRgb => [0.7347, 0.2653, 0.1596, 0.8404, 0.0366, 0.0001],
            _ => [0.708, 0.292, 0.170, 0.797, 0.131, 0.046],
        };
        double[] d50 = Xyz(0.3457, 0.3585);
        double[] white = space == RgbColorSpace.ProPhotoRgb ? d50 : Xyz(0.3127, 0.3290);

        // Each primary scaled so that the three add up to white.
        double[,] primaries = Columns(Xyz(p[0], p[1]), Xyz(p[2], p[3]), Xyz(p[4], p[5]));
        double[,] rgbToXyz = Multiply(primaries, Diagonal(Apply(Invert(primaries), white)));

        return Multiply(Bradford(white, d50), rgbToXyz);
    }

    /// <summary>The Bradford matrix that adapts XYZ from one white to another.</summary>
    internal static double[,] Bradford(double[] from, double[] to)
    {
        double[,] bradford = { { 0.8951, 0.2664, -0.1614 }, { -0.7502, 1.7135, 0.0367 }, { 0.0389, -0.0685, 1.0296 } };
        double[] source = Apply(bradford, from), target = Apply(bradford, to);
        double[,] scale = Diagonal([target[0] / source[0], target[1] / source[1], target[2] / source[2]]);
        return Multiply(Invert(bradford), Multiply(scale, bradford));
    }

    internal static double[] Xyz(double x, double y) => [x / y, 1, (1 - x - y) / y];

    private static double[,] Columns(double[] a, double[] b, double[] c) => new[,] { { a[0], b[0], c[0] }, { a[1], b[1], c[1] }, { a[2], b[2], c[2] } };

    private static double[,] Diagonal(double[] d) => new[,] { { d[0], 0, 0 }, { 0, d[1], 0 }, { 0, 0, d[2] } };

    private static double[] Apply(double[,] m, double[] v) =>
        [.. Enumerable.Range(0, 3).Select(r => m[r, 0] * v[0] + m[r, 1] * v[1] + m[r, 2] * v[2])];

    private static double[,] Multiply(double[,] a, double[,] b)
    {
        var result = new double[3, 3];
        for (int r = 0; r < 3; r++)
        {
            for (int c = 0; c < 3; c++) result[r, c] = a[r, 0] * b[0, c] + a[r, 1] * b[1, c] + a[r, 2] * b[2, c];
        }

        return result;
    }

    private static double[,] Invert(double[,] m)
    {
        // The cofactors, whose signs come from the wrapping indices.
        var result = new double[3, 3];
        double Cofactor(int r, int c) =>
            m[(r + 1) % 3, (c + 1) % 3] * m[(r + 2) % 3, (c + 2) % 3] - m[(r + 1) % 3, (c + 2) % 3] * m[(r + 2) % 3, (c + 1) % 3];
        double determinant = m[0, 0] * Cofactor(0, 0) + m[0, 1] * Cofactor(0, 1) + m[0, 2] * Cofactor(0, 2);
        for (int r = 0; r < 3; r++)
        {
            for (int c = 0; c < 3; c++) result[c, r] = Cofactor(r, c) / determinant;
        }

        return result;
    }
}
