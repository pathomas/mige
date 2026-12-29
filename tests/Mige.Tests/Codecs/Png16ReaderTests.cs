using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Mige.Codecs.Common;
using Mige.Core;
using Mige.Tests.Support;

namespace Mige.Tests.Codecs;

/// <summary>16-bit PNG files, which Skia reads at 8 bits only. The tests write the files themselves.</summary>
public sealed class Png16ReaderTests
{
    private const int Mixed = -1;

    [Theory]
    [InlineData(0)] // grey
    [InlineData(2)] // RGB
    [InlineData(4)] // grey and alpha
    [InlineData(6)] // RGB and alpha
    public void Every_colour_type_and_row_filter_gives_the_stored_samples(int colourType)
    {
        foreach (int filter in new[] { 0, 1, 2, 3, 4, Mixed })
        {
            for (int width = 1; width <= 33; width++)
            {
                ushort[] samples = Samples(width, 7, colourType);
                byte[] file = Png(width, 7, colourType, Filtered(samples, width, 7, colourType, filter));

                AssertImage(width, 7, Rgb(samples, colourType), Decode(file));
            }
        }
    }

    [Fact]
    public void Several_data_chunks_are_read_as_one()
    {
        byte[] data = Compress(Filtered(Samples(20, 9, 2), 20, 9, 2, Mixed));
        byte[][] parts = [[], data[..1], data[1..50], [], data[50..], []];
        byte[] file = File(Header(20, 9, 2), [.. parts.Select(part => ("IDAT", part))]);

        AssertImage(20, 9, Samples(20, 9, 2), Decode(file));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void Other_chunks_are_ignored(int colourType)
    {
        ushort[] samples = Samples(20, 9, colourType);
        byte[] transparent = [.. samples.Take(Channels(colourType)).SelectMany(s => new[] { (byte)(s >> 8), (byte)s })];
        byte[] file = File(
            Header(20, 9, colourType), ("gAMA", BigEndian(100000)), ("tRNS", transparent), ("miGe", new byte[70000]),
            ("IDAT", Compress(Filtered(samples, 20, 9, colourType, Mixed))), ("tEXt", "a\0b"u8.ToArray()));

        AssertImage(20, 9, Rgb(samples, colourType), Decode(file));
    }

    [Fact]
    public void A_file_of_the_png_encoder_gives_its_image()
    {
        ushort[] samples = Samples(301, 97, 2);
        byte[] file = new PngImageEncoder().Encode(new DecodedImage(301, 97, samples), new EncodeOptions { BitDepth = 16 });

        AssertImage(301, 97, samples, Decode(file));
        AssertImage(301, 97, samples, new CommonImageDecoder().Decode(new MemoryStream(file), new DecodeContext(BitDepth: 16)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(6)]
    public void At_8_bits_it_is_read_as_before(int colourType)
    {
        byte[] file = Png(29, 19, colourType, Filtered(Samples(29, 19, colourType), 29, 19, colourType, Mixed));

        AssertAsRgb24(file, 8);
        Assert.Equal(8, new CommonImageDecoder().Decode(new MemoryStream(file), new DecodeContext()).BitDepth);
    }

    [Fact]
    public void An_interlaced_file_is_read_at_8_bits() => AssertAsRgb24(Interlaced(29, 19), 16);

    [Theory]
    [InlineData("png")]
    [InlineData("jpg")]
    [InlineData("webp")]
    public void A_file_of_8_bits_gives_8_bits(string format)
    {
        // JPEG and WebP also carry an orientation.
        byte[] file = format == "png"
            ? OrientedImages.Encode(29, 19, SkiaSharp.SKEncodedImageFormat.Png)
            : OrientedImages.Create(format, 29, 19, 6);

        AssertAsRgb24(file, 16);
    }

    [Fact]
    public void A_file_starts_where_the_stream_stands()
    {
        byte[] file = Png(20, 9, 2, Filtered(Samples(20, 9, 2), 20, 9, 2, Mixed));
        var stream = new MemoryStream([1, 2, 3, .. file]) { Position = 3 };

        AssertImage(20, 9, Samples(20, 9, 2), SkiaImageReader.Decode(stream, 16));
    }

    // The header is read first, so the stream has to go back to where the file starts, not to its own start.
    [Fact]
    public void A_file_of_8_bits_starts_where_the_stream_stands()
    {
        byte[] file = OrientedImages.Encode(29, 19, SkiaSharp.SKEncodedImageFormat.Png);
        var stream = new MemoryStream([1, 2, 3, .. file]) { Position = 3 };

        DecodedImage image = SkiaImageReader.Decode(stream, 16);

        Assert.Equal(8, image.BitDepth);
        Assert.Equal(SkiaImageReader.DecodeToRgb24(new MemoryStream(file)).Pixels, image.Pixels);
    }

    [Fact]
    public void A_stream_shorter_than_a_header_is_refused()
    {
        byte[] file = Png(20, 9, 2, Filtered(Samples(20, 9, 2), 20, 9, 2, 0));

        foreach (int length in new[] { 0, 5, 8, 20, 32 }) AssertRefused(file[..length]);
    }

    [Theory]
    [InlineData("IHDR")]
    [InlineData("IDAT")]
    public void A_wrong_checksum_is_refused(string chunk)
    {
        byte[] file = Png(20, 9, 2, Filtered(Samples(20, 9, 2), 20, 9, 2, 0));
        int at = file.AsSpan().IndexOf(Encoding.ASCII.GetBytes(chunk));
        file[at + 4 + BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(at - 4))] ^= 1;

        AssertRefused(file, "checksum");
    }

    // The last two are the largest a header can say, and one whose samples an array could hold.
    [Theory]
    [InlineData(0u, 9u)]
    [InlineData(20u, 0u)]
    [InlineData(0x80000000u, 1u)]
    [InlineData(1u, 0xFFFFFFFFu)]
    [InlineData(700_000_000u, 1u)]
    [InlineData(0x7FFFFFFFu, 0x7FFFFFFFu)]
    [InlineData(20_000u, 20_000u)]
    public void Impossible_dimensions_are_refused_without_a_large_buffer(uint width, uint height)
    {
        byte[] file = File(Header(width, height, 6), ("IDAT", Compress(new byte[1000])));

        long before = GC.GetAllocatedBytesForCurrentThread();
        AssertRefused(file);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 5_000_000);
    }

    [Fact]
    public void A_cut_off_file_is_refused()
    {
        byte[] file = Png(20, 9, 2, Filtered(Samples(20, 9, 2), 20, 9, 2, Mixed));
        int end = file.Length - 4; // the checksum of IEND, which is not read

        for (int length = 33; length < end; length++) AssertRefused(file[..length]);
    }

    [Fact]
    public void Too_little_image_data_is_refused()
    {
        byte[] rows = Filtered(Samples(20, 9, 2), 20, 9, 2, Mixed);

        AssertRefused(Png(20, 9, 2, rows[..^1]), "it holds too little image data.");
        AssertRefused(Png(20, 9, 2, []), "it holds too little image data.");
    }

    [Fact]
    public void Corrupt_image_data_is_refused()
    {
        byte[] data = Compress(Filtered(Samples(20, 9, 2), 20, 9, 2, Mixed));
        byte[] badBlock = [.. data], badSum = [.. data];
        badBlock[2] = 0xFF; // a block type that does not exist
        badSum[^1] ^= 1;

        AssertDamaged(badBlock);
        AssertDamaged(badSum);
        AssertDamaged([0x78, 0xBB, 1, 2, 3, 4, .. data[2..]]); // wants a dictionary
        AssertDamaged(new byte[data.Length]);

        // .NET's own texts speak of archive entries.
        static void AssertDamaged(byte[] data)
        {
            MigeConversionException error = AssertRefused(File(Header(20, 9, 2), ("IDAT", data)));
            Assert.Equal("The PNG file could not be decoded: its compressed data is damaged.", error.Message);
            Assert.NotNull(error.InnerException);
        }
    }

    [Fact]
    public void An_unknown_filter_is_refused()
    {
        byte[] rows = Filtered(Samples(20, 9, 2), 20, 9, 2, 0);
        rows[3 * (1 + 20 * 6)] = 5;

        AssertRefused(Png(20, 9, 2, rows), "filter 5");
    }

    [Fact]
    public void A_file_without_image_data_is_refused() => AssertRefused(File(Header(20, 9, 2)), "no image data");

    [Fact]
    public void A_chunk_longer_than_the_file_is_refused()
    {
        byte[] file = File(Header(20, 9, 2), ("miGe", new byte[10]), ("IDAT", Compress(Filtered(Samples(20, 9, 2), 20, 9, 2, 0))));
        foreach (uint length in new[] { 0x7FFFFFFFu, 0x80000000u, 0xFFFFFFFFu })
        {
            BigEndian(length).CopyTo(file, 33);
            AssertRefused(file);
        }
    }

    /// <summary>The image, which a stream that cannot seek gives too.</summary>
    private static DecodedImage Decode(byte[] file)
    {
        DecodedImage image = SkiaImageReader.Decode(new MemoryStream(file), 16);
        DecodedImage forwardOnly = SkiaImageReader.Decode(new ExifOrientationTests.ForwardOnly(file), 16);
        AssertImage(image.Width, image.Height, image.Pixels16, forwardOnly);
        return image;
    }

    private static void AssertImage(int width, int height, ushort[] expected, DecodedImage actual)
    {
        Assert.Equal((width, height, 16), (actual.Width, actual.Height, actual.BitDepth));
        Assert.Equal(expected, actual.Pixels16);
    }

    private static void AssertAsRgb24(byte[] file, int bitDepth)
    {
        foreach (bool applyOrientation in new[] { true, false })
        {
            DecodedImage expected = SkiaImageReader.DecodeToRgb24(new MemoryStream(file), applyOrientation);
            foreach (var stream in new[] { new MemoryStream(file), new ExifOrientationTests.ForwardOnly(file) })
            {
                DecodedImage actual = SkiaImageReader.Decode(stream, bitDepth, applyOrientation);
                Assert.Equal((expected.Width, expected.Height), (actual.Width, actual.Height));
                Assert.Equal(expected.Pixels, actual.Pixels);
            }
        }
    }

    private static MigeConversionException AssertRefused(byte[] file, string message = "")
    {
        var error = Assert.Throws<MigeConversionException>(() => SkiaImageReader.Decode(new MemoryStream(file), 16));
        Assert.Contains(message, error.Message);
        return error;
    }

    private static int Channels(int colourType) => colourType switch { 0 => 1, 2 => 3, 4 => 2, _ => 4 };

    // Half a gradient, half noise, so that every filter meets small and large differences.
    private static ushort[] Samples(int width, int height, int colourType)
    {
        var random = new Random(width);
        var samples = new ushort[width * height * Channels(colourType)];
        for (int i = 0; i < samples.Length; i++) samples[i] = (ushort)(i % 2 == 0 ? i * 257 : random.Next(65536));
        return samples;
    }

    /// <summary>What the reader must give: grey three times, and no alpha.</summary>
    private static ushort[] Rgb(ushort[] samples, int colourType) =>
        [.. samples.Chunk(Channels(colourType)).SelectMany(p => p.Length < 3 ? [p[0], p[0], p[0]] : p[..3])];

    /// <summary>The rows as a PNG holds them before compression, all with one filter or each with the next.</summary>
    private static byte[] Filtered(ushort[] samples, int width, int height, int colourType, int filter)
    {
        int pixelBytes = 2 * Channels(colourType), stride = width * pixelBytes;
        var raw = new byte[stride * height];
        for (int i = 0; i < samples.Length; i++) BinaryPrimitives.WriteUInt16BigEndian(raw.AsSpan(2 * i), samples[i]);

        var rows = new List<byte>();
        for (int y = 0; y < height; y++)
        {
            int type = filter == Mixed ? (y + 4) % 5 : filter; // Paeth first, on the row that has none above
            rows.Add((byte)type);
            for (int x = 0; x < stride; x++)
            {
                int At(int dx, int dy) => x < dx || y < dy ? 0 : raw[(y - dy) * stride + x - dx];
                int a = At(pixelBytes, 0), b = At(0, 1), c = At(pixelBytes, 1);
                int estimate = a + b - c;
                int predicted = type switch
                {
                    0 => 0,
                    1 => a,
                    2 => b,
                    3 => (a + b) / 2,
                    _ => new[] { a, b, c }.MinBy(v => Math.Abs(estimate - v)), // the first of equals
                };
                rows.Add((byte)(raw[y * stride + x] - predicted));
            }
        }

        return [.. rows];
    }

    /// <summary>A 16-bit RGB file of the seven passes of Adam7, every row unfiltered.</summary>
    private static byte[] Interlaced(int width, int height)
    {
        (int X, int Y, int StepX, int StepY)[] passes =
            [(0, 0, 8, 8), (4, 0, 8, 8), (0, 4, 4, 8), (2, 0, 4, 4), (0, 2, 2, 4), (1, 0, 2, 2), (0, 1, 1, 2)];
        ushort[] samples = Samples(width, height, 2);
        var rows = new List<byte>();
        foreach (var pass in passes)
        {
            for (int y = pass.Y; y < height; y += pass.StepY)
            {
                rows.Add(0);
                for (int x = pass.X; x < width; x += pass.StepX)
                {
                    for (int c = 0; c < 3; c++)
                    {
                        ushort sample = samples[(y * width + x) * 3 + c];
                        rows.AddRange([(byte)(sample >> 8), (byte)sample]);
                    }
                }
            }
        }

        byte[] header = Header((uint)width, (uint)height, 2);
        header[12] = 1;
        return File(header, ("IDAT", Compress([.. rows])));
    }

    private static byte[] Png(int width, int height, int colourType, byte[] rows) =>
        File(Header((uint)width, (uint)height, colourType), ("IDAT", Compress(rows)));

    private static byte[] Header(uint width, uint height, int colourType) =>
        [.. BigEndian(width), .. BigEndian(height), 16, (byte)colourType, 0, 0, 0];

    private static byte[] Compress(byte[] rows)
    {
        var data = new MemoryStream();
        using (var zlib = new ZLibStream(data, CompressionLevel.Optimal)) zlib.Write(rows);
        return data.ToArray();
    }

    private static byte[] File(byte[] header, params (string Type, byte[] Data)[] chunks) =>
    [
        0x89, .. "PNG\r\n"u8, 0x1A, (byte)'\n',
        .. Chunk("IHDR", header), .. chunks.SelectMany(chunk => Chunk(chunk.Type, chunk.Data)), .. Chunk("IEND", []),
    ];

    private static byte[] Chunk(string type, byte[] data)
    {
        byte[] body = [.. Encoding.ASCII.GetBytes(type), .. data];
        return [.. BigEndian((uint)data.Length), .. body, .. BigEndian(PngReader.Crc32(body))];
    }

    private static byte[] BigEndian(uint value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];
}
