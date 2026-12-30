using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Mige.Codecs.Common;
using Mige.Core;
using Mige.Tests.Support;
using SkiaSharp;

namespace Mige.Tests.Codecs;

/// <summary>
/// The reader gives the pixels of a plain decode that is drawn on a second bitmap and copied byte by byte
/// (<see cref="ExifOrientationTests.Plain"/>), whichever way it takes.
/// </summary>
public sealed class SkiaImageReaderTests
{
    // Every width up to two vectors of 16 pixels, so each length of the rest that a vector loop leaves.
    [Theory]
    [InlineData("jpg")]
    [InlineData("png")]
    [InlineData("webp")]
    [InlineData("gif")]
    [InlineData("bmp")]
    public void Small_widths_have_the_same_pixels(string format)
    {
        for (int width = 1; width <= 33; width++)
        {
            foreach (int height in new[] { 1, 3 }) AssertAsPlain(Create(format, width, height));
        }

        AssertAsPlain(Create(format, 301, 97));
    }

    [Theory]
    [InlineData("jpg")]
    [InlineData("webp")]
    public void Every_orientation_has_the_same_pixels_at_small_sizes(string format)
    {
        for (int orientation = 1; orientation <= 8; orientation++)
        {
            foreach (var (width, height) in new[] { (1, 1), (5, 1), (6, 2), (7, 3), (17, 4) })
            {
                byte[] file = OrientedImages.Create(format, width, height, orientation);
                DecodedImage plain = ExifOrientationTests.Plain(file);

                AssertSame(ExifOrientationTests.Turned(plain, orientation), SkiaImageReader.DecodeToRgb24(new MemoryStream(file)));
                AssertSame(plain, SkiaImageReader.DecodeToRgb24(new MemoryStream(file), applyOrientation: false));
            }
        }
    }

    // Half-transparent colours are rounded when they are multiplied by their alpha and divided again.
    [Theory]
    [InlineData(SKEncodedImageFormat.Png)]
    [InlineData(SKEncodedImageFormat.Webp)]
    public void An_image_with_transparency_has_the_same_pixels(SKEncodedImageFormat format)
    {
        var info = new SKImageInfo(64, 64, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        using var bitmap = new SKBitmap(info);
        for (int i = 0; i < 64 * 64; i++) bitmap.SetPixel(i % 64, i / 64, new SKColor((byte)(i * 7), (byte)(i * 13), (byte)(i * 29), (byte)i));
        using SKData data = bitmap.Encode(format, 100);

        AssertAsPlain(data.ToArray());
    }

    [Theory]
    [InlineData(SKEncodedImageFormat.Jpeg)]
    [InlineData(SKEncodedImageFormat.Png)]
    [InlineData(SKEncodedImageFormat.Webp)]
    public void A_colour_profile_does_not_change_the_pixels(SKEncodedImageFormat format)
    {
        byte[] file = Encode(SKColorType.Rgba8888, format, SKColorSpace.CreateRgb(SKColorSpaceTransferFn.Srgb, SKColorSpaceXyz.DisplayP3));
        using (var codec = SKCodec.Create(new MemoryStream(file)))
            Assert.False(codec.Info.ColorSpace is null or { IsSrgb: true }, "The file has no profile.");

        // Skia does not read a WebP with a profile from a stream that cannot seek.
        AssertAsPlain(file, forwardOnly: format != SKEncodedImageFormat.Webp);
    }

    [Theory]
    [InlineData(SKColorType.Gray8, SKEncodedImageFormat.Jpeg)]
    [InlineData(SKColorType.Gray8, SKEncodedImageFormat.Png)]
    [InlineData(SKColorType.Rgba16161616, SKEncodedImageFormat.Png)]
    public void Grey_and_16_bit_files_have_the_same_pixels(SKColorType type, SKEncodedImageFormat format) =>
        AssertAsPlain(Encode(type, format, null));

    [Fact]
    public void A_cmyk_jpeg_has_the_same_pixels()
    {
        byte[] file = Cmyk(Encode(SKColorType.Gray8, SKEncodedImageFormat.Jpeg, null));
        using (var codec = SKCodec.Create(new MemoryStream(file))) Assert.Equal(SKAlphaType.Opaque, codec.Info.AlphaType);

        AssertAsPlain(file);
    }

    [Theory]
    [InlineData("jpg")]
    [InlineData("png")]
    [InlineData("bmp")]
    [InlineData("gif")]
    public void A_cut_off_file_gives_the_same_pixels(string format)
    {
        byte[] file = Create(format, 301, 97);

        AssertAsPlain(file[..(file.Length / 2)]);
    }

    [Fact]
    public void A_cut_off_webp_is_refused_as_by_a_plain_decode()
    {
        byte[] file = Create("webp", 301, 97);
        file = file[..(file.Length / 2)];

        Assert.Null(SKBitmap.Decode(new MemoryStream(file)));
        Assert.Throws<MigeConversionException>(() => SkiaImageReader.DecodeToRgb24(new MemoryStream(file)));
    }

    [Theory]
    [InlineData(3, false, false)] // palette
    [InlineData(3, true, false)]
    [InlineData(2, false, false)] // RGB
    [InlineData(2, true, false)]
    [InlineData(3, false, true)]
    [InlineData(2, false, true)]
    [InlineData(2, true, true)]
    public void Other_kinds_of_png_have_the_same_pixels(int colourType, bool transparent, bool interlaced)
    {
        byte[] file = Png(29, 19, colourType, transparent, interlaced);
        AssertAlpha(file, transparent);

        AssertAsPlain(file);
    }

    [Fact]
    public void A_bmp_with_alpha_has_the_same_pixels()
    {
        byte[] file = BmpWithAlpha(29, 19);
        AssertAlpha(file, true);

        AssertAsPlain(file);
    }

    private static void AssertAlpha(byte[] file, bool expected)
    {
        using var codec = SKCodec.Create(new MemoryStream(file));
        Assert.Equal(expected, codec.Info.AlphaType != SKAlphaType.Opaque);
    }

    private static void AssertAsPlain(byte[] file, bool forwardOnly = true)
    {
        DecodedImage plain = ExifOrientationTests.Plain(file);

        AssertSame(plain, SkiaImageReader.DecodeToRgb24(new MemoryStream(file)));
        if (forwardOnly) AssertSame(plain, SkiaImageReader.DecodeToRgb24(new ExifOrientationTests.ForwardOnly(file)));
    }

    private static void AssertSame(DecodedImage expected, DecodedImage actual)
    {
        Assert.Equal((expected.Width, expected.Height), (actual.Width, actual.Height));
        Assert.Equal(expected.Pixels, actual.Pixels);
    }

    private static byte[] Create(string format, int width, int height) => format switch
    {
        "jpg" => OrientedImages.Encode(width, height, SKEncodedImageFormat.Jpeg),
        "png" => OrientedImages.Encode(width, height, SKEncodedImageFormat.Png),
        "webp" => OrientedImages.Encode(width, height, SKEncodedImageFormat.Webp),
        "gif" => Gif(width, height),
        "bmp" => Bmp(width, height),
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, null),
    };

    internal static byte[] Encode(SKColorType type, SKEncodedImageFormat format, SKColorSpace? colorSpace)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(61, 43, type, SKAlphaType.Opaque, colorSpace));
        var bytes = new byte[bitmap.ByteCount];
        new Random(4).NextBytes(bytes);
        System.Runtime.InteropServices.Marshal.Copy(bytes, 0, bitmap.GetPixels(), bytes.Length);
        using SKData data = bitmap.Encode(format, 100);
        return data.ToArray();
    }

    // The one component of a grey JPEG four times over: four in the frame header, and a scan for each.
    internal static byte[] Cmyk(byte[] grey)
    {
        var file = new List<byte> { 0xFF, 0xD8 };
        for (int at = 2; ;)
        {
            int length = BinaryPrimitives.ReadUInt16BigEndian(grey.AsSpan(at + 2)) + 2;
            byte[] segment = grey[at..(at + length)];
            byte marker = segment[1];
            if (marker == 0xC0)
            {
                Assert.Equal(1, segment[9]);
                byte table = segment[12];
                segment = [0xFF, 0xC0, 0, 20, .. segment[4..9], 4, .. Enumerable.Range(1, 4).SelectMany(id => new byte[] { (byte)id, 0x11, table })];
            }

            if (marker == 0xDA)
            {
                for (byte id = 1; id <= 4; id++) file.AddRange([.. segment[..5], id, .. segment[6..], .. grey[(at + length)..^2]]);
                return [.. file, 0xFF, 0xD9];
            }

            file.AddRange(segment);
            at += length;
        }
    }

    // Skia writes neither GIF nor BMP. 24 bits, rows from the bottom up, padded to 4 bytes.
    private static byte[] Bmp(int width, int height)
    {
        int stride = (width * 3 + 3) / 4 * 4;
        var file = new byte[54 + stride * height];
        new Random(5).NextBytes(file.AsSpan(54));
        "BM"u8.CopyTo(file);
        void Int(int at, int value) => BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(at), value);
        Int(2, file.Length);
        Int(6, 0);
        Int(10, 54);
        Int(14, 40);
        Int(18, width);
        Int(22, height);
        Int(26, 1 | 24 << 16);
        Int(30, 0);
        Int(34, stride * height);
        return file;
    }

    // A version 4 header, 32 bits, with a mask for each of B, G, R and A.
    private static byte[] BmpWithAlpha(int width, int height)
    {
        const int start = 14 + 108;
        var file = new byte[start + width * height * 4];
        new Random(7).NextBytes(file.AsSpan(start));
        "BM"u8.CopyTo(file);
        uint[] header = [108, (uint)width, (uint)height, 1 | 32 << 16, 3, (uint)(width * height * 4), 0, 0, 0, 0, 0xFF0000, 0xFF00, 0xFF, 0xFF000000];
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(2), file.Length);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(10), start);
        for (int i = 0; i < header.Length; i++) BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(14 + 4 * i), header[i]);
        return file;
    }

    // Skia writes neither a palette, a tRNS chunk nor interlaced rows. 8 bits, every row unfiltered.
    private static byte[] Png(int width, int height, int colourType, bool transparent, bool interlaced)
    {
        var random = new Random(8);
        int channels = colourType == 3 ? 1 : 3;
        var pixels = new byte[width * height * channels];
        random.NextBytes(pixels);
        var palette = new byte[256 * 3];
        random.NextBytes(palette);
        var alphas = new byte[256];
        random.NextBytes(alphas);

        // First column and row, and the steps to the next, of the passes of Adam7.
        (int X, int Y, int StepX, int StepY)[] passes = interlaced
            ? [(0, 0, 8, 8), (4, 0, 8, 8), (0, 4, 4, 8), (2, 0, 4, 4), (0, 2, 2, 4), (1, 0, 2, 2), (0, 1, 1, 2)]
            : [(0, 0, 1, 1)];
        var data = new MemoryStream();
        using (var zlib = new ZLibStream(data, CompressionLevel.Fastest))
        {
            foreach (var pass in passes)
            {
                for (int y = pass.Y; y < height; y += pass.StepY)
                {
                    zlib.WriteByte(0);
                    for (int x = pass.X; x < width; x += pass.StepX) zlib.Write(pixels, (y * width + x) * channels, channels);
                }
            }
        }

        byte[] transparency = !transparent ? [] : Chunk("tRNS", colourType == 3 ? alphas : [0, pixels[0], 0, pixels[1], 0, pixels[2]]);
        return
        [
            0x89, .. "PNG\r\n"u8, 0x1A, (byte)'\n',
            .. Chunk("IHDR", [.. BigEndian((uint)width), .. BigEndian((uint)height), 8, (byte)colourType, 0, 0, (byte)(interlaced ? 1 : 0)]),
            .. colourType == 3 ? Chunk("PLTE", palette) : [], .. transparency, .. Chunk("IDAT", data.ToArray()), .. Chunk("IEND", []),
        ];

        static byte[] Chunk(string type, byte[] data)
        {
            byte[] body = [.. Encoding.ASCII.GetBytes(type), .. data];
            return [.. BigEndian((uint)data.Length), .. body, .. BigEndian(PngReader.Crc32(body))];
        }

        static byte[] BigEndian(uint value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];
    }

    // 128 colours. A clear code (128) after every 100 pixels keeps each code at 8 bits, so a code is a byte.
    private static byte[] Gif(int width, int height)
    {
        var random = new Random(6);
        var palette = new byte[128 * 3];
        random.NextBytes(palette);
        var codes = new List<byte>();
        for (int i = 0; i < width * height; i++)
        {
            if (i % 100 == 0) codes.Add(128);
            codes.Add((byte)random.Next(128));
        }

        codes.Add(129); // end
        byte[] size = [(byte)width, (byte)(width >> 8), (byte)height, (byte)(height >> 8)];
        return
        [
            .. "GIF89a"u8, .. size, 0xF6, 0, 0, .. palette, (byte)',', 0, 0, 0, 0, .. size, 0, 7,
            .. codes.Chunk(255).SelectMany(block => block.Prepend((byte)block.Length)), 0, (byte)';',
        ];
    }
}
