using System.Buffers.Binary;
using System.Text;

namespace Mige.Codecs.Heif;

/// <summary>Makes the main image of a HEIF file the only one that heif-dec sees.</summary>
/// <remarks>
/// The <c>pitm</c> box names the main image, and each item has an <c>infe</c> box with a "hidden" flag. libheif takes
/// every image item that is not hidden for an image of its own, then attaches thumbnails, alpha and depth images and
/// grid tiles to theirs, hidden or not. So hiding all other items changes nothing in the main image.
/// </remarks>
internal static class HeifMainImage
{
    // The types of items that are not images.
    private const uint Exif = 0x45786966, Mime = 0x6D696D65, Uri = 0x75726920, Region = 0x7267616E; // "uri ", "rgan"

    private readonly record struct Box(string Type, long Body, long End);

    /// <summary>
    /// Sets the hidden flag of every item in <paramref name="file"/> except the main image, and changes nothing else.
    /// </summary>
    /// <returns>How many items it has hidden, without the metadata. Thumbnails and the like count.</returns>
    /// <exception cref="InvalidDataException">The boxes do not say which image is the main one.</exception>
    public static int HideOthers(Stream file)
    {
        var meta = Find(file, "meta", 0, file.Length);
        long boxes = meta.Body + 4; // after its version and flags

        var pitm = Find(file, "pitm", boxes, meta.End);
        long at = pitm.Body;
        uint version = ReadVersion(file, ref at, pitm.End, out _);
        if (version > 1) throw new InvalidDataException($"version {version} of the 'pitm' box is unknown");
        ulong main = ReadNumber(file, ref at, version == 0 ? 2 : 4, pitm.End);

        var iinf = Find(file, "iinf", boxes, meta.End);
        at = iinf.Body;
        version = ReadVersion(file, ref at, iinf.End, out _);
        ulong count = ReadNumber(file, ref at, version == 0 ? 2 : 4, iinf.End);

        bool found = false;
        int hidden = 0;
        for (; count > 0; count--) // a count that is too high ends at the end of the box
        {
            var infe = ReadBox(file, at, iinf.End);
            at = infe.End;
            if (infe.Type != "infe") continue;

            long field = infe.Body;
            version = ReadVersion(file, ref field, infe.End, out byte flags);
            if (version is not (2 or 3)) continue; // the older ones have no hidden flag and are never images

            if (ReadNumber(file, ref field, version == 2 ? 2 : 4, infe.End) == main)
            {
                found = true;
            }
            else if ((flags & 1) == 0)
            {
                file.Position = infe.Body + 3;
                file.WriteByte((byte)(flags | 1));

                field += 2; // the protection index
                uint type = (uint)ReadNumber(file, ref field, 4, infe.End);
                if (type is not (Exif or Mime or Uri or Region)) hidden++;
            }
        }

        if (!found) throw new InvalidDataException($"its main image, item {main}, is not in its list of items");
        return hidden;
    }

    private static Box Find(Stream file, string type, long start, long end)
    {
        while (start < end)
        {
            var box = ReadBox(file, start, end);
            if (box.Type == type) return box;
            start = box.End;
        }

        throw new InvalidDataException($"it has no '{type}' box");
    }

    /// <summary>Reads the header of the box at <paramref name="start"/>, which must end by <paramref name="end"/>.</summary>
    private static Box ReadBox(Stream file, long start, long end)
    {
        long body = start;
        ulong size = ReadNumber(file, ref body, 4, end);
        Span<byte> type = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(type, (uint)ReadNumber(file, ref body, 4, end));
        if (size == 1) size = ReadNumber(file, ref body, 8, end);
        else if (size == 0) size = (ulong)(end - start); // up to the end

        if (size < (ulong)(body - start)) throw new InvalidDataException("a box is shorter than its header");
        if (size > (ulong)(end - start)) throw new InvalidDataException("a box is longer than what holds it");
        return new Box(Encoding.Latin1.GetString(type), body, start + (long)size);
    }

    /// <summary>Reads a box's version, and the last byte of its flags.</summary>
    private static uint ReadVersion(Stream file, ref long position, long end, out byte flags)
    {
        uint value = (uint)ReadNumber(file, ref position, 4, end);
        flags = (byte)value;
        return value >> 24;
    }

    private static ulong ReadNumber(Stream file, ref long position, int bytes, long end)
    {
        if (bytes > end - position) throw new InvalidDataException("a box is cut off");

        Span<byte> buffer = stackalloc byte[8];
        buffer.Clear();
        file.Position = position;
        file.ReadExactly(buffer[^bytes..]);
        position += bytes;
        return BinaryPrimitives.ReadUInt64BigEndian(buffer);
    }
}
