namespace Mige.DevelopFit;

/// <summary>
/// <c>DevelopFit export-kit</c>: writes, for each base DNG and each of <see cref="ExportKitCases.All"/>, a copy of the
/// DNG that holds only that case's Camera Raw settings and a sidecar with the same packet, so that the user's part
/// of a single-slider export is to open the folder in Camera Raw and save every file as a JPEG.
/// </summary>
internal static class ExportKit
{
    /// <summary>The first argument that makes <see cref="Runner.Run"/> pass the rest on to <see cref="Run"/>.</summary>
    public const string Command = "export-kit";

    public const string Usage = """
        usage: DevelopFit export-kit <base.dng>... --out <folder>
        """;

    private const string StepsFile = "README.txt";

    /// <param name="args">The arguments after <c>export-kit</c>.</param>
    /// <returns>
    /// 0 when every file was written, 1 when a base could not be used or a file was already there (each is
    /// reported, and the rest is written), 2 for a usage error, with nothing written.
    /// </returns>
    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        try
        {
            var (bases, folder) = Parse(args);
            return Write(bases, folder, output, error) ? 0 : 1;
        }
        catch (UsageException ex)
        {
            error.WriteLine($"error: {ex.Message}");
            error.WriteLine(Usage);
            return 2;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The output folder; a problem with one base or one file is a line, not this.
            error.WriteLine($"error: {ex.Message}");
            return 2;
        }
    }

    private static (List<string> Bases, string Folder) Parse(string[] args)
    {
        var bases = new List<string>();
        string? folder = null;
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg == "--out") folder = i + 1 < args.Length ? args[++i] : throw new UsageException("--out requires a value");
            else if (arg.StartsWith('-')) throw new UsageException($"unknown option '{arg}'");
            else bases.Add(arg);
        }

        if (bases.Count == 0) throw new UsageException("a base DNG is required");
        if (string.IsNullOrEmpty(folder)) throw new UsageException("--out <folder> is required");

        // A base may be in the reference set, which is never written to.
        foreach (string source in bases)
        {
            if (SameFolder(Path.GetDirectoryName(Path.GetFullPath(source))!, folder))
            {
                throw new UsageException($"--out must not be the folder of a base file ({source})");
            }
        }

        return (bases, folder);
    }

    // True when every file was written.
    private static bool Write(List<string> bases, string folder, TextWriter output, TextWriter error)
    {
        Directory.CreateDirectory(folder);
        bool complete = true;
        foreach (string source in bases)
        {
            string file = Path.GetFileName(source);
            byte[] bytes;
            try
            {
                bytes = File.ReadAllBytes(source);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A file over 2 GB is an IOException too.
                error.WriteLine($"{file}: not read: {ex.Message}");
                complete = false;
                continue;
            }

            int written = 0;
            foreach (var item in ExportKitCases.All)
            {
                byte[] packet = ExportKitCases.Packet(item);
                byte[] copy;
                try
                {
                    copy = DngXmpWriter.Replace(bytes, packet);
                }
                catch (InvalidDataException ex)
                {
                    // The same for every case: on to the next base.
                    error.WriteLine($"{file}: {ex.Message}");
                    complete = false;
                    break;
                }

                string name = $"{Path.GetFileNameWithoutExtension(source)}-{item.Name}";
                string dng = Path.Combine(folder, name + ".dng"), sidecar = Path.Combine(folder, name + ".xmp");
                if (File.Exists(dng) || File.Exists(sidecar))
                {
                    error.WriteLine($"{name}: already in {folder}, not overwritten");
                    complete = false;
                    continue;
                }

                WriteNew(dng, copy);
                WriteNew(sidecar, packet);
                written++;
            }

            output.WriteLine($"{file}: {written} of {ExportKitCases.All.Count} cases written");
        }

        string steps = Path.Combine(folder, StepsFile);
        if (!File.Exists(steps)) WriteNew(steps, Reports.Utf8.GetBytes(Steps(folder)));
        output.WriteLine($"kit in {Path.GetFullPath(folder)}; the Camera Raw steps are in {StepsFile}");
        return complete;
    }

    // Never over a file that is there, also one that appeared since it was looked for.
    private static void WriteNew(string path, byte[] bytes)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        stream.Write(bytes);
    }

    private static string Steps(string folder)
    {
        string cases = string.Join(Environment.NewLine, ExportKitCases.All.Select(c =>
            $"  {c.Name,-16} {(c.Settings.Count == 0 ? "no slider" : string.Join(", ", c.Settings.Select(p => $"{p.Key} {p.Value}")))}"));
        return $"""
            Camera Raw exports for Mige's slider shapes
            ===========================================

            Each <base>-<case>.dng here is a copy of a base DNG with the settings of one case and no
            other edit. The .xmp beside it holds the same settings, for a Camera Raw that reads sidecars
            of DNG files. Do not change any setting in Camera Raw: the files are ready to save.

            1. Open all the .dng files of this folder in Camera Raw (in Bridge: select them, then
               "Open in Camera Raw").
            2. Select all of them in the filmstrip (Ctrl+A).
            3. "Save image": format JPEG, quality 12 (maximum), colour space sRGB, 8 bits,
               no resizing (full size), no output sharpening; destination "Save in Same Location";
               file naming: the document name only, so that shot-grain50.dng becomes shot-grain50.jpg.
            4. Check that every .dng now has its .jpg, of the same name, in this folder.
            5. Tell Mige where they are, and run the checks from the repository:

                   $env:MIGE_DEVELOP_EXPORTS = '{Path.GetFullPath(folder)}'
                   dotnet run --project tools\DevelopFit -c Release -- $env:MIGE_DEVELOP_EXPORTS --out <scratch folder>
                   dotnet test tests\Mige.Tests --filter "FullyQualifiedName~SliderShapeExportTests"

            The cases:

            {cases}

            """.ReplaceLineEndings(Environment.NewLine);
    }

    private static bool SameFolder(string a, string b)
    {
        static string Normal(string p) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(p));
        var comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        return string.Equals(Normal(a), Normal(b), comparison);
    }
}
