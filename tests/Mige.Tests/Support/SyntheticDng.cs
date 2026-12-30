using System.Buffers.Binary;

namespace Mige.Tests.Support;

/// <summary>A small DNG made in memory, for decoder tests that must run without the dngSharp checkout.</summary>
internal static class SyntheticDng
{
    /// <summary>
    /// An uncompressed 16-bit linear raw DNG, little-endian, with an sRGB-like colour matrix.
    /// <paramref name="samples"/> is <paramref name="width"/> x <paramref name="height"/> interleaved RGB.
    /// </summary>
    /// <param name="hdrStops">
    /// Gives the file an HDR profile with a straight tone curve and no black point, and this baseline exposure: the
    /// render is the samples times 2 to this power, in linear light.
    /// </param>
    /// <param name="bigTiff">Writes the file as a BigTIFF (64-bit offsets), as a DNG over 4 GB is.</param>
    public static byte[] LinearRaw(int width, int height, ushort[] samples, ushort orientation = 1, int? hdrStops = null, bool bigTiff = false)
    {
        Assert.Equal(width * height * 3, samples.Length);
        // XYZ to linear sRGB (D65), and its white.
        int[] matrix = [32406, -15372, -4986, -9689, 18758, 415, 557, -2040, 10570];
        byte[] pixels = new byte[samples.Length * 2];
        for (int i = 0; i < samples.Length; i++) BinaryPrimitives.WriteUInt16LittleEndian(pixels.AsSpan(2 * i), samples[i]);

        const ushort Bytes = 1, Ascii = 2, Short = 3, Long = 4, Rational = 5, Undefined = 7, SRational = 10, Float = 11;
        // In tag order, as TIFF wants them. The strip offset is filled in below.
        (ushort Tag, ushort Type, uint Count, byte[] Data)[] entries =
        [
            (254, Long, 1, Longs(0)), // NewSubfileType: main image
            (256, Long, 1, Longs(width)),
            (257, Long, 1, Longs(height)),
            (258, Short, 3, Shorts(16, 16, 16)),
            (259, Short, 1, Shorts(1)), // uncompressed
            (262, Short, 1, Shorts(34892)), // LinearRaw
            (273, Long, 1, Longs(0)), // StripOffsets
            (274, Short, 1, Shorts(orientation)),
            (277, Short, 1, Shorts(3)),
            (278, Long, 1, Longs(height)),
            (279, Long, 1, Longs(pixels.Length)),
            (284, Short, 1, Shorts(1)), // interleaved
            (50706, Bytes, 4, [1, 4, 0, 0]), // DNGVersion
            (50708, Ascii, 5, "Mige\0"u8.ToArray()), // UniqueCameraModel
            (50721, SRational, 9, Longs([.. matrix.SelectMany(v => new[] { v, 10000 })])), // ColorMatrix1
            (50728, Rational, 3, Longs(1, 1, 1, 1, 1, 1)), // AsShotNeutral
            (50778, Short, 1, Shorts(21)), // CalibrationIlluminant1: D65
        ];
        if (hdrStops is { } stops)
        {
            (ushort Tag, ushort Type, uint Count, byte[] Data)[] profile =
            [
                (50730, SRational, 1, Longs(stops, 1)), // BaselineExposure
                (50940, Float, 4, [.. new[] { 0f, 0f, 1f, 1f }.SelectMany(BitConverter.GetBytes)]), // ProfileToneCurve
                (51110, Long, 1, Longs(1)), // DefaultBlackRender: none
                (52551, Undefined, 8, [1, 0, 1, 0, 0, 0, 0, 0]), // ProfileDynamicRange: version 1, HDR
            ];
            entries = [.. entries.Concat(profile).OrderBy(e => e.Tag)];
        }

        int slot = bigTiff ? 8 : 4; // bytes for a value or its offset
        int dataStart = bigTiff ? 16 + 8 + entries.Length * 20 + 8 : 8 + 2 + entries.Length * 12 + 4;
        int stripOffset = dataStart + entries.Sum(e => e.Data.Length > slot ? (e.Data.Length + 1) / 2 * 2 : 0);
        var file = new MemoryStream();
        using var writer = new BinaryWriter(file);
        if (bigTiff)
        {
            writer.Write("II+\0"u8);
            writer.Write(8); // the size of an offset, and a 0
            writer.Write(16L);
            writer.Write((long)entries.Length);
        }
        else
        {
            writer.Write("II*\0"u8);
            writer.Write(8);
            writer.Write((ushort)entries.Length);
        }

        int next = dataStart;
        foreach (var (tag, type, count, data) in entries)
        {
            writer.Write(tag);
            writer.Write(type);
            WriteOffset(count);
            if (tag == 273)
            {
                WriteOffset(stripOffset);
            }
            else if (data.Length > slot)
            {
                WriteOffset(next);
                next += (data.Length + 1) / 2 * 2;
            }
            else
            {
                writer.Write(data);
                writer.Write(new byte[slot - data.Length]);
            }
        }

        WriteOffset(0); // no next IFD
        foreach (var (_, _, _, data) in entries.Where(e => e.Data.Length > slot))
        {
            writer.Write(data);
            if (data.Length % 2 != 0) writer.Write((byte)0);
        }

        Assert.Equal(stripOffset, file.Position);
        writer.Write(pixels);
        return file.ToArray();

        void WriteOffset(long value)
        {
            if (bigTiff) writer.Write(value);
            else writer.Write((uint)value);
        }
    }

    private static byte[] Longs(params int[] values) => [.. values.SelectMany(v =>
    {
        byte[] b = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(b, v);
        return b;
    })];

    private static byte[] Shorts(params int[] values) => [.. values.SelectMany(v => new[] { (byte)v, (byte)(v >> 8) })];
}
