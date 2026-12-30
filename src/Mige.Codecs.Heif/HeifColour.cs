using static Mige.Codecs.Heif.HeifMainImage;

namespace Mige.Codecs.Heif;

/// <summary>What the colour boxes (<c>colr</c>) of an image in a HEIF file say about its numbers.</summary>
/// <param name="Icc">The ICC profile, or null. It wins over the codes.</param>
/// <param name="Primaries">The code of the primaries (ITU-T H.273). The codes count only without a profile.</param>
/// <param name="Curve">The code of the curve.</param>
/// <remarks>
/// heif-dec copies the ICC profile into its PNG, but not the codes. It has used the third code, the matrix, and the
/// range itself, so those are not read. All numbers come from the file, so none is trusted: a wrong one ends in an
/// <see cref="InvalidDataException"/>.
/// </remarks>
internal sealed record HeifColour(byte[]? Icc, ushort Primaries, ushort Curve)
{
    /// <summary>A longer profile is not read, as for the other formats.</summary>
    private const int MaxProfile = 16 << 20;

    /// <summary>How deep images can be made of others. The limit also ends a circle.</summary>
    private const int MaxDepth = 8;

    private const ushort Unspecified = 2;

    /// <summary>
    /// The colour of image <paramref name="index"/>, counted from 1, of the <paramref name="count"/> that heif-dec has
    /// written, or null when the file says none.
    /// </summary>
    /// <exception cref="InvalidDataException">The boxes cannot be read, or hold another number of images.</exception>
    public static HeifColour? Read(Stream file, int index, int count)
    {
        var meta = Find(file, "meta", 0, file.Length);
        if (TryFind(file, "iprp", meta.Body + 4, meta.End) is not { } iprp || TryFind(file, "ipco", iprp.Body, iprp.End) is not { } ipco)
        {
            return null;
        }

        // The colour boxes by their number among all properties, from 1.
        var colours = new Dictionary<int, Box>();
        int number = 0;
        foreach (Box property in Boxes(file, ipco.Body, ipco.End))
        {
            number++;
            if (property.Type == "colr") colours.Add(number, property);
        }

        if (colours.Count == 0) return null;

        uint item = ImageAt(file, meta, index, count);
        for (int depth = 0; depth <= MaxDepth; depth++)
        {
            if (OfItem(file, iprp, colours, item) is { } colour) return colour;

            // An image made of others, as a grid of its tiles, can leave the colour to them.
            var parts = References(file, meta).Where(r => r.Type == "dimg" && r.From == item).Take(1).ToList();
            if (parts.Count == 0) return null;
            item = parts[0].To;
        }

        throw new InvalidDataException($"its images are made of others more than {MaxDepth} deep");
    }

    /// <summary>
    /// The item of an image. libheif lists the images that are not hidden by their ids, not in the order of the file,
    /// and takes the thumbnails and the auxiliary images off its list. One image is the main one, unless that is off
    /// the list: then it is the only one left.
    /// </summary>
    private static uint ImageAt(Stream file, Box meta, int index, int count)
    {
        var off = References(file, meta).Where(r => r.Type is "thmb" or "auxl").Select(r => r.From).ToHashSet();
        uint main = count == 1 ? ReadMain(file, meta) : 0;
        if (count == 1 && !off.Contains(main)) return main;

        var images = new SortedDictionary<uint, bool>();
        foreach (Item item in Items(file, meta)) images.TryAdd(item.Id, item is { Hidden: false, IsImage: true });
        List<uint> ids = [.. images.Where(image => image.Value && !off.Contains(image.Key)).Select(image => image.Key)];
        if (count == 1 && ids.Count != 1) return main;
        return ids.Count == count ? ids[index - 1]
            : throw new InvalidDataException($"they are of {ids.Count} images, and heif-dec gives {count}");
    }

    /// <summary>The references between items, each with its first target only.</summary>
    private static IEnumerable<(string Type, uint From, uint To)> References(Stream file, Box meta)
    {
        if (TryFind(file, "iref", meta.Body + 4, meta.End) is not { } iref) yield break;

        long at = iref.Body;
        int size = IdSize(ReadVersion(file, ref at, iref.End, out _), "iref");
        foreach (Box reference in Boxes(file, at, iref.End))
        {
            long field = reference.Body;
            uint from = (uint)ReadNumber(file, ref field, size, reference.End);
            field += 2; // the number of targets
            yield return (reference.Type, from, (uint)ReadNumber(file, ref field, size, reference.End));
        }
    }

    private static HeifColour? OfItem(Stream file, Box iprp, Dictionary<int, Box> colours, uint item)
    {
        byte[]? icc = null;
        ushort primaries = Unspecified, curve = Unspecified;
        foreach (int number in PropertiesOf(file, iprp, item))
        {
            if (!colours.TryGetValue(number, out Box colour)) continue;

            // Of two boxes of one kind the last counts, as for libheif.
            long at = colour.Body;
            switch ((uint)ReadNumber(file, ref at, 4, colour.End))
            {
                case 0x70726F66 or 0x72494343: // "prof", "rICC"
                    if (colour.End - at > MaxProfile) throw new InvalidDataException("the colour profile is too large");
                    icc = new byte[colour.End - at];
                    file.Position = at;
                    file.ReadExactly(icc);
                    break;
                case 0x6E636C78 or 0x6E636C63: // "nclx", and QuickTime's "nclc"
                    primaries = (ushort)ReadNumber(file, ref at, 2, colour.End);
                    curve = (ushort)ReadNumber(file, ref at, 2, colour.End);
                    break;
            }
        }

        if (icc is null && primaries == Unspecified && curve == Unspecified) return null;
        // As libheif does: the half that is not specified is that of sRGB.
        return new HeifColour(icc, primaries == Unspecified ? (ushort)1 : primaries, curve == Unspecified ? (ushort)13 : curve);
    }

    /// <summary>The numbers of the properties of an item, from the <c>ipma</c> boxes.</summary>
    private static List<int> PropertiesOf(Stream file, Box iprp, uint item)
    {
        foreach (Box ipma in Boxes(file, iprp.Body, iprp.End).Where(box => box.Type == "ipma"))
        {
            long at = ipma.Body;
            int idSize = IdSize(ReadVersion(file, ref at, ipma.End, out byte flags), "ipma");
            int size = (flags & 1) + 1;
            for (ulong count = ReadNumber(file, ref at, 4, ipma.End); count > 0; count--) // too high: ends at the end of the box
            {
                bool found = ReadNumber(file, ref at, idSize, ipma.End) == item;
                int properties = (int)ReadNumber(file, ref at, 1, ipma.End);
                if (!found)
                {
                    at += properties * size;
                    continue;
                }

                var numbers = new List<int>(properties);
                // The highest bit is no part of the number.
                for (; properties > 0; properties--) numbers.Add((int)ReadNumber(file, ref at, size, ipma.End) & (size == 1 ? 0x7F : 0x7FFF));
                return numbers;
            }
        }

        return [];
    }

    /// <summary>The bytes of an item's id in these boxes.</summary>
    private static int IdSize(uint version, string type) => version switch
    {
        0 => 2,
        1 => 4,
        _ => throw new InvalidDataException($"version {version} of the '{type}' box is unknown"),
    };
}
