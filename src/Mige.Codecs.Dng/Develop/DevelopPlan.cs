using DngSharp.Dng.Sdk.Render;

namespace Mige.Codecs.Dng.Develop;

/// <summary>How to render one negative: what to give dngSharp, what to do afterwards, and what was left out.</summary>
public sealed record DevelopPlan(
    PreparedNegative Negative,
    RenderSettings Settings,
    IReadOnlyList<IPostRenderStep> PostSteps,
    IReadOnlyList<string> Unapplied,
    IReadOnlyList<string> Notes);
