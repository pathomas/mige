using System.Buffers.Binary;
using System.IO.Compression;
using Mige.Core;

namespace Mige.Codecs.Common;

/// <summary>
/// Reads PNG files of 16 bits per sample, which SkiaSharp decodes at 8 bits only. Interlaced files are left to it.
/// Alpha is dropped, and chunks about colour or transparency (<c>gAMA</c>, <c>iCCP</c>, <c>tRNS</c>, ...) are ignored:
/// the samples are those of the file. <see cref="ColorTag"/> reads the colour.
/// </summary>
internal static class Png16Reader
{
    /// <summary>The signature, then the length, type, data and checksum of the IHDR chunk.</summary>
    private const int StartLength = 8 + 8 + 13 + 4;

    /// <summary>Deflate stores at most 258 bytes in 2 bits, so data cannot become more than this many times as long.</summary>
    private const int MaxInflation = 1032;

    /// <summary>
    /// The 16-bit image, or null, with the stream where it was, when the file is not a 16-bit PNG without interlacing.
    /// </summary>
    /// <param name="stream">Must be able to seek.</param>
    /// <exception cref="MigeConversionException">The file is such a PNG, but damaged.</exception>
    public static DecodedImage? TryDecode(Stream stream)
    {
        long origin = stream.Position;
        Span<byte> start = stackalloc byte[StartLength];
        int read = stream.ReadAtLeast(start, StartLength, throwOnEndOfStream: false);
        if (read < StartLength || !IsSupported(start))
        {
            stream.Position = origin;
            return null;
        }

        try
        {
            if (Crc32.Of(start[12..29]) != BinaryPrimitives.ReadUInt32BigEndian(start[29..])) throw WrongChecksum("IHDR");
            return ReadImage(
                stream, BinaryPrimitives.ReadUInt32BigEndian(start[16..]), BinaryPrimitives.ReadUInt32BigEndian(start[20..]), start[25]);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            throw Damaged(ex.Message, ex);
        }
    }

    private static MigeConversionException Damaged(string reason, Exception inner) =>
        new($"The PNG file could not be decoded: {reason}", inner);

    /// <summary>Fills <paramref name="buffer"/> with the next bytes of the image; false when there are too few.</summary>
    private static bool Inflate(Stream zlib, Span<byte> buffer)
    {
        try
        {
            return zlib.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false) == buffer.Length;
        }
        // zlib's own exception is an IOException that is not public, and the texts speak of archive entries.
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            throw Damaged("its compressed data is damaged.", ex);
        }
    }

    // After width and height the header holds depth, colour type, compression, filter method and interlacing.
    private static bool IsSupported(ReadOnlySpan<byte> start) =>
        start.StartsWith((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13])
        && start[12..16].SequenceEqual("IHDR"u8)
        && start[24..29] is [16, 0 or 2 or 4 or 6, 0, 0, 0];

    private static DecodedImage ReadImage(Stream stream, uint width, uint height, byte colourType)
    {
        int channels = colourType switch { 0 => 1, 2 => 3, 4 => 2, _ => 4 };
        int pixelBytes = 2 * channels;
        // The first two tests also keep the products of the later ones from overflowing.
        if (width is 0 or > int.MaxValue || height is 0 or > int.MaxValue
            || (long)width * height > Array.MaxLength / 3
            || (long)width * pixelBytes > Array.MaxLength - pixelBytes
            || ((long)width * pixelBytes + 1) * height > (stream.Length - stream.Position) * MaxInflation)
        {
            throw new InvalidDataException($"its size of {width}x{height} is impossible, or too large for the data.");
        }

        using var data = new ImageDataStream(stream);
        using var zlib = new ZLibStream(data, CompressionMode.Decompress);
        var rgb = new ushort[(int)width * (int)height * 3];
        // Each row has a pixel of zeros on its left, as the filters want it.
        byte[] above = new byte[pixelBytes + (int)width * pixelBytes], row = new byte[above.Length];
        for (int y = 0; y < (int)height; y++)
        {
            // The row's filter byte comes first, and goes to the last of the zeros for a moment.
            if (!Inflate(zlib, row.AsSpan(pixelBytes - 1))) throw new InvalidDataException("it holds too little image data.");
            int filter = row[pixelBytes - 1];
            row[pixelBytes - 1] = 0;
            Unfilter(filter, row, above, pixelBytes);
            CopyRow(row.AsSpan(pixelBytes), rgb.AsSpan(y * (int)width * 3, (int)width * 3), channels);
            (above, row) = (row, above);
        }

        Inflate(zlib, stackalloc byte[1]); // checks the checksum after the last row
        data.CopyTo(Stream.Null); // and those of the chunks that are left
        return new DecodedImage((int)width, (int)height, rgb);
    }

    /// <summary>Adds to each byte what its filter predicts from the bytes to the left (a), above (b) and above left (c).</summary>
    private static void Unfilter(int filter, byte[] row, byte[] above, int pixelBytes)
    {
        switch (filter)
        {
            case 0:
                break;
            case 1:
                for (int i = pixelBytes; i < row.Length; i++) row[i] += row[i - pixelBytes];
                break;
            case 2:
                for (int i = pixelBytes; i < row.Length; i++) row[i] += above[i];
                break;
            case 3:
                for (int i = pixelBytes; i < row.Length; i++) row[i] += (byte)((row[i - pixelBytes] + above[i]) >> 1);
                break;
            case 4:
                for (int i = pixelBytes; i < row.Length; i++) row[i] += Paeth(row[i - pixelBytes], above[i], above[i - pixelBytes]);
                break;
            default:
                throw new InvalidDataException($"a row has the unknown filter {filter}.");
        }
    }

    /// <summary>The one of the three that is nearest to a + b - c; of equals the first.</summary>
    private static byte Paeth(byte a, byte b, byte c)
    {
        int toA = Math.Abs(b - c), toB = Math.Abs(a - c), toC = Math.Abs(a + b - 2 * c);
        return toA <= toB && toA <= toC ? a : toB <= toC ? b : c;
    }

    private static void CopyRow(ReadOnlySpan<byte> row, Span<ushort> rgb, int channels)
    {
        // Where G and B are: grey has one sample for all three.
        int green = channels < 3 ? 0 : 2, blue = channels < 3 ? 0 : 4;
        for (; rgb.Length > 0; rgb = rgb[3..], row = row[(2 * channels)..])
        {
            rgb[0] = BinaryPrimitives.ReadUInt16BigEndian(row);
            rgb[1] = BinaryPrimitives.ReadUInt16BigEndian(row[green..]);
            rgb[2] = BinaryPrimitives.ReadUInt16BigEndian(row[blue..]);
        }
    }

    private static InvalidDataException WrongChecksum(string chunk) => new($"wrong checksum in chunk {chunk}.");

    /// <summary>The data of the IDAT chunks, which follow each other, as one stream. Checks their checksums.</summary>
    /// <param name="file">Stands at the start of a chunk.</param>
    private sealed class ImageDataStream(Stream file) : Stream
    {
        private bool _started, _ended;
        private int _left; // in the current chunk
        private uint _crc;

        public override int Read(Span<byte> buffer)
        {
            // What is wrong with the chunks is said here, so that Inflate does not take it for damaged data.
            try
            {
                return ReadData(buffer);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException)
            {
                throw Damaged(ex.Message, ex);
            }
        }

        private int ReadData(Span<byte> buffer)
        {
            if (buffer.IsEmpty) return 0;
            while (_left == 0)
            {
                if (_ended || !NextChunk()) return 0;
            }

            int read = file.Read(buffer[..Math.Min(buffer.Length, _left)]);
            if (read == 0) throw new EndOfStreamException("it is cut off.");
            _crc = Crc32.Add(_crc, buffer[..read]);
            _left -= read;
            if (_left == 0) CheckChunk();
            return read;
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        /// <summary>Goes to the data of the next IDAT chunk; false when there is none.</summary>
        private bool NextChunk()
        {
            Span<byte> head = stackalloc byte[8];
            while (true)
            {
                ReadExactly(head);
                uint length = BinaryPrimitives.ReadUInt32BigEndian(head);
                if (length > int.MaxValue) throw new InvalidDataException("a chunk is too long.");
                if (head[4..].SequenceEqual("IDAT"u8))
                {
                    _started = true;
                    _left = (int)length;
                    _crc = Crc32.Add(Crc32.Start, head[4..]);
                    if (length == 0) CheckChunk();
                    return true;
                }

                if (_started)
                {
                    _ended = true;
                    return false;
                }

                if (head[4..].SequenceEqual("IEND"u8)) throw new InvalidDataException("it has no image data.");
                if (length + 4L > file.Length - file.Position) throw new EndOfStreamException("it is cut off.");
                file.Position += length + 4L;
            }
        }

        private void CheckChunk()
        {
            Span<byte> stored = stackalloc byte[4];
            ReadExactly(stored);
            if (~_crc != BinaryPrimitives.ReadUInt32BigEndian(stored)) throw WrongChecksum("IDAT");
        }

        private new void ReadExactly(Span<byte> buffer)
        {
            if (file.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false) < buffer.Length)
                throw new EndOfStreamException("it is cut off.");
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>The checksum of a chunk, over its type and data.</summary>
    private static class Crc32
    {
        public const uint Start = uint.MaxValue;

        private static readonly uint[] Table = CreateTable();

        public static uint Of(ReadOnlySpan<byte> data) => ~Add(Start, data);

        /// <summary>The running value after more data; the checksum is its complement.</summary>
        public static uint Add(uint crc, ReadOnlySpan<byte> data)
        {
            uint[] table = Table;
            foreach (byte value in data) crc = table[(byte)(crc ^ value)] ^ (crc >> 8);
            return crc;
        }

        private static uint[] CreateTable()
        {
            var table = new uint[256];
            for (uint i = 0; i < 256; i++)
            {
                uint crc = i;
                for (int bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ ((crc & 1) * 0xEDB88320);
                table[i] = crc;
            }

            return table;
        }
    }
}
