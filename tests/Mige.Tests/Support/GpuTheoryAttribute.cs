using DngSharp.Dng.Sdk.Gpu;

namespace Mige.Tests.Support;

/// <summary>
/// Theory that needs both the dngSharp golden data and a CUDA/OpenCL device.
/// Skipped (with the failing condition named) when either is missing; a missing
/// checkout under MIGE_GOLDEN_REQUIRED=1 is left to fail like <see cref="GoldenTheoryAttribute"/>.
/// </summary>
public sealed class GpuTheoryAttribute : TheoryAttribute
{
    public GpuTheoryAttribute() => Skip = GpuAvailability.SkipReason;
}

/// <summary>Fact counterpart of <see cref="GpuTheoryAttribute"/>.</summary>
public sealed class GpuFactAttribute : FactAttribute
{
    public GpuFactAttribute() => Skip = GpuAvailability.SkipReason;
}

/// <summary>The one skip reason both GPU attributes use; the device is probed once per run.</summary>
internal static class GpuAvailability
{
    private static readonly Lazy<string?> s_skipReason = new(() =>
        GoldenData.Availability == GoldenAvailability.Skip ? GoldenData.SkipReason
        : GoldenData.Availability == GoldenAvailability.Run && !GpuDevice.HasHardwareDevice() ? "no CUDA/OpenCL GPU device available"
        : null);

    /// <summary>Why a GPU test is skipped, or null to run it.</summary>
    public static string? SkipReason => s_skipReason.Value;
}
