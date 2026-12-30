using System.Runtime.InteropServices;
using Mige.Codecs.Avif;
using Mige.Codecs.Jpegli;
using Mige.Codecs.JpegXl;

namespace Mige.Tests.Support;

/// <summary>
/// Theory that needs the real encoder of a format, "avif", "jxl" or "jpegli", and for the first two also the library
/// that comes with it, to read the file back. Skipped without them.
/// </summary>
public sealed class RealToolTheoryAttribute : TheoryAttribute
{
    public RealToolTheoryAttribute(string format)
    {
        try
        {
            string tool = format switch
            {
                "avif" => AvifEncLocator.Resolve(),
                "jxl" => CjxlLocator.Resolve(),
                _ => CjpegliLocator.Resolve(),
            };
            if (format != "jpegli") Skip = ToolReaders.Problem(format, tool);
        }
        catch (Exception ex) when (ex is AvifNotAvailableException or JpegXlNotAvailableException or JpegliNotAvailableException)
        {
            Skip = ex.Message;
        }
    }
}

/// <summary>What libavif reads in a file.</summary>
/// <param name="Codes">The primaries, the curve and the matrix.</param>
/// <param name="Planes">Y, Cb and Cr, one after the other, all of the full size.</param>
internal sealed record AvifContent(int Depth, (int Primaries, int Curve, int Matrix) Codes, byte[]? Icc, ushort[] Planes);

/// <summary>What libjxl reads in a file.</summary>
/// <param name="Codes">The primaries and the curve, or null when the file has a profile and no codes.</param>
/// <param name="DataCodes">The same for the samples it gives.</param>
/// <param name="Icc">The profile of the original image, also when libjxl made it from the codes.</param>
/// <param name="DataIcc">The profile of the samples it gives.</param>
internal sealed record JxlContent(
    (int Primaries, int Curve)? Codes, byte[] Icc, (int Primaries, int Curve)? DataCodes, byte[] DataIcc, ushort[] Samples);

/// <summary>Reads AVIF and JPEG XL files with the libraries beside avifenc and cjxl. Their structs are those of Windows x64.</summary>
internal static class ToolReaders
{
    /// <summary>The path of the library beside the tool, or null.</summary>
    public static string? Library(string tool)
    {
        string library = Path.Combine(Path.GetDirectoryName(tool)!, Path.GetFileName(tool).Contains("avif") ? "avif.dll" : "jxl.dll");
        return PinnedPlatform.SkipReason is null && File.Exists(library) ? library : null;
    }

    /// <summary>Why the library beside the tool cannot be used here, or null.</summary>
    public static string? Problem(string format, string tool)
    {
        if (Library(tool) is not { } path) return $"no library beside {tool} (Windows x64 only)";
        try
        {
            nint library = NativeLibrary.Load(path);
            return VersionProblem(format, format == "avif"
                ? Marshal.PtrToStringUTF8(Function<Create>(library, "avifVersion")()) ?? ""
                : Function<GetVersion>(library, "JxlDecoderVersion")().ToString());
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return ex.Message;
        }
    }

    /// <summary>
    /// The structs of another version can differ, and reading them at the wrong place could end the whole test run.
    /// </summary>
    public static string? VersionProblem(string format, string version)
    {
        string known = format == "avif" ? "1.4.2" : "11002"; // 0.11.2
        return version == known ? null : $"{format} library {version}, not {known}: check the offsets in ToolReaders";
    }

    public static AvifContent ReadAvif(byte[] file, int width, int height)
    {
        nint library = NativeLibrary.Load(Library(AvifEncLocator.Resolve())!);
        nint decoder = Function<Create>(library, "avifDecoderCreate")();
        nint image = Function<Create>(library, "avifImageCreateEmpty")();
        try
        {
            Assert.Equal(0, Function<ReadMemory>(library, "avifDecoderReadMemory")(decoder, image, file, (nuint)file.Length));
            Assert.Equal((width, height), (Marshal.ReadInt32(image), Marshal.ReadInt32(image, 4)));
            int depth = Marshal.ReadInt32(image, 8);
            Assert.Equal((1, 1), (Marshal.ReadInt32(image, 12), Marshal.ReadInt32(image, 16))); // 4:4:4, full range

            var planes = new ushort[3 * width * height];
            for (int i = 0; i < planes.Length; i++)
            {
                int plane = i / (width * height), y = i / width % height, x = i % width;
                nint row = Marshal.ReadIntPtr(image, 24 + 8 * plane) + y * Marshal.ReadInt32(image, 48 + 4 * plane);
                planes[i] = depth == 8 ? Marshal.ReadByte(row, x) : (ushort)Marshal.ReadInt16(row, 2 * x);
            }

            byte[]? icc = null;
            if (Marshal.ReadInt64(image, 96) is > 0 and var size) Marshal.Copy(Marshal.ReadIntPtr(image, 88), icc = new byte[size], 0, (int)size);
            return new(depth, (Marshal.ReadInt16(image, 104), Marshal.ReadInt16(image, 106), Marshal.ReadInt16(image, 108)), icc, planes);
        }
        finally
        {
            Function<Destroy>(library, "avifImageDestroy")(image);
            Function<Destroy>(library, "avifDecoderDestroy")(decoder);
        }
    }

    public static JxlContent ReadJxl(byte[] file, int width, int height)
    {
        const int colour = 0x100, fullImage = 0x1000, needOutput = 5, success = 0;
        nint library = NativeLibrary.Load(Library(CjxlLocator.Resolve())!);
        nint decoder = Function<CreateWith>(library, "JxlDecoderCreate")(0);
        GCHandle input = GCHandle.Alloc(file, GCHandleType.Pinned);
        var samples = new ushort[width * height * 3];
        GCHandle output = GCHandle.Alloc(samples, GCHandleType.Pinned);
        try
        {
            Assert.Equal(0, Function<Subscribe>(library, "JxlDecoderSubscribeEvents")(decoder, colour | fullImage));
            Assert.Equal(0, Function<SetInput>(library, "JxlDecoderSetInput")(decoder, input.AddrOfPinnedObject(), (nuint)file.Length));
            Function<Destroy>(library, "JxlDecoderCloseInput")(decoder);
            (int, int)? codes = null, dataCodes = null;
            byte[] icc = [], dataIcc = [];
            while (true)
            {
                int status = Function<Process>(library, "JxlDecoderProcessInput")(decoder);
                if (status == success) break;
                switch (status)
                {
                    case colour:
                        (codes, icc) = (Codes(target: 0), Profile(target: 0));
                        (dataCodes, dataIcc) = (Codes(target: 1), Profile(target: 1));
                        break;
                    case needOutput:
                        // Three channels, 16 bits, little-endian, no alignment.
                        int[] format = [3, 3, 1, 0, 0, 0];
                        Assert.Equal(0, Function<SetOutput>(library, "JxlDecoderSetImageOutBuffer")(
                            decoder, format, output.AddrOfPinnedObject(), (nuint)(samples.Length * 2)));
                        break;
                    default:
                        Assert.Equal(fullImage, status);
                        break;
                }
            }

            return new(codes, icc, dataCodes, dataIcc, samples);
        }
        finally
        {
            Function<Destroy>(library, "JxlDecoderDestroy")(decoder);
            input.Free();
            output.Free();
        }

        (int, int)? Codes(int target)
        {
            // The struct: space, white, its x and y, primaries at 24, their x and y, and the curve at 80.
            var encoding = new byte[104];
            return Function<GetEncoding>(library, "JxlDecoderGetColorAsEncodedProfile")(decoder, target, encoding) == 0
                ? (BitConverter.ToInt32(encoding, 24), BitConverter.ToInt32(encoding, 80))
                : null;
        }

        byte[] Profile(int target)
        {
            Assert.Equal(0, Function<GetSize>(library, "JxlDecoderGetICCProfileSize")(decoder, target, out nuint size));
            var profile = new byte[size];
            Assert.Equal(0, Function<GetProfile>(library, "JxlDecoderGetColorAsICCProfile")(decoder, target, profile, size));
            return profile;
        }
    }

    private static T Function<T>(nint library, string name) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(library, name));

    private delegate nint Create();
    private delegate uint GetVersion();
    private delegate nint CreateWith(nint memoryManager);
    private delegate void Destroy(nint handle);
    private delegate int ReadMemory(nint decoder, nint image, byte[] data, nuint size);
    private delegate int Subscribe(nint decoder, int events);
    private delegate int SetInput(nint decoder, nint data, nuint size);
    private delegate int Process(nint decoder);
    private delegate int GetEncoding(nint decoder, int target, [Out] byte[] encoding);
    private delegate int GetSize(nint decoder, int target, out nuint size);
    private delegate int GetProfile(nint decoder, int target, [Out] byte[] profile, nuint size);
    private delegate int SetOutput(nint decoder, int[] format, nint buffer, nuint size);
}
