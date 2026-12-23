using DngSharp.Dng.Sdk.Render;

namespace Mige.Codecs.Dng.Develop;

/// <summary>How to render one negative: what to give dngSharp, what to do afterwards, and what was left out.</summary>
/// <param name="Unapplied">Known Camera Raw settings that are active but not applied, for the "not applied" note.</param>
/// <param name="Notes">Problems with the look, the crop or the process version, one note each.</param>
/// <param name="Unrecognised">
/// <c>crs:</c> names present with a value that Mige does not know at all (not a known slider, not one of
/// the other checks, not applied, not in <see cref="CameraRawDefaults.NoEffect"/>), in ordinal order, for
/// the "unrecognised" note.
/// </param>
public sealed record DevelopPlan(
    PreparedNegative Negative,
    RenderSettings Settings,
    IReadOnlyList<IPostRenderStep> PostSteps,
    IReadOnlyList<string> Unapplied,
    IReadOnlyList<string> Notes,
    IReadOnlyList<string> Unrecognised);
