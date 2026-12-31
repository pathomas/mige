using System.Buffers.Binary;

namespace Mige.DevelopFit;

/// <summary>Gives a DNG another XMP packet (tag 700 of IFD 0) without moving anything in it.</summary>
internal static class DngXmpWriter
{
    private const ushort XmpTag = 700;
    private const ushort ByteType = 1;
    private const ushort UndefinedType = 7;
    private const int EntrySize = 12;

    /// <summary>
    /// A copy of the classic TIFF <paramref name="file"/> (either byte order) whose IFD 0 tag 700 is
    /// <paramref name="packet"/>, appended at the end on a word boundary. With the tag, only its entry changes. Without
    /// it, a new IFD 0 that has it, in tag order, is appended too, and the header points at that. The old packet and the
    /// old IFD stay in the file, unused.
    /// </summary>
    /// <exception cref="InvalidDataException">
    /// <paramref name="file"/> is a BigTIFF, is not a TIFF, has an IFD 0 outside the file, or the copy would pass 2 GB.
    /// </exception>
    public static byte[] Replace(ReadOnlySpan<byte> file, ReadOnlySpan<byte> packet)
    {
        if (file.Length < 8) throw new InvalidDataException("not a TIFF: too short");
        bool big = file[0] == 'M' && file[1] == 'M';
        if (!big && !(file[0] == 'I' && file[1] == 'I')) throw new InvalidDataException("not a TIFF: no byte order mark");

        ushort magic = U16(file[2..], big);
        if (magic == 43) throw new InvalidDataException("a BigTIFF, which the kit cannot write: use a DNG under 4 GB");
        if (magic != 42) throw new InvalidDataException("not a TIFF: wrong magic number");

        long ifd = U32(file[4..], big);
        if (ifd < 8 || ifd + 2 > file.Length) throw new InvalidDataException("damaged TIFF: IFD 0 is outside the file");
        int count = U16(file[(int)ifd..], big);
        long end = ifd + 2 + (long)count * EntrySize + 4;
        if (end > file.Length) throw new InvalidDataException("damaged TIFF: IFD 0 is outside the file");

        var entries = file.Slice((int)ifd + 2, count * EntrySize);
        int at = -1, insert = count;
        for (int i = count - 1; i >= 0; i--)
        {
            ushort tag = U16(entries[(i * EntrySize)..], big);
            if (tag == XmpTag) at = i;
            if (tag > XmpTag) insert = i;
        }

        // Values start on a word boundary.
        long packetOffset = file.Length + (file.Length & 1);
        long newIfd = packetOffset + packet.Length + (packet.Length & 1);
        long length = at >= 0 ? packetOffset + packet.Length : newIfd + 2 + (count + 1L) * EntrySize + 4;
        // Under the 4 GB of a classic TIFF, so every offset fits.
        if (length > Array.MaxLength) throw new InvalidDataException("the copy would pass 2 GB, the most the kit holds in memory");
        if (at < 0 && count == ushort.MaxValue) throw new InvalidDataException("IFD 0 has no room for another tag");

        byte[] copy = new byte[length];
        file.CopyTo(copy);
        packet.CopyTo(copy.AsSpan((int)packetOffset));

        Span<byte> entry = stackalloc byte[EntrySize];
        if (at >= 0)
        {
            entries.Slice(at * EntrySize, EntrySize).CopyTo(entry);
            // Camera Raw writes the tag as bytes; "undefined" is read the same way.
            if (U16(entry[2..], big) is not (ByteType or UndefinedType)) Write16(entry[2..], ByteType, big);
        }
        else
        {
            Write16(entry, XmpTag, big);
            Write16(entry[2..], ByteType, big);
        }

        Write32(entry[4..], (uint)packet.Length, big);
        entry[8..].Clear();
        // Up to four bytes are held in the entry itself.
        if (packet.Length <= 4) packet.CopyTo(entry[8..]);
        else Write32(entry[8..], (uint)packetOffset, big);

        if (at >= 0)
        {
            entry.CopyTo(copy.AsSpan((int)ifd + 2 + at * EntrySize));
            return copy;
        }

        var target = copy.AsSpan((int)newIfd);
        Write16(target, (ushort)(count + 1), big);
        entries[..(insert * EntrySize)].CopyTo(target[2..]);
        entry.CopyTo(target[(2 + insert * EntrySize)..]);
        entries[(insert * EntrySize)..].CopyTo(target[(2 + (insert + 1) * EntrySize)..]);
        // The offset of the next IFD, as it was.
        file.Slice((int)ifd + 2 + count * EntrySize, 4).CopyTo(target[(2 + (count + 1) * EntrySize)..]);
        Write32(copy.AsSpan(4), (uint)newIfd, big);
        return copy;
    }

    private static ushort U16(ReadOnlySpan<byte> bytes, bool big) =>
        big ? BinaryPrimitives.ReadUInt16BigEndian(bytes) : BinaryPrimitives.ReadUInt16LittleEndian(bytes);

    private static uint U32(ReadOnlySpan<byte> bytes, bool big) =>
        big ? BinaryPrimitives.ReadUInt32BigEndian(bytes) : BinaryPrimitives.ReadUInt32LittleEndian(bytes);

    private static void Write16(Span<byte> bytes, ushort value, bool big)
    {
        if (big) BinaryPrimitives.WriteUInt16BigEndian(bytes, value);
        else BinaryPrimitives.WriteUInt16LittleEndian(bytes, value);
    }

    private static void Write32(Span<byte> bytes, uint value, bool big)
    {
        if (big) BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        else BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
    }
}
