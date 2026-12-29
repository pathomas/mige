using System.Runtime.InteropServices;

namespace Mige.Codecs.Avif;

/// <summary>
/// Locates the <c>avifenc</c> executable built from
/// <see href="https://github.com/AOMediaCodec/libavif">AOMediaCodec/libavif</see>.
/// mige never bundles or builds libavif itself — it only shells out to a
/// binary the caller has already built/installed, the same way
/// <c>CjpegliLocator</c>/<c>HeifDecLocator</c> work for the other codecs.
/// </summary>
public static class AvifEncLocator
{
    /// <summary>
    /// Overrides discovery with an explicit path to the <c>avifenc</c>
    /// binary. Takes precedence over the <c>MIGE_AVIFENC_PATH</c>
    /// environment variable and <c>PATH</c> search.
    /// </summary>
    public static string? ExplicitPath { get; set; }

    private const string EnvVarName = "MIGE_AVIFENC_PATH";

    /// <summary>
    /// Resolves the full path to the <c>avifenc</c> executable, checking
    /// (in order) <see cref="ExplicitPath"/>, the <c>MIGE_AVIFENC_PATH</c>
    /// environment variable, <c>tools\avif\&lt;rid&gt;\</c> beside the
    /// application (where a release carries it), <c>PATH</c>, and finally
    /// <c>tools\avif\&lt;rid&gt;\</c> in a folder above it. Throws <see cref="AvifNotAvailableException"/>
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
            throw new AvifNotAvailableException(
                $"AvifEncLocator.ExplicitPath is set to '{ExplicitPath}', but no file exists there.");
        }

        string? envPath = Environment.GetEnvironmentVariable(EnvVarName);
        if (!string.IsNullOrWhiteSpace(envPath))
        {
            if (File.Exists(envPath)) return envPath;
            throw new AvifNotAvailableException(
                $"{EnvVarName} is set to '{envPath}', but no file exists there.");
        }

        string exeName = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "avifenc.exe" : "avifenc";
        string bundled = Path.Combine(baseDirectory, "tools", "avif", CurrentRid(), exeName);
        if (File.Exists(bundled)) return bundled;

        string? onPath = FindOnPath(exeName, pathVariable);
        if (onPath is not null) return onPath;

        string? fromRepoTools = FindInRepoTools(baseDirectory, exeName);
        if (fromRepoTools is not null) return fromRepoTools;

        throw new AvifNotAvailableException(
            $"Could not find a '{exeName}' executable. mige encodes 'avif' output by shelling out to " +
            "avifenc from https://github.com/AOMediaCodec/libavif — either run build\\Get-Avif.ps1 (or " +
            "`dotnet build src\\Mige.Codecs.Avif -p:FetchAvif=true`) to fetch and build it, or build " +
            "it yourself and either put it on PATH or in " +
            $"{Path.Combine("tools", "avif", CurrentRid())} beside mige, or point mige at it via the " +
            $"{EnvVarName} environment variable.");
    }

    /// <summary>
    /// Searches for an <c>avifenc</c> built by <c>build\Get-Avif.ps1</c> at
    /// <c>&lt;repoRoot&gt;\tools\avif\&lt;rid&gt;\avifenc(.exe)</c>, walking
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
            string candidate = Path.Combine(dir.FullName, "tools", "avif", rid, exeName);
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
