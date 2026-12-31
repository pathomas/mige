namespace Mige.Tests.Support;

/// <summary>
/// The user's folder of single-slider Camera Raw exports, which <c>DevelopFit export-kit</c> makes the DNGs of:
/// <c>MIGE_DEVELOP_EXPORTS</c> names it. Read only.
/// </summary>
public static class DevelopExports
{
    public const string SkipReason =
        "Camera Raw exports not found (set MIGE_DEVELOP_EXPORTS to the export-kit folder)";

    private const string RootEnvVar = "MIGE_DEVELOP_EXPORTS";

    private static readonly Lazy<string?> s_root = new(() => FindRoot(Environment.GetEnvironmentVariable(RootEnvVar)));

    /// <summary>The exports folder, or null when the variable is unset or names no folder.</summary>
    public static string? Root => s_root.Value;

    /// <summary>The exports folder, or an exception that says it is missing.</summary>
    public static string RequireRoot() => Root ?? throw new InvalidOperationException(
        "MIGE_DEVELOP_EXPORTS names no folder of Camera Raw exports");

    internal static string? FindRoot(string? envValue) =>
        !string.IsNullOrEmpty(envValue) && Directory.Exists(envValue) ? envValue : null;
}

/// <summary>
/// Fact that needs the Camera Raw exports. Skipped when they are absent, also with MIGE_GOLDEN_REQUIRED=1: the
/// exports are the user's own and no part of the dngSharp checkout that variable is about.
/// </summary>
public sealed class DevelopExportsFactAttribute : FactAttribute
{
    public DevelopExportsFactAttribute()
    {
        if (DevelopExports.Root is null) Skip = DevelopExports.SkipReason;
    }
}
