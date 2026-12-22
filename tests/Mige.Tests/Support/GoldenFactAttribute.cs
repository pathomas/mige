namespace Mige.Tests.Support;

/// <summary>
/// Fact that needs the dngSharp golden data. Skipped when it is absent, unless
/// MIGE_GOLDEN_REQUIRED=1, in which case it runs and fails with a clear message.
/// </summary>
public sealed class GoldenFactAttribute : FactAttribute
{
    public GoldenFactAttribute()
    {
        if (GoldenData.Availability == GoldenAvailability.Skip)
            Skip = "dngSharp golden data not found (set MIGE_DNGSHARP_ROOT, or MIGE_GOLDEN_REQUIRED=1 to fail instead)";
    }
}

/// <summary>Theory counterpart of <see cref="GoldenFactAttribute"/>.</summary>
public sealed class GoldenTheoryAttribute : TheoryAttribute
{
    public GoldenTheoryAttribute()
    {
        if (GoldenData.Availability == GoldenAvailability.Skip)
            Skip = "dngSharp golden data not found (set MIGE_DNGSHARP_ROOT, or MIGE_GOLDEN_REQUIRED=1 to fail instead)";
    }
}
