using Mige.Codecs.Common;
using Mige.Codecs.Dng.Develop.Post;
using Mige.Core;

namespace Mige.Codecs.Dng.Develop.Color;

/// <summary>
/// Camera Raw's colour grading and split toning: tints and lifts the shadows, midtones, highlights and the
/// whole image, the first three weighted by zones of Rec.709 luma. Camera Raw writes the shadow and
/// highlight wheels and the balance under the split-toning names; the <c>ColorGrade*</c> spellings of those
/// are aliases, which win when present, except that an override beats a value of the file under the other
/// spelling. Not yet fitted to Camera Raw.
/// </summary>
public sealed class ColorGradeStep : IPostRenderStep
{
    private const string Label = "colour grading";

    // The settings that have two spellings: the alias and Camera Raw's name.
    private static readonly (string Alias, string Name) ShadowHue = ("ColorGradeShadowHue", "SplitToningShadowHue"),
        ShadowSat = ("ColorGradeShadowSat", "SplitToningShadowSaturation"),
        HighlightHue = ("ColorGradeHighlightHue", "SplitToningHighlightHue"),
        HighlightSat = ("ColorGradeHighlightSat", "SplitToningHighlightSaturation"),
        BalanceName = ("ColorGradeBalance", "SplitToningBalance");

    // The settings with one spelling.
    private static readonly string[] SingleNames =
    [
        "ColorGradeMidtoneHue", "ColorGradeMidtoneSat", "ColorGradeGlobalHue", "ColorGradeGlobalSat",
        "ColorGradeShadowLum", "ColorGradeMidtoneLum", "ColorGradeHighlightLum", "ColorGradeGlobalLum",
        "ColorGradeBlending",
    ];

    // The split points stay this far from black and white.
    private const double MinSplit = 0.05, MaxSplit = 0.95;

    private readonly double _split, _gamma;

    // What each zone adds to R, G and B at weight 1.
    private readonly (float R, float G, float B) _shadow, _midtone, _highlight, _global;

    // The same step for images in another colour space.
    private readonly Func<RgbColorSpace, ColorGradeStep> _in;

    private ColorGradeStep(Zone shadow, Zone midtone, Zone highlight, Zone global, double balance, double blending,
        DevelopTuning tuning, RgbColorSpace space = RgbColorSpace.Srgb)
    {
        double tint = tuning["Grade.TintStrength"], lum = tuning["Grade.LumStrength"];
        _shadow = Offset(shadow, tint, lum, space);
        _midtone = Offset(midtone, tint, lum, space);
        _highlight = Offset(highlight, tint, lum, space);
        _global = Offset(global, tint, lum, space);
        HasTint = new[] { shadow, midtone, highlight, global }.Any(zone => zone.Saturation != 0);
        _in = other => new ColorGradeStep(shadow, midtone, highlight, global, balance, blending, tuning, other);
        _split = Math.Clamp(0.5 - 0.5 * tuning["Grade.BalanceShift"] * balance, MinSplit, MaxSplit);
        _gamma = Math.Pow(2, tuning["Grade.BlendingPower"] * (0.5 - blending));
    }

    public string Name => Label;

    /// <summary>Whether a zone has a colour, not only a luminance.</summary>
    internal bool HasTint { get; }

    /// <summary>
    /// The step whose tints look the same on images with the primaries of <paramref name="space"/> and the curve of
    /// sRGB. This one is for sRGB.
    /// </summary>
    internal ColorGradeStep In(RgbColorSpace space) => space == RgbColorSpace.Srgb ? this : _in(space);

    /// <summary>
    /// The step for <paramref name="s"/>, or null when every zone has saturation 0 and luminance 0; a hue,
    /// the balance or the blending alone does nothing.
    /// </summary>
    /// <param name="notes">Receives a message for a value that was clamped or replaced by its default.</param>
    /// <param name="overrides">The settings given on top of the file's, which <paramref name="s"/> already holds.</param>
    public static ColorGradeStep? TryCreate(DevelopSettings s, DevelopTuning tuning, List<string> notes,
        IReadOnlyDictionary<string, string>? overrides = null)
    {
        double Read(string name, double fallback, double min, double max) =>
            PostPixels.ReadModifier(s, Label, name, fallback, min, max, notes);

        string Chosen((string Alias, string Name) pair) => Pick(s, overrides, pair);

        Zone ReadZone(string hue, string saturation, string lum)
        {
            double sat = Read(saturation, 0, 0, 100);
            // Without saturation the hue does nothing, so it is not read.
            return new Zone(sat == 0 ? 0 : Read(hue, 0, 0, 360), sat / 100, Read(lum, 0, -100, 100) / 100);
        }

        var shadow = ReadZone(Chosen(ShadowHue), Chosen(ShadowSat), "ColorGradeShadowLum");
        var midtone = ReadZone("ColorGradeMidtoneHue", "ColorGradeMidtoneSat", "ColorGradeMidtoneLum");
        var highlight = ReadZone(Chosen(HighlightHue), Chosen(HighlightSat), "ColorGradeHighlightLum");
        var global = ReadZone("ColorGradeGlobalHue", "ColorGradeGlobalSat", "ColorGradeGlobalLum");
        if (shadow.IsNeutral && midtone.IsNeutral && highlight.IsNeutral && global.IsNeutral) return null;

        double balance = Read(Chosen(BalanceName), 0, -100, 100);
        double blending = Read("ColorGradeBlending", 50, 0, 100);
        return new ColorGradeStep(shadow, midtone, highlight, global, balance / 100, blending / 100, tuning);
    }

    /// <summary>
    /// Brings <paramref name="applied"/>, the names the plan has dealt with, up to date for the colour-grading
    /// settings; <paramref name="created"/> says whether <see cref="TryCreate"/> gave a step. A step applies
    /// every name it reads and the file's values under the other spellings; an override whose value was not
    /// used is never applied.
    /// </summary>
    internal static void MarkApplied(DevelopSettings s, IReadOnlyDictionary<string, string>? overrides, bool created,
        ISet<string> applied)
    {
        bool Overridden(string name) => overrides?.ContainsKey(name) == true;

        (string Alias, string Name)[][] wheels = [[ShadowHue, ShadowSat], [HighlightHue, HighlightSat], [BalanceName]];
        if (created)
        {
            applied.UnionWith(SingleNames);
            foreach (var (alias, name) in wheels.SelectMany(w => w)) applied.UnionWith([alias, name]);
        }

        foreach (var wheel in wheels)
        {
            // An override of a wheel's saturation replaces the file's wheel, under either spelling, even when
            // it turns the wheel off and there is no step.
            if (wheel.Length > 1 && Overridden(Pick(s, overrides, wheel[1])))
            {
                applied.UnionWith(wheel.SelectMany(p => new[] { p.Alias, p.Name }).Where(n => !Overridden(n)));
            }

            foreach (var pair in wheel)
            {
                string other = Pick(s, overrides, pair) == pair.Alias ? pair.Name : pair.Alias;
                if (Overridden(other)) applied.Remove(other);
            }
        }
    }

    /// <summary>
    /// True when <paramref name="name"/> is a hue of a colour-grade or split-toning wheel whose saturation, under
    /// the spelling <see cref="TryCreate"/> reads (<paramref name="overrides"/> included), is not active: on a
    /// grey wheel the hue does nothing, whatever its value or spelling.
    /// </summary>
    internal static bool IsHueOnGreyWheel(DevelopSettings s, IReadOnlyDictionary<string, string>? overrides, string name)
    {
        string? saturation = name == ShadowHue.Alias || name == ShadowHue.Name ? Pick(s, overrides, ShadowSat)
            : name == HighlightHue.Alias || name == HighlightHue.Name ? Pick(s, overrides, HighlightSat)
            : name == "ColorGradeMidtoneHue" ? "ColorGradeMidtoneSat"
            : name == "ColorGradeGlobalHue" ? "ColorGradeGlobalSat"
            : null;
        return saturation is not null && !CameraRawDefaults.IsActive(s, saturation);
    }

    // The spelling whose value counts: an overridden one over one from the file, else the alias when present.
    private static string Pick(DevelopSettings s, IReadOnlyDictionary<string, string>? overrides,
        (string Alias, string Name) pair)
    {
        bool alias = overrides?.ContainsKey(pair.Alias) == true, name = overrides?.ContainsKey(pair.Name) == true;
        if (alias != name) return alias ? pair.Alias : pair.Name;
        return s.GetString(pair.Alias) is null ? pair.Name : pair.Alias;
    }

    public DecodedImage Apply(DecodedImage image, Action<string> note)
    {
        float[] rgb = PostPixels.ToGamma(image);
        int width = image.Width, height = image.Height;
        double gamma = _gamma;
        bool unit = gamma == 1;

        Parallel.For(0, height, row =>
        {
            for (int x = 0, i = row * width * 3; x < width; x++, i += 3)
            {
                double y = PostPixels.LumaRed * rgb[i] + PostPixels.LumaGreen * rgb[i + 1] + PostPixels.LumaBlue * rgb[i + 2];
                double shadows = 1 - SmoothStep(0, _split, y), highlights = SmoothStep(_split, 1, y);
                double midtones = Math.Max(0, 1 - shadows - highlights);
                // Pow(x, 1) is x exactly, and the default blending gives that.
                float ws = (float)(unit ? shadows : Math.Pow(shadows, gamma));
                float wm = (float)(unit ? midtones : Math.Pow(midtones, gamma));
                float wh = (float)(unit ? highlights : Math.Pow(highlights, gamma));

                rgb[i] += ws * _shadow.R + wm * _midtone.R + wh * _highlight.R + _global.R;
                rgb[i + 1] += ws * _shadow.G + wm * _midtone.G + wh * _highlight.G + _global.G;
                rgb[i + 2] += ws * _shadow.B + wm * _midtone.B + wh * _highlight.B + _global.B;
            }
        });
        return PostPixels.FromGamma(rgb, width, height, image.BitDepth);
    }

    private static (float, float, float) Offset(Zone zone, double tintStrength, double lumStrength, RgbColorSpace space)
    {
        var (r, g, b) = Chroma(zone.Hue);
        double tint = tintStrength * zone.Saturation, lift = lumStrength * zone.Lum;
        if (tint != 0 && space != RgbColorSpace.Srgb)
        {
            // The colour that mid grey gets, in the other primaries. Grey is the same numbers in every space.
            const double Mid = 0.5;
            RgbNumbers srgb = RgbNumbers.Of(RgbColorSpace.Srgb);
            double[] m = srgb.MatrixTo(RgbNumbers.Of(space)), light = [srgb.Decode(Mid + tint * r), srgb.Decode(Mid + tint * g), srgb.Decode(Mid + tint * b)];
            double Channel(int row) => (srgb.Encode(m[row] * light[0] + m[row + 1] * light[1] + m[row + 2] * light[2]) - Mid) / tint;
            (r, g, b) = (Channel(0), Channel(3), Channel(6));
        }

        return ((float)(tint * r + lift), (float)(tint * g + lift), (float)(tint * b + lift));
    }

    // The unit vector from grey towards the fully saturated colour of this hue, at no change of luma.
    private static (double R, double G, double B) Chroma(double hue)
    {
        // HSV to RGB at saturation and value 1.
        double Channel(double n)
        {
            double k = (n + hue / 60) % 6;
            return 1 - Math.Clamp(Math.Min(k, 4 - k), 0, 1);
        }

        double r = Channel(5), g = Channel(3), b = Channel(1);
        double y = PostPixels.LumaRed * r + PostPixels.LumaGreen * g + PostPixels.LumaBlue * b;
        (r, g, b) = (r - y, g - y, b - y);
        double length = Math.Sqrt(r * r + g * g + b * b);
        return (r / length, g / length, b / length);
    }

    private static double SmoothStep(double edge0, double edge1, double x)
    {
        double t = Math.Clamp((x - edge0) / (edge1 - edge0), 0, 1);
        return t * t * (3 - 2 * t);
    }

    // Hue in degrees; saturation and luminance as fractions.
    private readonly record struct Zone(double Hue, double Saturation, double Lum)
    {
        public bool IsNeutral => Saturation == 0 && Lum == 0;
    }
}
