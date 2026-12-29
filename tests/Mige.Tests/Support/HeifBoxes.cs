using System.Buffers.Binary;
using System.Text;
using Mige.Codecs.Common;
using Mige.Core;

namespace Mige.Tests.Support;

/// <summary>
/// An item for <see cref="HeifBoxes.File"/>. Its PNG is one pixel of the shade <paramref name="Shade"/>; with null it
/// cannot be decoded. A <paramref name="Deep"/> one is a 16-bit PNG of the samples <see cref="Samples"/>.
/// </summary>
internal sealed record HeifItem(uint Id, byte? Shade, bool Hidden = false, string Type = "hvc1", bool Deep = false)
{
    /// <summary>The samples of a deep item: the shade is the high byte, and the low bytes differ from it.</summary>
    public static ushort[] Samples(byte shade) =>
        [(ushort)(shade << 8 | 0x12), (ushort)(shade << 8 | 0x80), (ushort)(shade << 8 | 0xFE)];
}

/// <summary>How a box states its size: in 32 bits, in 64 bits, or as "to the end of the file".</summary>
public enum BoxSize { Bits32, Bits64, ToEnd }

/// <summary>
/// Hand-built HEIF files with just the boxes that name the main image. Each item carries its PNG, in base64, as its
/// name, which is what the stand-in for heif-dec writes.
/// </summary>
internal static class HeifBoxes
{
    /// <param name="wide">32-bit ids and counts (pitm and iinf version 1, infe version 3) instead of 16-bit ones.</param>
    public static byte[] File(uint main, bool wide, BoxSize metaSize, params HeifItem[] items) =>
        File(Pitm(main, wide), Iinf(items.Length, wide, [.. items.Select(item => Infe(item, wide))]), metaSize);

    public static byte[] File(byte[] pitm, byte[] iinf, BoxSize metaSize = BoxSize.Bits32) =>
    [
        .. Box("ftyp", "mif1\0\0\0\0mif1heic"u8),
        .. metaSize == BoxSize.ToEnd ? [] : Box("mdat", "before"u8),
        .. Box("meta", [0, 0, 0, 0, .. Box("hdlr", new byte[24]), .. pitm, .. iinf], metaSize),
        .. metaSize == BoxSize.ToEnd ? [] : Box("mdat", "after"u8),
    ];

    public static byte[] Pitm(uint main, bool wide) => Box("pitm", [(byte)(wide ? 1 : 0), 0, 0, 0, .. Number(main, wide)]);

    public static byte[] Iinf(int count, bool wide, params byte[][] entries) =>
        Box("iinf", [(byte)(wide ? 1 : 0), 0, 0, 0, .. Number((uint)count, wide), .. entries.SelectMany(entry => entry)]);

    // The other flag bits are set, to see that they are left alone.
    public static byte[] Infe(HeifItem item, bool wide) =>
        Box("infe", [(byte)(wide ? 3 : 2), 0, 0, (byte)(item.Hidden ? 0x81 : 0x80), .. Number(item.Id, wide), 0, 0,
            .. Encoding.ASCII.GetBytes(item.Type + (item.Shade is { } shade ? Convert.ToBase64String(Png(shade, item.Deep)) : "")), 0]);

    public static byte[] Box(string type, ReadOnlySpan<byte> content, BoxSize size = BoxSize.Bits32)
    {
        byte[] name = Encoding.ASCII.GetBytes(type);
        return size switch
        {
            BoxSize.Bits32 => [.. Number((uint)content.Length + 8, true), .. name, .. content],
            BoxSize.Bits64 => [0, 0, 0, 1, .. name, 0, 0, 0, 0, .. Number((uint)content.Length + 16, true), .. content],
            _ => [0, 0, 0, 0, .. name, .. content],
        };
    }

    public static byte[] Png(byte shade, bool deep = false) => new PngImageEncoder().Encode(
        deep ? new DecodedImage(1, 1, HeifItem.Samples(shade)) : new DecodedImage(1, 1, [shade, shade, shade]),
        new EncodeOptions());

    private static byte[] Number(uint value, bool wide)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        return wide ? bytes : bytes[2..];
    }
}
