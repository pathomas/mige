using System.Runtime.InteropServices;

namespace Mige.Codecs.Heif;

/// <summary>
/// Locates the <c>heif-dec</c> executable built from
/// <see href="https://github.com/strukturag/libheif">libheif</see>. mige
/// never bundles or builds libheif itself — it only shells out to a binary
/// the caller has already built/installed, the same way
/// <c>Mige.Codecs.Jpegli</c>'s <c>CjpegliLocator</c> resolves <c>cjpegli</c>
/// and <c>Mige.Codecs.LibRaw</c>'s <c>DcrawEmuLocator</c> resolves
/// <c>dcraw_emu</c>.
/// </summary>
public static class HeifDecLocator
{
    /// <summary>
    /// Overrides discovery with an explicit path to the <c>heif-dec</c>
    /// binary. Takes precedence over the <c>MIGE_HEIF_DEC_PATH</c>
    /// environment variable and <c>PATH</c> search.
    /// </summary>
    public static string? ExplicitPath { get; set; }

    private const string EnvVarName = "MIGE_HEIF_DEC_PATH";

    /// <summary>
    /// Resolves the full path to the <c>heif-dec</c> executable, checking
    /// (in order) <see cref="ExplicitPath"/>, the <c>MIGE_HEIF_DEC_PATH</c>
    /// environment variable, <c>tools\heif\&lt;rid&gt;\</c> beside the
    /// application (where a release carries it), <c>PATH</c>, and finally the
    /// repo-relative <c>tools\heif\&lt;rid&gt;\</c> install directory produced
    /// by <c>build\Get-Heif.ps1</c>. Throws <see cref="HeifNotAvailableException"/>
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
            throw new HeifNotAvailableException(
                $"HeifDecLocator.ExplicitPath is set to '{ExplicitPath}', but no file exists there.");
        }

        string? envPath = Environment.GetEnvironmentVariable(EnvVarName);
        if (!string.IsNullOrWhiteSpace(envPath))
        {
            if (File.Exists(envPath)) return envPath;
            throw new HeifNotAvailableException(
                $"{EnvVarName} is set to '{envPath}', but no file exists there.");
        }

        string exeName = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "heif-dec.exe" : "heif-dec";
        string bundled = Path.Combine(baseDirectory, "tools", "heif", CurrentRid(), exeName);
        if (File.Exists(bundled)) return bundled;

        string? onPath = FindOnPath(exeName, pathVariable);
        if (onPath is not null) return onPath;

        string? fromRepoTools = FindInRepoTools(baseDirectory, exeName);
        if (fromRepoTools is not null) return fromRepoTools;

        throw new HeifNotAvailableException(
            $"Could not find a '{exeName}' executable. mige decodes HEIC/HEIF by shelling out to " +
            "heif-dec from https://github.com/strukturag/libheif — either run build\\Get-Heif.ps1 (or " +
            "`dotnet build src\\Mige.Codecs.Heif -p:FetchHeif=true`) to fetch and build it via vcpkg, or " +
            "build it yourself and either put it on PATH or in " +
            $"{Path.Combine("tools", "heif", CurrentRid())} beside mige, or point mige at it via the " +
            $"{EnvVarName} environment variable.");
    }

    /// <summary>
    /// Searches for a <c>heif-dec</c> built by <c>build\Get-Heif.ps1</c> at
    /// <c>&lt;repoRoot&gt;\tools\heif\&lt;rid&gt;\heif-dec(.exe)</c>, walking
    /// upward from the running assembly's directory to find the repo root
    /// (works for both `dotnet run` from a project's bin\ output and the
    /// checked-out repo layout in general).
    /// </summary>
    private static string? FindInRepoTools(string baseDirectory, string exeName)
    {
        string rid = CurrentRid();
        var dir = new DirectoryInfo(baseDirectory);
        for (int i = 0; dir is not null && i < 8; i++, dir = dir.Parent)
        {
            string candidate = Path.Combine(dir.FullName, "tools", "heif", rid, exeName);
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
