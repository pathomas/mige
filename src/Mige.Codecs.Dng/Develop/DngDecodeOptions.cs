namespace Mige.Codecs.Dng.Develop;

/// <summary>What the caller asked of a DNG render beyond the defaults.</summary>
/// <param name="ApplyXmpDevelop">Apply the Camera Raw settings Mige supports (look, exposure, crop).</param>
/// <param name="Exposure">Extra exposure in stops, added to the XMP exposure when that is applied.</param>
/// <param name="RecoverHighlights">dngSharp highlight recovery.</param>
/// <param name="LinearNegativeExposure">dngSharp linear-negative exposure mode.</param>
/// <param name="Overrides">Settings that win over the file's; supplying any enables develop processing.</param>
/// <param name="LookDirectories">Where to search for look tables; null for Camera Raw's default folders.</param>
/// <param name="Tuning">Develop coefficients; null for <see cref="DevelopTuning.Defaults"/>.</param>
/// <param name="SourceName">
/// The file's name, without folders, which seeds the film grain; null when unknown.
/// <see cref="DngImageDecoder"/> sets it for each file it decodes; a stream with no path keeps the caller's.
/// </param>
public sealed record DngDecodeOptions(
    bool ApplyXmpDevelop = false,
    double Exposure = 0.0,
    bool RecoverHighlights = false,
    bool LinearNegativeExposure = false,
    IReadOnlyDictionary<string, string>? Overrides = null,
    IReadOnlyList<string>? LookDirectories = null,
    DevelopTuning? Tuning = null,
    string? SourceName = null)
{
    public static DngDecodeOptions Default { get; } = new();

    /// <summary>True when Camera Raw settings (from the file or from <see cref="Overrides"/>) are applied.</summary>
    public bool DevelopEnabled => ApplyXmpDevelop || Overrides is not null;

    /// <summary>The coefficients a render uses: <see cref="Tuning"/>, or <see cref="DevelopTuning.Defaults"/>.</summary>
    public DevelopTuning EffectiveTuning => Tuning ?? DevelopTuning.Defaults;
}
