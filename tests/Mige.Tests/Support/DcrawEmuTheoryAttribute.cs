using Mige.Codecs.LibRaw;

namespace Mige.Tests.Support;

/// <summary>
/// <see cref="GoldenTheoryAttribute"/> for a test that also runs the real dcraw_emu. The tool is optional, so the test
/// is skipped without it, even with MIGE_GOLDEN_REQUIRED=1.
/// </summary>
public sealed class DcrawEmuTheoryAttribute : TheoryAttribute
{
    public DcrawEmuTheoryAttribute()
    {
        if (GoldenData.Availability == GoldenAvailability.Skip)
        {
            Skip = GoldenData.SkipReason;
            return;
        }

        try
        {
            DcrawEmuLocator.Resolve();
        }
        catch (LibRawNotAvailableException)
        {
            Skip = "dcraw_emu not found (build\\Get-LibRaw.ps1)";
        }
    }
}
