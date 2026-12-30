using Mige.Core;

namespace Mige.Cli;

internal static class ColorSpaceOption
{
    // Null is the space of the source.
    private static readonly Dictionary<string, RgbColorSpace?> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["srgb"] = RgbColorSpace.Srgb,
        ["p3"] = RgbColorSpace.DisplayP3,
        ["adobergb"] = RgbColorSpace.AdobeRgb,
        ["prophoto"] = RgbColorSpace.ProPhotoRgb,
        ["rec2020"] = RgbColorSpace.Rec2020,
        ["source"] = null,
    };

    /// <summary>
    /// Removes <c>--color-space srgb|p3|adobergb|prophoto|rec2020|source</c> from <paramref name="args"/>. It may be
    /// given once. <paramref name="space"/> is sRGB when it is absent, and null for that of the source.
    /// </summary>
    internal static bool TryExtract(ref string[] args, out RgbColorSpace? space, out string? error)
    {
        space = RgbColorSpace.Srgb;
        error = null;
        bool given = false;
        var rest = new List<string>(args.Length);
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] != "--color-space")
            {
                rest.Add(args[i]);
                continue;
            }

            if (given)
            {
                error = "--color-space can be given only once";
                return false;
            }

            given = true;
            if (i + 1 == args.Length || !Names.TryGetValue(args[++i], out space))
            {
                error = "--color-space requires srgb, p3, adobergb, prophoto, rec2020 or source, e.g. --color-space p3";
                return false;
            }
        }

        args = [.. rest];
        return true;
    }

    /// <summary>
    /// A note for the spaces that are so wide that 8 bits are too few steps, or null. That of the source is not known
    /// here, and its numbers are kept, so it gets none. More bits help only a source that has them: others stay at 8.
    /// </summary>
    internal static string? BandingNote(RgbColorSpace? space, int bitDepth, EncoderRegistry encoders) =>
        bitDepth <= 8 && space is (RgbColorSpace.ProPhotoRgb or RgbColorSpace.Rec2020)
            ? $"{space.Value.DisplayName()} at 8 bits per channel can show bands in smooth areas; " +
              $"for a source with more than 8 bits, use --bit-depth 16 ({string.Join(", ", BitDepthOption.DeepFormats(encoders))})"
            : null;
}
