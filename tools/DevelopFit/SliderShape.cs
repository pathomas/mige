using System.Globalization;
using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Dng.Develop.Post;
using Mige.Core;

namespace Mige.DevelopFit;

/// <summary>One export-kit case measured against its Camera Raw export.</summary>
/// <param name="Name">The file name without its extension.</param>
/// <param name="Case">The name of its <see cref="ExportKitCase"/>.</param>
/// <param name="Measure">
/// What the two distances are: <see cref="SliderShape.Change"/>, <see cref="SliderShape.FineDetail"/> or
/// <see cref="SliderShape.MeanDeltaE"/>.
/// </param>
/// <param name="With">How far Mige's render with the case's settings is from what Camera Raw did.</param>
/// <param name="Without">The same for Mige's render with the case's settings left out (<see cref="ExportKitCase.Neutral"/>).</param>
/// <param name="Problem">Why the two were not compared, or null.</param>
/// <param name="Factors">For a fine detail case, the two factors behind the distances, as text; else null.</param>
internal sealed record ShapeResult(string Name, string Case, string Measure, double With, double Without, string? Problem,
    string? Factors = null)
{
    /// <summary>True when the render with the case's settings is the closer one.</summary>
    public bool Passed => Problem is null && With < Without;

    public override string ToString() => Problem is not null
        ? $"{Name}: {Problem}"
        : string.Create(CultureInfo.InvariantCulture,
            $"{Name}: {Measure} {With:0.#####} with the case's settings, {Without:0.#####} without ({(Passed ? "closer" : "not closer")}{(Factors is null ? "" : "; " + Factors)})");
}

/// <summary>
/// The check of an export-kit folder once Camera Raw's JPEGs are in it: a slider that Mige shapes as Camera Raw does
/// changes Mige's render as it changes Camera Raw's. No threshold: it pins the direction of the effect and that it
/// is of the right order.
/// <para>
/// What is compared is the change, not the picture. Mige's render of a file differs from Camera Raw's before any
/// slider moves (on a real file by more than a slider adds), so a render with the slider can be further from the
/// export than one without it although the slider is right. Each case is therefore set beside the <c>base</c> export
/// of the same file: what the slider did in Camera Raw (case export against base export) and what it did in Mige
/// (render with the case's settings against render without them). A crop angle is the exception: it moves every
/// pixel and changes the size of the output, so the pictures are compared. The export must have the size of
/// Mige's turned crop, which pins the model; the straight crop, which has another size, is compared by its middle.
/// </para>
/// </summary>
internal static class SliderShape
{
    /// <summary>
    /// The measure of a colour or tone case: the mean absolute difference, in 8-bit codes over pixels and channels,
    /// between Mige's change and Camera Raw's. Without the slider Mige's change is nothing, so that distance is the
    /// mean size of Camera Raw's change.
    /// </summary>
    public const string Change = "change difference";

    /// <summary>
    /// The measure of a grain, Texture or sharpening case: the distance between the logarithms of the two factors by
    /// which <see cref="FineDetailOf"/> grew, Mige's and Camera Raw's. Grain needs it because Camera Raw's pattern is
    /// not Mige's; the others because a detail slider shows in the amount of fine detail and hardly in a mean.
    /// </summary>
    public const string FineDetail = "fine detail change";

    /// <summary>The measure of a crop angle case: the mean ΔE2000 between render and export.</summary>
    public const string MeanDeltaE = "MeanDeltaE";

    /// <summary>
    /// A result for every DNG in <paramref name="folder"/> that is a case of the kit with settings
    /// (<see cref="ExportKitCases.Of"/>; not a base case) and has its JPEG, ordinal by name. Renders on the CPU, at
    /// full size, twice per case. An export must have the render's size: within one pixel per axis, or two for a
    /// case with a crop angle; the overlap is compared. A case other than a crop angle needs the <c>base</c> export of
    /// its file beside it.
    /// </summary>
    /// <param name="tuning">The coefficients to render with; the defaults when null.</param>
    /// <param name="only">When given, only the cases whose file name contains it.</param>
    public static IReadOnlyList<ShapeResult> Check(string folder, DevelopTuning? tuning = null, string? only = null)
    {
        var renderer = new CaseRenderer(gpu: null, TextWriter.Null);
        var results = new List<ShapeResult>();
        foreach (var item in ReferenceSet.Scan(folder))
        {
            if (item.JpegPath is not { } jpeg || ExportKitCases.Of(item.Name) is not { Settings.Count: > 0 } kitCase) continue;
            if (only is not null && !item.Name.Contains(only, StringComparison.OrdinalIgnoreCase)) continue;

            try
            {
                results.Add(Measure(renderer, item, jpeg, kitCase, tuning ?? DevelopTuning.Defaults));
            }
            catch (Exception ex) when (Runner.IsCaseFailure(ex))
            {
                results.Add(new ShapeResult(item.Name, kitCase.Name, MeasureOf(kitCase), double.NaN, double.NaN, ex.Message));
            }
        }

        return results;
    }

    private static ShapeResult Measure(CaseRenderer renderer, ReferenceCase item, string jpeg, ExportKitCase kitCase,
        DevelopTuning tuning)
    {
        string measure = MeasureOf(kitCase);
        ShapeResult Problem(string text) => new(item.Name, kitCase.Name, measure, double.NaN, double.NaN, text);

        var options = new DngDecodeOptions(ApplyXmpDevelop: true, Tuning: tuning);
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
        int tolerance = measure == MeanDeltaE ? 2 : 1;
        if (!SameSize(with, reference, tolerance))
        {
            return Problem($"size {reference.Width}x{reference.Height}, where Mige renders {with.Width}x{with.Height}");
        }

        // The case's settings at their defaults: Mige's render of the base, which has the same image data.
        var without = renderer.Render(item, negative, settings.With(kitCase.Neutral), options);
        int width = Math.Min(with.Width, reference.Width), height = Math.Min(with.Height, reference.Height);

        if (measure == MeanDeltaE)
        {
            // The straight crop has the same centre and another size: the middles of the two are compared.
            int middleWidth = Math.Min(without.Width, reference.Width), middleHeight = Math.Min(without.Height, reference.Height);
            return new ShapeResult(item.Name, kitCase.Name, measure,
                ColorMetrics.Compare(TopLeft(with, width, height), TopLeft(reference, width, height)).MeanDeltaE,
                ColorMetrics.Compare(Middle(without, middleWidth, middleHeight), Middle(reference, middleWidth, middleHeight)).MeanDeltaE,
                Problem: null);
        }

        string baseName = item.Name[..^kitCase.Name.Length] + ExportKitCases.BaseName;
        string baseJpeg = Path.Combine(Path.GetDirectoryName(jpeg)!, baseName + Path.GetExtension(jpeg));
        if (!File.Exists(baseJpeg)) return Problem($"no export of the base beside it ({Path.GetFileName(baseJpeg)}), which the change is measured from");

        var baseReference = ColorMetrics.LoadJpeg(baseJpeg, out string baseColorSpace);
        if (baseColorSpace != "sRGB") return Problem($"the export of the base is in {baseColorSpace}, not sRGB");
        if (!SameSize(with, baseReference, tolerance))
        {
            return Problem($"the export of the base has size {baseReference.Width}x{baseReference.Height}, where Mige renders {with.Width}x{with.Height}");
        }

        width = Math.Min(width, baseReference.Width);
        height = Math.Min(height, baseReference.Height);
        reference = TopLeft(reference, width, height);
        baseReference = TopLeft(baseReference, width, height);
        with = TopLeft(with, width, height);
        without = TopLeft(without, width, height);

        if (measure == Change)
        {
            var (ours, theirs) = ChangeDifference(with, without, reference, baseReference);
            return new ShapeResult(item.Name, kitCase.Name, measure, ours, theirs, Problem: null);
        }

        double mige = FineDetailOf(with) / FineDetailOf(without);
        double cameraRaw = FineDetailOf(reference) / FineDetailOf(baseReference);
        if (!(mige > 0 && cameraRaw > 0) || double.IsInfinity(mige) || double.IsInfinity(cameraRaw))
        {
            return Problem("no fine detail to measure the change of");
        }

        // The same factors where the base export is flat and where it has edges, weakest first: what an edge mask
        // or a floor gate changes, which the factor over the whole picture hides.
        float[] guide = PostPixels.Luma(baseReference);
        double[] m1 = FineDetailByEdge(with, guide), m0 = FineDetailByEdge(without, guide);
        double[] c1 = FineDetailByEdge(reference, guide), c0 = FineDetailByEdge(baseReference, guide);
        string Classes(double[] a, double[] b) => string.Join(" ", a.Select((v, i) =>
            b[i] > 0 ? (v / b[i]).ToString("0.00", CultureInfo.InvariantCulture) : "-"));

        return new ShapeResult(item.Name, kitCase.Name, measure,
            Math.Abs(Math.Log(mige) - Math.Log(cameraRaw)), Math.Abs(Math.Log(cameraRaw)), Problem: null,
            string.Create(CultureInfo.InvariantCulture,
                $"Camera Raw x{cameraRaw:0.###}, Mige x{mige:0.###}; flat to edge: Camera Raw {Classes(c1, c0)}, Mige {Classes(m1, m0)}"));
    }

    private static string MeasureOf(ExportKitCase kitCase) =>
        kitCase.Settings.ContainsKey("CropAngle") ? MeanDeltaE
        : kitCase.Settings.Keys.Any(name => name is "GrainAmount" or "Texture" or "Sharpness" or "SharpenEdgeMasking") ? FineDetail
        : Change;

    private static bool SameSize(DecodedImage a, DecodedImage b, int tolerance) =>
        Math.Abs(a.Width - b.Width) <= tolerance && Math.Abs(a.Height - b.Height) <= tolerance;

    /// <summary>
    /// For four 8-bit images of one size: the mean absolute difference between Mige's change
    /// (<paramref name="with"/> - <paramref name="without"/>) and Camera Raw's
    /// (<paramref name="reference"/> - <paramref name="baseReference"/>), and the mean absolute size of Camera Raw's
    /// change, both in codes over pixels and channels.
    /// </summary>
    internal static (double Difference, double Size) ChangeDifference(
        DecodedImage with, DecodedImage without, DecodedImage reference, DecodedImage baseReference)
    {
        byte[] a = with.Pixels, b = without.Pixels, c = reference.Pixels, d = baseReference.Pixels;
        long difference = 0, size = 0;
        for (int i = 0; i < a.Length; i++)
        {
            int theirs = c[i] - d[i];
            difference += Math.Abs(a[i] - b[i] - theirs);
            size += Math.Abs(theirs);
        }

        return a.Length == 0 ? (0, 0) : ((double)difference / a.Length, (double)size / a.Length);
    }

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

    /// <summary>
    /// <see cref="FineDetailOf"/> of four parts of an image, by how steep <paramref name="guide"/> (a luma plane of
    /// the same size) is at the pixel: the sum of its two central differences below 0.01, 0.03, 0.08 and above.
    /// </summary>
    internal static double[] FineDetailByEdge(DecodedImage image, float[] guide)
    {
        int width = image.Width, height = image.Height;
        float[] luma = PostPixels.Luma(image);
        var sum = new double[4];
        var count = new long[4];
        for (int y = 1; y < height - 1; y++)
        {
            for (int x = 1, n = y * width + 1; x < width - 1; x++, n++)
            {
                double steep = Math.Abs(guide[n + 1] - guide[n - 1]) + Math.Abs(guide[n + width] - guide[n - width]);
                int k = steep < 0.01 ? 0 : steep < 0.03 ? 1 : steep < 0.08 ? 2 : 3;
                sum[k] += Math.Abs(luma[n] - 0.25 * (luma[n - 1] + luma[n + 1] + luma[n - width] + luma[n + width]));
                count[k]++;
            }
        }

        return [.. sum.Select((s, k) => count[k] > 0 ? s / count[k] : 0)];
    }

    // The top-left part of an 8-bit image, as ColorMetrics.Compare takes the overlap of two.
    private static DecodedImage TopLeft(DecodedImage image, int width, int height) => Part(image, 0, 0, width, height);

    // The part of an 8-bit image about its centre.
    private static DecodedImage Middle(DecodedImage image, int width, int height) =>
        Part(image, (image.Width - width) / 2, (image.Height - height) / 2, width, height);

    private static DecodedImage Part(DecodedImage image, int x0, int y0, int width, int height)
    {
        if (image.Width == width && image.Height == height) return image;

        var pixels = new byte[width * height * 3];
        for (int y = 0; y < height; y++)
        {
            image.Pixels.AsSpan(((y0 + y) * image.Width + x0) * 3, width * 3).CopyTo(pixels.AsSpan(y * width * 3));
        }

        return new DecodedImage(width, height, pixels);
    }
}
