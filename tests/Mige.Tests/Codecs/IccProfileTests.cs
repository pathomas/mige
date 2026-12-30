using System.Buffers.Binary;
using System.Text;
using Mige.Codecs.Common;
using Mige.Core;
using SkiaSharp;

namespace Mige.Tests.Codecs;

public class IccProfileTests
{
    public static TheoryData<RgbColorSpace> Spaces() => new(Enum.GetValues<RgbColorSpace>());

    [Theory, MemberData(nameof(Spaces))]
    public void Skia_reads_the_space_back(RgbColorSpace space)
    {
        using SKColorSpace? read = SKColorSpace.CreateIcc(IccProfile.For(space));
        Assert.NotNull(read);
        Assert.True(SKColorSpace.Equal(read, ColorConversion.Skia(space)));
        Assert.All(Enum.GetValues<RgbColorSpace>().Where(s => s != space),
            other => Assert.False(SKColorSpace.Equal(read, ColorConversion.Skia(other))));
    }

    // Against the published primaries, whites and curves, not against the numbers of the product.
    [Theory, MemberData(nameof(Spaces))]
    public void The_numbers_are_those_of_the_space(RgbColorSpace space)
    {
        byte[] profile = IccProfile.For(space);
        double[] white = [0.9642, 1, 0.8249]; // of the connection space
        double[,] matrix = ColorConversionTests.ToXyzD50(space);
        string[] primaries = ["rXYZ", "gXYZ", "bXYZ"];
        for (int c = 0; c < 3; c++) AssertNumbers([matrix[0, c], matrix[1, c], matrix[2, c]], Numbers(profile, primaries[c], "XYZ ", 8));
        AssertNumbers(white, Numbers(profile, "wtpt", "XYZ ", 8));
        if (space != RgbColorSpace.ProPhotoRgb)
        {
            double[,] adapted = ColorConversionTests.Bradford(ColorConversionTests.Xyz(0.3127, 0.3290), white);
            AssertNumbers([.. adapted.Cast<double>()], Numbers(profile, "chad", "sf32", 8));
        }

        // Type 3: g, a, b, c and d of (a x + b)^g from d on, and c x below it.
        double[] curve = space switch
        {
            RgbColorSpace.AdobeRgb => [563 / 256.0, 1, 0, 0, 0],
            RgbColorSpace.ProPhotoRgb => [1.8, 1, 0, 1 / 16.0, 1 / 32.0],
            RgbColorSpace.Rec2020 => [1 / 0.45, 1 / 1.0992968, 0.0992968 / 1.0992968, 1 / 4.5, 0.0812429],
            _ => [2.4, 1 / 1.055, 0.055 / 1.055, 1 / 12.92, 0.04045],
        };
        foreach (string tag in new[] { "rTRC", "gTRC", "bTRC" })
        {
            Assert.Equal(3 << 16, Int(profile, Tags(profile)[tag].Offset + 8));
            AssertNumbers(curve, Numbers(profile, tag, "para", 12));
        }
    }

    [Theory, MemberData(nameof(Spaces))]
    public void Disposing_the_space_of_a_file_leaves_that_of_mige_usable(RgbColorSpace space)
    {
        SKColorSpace own = ColorConversion.Skia(space);
        SKColorSpace.CreateIcc(IccProfile.For(space)).Dispose();
        Assert.NotEqual(0, own.Handle);
        Assert.True(own.GetNumericalTransferFunction(out _));
    }

    [Theory, MemberData(nameof(Spaces))]
    public void The_bytes_are_the_same_each_time(RgbColorSpace space)
    {
        byte[] first = IccProfile.For(space);
        byte[] copy = [.. first];
        first[0] ^= 1; // a caller that changes its array changes nothing for the next
        Assert.Equal(copy, IccProfile.For(space));
    }

    [Theory, MemberData(nameof(Spaces))]
    public void The_header_and_the_tag_table_are_valid(RgbColorSpace space)
    {
        byte[] profile = IccProfile.For(space);
        Assert.Equal(profile.Length, Int(profile, 0));
        Assert.Equal(0, profile.Length % 4);
        Assert.Equal(4, profile[8]);
        Assert.Equal("mntrRGB XYZ ", Encoding.ASCII.GetString(profile, 12, 12));
        Assert.Equal("acsp", Encoding.ASCII.GetString(profile, 36, 4));
        Assert.Equal((0xF6D6, 0x10000, 0xD32D), (Int(profile, 68), Int(profile, 72), Int(profile, 76))); // D50

        Dictionary<string, (int Offset, int Size)> tags = Tags(profile);
        string[] required = ["desc", "cprt", "wtpt", "rXYZ", "gXYZ", "bXYZ", "rTRC", "gTRC", "bTRC"];
        Assert.Empty(required.Except(tags.Keys));
        // A version 4 profile says how a white other than D50 was adapted.
        Assert.Equal(space != RgbColorSpace.ProPhotoRgb, tags.ContainsKey("chad"));
        int end = 128 + 4 + 12 * Int(profile, 128);
        Assert.All(tags.Values, tag =>
        {
            Assert.Equal(0, tag.Offset % 4);
            Assert.InRange(tag.Offset, end, profile.Length - tag.Size);
        });
    }

    [Fact]
    public void The_texts_name_the_space_and_the_public_domain()
    {
        Assert.Equal("Display P3", Text(IccProfile.For(RgbColorSpace.DisplayP3), "desc"));
        Assert.Equal(5, Enum.GetValues<RgbColorSpace>().Select(s => Text(IccProfile.For(s), "desc")).Distinct().Count());
        Assert.All(Enum.GetValues<RgbColorSpace>(), s => Assert.Contains("ublic domain", Text(IccProfile.For(s), "cprt")));
    }

    // The numbers of a tag, stored as multiples of 1/65536.
    private static double[] Numbers(byte[] profile, string tag, string type, int start)
    {
        var (at, size) = Tags(profile)[tag];
        Assert.Equal(type, Encoding.ASCII.GetString(profile, at, 4));
        return [.. Enumerable.Range(0, (size - start) / 4).Select(i => Int(profile, at + start + 4 * i) / 65536.0)];
    }

    private static void AssertNumbers(double[] expected, double[] actual)
    {
        Assert.Equal(expected.Length, actual.Length);
        Assert.All(expected.Zip(actual), v => Assert.InRange(v.Second, v.First - 1 / 65536.0, v.First + 1 / 65536.0));
    }

    private static int Int(byte[] data, int offset) => BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(offset));

    private static Dictionary<string, (int Offset, int Size)> Tags(byte[] profile) =>
        Enumerable.Range(0, Int(profile, 128)).Select(i => 132 + 12 * i)
            .ToDictionary(at => Encoding.ASCII.GetString(profile, at, 4), at => (Int(profile, at + 4), Int(profile, at + 8)));

    // One text in a multiLocalizedUnicodeType: its length and place are at 20 and 24.
    private static string Text(byte[] profile, string tag)
    {
        var (at, size) = Tags(profile)[tag];
        Assert.Equal("mluc", Encoding.ASCII.GetString(profile, at, 4));
        Assert.Equal(size, Int(profile, at + 24) + Int(profile, at + 20)); // without the padding
        return Encoding.BigEndianUnicode.GetString(profile, at + Int(profile, at + 24), Int(profile, at + 20));
    }
}
