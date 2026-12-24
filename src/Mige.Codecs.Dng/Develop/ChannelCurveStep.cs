using Mige.Codecs.Dng.Develop.Tone;
using Mige.Core;

namespace Mige.Codecs.Dng.Develop;

/// <summary>
/// Camera Raw's Red, Green and Blue point curves, each as an exact 8-bit lookup table on the rendered
/// image. Unlike the master curve they may decrease, and they apply to HDR-profile output too.
/// </summary>
public sealed class ChannelCurveStep : IPostRenderStep
{
    // In the order of an RGB24 pixel.
    private static readonly string[] Names = ["ToneCurvePV2012Red", "ToneCurvePV2012Green", "ToneCurvePV2012Blue"];

    private readonly byte[] _red, _green, _blue;

    private ChannelCurveStep(byte[] red, byte[] green, byte[] blue, IReadOnlyList<string> curveNames)
    {
        (_red, _green, _blue) = (red, green, blue);
        CurveNames = curveNames;
    }

    public string Name => "channel curves";

    /// <summary>The settings this step applies: the channel curves that are usable and not the identity.</summary>
    public IReadOnlyList<string> CurveNames { get; }

    /// <summary>
    /// The step for <paramref name="s"/>, or null when no channel curve is usable and not the identity.
    /// </summary>
    /// <param name="problem">Receives a message for each unusable curve, which is left as the identity.</param>
    public static ChannelCurveStep? TryCreate(DevelopSettings s, Action<string> problem)
    {
        var luts = new byte[3][];
        var applied = new List<string>();
        for (int c = 0; c < Names.Length; c++)
        {
            var curve = ToneCurvePanel.Point(s, Names[c], out string? invalid);
            if (invalid is not null) problem(invalid);
            if (curve is not null) applied.Add(Names[c]);
            luts[c] = Lut(curve);
        }

        return applied.Count == 0 ? null : new ChannelCurveStep(luts[0], luts[1], luts[2], applied);
    }

    public DecodedImage Apply(DecodedImage image, Action<string> note)
    {
        if (IsIdentity(_red) && IsIdentity(_green) && IsIdentity(_blue)) return image;

        int width = image.Width;
        byte[] source = image.Pixels;
        var pixels = new byte[source.Length];
        Parallel.For(0, image.Height, row =>
        {
            for (int i = row * width * 3, end = i + width * 3; i < end; i += 3)
            {
                pixels[i] = _red[source[i]];
                pixels[i + 1] = _green[source[i + 1]];
                pixels[i + 2] = _blue[source[i + 2]];
            }
        });
        return new DecodedImage(width, image.Height, pixels);
    }

    // The curve at each 8-bit code; the identity when there is none.
    private static byte[] Lut(Func<double, double>? curve)
    {
        var lut = new byte[256];
        for (int i = 0; i < lut.Length; i++)
        {
            lut[i] = curve is null ? (byte)i : (byte)Math.Round(255 * curve(i / 255.0), MidpointRounding.AwayFromZero);
        }

        return lut;
    }

    private static bool IsIdentity(byte[] lut)
    {
        for (int i = 0; i < lut.Length; i++)
        {
            if (lut[i] != i) return false;
        }

        return true;
    }
}
