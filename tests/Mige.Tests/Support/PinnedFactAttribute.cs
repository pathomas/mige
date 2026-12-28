using System.Runtime.InteropServices;

namespace Mige.Tests.Support;

/// <summary>
/// Fact that compares output with bytes recorded on Windows x64. Skipped elsewhere, where <see cref="Math.Pow"/>
/// and the other C runtime functions may differ in the last bit.
/// </summary>
public sealed class PinnedFactAttribute : FactAttribute
{
    public PinnedFactAttribute() => Skip = PinnedPlatform.SkipReason;
}

/// <summary>Theory counterpart of <see cref="PinnedFactAttribute"/>.</summary>
public sealed class PinnedTheoryAttribute : TheoryAttribute
{
    public PinnedTheoryAttribute() => Skip = PinnedPlatform.SkipReason;
}

internal static class PinnedPlatform
{
    /// <summary>Why a pinned test is skipped, or null to run it.</summary>
    public static string? SkipReason =>
        OperatingSystem.IsWindows() && RuntimeInformation.ProcessArchitecture == Architecture.X64
            ? null
            : "the pinned bytes were recorded on Windows x64";
}
