using System.Runtime.InteropServices;
using Mige.Codecs.Common;
using Mige.Core;
using SkiaSharp;

namespace Mige.Tests.Codecs;

/// <summary>The copies the encoders make of the pixels, against plain loops that write one value after the other.</summary>
public sealed class EncoderCopyTests
{
    /// <summary>Every width up to two vectors, so each length of the rest that a vector loop leaves, and a larger image.</summary>
    public static IEnumerable<(int Width, int Height)> Sizes =>
        Enumerable.Range(1, 33).SelectMany(width => new[] { (width, 1), (width, 3) }).Append((301, 97));

    [Fact]
    public void Rgb24_becomes_rgbx()
    {
        foreach (var (width, height) in Sizes)
        {
            byte[] rgb = Noise(width * height * 3);

            using var bitmap = SkiaBitmapFactory.CreateFromRgb24(rgb, width, height);

            var expected = new List<byte>();
            for (int i = 0; i < rgb.Length; i += 3) expected.AddRange([rgb[i], rgb[i + 1], rgb[i + 2], 255]);
            Assert.Equal((width, height, SKColorType.Rgb888x), (bitmap.Width, bitmap.Height, bitmap.ColorType));
            Assert.Equal(expected, bitmap.Bytes);
        }
    }

    [Fact]
    public void Rgb48_becomes_opaque_rgba()
    {
        foreach (var (width, height) in Sizes)
        {
            ushort[] rgb = Noise16(width * height * 3);

            using var bitmap = SkiaBitmapFactory.CreateFromRgb48(rgb, width, height);

            var expected = new List<ushort>();
            for (int i = 0; i < rgb.Length; i += 3) expected.AddRange([rgb[i], rgb[i + 1], rgb[i + 2], 65535]);
            Assert.Equal((width, height, SKColorType.Rgba16161616), (bitmap.Width, bitmap.Height, bitmap.ColorType));
            Assert.Equal(expected, MemoryMarshal.Cast<byte, ushort>(bitmap.Bytes).ToArray());
        }
    }

    [Fact]
    public void Tiff_files_have_the_same_bytes()
    {
        foreach (var (width, height) in Sizes)
        {
            var eight = new DecodedImage(width, height, Noise(width * height * 3));
            var sixteen = new DecodedImage(width, height, Noise16(width * height * 3));

            Assert.Equal(PlainTiff(eight), new TiffImageEncoder().Encode(eight, new EncodeOptions()));
            Assert.Equal(PlainTiff(sixteen), new TiffImageEncoder().Encode(sixteen, new EncodeOptions()));
        }
    }

    // The whole file, written front to back into a list.
    private static byte[] PlainTiff(DecodedImage image)
    {
        var file = new List<byte>();
        void Short(int value) => file.AddRange([(byte)value, (byte)(value >> 8)]);
        void Long(int value) => file.AddRange([(byte)value, (byte)(value >> 8), (byte)(value >> 16), (byte)(value >> 24)]);
        void Entry(int tag, int type, int count, int value)
        {
            Short(tag);
            Short(type);
            Long(count);
            Long(value);
        }

        int strip = image.Width * image.Height * 3 * (image.BitDepth / 8);
        int values = 8 + strip + strip % 2; // the bits per sample, then the two resolutions
        file.AddRange("II"u8);
        Short(42);
        Long(values + 22);
        if (image.BitDepth == 8) file.AddRange(image.Pixels);
        else foreach (ushort sample in image.Pixels16) Short(sample);
        if (strip % 2 != 0) file.Add(0);
        for (int c = 0; c < 3; c++) Short(image.BitDepth);
        foreach (int number in new[] { 72, 1, 72, 1 }) Long(number);

        Short(13);
        Entry(256, 4, 1, image.Width);
        Entry(257, 4, 1, image.Height);
        Entry(258, 3, 3, values);
        Entry(259, 3, 1, 1);
        Entry(262, 3, 1, 2);
        Entry(273, 4, 1, 8);
        Entry(277, 3, 1, 3);
        Entry(278, 4, 1, image.Height);
        Entry(279, 4, 1, strip);
        Entry(282, 5, 1, values + 6);
        Entry(283, 5, 1, values + 14);
        Entry(284, 3, 1, 1);
        Entry(296, 3, 1, 2);
        Long(0);
        return [.. file];
    }

    private static byte[] Noise(int length)
    {
        var bytes = new byte[length];
        new Random(length).NextBytes(bytes);
        return bytes;
    }

    private static ushort[] Noise16(int length) => MemoryMarshal.Cast<byte, ushort>(Noise(length * 2)).ToArray();
}
