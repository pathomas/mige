using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Mige.Core;

namespace Mige.Tests.Support;

/// <summary>
/// Reads the PNGs Mige writes at 16 bits, without Skia, so that Skia does not check its own output. Verifies every
/// chunk's CRC and that the image data has exactly the size of the header.
/// </summary>
public static class PngReader
{
    private static readonly byte[] Signature = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>Every chunk in file order.</summary>
    public static List<(string Type, byte[] Data)> Chunks(byte[] file)
    {
        if (!file.AsSpan().StartsWith(Signature)) throw new InvalidDataException("No PNG signature.");

        var chunks = new List<(string Type, byte[] Data)>();
        int at = Signature.Length;
        while (at < file.Length)
        {
            int length = BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(at));
            var typeAndData = file.AsSpan(at + 4, 4 + length);
            string type = Encoding.ASCII.GetString(typeAndData[..4]);
            if (BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(at + 8 + length)) != Crc32(typeAndData))
                throw new InvalidDataException($"Wrong CRC in chunk {type}.");
            chunks.Add((type, typeAndData[4..].ToArray()));
            at += 12 + length;
        }

        if (chunks is not [("IHDR", { Length: 13 }), .., ("IEND", { Length: 0 })])
            throw new InvalidDataException("A PNG must start with IHDR and end with IEND.");
        return chunks;
    }

    /// <summary>The samples of a 16-bit, non-interlaced RGB PNG; anything else throws.</summary>
    public static DecodedImage ReadRgb16(byte[] file)
    {
        var chunks = Chunks(file);
        byte[] header = chunks[0].Data;
        int width = BinaryPrimitives.ReadInt32BigEndian(header);
        int height = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(4));
        // Depth, colour type, compression, filter method, interlace.
        if (header[8..] is not [16, 2, 0, 0, 0])
            throw new NotSupportedException($"Not a 16-bit RGB PNG: IHDR ends in {string.Join(", ", header[8..])}.");

        const int PixelBytes = 6;
        int stride = width * PixelBytes;
        using var compressed = new MemoryStream(chunks.Where(c => c.Type == "IDAT").SelectMany(c => c.Data).ToArray());
        using var zlib = new ZLibStream(compressed, CompressionMode.Decompress);
        var samples = new ushort[width * height * 3];
        byte[] above = new byte[stride], row = new byte[stride];
        for (int y = 0; y < height; y++)
        {
            int filter = zlib.ReadByte();
            zlib.ReadExactly(row);
            for (int i = 0; i < stride; i++)
            {
                int a = i < PixelBytes ? 0 : row[i - PixelBytes];
                int b = above[i];
                int c = i < PixelBytes ? 0 : above[i - PixelBytes];
                row[i] += (byte)(filter switch
                {
                    0 => 0,
                    1 => a,
                    2 => b,
                    3 => (a + b) / 2,
                    4 => Paeth(a, b, c),
                    _ => throw new InvalidDataException($"Row {y} has filter {filter}."),
                });
            }

            for (int i = 0; i < width * 3; i++)
                samples[y * width * 3 + i] = BinaryPrimitives.ReadUInt16BigEndian(row.AsSpan(2 * i));
            (above, row) = (row, above);
        }

        if (zlib.ReadByte() != -1) throw new InvalidDataException("Image data after the last row.");
        return new DecodedImage(width, height, samples);
    }

    private static int Paeth(int a, int b, int c)
    {
        int pa = Math.Abs(b - c), pb = Math.Abs(a - c), pc = Math.Abs(a + b - 2 * c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }

    private static uint Crc32(ReadOnlySpan<byte> data)
    {
        uint crc = uint.MaxValue;
        foreach (byte value in data)
        {
            crc ^= value;
            for (int bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ ((crc & 1) * 0xEDB88320);
        }

        return ~crc;
    }
}
