using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Mige.Codecs.Common;
using Mige.Core;

namespace Mige.Codecs.JpegXl;

/// <summary>
/// Encodes a <see cref="DecodedImage"/> to JPEG XL using libjxl's
/// <c>cjxl</c> command-line encoder. Claims the explicit <c>"jxl"</c> format
/// token; ordinary JPEG output remains owned by the common JPEG encoder.
/// An image that is not sRGB is tagged: Display P3 by its name, for which JPEG
/// XL has codes, and the others with their ICC profile.
/// </summary>
public sealed class JpegXlImageEncoder : IImageEncoder
{
    public string Name => "Jpeg XL";

    public bool CanEncode(string format) => format.Equals("jxl", StringComparison.OrdinalIgnoreCase);

    public int MaxBitDepth => 16;

    public byte[] Encode(DecodedImage image, EncodeOptions options)
    {
        image.Validate();
        string cjxl = CjxlLocator.Resolve();
        string ppmPath = Path.Combine(Path.GetTempPath(), $"mige-jxl-{Guid.NewGuid():N}.ppm");
        string jxlPath = Path.Combine(Path.GetTempPath(), $"mige-jxl-{Guid.NewGuid():N}.jxl");
        string? iccPath = image.ColorSpace is RgbColorSpace.Srgb or RgbColorSpace.DisplayP3
            ? null
            : Path.Combine(Path.GetTempPath(), $"mige-jxl-{Guid.NewGuid():N}.icc");

        try
        {
            if (iccPath is not null) File.WriteAllBytes(iccPath, IccProfile.For(image.ColorSpace));
            using (var ppm = new FileStream(ppmPath, FileMode.Create, FileAccess.Write))
            {
                WritePpm(ppm, image);
            }

            string? colour = iccPath is not null ? $"icc_pathname={iccPath}"
                : image.ColorSpace == RgbColorSpace.DisplayP3 ? "color_space=DisplayP3"
                : null;
            RunCjxl(cjxl, ppmPath, jxlPath, options, colour);
            return File.ReadAllBytes(jxlPath);
        }
        finally
        {
            TryDelete(ppmPath);
            TryDelete(jxlPath);
            if (iccPath is not null) TryDelete(iccPath);
        }
    }

    /// <summary>
    /// Writes <paramref name="image"/> as a binary PPM (P6) of its own bit
    /// depth. 16-bit samples are big-endian, as the format requires.
    /// </summary>
    internal static void WritePpm(Stream stream, DecodedImage image)
    {
        int maxval = image.BitDepth == 16 ? ushort.MaxValue : byte.MaxValue;
        stream.Write(System.Text.Encoding.ASCII.GetBytes($"P6\n{image.Width} {image.Height}\n{maxval}\n"));
        if (image.BitDepth == 8)
        {
            stream.Write(image.Pixels);
            return;
        }

        // Swapped one row at a time, so the image is not copied whole.
        var swapped = new ushort[image.Width * 3];
        for (int y = 0; y < image.Height; y++)
        {
            var row = image.Pixels16.AsSpan(y * swapped.Length, swapped.Length);
            if (BitConverter.IsLittleEndian) BinaryPrimitives.ReverseEndianness(row, swapped);
            else row.CopyTo(swapped);
            stream.Write(MemoryMarshal.AsBytes(swapped.AsSpan()));
        }
    }

    private static void RunCjxl(string path, string ppmPath, string jxlPath, EncodeOptions options, string? colour)
    {
        var psi = new ProcessStartInfo(path);
        psi.ArgumentList.Add(ppmPath);
        psi.ArgumentList.Add(jxlPath);
        psi.ArgumentList.Add("-q");
        psi.ArgumentList.Add(Math.Clamp(options.Quality, 1, 100).ToString());
        if (colour is not null)
        {
            psi.ArgumentList.Add("-x");
            psi.ArgumentList.Add(colour);
        }

        var (exitCode, _, stderr) = ExternalTool.Run(psi, message => new JpegXlNotAvailableException(message));

        if (exitCode != 0)
        {
            throw new JpegXlNotAvailableException(
                $"cjxl exited with code {exitCode}: {stderr.Trim()}");
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (IOException)
        {
            // Best-effort temp-file cleanup.
        }
    }
}
