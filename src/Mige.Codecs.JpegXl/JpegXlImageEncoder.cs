using System.Diagnostics;
using Mige.Core;

namespace Mige.Codecs.JpegXl;

/// <summary>
/// Encodes a <see cref="DecodedImage"/> to JPEG XL using libjxl's
/// <c>cjxl</c> command-line encoder. Claims the explicit <c>"jxl"</c> format
/// token; ordinary JPEG output remains owned by the common JPEG encoder.
/// </summary>
public sealed class JpegXlImageEncoder : IImageEncoder
{
    public string Name => "Jpeg XL";

    public bool CanEncode(string format) => format.Equals("jxl", StringComparison.OrdinalIgnoreCase);

    public byte[] Encode(DecodedImage image, EncodeOptions options)
    {
        image.Validate();
        string cjxl = CjxlLocator.Resolve();
        string ppmPath = Path.Combine(Path.GetTempPath(), $"mige-jxl-{Guid.NewGuid():N}.ppm");
        string jxlPath = Path.Combine(Path.GetTempPath(), $"mige-jxl-{Guid.NewGuid():N}.jxl");

        try
        {
            WritePpm(ppmPath, image);
            RunCjxl(cjxl, ppmPath, jxlPath, options);
            return File.ReadAllBytes(jxlPath);
        }
        finally
        {
            TryDelete(ppmPath);
            TryDelete(jxlPath);
        }
    }

    private static void WritePpm(string path, DecodedImage image)
    {
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write);
        stream.Write(System.Text.Encoding.ASCII.GetBytes($"P6\n{image.Width} {image.Height}\n255\n"));
        stream.Write(image.Pixels);
    }

    private static void RunCjxl(string path, string ppmPath, string jxlPath, EncodeOptions options)
    {
        var psi = new ProcessStartInfo(path)
        {
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add(ppmPath);
        psi.ArgumentList.Add(jxlPath);
        psi.ArgumentList.Add("-q");
        psi.ArgumentList.Add(Math.Clamp(options.Quality, 1, 100).ToString());

        using var process = Process.Start(psi)
            ?? throw new JpegXlNotAvailableException($"Failed to start '{path}'.");
        string stderr = process.StandardError.ReadToEnd();
        process.StandardOutput.ReadToEnd();
        process.WaitForExit();

        if (process.ExitCode != 0)
        {
            throw new JpegXlNotAvailableException(
                $"cjxl exited with code {process.ExitCode}: {stderr.Trim()}");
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
