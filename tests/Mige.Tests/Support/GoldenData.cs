namespace Mige.Tests.Support;

internal enum GoldenAvailability { Run, Skip, Fail }

/// <summary>
/// Locates the dngSharp checkout that holds the sample DNGs and Adobe's native reference renders.
/// Nothing from it is copied into this repo.
/// </summary>
public static class GoldenData
{
    internal const string SkipReason =
        "dngSharp golden data not found (set MIGE_DNGSHARP_ROOT, or MIGE_GOLDEN_REQUIRED=1 to fail instead)";

    private const string RootEnvVar = "MIGE_DNGSHARP_ROOT";
    private const string RequiredEnvVar = "MIGE_GOLDEN_REQUIRED";
    private const string MissingMessage =
        "MIGE_GOLDEN_REQUIRED=1 but no dngSharp checkout was found; set MIGE_DNGSHARP_ROOT";

    private static readonly Lazy<string?> s_root = new(() =>
        FindRoot(Environment.GetEnvironmentVariable(RootEnvVar), FindRepoRoot()));

    private static readonly Lazy<bool> s_required = new(() =>
        Environment.GetEnvironmentVariable(RequiredEnvVar) == "1");

    /// <summary>The dngSharp checkout, or null when none was found.</summary>
    public static string? Root => s_root.Value;

    /// <summary>True when a missing checkout must fail render tests instead of skipping them.</summary>
    public static bool Required => s_required.Value;

    internal static GoldenAvailability Availability => Resolve(Root, Required);

    internal static GoldenAvailability Resolve(string? root, bool required) =>
        root is not null ? GoldenAvailability.Run
        : required ? GoldenAvailability.Fail
        : GoldenAvailability.Skip;

    /// <summary>
    /// When <paramref name="envValue"/> is set it is the only candidate (no fallback, even if invalid);
    /// otherwise the sibling <c>dngSharp</c> folder next to <paramref name="repoRoot"/>.
    /// A candidate counts only if <c>tests/golden</c> exists under it.
    /// </summary>
    internal static string? FindRoot(string? envValue, string? repoRoot)
    {
        string? candidate;
        if (!string.IsNullOrEmpty(envValue))
        {
            candidate = envValue;
        }
        else
        {
            string? parent = repoRoot is null ? null : Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(repoRoot));
            candidate = parent is null ? null : Path.Combine(parent, "dngSharp");
        }

        return candidate is not null && Directory.Exists(Path.Combine(candidate, "tests", "golden"))
            ? candidate
            : null;
    }

    public static string SamplePath(string name)
    {
        string root = RequireRoot();
        string synthetic = Path.Combine(root, "tests", "golden", name, "sample.dng");
        return File.Exists(synthetic)
            ? synthetic
            : Path.Combine(root, "dng_sdk_1_7_1", "sample_files", name + ".dng");
    }

    public static string ReferencePath(string name) =>
        Path.Combine(RequireRoot(), "tests", "golden", name, "rendered.tif");

    private static string RequireRoot() =>
        Root ?? throw new InvalidOperationException(MissingMessage);

    internal static string? FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Mige.slnx")))
                return dir.FullName;
        }
        return null;
    }
}
