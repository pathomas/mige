using System.Text;
using Mige.Codecs.Dng.Develop.Detail;
using Mige.Codecs.Dng.Develop.Post;
using Mige.Core;

namespace Mige.Codecs.Dng.Develop.Effects;

/// <summary>
/// Camera Raw's film grain: luma noise, strongest in the midtones. The noise depends only on the file's name
/// and the pixel's position, so a file gets the same grain on every run and backend. Not yet fitted to
/// Camera Raw.
/// </summary>
public sealed class GrainStep : IPostRenderStep
{
    // The smallest blur, in pixels, of the noise.
    private const double MinSigma = 0.3;

    private readonly uint _seed;
    private readonly double _amount, _roughness, _sigmaAt6000, _strength, _roughRatio, _midtonePower;

    private GrainStep(double amount, double size, double roughness, uint seed, DevelopTuning tuning)
    {
        (_amount, _roughness, _seed) = (amount, roughness, seed);
        _sigmaAt6000 = tuning["Effects.GrainSizeBase"] + tuning["Effects.GrainSizeGain"] * size;
        _strength = tuning["Effects.GrainStrength"];
        _roughRatio = tuning["Effects.GrainRoughRatio"];
        _midtonePower = tuning["Effects.GrainMidtonePower"];
    }

    /// <summary>The settings that only shape the grain; the step applies them.</summary>
    public static IReadOnlyList<string> ModifierNames { get; } = ["GrainSize", "GrainFrequency"];

    public string Name => "grain";

    /// <summary>
    /// The step for <paramref name="s"/>, or null when there is nothing to do: <c>GrainAmount</c> is absent or
    /// 0; or, with a note, it is not a number.
    /// </summary>
    /// <param name="sourceName">The file's name, without folders, which seeds the noise; null when unknown.</param>
    /// <param name="notes">
    /// Receives a message for a value that was clamped or replaced by its default, or why there is no step.
    /// </param>
    public static GrainStep? TryCreate(DevelopSettings s, DevelopTuning tuning, string? sourceName, List<string> notes)
    {
        if (!PostPixels.TryReadSlider(s, "GrainAmount", 0, 100, out double amount, notes))
        {
            if (s.GetString("GrainAmount") is { } text)
            {
                notes.Add($"grain not applied: GrainAmount '{text}' is not a number");
            }

            return null;
        }

        if (amount == 0) return null;

        double size = PostPixels.ReadModifier(s, "grain", "GrainSize", 25, 0, 100, notes);
        double roughness = PostPixels.ReadModifier(s, "grain", "GrainFrequency", 50, 0, 100, notes);
        return new GrainStep(amount / 100, size / 100, roughness / 100, Seed(sourceName), tuning);
    }

    /// <summary>
    /// FNV-1a (32 bit) over the UTF-8 of the lower-case name; 0 without a name. Not
    /// <see cref="string.GetHashCode()"/>, which differs between processes.
    /// </summary>
    public static uint Seed(string? sourceName)
    {
        if (string.IsNullOrEmpty(sourceName)) return 0;
        uint hash = 2166136261;
        foreach (byte b in Encoding.UTF8.GetBytes(sourceName.ToLowerInvariant())) hash = unchecked((hash ^ b) * 16777619);
        return hash;
    }

    public DecodedImage Apply(DecodedImage image, Action<string> note)
    {
        int width = image.Width, height = image.Height;
        float[] luma = PostPixels.Luma(image);
        float[] grain = Field(width, height);

        // delta stays here, so it is lent; every element is written before it is read.
        var delta = PlaneScratch.Rent(luma.Length);
        double strength = _strength * _amount, power = _midtonePower;
        // Pow(x, 1) is x exactly, and the default power is 1.
        bool unit = power == 1;
        Parallel.For(0, height, row =>
        {
            for (int n = row * width, end = n + width; n < end; n++)
            {
                double y = Math.Clamp(luma[n], 0f, 1f), midtone = 4 * y * (1 - y);
                delta[n] = (float)(strength * grain[n] * (unit ? midtone : Math.Pow(midtone, power)));
            }
        });
        var result = PostPixels.WithLuma(image, delta);
        PlaneScratch.Return(delta);
        return result;
    }

    // The grain of an image of this size, with a standard deviation of 1.
    private float[] Field(int width, int height)
    {
        // noise stays here, so it is lent; every element is written before it is read.
        var noise = PlaneScratch.Rent(width * height);
        ulong start = (ulong)_seed << 32;
        Parallel.For(0, height, row =>
        {
            for (int n = row * width, end = n + width; n < end; n++) noise[n] = Normal(start + (ulong)n);
        });

        double sigma = Math.Max(MinSigma, _sigmaAt6000 * Math.Max(width, height) / PostPixels.NominalLongEdge);
        float[] grain = GaussianBlur.Apply(noise, width, height, sigma);
        float[] fine = GaussianBlur.Apply(noise, width, height, sigma * _roughRatio);
        PlaneScratch.Return(noise);

        // Summed by row and then in order, so that the result does not depend on the threads.
        var sums = new double[height];
        var squares = new double[height];
        Parallel.For(0, height, row =>
        {
            for (int n = row * width, end = n + width; n < end; n++)
            {
                double value = (1 - _roughness) * grain[n] + _roughness * fine[n];
                grain[n] = (float)value;
                sums[row] += value;
                squares[row] += value * value;
            }
        });

        double mean = sums.Sum() / grain.Length;
        double deviation = Math.Sqrt(Math.Max(0, squares.Sum() / grain.Length - mean * mean));
        if (deviation > 0)
        {
            Parallel.For(0, height, row =>
            {
                for (int n = row * width, end = n + width; n < end; n++) grain[n] = (float)(grain[n] / deviation);
            });
        }

        return grain;
    }

    // A standard normal value by Box-Muller, from the two halves of SplitMix64 of the counter.
    private static float Normal(ulong counter)
    {
        ulong z = unchecked(counter + 0x9E3779B97F4A7C15UL);
        z = unchecked((z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL);
        z = unchecked((z ^ (z >> 27)) * 0x94D049BB133111EBUL);
        z ^= z >> 31;
        // Each half mapped to (0, 1].
        double u1 = ((z >> 32) + 1) / 4294967296.0, u2 = ((z & uint.MaxValue) + 1) / 4294967296.0;
        return (float)(Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2));
    }
}
