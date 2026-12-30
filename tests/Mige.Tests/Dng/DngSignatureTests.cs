using System.Buffers.Binary;
using Mige.Codecs.Common;
using Mige.Core;
using Mige.Tests.Support;

namespace Mige.Tests.Dng;

public class DngSignatureTests
{
    private const ushort ImageWidth = 256, DngVersion = 50706;

    /// <summary>A header and one IFD with these tags, each with the value 1.</summary>
    private static byte[] Tiff(bool big, bool bigTiff, params ushort[] tags)
    {
        var file = new List<byte>(big ? "MM"u8.ToArray() : "II"u8.ToArray());
        Add(bigTiff ? 43 : 42, 2);
        if (bigTiff) { Add(8, 2); Add(0, 2); }
        Add(bigTiff ? 16 : 8, bigTiff ? 8 : 4);
        Add(tags.Length, bigTiff ? 8 : 2);
        foreach (ushort tag in tags)
        {
            Add(tag, 2);
            Add(4, 2); // LONG
            Add(1, bigTiff ? 8 : 4);
            Add(1, bigTiff ? 8 : 4);
        }

        Add(0, bigTiff ? 8 : 4);
        return [.. file];

        void Add(long value, int size)
        {
            byte[] bytes = new byte[8];
            if (big) BinaryPrimitives.WriteInt64BigEndian(bytes, value);
            else BinaryPrimitives.WriteInt64LittleEndian(bytes, value);
            file.AddRange(big ? bytes[^size..] : bytes[..size]);
        }
    }

    private static bool IsDng(byte[] file) => DngSignature.IsDng(new MemoryStream(file));

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void The_DNGVersion_tag_makes_a_tiff_a_dng(bool big, bool bigTiff)
    {
        Assert.True(IsDng(Tiff(big, bigTiff, ImageWidth, DngVersion)));
        Assert.False(IsDng(Tiff(big, bigTiff, ImageWidth, DngVersion - 1)));
        Assert.False(IsDng(Tiff(big, bigTiff)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_damaged_file_is_not_a_dng(bool bigTiff)
    {
        byte[] good = Tiff(false, bigTiff, ImageWidth, DngVersion);
        int offsetAt = bigTiff ? 8 : 4, countAt = bigTiff ? 16 : 8, end = good.Length - (bigTiff ? 8 : 4);
        for (int length = 0; length < end; length++) Assert.False(IsDng(good[..length]), $"cut at {length}");

        Assert.False(IsDng(With(offsetAt, 0, 0, 0, 0)));
        Assert.False(IsDng(With(offsetAt, 0xFF, 0xFF, 0xFF, 0x7F))); // past the end
        Assert.False(IsDng(With(countAt, 0xFF, 0xFF))); // 65535 entries
        Assert.False(IsDng(With(2, 44)));
        if (!bigTiff) return;
        Assert.False(IsDng(With(offsetAt, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF)));
        Assert.False(IsDng(With(countAt, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF)));
        Assert.False(IsDng(With(4, 4))); // the size of an offset

        byte[] With(int at, params byte[] bytes)
        {
            byte[] file = [.. good];
            bytes.CopyTo(file, at);
            return file;
        }
    }

    [Fact]
    public void The_stream_is_left_where_it_was()
    {
        var stream = new MemoryStream(Tiff(false, false, DngVersion)) { Position = 3 };
        Assert.True(DngSignature.IsDng(stream));
        Assert.Equal(3, stream.Position);
    }

    [Theory]
    [InlineData(8)]
    [InlineData(16)]
    public void A_tiff_that_mige_wrote_is_not_a_dng(int bitDepth) => Assert.False(IsDng(Picture(bitDepth)));

    [GoldenFact]
    public void Every_reference_dng_has_the_signature()
    {
        var files = GoldenRenderTests.Samples.Select(row => GoldenData.SamplePath((string)row[0])).ToList();
        if (ReferenceSet.Root is { } root) files.AddRange(Directory.GetFiles(root, "*.dng", SearchOption.AllDirectories));

        Assert.All(files, path =>
        {
            using var file = File.OpenRead(path);
            Assert.True(DngSignature.IsDng(file), path);
        });
    }

    /// <summary>An ordinary TIFF.</summary>
    internal static byte[] Picture(int bitDepth = 8) => new TiffImageEncoder().Encode(
        bitDepth == 16 ? new DecodedImage(2, 1, new ushort[6]) : new DecodedImage(2, 1, new byte[6]), new EncodeOptions(BitDepth: bitDepth));
}
