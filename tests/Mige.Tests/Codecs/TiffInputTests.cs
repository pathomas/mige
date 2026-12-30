using System.Buffers.Binary;
using BitMiracle.LibTiff.Classic;
using Mige.Cli;
using Mige.Codecs.Common;
using Mige.Codecs.Dng;
using Mige.Codecs.Dng.Develop;
using Mige.Core;
using Mige.Tests.Cli;
using Mige.Tests.Dng;
using Mige.Tests.Support;
using SkiaSharp;
using static Mige.Tests.Support.TiffPart;

namespace Mige.Tests.Codecs;

/// <summary>Ordinary TIFF files as input, made byte by byte or with LibTiff.NET.</summary>
public sealed class TiffInputTests : IDisposable
{
    private const int White = 0, Black = 1, Rgb = 2, Palette = 3, Mask = 4, Separated = 5, YCbCr = 6, Cfa = 32803, LinearRaw = 34892;
    private const ushort Subfile = 254, OldSubfile = 255, Orientation = 274, Planar = 284, ColorMap = 320, ExtraSamples = 338, SampleFormat = 339, Icc = 34675;
    private const string Damaged = "damaged";

    private readonly string _folder = Directory.CreateTempSubdirectory("mige-test-tiff-").FullName;
    private readonly List<string> _notes = [];

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private DecodedImage Decode(byte[] file, int depth = 8, RgbColorSpace? wanted = RgbColorSpace.Srgb)
    {
        AssertOneDecoder(file);
        return new TiffImageDecoder(_notes.Add).Decode(new MemoryStream(file), new DecodeContext(Path.Combine("folder", "scan.tif"), depth, wanted));
    }

    private static void AssertOneDecoder(byte[] file)
    {
        Assert.True(((IImageDecoder)new TiffImageDecoder()).CanDecode(new MemoryStream(file)));
        Assert.False(new DngImageDecoder().CanDecode(new MemoryStream(file)));
    }

    private void AssertRefused(byte[] file, params string[] words)
    {
        string message = Assert.Throws<MigeConversionException>(() => Decode(file)).Message;
        Assert.StartsWith("Tiff decoder: ", message);
        Assert.All(words, word => Assert.Contains(word, message, StringComparison.OrdinalIgnoreCase));
    }

    private static byte Scale(long value, long max) => (byte)Math.Round(value * 255.0 / max, MidpointRounding.AwayFromZero);
    private static byte[] Grey(IEnumerable<byte> values) => [.. values.SelectMany(v => new[] { v, v, v })];
    private static ushort[] Random(int count, int bits, int seed = 1)
    {
        var random = new Random(seed);
        return [.. Enumerable.Range(0, count).Select(_ => (ushort)random.Next(1 << bits))];
    }

    /// <summary>A picture that is smooth enough for a JPEG.</summary>
    private static ushort[] Smooth(int width, int height, int channels) =>
        [.. from y in Enumerable.Range(0, height) from x in Enumerable.Range(0, width) from c in Enumerable.Range(0, channels)
            select (ushort)(60 + x + y / 2 + 20 * c)];

    private static void AssertPixels(ushort[] samples, int bits, DecodedImage image)
    {
        if (image.BitDepth == 16) Assert.Equal(samples, image.Pixels16);
        else Assert.Equal(samples.Select(s => Scale(s, (1 << bits) - 1)), image.Pixels);
    }

    // ---- What is read ----

    [Theory]
    [InlineData(1, false)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    [InlineData(2, true)]
    [InlineData(4, false)]
    [InlineData(4, true)]
    [InlineData(8, false)]
    [InlineData(8, true)]
    public void Grey_of_1_to_8_bits_is_spread_over_0_to_255(int bits, bool whiteIsZero)
    {
        const int width = 13, height = 21; // the rows end within a byte
        ushort[] values = [.. Enumerable.Range(0, width * height).Select(i => (ushort)(i % (1 << bits)))];
        byte[][] rows = [.. values.Chunk(width).Select(row => TiffFiles.Pack(bits, row))];
        byte[] file = TiffFiles.Build(TiffPart.Picture(width, height, bits, 1, whiteIsZero ? White : Black, [.. rows.Chunk(5).Select(r => r.SelectMany(b => b).ToArray())]));
        int max = (1 << bits) - 1;

        foreach (int depth in new[] { 8, 16 })
        {
            DecodedImage image = Decode(file, depth);
            Assert.Equal((width, height, 8), (image.Width, image.Height, image.BitDepth)); // never a padded one
            Assert.Equal(Grey(values.Select(v => Scale(whiteIsZero ? max - v : v, max))), image.Pixels);
        }

        Assert.Empty(_notes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Grey_of_16_bits_is_exact(bool whiteIsZero)
    {
        ushort[] values = [0, 1, 127, 128, 129, 385, 386, 32768, 65407, 65408, 65534, 65535];
        byte[] file = TiffFiles.Build(TiffPart.Picture(4, 3, 16, 1, whiteIsZero ? White : Black, TiffFiles.Pack(16, values, big: false)));
        ushort[] expected = [.. values.SelectMany(v => Enumerable.Repeat((ushort)(whiteIsZero ? 65535 - v : v), 3))];

        Assert.Equal(expected, Decode(file, 16).Pixels16);
        Assert.Equal(expected.Select(v => Scale(v, 65535)), Decode(file).Pixels);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public void Rgb_in_both_byte_orders_and_in_planes(bool big, bool bigTiff, bool planar)
    {
        foreach (int bits in new[] { 8, 16 })
        {
            const int width = 5, height = 7;
            ushort[] samples = Random(width * height * 3, bits);
            // Three strips, or three of each plane.
            IEnumerable<ushort[]> parts = planar
                ? Enumerable.Range(0, 3).SelectMany(c => samples.Where((_, i) => i % 3 == c).ToArray().Chunk(3 * width))
                : samples.Chunk(3 * width * 3);
            TiffPart part = TiffPart.Picture(width, height, bits, 3, Rgb, [.. parts.Select(p => TiffFiles.Pack(bits, p, big))]);
            part.Set(278, Short, 3).Set(Planar, Short, planar ? 2 : 1);
            byte[] file = TiffFiles.Build(big, bigTiff, part);

            Assert.Equal((width, height), (Decode(file).Width, Decode(file).Height));
            AssertPixels(samples, bits, Decode(file));
            DecodedImage deep = Decode(file, 16);
            Assert.Equal(bits, deep.BitDepth);
            AssertPixels(samples, bits, deep);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(8)]
    public void A_palette_gives_its_colours_rounded(int bits)
    {
        int colours = 1 << bits, width = 11, height = 30;
        ushort[] map = Random(3 * colours, 16);
        map[0] = 65535; // not a map of 8-bit numbers
        ushort[] values = [.. Enumerable.Range(0, width * height).Select(i => (ushort)(i % colours))];
        TiffPart part = TiffPart.Picture(width, height, bits, 1, Palette, [.. values.Chunk(width).SelectMany(row => TiffFiles.Pack(bits, row))]);
        byte[] file = TiffFiles.Build(part.Set(ColorMap, Short, [.. map.Select(v => (long)v)]));

        DecodedImage image = Decode(file, 16);
        Assert.Equal(values.SelectMany(v => new[] { v, colours + v, 2 * colours + v }.Select(i => Scale(map[i], 65535))), image.Pixels);
    }

    [Fact]
    public void A_palette_with_8_bit_numbers_is_not_black()
    {
        TiffPart part = TiffPart.Picture(2, 1, 1, 1, Palette, [0b0100_0000]);
        Assert.Equal([10, 30, 50, 255, 40, 60], Decode(TiffFiles.Build(part.Set(ColorMap, Short, 10, 255, 30, 40, 50, 60))).Pixels);
        AssertRefused(TiffFiles.Build(part.Set(ColorMap, Short, 10, 255, 30, 40, 50)), "palette");
        AssertRefused(TiffFiles.Build(part.Set(ColorMap, Short)), "palette");
    }

    public static TheoryData<Compression, int, bool, int, string> Lossless()
    {
        var data = new TheoryData<Compression, int, bool, int, string>();
        foreach (var compression in new[] { Compression.NONE, Compression.LZW, Compression.DEFLATE, Compression.ADOBE_DEFLATE, Compression.PACKBITS })
        {
            foreach (int bits in new[] { 8, 16 })
            {
                foreach (bool planar in new[] { false, true })
                {
                    foreach (int tile in new[] { 0, 16 }) data.Add(compression, bits, planar, tile, tile == 0 ? "w" : "wb");
                    data.Add(compression, bits, planar, 0, "wb");
                }

                data.Add(compression, bits, false, 16, "w8");
            }
        }

        return data;
    }

    [Theory, MemberData(nameof(Lossless))]
    public void Lossless_compressions_are_exact(Compression compression, int bits, bool planar, int tile, string mode)
    {
        const int width = 37, height = 23;
        ushort[] samples = Random(width * height * 3, bits);
        for (int i = 0; i < 900; i++) samples[i] = samples[0]; // something to compress
        bool predicts = compression is not (Compression.NONE or Compression.PACKBITS);
        foreach (bool predict in predicts ? new[] { false, true } : [false])
        {
            byte[] file = TiffFiles.Compressed(width, height, 3, bits, samples, compression, Photometric.RGB, planar, tile, 7, mode, predict);
            AssertPixels(samples, bits, Decode(file, 16));
            AssertPixels(samples, bits, Decode(file));
        }
    }

    [Theory]
    [InlineData(Compression.CCITTRLE)]
    [InlineData(Compression.CCITTFAX3)]
    [InlineData(Compression.CCITTFAX4)]
    [InlineData(Compression.CCITTRLEW)]
    public void Fax_compressions_are_refused_by_name(Compression compression)
    {
        ushort[] samples = [.. Enumerable.Range(0, 77 * 50).Select(i => (ushort)(i / 9 % 2))];
        AssertRefused(TiffFiles.Compressed(77, 50, 1, 1, samples, compression, Photometric.MINISWHITE), "CCITT fax compression is not supported");
    }

    [Fact]
    public void Bits_in_reverse_order_are_put_right()
    {
        TiffPart part = TiffPart.Picture(8, 1, 1, 1, Black, [0b0000_1011]).Set(266, Short, 2);
        Assert.Equal(Grey([255, 255, 0, 255, 0, 0, 0, 0]), Decode(TiffFiles.Build(part)).Pixels);
    }

    [Theory]
    [InlineData(5, 0)]
    [InlineData(5, 16)]
    [InlineData(7, 0)]
    [InlineData(8, 0)]
    [InlineData(8, 16)]
    [InlineData(32773, 0)]
    public void Compressed_data_with_reversed_bits_is_read(int compression, int tile)
    {
        TiffPart part = Packed(compression, 8, 3, Rgb, tile);
        DecodedImage expected = Decode(TiffFiles.Build(part));
        part.Set(266, Short, 2);
        // The bits of a JPEG are never reversed, whatever the tag says.
        if (compression != 7)
        {
            foreach (byte[] unit in part.Units)
            {
                for (int i = 0; i < unit.Length; i++) unit[i] = (byte)Enumerable.Range(0, 8).Sum(bit => (unit[i] >> bit & 1) << (7 - bit));
            }
        }

        TaggedInputTests.AssertSame(expected, Decode(TiffFiles.Build(part)));
    }

    // ---- LZW ----

    [Theory]
    [InlineData(200)] // codes of 9 bits only
    [InlineData(254), InlineData(255), InlineData(256)] // the first of 10 bits
    [InlineData(766), InlineData(767), InlineData(768)] // 11
    [InlineData(1790), InlineData(1791), InlineData(1792)] // 12
    [InlineData(3836), InlineData(3837), InlineData(3838), InlineData(3839)] // the table is full
    [InlineData(30000)] // several tables
    public void Lzw_codes_of_all_lengths_are_read(int width)
    {
        ushort[] random = Random(width, 8), one = new ushort[width * 50];
        AssertPixels([.. random.SelectMany(v => new[] { v, v, v })], 8, Decode(TiffFiles.Compressed(width, 1, 1, 8, random, Compression.LZW, Photometric.MINISBLACK)));
        // One value makes the longest strings, and codes that are used before they are complete.
        Array.Fill(one, (ushort)77);
        Assert.All(Decode(TiffFiles.Compressed(width, 50, 1, 8, one, Compression.LZW, Photometric.MINISBLACK, rowsPerStrip: 50)).Pixels, v => Assert.Equal(77, v));
    }

    /// <summary>Codes with their highest bit first. The width of each grows as the table of the reader does.</summary>
    private static TiffPart LzwCodes(int width, params int[] codes)
    {
        var bits = new List<bool>();
        int next = 258, size = 9;
        bool first = true;
        foreach (int code in codes)
        {
            for (int i = size - 1; i >= 0; i--) bits.Add((code >> i & 1) != 0);
            if (code == 256) (next, size, first) = (258, 9, true);
            else if (first) first = false;
            else if (next < 4096 && ++next >= (1 << size) - 1 && size < 12) size++;
        }

        byte[] packed = [.. bits.Chunk(8).Select(b => (byte)b.Select((bit, i) => bit ? 128 >> i : 0).Sum())];
        return TiffPart.Picture(width, 1, 8, 1, Black, packed).Set(259, Short, 5);
    }

    [Fact]
    public void Each_lzw_code_is_checked()
    {
        byte[] Read(int width, params int[] codes) => Decode(TiffFiles.Build(LzwCodes(width, codes))).Pixels;
        Assert.Equal(Grey([10, 200, 10, 200, 10]), Read(5, 256, 10, 200, 258, 10, 257));
        Assert.Equal(Grey([10, 200, 10, 200, 10]), Read(5, 10, 200, 258, 10)); // no clear code at the start, none for the end
        Assert.Equal(Grey([10, 10, 10, 10, 10, 10]), Read(6, 256, 10, 258, 259)); // each code is the one that is being made
        Assert.Equal(Grey([10, 20]), Read(2, 256, 256, 10, 256, 256, 20));
        Assert.Equal(Grey([10, 10, 10]), Read(3, 256, 10, 258, 259)); // the last string is longer than the strip
        // A full table without a clear code: nothing is added any more.
        int[] many = [.. Enumerable.Range(0, 5000).Select(i => i % 251)];
        Assert.Equal(Grey([.. many.Select(v => (byte)v), 250, 0]), Read(5002, [256, .. many, 258 + 250]));

        foreach (int[] codes in new int[][]
        {
            [256, 258], [256, 10, 259], [256, 10, 300], [256, 10, 20, 260], [256, 10, 256, 258], [258], [256, 257], [256, 10, 257, 10], [256, 256], [256, 10],
        })
        {
            AssertRefused(TiffFiles.Build(LzwCodes(9, codes)), Damaged);
        }
    }

    [Fact]
    public void Lzw_data_that_ends_early_is_refused_at_every_cut()
    {
        ushort[] samples = Random(6000, 8);
        byte[] file = TiffFiles.Compressed(6000, 1, 1, 8, samples, Compression.LZW, Photometric.MINISBLACK);
        using var tiff = Tiff.ClientOpen("test", "r", new MemoryStream(file), new TiffStream());
        byte[] data = new byte[tiff.RawStripSize(0)];
        tiff.ReadRawStrip(0, data, 0, data.Length);
        for (int cut = 0; cut < data.Length; cut++)
        {
            TiffPart part = TiffPart.Picture(6000, 1, 8, 1, Black, data[..cut]).Set(259, Short, 5);
            if (cut < data.Length - 2) Assert.Throws<MigeConversionException>(() => new TiffImageDecoder().Decode(new MemoryStream(TiffFiles.Build(part))));
            else AssertPixels([.. samples.SelectMany(v => new[] { v, v, v })], 8, Decode(TiffFiles.Build(part))); // only the code for the end is missing
        }
    }

    // ---- Deflate ----

    [Theory]
    [InlineData(0)]
    [InlineData(16)]
    public void A_changed_bit_in_deflate_data_is_mostly_noticed(int tile)
    {
        const int width = 40, height = 12;
        byte[] pixels = [.. Smooth(width, height, 1).Select(v => (byte)v)];
        byte[] stored = tile == 0 ? pixels : [.. Enumerable.Range(0, 256).Select(i => (byte)(i * i / 90))];
        using var packed = new MemoryStream();
        using (var zlib = new System.IO.Compression.ZLibStream(packed, System.IO.Compression.CompressionLevel.Optimal, leaveOpen: true)) zlib.Write(stored);
        byte[] data = packed.ToArray();
        TiffPart Part(byte[] unit) => tile == 0
            ? TiffPart.Picture(width, height, 8, 1, Black, unit).Set(259, Short, 8)
            : TiffPart.Picture(16, 12, 8, 1, Black, unit).Set(259, Short, 8).Set(278, Long).Set(322, Long, 16).Set(323, Long, 16);
        byte[] whole = Decode(TiffFiles.Build(Part(data))).Pixels;
        int wrong = 0;
        for (int bit = 0; bit < data.Length * 8; bit++)
        {
            byte[] changed = [.. data];
            changed[bit / 8] ^= (byte)(1 << (bit % 8));
            try
            {
                if (!whole.SequenceEqual(new TiffImageDecoder().Decode(new MemoryStream(TiffFiles.Build(Part(changed)))).Pixels)) wrong++;
                Assert.InRange(bit, 0, data.Length * 8 - 33); // the checksum itself
            }
            catch (MigeConversionException)
            {
            }
        }

        // Without the checksum it would be about one in ten. The rest are streams that seem to end before it.
        Assert.InRange(wrong, 0, data.Length * 8 / 50);

        // A checksum that is missing, or bytes behind it, do no harm. Nor does a strip with more rows than the picture.
        for (int cut = 1; cut <= 4; cut++) Assert.Equal(whole, Decode(TiffFiles.Build(Part(data[..^cut]))).Pixels);
        Assert.Equal(whole, Decode(TiffFiles.Build(Part([.. data, 1, 2, 3, 4, 5]))).Pixels);
        if (tile == 0) Assert.Equal(whole[..(7 * width * 3)], Decode(TiffFiles.Build(Part(data).Set(257, Long, 7).Set(278, Long, height))).Pixels);
    }

    // ---- JPEG ----

    [Theory]
    [InlineData(Photometric.RGB, false, 0)]
    [InlineData(Photometric.RGB, true, 0)]
    [InlineData(Photometric.RGB, false, 32)]
    [InlineData(Photometric.MINISBLACK, false, 0)]
    [InlineData(Photometric.YCBCR, false, 0)]
    [InlineData(Photometric.YCBCR, false, 32)]
    [InlineData(Photometric.YCBCR, false, 0, true)]
    public void Jpeg_is_near(Photometric photometric, bool planar, int tile, bool wrongTag = false)
    {
        const int width = 61, height = 43;
        int channels = photometric == Photometric.MINISBLACK ? 1 : 3;
        ushort[] samples = Smooth(width, height, channels);
        byte[] file = TiffFiles.Compressed(width, height, channels, 8, samples, Compression.JPEG, photometric, planar, tile, 16, more: tiff =>
        {
            tiff.SetField(TiffTag.JPEGQUALITY, 100);
            if (photometric == Photometric.YCBCR)
            {
                tiff.SetField(TiffTag.JPEGCOLORMODE, JpegColorMode.RGB);
                tiff.SetField(TiffTag.YCBCRSUBSAMPLING, 2, 2);
            }
        });
        // Many files do not say how the JPEG is subsampled, or say it wrongly.
        if (wrongTag) SetShorts(file, 530, 1, 1);

        DecodedImage image = Decode(file, 16);
        Assert.Equal((width, height, 8), (image.Width, image.Height, image.BitDepth));
        byte[] expected = channels == 1 ? Grey(samples.Select(s => (byte)s)) : [.. samples.Select(s => (byte)s)];
        Assert.InRange(expected.Zip(image.Pixels, (e, a) => Math.Abs(e - a)).Max(), 0, 3);
    }

    /// <summary>Strips or tiles of a smooth picture as JPEGs, from the writer of LibTiff.NET with the tables apart, or whole ones from Skia, or progressive ones.</summary>
    private static byte[] Subsampled(int across, int down, int quality, int tile, string writer, int width, int height)
    {
        ushort[] samples = Smooth(width, height, 3);
        if (writer == "LibTiff")
        {
            return TiffFiles.Compressed(width, height, 3, 8, samples, Compression.JPEG, Photometric.YCBCR, tile: tile, rowsPerStrip: 16, more: tiff =>
            {
                tiff.SetField(TiffTag.JPEGQUALITY, quality);
                tiff.SetField(TiffTag.JPEGCOLORMODE, JpegColorMode.RGB);
                tiff.SetField(TiffTag.YCBCRSUBSAMPLING, across, down);
            });
        }

        var units = new List<byte[]>();
        int unitWidth = tile > 0 ? tile : width, unitHeight = tile > 0 ? tile : 16;
        for (int top = 0; top < height; top += unitHeight)
        {
            for (int left = 0; left < width; left += unitWidth)
            {
                if (writer == "progressive")
                {
                    int rows = tile > 0 ? tile : Math.Min(16, height - top);
                    units.Add(TiffFiles.ProgressiveJpeg(unitWidth, rows, across, down, quality, [.. from y in Enumerable.Range(top, rows)
                        from x in Enumerable.Range(left, unitWidth) from c in Enumerable.Range(0, 3)
                        select (byte)samples[(Math.Min(y, height - 1) * width + Math.Min(x, width - 1)) * 3 + c]]));
                    continue;
                }

                using var bitmap = new SKBitmap(new SKImageInfo(unitWidth, tile > 0 ? tile : Math.Min(16, height - top), SKColorType.Rgba8888, SKAlphaType.Opaque));
                byte At(int x, int y, int c) => (byte)samples[(Math.Min(top + y, height - 1) * width + Math.Min(left + x, width - 1)) * 3 + c];
                for (int i = 0; i < bitmap.Width * bitmap.Height; i++)
                {
                    int x = i % bitmap.Width, y = i / bitmap.Width;
                    bitmap.SetPixel(x, y, new SKColor(At(x, y, 0), At(x, y, 1), At(x, y, 2)));
                }

                var sampling = across == 1 ? SKJpegEncoderDownsample.Downsample444 : down == 1 ? SKJpegEncoderDownsample.Downsample422 : SKJpegEncoderDownsample.Downsample420;
                using var file = new MemoryStream();
                using (var to = new SKManagedWStream(file))
                using (SKPixmap pixels = bitmap.PeekPixels())
                {
                    Assert.True(pixels.Encode(to, new SKJpegEncoderOptions(quality, sampling, SKJpegEncoderAlphaOption.Ignore)));
                }

                units.Add(file.ToArray());
            }
        }

        TiffPart part = TiffPart.Picture(width, height, 8, 3, YCbCr, [.. units]).Set(259, Short, 7).Set(278, Long, 16).Set(530, Short, across, down);
        return TiffFiles.Build(tile > 0 ? part.Set(278, Long).Set(322, Long, tile).Set(323, Long, tile) : part);
    }

    [Theory]
    [InlineData(1, 1, "LibTiff"), InlineData(2, 2, "LibTiff"), InlineData(1, 1, "Skia"), InlineData(2, 1, "Skia"), InlineData(2, 2, "Skia")]
    [InlineData(1, 1, "progressive"), InlineData(2, 2, "progressive")]
    public void A_jpeg_is_as_LibTiff_reads_it(int across, int down, string writer)
    {
        // Smooth, without sharp edges: there the two make the colours between two samples differently.
        const int width = 101, height = 75;
        foreach (int quality in new[] { 60, 100 })
        {
            foreach (int tile in new[] { 0, 32 })
            {
                byte[] file = Subsampled(across, down, quality, tile, writer, width, height);
                using var reader = Tiff.ClientOpen("test", "r", new MemoryStream(file), new TiffStream());
                Assert.Equal(writer == "LibTiff", reader.GetField(TiffTag.JPEGTABLES) is not null);
                int[] raster = new int[width * height];
                Assert.True(reader.ReadRGBAImageOriented(width, height, raster, BitMiracle.LibTiff.Classic.Orientation.TOPLEFT));
                byte[] expected = [.. raster.SelectMany(p => new[] { (byte)Tiff.GetR(p), (byte)Tiff.GetG(p), (byte)Tiff.GetB(p) })];
                Assert.InRange(expected.Zip(Decode(file).Pixels, (e, a) => Math.Abs(e - a)).Max(), 0, 3);
            }
        }
    }

    private static TiffPart JpegPart(FlatJpeg jpeg, int photometric, byte[]? data = null) =>
        TiffPart.Picture(jpeg.Width, jpeg.Height, 8, jpeg.Components.Length, photometric, data ?? jpeg.Make()).Set(259, Short, 7);

    private static readonly (byte, int, int)[] Three = [(1, 1, 1), (2, 1, 1), (3, 1, 1)];

    /// <summary>The pixels of a <see cref="FlatJpeg"/> without subsampling, as they are stored.</summary>
    private static byte[] Stored(FlatJpeg jpeg) =>
        [.. from y in Enumerable.Range(0, jpeg.Height) from x in Enumerable.Range(0, jpeg.Width) from c in Enumerable.Range(0, jpeg.Components.Length)
            select jpeg.Value(c, x / 8, y / 8)];

    [Fact]
    public void The_tag_and_not_the_jpeg_says_which_colours_it_has()
    {
        foreach (string names in new[] { "\u0001\u0002\u0003", "\0\u0001\u0002", "RGB", "YCc", "\u0005\u0005\u0005" })
        {
            foreach (byte[] first in new byte[][] { [], FlatJpeg.Jfif, FlatJpeg.Adobe(0), FlatJpeg.Adobe(1), FlatJpeg.Adobe(2), [.. FlatJpeg.Jfif, .. FlatJpeg.Adobe(0)] })
            {
                var jpeg = new FlatJpeg(20, 9, [.. names.Select(name => ((byte)name, 1, 1))]) { First = first };
                byte[] stored = Stored(jpeg);
                Assert.Equal(stored, Decode(TiffFiles.Build(JpegPart(jpeg, Rgb))).Pixels);

                byte[] expected = [.. stored.Chunk(3).SelectMany(p => new[]
                {
                    p[0] + 1.402 * (p[2] - 128), p[0] - 0.344136 * (p[1] - 128) - 0.714136 * (p[2] - 128), p[0] + 1.772 * (p[1] - 128),
                }.Select(v => (byte)Math.Clamp(Math.Round(v), 0, 255)))];
                byte[] actual = Decode(TiffFiles.Build(JpegPart(jpeg, YCbCr))).Pixels;
                Assert.InRange(expected.Zip(actual, (e, a) => Math.Abs(e - a)).Max(), 0, 1);

                // The same with the marker in the common tables.
                byte[] tables = [0xFF, 0xD8, .. first, .. FlatJpeg.Tables, 0xFF, 0xD9];
                Assert.Equal(actual, Decode(TiffFiles.Build(JpegPart(jpeg, YCbCr, (jpeg with { First = [] }).Make(tables: false)).Set(JpegTables, tables))).Pixels);
            }
        }
    }

    [Fact]
    public void A_jpeg_in_planes_or_scans_is_read()
    {
        var jpeg = new FlatJpeg(30, 21, Three);
        Assert.Equal(Stored(jpeg), Decode(TiffFiles.Build(JpegPart(jpeg with { Apart = true, Restart = 2 }, Rgb))).Pixels);

        byte[][] planes = [.. Enumerable.Range(0, 3).Select(c => new FlatJpeg(30, 21, (1, 1, 1)) { Value = (_, x, y) => jpeg.Value(c, x, y) }.Make())];
        TiffPart Planes(int photometric) => TiffPart.Picture(30, 21, 8, 3, photometric, planes).Set(259, Short, 7).Set(278, Long, 21).Set(Planar, Short, 2);
        Assert.Equal(Stored(jpeg), Decode(TiffFiles.Build(Planes(Rgb))).Pixels);
        byte[] expected = Decode(TiffFiles.Build(JpegPart(jpeg, YCbCr))).Pixels;
        Assert.InRange(expected.Zip(Decode(TiffFiles.Build(Planes(YCbCr).Set(530, Short, 1, 1))).Pixels, (e, a) => Math.Abs(e - a)).Max(), 0, 1);

        var grey = new FlatJpeg(30, 21, (1, 2, 2)); // the factors mean nothing for one component
        Assert.Equal(Grey(Stored(grey)), Decode(TiffFiles.Build(JpegPart(grey, Black))).Pixels);
    }

    [Theory]
    [InlineData(0, false, 1)]
    [InlineData(1, false, 1)]
    [InlineData(3, false, 1)]
    [InlineData(2, true, 1)]
    [InlineData(0, false, 2)]
    [InlineData(2, false, 2)]
    public void A_jpeg_that_is_cut_is_never_half_a_picture(int restart, bool apart, int subsampling)
    {
        var jpeg = new FlatJpeg(90, 41, (1, subsampling, subsampling), (2, 1, 1), (3, 1, 1)) { Restart = restart, Apart = apart };
        byte[] data = jpeg.Make();
        byte[]? Try(byte[] cut)
        {
            try
            {
                return new TiffImageDecoder().Decode(new MemoryStream(TiffFiles.Build(JpegPart(jpeg, YCbCr, cut)))).Pixels;
            }
            catch (MigeConversionException)
            {
                return null;
            }
        }

        byte[] whole = Try(data)!;
        Assert.NotNull(whole);
        for (int cut = 0; cut < data.Length; cut++)
        {
            Assert.Null(Try(data[..cut])); // as it is
            Assert.Null(Try([.. data[..cut], .. new byte[data.Length - cut]])); // written in part, on a disk
        }

        // Fill bytes before a marker are allowed.
        Assert.Equal(whole, Try([.. data[..^2], 0xFF, 0xFF, 0xFF, 0xD9]));
        // And anything behind the end.
        Assert.Equal(whole, Try([.. data, 1, 2, 3]));
    }

    [Theory]
    [InlineData(1, 1), InlineData(2, 2)]
    public void A_progressive_jpeg_that_is_cut_is_refused(int across, int down)
    {
        const int width = 37, height = 16;
        byte[] samples = [.. Smooth(width, height, 3).Select(v => (byte)v)], data = TiffFiles.ProgressiveJpeg(width, height, across, down, 95, samples);
        TiffPart Part(byte[] unit) => TiffPart.Picture(width, height, 8, 3, YCbCr, unit).Set(259, Short, 7);
        Assert.InRange(samples.Zip(Decode(TiffFiles.Build(Part(data))).Pixels, (e, a) => Math.Abs(e - a)).Max(), 0, 12);
        for (int cut = 0; cut < data.Length; cut++) AssertRefused(TiffFiles.Build(Part(data[..cut])), Damaged);
    }

    [Fact]
    public void A_jpeg_that_does_not_fit_is_refused_before_it_is_decoded()
    {
        var good = new FlatJpeg(30, 21, Three);
        void Refused(FlatJpeg jpeg, params string[] words) => AssertRefused(TiffFiles.Build(JpegPart(good, Rgb, jpeg.Make())), words);
        // The blocks of the good one, and a header that says something else.
        byte[] Changed(int offset, params byte[] values)
        {
            byte[] data = good.Make();
            values.CopyTo(data, data.AsSpan().IndexOf((ReadOnlySpan<byte>)[0xFF, 0xC0]) + offset);
            return data;
        }

        AssertCheap(() =>
        {
            AssertRefused(TiffFiles.Build(JpegPart(good, Rgb, Changed(5, 0xFF, 0xDC, 0xFF, 0xDC))), Damaged, "65500x65500");
            AssertRefused(TiffFiles.Build(JpegPart(good, Rgb, Changed(5, 0, 0))), Damaged); // the height is to come later
            AssertRefused(TiffFiles.Build(JpegPart(good, Rgb, Changed(11, 0x55))), Damaged); // the factors
            AssertRefused(TiffFiles.Build(JpegPart(good, Rgb, Changed(11, 0x01))), Damaged);
            Refused(good with { Width = 29 }, Damaged);
            Refused(good with { Width = 31 }, Damaged);
            Refused(good with { Height = 20 }, Damaged);
            Refused(good with { Height = 22 }, Damaged);
            Refused(new FlatJpeg(30, 21, (1, 1, 1)), Damaged);
            Refused(new FlatJpeg(30, 21, [.. Three, (4, 1, 1)]), Damaged);
            Refused(good with { Precision = 12 }, "12 bits");
            Refused(good with { Frame = 0xC9 }, "arithmetic", "not supported");
            Refused(good with { Frame = 0xC3 }, "lossless JPEG", "not supported");
            AssertRefused(TiffFiles.Build(JpegPart(good, Rgb, [])), Damaged);
            AssertRefused(TiffFiles.Build(JpegPart(good, Rgb).Set(JpegTables, Short, 1)), Damaged);
        });
        AssertRefused(TiffFiles.Build(JpegPart(new FlatJpeg(30, 21, [.. Three, (4, 1, 1)]), Rgb)), "JPEG", "4 samples");

        // Some writers give the last strip its full height.
        var strip = new FlatJpeg(30, 16, Three);
        TiffPart two = TiffPart.Picture(30, 21, 8, 3, Rgb, strip.Make(), strip.Make()).Set(259, Short, 7).Set(278, Long, 16);
        byte[] stored = Stored(strip);
        Assert.Equal([.. stored, .. stored[..(5 * 90)]], Decode(TiffFiles.Build(two)).Pixels);
        // But not another one.
        AssertRefused(TiffFiles.Build(TiffPart.Picture(30, 21, 8, 3, Rgb, good.Make(), strip.Make()).Set(259, Short, 7).Set(278, Long, 16)), Damaged);
    }

    [Theory]
    [InlineData(1, 0xFFFFFFFF)]
    [InlineData(1, 0)]
    [InlineData(1, 48)]
    [InlineData(2, 48)]
    public void A_jpeg_with_rows_below_the_picture_is_read(int subsampling, long rowsPerStrip)
    {
        var jpeg = new FlatJpeg(61, 48, (1, subsampling, subsampling), (2, 1, 1), (3, 1, 1));
        TiffPart Part(FlatJpeg data, int height) => JpegPart(jpeg with { Height = height }, YCbCr, data.Make()).Set(278, Long, rowsPerStrip);
        byte[] whole = Decode(TiffFiles.Build(JpegPart(jpeg, YCbCr))).Pixels;
        Assert.Equal(whole[..(43 * 61 * 3)], Decode(TiffFiles.Build(Part(jpeg, 43))).Pixels);

        // Only as many as the last row of blocks needs, and not more than a strip has.
        int block = 8 * subsampling;
        AssertRefused(TiffFiles.Build(Part(jpeg, 48 - block)), Damaged);
        AssertRefused(TiffFiles.Build(Part(jpeg with { Height = 49 }, 43)), Damaged);
        AssertRefused(TiffFiles.Build(Part(jpeg with { Height = 65000 }, 43)), Damaged);
        AssertRefused(TiffFiles.Build(Part(jpeg, 43).Set(278, Long, 43)), Damaged);
    }

    [Fact]
    public void A_restart_interval_in_the_common_tables_does_not_count()
    {
        // It is valid up to the end of the JPEG that it stands in, and the tables are one of their own.
        foreach (int restart in new[] { 0, 3 })
        {
            var jpeg = new FlatJpeg(90, 41, Three) { Restart = restart };
            TiffPart part = JpegPart(jpeg, Rgb, jpeg.Make(tables: false));
            part.Set(JpegTables, [0xFF, 0xD8, .. FlatJpeg.Tables, .. FlatJpeg.Segment(0xDD, 0, 2), 0xFF, 0xD9]);
            Assert.Equal(Stored(jpeg), Decode(TiffFiles.Build(part)).Pixels);
            if (restart == 0) continue;

            // The strip has restart markers, but does not say so itself.
            byte[] data = jpeg.Make(tables: false), own = FlatJpeg.Segment(0xDD, 0, (byte)restart);
            int at = data.AsSpan().IndexOf(own);
            foreach (byte[] other in new byte[][] { [], FlatJpeg.Segment(0xDD, 0, 0) })
            {
                byte[] changed = [.. data[..at], .. other, .. data[(at + own.Length)..]];
                AssertRefused(TiffFiles.Build(JpegPart(jpeg, Rgb, changed).Set(JpegTables, [0xFF, 0xD8, .. FlatJpeg.Tables, .. own, 0xFF, 0xD9])), Damaged, "restart");
            }
        }
    }

    [Fact]
    public void A_jpeg_without_one_kind_of_tables_is_refused()
    {
        byte[] quantisation = FlatJpeg.Tables[..69], codes = FlatJpeg.Tables[69..];
        var jpeg = new FlatJpeg(30, 21, Three);
        TiffPart Part(byte[] common, byte[] own) =>
            JpegPart(jpeg, Rgb, (jpeg with { First = own }).Make(tables: false)).Set(JpegTables, [0xFF, 0xD8, .. common, 0xFF, 0xD9]);
        Assert.Equal(Stored(jpeg), Decode(TiffFiles.Build(Part(codes, quantisation))).Pixels);
        Assert.Equal(Stored(jpeg), Decode(TiffFiles.Build(Part(quantisation, codes))).Pixels);

        // Skia would take the codes of the standard.
        AssertRefused(TiffFiles.Build(Part(quantisation, [])), Damaged);
        AssertRefused(TiffFiles.Build(Part([], quantisation)), Damaged);
        byte[] first = FlatJpeg.Segment(0xC4, codes[4..33]), others = FlatJpeg.Segment(0xC4, codes[33..]), none = FlatJpeg.Segment(0xC4);
        Assert.Equal(Stored(jpeg), Decode(TiffFiles.Build(Part([.. quantisation, .. first], others))).Pixels);
        foreach (byte[] some in new[] { first, others, none })
        {
            AssertRefused(TiffFiles.Build(Part([.. quantisation, .. some], [])), Damaged);
            AssertRefused(TiffFiles.Build(Part(quantisation, some)), Damaged);
        }

        // One component uses table 1, which is not there.
        byte[] data = jpeg.Make();
        int scan = data.AsSpan().IndexOf((ReadOnlySpan<byte>)[0xFF, 0xDA]);
        foreach (byte use in new byte[] { 0x01, 0x10, 0x11, 0x22 })
        {
            data[scan + 8] = use;
            AssertRefused(TiffFiles.Build(JpegPart(jpeg, Rgb, data)), Damaged);
        }

        AssertRefused(TiffFiles.Build(Part(codes, [])), Damaged);
        AssertRefused(TiffFiles.Build(Part([], codes)), Damaged);
    }

    [Fact]
    public void Tables_and_scans_that_only_take_time_are_refused()
    {
        var jpeg = new FlatJpeg(30, 21, Three);
        TiffPart Part(int times) => JpegPart(jpeg, Rgb, jpeg.Make(tables: false))
            .Set(JpegTables, [0xFF, 0xD8, .. Enumerable.Repeat(FlatJpeg.Tables, times).SelectMany(t => t), 0xFF, 0xD9]);
        Assert.Equal(Stored(jpeg), Decode(TiffFiles.Build(Part(2))).Pixels); // the later ones count
        AssertCheap(() => AssertRefused(TiffFiles.Build(Part(3000)), Damaged, "tables"));

        // Each scan of a progressive JPEG goes over the whole picture, however short it is. Skia allows fewer than 100.
        byte[] data = TiffFiles.ProgressiveJpeg(30, 21, 1, 1, 90, [.. Smooth(30, 21, 3).Select(v => (byte)v)]);
        int last = data.AsSpan().LastIndexOf((ReadOnlySpan<byte>)[0xFF, 0xDA]);
        byte[] many = [.. data[..last], .. Enumerable.Repeat(data[last..^2], 500).SelectMany(scan => scan), 0xFF, 0xD9];
        AssertCheap(() => AssertRefused(TiffFiles.Build(JpegPart(jpeg, YCbCr, many)), Damaged));
    }

    [Fact]
    public void Mige_does_not_use_LibTiff()
    {
        string[] files = Directory.GetFiles(AppContext.BaseDirectory, "Mige.*.dll").Where(f => !f.EndsWith("Mige.Tests.dll", StringComparison.Ordinal)).ToArray();
        Assert.Contains(files, f => f.EndsWith("Mige.Codecs.Common.dll", StringComparison.Ordinal));
        Assert.All(files, f => Assert.DoesNotContain(System.Reflection.Assembly.LoadFrom(f).GetReferencedAssemblies(), name => name.Name!.Contains("LibTiff", StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>Changes two SHORTs of a tag in a little-endian file.</summary>
    private static void SetShorts(byte[] file, ushort tag, byte first, byte second)
    {
        int at = Enumerable.Range(0, file.Length - 12).Last(i =>
            file.AsSpan(i).StartsWith((ReadOnlySpan<byte>)[(byte)tag, (byte)(tag >> 8), 3, 0, 2, 0, 0, 0]));
        (file[at + 8], file[at + 10]) = (first, second);
    }

    [Fact]
    public void Ycbcr_without_a_jpeg_uses_the_numbers_of_the_file()
    {
        byte[] pixels = [128, 128, 128, 76, 85, 255, 200, 100, 140, 30, 180, 90];
        TiffPart part = TiffPart.Picture(4, 1, 8, 3, YCbCr, pixels).Set(530, Short, 1, 1);
        Assert.Equal(Expected(0.299, 0.114), Decode(TiffFiles.Build(part)).Pixels);
        Assert.Equal([128, 128, 128, 254, 0, 0], Decode(TiffFiles.Build(part)).Pixels[..6]);

        part.Set(529, Rational, 2126, 10000, 7152, 10000, 722, 10000);
        Assert.Equal(Expected(0.2126, 0.0722), Decode(TiffFiles.Build(part)).Pixels);

        part.Tags[Planar] = (Short, [2]);
        var planes = new TiffPart([.. Enumerable.Range(0, 3).Select(c => pixels.Where((_, i) => i % 3 == c).ToArray())]);
        foreach (var (tag, value) in part.Tags) planes.Tags.Add(tag, value);
        Assert.Equal(Expected(0.2126, 0.0722), Decode(TiffFiles.Build(planes)).Pixels);

        // The numbers of video: black at 16, white at 235.
        TiffPart video = TiffPart.Picture(2, 1, 8, 3, YCbCr, [16, 128, 128, 235, 128, 128]).Set(530, Short, 1, 1)
            .Set(532, Rational, 16, 1, 235, 1, 128, 1, 240, 1, 128, 1, 240, 1);
        Assert.Equal([0, 0, 0, 255, 255, 255], Decode(TiffFiles.Build(video)).Pixels);

        byte[] Expected(double red, double blue) => [.. pixels.Chunk(3).SelectMany(p =>
        {
            double r = p[0] + (2 - 2 * red) * (p[2] - 128), b = p[0] + (2 - 2 * blue) * (p[1] - 128);
            double g = (p[0] - red * r - blue * b) / (1 - red - blue);
            return new[] { r, g, b }.Select(v => (byte)Math.Clamp(Math.Round(v), 0, 255));
        })];
    }

    [Fact]
    public void Old_style_lzw_is_refused_by_name()
    {
        // The codes start with their lowest bit: clear, the four samples, end.
        int[] codes = [256, 10, 200, 30, 40, 257];
        byte[] packed = new byte[7];
        for (int bit = 0; bit < codes.Length * 9; bit++) packed[bit / 8] |= (byte)((codes[bit / 9] >> (bit % 9) & 1) << (bit % 8));
        TiffPart part = TiffPart.Picture(4, 1, 8, 1, Black, packed).Set(259, Short, 5);
        AssertRefused(TiffFiles.Build(part), "old-style LZW", "not supported");
    }

    [Fact]
    public void A_file_without_the_optional_tags_is_read()
    {
        // No RowsPerStrip, and StripByteCounts is missing: one strip with the whole picture.
        TiffPart part = TiffPart.Picture(3, 2, 8, 1, Black, [1, 2, 3, 4, 5, 6]).Set(278, Long);
        Assert.Equal(Grey([1, 2, 3, 4, 5, 6]), Decode(TiffFiles.Build(part)).Pixels);
        Assert.Equal(Grey([1, 2, 3, 4, 5, 6]), Decode(TiffFiles.Build(part.Set(278, Long, uint.MaxValue))).Pixels);
        Assert.Equal(Grey([1, 2, 3, 4, 5, 6]), Decode(TiffFiles.Build(part.Set(279, Long, 0))).Pixels);
        // One bit per sample, no compression.
        TiffPart fax = TiffPart.Picture(8, 1, 1, 1, Black, [0b1010_0000]).Set(258, Short).Set(259, Short).Set(277, Short);
        Assert.Equal(Grey([255, 0, 255, 0, 0, 0, 0, 0]), Decode(TiffFiles.Build(fax)).Pixels);
        // A tag with nonsense that the picture does not need: a resolution of 0/0 far outside, and one of an unknown type.
        part.Set(282, Rational, 0, 0).Set(50000, 99, 7).Set(279, Long);
        part = TiffPart.Picture(3, 2, 8, 1, Black, [1, 2, 3, 4, 5, 6]).Set(282, Rational, 0, 0).Set(50000, 99, 7);
        Assert.Equal(Grey([1, 2, 3, 4, 5, 6]), Decode(TiffFiles.Build(part)).Pixels);
    }

    [Theory]
    [InlineData(8)]
    [InlineData(16)]
    public void A_tiff_that_mige_wrote_comes_back(int depth)
    {
        ushort[] samples = Random(41 * 29 * 3, depth);
        foreach (RgbColorSpace space in Enum.GetValues<RgbColorSpace>())
        {
            var image = (depth == 16 ? new DecodedImage(41, 29, samples) : new DecodedImage(41, 29, [.. samples.Select(s => (byte)s)])) with { ColorSpace = space };
            byte[] file = new TiffImageEncoder().Encode(image, new EncodeOptions());
            TaggedInputTests.AssertSame(image, Decode(file, depth, wanted: null));
            TaggedInputTests.AssertSame(image, Decode(file, depth, space));
        }

        Assert.Empty(_notes);
    }

    // The mark of a Canon CR2 is where mige, and others, put the first pixel.
    [Fact]
    public void A_picture_whose_first_pixel_looks_like_a_CR2_is_no_camera_raw()
    {
        var image = new DecodedImage(2, 1, [(byte)'C', (byte)'R', 2, 0, 0, 0]);
        TaggedInputTests.AssertSame(image, Decode(new TiffImageEncoder().Encode(image, new EncodeOptions())));
    }

    // ---- Colour ----

    [Theory]
    [InlineData(8, RgbColorSpace.DisplayP3)]
    [InlineData(16, RgbColorSpace.DisplayP3)]
    [InlineData(8, RgbColorSpace.AdobeRgb)]
    [InlineData(16, RgbColorSpace.AdobeRgb)]
    public void A_profile_gives_the_numbers_of_the_same_png(int depth, RgbColorSpace space)
    {
        ushort[] samples = Random(31 * 17 * 3, depth);
        var image = (depth == 16 ? new DecodedImage(31, 17, samples) : new DecodedImage(31, 17, [.. samples.Select(s => (byte)s)])) with { ColorSpace = space };
        byte[] png = new PngImageEncoder().Encode(image, new EncodeOptions(BitDepth: depth));
        byte[] tiff = TiffFiles.Compressed(31, 17, 3, depth, samples, Compression.LZW, Photometric.RGB, mode: "wb", predict: true, more: file =>
        {
            byte[] icc = IccProfile.For(space);
            file.SetField(TiffTag.ICCPROFILE, icc.Length, icc);
        });

        foreach (RgbColorSpace? wanted in new RgbColorSpace?[] { RgbColorSpace.Srgb, RgbColorSpace.Rec2020, null })
        {
            var context = new DecodeContext(null, depth, wanted);
            DecodedImage expected = new CommonImageDecoder().Decode(new MemoryStream(png), context);
            TaggedInputTests.AssertSame(expected, Decode(tiff, depth, wanted));
        }

        Assert.NotEqual(Decode(tiff, depth, null).ToString(), Decode(tiff, depth).ToString());
        Assert.Empty(_notes);
    }

    [Fact]
    public void Sixteen_bits_are_reduced_after_the_colour_conversion()
    {
        ushort[] samples = Random(900, 16);
        var image = new DecodedImage(30, 10, samples) { ColorSpace = RgbColorSpace.ProPhotoRgb };
        byte[] file = new TiffImageEncoder().Encode(image, new EncodeOptions());

        ushort[] converted = ColorConversion.Convert(image, ColorConversion.Skia(RgbColorSpace.ProPhotoRgb), RgbColorSpace.Srgb).Pixels16;
        Assert.Equal(converted.Select(v => Scale(v, 65535)), Decode(file).Pixels);
    }

    [Fact]
    public void A_profile_that_cannot_be_used_gives_one_note()
    {
        byte[] good = IccProfile.For(RgbColorSpace.DisplayP3);
        TiffPart Part(byte[] icc) => TiffPart.Picture(2, 1, 8, 3, Rgb, [1, 2, 3, 60, 160, 70]).Set(Icc, icc);
        byte[] cmyk = [.. good[..16], .. "CMYK"u8, .. good[20..]];
        // The last one is longer than the file.
        byte[] cut = TiffFiles.Build(Part(good));
        int length = Enumerable.Range(0, cut.Length - 12).Last(i => cut.AsSpan(i).StartsWith((ReadOnlySpan<byte>)[0x73, 0x87, 7, 0]));
        cut[length + 6] = 8;

        foreach (var (file, reason) in new[]
        {
            (TiffFiles.Build(Part(good[..200])), "damaged"), (TiffFiles.Build(Part([1])), "damaged"), (TiffFiles.Build(Part(cmyk)), "CMYK"),
            (TiffFiles.Build(Part(TaggedInputTests.Icc("GRAY", TaggedInputTests.Table(256, v => v * v)))), "does not fit"), (cut, "damaged"),
        })
        {
            foreach (RgbColorSpace? wanted in new RgbColorSpace?[] { RgbColorSpace.Srgb, RgbColorSpace.DisplayP3, null })
            {
                DecodedImage image = Decode(file, 8, wanted);
                Assert.Equal([1, 2, 3, 60, 160, 70], image.Pixels);
                Assert.Equal((RgbColorSpace.Srgb, true), (image.ColorSpace, image.ColorSpaceNoted));
                string note = Assert.Single(_notes);
                Assert.StartsWith("Tiff decoder: scan.tif: colour profile not used: ", note);
                Assert.Contains(reason, note);
                _notes.Clear();
            }
        }

        new TiffImageDecoder().Decode(new MemoryStream(cut)); // nobody listens
    }

    [Fact]
    public void A_profile_for_grey_works_as_in_a_png()
    {
        byte[] ramp = [.. Enumerable.Range(0, 256).Select(v => (byte)v)];
        byte[] icc = TaggedInputTests.Icc("GRAY", [.. "curv"u8, 0, 0, 0, 0, 0, 0, 0, 1, 2, 0x33, 0, 0]); // gamma 2.2
        byte[] png = TaggedInputTests.Png(0, 8, [0, .. ramp], 256, 1, TaggedInputTests.Iccp(icc));
        byte[] tiff = TiffFiles.Build(TiffPart.Picture(256, 1, 8, 1, Black, ramp).Set(Icc, icc));

        DecodedImage image = Decode(tiff);
        TaggedInputTests.AssertSame(new CommonImageDecoder().Decode(new MemoryStream(png)), image);
        Assert.NotEqual(Grey(ramp), image.Pixels);
        Assert.Empty(_notes);
    }

    // ---- Orientation, extra samples, pages ----

    [Theory]
    [InlineData(1), InlineData(2), InlineData(3), InlineData(4), InlineData(5), InlineData(6), InlineData(7), InlineData(8), InlineData(0), InlineData(9)]
    public void A_turned_picture_is_put_upright(int orientation)
    {
        byte[] pixels = [.. Enumerable.Range(1, 18).Select(v => (byte)(v * 10))];
        DecodedImage upright = ExifOrientationTests.Turned(new DecodedImage(3, 2, pixels), orientation is 0 or 9 ? 1 : orientation);

        DecodedImage image = Decode(TiffFiles.Build(TiffPart.Picture(3, 2, 8, 3, Rgb, pixels).Set(Orientation, Short, orientation)));
        TaggedInputTests.AssertSame(upright, image);

        byte[] deep = TiffFiles.Pack(16, pixels.Select(v => (ushort)(v * 257)), big: false);
        image = Decode(TiffFiles.Build(TiffPart.Picture(3, 2, 16, 3, Rgb, deep).Set(Orientation, Short, orientation)), 16);
        Assert.Equal((upright.Width, upright.Height), (image.Width, image.Height));
        Assert.Equal(upright.Pixels.Select(v => (ushort)(v * 257)), image.Pixels16);
    }

    [Theory]
    [InlineData(8, false)]
    [InlineData(8, true)]
    [InlineData(16, false)]
    [InlineData(16, true)]
    public void Extra_samples_are_dropped(int bits, bool planar)
    {
        // R, G, B, something, alpha: full, half, none, and a colour that is more than its alpha.
        int max = (1 << bits) - 1, half = max / 2 + 1;
        ushort[] samples = [.. new[] { 10, 20, max, 9, max, 10, 20, half, 9, half, 10, 20, 30, 9, 0, max, 20, 30, 9, 40 }.Select(v => (ushort)v)];
        IEnumerable<ushort>[] parts = planar ? [.. Enumerable.Range(0, 5).Select(c => samples.Where((_, i) => i % 5 == c))] : [samples];
        TiffPart part = TiffPart.Picture(4, 1, bits, 5, Rgb, [.. parts.Select(p => TiffFiles.Pack(bits, p, big: false))]);
        part.Set(278, Long, 1).Set(Planar, Short, planar ? 2 : 1);

        ushort[] stored = [.. samples.Where((_, i) => i % 5 < 3)];
        AssertPixels(stored, bits, Decode(TiffFiles.Build(part), 16)); // no word about them
        AssertPixels(stored, bits, Decode(TiffFiles.Build(part.Set(ExtraSamples, Short, 0, 2)), 16)); // alpha, not multiplied

        ushort Divided(int colour, int alpha) => (ushort)Math.Min(max, Math.Round(colour * (double)max / alpha, MidpointRounding.AwayFromZero));
        ushort[] expected = [10, 20, (ushort)max, Divided(10, half), Divided(20, half), (ushort)max, 0, 0, 0, (ushort)max, Divided(20, 40), Divided(30, 40)];
        AssertPixels(expected, bits, Decode(TiffFiles.Build(part.Set(ExtraSamples, Short, 0, 1)), 16));
    }

    [Fact]
    public void Extra_samples_of_a_grey_picture_are_dropped()
    {
        TiffPart part = TiffPart.Picture(3, 1, 8, 2, Black, [50, 100, 50, 0, 50, 255]);
        Assert.Equal(Grey([50, 50, 50]), Decode(TiffFiles.Build(part)).Pixels);
        Assert.Equal(Grey([128, 0, 50]), Decode(TiffFiles.Build(part.Set(ExtraSamples, Short, 1))).Pixels);
        part.Set(262, Short, White);
        Assert.Equal(Grey([127, 0, 205]), Decode(TiffFiles.Build(part)).Pixels);
    }

    private static TiffPart Flat(byte grey, int width = 2) => TiffPart.Picture(width, 1, 8, 1, Black, [.. Enumerable.Repeat(grey, width)]);

    private List<(int Index, int Count, DecodedImage Image)> DecodeAll(byte[] file)
    {
        var images = new List<(int Index, int Count, DecodedImage Image)>();
        int count = new TiffImageDecoder(_notes.Add).DecodeAll(new MemoryStream(file), new DecodeContext("scan.tif"), (i, n, image) => images.Add((i, n, image)));
        Assert.Equal(count, images.Count);
        return images;
    }

    [Fact]
    public void Small_copies_and_masks_are_passed_over()
    {
        byte[] file = TiffFiles.Build(
            Flat(1).Set(Subfile, Long, 1), Flat(2).Set(Subfile, Long, 4), Flat(3).Set(OldSubfile, Short, 2), Flat(4).Set(262, Short, Mask),
            Flat(5, 7), Flat(6).Set(Subfile, Long, 2), Flat(7).Set(Subfile, Long, 1), Flat(8).Set(OldSubfile, Short, 3));

        DecodedImage image = Decode(file);
        Assert.Equal(7, image.Width);
        Assert.Equal(5, image.Pixels[0]);
        Assert.Equal("Tiff decoder: scan.tif: the file holds 3 images; converted the first one", Assert.Single(_notes));

        _notes.Clear();
        Assert.Equal([(1, 3, 5), (2, 3, 6), (3, 3, 8)], DecodeAll(file).Select(i => (i.Index, i.Count, (int)i.Image.Pixels[0])));
        Assert.Empty(_notes);
        Assert.Equal((1, 1), DecodeAll(TiffFiles.Build(Flat(1).Set(Subfile, Long, 1), Flat(9))).Select(i => (i.Index, i.Count)).Single());
    }

    [Fact]
    public void All_images_are_checked_before_the_first_is_given()
    {
        byte[] file = TiffFiles.Build(Flat(1), Flat(2).Set(259, Short, 50000));
        var seen = new List<int>();
        var ex = Assert.Throws<MigeConversionException>(() =>
            new TiffImageDecoder().DecodeAll(new MemoryStream(file), new DecodeContext(), (i, _, _) => seen.Add(i)));
        Assert.Contains("compression 50000", ex.Message);
        Assert.Contains("image 2", ex.Message);
        Assert.Empty(seen);
        Assert.Equal(1, Decode(file).Pixels[0]); // the first one alone is good
    }

    [Fact]
    public void All_images_get_numbers_only_when_there_are_several()
    {
        var (decoders, encoders) = Registries();
        var converter = new ImageConverter(decoders, encoders);
        string one = Write("one.tif", TiffFiles.Build(Flat(1))), two = Write("two.tif", TiffFiles.Build(Flat(1), Flat(2)));
        Assert.Equal([Path.Combine(_folder, "a.png")], converter.ConvertAll(one, Path.Combine(_folder, "a.png")));
        Assert.Equal([Path.Combine(_folder, "b-1.png"), Path.Combine(_folder, "b-2.png")], converter.ConvertAll(two, Path.Combine(_folder, "b.png")));
    }

    // ---- What is refused ----

    public static TheoryData<int, int, int, string[]> OtherInks => new()
    {
        { Separated, 8, 4, ["CMYK"] }, { 8, 8, 3, ["CIELab"] }, { 9, 8, 3, ["ICCLab"] }, { 10, 8, 3, ["ITULab"] },
        { 32844, 16, 1, ["LogL"] }, { 32845, 16, 3, ["LogLuv"] }, { 777, 8, 3, ["photometric interpretation 777"] },
        { Cfa, 16, 1, ["camera RAW"] }, { LinearRaw, 16, 3, ["camera RAW"] },
        { Black, 3, 1, ["3 bits"] }, { Black, 12, 1, ["12 bits"] }, { Black, 32, 1, ["32 bits"] }, { Rgb, 4, 3, ["4 bits"] },
        { Rgb, 32, 3, ["32 bits"] }, { Palette, 16, 1, ["16 bits"] }, { YCbCr, 16, 3, ["16 bits"] },
        { Rgb, 8, 2, ["2 samples"] }, { YCbCr, 8, 2, ["2 samples"] },
    };

    [Theory, MemberData(nameof(OtherInks))]
    public void Other_kinds_are_refused_by_name(int photometric, int bits, int channels, string[] words) =>
        AssertRefused(TiffFiles.Build(TiffPart.Picture(2, 2, bits, channels, photometric, new byte[64])), words);

    [Fact]
    public void Other_tags_are_refused_by_name()
    {
        TiffPart Part() => TiffPart.Picture(2, 2, 8, 3, Rgb, new byte[64]);
        void Refused(TiffPart part, params string[] words) => AssertRefused(TiffFiles.Build(part), words);

        Refused(Part().Set(258, Short, 8, 8, 16), "different depths");
        Refused(Part().Set(262, Short), "photometric interpretation");
        Refused(Part().Set(262, Short, Separated).Set(332, Short, 2), "inks");
        Refused(Part().Set(SampleFormat, Short, 2, 2, 2), "signed");
        Refused(Part().Set(SampleFormat, Short, 3), "8-bit floating point");
        Refused(Part().Set(SampleFormat, Short, 1, 3, 1), "samples of different formats");
        Refused(Part().Set(SampleFormat, Short, 5, 5, 5), "sample format 5");
        Refused(Part().Set(Planar, Short, 3), "planar configuration 3");
        foreach (var (code, name) in new[] { (6, "old-style JPEG"), (34712, "JPEG 2000"), (34887, "LERC"), (50000, "Zstandard"), (50001, "WebP"), (50002, "JPEG XL"), (61000, "") })
        {
            Refused(Part().Set(259, Short, code), $"compression {code}", name);
        }

        Refused(Part().Set(259, Short, 5).Set(317, Short, 3), "predictor 3");
        Refused(TiffPart.Picture(2, 2, 4, 1, Black, new byte[4]).Set(259, Short, 5).Set(317, Short, 2), "predictor", "4 bits");
        Refused(TiffPart.Picture(2, 2, 16, 1, Black, new byte[8]).Set(259, Short, 7), "JPEG", "16 bits");
        // Without a JPEG only YCbCr with all its samples is read; 2x2 is what it means when the tag is missing.
        Refused(Part().Set(262, Short, YCbCr), "YCbCr", "subsampl");
        Refused(Part().Set(262, Short, YCbCr).Set(530, Short, 2, 1), "YCbCr", "subsampl");
    }

    [Theory]
    [InlineData("cfa")]
    [InlineData("linear")]
    [InlineData("cr2")]
    [InlineData("reduced")]
    [InlineData("later")]
    public void A_camera_raw_without_a_name_is_refused_and_not_its_preview(string kind)
    {
        TiffPart Preview(params TiffPart[] subs)
        {
            var preview = new TiffPart(new byte[12]) { SubIfds = subs };
            foreach (var (tag, value) in TiffPart.Picture(2, 2, 8, 3, Rgb, new byte[12]).Tags) preview.Tags.Add(tag, value);
            return preview;
        }

        TiffPart Raw(int photometric) => TiffPart.Picture(4, 4, 16, 1, photometric, new byte[32]).Set(259, Short, 34713);
        byte[] file = kind switch
        {
            // Nikon and Sony: the sensor data is in a SubIFD, beside a larger preview.
            "cfa" => TiffFiles.Build(Preview(Preview().Set(Subfile, Long, 1), Raw(Cfa))),
            "linear" => TiffFiles.Build(Preview(Raw(LinearRaw))),
            "later" => TiffFiles.Build(Preview(), Raw(Cfa)),
            "reduced" => TiffFiles.Build(Preview().Set(Subfile, Long, 1)),
            // Canon: a mark after the header, and the first IFD right behind it.
            _ => Cr2(),
        };
        AssertRefused(file, "camera RAW");
        var ex = Assert.Throws<MigeConversionException>(() => DecodeAll(file));
        Assert.Contains("camera RAW", ex.Message);

        string path = Write("photo", file); // no extension
        var (decoders, encoders) = Registries();
        ex = Assert.Throws<MigeConversionException>(() => new ImageConverter(decoders, encoders).Convert(path, Path.Combine(_folder, "x.png")));
        Assert.Contains("camera RAW", ex.Message);
        Assert.False(File.Exists(Path.Combine(_folder, "x.png")));
    }

    private static byte[] Cr2()
    {
        byte[] plain = TiffFiles.Build(Flat(1).Set(273, Long, 8));
        int ifd = BitConverter.ToInt32(plain, 4);
        // The entries hold all their values, so the IFD can move.
        return [.. "II*\0"u8, 16, 0, 0, 0, .. "CR"u8, 2, 0, 0, 0, 0, 0, .. plain[ifd..]];
    }

    // ---- Damage ----

    [Fact]
    public void A_header_that_asks_for_a_huge_picture_fails_at_once()
    {
        TiffPart Huge(int compression, int bits, int channels, int photometric, long width = 60000, long height = 60000) =>
            TiffPart.Picture(1, 1, bits, channels, photometric, new byte[100]).Set(256, Long, width).Set(257, Long, height)
                .Set(278, Long, height).Set(259, Short, compression);
        long before = GC.GetAllocatedBytesForCurrentThread();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        foreach (int compression in new[] { 1, 5, 7, 8, 32773, 32946 })
        {
            AssertRefused(TiffFiles.Build(Huge(compression, 8, 3, Rgb)), Damaged);
            AssertRefused(TiffFiles.Build(Huge(compression, 16, 3, Rgb)), compression == 7 ? "16 bits" : Damaged);
            AssertRefused(TiffFiles.Build(Huge(compression, 8, 1, Black, uint.MaxValue, uint.MaxValue)));
            AssertRefused(TiffFiles.Build(Huge(compression, 8, 1, Black, 0)), Damaged);
            // As many strips as rows, and a tile that is larger than all memory.
            AssertRefused(TiffFiles.Build(Huge(compression, 8, 3, Rgb).Set(278, Long, 1)), Damaged);
            AssertRefused(TiffFiles.Build(Huge(compression, 8, 3, Rgb).Set(278, Long, 0)), Damaged);
            AssertRefused(TiffFiles.Build(Huge(compression, 8, 3, Rgb, 10, 10).Set(322, Long, 1 << 30).Set(323, Long, 1 << 30)), Damaged);
            AssertRefused(TiffFiles.Build(Huge(compression, 8, 3, Rgb, 10, 10).Set(322, Long, 0).Set(323, Long, 16)), Damaged);
            AssertRefused(TiffFiles.Build(Huge(compression, 8, 3, Rgb, 10, 10).Set(279, Long, int.MaxValue)), Damaged);
        }

        // An IFD, a tag and a list of images that go on for ever.
        AssertRefused([.. "II+\0"u8, 8, 0, 0, 0, 16, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0x7F, .. new byte[50]], Damaged);
        AssertRefused(TiffFiles.Build(Flat(1).Set(259, Short, 5).Set(JpegTables, Undefined, 1)).Replace([91, 1, 7, 0, 1, 0, 0, 0], [91, 1, 7, 0, 255, 255, 255, 127]), Damaged);
        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 5);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 50_000_000);
    }

    private const ushort JpegTables = 347;

    /// <summary>Little-endian IFDs with these entries behind a header and <paramref name="data"/>, which starts at 8.</summary>
    private static byte[] Chain(byte[] data, int count, params (int Tag, int Type, int Count, int Value)[] entries)
    {
        var file = new MemoryStream();
        var writer = new BinaryWriter(file);
        int first = 8 + data.Length, size = 6 + 12 * entries.Length;
        writer.Write("II*\0"u8);
        writer.Write(first);
        writer.Write(data);
        for (int i = 0; i < count; i++)
        {
            writer.Write((ushort)entries.Length);
            foreach (var (tag, type, values, value) in entries)
            {
                writer.Write((ushort)tag);
                writer.Write((ushort)type);
                writer.Write(values);
                writer.Write(value);
            }

            writer.Write(i == count - 1 ? 0 : first + (i + 1) * size);
        }

        return file.ToArray();
    }

    /// <summary>The limits are generous, for a slow machine: the decoder needs a small part of them.</summary>
    private static void AssertCheap(Action action)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        action();
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 60_000_000);
        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 5);
    }

    [Fact]
    public void Many_images_that_share_long_values_are_read_quickly()
    {
        const int million = 1_000_000;
        // One black pixel. Each tag that is not needed as a whole has a million values, all of them 0.
        (int, int, int, int)[] entries =
        [
            (254, 1, million, 8), (255, 1, million, 8), (256, 4, 1, 1), (257, 4, 1, 1), (258, 3, 1, 8), (259, 3, 1, 1), (262, 1, million, 8),
            (273, 4, 1, 8), (274, 1, million, 8), (277, 3, 1, 1), (279, 4, 1, 1), (330, 1, million, 8), (338, 1, million, 8),
        ];
        byte[] file = Chain(new byte[million], 200, entries);
        AssertCheap(() => Assert.Equal([255, 255, 255], Decode(file).Pixels)); // 0 in tag 262 is "white is zero"
        AssertCheap(() => Assert.Equal(200, DecodeAll(file).Count));

        // As many depths as the picture has samples are needed, and no more.
        entries[4] = (258, 1, million, 8);
        AssertCheap(() => AssertRefused(Chain(new byte[million], 200, entries), "0 bits"));
    }

    [Fact]
    public void Directories_that_overlap_are_refused()
    {
        const int count = 40, entries = 65535;
        byte[] file = new byte[8 + 12 * count + 2 + 12 * entries + 4];
        "II*\0\u0008\0\0\0"u8.CopyTo(file);
        for (int i = 0; i < entries + count; i++)
        {
            int at = 10 + 12 * i;
            // The tag. 50706 would make it a DNG.
            if (at + 2 <= file.Length && i != 50706) BitConverter.TryWriteBytes(file.AsSpan(at), (ushort)i);
        }

        // Each directory starts in the last two bytes of an entry of the one before.
        for (int i = 0; i < count; i++)
        {
            BitConverter.TryWriteBytes(file.AsSpan(8 + 12 * i), (ushort)entries);
            BitConverter.TryWriteBytes(file.AsSpan(10 + 12 * i + 12 * entries), i == count - 1 ? 0 : 8 + 12 * (i + 1));
        }

        AssertCheap(() => AssertRefused(file, Damaged));
        AssertCheap(() => Assert.Contains("overlap", Assert.Throws<MigeConversionException>(() => DecodeAll(file)).Message));
    }

    [Fact]
    public void A_list_of_very_many_images_ends()
    {
        byte[] file = TiffFiles.Build(Flat(5));
        int at = file.Length;
        // Behind the picture, 100,000 empty directories.
        file = [.. file, .. Enumerable.Range(1, 100_000).SelectMany(i => (byte[])[0, 0, .. BitConverter.GetBytes(i == 100_000 ? 0 : at + 6 * i)])];
        BitConverter.GetBytes(at).CopyTo(file, at - 4);
        Assert.Equal(Grey([5, 5]), Decode(file).Pixels);
        Assert.Contains("more than 65535 images", Assert.Single(_notes));
        Assert.Contains("more than 65535 images", Assert.Throws<MigeConversionException>(() => DecodeAll(file)).Message);
    }

    public static TheoryData<string, uint, string> BadLinks => new()
    {
        { "after the end", 99999999, "not complete" }, { "to itself", 0, "no end" }, { "to the second", 1, "no end" }, { "to the header", 4, "" },
    };

    [Theory, MemberData(nameof(BadLinks))]
    public void A_bad_link_ends_the_list_after_a_full_image(string kind, uint link, string reason)
    {
        byte[] Linked(params TiffPart[] parts)
        {
            byte[] file = TiffFiles.Build(parts);
            int first = BitConverter.ToInt32(file, 4);
            uint second = BitConverter.ToUInt32(file, first + 2 + 12 * BitConverter.ToUInt16(file, first));
            BitConverter.GetBytes(link == 0 ? (uint)first : link == 1 && second != 0 ? second : link).CopyTo(file, file.Length - 4);
            return file;
        }

        byte[] three = Linked(Flat(1), Flat(2), Flat(3));
        Assert.Equal(Grey([1, 1]), Decode(three).Pixels);
        string note = Assert.Single(_notes);
        Assert.StartsWith("Tiff decoder: scan.tif: ", note);
        Assert.Contains("converted the first one", note);
        Assert.Contains(reason, note);
        Assert.Contains(Damaged, Assert.Throws<MigeConversionException>(() => DecodeAll(three)).Message);
        _notes.Clear();

        Assert.Equal(Grey([9, 9]), Decode(Linked(Flat(1).Set(Subfile, Long, 1), Flat(9))).Pixels);
        AssertRefused(Linked(Flat(1), Flat(2).Set(262, Short, Cfa)), "camera RAW"); // also with a list that is damaged
        if (kind != "to the header") AssertRefused(Linked(Flat(1).Set(Subfile, Long, 1), Flat(2).Set(Subfile, Long, 1)), Damaged);
    }

    // ---- Oddities of good files ----

    private static TiffPart Packed(int compression, int bits, int channels, int photometric, int tile = 0)
    {
        const int width = 24, height = 20, rows = 8;
        ushort[] samples = Smooth(width, height, channels);
        byte[] file = TiffFiles.Compressed(width, height, channels, bits, samples, (Compression)compression, (Photometric)photometric, tile: tile, rowsPerStrip: rows);
        using var tiff = Tiff.ClientOpen("test", "r", new MemoryStream(file), new TiffStream());
        byte[][] units = [.. Enumerable.Range(0, tile > 0 ? tiff.NumberOfTiles() : tiff.NumberOfStrips()).Select(i =>
        {
            byte[] unit = new byte[tile > 0 ? tiff.RawTileSize(i) : tiff.RawStripSize(i)];
            Assert.Equal(unit.Length, tile > 0 ? tiff.ReadRawTile(i, unit, 0, unit.Length) : tiff.ReadRawStrip(i, unit, 0, unit.Length));
            return unit;
        })];
        TiffPart part = TiffPart.Picture(width, height, bits, channels, photometric, units).Set(259, Short, compression).Set(278, Long, rows);
        if (tile > 0) part.Set(278, Long).Set(322, Long, tile).Set(323, Long, tile);
        if (compression == 7) part.Set(JpegTables, tiff.GetField(TiffTag.JPEGTABLES)[1].GetBytes());
        return part;
    }

    public static TheoryData<int, int, ushort, long[]> Oddities()
    {
        var data = new TheoryData<int, int, ushort, long[]>();
        foreach (int compression in new[] { 5, 7, 8, 32773 })
        {
            if (compression is not (5 or 8)) data.Add(compression, Short, 317, [1]); // Predictor
            else data.Add(compression, Long, 317, [1]);
            if (compression != 7) data.Add(compression, Undefined, JpegTables, [1, 2, 3, 4, 5, 6]);
            data.Add(compression, Short, ColorMap, [1, 2, 3, 4, 5]);
            data.Add(compression, Long, Planar, [1]);
            data.Add(compression, Long, 266, [1]); // FillOrder
            data.Add(compression, Short, 530, [2, 2]);
            data.Add(compression, 0, 273, []);
            data.Add(compression, Short, 258, [8, 8, 8, 8]);
        }

        return data;
    }

    [Theory, MemberData(nameof(Oddities))]
    public void A_tag_that_the_picture_does_not_need_does_no_harm(int compression, int type, ushort tag, long[] values)
    {
        TiffPart Part() => Packed(compression, 8, 3, Rgb);
        byte[] expected = [.. Smooth(24, 20, 3).Select(s => (byte)s)];
        DecodedImage plain = Decode(TiffFiles.Build(Part()));
        if (compression == 7) Assert.InRange(expected.Zip(plain.Pixels, (e, a) => Math.Abs(e - a)).Max(), 0, 12);
        else Assert.Equal(expected, plain.Pixels);

        TiffPart part = Part();
        if (tag == 273) part = part.With([1, 2, 3, 4]); // one strip more than the picture needs
        else part.Set(tag, (ushort)type, values);
        TaggedInputTests.AssertSame(plain, Decode(TiffFiles.Build(part)));
        Assert.Empty(_notes);
    }

    /// <summary>A file with nothing but zeros between its start and its end, which are the only parts in memory.</summary>
    private sealed class SparseStream(byte[] start, long endAt, byte[] end) : Stream
    {
        public override long Position { get; set; }
        public override long Length => endAt + end.Length;
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;

        public override int Read(byte[] buffer, int offset, int count)
        {
            count = (int)Math.Min(count, Length - Position);
            for (int i = 0; i < count; i++, Position++)
            {
                buffer[offset + i] = Position < start.Length ? start[Position] : Position >= endAt ? end[Position - endAt] : (byte)0;
            }

            return Math.Max(count, 0);
        }

        public override long Seek(long offset, SeekOrigin origin) =>
            Position = offset + (origin == SeekOrigin.Begin ? 0 : origin == SeekOrigin.Current ? Position : Length);

        public override void Flush() => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Theory]
    [InlineData(5, 0)]
    [InlineData(5, 16)]
    [InlineData(7, 0)]
    [InlineData(7, 16)]
    [InlineData(8, 0)]
    [InlineData(8, 16)]
    public void Data_after_the_first_5_gigabytes_is_read(int compression, int tile)
    {
        const long far = 5L << 30;
        TiffPart part = Packed(compression, 8, 3, Rgb, tile);
        DecodedImage expected = Decode(TiffFiles.Build(part));

        long next = far;
        long[] offsets = [.. part.Units.Select(unit => (next += unit.Length) - unit.Length)];
        part.Set((ushort)(tile > 0 ? 324 : 273), Long8, offsets);
        part.Set((ushort)(tile > 0 ? 325 : 279), Long8, [.. part.Units.Select(unit => (long)unit.Length)]);
        using var file = new SparseStream(TiffFiles.Build(false, true, part), far, [.. part.Units.SelectMany(unit => unit)]);
        TaggedInputTests.AssertSame(expected, new TiffImageDecoder().Decode(file));
    }

    [Theory]
    [InlineData(32773)]
    [InlineData(5)]
    [InlineData(7)]
    [InlineData(8)]
    public void Strips_that_share_much_data_are_refused_quickly(int compression)
    {
        // Each strip is one pixel, and says that it needs all of the data.
        const int count = 100_000;
        byte[] data = new byte[1_000_000];
        using (var packed = new MemoryStream(data))
        {
            // Good data for one pixel, and much behind it.
            if (compression == 32773) packed.Write([0, 77]);
            else if (compression == 5) packed.Write([0x80, 0x13, 0x40]); // clear, 77
            else if (compression == 7) packed.Write(new FlatJpeg(1, 1, (1, 1, 1)).Make());
            else using (var zlib = new System.IO.Compression.ZLibStream(packed, System.IO.Compression.CompressionMode.Compress, leaveOpen: true)) zlib.WriteByte(77);
        }

        TiffPart part = TiffPart.Picture(1, count, 8, 1, Black, data).Set(259, Short, compression).Set(278, Long, 1);
        part.Set(273, Long, [.. Enumerable.Repeat(8L, count)]).Set(279, Long, [.. Enumerable.Repeat((long)data.Length, count)]);
        byte[] file = TiffFiles.Build(part);
        AssertCheap(() => AssertRefused(file, Damaged, "share"));
    }

    [Theory]
    [InlineData(32773)]
    [InlineData(5)]
    [InlineData(7)]
    [InlineData(8)]
    public void The_most_that_strips_can_share_is_read_quickly(int compression)
    {
        // One pixel each, and 1000 bytes that say it.
        int count = compression == 7 ? 50_000 : 200_000;
        using var packed = new MemoryStream();
        if (compression == 32773) packed.Write([0, 77]);
        else if (compression == 5) packed.Write([0x80, 0x13, 0x40]); // clear, 77
        else if (compression == 7) packed.Write(new FlatJpeg(1, 1, (1, 1, 1)) { Value = (_, _, _) => 77 }.Make());
        else using (var zlib = new System.IO.Compression.ZLibStream(packed, System.IO.Compression.CompressionMode.Compress, leaveOpen: true)) zlib.WriteByte(77);
        byte[] data = packed.ToArray();
        Array.Resize(ref data, 1000);
        TiffPart part = TiffPart.Picture(1, count, 8, 1, Black, data).Set(259, Short, compression).Set(278, Long, 1);
        part.Set(273, Long, [.. Enumerable.Repeat(8L, count)]).Set(279, Long, [.. Enumerable.Repeat(1000L, count)]);
        byte[] file = TiffFiles.Build(part);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.All(Decode(file).Pixels, v => Assert.Equal(77, v));
        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 10);
    }

    [Theory]
    [InlineData(64)]
    [InlineData(1024)] // the blank tile has 16 KB
    public void Blank_tiles_can_share_their_data(int tile)
    {
        const int across = 6;
        byte[] blank = [.. Enumerable.Repeat((byte[])[0x81, 200], tile * tile / 128).SelectMany(run => run)];
        byte[] other = [.. Enumerable.Range(0, tile * tile / 128).SelectMany(i => (byte[])[0x81, (byte)i])];
        TiffPart part = TiffPart.Picture(across * tile, across * tile, 8, 1, Black, blank, other).Set(259, Short, 32773).Set(278, Long);
        part.Set(322, Long, tile).Set(323, Long, tile);
        long[] offsets = [.. Enumerable.Repeat(8L, across * across)];
        offsets[8] = 8 + blank.Length; // the third of the second row
        part.Set(324, Long, offsets).Set(325, Long, [.. Enumerable.Repeat((long)blank.Length, offsets.Length)]);
        byte[] file = TiffFiles.Build(part);
        Assert.True(blank.Length * offsets.Length > file.Length);

        byte[] pixels = Decode(file).Pixels;
        int width = across * tile;
        for (int y = 0; y < width; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int inX = x - 2 * tile, inY = y - tile;
                bool isOther = inX >= 0 && inX < tile && inY >= 0 && inY < tile;
                int expected = isOther ? (byte)((inY * tile + inX) / 128) : 200;
                if (pixels[(y * width + x) * 3] != expected) Assert.Fail($"{x}, {y}: {pixels[(y * width + x) * 3]} instead of {expected}");
            }
        }
    }

    [Fact]
    public void A_predictor_of_another_type_is_still_used()
    {
        // 10, and then the differences.
        using var packed = new MemoryStream();
        using (var zlib = new System.IO.Compression.ZLibStream(packed, System.IO.Compression.CompressionMode.Compress, leaveOpen: true)) zlib.Write([10, 5, 5, 250]);
        TiffPart part = TiffPart.Picture(4, 1, 8, 1, Black, packed.ToArray()).Set(259, Short, 8).Set(317, Long, 2);
        Assert.Equal(Grey([10, 15, 20, 14]), Decode(TiffFiles.Build(part)).Pixels);
    }

    [Fact]
    public void Wrong_numbers_that_do_not_matter_are_put_right()
    {
        TiffPart Part() => TiffPart.Picture(3, 2, 8, 1, Black, [1, 2, 3, 4, 5, 6]);
        byte[] expected = Grey([1, 2, 3, 4, 5, 6]);
        Assert.Equal(expected, Decode(TiffFiles.Build(Part().Set(279, Long, 1_000_000))).Pixels); // the size of its data
        Assert.Equal(expected, Decode(TiffFiles.Build(Part().Set(278, Long, 0))).Pixels); // rows per strip
        AssertRefused(TiffFiles.Build(Part().Set(279, Long, 5)), Damaged);

        // No number of samples, but three depths.
        TiffPart rgb = TiffPart.Picture(2, 1, 8, 3, Rgb, [1, 2, 3, 4, 5, 6]).Set(277, Short);
        Assert.Equal([1, 2, 3, 4, 5, 6], Decode(TiffFiles.Build(rgb)).Pixels);
        AssertRefused(TiffFiles.Build(rgb.Set(258, Short, 8, 8, 16)), "different depths");
    }

    [Fact]
    public void A_packbits_run_past_the_end_of_the_strip_is_cut()
    {
        TiffPart Part(params byte[] data) => TiffPart.Picture(4, 1, 8, 1, Black, data).Set(259, Short, 32773);
        Assert.Equal(Grey([7, 7, 7, 7]), Decode(TiffFiles.Build(Part(0xFB, 7))).Pixels); // six times 7
        Assert.Equal(Grey([1, 2, 3, 4]), Decode(TiffFiles.Build(Part(5, 1, 2, 3, 4, 5, 6))).Pixels);
        AssertRefused(TiffFiles.Build(Part(0xFE, 7)), Damaged); // three times 7

        // A strip that is unpacked in pieces, with runs that go over the ends of rows and pieces.
        const int width = 5000, height = 4000;
        byte[] runs = [.. Enumerable.Range(0, width * height / 125).SelectMany(i => (byte[])[0x84, (byte)i])];
        DecodedImage large = Decode(TiffFiles.Build(TiffPart.Picture(width, height, 8, 1, Black, [1, 0, 0, .. runs]).Set(259, Short, 32773)));
        Assert.True(Enumerable.Range(2, width * height - 2).All(i => large.Pixels[i * 3] == (byte)((i - 2) / 125)));
    }

    [Fact]
    public void A_tif_that_is_no_tiff_always_gives_the_same_error()
    {
        var (decoders, encoders) = Registries();
        byte[] png = new PngImageEncoder().Encode(new DecodedImage(1, 1, [1, 2, 3]), new EncodeOptions());
        foreach (byte[] file in new[] { png, [], [.. "II"u8], [.. "II*\0"u8], new byte[100] })
        {
            foreach (string name in new[] { "a.tif", "a.TIFF" })
            {
                string path = Write(name, file);
                var ex = Assert.Throws<MigeConversionException>(() => new ImageConverter(decoders, encoders).Convert(path, Path.Combine(_folder, "x.png")));
                Assert.Equal("Tiff decoder: this is not a TIFF file", ex.Message);
            }
        }

        Assert.IsType<CommonImageDecoder>(decoders.Resolve(Write("png", png))); // the TIFF decoder does not take it
    }

    [Fact]
    public async Task A_folder_with_dngs_and_tiffs_is_converted_in_parallel()
    {
        var (decoders, encoders) = Registries();
        byte[] dng = SyntheticDng.LinearRaw(2, 2, [.. Enumerable.Repeat((ushort)30000, 12)]);
        var items = new List<BatchWorkItem>();
        for (int i = 0; i < 40; i++)
        {
            var (name, file) = (i % 4) switch
            {
                0 => ("a.dng", dng),
                1 => ("b.tif", dng),
                2 => ("c.tif", TiffFiles.Build(Flat((byte)i, 5))),
                _ => ("d.tiff", i % 8 == 3 ? TiffFiles.Build(Flat(1).Set(259, Short, 50000)) : TiffFiles.Build(Flat((byte)i, 5))),
            };
            Assert.Equal(i % 4 < 2 ? typeof(DngImageDecoder) : typeof(TiffImageDecoder), decoders.Resolve(Write($"{i}{name}", file))!.GetType());
            items.Add(new BatchWorkItem(Path.Combine(_folder, $"{i}{name}"), Path.Combine(_folder, $"{i}.png")));
        }

        BatchResult result = await new BatchConverter(decoders, encoders).ConvertBatchAsync(items, "png", maxDegreeOfParallelism: 8);
        Assert.Equal([3, 11, 19, 27, 35], result.Failures.Select(f => items.IndexOf(f.Item)).Order());
        for (int i = 0; i < 40; i++)
        {
            if (i % 8 == 3) continue;
            DecodedImage image = SkiaImageReader.DecodeToRgb24(File.OpenRead(items[i].OutputPath));
            Assert.Equal(i % 4 < 2 ? 2 : 5, image.Width);
            if (i % 4 >= 2) Assert.Equal(i, image.Pixels[0]);
        }
    }

    [Theory]
    [InlineData(Compression.NONE)]
    [InlineData(Compression.ADOBE_DEFLATE)]
    [InlineData(Compression.LZW)]
    public void A_large_picture_in_one_strip_takes_no_third_copy(Compression compression)
    {
        const int width = 2000, height = 2000; // 24 MB
        ushort[] samples = Random(width * height * 3, 16);
        byte[] file = compression != Compression.NONE
            ? TiffFiles.Compressed(width, height, 3, 16, samples, compression, Photometric.RGB, rowsPerStrip: height)
            : new TiffImageEncoder().Encode(new DecodedImage(width, height, samples), new EncodeOptions());
        AssertOneDecoder(file);
        long before = GC.GetAllocatedBytesForCurrentThread();
        DecodedImage image = new TiffImageDecoder().Decode(new MemoryStream(file), new DecodeContext(null, 16));
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(samples, image.Pixels16);
        // The result, and the strip as it is stored; an uncompressed one is read in pieces.
        Assert.InRange(allocated, 24_000_000, 28_000_000 + (compression != Compression.NONE ? file.Length : 0));
    }

    private string Write(string name, byte[] bytes)
    {
        string path = Path.Combine(_folder, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static (DecoderRegistry, EncoderRegistry) Registries()
    {
        var (decoders, encoders) = (new DecoderRegistry(), new EncoderRegistry());
        Program.RegisterBuiltIns(decoders, encoders, null, DngDecodeOptions.Default);
        return (decoders, encoders);
    }
}

/// <summary>Damaged TIFF files: an image or a clean error, and nothing on the console, which these tests replace.</summary>
[Collection(ConsoleCollection.Name)]
public sealed class DamagedTiffTests : IDisposable
{
    private readonly TextWriter _out = Console.Out, _error = Console.Error;
    private readonly StringWriter _console = new();

    public DamagedTiffTests()
    {
        Console.SetOut(_console);
        Console.SetError(_console);
    }

    public void Dispose()
    {
        Console.SetOut(_out);
        Console.SetError(_error);
    }

    public static TheoryData<string> Kinds => ["none", "lzw", "deflate", "packbits", "jpeg", "ycbcr", "greyjpeg", "planes", "tiles", "palette", "big"];

    private static byte[] File(string kind)
    {
        const int width = 24, height = 20;
        ushort[] Smooth(int channels, int max) => [.. Enumerable.Range(0, width * height * channels).Select(i => (ushort)(i / channels * (i / channels) / 500 % max))];
        byte[] Make(Compression compression, int channels, int bits, Photometric photometric, int tile = 0, string mode = "w", Action<Tiff>? more = null) =>
            TiffFiles.Compressed(width, height, channels, bits, Smooth(channels, 1 << Math.Min(bits, 8)), compression, photometric, false, tile, 8, mode, more: more);
        return kind switch
        {
            "none" => Make(Compression.NONE, 3, 16, Photometric.RGB),
            "lzw" => Make(Compression.LZW, 3, 8, Photometric.RGB, more: t => t.SetField(TiffTag.PREDICTOR, Predictor.HORIZONTAL)),
            "deflate" => Make(Compression.ADOBE_DEFLATE, 3, 16, Photometric.RGB, mode: "wb"),
            "packbits" => Make(Compression.PACKBITS, 1, 4, Photometric.MINISBLACK),
            "jpeg" => Make(Compression.JPEG, 3, 8, Photometric.RGB),
            "ycbcr" => Make(Compression.JPEG, 3, 8, Photometric.YCBCR, 16, more: t => t.SetField(TiffTag.JPEGCOLORMODE, JpegColorMode.RGB)),
            "greyjpeg" => Make(Compression.JPEG, 1, 8, Photometric.MINISBLACK),
            "planes" => TiffFiles.Compressed(width, height, 3, 8, Smooth(3, 256), Compression.JPEG, Photometric.RGB, planar: true, rowsPerStrip: 8),
            "tiles" => Make(Compression.DEFLATE, 4, 8, Photometric.RGB, 16),
            "palette" => Make(Compression.LZW, 1, 2, Photometric.PALETTE, more: t => t.SetField(TiffTag.COLORMAP, new ushort[4], new ushort[4], new ushort[4])),
            _ => Make(Compression.LZW, 3, 8, Photometric.RGB, mode: "w8"),
        };
    }

    private static DecodedImage? Try(byte[] file)
    {
        try
        {
            DecodedImage image = new TiffImageDecoder().Decode(new MemoryStream(file), new DecodeContext(null, 16));
            image.Validate();
            return image;
        }
        catch (MigeConversionException)
        {
            return null;
        }
    }

    [Theory, MemberData(nameof(Kinds))]
    public void A_cut_file_is_never_half_a_picture(string kind)
    {
        byte[] file = File(kind);
        DecodedImage whole = Try(file)!;
        Assert.NotNull(whole);
        for (int length = 0; length < file.Length; length++)
        {
            // Only bytes that no picture needs, such as the offset 0 of the next IFD, can be missing.
            if (Try(file[..length]) is { } image) TaggedInputTests.AssertSame(whole, image);
        }

        Assert.Empty(_console.ToString());
    }

    [Theory, MemberData(nameof(Kinds))]
    public void Data_that_ends_early_is_an_error(string kind)
    {
        // The size of the last strip or tile becomes smaller, as if a program had stopped writing.
        byte[] file = File(kind);
        DecodedImage whole = Try(file)!;
        Span<byte> entry = LastSize(file);
        bool big = file[0] == 'M';
        int size = big ? BinaryPrimitives.ReadInt32BigEndian(entry) : BinaryPrimitives.ReadInt32LittleEndian(entry);
        Assert.InRange(size, 9, file.Length);
        int kept = 0;
        for (int cut = 1; cut < size; cut++)
        {
            if (big) BinaryPrimitives.WriteInt32BigEndian(entry, cut);
            else BinaryPrimitives.WriteInt32LittleEndian(entry, cut);
            if (Try(file) is not { } image) continue;
            // Only what comes after the samples, such as a code for the end or a checksum, can be missing.
            TaggedInputTests.AssertSame(whole, image);
            Assert.InRange(cut, size - 8, size);
            kept++;
        }

        Assert.InRange(kept, 0, 8);
        Assert.Empty(_console.ToString());
    }

    /// <summary>The number in the file with the size of the last strip or tile. LibTiff.NET writes LONGs.</summary>
    private static Span<byte> LastSize(byte[] file)
    {
        bool big = file[0] == 'M', bigTiff = file[2] == 43;
        int slot = bigTiff ? 8 : 4, entrySize = 4 + 2 * slot;
        int ifd = At(bigTiff ? 8 : 4), entries = big ? file[ifd] << 8 | file[ifd + 1] : file[ifd] | file[ifd + 1] << 8;
        for (int i = 0; i < entries; i++)
        {
            int at = ifd + (bigTiff ? 8 : 2) + i * entrySize, tag = big ? file[at] << 8 | file[at + 1] : file[at] | file[at + 1] << 8;
            if (tag is not (279 or 325)) continue;
            int count = At(at + 4), type = file[at + (big ? 3 : 2)], width = type == TiffPart.Long8 ? 8 : 4;
            Assert.True(type is TiffPart.Long or TiffPart.Long8);
            return file.AsSpan((count * width > slot ? At(at + 4 + slot) : at + 4 + slot) + (count - 1) * width, 4);
        }

        throw new InvalidOperationException("no sizes");

        int At(int at) => big ? BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(at)) : BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(at));
    }

    [Theory, MemberData(nameof(Kinds))]
    public void Random_changes_give_a_picture_or_an_error(string kind)
    {
        byte[] file = File(kind);
        var random = new Random(27);
        for (int i = 0; i < 200; i++)
        {
            byte[] changed = [.. file];
            for (int n = random.Next(1, 6); n > 0; n--) changed[random.Next(changed.Length)] = (byte)random.Next(256);
            Try(changed);
        }

        Assert.Empty(_console.ToString());
    }

    [Fact]
    public void Files_can_be_read_at_once()
    {
        byte[][] good = [File("lzw"), File("ycbcr"), File("deflate")];
        byte[] bad = File("jpeg");
        bad.AsSpan(8, 20).Fill(0); // its first strip
        DecodedImage[] expected = [.. good.Select(file => Try(file)!)];
        Parallel.For(0, 400, new ParallelOptions { MaxDegreeOfParallelism = 8 }, i =>
        {
            DecodedImage? image = Try(i % 4 == 3 ? bad : good[i % 4]);
            if (i % 4 == 3) Assert.Null(image);
            else TaggedInputTests.AssertSame(expected[i % 4], image!);
        });
        Assert.Empty(_console.ToString());
    }
}
