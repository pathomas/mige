using Mige.Codecs.Dng.Develop.Detail;
using Mige.Codecs.Dng.Develop.Post;
using Mige.Core;

namespace Mige.Codecs.Dng.Develop.Local;

/// <summary>
/// Camera Raw's Dehaze by He et al.'s dark channel prior. The airlight is taken from the pixels with the
/// brightest dark channel; a positive amount divides it out with a transmission that the guided filter
/// refines against the luma, a negative one blends the image towards it. Not yet fitted to Camera Raw.
/// </summary>
public sealed class DehazeStep : IPostRenderStep
{
    private const string Label = "dehaze";

    // The share of the pixels, by brightest dark channel, that the airlight is the mean of.
    private const double AirlightFraction = 0.001;

    // No channel of the airlight is below this, so that dividing by it is safe.
    private const float MinAirlight = 0.05f;

    // Bins of the histogram that finds the airlight's pixels without sorting the whole plane.
    private const int Bins = 1 << 16;

    // Columns handed to one worker of the vertical minimum, so that it reads memory row by row.
    private const int Strip = 64;

    private readonly double _amount, _patch, _omega, _refineRadius, _hazeStrength;
    private readonly float _minTransmission, _epsilon;

    private DehazeStep(double amount, DevelopTuning tuning)
    {
        _amount = amount;
        _patch = tuning["Local.DehazePatch"];
        _omega = tuning["Local.DehazeOmega"];
        _minTransmission = (float)tuning["Local.DehazeMinTransmission"];
        _refineRadius = tuning["Local.DehazeRefineRadius"];
        _epsilon = (float)tuning["Local.DehazeEpsilon"];
        _hazeStrength = tuning["Local.DehazeHazeStrength"];
    }

    public string Name => Label;

    /// <summary>The step for <paramref name="s"/>, or null when <c>Dehaze</c> is absent or 0.</summary>
    /// <param name="notes">Receives a message for a value that was clamped or is not a number.</param>
    public static DehazeStep? TryCreate(DevelopSettings s, DevelopTuning tuning, List<string> notes)
    {
        double dehaze = PostPixels.ReadModifier(s, Label, "Dehaze", 0, -100, 100, notes);
        return dehaze == 0 ? null : new DehazeStep(dehaze / 100, tuning);
    }

    public DecodedImage Apply(DecodedImage image, Action<string> note)
    {
        float[] rgb = PostPixels.ToGamma(image);
        int width = image.Width, height = image.Height;
        // The tuning value is the patch's width, so half of it is the radius.
        int radius = PostPixels.ScaledRadius(_patch / 2, width, height);
        var airlight = EstimateAirlight(rgb, DarkChannel(rgb, width, height, radius, (1, 1, 1)), width, height);

        if (_amount > 0) Remove(rgb, airlight, width, height, radius);
        else Add(rgb, airlight);

        return PostPixels.FromGamma(rgb, width, height);
    }

    /// <summary>
    /// The haze's colour: the mean of <paramref name="rgb"/> over the 0.1% of pixels (at least one) whose
    /// <paramref name="dark"/> value is highest, the earlier pixel first among equals. No channel is below 0.05.
    /// </summary>
    /// <param name="rgb">Interleaved RGB in 0..1.</param>
    /// <param name="dark">The dark channel, one value per pixel in 0..1.</param>
    public static (float R, float G, float B) EstimateAirlight(float[] rgb, float[] dark, int width, int height)
    {
        Plane.CheckLength(dark.Length, width, height, nameof(dark));
        Plane.CheckLength(rgb.Length, width * 3, height, nameof(rgb));
        ArgumentOutOfRangeException.ThrowIfZero(dark.Length, nameof(dark));

        int count = Math.Max(1, (int)(dark.Length * AirlightFraction));
        static int Bin(float value) => (int)(Math.Clamp(value, 0f, 1f) * (Bins - 1));

        var histogram = new int[Bins];
        foreach (float value in dark) histogram[Bin(value)]++;

        // The bin that holds the last pixel taken, and how many of its pixels are taken.
        int last = Bins - 1, wanted = count;
        while (histogram[last] < wanted) wanted -= histogram[last--];

        double r = 0, g = 0, b = 0;
        void Take(int n)
        {
            r += rgb[3 * n];
            g += rgb[3 * n + 1];
            b += rgb[3 * n + 2];
        }

        var candidates = new int[histogram[last]];
        float low = float.MaxValue, high = float.MinValue;
        for (int n = 0, i = 0; n < dark.Length; n++)
        {
            int bin = Bin(dark[n]);
            if (bin > last) Take(n);
            if (bin != last) continue;
            candidates[i++] = n;
            low = Math.Min(low, dark[n]);
            high = Math.Max(high, dark[n]);
        }

        // Equal values are already in index order, which spares a sort of what may be a whole flat sky.
        if (low != high)
        {
            Array.Sort(candidates, (x, y) => dark[y] != dark[x] ? dark[y].CompareTo(dark[x]) : x.CompareTo(y));
        }

        for (int i = 0; i < wanted; i++) Take(candidates[i]);

        float Channel(double sum) => Math.Max(MinAirlight, (float)(sum / count));
        return (Channel(r), Channel(g), Channel(b));
    }

    // Each value replaced by the least in the square of side 2·radius+1 around it, clipped to the image.
    internal static float[] PatchMinimum(float[] plane, int width, int height, int radius)
    {
        Plane.CheckLength(plane.Length, width, height, nameof(plane));
        var rows = new float[plane.Length];
        var result = new float[plane.Length];
        Parallel.For(0, height, y => SlidingMinimum(plane, rows, y * width, width, 1, 1, radius));
        Parallel.For(0, (width + Strip - 1) / Strip, strip =>
        {
            int x = strip * Strip;
            SlidingMinimum(rows, result, x, height, width, Math.Min(Strip, width - x), radius);
        });
        return result;
    }

    // Van Herk / Gil-Werman over `lanes` neighbouring lines at once: element i of lane l is at
    // start + i·step + l. The line is padded with infinity, so every window is whole; it then spans at most two
    // blocks of its own size, and its minimum is that of the first block's tail and the second's head.
    private static void SlidingMinimum(float[] source, float[] destination, int start, int length, int step,
        int lanes, int radius)
    {
        int window = 2 * radius + 1, padded = length + 2 * radius;
        var head = new float[padded * lanes];
        var tail = new float[padded * lanes];

        float Value(int i, int lane) =>
            (uint)(i - radius) < (uint)length ? source[start + (i - radius) * step + lane] : float.PositiveInfinity;

        for (int i = 0; i < padded; i++)
        {
            for (int lane = 0, k = i * lanes; lane < lanes; lane++, k++)
            {
                float v = Value(i, lane);
                head[k] = i % window == 0 || head[k - lanes] > v ? v : head[k - lanes];
            }
        }

        for (int i = padded - 1; i >= 0; i--)
        {
            bool blockEnd = i % window == window - 1 || i == padded - 1;
            for (int lane = 0, k = i * lanes; lane < lanes; lane++, k++)
            {
                float v = Value(i, lane);
                tail[k] = blockEnd || tail[k + lanes] > v ? v : tail[k + lanes];
            }
        }

        for (int i = 0; i < length; i++)
        {
            for (int lane = 0, k = i * lanes; lane < lanes; lane++, k++)
            {
                destination[start + i * step + lane] = Math.Min(tail[k], head[k + (window - 1) * lanes]);
            }
        }
    }

    // The patch minimum of each pixel's least channel, each channel first divided by its share of scale.
    private static float[] DarkChannel(float[] rgb, int width, int height, int radius, (float R, float G, float B) scale)
    {
        var least = new float[width * height];
        float r = 1 / scale.R, g = 1 / scale.G, b = 1 / scale.B;
        Parallel.For(0, height, row =>
        {
            for (int n = row * width, end = n + width; n < end; n++)
            {
                least[n] = Math.Min(rgb[3 * n] * r, Math.Min(rgb[3 * n + 1] * g, rgb[3 * n + 2] * b));
            }
        });
        return PatchMinimum(least, width, height, radius);
    }

    // Takes the haze out: J = (I - A) / t + A.
    private void Remove(float[] rgb, (float R, float G, float B) airlight, int width, int height, int radius)
    {
        float[] transmission = DarkChannel(rgb, width, height, radius, airlight);
        float omega = (float)(_omega * _amount);
        Parallel.For(0, height, row =>
        {
            for (int n = row * width, end = n + width; n < end; n++) transmission[n] = 1 - omega * transmission[n];
        });
        transmission = GuidedFilter.Apply(PostPixels.Luma(rgb, width, height), transmission, width, height,
            PostPixels.ScaledRadius(_refineRadius, width, height), _epsilon);

        var (r, g, b) = airlight;
        float floor = _minTransmission;
        Parallel.For(0, height, row =>
        {
            for (int n = row * width, end = n + width; n < end; n++)
            {
                float t = Math.Clamp(transmission[n], floor, 1f);
                rgb[3 * n] = (rgb[3 * n] - r) / t + r;
                rgb[3 * n + 1] = (rgb[3 * n + 1] - g) / t + g;
                rgb[3 * n + 2] = (rgb[3 * n + 2] - b) / t + b;
            }
        });
    }

    // Puts haze in: J = I + k (A - I).
    private void Add(float[] rgb, (float R, float G, float B) airlight)
    {
        var (r, g, b) = airlight;
        float share = (float)(_hazeStrength * -_amount);
        Parallel.For(0, rgb.Length / 3, n =>
        {
            rgb[3 * n] += share * (r - rgb[3 * n]);
            rgb[3 * n + 1] += share * (g - rgb[3 * n + 1]);
            rgb[3 * n + 2] += share * (b - rgb[3 * n + 2]);
        });
    }
}
