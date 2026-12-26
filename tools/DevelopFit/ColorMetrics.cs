using System.Buffers.Binary;
using System.Text;
using Mige.Core;
using SkiaSharp;

namespace Mige.DevelopFit;

/// <summary>A CIELAB colour with the D65 white.</summary>
public readonly record struct Lab(double L, double A, double B);

/// <summary>
/// The distance between a render and its reference. <paramref name="Status"/> is
/// "Compared" or "Skipped"; a skipped comparison has NaN metrics, a zero size and
/// a <paramref name="Reason"/>.
/// </summary>
/// <param name="Status">"Compared" or "Skipped".</param>
/// <param name="MeanDeltaE">Mean CIEDE2000 over pixels.</param>
/// <param name="P99DeltaE">99th percentile of CIEDE2000, to 0.1.</param>
/// <param name="MeanAbs">Mean absolute 8-bit code difference over pixels and channels.</param>
/// <param name="DetailRatio">Render over reference Laplacian energy on luminance.</param>
/// <param name="Width">Width of the compared overlap.</param>
/// <param name="Height">Height of the compared overlap.</param>
/// <param name="Reason">Why the comparison was skipped, else null.</param>
public sealed record ImageComparison(
    string Status, double MeanDeltaE, double P99DeltaE, double MeanAbs, double DetailRatio,
    int Width, int Height, string? Reason);

public static class ColorMetrics
{
    private const int Bins = 1000;          // over [0, 100] deltaE
    private const double BinWidth = 0.1;

    private static readonly double[] Linear = BuildLinearTable();

    public static Lab SrgbToLab(byte r, byte g, byte b)
    {
        double lr = Linear[r], lg = Linear[g], lb = Linear[b];
        double x = F((0.4124564 * lr + 0.3575761 * lg + 0.1804375 * lb) / 0.95047);
        double y = F(0.2126729 * lr + 0.7151522 * lg + 0.0721750 * lb);
        double z = F((0.0193339 * lr + 0.1191920 * lg + 0.9503041 * lb) / 1.08883);
        return new Lab(116 * y - 16, 500 * (x - y), 200 * (y - z));
    }

    /// <summary>CIEDE2000 with kL = kC = kH = 1.</summary>
    public static double DeltaE2000(Lab x, Lab y)
    {
        double cBar = (Math.Sqrt(x.A * x.A + x.B * x.B) + Math.Sqrt(y.A * y.A + y.B * y.B)) / 2;
        double g = 0.5 * (1 - Math.Sqrt(Pow7Ratio(cBar)));
        double a1 = (1 + g) * x.A, a2 = (1 + g) * y.A;
        double c1 = Math.Sqrt(a1 * a1 + x.B * x.B), c2 = Math.Sqrt(a2 * a2 + y.B * y.B);
        double h1 = Hue(a1, x.B), h2 = Hue(a2, y.B);

        double dh = 0;
        double hBar = h1 + h2;
        if (c1 * c2 != 0)
        {
            dh = h2 - h1;
            if (dh > 180) dh -= 360;
            else if (dh < -180) dh += 360;

            if (Math.Abs(h1 - h2) > 180) hBar += hBar < 360 ? 360 : -360;
            hBar /= 2;
        }

        double dL = y.L - x.L;
        double dC = c2 - c1;
        double dH = 2 * Math.Sqrt(c1 * c2) * Math.Sin(Radians(dh / 2));

        double lBar = (x.L + y.L) / 2;
        double cpBar = (c1 + c2) / 2;
        double t = 1
            - 0.17 * Math.Cos(Radians(hBar - 30))
            + 0.24 * Math.Cos(Radians(2 * hBar))
            + 0.32 * Math.Cos(Radians(3 * hBar + 6))
            - 0.20 * Math.Cos(Radians(4 * hBar - 63));
        double dTheta = 30 * Math.Exp(-Math.Pow((hBar - 275) / 25, 2));
        double rc = 2 * Math.Sqrt(Pow7Ratio(cpBar));
        double l50 = (lBar - 50) * (lBar - 50);
        double sl = 1 + 0.015 * l50 / Math.Sqrt(20 + l50);
        double sc = 1 + 0.045 * cpBar;
        double sh = 1 + 0.015 * cpBar * t;
        double rt = -Math.Sin(Radians(2 * dTheta)) * rc;

        double l = dL / sl, c = dC / sc, h = dH / sh;
        return Math.Sqrt(l * l + c * c + h * h + rt * c * h);
    }

    /// <summary>
    /// Compares the top-left overlap of two images whose sizes are equal or within
    /// one pixel per axis; anything further apart is "Skipped".
    /// </summary>
    public static ImageComparison Compare(DecodedImage render, DecodedImage reference)
    {
        render.Validate();
        reference.Validate();
        if (Math.Abs(render.Width - reference.Width) > 1 || Math.Abs(render.Height - reference.Height) > 1)
        {
            return new ImageComparison(
                "Skipped", double.NaN, double.NaN, double.NaN, double.NaN, 0, 0,
                $"size {render.Width}x{render.Height} vs {reference.Width}x{reference.Height}");
        }

        int width = Math.Min(render.Width, reference.Width);
        int height = Math.Min(render.Height, reference.Height);

        // Sums are kept per row and added in order, so the result does not depend
        // on how the rows were shared between threads.
        var deltaE = new double[height];
        var abs = new long[height];
        var renderDetail = new double[height];
        var referenceDetail = new double[height];
        var histogram = new long[Bins];

        Parallel.For(
            0,
            height,
            () => new long[Bins],
            (y, _, local) =>
            {
                ReadOnlySpan<byte> p = render.Pixels.AsSpan(y * render.Width * 3, width * 3);
                ReadOnlySpan<byte> q = reference.Pixels.AsSpan(y * reference.Width * 3, width * 3);
                for (int i = 0; i < p.Length; i += 3)
                {
                    double d = 0;
                    if (p[i] != q[i] || p[i + 1] != q[i + 1] || p[i + 2] != q[i + 2])
                    {
                        d = DeltaE2000(SrgbToLab(p[i], p[i + 1], p[i + 2]), SrgbToLab(q[i], q[i + 1], q[i + 2]));
                        abs[y] += Math.Abs(p[i] - q[i]) + Math.Abs(p[i + 1] - q[i + 1]) + Math.Abs(p[i + 2] - q[i + 2]);
                    }

                    deltaE[y] += d;
                    local[Math.Min((int)(d / BinWidth), Bins - 1)]++;
                }

                if (y > 0 && y < height - 1)
                {
                    renderDetail[y] = RowDetail(render, y, width);
                    referenceDetail[y] = RowDetail(reference, y, width);
                }

                return local;
            },
            local =>
            {
                lock (histogram)
                {
                    for (int i = 0; i < Bins; i++) histogram[i] += local[i];
                }
            });

        long pixels = (long)width * height;
        double referenceEnergy = referenceDetail.Sum();
        return new ImageComparison(
            "Compared",
            deltaE.Sum() / pixels,
            Percentile99(histogram, pixels),
            (double)abs.Sum() / (pixels * 3),
            referenceEnergy == 0 ? double.NaN : renderDetail.Sum() / referenceEnergy,
            width,
            height,
            null);
    }

    /// <summary>
    /// Decodes a JPEG to RGB24 with its code values untouched. <paramref name="colorSpace"/>
    /// is "sRGB" for no ICC profile or an sRGB one, else the profile's description.
    /// </summary>
    public static DecodedImage LoadJpeg(string path, out string colorSpace) =>
        DecodeJpeg(File.ReadAllBytes(path), Path.GetFileName(path), out colorSpace);

    /// <summary>
    /// <see cref="LoadJpeg"/> of a JPEG already read; <paramref name="name"/> names it in error messages.
    /// </summary>
    public static DecodedImage DecodeJpeg(byte[] file, string name, out string colorSpace)
    {
        ArgumentNullException.ThrowIfNull(file);
        using var data = SKData.CreateCopy(file);
        using SKCodec codec = SKCodec.Create(data)
            ?? throw new InvalidDataException($"{name}: not a readable JPEG");

        // A null target colour space tells Skia not to convert.
        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888, SKAlphaType.Opaque, null);
        using var bitmap = new SKBitmap(info);
        SKCodecResult result = codec.GetPixels(info, bitmap.GetPixels());
        if (result != SKCodecResult.Success)
        {
            throw new InvalidDataException($"{name}: JPEG decode failed ({result})");
        }

        var pixels = new byte[info.Width * info.Height * 3];
        ReadOnlySpan<byte> source = bitmap.GetPixelSpan();
        for (int y = 0; y < info.Height; y++)
        {
            ReadOnlySpan<byte> row = source.Slice(y * bitmap.RowBytes, info.Width * 4);
            for (int x = 0; x < info.Width; x++)
            {
                row.Slice(x * 4, 3).CopyTo(pixels.AsSpan((y * info.Width + x) * 3));
            }
        }

        byte[]? profile = ReadIccProfile(file);
        string description = profile is null ? "" : ProfileDescription(profile);
        colorSpace = profile is null
            || codec.Info.ColorSpace?.IsSrgb == true
            || description.StartsWith("sRGB", StringComparison.OrdinalIgnoreCase)
                ? "sRGB"
                : description;
        return new DecodedImage(info.Width, info.Height, pixels);
    }

    /// <summary>Joins the APP2 "ICC_PROFILE" segments of a JPEG, or null if it has none.</summary>
    private static byte[]? ReadIccProfile(ReadOnlySpan<byte> jpeg)
    {
        var chunks = new SortedDictionary<int, byte[]>();
        int i = 2;                                          // after SOI
        while (i + 4 <= jpeg.Length && jpeg[i] == 0xFF)
        {
            byte marker = jpeg[i + 1];
            if (marker == 0xFF) { i++; continue; }          // fill byte
            if (marker == 0xDA) break;                      // scan data follows

            int length = BinaryPrimitives.ReadUInt16BigEndian(jpeg[(i + 2)..]);
            if (length < 2 || i + 2 + length > jpeg.Length) break;

            ReadOnlySpan<byte> body = jpeg.Slice(i + 4, length - 2);
            if (marker == 0xE2 && body.Length > 14 && body.StartsWith("ICC_PROFILE\0"u8))
            {
                chunks[body[12]] = body[14..].ToArray();    // sequence number, count, data
            }

            i += 2 + length;
        }

        return chunks.Count == 0 ? null : chunks.Values.SelectMany(c => c).ToArray();
    }

    /// <summary>The 'desc' tag of an ICC profile (v2 'desc' or v4 'mluc'), or "unnamed ICC profile".</summary>
    private static string ProfileDescription(ReadOnlySpan<byte> icc)
    {
        const string Unnamed = "unnamed ICC profile";
        if (icc.Length < 132) return Unnamed;

        uint count = BinaryPrimitives.ReadUInt32BigEndian(icc[128..]);
        for (int i = 0; i < count && 132 + (i + 1) * 12 <= icc.Length; i++)
        {
            ReadOnlySpan<byte> entry = icc.Slice(132 + i * 12, 12);
            if (!entry.StartsWith("desc"u8)) continue;

            long offset = BinaryPrimitives.ReadUInt32BigEndian(entry[4..]);
            long size = BinaryPrimitives.ReadUInt32BigEndian(entry[8..]);
            if (size < 12 || offset + size > icc.Length) break;

            ReadOnlySpan<byte> tag = icc.Slice((int)offset, (int)size);
            string text = "";
            if (tag.StartsWith("desc"u8))
            {
                long length = BinaryPrimitives.ReadUInt32BigEndian(tag[8..]);
                if (12 + length <= tag.Length) text = Encoding.ASCII.GetString(tag.Slice(12, (int)length));
            }
            else if (tag.StartsWith("mluc"u8) && tag.Length >= 28)
            {
                // First record: language, country, byte length, offset from the tag start.
                long length = BinaryPrimitives.ReadUInt32BigEndian(tag[20..]);
                long start = BinaryPrimitives.ReadUInt32BigEndian(tag[24..]);
                if (start + length <= tag.Length) text = Encoding.BigEndianUnicode.GetString(tag.Slice((int)start, (int)length));
            }

            text = text.TrimEnd('\0').Trim();
            return text.Length == 0 ? Unnamed : text;
        }

        return Unnamed;
    }

    /// <summary>Sum of the squared 4-neighbour Laplacian of Y (times 10000) over one inner row.</summary>
    private static double RowDetail(DecodedImage image, int y, int width)
    {
        byte[] p = image.Pixels;
        int stride = image.Width * 3;
        double sum = 0;
        for (int x = 1; x < width - 1; x++)
        {
            int i = y * stride + x * 3;
            int laplacian = 4 * Luma(p, i) - Luma(p, i - 3) - Luma(p, i + 3) - Luma(p, i - stride) - Luma(p, i + stride);
            sum += (double)laplacian * laplacian;
        }

        return sum;
    }

    // Rec. 709 luma times 10000. In integers, so that a flat area has a Laplacian of exactly 0; only
    // ratios of the energy are used, so the scale does not matter.
    private static int Luma(byte[] p, int i) => 2126 * p[i] + 7152 * p[i + 1] + 722 * p[i + 2];

    /// <summary>The lower edge of the bin that holds the 99th percentile, so identical images give 0.</summary>
    private static double Percentile99(long[] histogram, long total)
    {
        long wanted = (total * 99 + 99) / 100;
        long seen = 0;
        for (int i = 0; i < histogram.Length; i++)
        {
            seen += histogram[i];
            if (seen >= wanted) return i * BinWidth;
        }

        return (histogram.Length - 1) * BinWidth;
    }

    private static double[] BuildLinearTable()
    {
        var table = new double[256];
        for (int i = 0; i < table.Length; i++)
        {
            double v = i / 255.0;
            table[i] = v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        }

        return table;
    }

    private static double F(double t) =>
        t > 216.0 / 24389 ? Math.Cbrt(t) : (24389.0 / 27 * t + 16) / 116;

    private static double Pow7Ratio(double c)
    {
        double c7 = Math.Pow(c, 7);
        return c7 / (c7 + 6103515625.0);    // 25^7
    }

    private static double Hue(double a, double b)
    {
        if (a == 0 && b == 0) return 0;
        double h = Math.Atan2(b, a) * 180 / Math.PI;
        return h < 0 ? h + 360 : h;
    }

    private static double Radians(double degrees) => degrees * Math.PI / 180;
}
