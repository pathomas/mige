using System.Runtime.Intrinsics;

namespace Mige.Codecs.Common;

/// <summary>Moves pixels between 3 samples (<see cref="Mige.Core.DecodedImage"/>) and 4 (Skia).</summary>
/// <remarks>
/// The spans check every load and store, so no vector reaches past a buffer. A processor without a byte shuffle
/// gives the same result, only slower.
/// </remarks>
internal static class PixelPacking
{
    /// <summary>Adds an opaque fourth byte to every pixel.</summary>
    /// <param name="rgb">3 bytes per pixel.</param>
    /// <param name="rgbx">4 bytes for each of those pixels.</param>
    public static void RgbToRgbx(ReadOnlySpan<byte> rgb, Span<byte> rgbx)
    {
        // Four pixels at a time: 16 bytes are read, of which the last 4 belong to the next step.
        Vector128<byte> opaque = Vector128.Create(0, 0, 0, 255, 0, 0, 0, 255, 0, 0, 0, 255, 0, 0, 0, 255);
        while (rgb.Length >= 16)
        {
            Vector128<byte> four = Vector128.Create(rgb);
            (Vector128.Shuffle(four, Vector128.Create((byte)0, 1, 2, 255, 3, 4, 5, 255, 6, 7, 8, 255, 9, 10, 11, 255)) | opaque).CopyTo(rgbx);
            rgb = rgb[12..];
            rgbx = rgbx[16..];
        }

        for (; rgb.Length > 0; rgb = rgb[3..], rgbx = rgbx[4..])
        {
            rgbx[0] = rgb[0];
            rgbx[1] = rgb[1];
            rgbx[2] = rgb[2];
            rgbx[3] = 255;
        }
    }

    /// <summary>Adds an opaque fourth sample to every pixel.</summary>
    /// <param name="rgb">3 samples per pixel.</param>
    /// <param name="rgba">4 samples for each of those pixels.</param>
    public static void RgbToRgba(ReadOnlySpan<ushort> rgb, Span<ushort> rgba)
    {
        // Two pixels at a time: 8 samples are read, of which the last 2 belong to the next step.
        Vector128<ushort> opaque = Vector128.Create(0, 0, 0, ushort.MaxValue, 0, 0, 0, ushort.MaxValue);
        while (rgb.Length >= 8)
        {
            Vector128<ushort> two = Vector128.Create(rgb);
            (Vector128.Shuffle(two, Vector128.Create((ushort)0, 1, 2, 255, 3, 4, 5, 255)) | opaque).CopyTo(rgba);
            rgb = rgb[6..];
            rgba = rgba[8..];
        }

        for (; rgb.Length > 0; rgb = rgb[3..], rgba = rgba[4..])
        {
            rgba[0] = rgb[0];
            rgba[1] = rgb[1];
            rgba[2] = rgb[2];
            rgba[3] = ushort.MaxValue;
        }
    }

    /// <summary>Drops the fourth byte of every pixel.</summary>
    /// <param name="rgba">4 bytes per pixel.</param>
    /// <param name="rgb">3 bytes for each of those pixels.</param>
    public static void RgbaToRgb(ReadOnlySpan<byte> rgba, Span<byte> rgb)
    {
        // Four pixels at a time. A store writes 16 bytes, of which the next one replaces the last 4.
        while (rgb.Length >= 16)
        {
            Vector128<byte> four = Vector128.Create(rgba);
            Vector128.Shuffle(four, Vector128.Create((byte)0, 1, 2, 4, 5, 6, 8, 9, 10, 12, 13, 14, 255, 255, 255, 255)).CopyTo(rgb);
            rgba = rgba[16..];
            rgb = rgb[12..];
        }

        for (; rgb.Length > 0; rgba = rgba[4..], rgb = rgb[3..])
        {
            rgb[0] = rgba[0];
            rgb[1] = rgba[1];
            rgb[2] = rgba[2];
        }
    }
}
