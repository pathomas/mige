using Mige.Codecs.Dng.Develop.Post;
using Mige.Codecs.Dng.Develop.Tone;
using Mige.Core;

namespace Mige.Codecs.Dng.Develop;

/// <summary>
/// Camera Raw's Red, Green and Blue point curves, each as an exact lookup table with an entry per code of
/// the rendered image (256 or 65536). Unlike the master curve they may decrease, and they apply to
/// HDR-profile output too.
/// </summary>
public sealed class ChannelCurveStep : IPostRenderStep
{
    // In the order of an RGB24 pixel.
    private static readonly string[] Names = ["ToneCurvePV2012Red", "ToneCurvePV2012Green", "ToneCurvePV2012Blue"];

    // One table per channel, in the order of Names.
    private readonly byte[][] _tables8;
    // Built by the first Apply to a 16-bit image; conversions that share the step wait for it.
    private readonly Lazy<ushort[][]> _tables16;

    private ChannelCurveStep(Func<double, double>?[] curves, IReadOnlyList<string> curveNames)
    {
        _tables8 = Tables<byte, Sample8>(curves);
        _tables16 = new Lazy<ushort[][]>(() => Tables<ushort, Sample16>(curves));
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
        var curves = new Func<double, double>?[Names.Length];
        var applied = new List<string>();
        for (int c = 0; c < Names.Length; c++)
        {
            var curve = ToneCurvePanel.Point(s, Names[c], out string? invalid);
            if (invalid is not null) problem(invalid);
            if (curve is not null) applied.Add(Names[c]);
            curves[c] = curve;
        }

        return applied.Count == 0 ? null : new ChannelCurveStep(curves, applied);
    }

    public DecodedImage Apply(DecodedImage image, Action<string> note) => image.BitDepth == 16
        ? Map<ushort, Sample16>(image, image.Pixels16, _tables16.Value)
        : Map<byte, Sample8>(image, image.Pixels, _tables8);

    private static DecodedImage Map<T, S>(DecodedImage image, T[] source, T[][] tables)
        where T : unmanaged where S : struct, ISample<T>
    {
        // At this depth: a slight curve can be the identity in 8 bits and not in 16.
        if (Array.TrueForAll(tables, IsIdentity<T, S>)) return image;

        T[] red = tables[0], green = tables[1], blue = tables[2];
        int width = image.Width;
        var pixels = new T[source.Length];
        Parallel.For(0, image.Height, row =>
        {
            for (int i = row * width * 3, end = i + width * 3; i < end; i += 3)
            {
                pixels[i] = red[S.ToCode(source[i])];
                pixels[i + 1] = green[S.ToCode(source[i + 1])];
                pixels[i + 2] = blue[S.ToCode(source[i + 2])];
            }
        });
        return S.Image(width, image.Height, pixels);
    }

    private static T[][] Tables<T, S>(Func<double, double>?[] curves) where T : unmanaged where S : struct, ISample<T> =>
        Array.ConvertAll(curves, Table<T, S>);

    // The curve at each code; the identity when there is none.
    private static T[] Table<T, S>(Func<double, double>? curve) where T : unmanaged where S : struct, ISample<T>
    {
        var table = new T[S.Max + 1];
        for (int i = 0; i < table.Length; i++)
        {
            T code = S.FromCode(i);
            table[i] = curve is null ? code : S.FromUnit(curve(S.ToUnitDouble(code)));
        }

        return table;
    }

    private static bool IsIdentity<T, S>(T[] table) where T : unmanaged where S : struct, ISample<T>
    {
        for (int i = 0; i < table.Length; i++)
        {
            if (S.ToCode(table[i]) != i) return false;
        }

        return true;
    }
}
