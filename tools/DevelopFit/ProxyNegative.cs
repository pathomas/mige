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
    // Hard edges are measured in blocks of the usual proxy factor: a block is hard when its mask spans
    // more than half of the range. Fixture 23 (mean deltaE 4 at factor 4) is far above the share allowed,
    // smooth masks have none.
    private const int EdgeBlock = 4;
    private const double MaxHardBlocks = 0.05;

    /// <summary>
    /// Why <paramref name="n"/> has no faithful proxy, or null when it has one. A negative with a reason
    /// must be rendered at full size. Two cases: a Stage 3 image that is not Float32 (which dngSharp's
    /// renderer does not produce), and RGB tables masked by a semantic mask with many hard edges. A proxy
    /// averages the pixels and the mask before the tables are applied, which differs from averaging the
    /// result where the mask jumps.
    /// </summary>
    public static string? Unsupported(PreparedNegative n)
    {
        ArgumentNullException.ThrowIfNull(n);
        if (n.Stage3.PixelType != PixelType.Float32)
            return $"a proxy needs a Float32 Stage 3 image, not {n.Stage3.PixelType}";

        if (n.Profile?.RgbTables is not { } tables) return null;
        foreach (SemanticMask mask in n.SemanticMasks)
        {
            if (tables.Tables.Any(t => t.SemanticName == mask.Name) && HardBlocks(mask.Image) > MaxHardBlocks)
                return $"RGB tables use the semantic mask '{mask.Name}', which has hard edges";
        }

        return null;
    }

    // The share of EdgeBlock x EdgeBlock blocks in which the mask spans more than half of its range.
    private static double HardBlocks(SimpleImage mask)
    {
        SimpleImage samples = BoxAverage(mask, 1, 0, 0);    // as Float32, 0..1
        ReadOnlySpan<float> values = samples.Buffer.AsTypedSpan<float>();
        int width = (int)samples.Bounds.W, height = (int)samples.Bounds.H;
        long blocks = 0, hard = 0;
        for (int top = 0; top + EdgeBlock <= height; top += EdgeBlock)
        for (int left = 0; left + EdgeBlock <= width; left += EdgeBlock)
        {
            float min = float.MaxValue, max = float.MinValue;
            for (int row = top; row < top + EdgeBlock; row++)
            for (int col = left; col < left + EdgeBlock; col++)
            {
                float v = values[row * width + col];    // one plane, so row-major
                min = Math.Min(min, v);
                max = Math.Max(max, v);
            }

            blocks++;
            if (max - min > 0.5f) hard++;
        }

        return blocks == 0 ? 0 : (double)hard / blocks;
    }

    /// <summary>
    /// The negative box-averaged by <paramref name="factor"/>: the Stage 3 image at origin (0, 0), the
    /// transparency mask with it, and the frame that gain maps and semantic masks are positioned over
    /// (<see cref="PreparedNegative.UncroppedBounds"/>, the crop offsets, the Stage 3 origin and the
    /// semantic masks) scaled to match. The left-over rows and columns are dropped from the sensor edges
    /// that <see cref="PreparedNegative.Orientation"/> turns into the upright bottom and right, so that
    /// the proxy shows the same scene as <see cref="DownscaleReference"/> of the upright reference.
    /// Returns <paramref name="n"/> itself for a factor of 1. Ask <see cref="Unsupported"/> first
    /// whether the proxy will be faithful.
    /// </summary>
    /// <exception cref="NotSupportedException">Stage 3 is not Float32.</exception>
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
        SimpleImage stage3 = BoxAverage(source, factor, trimTop, trimLeft);

        // The renderer composites a mask only when it is the size of Stage 3; any other stays as it is.
        SimpleImage? mask = n.Mask;
        if (mask is not null && mask.Bounds.W == source.Bounds.W && mask.Bounds.H == source.Bounds.H)
        {
            mask = BoxAverage(mask, factor, trimTop, trimLeft);
        }

        DngRect frame = n.UncroppedBounds;
        int frameHeight = ((int)frame.H + factor - 1) / factor;
        int frameWidth = ((int)frame.W + factor - 1) / factor;
        int frameTop = frame.T / factor, frameLeft = frame.L / factor;
        var scaledFrame = new DngRect(frameTop, frameLeft, frameTop + frameHeight, frameLeft + frameWidth);
        int cropX = (n.CropOffsetX + trimLeft) / factor, cropY = (n.CropOffsetY + trimTop) / factor;
        int originX = n.Stage3OriginX / factor, originY = n.Stage3OriginY / factor;

        // dngSharp throws for a pixel outside the semantic mask grid, so rounding must not push one out.
        int x = cropX + originX - frameLeft, y = cropY + originY - frameTop;
        if (!frame.IsEmpty
            && (x < 0 || y < 0 || x + (int)stage3.Bounds.W > frameWidth || y + (int)stage3.Bounds.H > frameHeight))
        {
            throw new InvalidOperationException(
                $"The proxy image at ({x}, {y}) is outside its {frameWidth}x{frameHeight} frame.");
        }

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
            CropOffsetX = cropX,
            CropOffsetY = cropY,
            Stage3OriginX = originX,
            Stage3OriginY = originY,
            SemanticMasks = SemanticMaskResampler.ResizeToStage3(
                n.SemanticMasks, new DngRect(0, 0, frameHeight, frameWidth)),
            SemanticMaskWarning = n.SemanticMaskWarning,
            XmpExposure2012 = n.XmpExposure2012,
            Xmp = n.Xmp,
        };
    }

    // The box average as a Float32 image at (0, 0), starting trimTop rows and trimLeft columns into the
    // source. Integer samples (masks) are scaled to 0..1, as dngSharp reads them.
    private static SimpleImage BoxAverage(SimpleImage source, int factor, int trimTop, int trimLeft)
    {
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
        var target = new SimpleImage(new DngRect(0, 0, height, width), source.Planes, PixelType.Float32);
        int top = source.Bounds.T + trimTop, left = source.Bounds.L + trimLeft;
        double divisor = white * factor * factor;

        Parallel.For(0, height, row =>
        {
            ReadOnlySpan<byte> from = source.Buffer.AsByteSpan();
            Span<float> to = target.Buffer.AsTypedSpan<float>();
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

                to[(int)(target.Buffer.OffsetBytes(row, col, plane) / sizeof(float))] = (float)(sum / divisor);
            }
        });

        return target;
    }

    /// <summary>
    /// The reference image box-averaged by <paramref name="factor"/>, rounding half up.
    /// Returns <paramref name="jpeg"/> itself for a factor of 1.
    /// </summary>
    public static DecodedImage DownscaleReference(DecodedImage jpeg, int factor)
    {
        ArgumentNullException.ThrowIfNull(jpeg);
        ArgumentOutOfRangeException.ThrowIfLessThan(factor, 1);
        jpeg.Validate();
        if (factor == 1) return jpeg;

        int width = jpeg.Width / factor;
        int height = jpeg.Height / factor;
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
                    sum += jpeg.Pixels[((row * factor + dy) * jpeg.Width + col * factor + dx) * 3 + channel];
                }

                pixels[row * width * 3 + i] = (byte)((2 * sum + samples) / (2 * samples));
            }
        });

        return new DecodedImage(width, height, pixels);
    }
}
