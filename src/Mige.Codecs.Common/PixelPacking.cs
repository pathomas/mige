using System.Runtime.Intrinsics;

namespace Mige.Codecs.Common;

/// <summary>Moves pixels between 3 samples (<see cref="Mige.Core.DecodedImage"/>) and 4 (Skia).</summary>
/// <remarks>
/// The spans check every load and store, so no vector reaches past a buffer. A processor without a byte shuffle
/// gives the same result, only slower.
/// </remarks>
internal static class PixelPacking
{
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
