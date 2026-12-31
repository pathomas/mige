using System.Globalization;
using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Dng.Develop.Post;
using Mige.Core;

namespace Mige.DevelopFit;

/// <summary>One export-kit case measured against its Camera Raw export.</summary>
/// <param name="Name">The file name without its extension.</param>
/// <param name="Case">The name of its <see cref="ExportKitCase"/>.</param>
/// <param name="Measure">What the two distances are: <see cref="SliderShape.MeanDeltaE"/> or <see cref="SliderShape.FineDetail"/>.</param>
/// <param name="With">The distance between the export and Mige's render with the case's settings.</param>
/// <param name="Without">The same for Mige's render with the case's settings left out (<see cref="ExportKitCase.Neutral"/>).</param>
/// <param name="Problem">Why the two were not compared, or null.</param>
internal sealed record ShapeResult(string Name, string Case, string Measure, double With, double Without, string? Problem)
{
    /// <summary>True when the render with the case's settings is the closer one.</summary>
    public bool Passed => Problem is null && With < Without;

    public override string ToString() => Problem is not null
        ? $"{Name}: {Problem}"
        : string.Create(CultureInfo.InvariantCulture,
            $"{Name}: {Measure} {With:0.#####} with the case's settings, {Without:0.#####} without ({(Passed ? "closer" : "not closer")})");
}

/// <summary>
/// The check of an export-kit folder once Camera Raw's JPEGs are in it: a slider that Mige shapes as Camera Raw does
/// brings Mige's render closer to the export than leaving the slider out. No threshold: it pins the direction of the
/// effect and that it is of the right order. Grain is the exception: Camera Raw's pattern is not Mige's, so pixel by
/// pixel a render with grain is further from the export than one without, however well the amount matches. A grain
/// case compares how much fine detail the images have instead.
/// </summary>
internal static class SliderShape
{
    /// <summary>The measure of most cases: the mean ΔE2000 between render and export.</summary>
    public const string MeanDeltaE = "MeanDeltaE";

    /// <summary>The measure of a grain case: the difference of <see cref="FineDetailOf"/> between render and export.</summary>
    public const string FineDetail = "fine detail difference";

    /// <summary>
    /// A result for every DNG in <paramref name="folder"/> that is a case of the kit with settings
    /// (<see cref="ExportKitCases.Of"/>; not a base case) and has its JPEG, ordinal by name. Renders on the CPU, at
    /// full size, twice per case. The export must have the render's size: within one pixel per axis, or two for a
    /// case with a crop angle; the overlap is compared.
    /// </summary>
    public static IReadOnlyList<ShapeResult> Check(string folder)
    {
        var renderer = new CaseRenderer(gpu: null, TextWriter.Null);
        var results = new List<ShapeResult>();
        foreach (var item in ReferenceSet.Scan(folder))
        {
            if (item.JpegPath is not { } jpeg || ExportKitCases.Of(item.Name) is not { Settings.Count: > 0 } kitCase) continue;

            try
            {
                results.Add(Measure(renderer, item, jpeg, kitCase));
            }
            catch (Exception ex) when (Runner.IsCaseFailure(ex))
            {
                results.Add(new ShapeResult(item.Name, kitCase.Name, MeasureOf(kitCase), double.NaN, double.NaN, ex.Message));
            }
        }

        return results;
    }

    private static ShapeResult Measure(CaseRenderer renderer, ReferenceCase item, string jpeg, ExportKitCase kitCase)
    {
        ShapeResult Problem(string text) => new(item.Name, kitCase.Name, MeasureOf(kitCase), double.NaN, double.NaN, text);

        var options = new DngDecodeOptions(ApplyXmpDevelop: true);
        var (negative, settings) = CaseRenderer.Load(item, options);
        // Camera Raw may write the settings again when it saves; the comparison is only of the kit's own.
        foreach (var (name, value) in kitCase.Settings)
        {
            string? found = settings.GetString(name);
            bool same = double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double wanted)
                ? settings.TryGetDouble(name, out double held) && held == wanted
                : string.Equals(found?.Trim(), value, StringComparison.Ordinal);
            if (!same) return Problem($"the file's settings are not the case's: {name} is {found ?? "absent"}, not {value}");
        }

        var reference = ColorMetrics.LoadJpeg(jpeg, out string colorSpace);
        if (colorSpace != "sRGB") return Problem($"the export is in {colorSpace}, not sRGB");

        var with = renderer.Render(item, negative, settings, options);
        int tolerance = kitCase.Settings.ContainsKey("CropAngle") ? 2 : 1;
        if (Math.Abs(with.Width - reference.Width) > tolerance || Math.Abs(with.Height - reference.Height) > tolerance)
        {
            return Problem($"size {reference.Width}x{reference.Height}, where Mige renders {with.Width}x{with.Height}");
        }

        var without = renderer.Render(item, negative, settings.With(kitCase.Neutral), options);
        int width = Math.Min(with.Width, reference.Width), height = Math.Min(with.Height, reference.Height);
        reference = TopLeft(reference, width, height);
        with = TopLeft(with, width, height);
        without = TopLeft(without, width, height);
        if (MeasureOf(kitCase) == FineDetail)
        {
            double wanted = FineDetailOf(reference);
            return new ShapeResult(item.Name, kitCase.Name, FineDetail,
                Math.Abs(FineDetailOf(with) - wanted), Math.Abs(FineDetailOf(without) - wanted), Problem: null);
        }

        return new ShapeResult(item.Name, kitCase.Name, MeanDeltaE,
            ColorMetrics.Compare(with, reference).MeanDeltaE, ColorMetrics.Compare(without, reference).MeanDeltaE, Problem: null);
    }

    private static string MeasureOf(ExportKitCase kitCase) => kitCase.Settings.ContainsKey("GrainAmount") ? FineDetail : MeanDeltaE;

    /// <summary>
    /// How much fine detail an 8-bit image has: the mean, over the pixels not on the border, of how far the Rec.709
    /// luma (0 to 1) is from the mean of its four neighbours. Grain raises it by its amplitude, whatever its pattern.
    /// </summary>
    internal static double FineDetailOf(DecodedImage image)
    {
        int width = image.Width, height = image.Height;
        if (width < 3 || height < 3) return 0;

        float[] luma = PostPixels.Luma(image);
        double sum = 0;
        for (int y = 1; y < height - 1; y++)
        {
            int row = y * width;
            for (int x = 1; x < width - 1; x++)
            {
                int n = row + x;
                sum += Math.Abs(luma[n] - 0.25 * (luma[n - 1] + luma[n + 1] + luma[n - width] + luma[n + width]));
            }
        }

        return sum / ((double)(width - 2) * (height - 2));
    }

    // The top-left part of an 8-bit image, as ColorMetrics.Compare takes the overlap of two.
    private static DecodedImage TopLeft(DecodedImage image, int width, int height)
    {
        if (image.Width == width && image.Height == height) return image;

        var pixels = new byte[width * height * 3];
        for (int y = 0; y < height; y++)
        {
            image.Pixels.AsSpan(y * image.Width * 3, width * 3).CopyTo(pixels.AsSpan(y * width * 3));
        }

        return new DecodedImage(width, height, pixels);
    }
}
