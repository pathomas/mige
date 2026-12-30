using System.Buffers.Binary;
using BitMiracle.LibTiff.Classic;

namespace Mige.Tests.Support;

/// <summary>One image of a TIFF file that a test sets byte by byte: its tags, its strips or tiles, and its SubIFDs.</summary>
internal sealed class TiffPart(params byte[][] units)
{
    public const ushort Bytes = 1, Short = 3, Long = 4, Rational = 5, Undefined = 7, Long8 = 16;

    public SortedDictionary<ushort, (ushort Type, long[] Values)> Tags { get; } = [];
    public byte[][] Units { get; } = units;
    public TiffPart[] SubIfds { get; init; } = [];

    /// <summary>An uncompressed picture in one strip per item of <paramref name="strips"/>.</summary>
    public static TiffPart Picture(int width, int height, int bits, int channels, int photometric, params byte[][] strips)
    {
        var part = new TiffPart(strips);
        part.Set(256, Long, width).Set(257, Long, height).Set(258, Short, [.. Enumerable.Repeat((long)bits, channels)]);
        part.Set(259, Short, 1).Set(262, Short, photometric).Set(277, Short, channels);
        return part.Set(278, Long, (height + strips.Length - 1) / Math.Max(1, strips.Length));
    }

    /// <summary>Sets a tag. A rational is two values. Without values the tag is taken away.</summary>
    public TiffPart Set(ushort tag, ushort type, params long[] values)
    {
        if (values.Length == 0) Tags.Remove(tag);
        else Tags[tag] = (type, values);
        return this;
    }

    /// <summary>The same with one strip or tile more.</summary>
    public TiffPart With(byte[] unit)
    {
        var part = new TiffPart([.. Units, unit]) { SubIfds = SubIfds };
        foreach (var (tag, value) in Tags) part.Tags.Add(tag, value);
        return part;
    }

    public TiffPart Set(ushort tag, byte[] data) => Set(tag, Undefined, [.. data.Select(b => (long)b)]);
}

/// <summary>Makes TIFF files: byte by byte, or with LibTiff.NET for the compressions.</summary>
internal static class TiffFiles
{
    /// <summary>
    /// The file of these images. The places and sizes of the strips or tiles (tags 273 and 279, or 324 and 325 with a
    /// tile width) are filled in, unless a test has set them.
    /// </summary>
    public static byte[] Build(bool big, bool bigTiff, params TiffPart[] parts)
    {
        var file = new List<byte>(big ? "MM"u8.ToArray() : "II"u8.ToArray());
        int slot = bigTiff ? 8 : 4;
        Add(bigTiff ? 43 : 42, 2);
        if (bigTiff) { Add(8, 2); Add(0, 2); }
        int link = file.Count; // where the offset of the next IFD goes
        Add(0, slot);
        foreach (TiffPart part in parts)
        {
            var (at, next) = Write(part);
            Patch(link, at);
            link = next;
        }

        return [.. file];

        (long At, int Next) Write(TiffPart part)
        {
            var tags = new SortedDictionary<ushort, (ushort Type, long[] Values)>(part.Tags);
            if (part.SubIfds.Length > 0) tags[330] = (TiffPart.Long, [.. part.SubIfds.Select(sub => Write(sub).At)]);
            var offsets = new List<long>();
            foreach (byte[] unit in part.Units)
            {
                offsets.Add(file.Count);
                file.AddRange(unit);
                if (file.Count % 2 != 0) file.Add(0);
            }

            bool tiled = tags.ContainsKey(322);
            tags.TryAdd(tiled ? (ushort)324 : (ushort)273, (TiffPart.Long, [.. offsets]));
            tags.TryAdd(tiled ? (ushort)325 : (ushort)279, (TiffPart.Long, [.. part.Units.Select(u => (long)u.Length)]));

            var entries = new List<(ushort Tag, ushort Type, int Count, byte[] Slot)>();
            foreach (var (tag, (type, values)) in tags)
            {
                int size = type switch { TiffPart.Bytes or TiffPart.Undefined => 1, TiffPart.Short => 2, TiffPart.Long8 => 8, _ => 4 };
                byte[] data = [.. values.SelectMany(v => Number(v, size))];
                byte[] value = data;
                if (data.Length > slot)
                {
                    value = Number(file.Count, slot);
                    file.AddRange(data);
                    if (file.Count % 2 != 0) file.Add(0);
                }

                Array.Resize(ref value, slot);
                entries.Add((tag, type, type == TiffPart.Rational ? values.Length / 2 : values.Length, value));
            }

            int at = file.Count;
            Add(entries.Count, bigTiff ? 8 : 2);
            foreach (var (tag, type, count, value) in entries)
            {
                Add(tag, 2);
                Add(type, 2);
                Add(count, slot);
                file.AddRange(value);
            }

            Add(0, slot);
            return (at, file.Count - slot);
        }

        void Add(long value, int size) => file.AddRange(Number(value, size));

        void Patch(int at, long value)
        {
            foreach (byte b in Number(value, slot)) file[at++] = b;
        }

        byte[] Number(long value, int size)
        {
            byte[] bytes = new byte[8];
            if (big) BinaryPrimitives.WriteInt64BigEndian(bytes, value);
            else BinaryPrimitives.WriteInt64LittleEndian(bytes, value);
            return big ? bytes[^size..] : bytes[..size];
        }
    }

    public static byte[] Build(params TiffPart[] parts) => Build(false, false, parts);

    /// <summary>Writes one image with LibTiff.NET. <paramref name="samples"/> are the channels of each pixel in turn.</summary>
    /// <param name="mode">"w", with "b" for big-endian and "8" for a BigTIFF.</param>
    /// <param name="tile">The width and height of the tiles; 0 for strips.</param>
    /// <param name="predict">
    /// Stores the differences of the samples (predictor 2). LibTiff.NET does it wrong for 16 bits in the byte order that
    /// is not the machine's, so they are made here, and the tag is changed afterwards.
    /// </param>
    /// <param name="more">Sets more tags.</param>
    public static byte[] Compressed(
        int width, int height, int channels, int bits, ushort[] samples, Compression compression, Photometric photometric,
        bool planar = false, int tile = 0, int rowsPerStrip = 7, string mode = "w", bool predict = false, Action<Tiff>? more = null)
    {
        var stream = new MemoryStream();
        using (var tiff = Tiff.ClientOpen("test", mode, stream, new TiffStream()))
        {
            tiff.SetField(TiffTag.IMAGEWIDTH, width);
            tiff.SetField(TiffTag.IMAGELENGTH, height);
            tiff.SetField(TiffTag.BITSPERSAMPLE, bits);
            tiff.SetField(TiffTag.SAMPLESPERPIXEL, channels);
            tiff.SetField(TiffTag.COMPRESSION, compression);
            tiff.SetField(TiffTag.PHOTOMETRIC, photometric);
            tiff.SetField(TiffTag.PLANARCONFIG, planar ? PlanarConfig.SEPARATE : PlanarConfig.CONTIG);
            if (tile > 0)
            {
                tiff.SetField(TiffTag.TILEWIDTH, tile);
                tiff.SetField(TiffTag.TILELENGTH, tile);
            }
            else
            {
                tiff.SetField(TiffTag.ROWSPERSTRIP, rowsPerStrip);
            }

            if (predict) tiff.SetField(TiffTag.PREDICTOR, Predictor.NONE);
            more?.Invoke(tiff);
            int unitWidth = tile > 0 ? tile : width, unitHeight = tile > 0 ? tile : rowsPerStrip, unit = 0;
            int[][] planes = planar ? [.. Enumerable.Range(0, channels).Select(c => new[] { c })] : [[.. Enumerable.Range(0, channels)]];
            foreach (int[] plane in planes)
            {
                for (int top = 0; top < height; top += unitHeight)
                {
                    int rows = tile > 0 ? tile : Math.Min(unitHeight, height - top);
                    for (int left = 0; left < width; left += unitWidth)
                    {
                        // Beside the picture a tile repeats its last pixels, as writers do.
                        ushort At(int x, int y, int c) => samples[(Math.Min(y, height - 1) * width + Math.Min(x, width - 1)) * channels + c];
                        byte[] data = [.. Enumerable.Range(top, rows).SelectMany(y => Pack(bits,
                            Enumerable.Range(left, unitWidth).SelectMany(x => plane.Select(c => predict && x > left
                                ? (ushort)((At(x, y, c) - At(x - 1, y, c)) & ((1 << bits) - 1)) : At(x, y, c)))))];
                        int written = tile > 0 ? tiff.WriteEncodedTile(unit, data, data.Length) : tiff.WriteEncodedStrip(unit, data, data.Length);
                        Assert.True(written > 0); // 0 is an error too
                        unit++;
                    }
                }
            }

            Assert.True(tiff.WriteDirectory());
        }

        byte[] file = stream.ToArray();
        if (!predict) return file;
        // Tag 317, a SHORT, one of them, and the value 1.
        bool big = mode.Contains('b'), bigTiff = mode.Contains('8');
        byte[] entry = big ? [1, 61, 0, 3, 0, 0, 0, 1, 0, 1] : bigTiff ? [61, 1, 3, 0, 1, 0, 0, 0, 0, 0, 0, 0, 1, 0] : [61, 1, 3, 0, 1, 0, 0, 0, 1, 0];
        byte[] changed = [.. entry];
        changed[big ? ^1 : ^2] = 2;
        return file.Replace(entry, changed);
    }

    /// <summary>
    /// A progressive YCbCr JPEG of an RGB picture, with all kinds of scans. No other encoder here can make one, and
    /// LibTiff.NET keeps its own to itself.
    /// </summary>
    public static byte[] ProgressiveJpeg(int width, int height, int across, int down, int quality, byte[] rgb)
    {
        const string space = "BitMiracle.LibJpeg.Classic.";
        var assembly = typeof(Tiff).Assembly;
        object jpeg = Activator.CreateInstance(assembly.GetType(space + "jpeg_compress_struct", true)!)!;
        object? Call(string name, params object[] values) => jpeg.GetType().GetMethod(name)!.Invoke(jpeg, values);
        void Set(object of, string name, object value) => of.GetType().GetProperty(name)!.SetValue(of, value);
        var stream = new MemoryStream();
        Call("jpeg_stdio_dest", stream);
        Set(jpeg, "Image_width", width);
        Set(jpeg, "Image_height", height);
        Set(jpeg, "Input_components", 3);
        Set(jpeg, "In_color_space", Enum.Parse(assembly.GetType(space + "J_COLOR_SPACE", true)!, "JCS_RGB"));
        Call("jpeg_set_defaults");
        Call("jpeg_set_quality", quality, true);
        object luma = ((Array)jpeg.GetType().GetProperty("Component_info")!.GetValue(jpeg)!).GetValue(0)!;
        Set(luma, "H_samp_factor", across);
        Set(luma, "V_samp_factor", down);
        Call("jpeg_simple_progression");
        Call("jpeg_start_compress", true);
        foreach (byte[] row in rgb.Chunk(width * 3)) Call("jpeg_write_scanlines", new[] { row }, 1);
        Call("jpeg_finish_compress");
        byte[] file = stream.ToArray();
        Assert.True(file.AsSpan().IndexOf((ReadOnlySpan<byte>)[0xFF, 0xC2]) > 0);
        return file;
    }

    /// <summary>The bytes of one row: 16-bit samples in the order of this machine, or of the file with <paramref name="big"/>.</summary>
    public static byte[] Pack(int bits, IEnumerable<ushort> samples, bool? big = null)
    {
        if (bits == 16)
        {
            return [.. samples.SelectMany(s => big switch
            {
                true => [(byte)(s >> 8), (byte)s],
                false => [(byte)s, (byte)(s >> 8)],
                null => BitConverter.GetBytes(s),
            })];
        }

        var bytes = new List<byte>();
        int used = 8;
        foreach (ushort s in samples)
        {
            if (used == 8)
            {
                bytes.Add(0);
                used = 0;
            }

            used += bits;
            bytes[^1] |= (byte)(s << (8 - used));
        }

        return [.. bytes];
    }
}

internal static class ByteArrays
{
    /// <summary>The bytes with <paramref name="old"/>, which must be there once, replaced by as many others.</summary>
    public static byte[] Replace(this byte[] file, byte[] old, byte[] other)
    {
        Assert.Equal(old.Length, other.Length);
        int at = file.AsSpan().IndexOf(old);
        Assert.True(at >= 0 && file.AsSpan(at + 1).IndexOf(old) < 0);
        byte[] result = [.. file];
        other.CopyTo(result, at);
        return result;
    }
}
