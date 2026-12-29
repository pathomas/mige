using System.Runtime.InteropServices;

namespace Mige.Codecs.LibRaw;

/// <summary>
/// Locates the <c>dcraw_emu</c> executable built from
/// <see href="https://www.libraw.org/">LibRaw</see>. mige never bundles or
/// builds LibRaw itself — it only shells out to a binary the caller has
/// already built/installed, the same way <c>Mige.Codecs.Jpegli</c>'s
/// <c>CjpegliLocator</c> resolves <c>cjpegli</c>.
/// </summary>
public static class DcrawEmuLocator
{
    /// <summary>
    /// Overrides discovery with an explicit path to the <c>dcraw_emu</c>
    /// binary. Takes precedence over the <c>MIGE_DCRAW_EMU_PATH</c>
    /// environment variable and <c>PATH</c> search.
    /// </summary>
    public static string? ExplicitPath { get; set; }

    private const string EnvVarName = "MIGE_DCRAW_EMU_PATH";

    /// <summary>
    /// Resolves the full path to the <c>dcraw_emu</c> executable, checking
    /// (in order) <see cref="ExplicitPath"/>, the <c>MIGE_DCRAW_EMU_PATH</c>
    /// environment variable, <c>tools\libraw\&lt;rid&gt;\</c> beside the
    /// application (where a release carries it), <c>PATH</c>, and finally the
    /// repo-relative <c>tools\libraw\&lt;rid&gt;\</c> install directory produced
    /// by <c>build\Get-LibRaw.ps1</c>. Throws <see cref="LibRawNotAvailableException"/>
    /// with build/install instructions if none resolve to an existing file.
    /// </summary>
    public static string Resolve() =>
        Resolve(AppContext.BaseDirectory, Environment.GetEnvironmentVariable("PATH"));

    /// <summary><see cref="Resolve()"/> with the application folder and <c>PATH</c> given.</summary>
    internal static string Resolve(string baseDirectory, string? pathVariable)
    {
        if (!string.IsNullOrWhiteSpace(ExplicitPath))
        {
            if (File.Exists(ExplicitPath)) return ExplicitPath;
            throw new LibRawNotAvailableException(
                $"DcrawEmuLocator.ExplicitPath is set to '{ExplicitPath}', but no file exists there.");
        }

        string? envPath = Environment.GetEnvironmentVariable(EnvVarName);
        if (!string.IsNullOrWhiteSpace(envPath))
        {
            if (File.Exists(envPath)) return envPath;
            throw new LibRawNotAvailableException(
                $"{EnvVarName} is set to '{envPath}', but no file exists there.");
        }

        string exeName = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "dcraw_emu.exe" : "dcraw_emu";
        string bundled = Path.Combine(baseDirectory, "tools", "libraw", CurrentRid(), exeName);
        if (File.Exists(bundled)) return bundled;

        string? onPath = FindOnPath(exeName, pathVariable);
        if (onPath is not null) return onPath;

        string? fromRepoTools = FindInRepoTools(baseDirectory, exeName);
        if (fromRepoTools is not null) return fromRepoTools;

        throw new LibRawNotAvailableException(
            $"Could not find a '{exeName}' executable. mige decodes RAW camera files by shelling out to " +
            "dcraw_emu from https://www.libraw.org/ (LibRaw) — either run build\\Get-LibRaw.ps1 (or " +
            "`dotnet build src\\Mige.Codecs.LibRaw -p:FetchLibRaw=true`) to fetch and build it, or build " +
            "it yourself (LibRaw.sln, or autotools with --enable-examples) and either put it on PATH or in " +
            $"{Path.Combine("tools", "libraw", CurrentRid())} beside mige, or point mige at it via the " +
            $"{EnvVarName} environment variable.");
    }

    /// <summary>
    /// Searches for a <c>dcraw_emu</c> built by <c>build\Get-LibRaw.ps1</c> at
    /// <c>&lt;repoRoot&gt;\tools\libraw\&lt;rid&gt;\dcraw_emu(.exe)</c>,
    /// walking upward from the running assembly's directory to find the repo
    /// root (works for both `dotnet run` from a project's bin\ output and the
    /// checked-out repo layout in general).
    /// </summary>
    private static string? FindInRepoTools(string baseDirectory, string exeName)
    {
        string rid = CurrentRid();
        var dir = new DirectoryInfo(baseDirectory);
        for (int i = 0; dir is not null && i < 8; i++, dir = dir.Parent)
        {
            string candidate = Path.Combine(dir.FullName, "tools", "libraw", rid, exeName);
            if (File.Exists(candidate)) return candidate;
        }

        return null;
    }

    private static string CurrentRid()
    {
        string archTag = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.X64 => "x64",
            Architecture.X86 => "x86",
            Architecture.Arm64 => "arm64",
            Architecture.Arm => "arm",
            var other => other.ToString().ToLowerInvariant(),
        };

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return $"win-{archTag}";
        if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX)) return $"osx-{archTag}";
        return $"linux-{archTag}";
    }

    private static string? FindOnPath(string exeName, string? pathVar)
    {
        if (string.IsNullOrEmpty(pathVar)) return null;

        foreach (string dir in pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string candidate;
            try
            {
                candidate = Path.Combine(dir.Trim(), exeName);
            }
            catch (ArgumentException)
            {
                continue; // malformed PATH entry
            }

            if (File.Exists(candidate)) return candidate;
        }

        return null;
    }
}
