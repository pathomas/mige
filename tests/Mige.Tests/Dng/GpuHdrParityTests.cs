using System.Buffers.Binary;
using DngSharp.Dng.Sdk.Imaging;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Pixels;
using DngSharp.Dng.Sdk.Primitives;
using DngSharp.Dng.Sdk.Render;
using Mige.Codecs.Dng;
using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Dng.Gpu;
using Mige.Core;
using Mige.Tests.Support;
using Xunit.Abstractions;

namespace Mige.Tests.Dng;

/// <summary>
/// A file with an HDR profile gives the same picture on a real device as on the CPU. The roll-off scales by the
/// brightest value of the image, so a difference there would reach every highlight.
/// </summary>
public class GpuHdrParityTests(ITestOutputHelper output)
{
    private const int W = 96, H = 64;

    // As GpuParityTests.
    private const int Max8 = 2, Max16 = 16;

    /// <summary>
    /// Ramps over the image, up to 4 times white. They are squared, so that much of the picture is below the knee,
    /// where the roll-off does not flatten differences.
    /// </summary>
    private static PreparedNegative Synthetic()
    {
        var samples = new ushort[W * H * 3];
        for (int y = 0; y < H; y++)
        for (int x = 0; x < W; x++)
        {
            int i = (y * W + x) * 3;
            samples[i] = (ushort)(65535.0 * x * x / ((W - 1) * (W - 1)));
            samples[i + 1] = (ushort)(65535.0 * y * y / ((H - 1) * (H - 1)));
            samples[i + 2] = (ushort)(2000 + 1500 * (x * y % 7));
        }

        return DngDevelop.Prepare(new MemoryStream(SyntheticDng.LinearRaw(W, H, samples, hdrStops: 2)));
    }

    /// <summary>A table whose shifts and scales differ from entry to entry.</summary>
    private static HueSatMap Table(int hue, int sat, int val)
    {
        var data = new float[hue * sat * val * 3];
        for (int v = 0, e = 0; v < val; v++)
        for (int h = 0; h < hue; h++)
        for (int s = 0; s < sat; s++, e += 3)
        {
            data[e] = 20 * MathF.Sin(h * 1.3f + v);
            data[e + 1] = 1 + 0.4f * MathF.Cos(s * 0.9f + h);
            data[e + 2] = 1 + 0.25f * MathF.Sin(v * 1.7f + s);
        }

        return new HueSatMap(hue, sat, val, data);
    }

    /// <summary>A ProfileGainTableMap2 with gains of 1 to 3, by place and brightness.</summary>
    private static GainTableMap GainMap()
    {
        byte[] tag = new byte[80 + 4 * 4];
        void Int(int at, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(tag.AsSpan(at), v);
        void Real(int at, double v) => BinaryPrimitives.WriteDoubleLittleEndian(tag.AsSpan(at), v);
        void Single(int at, params float[] values)
        {
            for (int i = 0; i < values.Length; i++) BinaryPrimitives.WriteSingleLittleEndian(tag.AsSpan(at + 4 * i), values[i]);
        }

        Int(0, 1); // points down and across
        Int(4, 2);
        Real(8, 1); // their spacing
        Real(16, 1);
        Int(40, 2); // points of each table
        Single(44, 0.3f, 0.6f, 0.1f, 0, 0); // weights of R, G, B, minimum and maximum
        Int(64, 3); // the gains are floats
        Single(68, 1, 1, 4); // gamma, least and greatest gain
        Single(80, 1, 2, 1.5f, 3);
        return GainTableMap.Parse(tag, version2: true, bigEndian: false)!;
    }

    private static RgbTable Constant(string name, double r, double g, double b)
    {
        ushort[] colour = [.. new[] { r, g, b }.Select(v => (ushort)Math.Round(v * 65535))];
        ushort[] samples = [.. Enumerable.Range(0, 17 * 17 * 17).SelectMany(_ => colour)];
        return new RgbTable(name, 17, RgbTablePixelType.UInt16, RgbTableGamma.Linear, RgbTablePrimaries.ProPhoto, RgbTableGamut.Clip, samples, []);
    }

    private static SemanticMask Mask(string name, Func<int, int, float> value)
    {
        var image = new SimpleImage(new DngRect(0, 0, H, W), 1, PixelType.Float32);
        var samples = image.Buffer.AsTypedSpan<float>();
        for (int y = 0; y < H; y++)
        for (int x = 0; x < W; x++)
            samples[(int)(image.Buffer.OffsetBytes(y, x, 0) / sizeof(float))] = value(x, y);
        return new SemanticMask { Name = name, Image = image };
    }

    private static PreparedNegative With(PreparedNegative n, string feature)
    {
        var profile = n.Profile!.CopyForEdit();
        IReadOnlyList<SemanticMask>? masks = null;
        switch (feature)
        {
            case "none": break;
            case "curve": profile.ToneCurve = [(0, 0), (0.3, 0.45), (0.7, 0.85), (1, 1)]; break;
            // The list is that of the negative, which is made anew for each test.
            case "hue-sat-map": profile.Illuminants[0].HueSatMap = Table(6, 4, 3); break;
            case "look": profile.LookTable = Table(12, 5, 4); break;
            case "gain-map": profile.SetGainMap(GainTableSource.Ifd0, GainMap()); break;
            case "rgb-weighted" or "rgb-sequential":
                profile.RgbTables = MaskedRgbTables.Create(
                    feature == "rgb-weighted" ? RgbTableComposite.WeightedSum : RgbTableComposite.Sequential,
                    [Constant("", 0.2, 0.4, 0.6), Constant("sky", 0.9, 0.1, 0.1), Constant("person", 0.1, 0.8, 0.2)]);
                masks = [Mask("sky", (x, _) => x / (W - 1f)), Mask("person", (_, y) => y / (H - 1f))];
                break;
            default: throw new ArgumentOutOfRangeException(nameof(feature), feature, null);
        }

        return PreparedNegatives.WithProfile(n, profile, semanticMasks: masks);
    }

    // At 3.5 more stops the values pass 16 times white.
    [GpuTheory]
    [InlineData("none", 0)]
    [InlineData("curve", 0)]
    [InlineData("hue-sat-map", 0)]
    [InlineData("look", 0)]
    [InlineData("gain-map", 0)]
    [InlineData("rgb-weighted", 0)]
    [InlineData("rgb-sequential", 0)]
    [InlineData("none", 3.5)]
    [InlineData("curve", 3.5)]
    [InlineData("hue-sat-map", 3.5)]
    [InlineData("look", 3.5)]
    [InlineData("gain-map", 3.5)]
    [InlineData("rgb-weighted", 3.5)]
    [InlineData("rgb-sequential", 3.5)]
    public void Synthetic_file_equals_cpu(string feature, double exposure)
    {
        var options = new DngDecodeOptions(Exposure: exposure);
        var n = With(Synthetic(), feature);

        var onCpu = Compare(feature, n, options);

        if (feature == "none") return;
        // Without an effect of the feature the comparison would prove nothing.
        var without = DngDevelop.Render(Synthetic(), DevelopSettings.Empty, options, null, _ => { });
        double changed = ImageDiff.Compare(onCpu, without).FractionOver2;
        Assert.True(changed > 0.1, $"{feature} changes only {changed:P1} of the samples");
    }

    // No golden sample renders with an HDR profile, so the profile it has is made one.
    [GpuTheory]
    [InlineData("04_PGTM2_per_profile")]
    [InlineData("14_hdr_sdr_profiles")]
    [InlineData("16_synthetic_rgbtables_background")]
    [InlineData("22_synthetic_rgbtables_halfmask")]
    public void Golden_sample_with_its_profile_made_hdr_equals_cpu(string name)
    {
        using var file = File.OpenRead(GoldenData.SamplePath(name));
        var n = DngDevelop.Prepare(file);
        var profile = n.Profile!.CopyForEdit();
        profile.DynamicRange = ProfileDynamicRange.HighDynamicRange;

        Compare(name, PreparedNegatives.WithProfile(n, profile), new DngDecodeOptions(Exposure: 2));
    }

    /// <summary>Compares the pictures at both depths and in a space with its own curve, and gives the 8-bit one of the CPU.</summary>
    private DecodedImage Compare(string name, PreparedNegative n, DngDecodeOptions options)
    {
        using var gpu = new GpuDngRenderBackend();
        Assert.True(gpu.IsAvailable, "GPU backend reports no device");
        var plan = DngDevelop.Plan(n, DevelopSettings.Empty, options);
        Assert.True(DngRenderer.IsHdrOutput(plan.Negative, plan.Settings), "not an HDR render");
        // A declined or failed render would compare the CPU with itself.
        Assert.True(gpu.CanRender(plan.Negative, plan.Settings), "GPU backend declines the file");

        float peak = Peak(DngRenderer.RenderLinear(plan.Negative, plan.Settings)), gpuPeak = Peak(gpu.RenderLinear(plan.Negative, plan.Settings));
        output.WriteLine($"{name}, exposure {options.Exposure}: peak {peak} on the CPU, {gpuPeak} on the GPU");
        Assert.True(peak > 1.2, $"peak {peak}: nothing is rolled off");

        DecodedImage Render(IRenderBackend? backend, int bitDepth, RgbColorSpace space) => DngDevelop.Render(
            n, DevelopSettings.Empty, options, backend,
            note => { if (note.Contains(DngDevelop.GpuFallbackMarker)) Assert.Fail(note); }, bitDepth, space);
        foreach (var (bitDepth, space, limit) in new[]
        {
            (8, RgbColorSpace.Srgb, Max8), (16, RgbColorSpace.Srgb, Max16), (8, RgbColorSpace.AdobeRgb, Max8), (16, RgbColorSpace.ProPhotoRgb, Max16),
        })
        {
            var stats = ImageDiff.Compare(Render(gpu, bitDepth, space), Render(null, bitDepth, space));
            output.WriteLine($"  {bitDepth} bits, {space}: max {stats.Max}, P99 {stats.P99}, mean {stats.Mean:0.0000}");
            Assert.True(stats.Max <= limit, $"{name} at {bitDepth} bits in {space}: GPU vs CPU max {stats.Max}, mean {stats.Mean:0.000}");
        }

        return Render(null, 8, RgbColorSpace.Srgb);
    }

    private static float Peak(SimpleImage image)
    {
        float peak = 0;
        foreach (float v in image.Buffer.AsTypedSpan<float>()) peak = Math.Max(peak, v);
        return peak;
    }
}
