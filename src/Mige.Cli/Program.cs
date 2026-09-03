using Mige.Codecs.Avif;
using Mige.Codecs.Common;
using Mige.Codecs.Dng;
using Mige.Codecs.Heif;
using Mige.Codecs.JpegXl;
using Mige.Codecs.Jpegli;
using Mige.Codecs.LibRaw;
using Mige.Core;

namespace Mige.Cli;

/// <summary>
/// mige — Multi-Image Converter. Usage: <c>mige &lt;input&gt; &lt;output&gt; [--format &lt;fmt&gt;]</c>.
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        RegisterBuiltIns();

        if (!TryParseArgs(args, out string input, out string output, out string? format, out string? error))
        {
            Console.Error.WriteLine($"error: {error}");
            PrintUsage();
            return 2;
        }

        if (!File.Exists(input))
        {
            Console.Error.WriteLine($"error: input file not found: {input}");
            return 2;
        }

        try
        {
            var converter = new ImageConverter();
            converter.Convert(input, output, format);
            Console.WriteLine($"wrote {output}");
            return 0;
        }
        catch (MigeConversionException ex)
        {
            Console.Error.WriteLine($"error: {ex.Message}");
            return 1;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"error: {ex.Message}");
            return 1;
        }
    }

    private static void RegisterBuiltIns()
    {
        DecoderRegistry.Default.Register(new DngImageDecoder());
        DecoderRegistry.Default.Register(new LibRawImageDecoder());
        DecoderRegistry.Default.Register(new HeifImageDecoder());

        EncoderRegistry.Default.Register(new JpegImageEncoder());
        EncoderRegistry.Default.Register(new PngImageEncoder());
        EncoderRegistry.Default.Register(new WebPImageEncoder());
        EncoderRegistry.Default.Register(new TiffImageEncoder());
        EncoderRegistry.Default.Register(new JpegliImageEncoder());
        EncoderRegistry.Default.Register(new AvifImageEncoder());
        EncoderRegistry.Default.Register(new JpegXlImageEncoder());
    }

    private static bool TryParseArgs(
        string[] args, out string input, out string output, out string? format, out string? error)
    {
        input = output = string.Empty;
        format = null;
        error = null;

        var positional = new List<string>();
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] is "--format" or "-f")
            {
                if (i + 1 >= args.Length)
                {
                    error = "--format requires a value";
                    return false;
                }
                format = args[++i];
            }
            else
            {
                positional.Add(args[i]);
            }
        }

        if (positional.Count != 2)
        {
            error = $"expected 2 positional arguments (input, output), got {positional.Count}";
            return false;
        }

        input = positional[0];
        output = positional[1];
        return true;
    }

    private static void PrintUsage()
    {
        Console.Error.WriteLine();
        Console.Error.WriteLine("usage: mige <input> <output> [--format <fmt>]");
        Console.Error.WriteLine();
        Console.Error.WriteLine("  <input>          path to the source image (e.g. photo.dng)");
        Console.Error.WriteLine("  <output>         path to write the converted image to (e.g. out.jpg)");
        Console.Error.WriteLine("  --format <fmt>   override the output format instead of inferring");
        Console.Error.WriteLine("                   it from <output>'s extension (e.g. --format webp)");
        Console.Error.WriteLine();
        Console.Error.WriteLine("built-in decoders: dng, tif/tiff (DNG-flavored), " +
            "cr2/cr3/nef/arw/raf/rw2/orf/pef/... (LibRaw, needs dcraw_emu on PATH), " +
            "heic/heif/hif (needs heif-dec on PATH)");
        Console.Error.WriteLine("built-in encoders: jpg/jpeg, png, webp, tif/tiff (uncompressed), " +
            "jpegli (needs cjpegli on PATH), avif (needs avifenc on PATH), " +
            "jxl (needs cjxl on PATH)");
    }
}
