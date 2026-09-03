using Mige.Core;

namespace Mige.Codecs.Common;

/// <summary>
/// Encodes a <see cref="DecodedImage"/> to a baseline, uncompressed TIFF
/// (TIFF 6.0, classic 32-bit, little-endian byte order) for the "tif"/"tiff"
/// output formats.
/// </summary>
/// <remarks>
/// Written by hand rather than via SkiaSharp: SkiaSharp has no TIFF encoder
/// (<see cref="SkiaSharp.SKEncodedImageFormat"/> has no Tiff member, only
/// decode support goes through libtiff internally). No native dependency is
/// needed either, because <see cref="DecodedImage"/>'s RGB24 interleaved
/// buffer already matches TIFF's baseline chunky-RGB layout byte-for-byte
/// (PhotometricInterpretation=RGB, SamplesPerPixel=3, BitsPerSample=8/8/8,
/// PlanarConfiguration=1/chunky) — encoding is just wrapping the existing
/// pixel buffer in a TIFF header + single strip + IFD, with zero pixel
/// conversion. Always lossless (uncompressed) — <see cref="EncodeOptions.Quality"/>
/// is ignored, mirroring <see cref="PngImageEncoder"/>.
/// </remarks>
public sealed class TiffImageEncoder : IImageEncoder
{
    public string Name => "Tiff";

    public bool CanEncode(string format) =>
        format.Equals("tif", StringComparison.OrdinalIgnoreCase)
        || format.Equals("tiff", StringComparison.OrdinalIgnoreCase);

    public byte[] Encode(DecodedImage image, EncodeOptions options)
    {
        image.Validate();

        int width = image.Width;
        int height = image.Height;
        byte[] pixels = image.Pixels;
        int stripByteCount = pixels.Length;

        using var ms = new MemoryStream(stripByteCount + 256);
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
        w.Write(pixels);
        if ((ms.Position & 1) != 0) w.Write((byte)0); // IFD/value offsets must be even

        // --- Out-of-line values: anything wider than the IFD entry's 4-byte
        // inline value/offset slot has to live here, before the IFD itself. ---
        long bitsPerSampleOffset = ms.Position;
        w.Write((ushort)8);
        w.Write((ushort)8);
        w.Write((ushort)8);

        long xResolutionOffset = ms.Position;
        w.Write((uint)72);
        w.Write((uint)1); // 72/1 dpi

        long yResolutionOffset = ms.Position;
        w.Write((uint)72);
        w.Write((uint)1);

        // --- IFD: tags must appear in ascending numeric order (TIFF 6.0 §2). ---
        long ifdOffset = ms.Position;
        var entries = new (ushort Tag, ushort Type, uint Count, uint Value)[]
        {
            (256, TypeLong, 1, (uint)width),                // ImageWidth
            (257, TypeLong, 1, (uint)height),               // ImageLength
            (258, TypeShort, 3, (uint)bitsPerSampleOffset),  // BitsPerSample (8,8,8; out-of-line)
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

        w.Write((ushort)entries.Length);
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

        ms.Position = 4;
        w.Write((uint)ifdOffset);

        return ms.ToArray();
    }

    private const ushort TypeShort = 3;
    private const ushort TypeLong = 4;
    private const ushort TypeRational = 5;
}
