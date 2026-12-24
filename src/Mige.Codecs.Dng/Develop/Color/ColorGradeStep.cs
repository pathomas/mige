using Mige.Codecs.Dng.Develop.Post;
using Mige.Core;

namespace Mige.Codecs.Dng.Develop.Color;

/// <summary>
/// Camera Raw's colour grading and split toning: tints and lifts the shadows, midtones, highlights and the
/// whole image, the first three weighted by zones of Rec.709 luma. Camera Raw writes the shadow and
/// highlight wheels and the balance under the split-toning names; the <c>ColorGrade*</c> spellings of those
/// are aliases, which win when present. Not yet fitted to Camera Raw.
/// </summary>
public sealed class ColorGradeStep : IPostRenderStep
{
    private const string Label = "colour grading";

    // The split points stay this far from black and white.
    private const double MinSplit = 0.05, MaxSplit = 0.95;

    private readonly double _split, _gamma;

    // What each zone adds to R, G and B at weight 1.
    private readonly (float R, float G, float B) _shadow, _midtone, _highlight, _global;

    private ColorGradeStep(Zone shadow, Zone midtone, Zone highlight, Zone global, double balance, double blending,
        DevelopTuning tuning)
    {
        double tint = tuning["Grade.TintStrength"], lum = tuning["Grade.LumStrength"];
        _shadow = Offset(shadow, tint, lum);
        _midtone = Offset(midtone, tint, lum);
        _highlight = Offset(highlight, tint, lum);
        _global = Offset(global, tint, lum);
        _split = Math.Clamp(0.5 - 0.5 * tuning["Grade.BalanceShift"] * balance, MinSplit, MaxSplit);
        _gamma = Math.Pow(2, tuning["Grade.BlendingPower"] * (0.5 - blending));
    }

    /// <summary>Every setting the step reads, aliases included; a created step applies them.</summary>
    public static IReadOnlyList<string> SettingNames { get; } =
    [
        "SplitToningShadowHue", "SplitToningShadowSaturation", "SplitToningHighlightHue", "SplitToningHighlightSaturation",
        "ColorGradeShadowHue", "ColorGradeShadowSat", "ColorGradeHighlightHue", "ColorGradeHighlightSat",
        "ColorGradeMidtoneHue", "ColorGradeMidtoneSat", "ColorGradeGlobalHue", "ColorGradeGlobalSat",
        "ColorGradeShadowLum", "ColorGradeMidtoneLum", "ColorGradeHighlightLum", "ColorGradeGlobalLum",
        "ColorGradeBlending", "SplitToningBalance", "ColorGradeBalance",
    ];

    public string Name => Label;

    /// <summary>
    /// The step for <paramref name="s"/>, or null when every zone has saturation 0 and luminance 0; a hue,
    /// the balance or the blending alone does nothing.
    /// </summary>
    /// <param name="notes">Receives a message for a value that was clamped or replaced by its default.</param>
    public static ColorGradeStep? TryCreate(DevelopSettings s, DevelopTuning tuning, List<string> notes)
    {
        double Read(string name, double fallback, double min, double max) =>
            PostPixels.ReadModifier(s, Label, name, fallback, min, max, notes);

        // The alias when the file has it, else Camera Raw's name.
        string Pick(string alias, string name) => s.GetString(alias) is null ? name : alias;

        Zone ReadZone(string hue, string saturation, string lum)
        {
            double sat = Read(saturation, 0, 0, 100);
            // Without saturation the hue does nothing, so it is not read.
            return new Zone(sat == 0 ? 0 : Read(hue, 0, 0, 360), sat / 100, Read(lum, 0, -100, 100) / 100);
        }

        var shadow = ReadZone(Pick("ColorGradeShadowHue", "SplitToningShadowHue"),
            Pick("ColorGradeShadowSat", "SplitToningShadowSaturation"), "ColorGradeShadowLum");
        var midtone = ReadZone("ColorGradeMidtoneHue", "ColorGradeMidtoneSat", "ColorGradeMidtoneLum");
        var highlight = ReadZone(Pick("ColorGradeHighlightHue", "SplitToningHighlightHue"),
            Pick("ColorGradeHighlightSat", "SplitToningHighlightSaturation"), "ColorGradeHighlightLum");
        var global = ReadZone("ColorGradeGlobalHue", "ColorGradeGlobalSat", "ColorGradeGlobalLum");
        if (shadow.IsNeutral && midtone.IsNeutral && highlight.IsNeutral && global.IsNeutral) return null;

        double balance = Read(Pick("ColorGradeBalance", "SplitToningBalance"), 0, -100, 100);
        double blending = Read("ColorGradeBlending", 50, 0, 100);
        return new ColorGradeStep(shadow, midtone, highlight, global, balance / 100, blending / 100, tuning);
    }

    public DecodedImage Apply(DecodedImage image, Action<string> note)
    {
        float[] rgb = PostPixels.ToGamma(image);
        int width = image.Width, height = image.Height;

        Parallel.For(0, height, row =>
        {
            for (int x = 0, i = row * width * 3; x < width; x++, i += 3)
            {
                double y = PostPixels.LumaRed * rgb[i] + PostPixels.LumaGreen * rgb[i + 1] + PostPixels.LumaBlue * rgb[i + 2];
                double shadows = 1 - SmoothStep(0, _split, y), highlights = SmoothStep(_split, 1, y);
                double midtones = Math.Max(0, 1 - shadows - highlights);
                float ws = (float)Math.Pow(shadows, _gamma);
                float wm = (float)Math.Pow(midtones, _gamma);
                float wh = (float)Math.Pow(highlights, _gamma);

                rgb[i] += ws * _shadow.R + wm * _midtone.R + wh * _highlight.R + _global.R;
                rgb[i + 1] += ws * _shadow.G + wm * _midtone.G + wh * _highlight.G + _global.G;
                rgb[i + 2] += ws * _shadow.B + wm * _midtone.B + wh * _highlight.B + _global.B;
            }
        });
        return PostPixels.FromGamma(rgb, width, height);
    }

    private static (float, float, float) Offset(Zone zone, double tintStrength, double lumStrength)
    {
        var (r, g, b) = Chroma(zone.Hue);
        double tint = tintStrength * zone.Saturation, lift = lumStrength * zone.Lum;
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
