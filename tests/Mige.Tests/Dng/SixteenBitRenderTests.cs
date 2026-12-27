using System.Collections.Concurrent;
using DngSharp.Dng.Sdk.Imaging;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Metadata;
using DngSharp.Dng.Sdk.Pixels;
using DngSharp.Dng.Sdk.Primitives;
using DngSharp.Dng.Sdk.Render;
using Mige.Codecs.Dng;
using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Dng.Develop.Detail;
using Mige.Codecs.Dng.Develop.Effects;
using Mige.Codecs.Dng.Develop.Local;
using Mige.Core;
using Mige.Tests.Develop.Post;
using Mige.Tests.Support;
using Xunit.Abstractions;

namespace Mige.Tests.Dng;

/// <summary>DNG renders at 16 bits, on small synthetic negatives.</summary>
public class SixteenBitRenderTests(ITestOutputHelper output)
{
    private const string CpuNote = "16-bit output renders on the CPU, for every file in this run; GPU rendering is 8-bit only";

    private static PreparedNegative Negative(
        int width, int height, Func<int, int, int, float> value, uint orientation = 1, SimpleImage? mask = null, uint planes = 3)
    {
        var bounds = new DngRect(0, 0, height, width);
        return new()
        {
            Stage3 = Image(bounds, planes, value),
            Shared = new DngShared(),
            UncroppedBounds = bounds,
            Orientation = orientation,
            Mask = mask,
        };
    }

    private static SimpleImage Image(DngRect bounds, uint planes, Func<int, int, int, float> value)
    {
        var image = new SimpleImage(bounds, planes, PixelType.Float32);
        var samples = image.Buffer.AsTypedSpan<float>();
        for (int y = 0; y < bounds.H; y++)
        for (int x = 0; x < bounds.W; x++)
        for (int p = 0; p < planes; p++)
        {
            samples[(int)(image.Buffer.OffsetBytes(y, x, (uint)p) / sizeof(float))] = value(x, y, p);
        }

        return image;
    }

    /// <summary>A grey ramp from black to white along each row.</summary>
    private static PreparedNegative Ramp(int width, int height) => Negative(width, height, (x, _, _) => x / (width - 1f));

    /// <summary>Colour noise, some of it above the camera white.</summary>
    private static PreparedNegative Noise(SimpleImage? mask = null)
    {
        var random = new Random(7);
        return Negative(96, 64, (_, _, _) => 1.1f * random.NextSingle() * random.NextSingle(), mask: mask);
    }

    private static DecodedImage Render(PreparedNegative n, int bitDepth, DngDecodeOptions? options = null, DevelopSettings? settings = null) =>
        DngDevelop.Render(n, settings ?? DevelopSettings.Empty, options ?? DngDecodeOptions.Default, null, _ => { }, bitDepth);

    private static int Distinct(DecodedImage image) => image.Pixels16.Distinct().Count();

    /// <summary>Compares <paramref name="deep"/> reduced to 8 bits with <paramref name="shallow"/>.</summary>
    private void AssertReducesTo(DecodedImage shallow, DecodedImage deep, double maxShare)
    {
        Assert.Equal((8, 16), (shallow.BitDepth, deep.BitDepth));
        Assert.Equal((shallow.Width, shallow.Height), (deep.Width, deep.Height));
        deep.Validate();
        // An 8-bit render widened to 16 bits would hold only multiples of 257, and match.
        Assert.Contains(deep.Pixels16, v => v % 257 != 0);
        int max = 0, differing = 0;
        for (int i = 0; i < shallow.Pixels.Length; i++)
        {
            int difference = Math.Abs((int)Math.Round(deep.Pixels16[i] / 257.0) - shallow.Pixels[i]);
            max = Math.Max(max, difference);
            if (difference != 0) differing++;
        }

        double share = differing / (double)shallow.Pixels.Length;
        output.WriteLine($"max {max}, {share:P2} differ");
        Assert.True(shallow.Pixels.Distinct().Count() > 50, "the image must have something to compare");
        Assert.True(max <= 1, $"max {max}");
        Assert.True(share <= maxShare, $"{share:P2} differ");
    }

    [Fact]
    public void A_smooth_ramp_keeps_more_than_256_levels()
    {
        var image = Render(Ramp(4096, 1), 16);

        output.WriteLine($"{Distinct(image)} levels");
        Assert.True(Distinct(image) > 1000, $"{Distinct(image)} levels");
        for (int i = 3; i < image.Pixels16.Length; i++)
        {
            Assert.True(image.Pixels16[i] >= image.Pixels16[i - 3], $"sample {i} decreases");
        }
    }

    [Theory]
    [InlineData(false, 0.01)]
    [InlineData(true, 1)] // the 8-bit render rounds before and after the mask
    public void Reduced_to_8_bits_it_matches_the_8_bit_render(bool masked, double maxShare)
    {
        var random = new Random(3);
        var n = Noise(masked ? Image(new DngRect(0, 0, 64, 96), 1, (_, _, _) => random.NextSingle()) : null);

        AssertReducesTo(Render(n, 8), Render(n, 16), maxShare);
        if (masked) Assert.NotEqual(Render(Noise(), 16).Pixels16, Render(n, 16).Pixels16);
    }

    // Every option that acts before the pixels are quantised, on a file with a colour matrix.
    [Theory]
    [InlineData(1.0, false, false, false)]
    [InlineData(-1.0, false, false, false)]
    [InlineData(-1.0, true, false, false)]
    [InlineData(-1.0, false, true, false)]
    [InlineData(-1.0, true, true, false)]
    [InlineData(0.0, false, false, true)]
    [InlineData(-1.0, true, false, true)]
    public void Render_options_act_as_in_the_8_bit_render(double exposure, bool recover, bool linear, bool hdr)
    {
        var n = Prepared(hdr);
        var options = new DngDecodeOptions(Exposure: exposure, RecoverHighlights: recover, LinearNegativeExposure: linear);

        AssertReducesTo(Render(n, 8, options), Render(n, 16, options), 0.01);
    }

    [Theory]
    [InlineData("Exposure2012", "-1.5", false)] // the split exposure: a Stage 3 gain and a native remainder
    [InlineData("Exposure2012", "-1.5", true)]
    [InlineData("Temperature", "4000", false)] // white-balance gains
    [InlineData("Contrast2012", "60", false)] // a profile override
    [InlineData("Saturation", "50", false)]
    public void Develop_settings_act_as_in_the_8_bit_render(string name, string value, bool hdr)
    {
        var n = Prepared(hdr);
        var options = new DngDecodeOptions(Overrides: new Dictionary<string, string> { [name] = value }, LookDirectories: []);
        List<string> notes8 = [], notes16 = [];

        var shallow = DngDevelop.Render(n, DevelopSettings.Empty, options, null, notes8.Add);
        var deep = DngDevelop.Render(n, DevelopSettings.Empty, options, null, notes16.Add, 16);

        AssertReducesTo(shallow, deep, 0.01);
        Assert.Equal(notes8, notes16);
        Assert.NotEqual(Render(n, 16).Pixels16, deep.Pixels16); // the setting did something
    }

    /// <summary>A synthetic file as the decoder prepares it, optionally with its profile made an HDR (overrange) one.</summary>
    private static PreparedNegative Prepared(bool hdr)
    {
        var n = DngDevelop.Prepare(new MemoryStream(File()));
        Assert.NotNull(n.Profile);
        if (!hdr) return n;
        var profile = n.Profile.CopyForEdit();
        profile.DynamicRange = ProfileDynamicRange.HighDynamicRange;
        n = PreparedNegatives.WithProfile(n, profile);
        Assert.True(DngRenderer.IsHdrOutput(n, new RenderSettings()));
        return n;
    }

    private static byte[] File(ushort orientation = 1)
    {
        var random = new Random(11);
        return SyntheticDng.LinearRaw(48, 32, [.. Enumerable.Range(0, 48 * 32 * 3).Select(_ => (ushort)random.Next(65536))], orientation);
    }

    [Fact]
    public void All_eight_orientations_match_the_8_bit_layout()
    {
        const int w = 5, h = 3;
        // Each pixel's number as an 8-bit image, and 16-bit samples that differ in both bytes and in every channel.
        byte[] numbers = [.. Enumerable.Range(0, w * h).SelectMany(i => new[] { (byte)i, (byte)i, (byte)i })];
        static ushort Sample(int pixel, int channel) => (ushort)(0x0102 + pixel * 0x1003 + channel * 0x0511);
        ushort[] samples = [.. Enumerable.Range(0, w * h * 3).Select(i => Sample(i / 3, i % 3))];
        Assert.Equal(samples.Length, samples.Distinct().Count());

        for (uint tiff = 1; tiff <= 8; tiff++)
        {
            var orientation = DngOrientation.FromTiff(tiff);
            var (expected, width, height) = OrientedImage.Rotate(numbers, w, h, 3, orientation);
            var turned = DngDevelop.Rotate16(samples, w, h, orientation);
            Assert.Equal((width, height), (turned.Width, turned.Height));
            Assert.Equal(expected.Select((pixel, i) => Sample(pixel, i % 3)), turned.Pixels);

            // And in the whole render, with levels far enough apart to tell the pixels from one another.
            var n = Negative(w, h, (x, y, p) => (y * w + x + p) / 20f, tiff);
            DecodedImage shallow = Render(n, 8), deep = Render(n, 16);
            Assert.Equal((width, height), (shallow.Width, shallow.Height));
            Assert.Equal((width, height), (deep.Width, deep.Height));
            for (int i = 0; i < shallow.Pixels.Length; i++) Assert.InRange(deep.Pixels16[i] / 257.0 - shallow.Pixels[i], -1, 1);
        }
    }

    /// <summary>Stands for a GPU that must not be touched: asking it anything would open the device.</summary>
    private sealed class UntouchableBackend : IRenderBackend
    {
        public int Calls;
        public string Name => "Fake";
        public bool CanRender(PreparedNegative n, RenderSettings s) => throw Touched();
        public byte[] RenderRgb8(PreparedNegative n, RenderSettings s) => throw Touched();

        private InvalidOperationException Touched()
        {
            Interlocked.Increment(ref Calls);
            return new("the backend was used");
        }
    }

    private static DecodedImage Decode(DngImageDecoder decoder, string name, int bitDepth, ushort orientation = 1) =>
        decoder.Decode(new MemoryStream(File(orientation)), new DecodeContext(Path.Combine(Path.GetTempPath(), "no-such-folder", name), bitDepth));

    [Fact]
    public void A_16_bit_render_never_calls_the_backend_and_notes_it_once()
    {
        var backend = new UntouchableBackend();
        var notes = new List<string>();
        var decoder = new DngImageDecoder(backend, notes.Add);

        var first = Decode(decoder, "a.dng", 16);
        var second = Decode(decoder, "b.dng", 16);

        Assert.Equal(0, backend.Calls);
        Assert.Equal("Dng decoder: a.dng: " + CpuNote, Assert.Single(notes));
        Assert.Equal((16, 16), (first.BitDepth, second.BitDepth));
        Assert.Equal(Decode(new DngImageDecoder(), "a.dng", 16).Pixels16, first.Pixels16);
    }

    [Fact]
    public async Task Two_workers_get_one_note()
    {
        var notes = new ConcurrentQueue<string>();
        using var noting = new ManualResetEventSlim();
        using var otherIsDone = new ManualResetEventSlim();
        var timeout = TimeSpan.FromSeconds(30);
        // The first note is held back while the other worker decodes.
        var decoder = new DngImageDecoder(new UntouchableBackend(), note =>
        {
            notes.Enqueue(note);
            if (noting.IsSet) return;
            noting.Set();
            otherIsDone.Wait(timeout);
        });

        var worker = Task.Run(() => Decode(decoder, "a.dng", 16));
        try
        {
            Assert.True(noting.Wait(timeout), "no note");
            Decode(decoder, "b.dng", 16);
        }
        finally
        {
            otherIsDone.Set();
        }

        await worker;
        Assert.Equal("Dng decoder: a.dng: " + CpuNote, Assert.Single(notes));
    }

    [Fact]
    public void A_16_bit_render_without_a_backend_notes_nothing()
    {
        var notes = new List<string>();
        Assert.Equal(16, Decode(new DngImageDecoder(null, notes.Add), "a.dng", 16).BitDepth);
        Assert.Empty(notes);
    }

    [Fact]
    public void An_unreadable_file_does_not_use_up_the_note()
    {
        var notes = new List<string>();
        var decoder = new DngImageDecoder(new UntouchableBackend(), notes.Add);
        Assert.Throws<MigeConversionException>(() => decoder.Decode(new MemoryStream([(byte)'I', (byte)'I', 42, 0]), new DecodeContext("bad.dng", 16)));
        Assert.Empty(notes);

        Decode(decoder, "a.dng", 16);
        Assert.Equal("Dng decoder: a.dng: " + CpuNote, Assert.Single(notes));
    }

    private sealed class CountingBackend : IRenderBackend
    {
        public int Renders;
        public string Name => "Fake";
        public bool CanRender(PreparedNegative n, RenderSettings s) => true;

        public byte[] RenderRgb8(PreparedNegative n, RenderSettings s)
        {
            Renders++;
            return DngRenderer.RenderRgb8(n, s);
        }
    }

    [Fact]
    public void The_default_render_is_still_8_bit()
    {
        var notes = new List<string>();
        var backend = new CountingBackend();
        var decoder = new DngImageDecoder(backend, notes.Add);
        byte[] expected = Render(Prepared(false), 8).Pixels;

        Assert.Equal(expected, DngDevelop.Render(Prepared(false), DevelopSettings.Empty, DngDecodeOptions.Default, null, notes.Add).Pixels);
        Assert.Equal(expected, decoder.Decode(new MemoryStream(File())).Pixels);
        Assert.Equal(expected, decoder.Decode(new MemoryStream(File()), new DecodeContext("a.dng")).Pixels);
        Assert.Equal(2, backend.Renders);
        Assert.Empty(notes);
    }

    [Fact]
    public void The_decoder_turns_a_16_bit_image_upright()
    {
        var decoder = new DngImageDecoder();
        var upright = Decode(decoder, "a.dng", 16, orientation: 6);
        Assert.Equal((32, 48), (upright.Width, upright.Height));
        AssertReducesTo(Decode(decoder, "a.dng", 8, orientation: 6), upright, 0.01);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(12)]
    public void Other_bit_depths_are_refused(int bitDepth)
    {
        Assert.Throws<ArgumentOutOfRangeException>("bitDepth", () => Render(Ramp(4, 1), bitDepth));
    }

    [Fact]
    public void A_failed_render_is_the_same_conversion_error_at_both_depths()
    {
        var n = Negative(4, 4, (_, _, _) => 0.5f, planes: 2); // no render takes two planes
        var shallow = Assert.Throws<MigeConversionException>(() => Render(n, 8));
        var deep = Assert.Throws<MigeConversionException>(() => Render(n, 16));
        output.WriteLine(deep.Message);
        Assert.Equal(shallow.Message, deep.Message);
    }

    [Fact]
    public void A_develop_chain_keeps_more_than_256_levels()
    {
        var settings = TestImages.Settings("""
            crs:ProcessVersion="15.4" crs:Clarity2012="+40" crs:Dehaze="+30" crs:Sharpness="60"
            crs:PostCropVignetteAmount="-40" crs:PostCropVignetteStyle="1"
            crs:HasCrop="True" crs:CropTop="0.1" crs:CropLeft="0.1" crs:CropBottom="0.9" crs:CropRight="0.9" crs:CropAngle="2"
            """);
        var options = new DngDecodeOptions(ApplyXmpDevelop: true, LookDirectories: []);
        var n = Ramp(512, 128);
        var plan = DngDevelop.Plan(n, settings, options);
        Assert.Equal([typeof(CropStep), typeof(DehazeStep), typeof(LocalContrastStep), typeof(SharpenStep), typeof(VignetteStep)],
            plan.PostSteps.Select(s => s.GetType()));

        var image = Render(n, 16, options, settings);

        output.WriteLine($"{Distinct(image)} levels");
        Assert.Equal(16, image.BitDepth);
        Assert.True(Distinct(image) > 1000, $"{Distinct(image)} levels");

        // The filters make new levels from an 8-bit render too, so the count alone does not show what they were given.
        DecodedImage Chain(DecodedImage rendered) => DngDevelop.ApplyPostSteps(rendered, plan.PostSteps, _ => { });
        Assert.Equal(Chain(new(512, 128, DngRenderer.RenderRgb16(plan.Negative, plan.Settings))).Pixels16, image.Pixels16);
        var widened = TestImages.Widen(new(512, 128, DngRenderer.RenderRgb8(plan.Negative, plan.Settings)));
        Assert.NotEqual(Chain(widened).Pixels16, image.Pixels16);
    }
}
