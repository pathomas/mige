using System.Runtime.InteropServices;
using DngSharp.Dng.Sdk.Imaging;
using DngSharp.Dng.Sdk.Pipeline;
using DngSharp.Dng.Sdk.Primitives;
using DngSharp.Dng.Sdk.Render;
using DngSharp.Dng.Sdk.Pixels;
using Mige.Core;

namespace Mige.DevelopFit;

/// <summary>
/// Downscaled negatives and references, so that fitting can render a file many times quickly.
/// Both sides drop the rows and columns left over at the upright bottom and right.
/// </summary>
public static class ProxyNegative
{
    // The share of hard blocks allowed. A block is what one proxy pixel covers, factor x factor mask
    // samples, and is hard when its samples differ by more than HardStep on the mask's 0..1 scale.
    private const double MaxHardBlocks = 0.05;
    private const float HardStep = 0.5f;

    /// <summary>
    /// Why <paramref name="n"/> should not be proxied at <paramref name="factor"/>, or null. A negative
    /// with a reason must be rendered at full size. The reasons: a Stage 3 image that is not Float32 or a
    /// mask that is not 8-bit, 16-bit or Float32 (dngSharp produces neither), and RGB tables using a
    /// semantic mask in which more than 5% of the factor x factor blocks are hard: their samples differ by
    /// more than 0.5 on the mask's 0..1 scale. A proxy averages the pixels and the mask before the tables
    /// are applied, which differs from averaging the result where the mask jumps.
    /// <para>This is an early filter, not a guarantee of accuracy: null does not say how close the proxy
    /// render is. It does say that <see cref="Downscale"/> will not throw.</para>
    /// </summary>
    public static string? Unsupported(PreparedNegative n, int factor)
    {
        ArgumentNullException.ThrowIfNull(n);
        ArgumentOutOfRangeException.ThrowIfLessThan(factor, 1);
        if (factor == 1) return null;
        if (n.Stage3.PixelType != PixelType.Float32)
            return $"a proxy needs a Float32 Stage 3 image, not {n.Stage3.PixelType}";

        var masks = n.SemanticMasks.Select(m => m.Image);
        if (n.Mask is { } transparency) masks = masks.Append(transparency);
        if (masks.FirstOrDefault(m => m.PixelType is not (PixelType.Float32 or PixelType.UInt8 or PixelType.UInt16)) is { } odd)
            return $"a proxy cannot average a {odd.PixelType} mask";

        if (n.Profile?.RgbTables is not { } tables) return null;
        foreach (SemanticMask mask in n.SemanticMasks)
        {
            if (tables.Tables.Any(t => t.SemanticName == mask.Name) && HardBlockShare(mask.Image, factor) > MaxHardBlocks)
                return $"RGB tables use the semantic mask '{mask.Name}', which has hard edges at factor {factor}";
        }

        return null;
    }

    private static double HardBlockShare(SimpleImage mask, int factor)
    {
        SimpleImage samples = BoxAverage(mask, 1, 0, 0, PixelType.Float32);    // 0..1
        ReadOnlySpan<float> values = samples.Buffer.AsTypedSpan<float>();
        int width = (int)samples.Bounds.W, height = (int)samples.Bounds.H;
        long blocks = 0, hard = 0;
        for (int top = 0; top + factor <= height; top += factor)
        for (int left = 0; left + factor <= width; left += factor)
        {
            float min = float.MaxValue, max = float.MinValue;
            for (int row = top; row < top + factor; row++)
            for (int col = left; col < left + factor; col++)
            {
                float v = values[row * width + col];    // one plane, so row-major
                min = Math.Min(min, v);
                max = Math.Max(max, v);
            }

            blocks++;
            if (max - min > HardStep) hard++;
        }

        return blocks == 0 ? 0 : (double)hard / blocks;
    }

    /// <summary>
    /// The negative box-averaged by <paramref name="factor"/>: the Stage 3 image at origin (0, 0), the
    /// transparency mask with it as UInt16, and the frame that gain maps and semantic masks are positioned over
    /// (<see cref="PreparedNegative.UncroppedBounds"/>, the crop offsets, the Stage 3 origin and the
    /// semantic masks) scaled to match. The left-over rows and columns are dropped from the sensor edges
    /// that <see cref="PreparedNegative.Orientation"/> turns into the upright bottom and right, so that
    /// the proxy shows the same scene as <see cref="DownscaleReference"/> of the upright reference.
    /// Returns <paramref name="n"/> itself for a factor of 1. It does not throw where
    /// <see cref="Unsupported"/> gives null for the same factor.
    /// </summary>
    /// <exception cref="NotSupportedException">A pixel type that <see cref="Unsupported"/> reports.</exception>
    public static PreparedNegative Downscale(PreparedNegative n, int factor)
    {
        ArgumentNullException.ThrowIfNull(n);
        ArgumentOutOfRangeException.ThrowIfLessThan(factor, 1);
        if (factor == 1) return n;
        SimpleImage source = n.Stage3;
        if (source.PixelType != PixelType.Float32)
            throw new NotSupportedException($"A proxy needs a Float32 Stage 3 image, not {source.PixelType}.");

        int sourceWidth = (int)source.Bounds.W, sourceHeight = (int)source.Bounds.H;
        // TIFF orientations 3, 4, 6 and 7 show the sensor's top at the upright bottom or right;
        // 2, 3, 7 and 8 do the same with its left.
        int trimTop = n.Orientation is 3 or 4 or 6 or 7 ? sourceHeight % factor : 0;
        int trimLeft = n.Orientation is 2 or 3 or 7 or 8 ? sourceWidth % factor : 0;
        SimpleImage stage3 = BoxAverage(source, factor, trimTop, trimLeft, PixelType.Float32);

        // The renderer composites a mask only when it is the size of Stage 3; any other stays as it is.
        SimpleImage? mask = n.Mask;
        if (mask is not null && mask.Bounds.W == source.Bounds.W && mask.Bounds.H == source.Bounds.H)
        {
            mask = BoxAverage(mask, factor, trimTop, trimLeft, PixelType.UInt16);
        }

        // The renderer puts a Stage 3 pixel at (bounds + crop offset + origin - frame origin) in the frame.
        // As dngSharp's PreviewSubsample does, floor that difference once: a proxy then lies inside its
        // scaled frame whenever the full image lies inside the full one. The proxy's bounds are at 0.
        DngRect frame = n.UncroppedBounds;
        int frameTop = FloorDiv(frame.T, factor), frameLeft = FloorDiv(frame.L, factor);
        var scaledFrame = new DngRect(
            frameTop,
            frameLeft,
            frameTop + ((int)frame.H + factor - 1) / factor,
            frameLeft + ((int)frame.W + factor - 1) / factor);
        int x = FloorDiv(source.Bounds.L + n.CropOffsetX + n.Stage3OriginX - frame.L + trimLeft, factor);
        int y = FloorDiv(source.Bounds.T + n.CropOffsetY + n.Stage3OriginY - frame.T + trimTop, factor);
        int originX = FloorDiv(n.Stage3OriginX, factor), originY = FloorDiv(n.Stage3OriginY, factor);

        return new PreparedNegative
        {
            Stage3 = stage3,
            Mask = mask,
            Profile = n.Profile,
            Shared = n.Shared,
            Orientation = n.Orientation,
            MaskWarning = n.MaskWarning,
            OutputReferred = n.OutputReferred,
            UncroppedBounds = scaledFrame,
            CropOffsetX = x + frameLeft - originX,
            CropOffsetY = y + frameTop - originY,
            Stage3OriginX = originX,
            Stage3OriginY = originY,
            SemanticMasks = SemanticMaskResampler.ResizeToStage3(
                n.SemanticMasks, new DngRect(0, 0, (int)scaledFrame.H, (int)scaledFrame.W)),
            SemanticMaskWarning = n.SemanticMaskWarning,
            XmpExposure2012 = n.XmpExposure2012,
            Xmp = n.Xmp,
        };
    }

    // Integer division rounding toward negative infinity (C# division truncates toward zero).
    private static int FloorDiv(int a, int k) => a >= 0 ? a / k : -((-a + k - 1) / k);

    // The box average as an image of type target at (0, 0), starting trimTop rows and trimLeft columns into
    // the source. Integer samples (masks) are scaled to 0..1, as dngSharp reads them. A Float32 target
    // holds the mean; a UInt16 target holds round(mean * 65535), clamped to 0..65535.
    internal static SimpleImage BoxAverage(
        SimpleImage source, int factor, int trimTop, int trimLeft, PixelType target)
    {
        if (target is not (PixelType.Float32 or PixelType.UInt16))
            throw new NotSupportedException($"A proxy cannot hold {target} samples.");
        PixelType type = source.PixelType;
        double white = type switch
        {
            PixelType.Float32 => 1,
            PixelType.UInt8 => byte.MaxValue,
            PixelType.UInt16 => ushort.MaxValue,
            _ => throw new NotSupportedException($"A proxy cannot average {type} samples."),
        };

        int width = (int)source.Bounds.W / factor;
        int height = (int)source.Bounds.H / factor;
        var result = new SimpleImage(new DngRect(0, 0, height, width), source.Planes, target);
        int top = source.Bounds.T + trimTop, left = source.Bounds.L + trimLeft;
        double divisor = white * factor * factor;

        Parallel.For(0, height, row =>
        {
            ReadOnlySpan<byte> from = source.Buffer.AsByteSpan();
            Span<byte> to = result.Buffer.AsByteSpan();
            for (uint plane = 0; plane < source.Planes; plane++)
            for (int col = 0; col < width; col++)
            {
                double sum = 0;
                for (int dy = 0; dy < factor; dy++)
                for (int dx = 0; dx < factor; dx++)
                {
                    int at = (int)source.Buffer.OffsetBytes(top + row * factor + dy, left + col * factor + dx, plane);
                    sum += type switch
                    {
                        PixelType.Float32 => MemoryMarshal.Read<float>(from[at..]),
                        PixelType.UInt16 => MemoryMarshal.Read<ushort>(from[at..]),
                        _ => from[at],
                    };
                }

                int into = (int)result.Buffer.OffsetBytes(row, col, plane);
                double mean = sum / divisor;
                if (target == PixelType.Float32)
                {
                    MemoryMarshal.Write(to[into..], (float)mean);
                }
                else
                {
                    double scaled = Math.Round(mean * ushort.MaxValue, MidpointRounding.AwayFromZero);
                    MemoryMarshal.Write(to[into..], (ushort)Math.Clamp(scaled, 0, ushort.MaxValue));
                }
            }
        });

        return result;
    }

    /// <summary>
    /// The samples of a Float32 <paramref name="stage3"/> as <see cref="Half"/>, in the buffer's planar order, or
    /// null when one is NaN or beyond Half's range (magnitude above 65504), which a Half would not hold.
    /// </summary>
    internal static Half[]? ToHalf(SimpleImage stage3)
    {
        ArgumentNullException.ThrowIfNull(stage3);
        if (stage3.PixelType != PixelType.Float32)
            throw new NotSupportedException($"A proxy holds a Float32 Stage 3 image as Half, not {stage3.PixelType}.");

        ReadOnlySpan<float> samples = stage3.Buffer.AsTypedSpan<float>();
        var result = new Half[samples.Length];
        for (int i = 0; i < samples.Length; i++)
        {
            float value = samples[i];
            // Written so that NaN fails too.
            if (!(Math.Abs(value) <= (float)Half.MaxValue)) return null;
            result[i] = (Half)value;
        }

        return result;
    }

    /// <summary>
    /// Writes <paramref name="samples"/> (from <see cref="ToHalf"/>) into <paramref name="target"/>, a Float32
    /// image of the bounds and planes they were taken from.
    /// </summary>
    internal static void Expand(Half[] samples, SimpleImage target)
    {
        ArgumentNullException.ThrowIfNull(samples);
        ArgumentNullException.ThrowIfNull(target);
        if (target.PixelType != PixelType.Float32)
            throw new ArgumentException($"Expands into a Float32 image, not {target.PixelType}.", nameof(target));
        if (target.Buffer.AsTypedSpan<float>().Length != samples.Length)
            throw new ArgumentException("The image does not have one sample for each Half.", nameof(target));

        const int Chunk = 1 << 16;
        Parallel.For(0, (samples.Length + Chunk - 1) / Chunk, chunk =>
        {
            Span<float> to = target.Buffer.AsTypedSpan<float>();
            int end = Math.Min(samples.Length, (chunk + 1) * Chunk);
            for (int i = chunk * Chunk; i < end; i++) to[i] = (float)samples[i];
        });
    }

    /// <summary>
    /// The reference image box-averaged by <paramref name="factor"/>, rounding half up.
    /// Returns <paramref name="jpeg"/> itself for a factor of 1.
    /// </summary>
    public static DecodedImage DownscaleReference(DecodedImage jpeg, int factor) => DownscaleReference(jpeg, factor, 0, 0);

    /// <summary>
    /// As <see cref="DownscaleReference(DecodedImage, int)"/>, with the first block starting
    /// <paramref name="offsetX"/> pixels from the left and <paramref name="offsetY"/> from the top: a
    /// cropped image is averaged over the same pixels as a proxy of the uncropped one.
    /// </summary>
    public static DecodedImage DownscaleReference(DecodedImage jpeg, int factor, int offsetX, int offsetY)
    {
        ArgumentNullException.ThrowIfNull(jpeg);
        ArgumentOutOfRangeException.ThrowIfLessThan(factor, 1);
        jpeg.Validate();
        ArgumentOutOfRangeException.ThrowIfNegative(offsetX);
        ArgumentOutOfRangeException.ThrowIfNegative(offsetY);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(offsetX, jpeg.Width);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(offsetY, jpeg.Height);
        if (factor == 1 && offsetX == 0 && offsetY == 0) return jpeg;

        int width = (jpeg.Width - offsetX) / factor;
        int height = (jpeg.Height - offsetY) / factor;
        var pixels = new byte[width * height * 3];
        long samples = (long)factor * factor;

        Parallel.For(0, height, row =>
        {
            for (int i = 0; i < width * 3; i++)
            {
                int col = i / 3, channel = i % 3;
                long sum = 0;
                for (int dy = 0; dy < factor; dy++)
                for (int dx = 0; dx < factor; dx++)
                {
                    sum += jpeg.Pixels[((offsetY + row * factor + dy) * jpeg.Width + offsetX + col * factor + dx) * 3 + channel];
                }

                pixels[row * width * 3 + i] = (byte)((2 * sum + samples) / (2 * samples));
            }
        });

        return new DecodedImage(width, height, pixels);
    }
}
