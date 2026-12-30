using System.Buffers.Binary;
using System.IO.Compression;
using Mige.Core;

namespace Mige.Codecs.Common;

/// <summary>Puts the ICC profile of an image that is not sRGB into the JPEG, PNG or WebP file that Skia made of it.</summary>
/// <remarks>
/// Skia writes a profile of its own when its bitmap has a colour space, with rounded numbers: a gamma of 2.2 for Adobe
/// RGB, for one. So it is given none, and mige's profile goes in afterwards.
/// </remarks>
internal static class ProfileTag
{
    /// <summary>The profile that a file of <paramref name="image"/> must carry, or null for sRGB, which stays untagged.</summary>
    public static byte[]? For(DecodedImage image) =>
        image.ColorSpace == RgbColorSpace.Srgb ? null : IccProfile.For(image.ColorSpace);

    /// <summary>Adds the profile as one APP2 segment. Mige's profiles are far below the limit of 64 KB.</summary>
    public static byte[] AddToJpeg(byte[] file, byte[]? profile)
    {
        if (profile is null) return file;

        // After SOI, and after the JFIF segment, which must be the first.
        int at = file is [_, _, 0xFF, 0xE0, ..] ? 4 + BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(4)) : 2;
        var head = new byte[4];
        BinaryPrimitives.WriteUInt16BigEndian(head, 0xFFE2);
        BinaryPrimitives.WriteUInt16BigEndian(head.AsSpan(2), checked((ushort)(2 + 14 + profile.Length)));
        return Insert(file, at, [.. head, .. "ICC_PROFILE\0"u8, 1, 1, .. profile]);
    }

    /// <summary>Adds the profile as an <c>iCCP</c> chunk right after the header.</summary>
    public static byte[] AddToPng(byte[] file, byte[]? profile)
    {
        if (profile is null) return file;

        // A name, the compression method 0, and the profile packed with zlib.
        var data = new MemoryStream();
        data.Write("iCCPICC profile\0\0"u8);
        using (var zlib = new ZLibStream(data, CompressionLevel.Optimal, leaveOpen: true)) zlib.Write(profile);
        byte[] typeAndData = data.ToArray();

        byte[] length = new byte[4], checksum = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(length, typeAndData.Length - 4);
        BinaryPrimitives.WriteUInt32BigEndian(checksum, Crc32(typeAndData));
        const int afterHeader = 8 + 25; // the signature and IHDR
        return Insert(file, afterHeader, [.. length, .. typeAndData, .. checksum]);
    }

    /// <summary>
    /// Adds the profile as an <c>ICCP</c> chunk. Skia's file has only the chunk of the image, so the <c>VP8X</c> chunk
    /// that must announce the profile is added too.
    /// </summary>
    public static byte[] AddToWebP(byte[] file, byte[]? profile, int width, int height)
    {
        if (profile is null) return file;

        // Its content: the flags (0x20: a profile), three bytes 0, and the width and the height less 1, in 3 bytes each.
        var extended = new byte[18];
        "VP8X"u8.CopyTo(extended);
        extended[4] = 10;
        extended[8] = 0x20;
        BinaryPrimitives.WriteInt32LittleEndian(extended.AsSpan(12), width - 1);
        BinaryPrimitives.WriteInt16LittleEndian(extended.AsSpan(15), (short)(height - 1));

        var length = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(length, profile.Length);
        byte[] result = Insert(file, 12, [.. extended, .. "ICCP"u8, .. length, .. profile, .. new byte[profile.Length & 1]]);
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(4), result.Length - 8);
        return result;
    }

    /// <summary>A copy of the file with a piece put in. The file can be large, so it is copied once.</summary>
    private static byte[] Insert(byte[] file, int at, ReadOnlySpan<byte> piece)
    {
        byte[] result = GC.AllocateUninitializedArray<byte>(checked(file.Length + piece.Length));
        file.AsSpan(0, at).CopyTo(result);
        piece.CopyTo(result.AsSpan(at));
        file.AsSpan(at).CopyTo(result.AsSpan(at + piece.Length));
        return result;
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
