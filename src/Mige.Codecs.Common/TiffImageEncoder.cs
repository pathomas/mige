using System.Diagnostics;
using System.Runtime.InteropServices;
using Mige.Core;

namespace Mige.Codecs.Common;

/// <summary>
/// Encodes a <see cref="DecodedImage"/> to a baseline, uncompressed TIFF
/// (TIFF 6.0, classic 32-bit, little-endian byte order) for the "tif"/"tiff"
/// output formats.
/// </summary>
/// <remarks>
/// Written by hand rather than via SkiaSharp: SkiaSharp has no TIFF encoder
/// (<see cref="SkiaSharp.SKEncodedImageFormat"/> has no Tiff member), and
/// cannot read TIFF either (see <see cref="TiffImageDecoder"/>). No native dependency is
/// needed either, because <see cref="DecodedImage"/>'s interleaved RGB
/// samples already match TIFF's baseline chunky-RGB layout
/// (PhotometricInterpretation=RGB, SamplesPerPixel=3, BitsPerSample=8/8/8 or
/// 16/16/16, PlanarConfiguration=1/chunky) — encoding is just wrapping the
/// existing samples in a TIFF header + single strip + IFD, with zero pixel
/// conversion (16-bit samples are written little-endian, like the rest of the
/// file). An image that is not sRGB gets its ICC profile in tag 34675. Always
/// lossless (uncompressed) — <see cref="EncodeOptions.Quality"/> is ignored,
/// mirroring <see cref="PngImageEncoder"/>.
/// </remarks>
public sealed class TiffImageEncoder : IImageEncoder
{
    public string Name => "Tiff";

    public bool CanEncode(string format) =>
        format.Equals("tif", StringComparison.OrdinalIgnoreCase)
        || format.Equals("tiff", StringComparison.OrdinalIgnoreCase);

    public int MaxBitDepth => 16;

    public byte[] Encode(DecodedImage image, EncodeOptions options) => EncodeWithProfile(image, ProfileTag.For(image));

    /// <param name="image">The image. Its colour space is not looked at.</param>
    /// <param name="profile">An ICC profile of any length, or null for none.</param>
    internal static byte[] EncodeWithProfile(DecodedImage image, byte[]? profile)
    {
        image.Validate();

        int width = image.Width;
        int height = image.Height;
        int profileLength = profile?.Length ?? 0;
        int profileBytes = profile is null ? 0 : profileLength + (profileLength & 1) + EntryBytes;
        int stripByteCount = StripByteCount(width, height, image.BitDepth, profileBytes);

        // One array of the file's size, so the pixels are copied once. Every byte of it is written below.
        int fileSize = HeaderBytes + stripByteCount + (stripByteCount & 1) + ValueBytes + IfdBytes + profileBytes;
        byte[] file = GC.AllocateUninitializedArray<byte>(fileSize);
        using var ms = new MemoryStream(file);
        using var w = new BinaryWriter(ms);

        // --- Header (8 bytes): "II" (little-endian), TIFF magic 42, and a
        // placeholder IFD offset patched in once we know where the IFD ends
        // up. ---
        w.Write((byte)'I');
        w.Write((byte)'I');
        w.Write((ushort)42);
        w.Write((uint)0);

        // --- Pixel data: a single strip holding the whole image, written
        // immediately after the header. ---
        long stripOffset = ms.Position;
        if (image.BitDepth == 8)
        {
            w.Write(image.Pixels);
        }
        else if (BitConverter.IsLittleEndian)
        {
            w.Write(MemoryMarshal.AsBytes(image.Pixels16.AsSpan()));
        }
        else
        {
            foreach (ushort sample in image.Pixels16) w.Write(sample); // BinaryWriter is always little-endian
        }
        if ((ms.Position & 1) != 0) w.Write((byte)0); // IFD/value offsets must be even

        // --- Out-of-line values: anything wider than the IFD entry's 4-byte
        // inline value/offset slot has to live here, before the IFD itself. ---
        long bitsPerSampleOffset = ms.Position;
        for (int c = 0; c < 3; c++) w.Write((ushort)image.BitDepth);

        long xResolutionOffset = ms.Position;
        w.Write((uint)72);
        w.Write((uint)1); // 72/1 dpi

        long yResolutionOffset = ms.Position;
        w.Write((uint)72);
        w.Write((uint)1);

        long profileOffset = ms.Position;
        if (profile is not null)
        {
            w.Write(profile);
            if ((ms.Position & 1) != 0) w.Write((byte)0);
        }

        // --- IFD: tags must appear in ascending numeric order (TIFF 6.0 §2). ---
        long ifdOffset = ms.Position;
        var entries = new List<(ushort Tag, ushort Type, uint Count, uint Value)>
        {
            (256, TypeLong, 1, (uint)width),                // ImageWidth
            (257, TypeLong, 1, (uint)height),               // ImageLength
            (258, TypeShort, 3, (uint)bitsPerSampleOffset),  // BitsPerSample (8,8,8 or 16,16,16; out-of-line)
            (259, TypeShort, 1, 1),                          // Compression = none
            (262, TypeShort, 1, 2),                          // PhotometricInterpretation = RGB
            (273, TypeLong, 1, (uint)stripOffset),          // StripOffsets
            (277, TypeShort, 1, 3),                          // SamplesPerPixel
            (278, TypeLong, 1, (uint)height),               // RowsPerStrip (single strip)
            (279, TypeLong, 1, (uint)stripByteCount),       // StripByteCounts
            (282, TypeRational, 1, (uint)xResolutionOffset), // XResolution (out-of-line)
            (283, TypeRational, 1, (uint)yResolutionOffset), // YResolution (out-of-line)
            (284, TypeShort, 1, 1),                          // PlanarConfiguration = chunky
            (296, TypeShort, 1, 2),                          // ResolutionUnit = inches
        };
        if (profile is not null) entries.Add((34675, TypeUndefined, (uint)profileLength, (uint)profileOffset)); // ICC profile

        w.Write((ushort)entries.Count);
        foreach (var e in entries)
        {
            w.Write(e.Tag);
            w.Write(e.Type);
            w.Write(e.Count);
            // SHORT/LONG values that fit inline are written as a 4-byte
            // little-endian value, which naturally left-justifies a
            // SHORT-sized value in the low-order bytes with the high-order
            // bytes zeroed — exactly what TIFF's little-endian inline
            // encoding requires.
            w.Write(e.Value);
        }
        w.Write((uint)0); // no next IFD
        Debug.Assert(ms.Position == fileSize);

        ms.Position = 4;
        w.Write((uint)ifdOffset);

        return file;
    }

    /// <summary>The size of the image's single strip.</summary>
    /// <param name="profileBytes">What a profile adds to the file, with its entry.</param>
    /// <exception cref="MigeConversionException">The file would not fit in one array.</exception>
    internal static int StripByteCount(int width, int height, int bitDepth, int profileBytes = 0)
    {
        long bytes = (long)width * height * 3 * (bitDepth / 8);
        return bytes <= Array.MaxLength - NonPixelBytes - profileBytes
            ? (int)bytes
            : throw new MigeConversionException(
                $"A {width}x{height} image with {bitDepth} bits per sample is too large for the TIFF writer.");
    }

    private const int HeaderBytes = 8;
    private const int ValueBytes = 3 * 2 + 2 * 8; // the bits per sample and the two resolutions
    private const int EntryBytes = 12;
    private const int IfdBytes = 2 + 13 * EntryBytes + 4; // the count, 13 entries and the offset of the next IFD

    // More than the header, the out-of-line values and the IFD take together, without a profile.
    private const int NonPixelBytes = 256;

    private const ushort TypeShort = 3;
    private const ushort TypeLong = 4;
    private const ushort TypeRational = 5;
    private const ushort TypeUndefined = 7;
}
