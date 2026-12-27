using Mige.Codecs.Dng;
using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Dng.Develop.Detail;
using Mige.Codecs.Dng.Develop.Post;
using Mige.Core;

namespace Mige.Tests.Develop.Post;

/// <summary>The sample types, and the helpers that work on 8 or 16 bits through them.</summary>
public sealed class SamplesTests
{
    [Fact]
    public void Every_16_bit_code_survives_unit_and_back()
    {
        Assert.Equal(65535, Sample16.Max);
        for (int code = 0; code <= 65535; code++)
        {
            ushort sample = Sample16.FromCode(code);
            Assert.Equal(code, sample);
            Assert.Equal(code, Sample16.ToCode(sample));
            Assert.Equal(sample, Sample16.FromUnit(Sample16.ToUnit(sample)));
            Assert.Equal(sample, Sample16.FromUnit(Sample16.ToUnitDouble(sample)));
        }

        Assert.Equal((0f, 1f), (Sample16.ToUnit(0), Sample16.ToUnit(65535)));
        Assert.Equal((0d, 1d), (Sample16.ToUnitDouble(0), Sample16.ToUnitDouble(65535)));
    }

    [Fact]
    public void Sample16_clamps_and_rounds_half_away_from_zero()
    {
        foreach (float v in Units(65535).Select(v => (float)v).Concat(FloatEdges(65535)))
        {
            ushort expected = float.IsNaN(v) ? (ushort)0
                : (ushort)Math.Round(Math.Clamp(v, 0f, 1f) * 65535.0, MidpointRounding.AwayFromZero);
            if (expected != Sample16.FromUnit(v)) Assert.Fail($"float {v:R}: {Sample16.FromUnit(v)}, not {expected}");
        }

        foreach (double v in Units(65535).Concat(DoubleEdges(65535)))
        {
            ushort expected = double.IsNaN(v) ? (ushort)0
                : (ushort)Math.Round(Math.Clamp(v, 0, 1) * 65535, MidpointRounding.AwayFromZero);
            if (expected != Sample16.FromUnit(v)) Assert.Fail($"double {v:R}: {Sample16.FromUnit(v)}, not {expected}");
        }
    }

    [Fact]
    public void Sample8_matches_the_old_expressions()
    {
        Assert.Equal(255, Sample8.Max);
        for (int code = 0; code <= 255; code++)
        {
            byte sample = Sample8.FromCode(code);
            Assert.Equal(code, sample);
            Assert.Equal(code, Sample8.ToCode(sample));
            Assert.Equal(BitConverter.SingleToInt32Bits(sample / 255f), BitConverter.SingleToInt32Bits(Sample8.ToUnit(sample)));
            Assert.Equal(BitConverter.DoubleToInt64Bits(sample / 255.0), BitConverter.DoubleToInt64Bits(Sample8.ToUnitDouble(sample)));
        }

        foreach (float v in Units(255).Select(v => (float)v).Concat(FloatEdges(255)))
        {
            if (OldToByte(v) != Sample8.FromUnit(v)) Assert.Fail($"float {v:R}: {Sample8.FromUnit(v)}, was {OldToByte(v)}");
        }

        foreach (double v in Units(255).Concat(DoubleEdges(255)))
        {
            if (OldToByte(v) != Sample8.FromUnit(v)) Assert.Fail($"double {v:R}: {Sample8.FromUnit(v)}, was {OldToByte(v)}");
        }
    }

    [Fact]
    public void FromGamma_and_WithLuma_match_the_old_8_bit_expressions()
    {
        float[] units = [.. FloatEdges(255)];
        Array.Resize(ref units, units.Length / 3 * 3);
        Assert.Equal(units.Select(OldToByte), PostPixels.FromGamma(units, units.Length / 3, 1, 8).Pixels);

        // Every byte moved to just below, onto and just above the boundary over every byte.
        var pixels = new List<byte>();
        var delta = new List<float>();
        for (int code = 0; code <= 255; code++)
        {
            for (int k = 0; k < 255; k++)
            {
                float d = (k + 0.5f) / 255f - code / 255f;
                foreach (float near in new[] { MathF.BitDecrement(d), d, MathF.BitIncrement(d) })
                {
                    pixels.AddRange([(byte)code, (byte)(code + 85), (byte)(code + 170)]);
                    delta.Add(near);
                }
            }
        }

        byte[] source = [.. pixels];
        var expected = new byte[source.Length];
        for (int i = 0; i < source.Length; i++)
        {
            float d = delta[i / 3];
            expected[i] = OldToByte(source[i] / 255f + d);
        }

        var image = new DecodedImage(256 * 3, 255, source);
        Assert.True(expected.AsSpan().SequenceEqual(PostPixels.WithLuma(image, [.. delta]).Pixels));
    }

    [Fact]
    public void Join_matches_the_old_8_bit_expression()
    {
        // Grey: R, G and B are the luma itself, so the boundaries are hit in every channel. Then with chroma,
        // whose luma is set to take one of the channels to a boundary.
        var y = new List<float>(FloatEdges(255).Where(float.IsFinite));
        var cb = new List<float>(new float[y.Count]);
        var cr = new List<float>(new float[y.Count]);
        var random = new Random(4);
        for (int i = 0; i < 60_000; i++)
        {
            float u = random.NextSingle() - 0.5f, v = random.NextSingle() - 0.5f;
            double target = (random.Next(256) + 0.5) / 255;
            float l = (float)(target - (i % 3 == 0 ? 1.402 * v : i % 3 == 1 ? -0.344136 * u - 0.714136 * v : 1.772 * u));
            y.AddRange([MathF.BitDecrement(l), l, MathF.BitIncrement(l)]);
            cb.AddRange([u, u, u]);
            cr.AddRange([v, v, v]);
        }

        var expected = new byte[y.Count * 3];
        for (int n = 0; n < y.Count; n++)
        {
            double l = y[n], u = cb[n], v = cr[n];
            expected[3 * n] = OldToByte(l + 1.402 * v);
            expected[3 * n + 1] = OldToByte(l - 0.344136 * u - 0.714136 * v);
            expected[3 * n + 2] = OldToByte(l + 1.772 * u);
        }

        byte[] joined = Luma.Join(y.Count, 1, y.ToArray(), cb.ToArray(), cr.ToArray(), 8).Pixels;
        Assert.True(expected.AsSpan().SequenceEqual(joined));
    }

    [Fact]
    public void Gamma_round_trip_and_zero_luma_change_are_exact_at_16_bits()
    {
        var image = TestImages.AllCodes16();
        ushort[] before = [.. image.Pixels16];

        var back = PostPixels.FromGamma(PostPixels.ToGamma(image), image.Width, image.Height, 16);
        var same = PostPixels.WithLuma(image, new float[image.Width * image.Height]);

        Assert.Equal((256, 256, 16), (back.Width, back.Height, back.BitDepth));
        Assert.Equal((256, 256, 16), (same.Width, same.Height, same.BitDepth));
        Assert.True(before.AsSpan().SequenceEqual(back.Pixels16));
        Assert.True(before.AsSpan().SequenceEqual(same.Pixels16));
        Assert.True(before.AsSpan().SequenceEqual(image.Pixels16));
        Assert.NotSame(image.Pixels16, same.Pixels16);
    }

    [Fact]
    public void Luma_split_and_join_is_within_1_code_at_16_bits()
    {
        var image = TestImages.AllCodes16();
        var (y, cb, cr) = Luma.Split(image);

        // Both overloads: the arrays, and the public one that takes spans.
        foreach (var joined in new[]
        {
            Luma.Join(image.Width, image.Height, y, cb, cr, 16),
            Luma.Join(image.Width, image.Height, y.AsSpan(), cb.AsSpan(), cr.AsSpan(), 16),
        })
        {
            Assert.Equal((256, 256, 16), (joined.Width, joined.Height, joined.BitDepth));
            Assert.InRange(joined.Pixels16.Zip(image.Pixels16, (a, b) => Math.Abs(a - b)).Max(), 0, 1);
        }
    }

    // The planes against the formulas in double: a pass through 8 bits would be off by up to 0.002.
    [Fact]
    public void Planes_of_a_16_bit_image_hold_its_precision()
    {
        var image = TestImages.AllCodes16();
        ushort[] p = image.Pixels16;
        float[] rgb = PostPixels.ToGamma(image), luma = PostPixels.Luma(image), yOnly = Luma.Y(image);
        var (y, cb, cr) = Luma.Split(image);

        double worst = 0;
        for (int n = 0; n < luma.Length; n++)
        {
            double r = p[3 * n] / 65535.0, g = p[3 * n + 1] / 65535.0, b = p[3 * n + 2] / 65535.0;
            double y601 = 0.299 * r + 0.587 * g + 0.114 * b;
            worst = new[]
            {
                worst, Math.Abs(rgb[3 * n] - r), Math.Abs(rgb[3 * n + 1] - g), Math.Abs(rgb[3 * n + 2] - b),
                Math.Abs(luma[n] - (0.2126 * r + 0.7152 * g + 0.0722 * b)), Math.Abs(y[n] - y601), Math.Abs(yOnly[n] - y601),
                Math.Abs(cb[n] - (-0.168736 * r - 0.331264 * g + 0.5 * b)),
                Math.Abs(cr[n] - (0.5 * r - 0.418688 * g - 0.081312 * b)),
            }.Max();
        }

        Assert.InRange(worst, 0, 3e-7);
        // The fused luma has the bits of the one by way of the float RGB plane.
        Assert.True(luma.AsSpan().SequenceEqual(PostPixels.Luma(rgb, image.Width, image.Height)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(10)]
    [InlineData(12)]
    public void Only_8_and_16_bits_can_be_written(int bitDepth)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => PostPixels.FromGamma(new float[3], 1, 1, bitDepth));
        Assert.Throws<ArgumentOutOfRangeException>(() => Luma.Join(1, 1, new float[1], new float[1], new float[1], bitDepth));
    }

    [Fact]
    public void A_step_that_changes_the_depth_is_rejected()
    {
        var narrow = new FakeStep("narrow", i => new DecodedImage(i.Width, i.Height, new byte[i.Width * i.Height * 3]));
        var widen = new FakeStep("widen", i => new DecodedImage(i.Width, i.Height, new ushort[i.Width * i.Height * 3]));
        var keep = new FakeStep("keep", i => i);
        DecodedImage image8 = new(2, 1, new byte[6]), image16 = new(2, 1, new ushort[6]);

        var narrowed = Assert.Throws<InvalidOperationException>(
            () => DngDevelop.ApplyPostSteps(image16, [keep, narrow, keep], _ => { }));
        var widened = Assert.Throws<InvalidOperationException>(
            () => DngDevelop.ApplyPostSteps(image8, [widen], _ => { }));

        Assert.Equal("The post-render step 'narrow' changed the image from 16 to 8 bits per sample.", narrowed.Message);
        Assert.Equal("The post-render step 'widen' changed the image from 8 to 16 bits per sample.", widened.Message);
        Assert.Same(image16, DngDevelop.ApplyPostSteps(image16, [keep], _ => { }));
        Assert.Equal(8, DngDevelop.ApplyPostSteps(image8, [narrow, keep], _ => { }).BitDepth);
    }

    private sealed class FakeStep(string name, Func<DecodedImage, DecodedImage> apply) : IPostRenderStep
    {
        public string Name => name;

        public DecodedImage Apply(DecodedImage image, Action<string> note) => apply(image);
    }

    // Verbatim copies of PostPixels.ToByte and Luma.ToByte as they were for 8 bits only.
    private static byte OldToByte(float v)
    {
        float clamped = v < 0f ? 0f : v > 1f ? 1f : v;
        return (byte)(int)(clamped * 255.0 + 0.5);
    }

    private static byte OldToByte(double value) =>
        (byte)Math.Clamp(Math.Round(value * 255, MidpointRounding.AwayFromZero), 0, 255);

    // An even sweep over -0.25..1.25, finer than the codes.
    private static IEnumerable<double> Units(int max)
    {
        int steps = max * 12 + 7;
        for (int i = 0; i <= steps; i++) yield return -0.25 + 1.5 * i / steps;
    }

    // NaN, the ends, and the floats around each half-way point between two codes (and beyond the last).
    private static IEnumerable<float> FloatEdges(int max)
    {
        foreach (float v in new[] { float.NaN, float.NegativeInfinity, float.PositiveInfinity, float.MinValue,
            float.MaxValue, float.Epsilon, -float.Epsilon, -0f, 0f, 1f, MathF.BitDecrement(1f), MathF.BitIncrement(1f) })
        {
            yield return v;
        }

        for (int k = -1; k <= max; k++)
        {
            float v = (float)((k + 0.5) / max);
            for (int i = 0; i < 3; i++) v = MathF.BitDecrement(v);
            for (int i = 0; i < 7; i++, v = MathF.BitIncrement(v)) yield return v;
        }
    }

    private static IEnumerable<double> DoubleEdges(int max)
    {
        foreach (double v in new[] { double.NaN, double.NegativeInfinity, double.PositiveInfinity, double.MinValue,
            double.MaxValue, double.Epsilon, -double.Epsilon, -0d, 0d, 1d, Math.BitDecrement(1d), Math.BitIncrement(1d) })
        {
            yield return v;
        }

        for (int k = -1; k <= max; k++)
        {
            double v = (k + 0.5) / max;
            for (int i = 0; i < 3; i++) v = Math.BitDecrement(v);
            for (int i = 0; i < 7; i++, v = Math.BitIncrement(v)) yield return v;
        }
    }
}
