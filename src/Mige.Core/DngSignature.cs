using System.Buffers.Binary;

namespace Mige.Core;

/// <summary>
/// Tells a DNG from any other file that is built like a TIFF (an ordinary picture, or a camera RAW such as CR2 or NEF).
/// It is here because the decoders of both kinds ask it, and neither project sees the other.
/// </summary>
internal static class DngSignature
{
    private const ushort DngVersion = 50706;

    // More than any real IFD has. The count of a classic TIFF cannot be higher.
    private const ulong MaxEntries = ushort.MaxValue;

    /// <summary>
    /// True when <paramref name="stream"/> is a TIFF or a BigTIFF (a DNG over 4 GB is one) with the tag
    /// <c>DNGVersion</c> in its first IFD. False for a damaged file. The stream must be seekable; it is read from its
    /// start and left where it was.
    /// </summary>
    public static bool IsDng(Stream stream)
    {
        long position = stream.Position;
        try
        {
            stream.Position = 0;
            return HasDngVersion(stream);
        }
        finally
        {
            stream.Position = position;
        }
    }

    private static bool HasDngVersion(Stream stream)
    {
        Span<byte> header = stackalloc byte[16];
        header = header[..stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false)];
        if (header.Length < 8) return false;

        bool big = header[0] == 'M' && header[1] == 'M';
        if (!big && !(header[0] == 'I' && header[1] == 'I')) return false;

        bool bigTiff;
        switch (UInt16(header[2..], big))
        {
            case 42:
                bigTiff = false;
                break;
            case 43 when header.Length == 16 && UInt16(header[4..], big) == 8 && UInt16(header[6..], big) == 0: // 8-byte offsets
                bigTiff = true;
                break;
            default:
                return false;
        }

        ulong ifd = bigTiff ? UInt64(header[8..], big) : UInt32(header[4..], big);
        int countSize = bigTiff ? 8 : 2, entrySize = bigTiff ? 20 : 12;
        if (ifd == 0 || ifd > (ulong)stream.Length) return false;

        stream.Position = (long)ifd;
        Span<byte> count = stackalloc byte[countSize];
        if (stream.ReadAtLeast(count, countSize, throwOnEndOfStream: false) < countSize) return false;
        ulong entries = bigTiff ? UInt64(count, big) : UInt16(count, big);
        if (entries > MaxEntries || (long)entries * entrySize > stream.Length - stream.Position) return false;

        byte[] table = new byte[(int)entries * entrySize];
        if (stream.ReadAtLeast(table, table.Length, throwOnEndOfStream: false) < table.Length) return false;
        for (int at = 0; at < table.Length; at += entrySize)
        {
            if (UInt16(table.AsSpan(at), big) == DngVersion) return true;
        }

        return false;
    }

    internal static ushort UInt16(ReadOnlySpan<byte> bytes, bool big) =>
        big ? BinaryPrimitives.ReadUInt16BigEndian(bytes) : BinaryPrimitives.ReadUInt16LittleEndian(bytes);

    internal static uint UInt32(ReadOnlySpan<byte> bytes, bool big) =>
        big ? BinaryPrimitives.ReadUInt32BigEndian(bytes) : BinaryPrimitives.ReadUInt32LittleEndian(bytes);

    internal static ulong UInt64(ReadOnlySpan<byte> bytes, bool big) =>
        big ? BinaryPrimitives.ReadUInt64BigEndian(bytes) : BinaryPrimitives.ReadUInt64LittleEndian(bytes);
}
