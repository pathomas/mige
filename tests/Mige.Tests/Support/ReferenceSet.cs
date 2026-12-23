using Mige.Codecs.Dng.Develop;

namespace Mige.Tests.Support;

/// <summary>
/// The user's local reference set of DNGs with embedded Camera Raw XMP:
/// <c>tests/testdata</c> under the dngSharp checkout. Read only, about 13 GB, so tests that use it
/// are skipped when it is absent and never required.
/// </summary>
public static class ReferenceSet
{
    public const string SkipReason = "reference set not found (<dngSharp>/tests/testdata)";

    private static readonly Lazy<string?> s_root = new(() =>
    {
        string? golden = GoldenData.Root;
        if (golden is null) return null;
        string dir = System.IO.Path.Combine(golden, "tests", "testdata");
        return Directory.Exists(dir) ? dir : null;
    });

    /// <summary>The reference-set folder, or null when it is not present.</summary>
    public static string? Root => s_root.Value;

    public static string Path(string fileName) =>
        System.IO.Path.Combine(Root ?? throw new InvalidOperationException(SkipReason), fileName);

    /// <summary>The Camera Raw settings and profile name embedded in the DNG at <paramref name="path"/>.</summary>
    internal static (DevelopSettings Settings, string? ProfileName) EmbeddedXmp(string path)
    {
        var (xmp, profileName) = Mige.DevelopFit.ReferenceSet.ReadEmbedded(path);
        return (DevelopSettings.Parse(xmp.Span), profileName);
    }
}

/// <summary>Fact that needs the reference set. Skipped when it is absent, never failed.</summary>
public sealed class ReferenceSetFactAttribute : FactAttribute
{
    public ReferenceSetFactAttribute()
    {
        if (ReferenceSet.Root is null) Skip = ReferenceSet.SkipReason;
    }
}

/// <summary>Theory counterpart of <see cref="ReferenceSetFactAttribute"/>.</summary>
public sealed class ReferenceSetTheoryAttribute : TheoryAttribute
{
    public ReferenceSetTheoryAttribute()
    {
        if (ReferenceSet.Root is null) Skip = ReferenceSet.SkipReason;
    }
}
