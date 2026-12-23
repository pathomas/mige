using DngSharp.Dng.Sdk.Gpu;

namespace Mige.Tests.Support;

/// <summary>
/// Theory that needs both the dngSharp golden data and a CUDA/OpenCL device.
/// Skipped (with the failing condition named) when either is missing; a missing
/// checkout under MIGE_GOLDEN_REQUIRED=1 is left to fail like <see cref="GoldenTheoryAttribute"/>.
/// </summary>
public sealed class GpuTheoryAttribute : TheoryAttribute
{
    private static readonly Lazy<bool> s_hasDevice = new(GpuDevice.HasHardwareDevice);

    public GpuTheoryAttribute()
    {
        if (GoldenData.Availability == GoldenAvailability.Skip)
            Skip = GoldenData.SkipReason;
        else if (GoldenData.Availability == GoldenAvailability.Run && !s_hasDevice.Value)
            Skip = "no CUDA/OpenCL GPU device available";
    }
}

/// <summary>Fact counterpart of <see cref="GpuTheoryAttribute"/>.</summary>
public sealed class GpuFactAttribute : FactAttribute
{
    public GpuFactAttribute()
    {
        Skip = new GpuTheoryAttribute().Skip;
    }
}
