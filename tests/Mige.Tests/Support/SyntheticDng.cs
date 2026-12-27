using System.Buffers.Binary;

namespace Mige.Tests.Support;

/// <summary>A small DNG made in memory, for decoder tests that must run without the dngSharp checkout.</summary>
internal static class SyntheticDng
{
    /// <summary>
    /// An uncompressed 16-bit linear raw DNG, little-endian, with an sRGB-like colour matrix.
    /// <paramref name="samples"/> is <paramref name="width"/> x <paramref name="height"/> interleaved RGB.
    /// </summary>
    public static byte[] LinearRaw(int width, int height, ushort[] samples, ushort orientation = 1)
    {
        Assert.Equal(width * height * 3, samples.Length);
        // XYZ to linear sRGB (D65), and its white.
        int[] matrix = [32406, -15372, -4986, -9689, 18758, 415, 557, -2040, 10570];
        byte[] pixels = new byte[samples.Length * 2];
        for (int i = 0; i < samples.Length; i++) BinaryPrimitives.WriteUInt16LittleEndian(pixels.AsSpan(2 * i), samples[i]);

        const ushort Bytes = 1, Ascii = 2, Short = 3, Long = 4, Rational = 5, SRational = 10;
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

        int dataStart = 8 + 2 + entries.Length * 12 + 4;
        int stripOffset = dataStart + entries.Sum(e => e.Data.Length > 4 ? (e.Data.Length + 1) / 2 * 2 : 0);
        var file = new MemoryStream();
        using var writer = new BinaryWriter(file);
        writer.Write("II*\0"u8);
        writer.Write(8);
        writer.Write((ushort)entries.Length);
        int next = dataStart;
        foreach (var (tag, type, count, data) in entries)
        {
            writer.Write(tag);
            writer.Write(type);
            writer.Write(count);
            if (tag == 273)
            {
                writer.Write(stripOffset);
            }
            else if (data.Length > 4)
            {
                writer.Write(next);
                next += (data.Length + 1) / 2 * 2;
            }
            else
            {
                writer.Write(data);
                writer.Write(new byte[4 - data.Length]);
            }
        }

        writer.Write(0); // no next IFD
        foreach (var (_, _, _, data) in entries.Where(e => e.Data.Length > 4))
        {
            writer.Write(data);
            if (data.Length % 2 != 0) writer.Write((byte)0);
        }

        Assert.Equal(stripOffset, file.Position);
        writer.Write(pixels);
        return file.ToArray();
    }

    private static byte[] Longs(params int[] values) => [.. values.SelectMany(v =>
    {
        byte[] b = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(b, v);
        return b;
    })];

    private static byte[] Shorts(params int[] values) => [.. values.SelectMany(v => new[] { (byte)v, (byte)(v >> 8) })];
}
