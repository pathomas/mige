using System.Globalization;
using Mige.Codecs.Dng.Develop.Tone;

namespace Mige.Codecs.Dng.Develop;

/// <summary>The value at which each Camera Raw setting does nothing, and which settings Mige reports on.</summary>
public static class CameraRawDefaults
{
    private static readonly string[] Colours = ["Red", "Orange", "Yellow", "Green", "Aqua", "Blue", "Purple", "Magenta"];

    public static IReadOnlyList<string> KnownSliders { get; } = BuildKnownSliders();

    public static IReadOnlyDictionary<string, double> Defaults { get; } = BuildDefaults();

    /// <summary>
    /// Settings outside <see cref="KnownSliders"/> that <see cref="IsActive"/> also checks: a white
    /// balance other than As Shot, grayscale conversion, the point tone curves (when not the identity, invalid ones included),
    /// local corrections and retouching (when non-empty), point colour and lens blur.
    /// </summary>
    public static IReadOnlyList<string> OtherChecks { get; } =
    [
        "WhiteBalance", "ConvertToGrayscale",
        "ToneCurvePV2012", "ToneCurvePV2012Red", "ToneCurvePV2012Green", "ToneCurvePV2012Blue",
        "MaskGroupBasedCorrections", "GradientBasedCorrections", "CircularGradientBasedCorrections",
        "PaintBasedCorrections", "RetouchAreas", "RemoveAreas", "PointColors", "LensBlur",
    ];

    /// <summary>
    /// <c>crs:</c> names that change nothing on their own, so they are never reported: metadata
    /// (versions, file names, digests, profile and lens-profile identification, crop constraints) and
    /// modifiers that only shape another setting which is itself reported when active, or applied (luminance
    /// noise-reduction detail, parametric splits (applied with the parametric curve), grain size, vignette
    /// shape, defringe hue ranges, colour-grade blending and balance, the B&amp;W mix, the SDR sliders of HDR editing
    /// (listed as not applied by the plan while it applies the HDR edit's SDR curve), point-colour variance).
    /// The reference-set closure test fails on any non-default name in none of: applied, reported, this list.
    /// </summary>
    public static IReadOnlySet<string> NoEffect { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        // metadata
        "Version", "CompatibleVersion", "ProcessVersion", "RawFileName", "HasSettings", "AlreadyApplied",
        "CameraProfileDigest", "AutoToneDigest", "AutoToneDigestNoSat", "ToneCurveName2012", "UUID", "DepthMapInfo",
        "CropConstrainToUnitSquare", "CropConstrainToWarp",
        "LensProfileSetup", "LensProfileName", "LensProfileFilename", "LensProfileDigest", "LensProfileIsEmbedded",
        // modifiers of another setting, which is reported or (the parametric splits) applied
        "LuminanceNoiseReductionDetail", "LuminanceNoiseReductionContrast",
        "ParametricShadowSplit", "ParametricMidtoneSplit", "ParametricHighlightSplit",
        "ColorGradeBlending", "SplitToningBalance", "ColorGradeBalance", "GrainSize", "GrainFrequency",
        "PostCropVignetteMidpoint", "PostCropVignetteFeather", "PostCropVignetteRoundness",
        "PostCropVignetteStyle", "PostCropVignetteHighlightContrast", "OverrideLookVignette",
        "DefringePurpleHueLo", "DefringePurpleHueHi", "DefringeGreenHueLo", "DefringeGreenHueHi",
        "LensProfileDistortionScale", "LensProfileVignettingScale", "LensProfileChromaticAberrationScale",
        "HDRMaxValue", "SDRBrightness", "SDRContrast", "SDRClarity", "SDRHighlights", "SDRShadows", "SDRWhites", "SDRBlend",
        "ColorVariance", // inferred from the reference set: shapes PointColors only (default -50)
        // the B&W mix, which shapes ConvertToGrayscale only
        "GrayMixerRed", "GrayMixerOrange", "GrayMixerYellow", "GrayMixerGreen", "GrayMixerAqua", "GrayMixerBlue",
        "GrayMixerPurple", "GrayMixerMagenta",
    };

    // Camera Raw's "Adobe" raw defaults (process 15.4), as it writes them for a file it opens for the first time:
    // the Adobe Color look (named by its name, UUID and table digest only; its table and tone curve come from the
    // look directories), the detail defaults, and every other slider at 0. No top-level CameraProfile: Mige renders
    // with the file's own profile (the look's parameters still name Adobe Standard, as Camera Raw writes them). {0} holds the HDR editing
    // default of a floating-point file.
    private const string UnprocessedPacket = """
        <x:xmpmeta xmlns:x="adobe:ns:meta/">
         <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
          <rdf:Description rdf:about=""
            xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/"
           crs:ProcessVersion="15.4"
           crs:WhiteBalance="As Shot"
           crs:Exposure2012="0.00"
           crs:Contrast2012="0"
           crs:Highlights2012="0"
           crs:Shadows2012="0"
           crs:Whites2012="0"
           crs:Blacks2012="0"
           crs:Texture="0"
           crs:Clarity2012="0"
           crs:Dehaze="0"
           crs:Vibrance="0"
           crs:Saturation="0"
           crs:ParametricShadows="0"
           crs:ParametricDarks="0"
           crs:ParametricLights="0"
           crs:ParametricHighlights="0"
           crs:Sharpness="40"
           crs:SharpenRadius="+1.0"
           crs:SharpenDetail="25"
           crs:SharpenEdgeMasking="0"
           crs:LuminanceSmoothing="0"
           crs:ColorNoiseReduction="25"
           crs:ColorNoiseReductionDetail="50"
           crs:ColorNoiseReductionSmoothness="50"
           crs:HueAdjustmentRed="0"
           crs:HueAdjustmentOrange="0"
           crs:HueAdjustmentYellow="0"
           crs:HueAdjustmentGreen="0"
           crs:HueAdjustmentAqua="0"
           crs:HueAdjustmentBlue="0"
           crs:HueAdjustmentPurple="0"
           crs:HueAdjustmentMagenta="0"
           crs:SaturationAdjustmentRed="0"
           crs:SaturationAdjustmentOrange="0"
           crs:SaturationAdjustmentYellow="0"
           crs:SaturationAdjustmentGreen="0"
           crs:SaturationAdjustmentAqua="0"
           crs:SaturationAdjustmentBlue="0"
           crs:SaturationAdjustmentPurple="0"
           crs:SaturationAdjustmentMagenta="0"
           crs:LuminanceAdjustmentRed="0"
           crs:LuminanceAdjustmentOrange="0"
           crs:LuminanceAdjustmentYellow="0"
           crs:LuminanceAdjustmentGreen="0"
           crs:LuminanceAdjustmentAqua="0"
           crs:LuminanceAdjustmentBlue="0"
           crs:LuminanceAdjustmentPurple="0"
           crs:LuminanceAdjustmentMagenta="0"
           crs:SplitToningShadowHue="0"
           crs:SplitToningShadowSaturation="0"
           crs:SplitToningHighlightHue="0"
           crs:SplitToningHighlightSaturation="0"
           crs:ColorGradeMidtoneHue="0"
           crs:ColorGradeMidtoneSat="0"
           crs:ColorGradeShadowLum="0"
           crs:ColorGradeMidtoneLum="0"
           crs:ColorGradeHighlightLum="0"
           crs:ColorGradeGlobalHue="0"
           crs:ColorGradeGlobalSat="0"
           crs:ColorGradeGlobalLum="0"
           crs:AutoLateralCA="0"
           crs:LensProfileEnable="0"
           crs:LensManualDistortionAmount="0"
           crs:VignetteAmount="0"
           crs:DefringePurpleAmount="0"
           crs:DefringeGreenAmount="0"
           crs:PerspectiveUpright="0"
           crs:PerspectiveVertical="0"
           crs:PerspectiveHorizontal="0"
           crs:PerspectiveRotate="0.0"
           crs:PerspectiveAspect="0"
           crs:PerspectiveScale="100"
           crs:PerspectiveX="0.00"
           crs:PerspectiveY="0.00"
           crs:ReshapeAmount="0"
           crs:GrainAmount="0"
           crs:Glow="0"
           crs:PostCropVignetteAmount="0"
           crs:ShadowTint="0"
           crs:RedHue="0"
           crs:RedSaturation="0"
           crs:GreenHue="0"
           crs:GreenSaturation="0"
           crs:BlueHue="0"
           crs:BlueSaturation="0"{0}
           crs:ToneCurveName2012="Linear">
           <crs:Look>
            <rdf:Description
             crs:Name="Adobe Color"
             crs:Amount="1"
             crs:UUID="B952C231111CD8E0ECCF14B86BAA7077"
             crs:SupportsAmount="false"
             crs:SupportsMonochrome="false"
             crs:SupportsOutputReferred="false">
            <crs:Parameters>
             <rdf:Description
              crs:ProcessVersion="15.4"
              crs:ConvertToGrayscale="False"
              crs:CameraProfile="Adobe Standard"
              crs:LookTable="E1095149FDB39D7A057BAB208837E2E1"/>
            </crs:Parameters>
            </rdf:Description>
           </crs:Look>
          </rdf:Description>
         </rdf:RDF>
        </x:xmpmeta>
        """;

    private const string HdrEditing = """

           crs:HDREditMode="1"
           crs:HDRMaxValue="+4.00"
        """;

    private static readonly Lazy<DevelopSettings> s_unprocessed = new(() => BuildUnprocessed(hdr: false));
    private static readonly Lazy<DevelopSettings> s_unprocessedHdr = new(() => BuildUnprocessed(hdr: true));

    /// <summary>
    /// Camera Raw's default settings for a file it never processed (one whose settings have no
    /// <c>crs:ProcessVersion</c>): process 15.4, As Shot, the Adobe Color look (no top-level camera profile, so the
    /// file's own renders), Sharpness 40
    /// (radius 1.0, detail 25, masking 0), colour noise reduction 25 (detail 50, smoothness 50), a linear point
    /// curve and every other slider at 0; with <paramref name="hdr"/> (a floating-point DNG) also HDR editing,
    /// <c>HDREditMode</c> 1 with <c>HDRMaxValue</c> +4. A parsed packet, so the look is in it; built once per value.
    /// </summary>
    public static DevelopSettings Unprocessed(bool hdr) => hdr ? s_unprocessedHdr.Value : s_unprocessed.Value;

    /// <summary>
    /// True when <paramref name="packet"/> holds the bytes of the packet of <see cref="Unprocessed"/> (either
    /// value), as <see cref="DevelopSettings.Under"/> passes it on when the file has no look of its own (or a sidecar
    /// holds exactly the defaults): the look came from Camera Raw's defaults.
    /// </summary>
    public static bool IsUnprocessedPacket(ReadOnlyMemory<byte> packet) =>
        !packet.IsEmpty && (packet.Span.SequenceEqual(Unprocessed(false).Packet.Span)
                            || packet.Span.SequenceEqual(Unprocessed(true).Packet.Span));

    /// <summary>The note for a file that gets <see cref="Unprocessed"/> (the decoder adds the file name).</summary>
    public static string UnprocessedNote(bool hdr) =>
        $"no Camera Raw settings: Camera Raw defaults applied (Adobe Color, Sharpness 40, Colour NR 25{(hdr ? ", HDR editing" : "")})";

    private static DevelopSettings BuildUnprocessed(bool hdr) =>
        DevelopSettings.Parse(System.Text.Encoding.UTF8.GetBytes(
            UnprocessedPacket.Replace("{0}", hdr ? HdrEditing.TrimEnd() : "", StringComparison.Ordinal)));

    // A hue does nothing while its saturation is zero, so a hue-only setting is not active.
    private static readonly Dictionary<string, string> HueSaturation = new(StringComparer.Ordinal)
    {
        ["ColorGradeGlobalHue"] = "ColorGradeGlobalSat",
        ["ColorGradeMidtoneHue"] = "ColorGradeMidtoneSat",
        ["SplitToningShadowHue"] = "SplitToningShadowSaturation",
        ["SplitToningHighlightHue"] = "SplitToningHighlightSaturation",
        ["ColorGradeShadowHue"] = "ColorGradeShadowSat",
        ["ColorGradeHighlightHue"] = "ColorGradeHighlightSat",
    };

    /// <summary>
    /// True when <paramref name="value"/> is what <paramref name="name"/> holds when it does nothing:
    /// its number in <see cref="Defaults"/> (0 if unknown, and for Sharpness and ColorNoiseReduction; 1 for
    /// CropBottom/CropRight), False for HasCrop and ConvertToGrayscale, As Shot (trimmed, in any case) for
    /// WhiteBalance. Temperature and Tint have no such value: setting either one means a Custom white balance.
    /// Used for <c>--set</c> values.
    /// </summary>
    public static bool IsDefaultValue(string name, string value)
    {
        value = value.Trim();
        switch (name)
        {
            case "HasCrop" or "ConvertToGrayscale": return value is "False" or "false";
            case "WhiteBalance": return IsAsShot(value);
            case "Temperature" or "Tint": return false;
        }

        // Sharpness and ColorNoiseReduction do nothing at 0 (see IsActive), not at Camera Raw's default.
        double def = name is "CropBottom" or "CropRight" ? 1
            : name is "Sharpness" or "ColorNoiseReduction" ? 0
            : Defaults.GetValueOrDefault(name, 0);
        return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v == def;
    }

    /// <summary>
    /// True when <paramref name="cameraProfile"/> (the <c>crs:CameraProfile</c> value) names a profile
    /// other than the one rendered: not absent, not "Embedded", and not equal (ordinal, trimmed) to
    /// <paramref name="renderedProfileName"/>. The profile's look table (<c>LookTable</c>) goes with it and is
    /// not checked on its own.
    /// </summary>
    public static bool IsOtherProfile(string? cameraProfile, string? renderedProfileName)
    {
        if (cameraProfile is null) return false;
        string wanted = cameraProfile.Trim();
        return wanted.Length > 0 && wanted != "Embedded"
            && !string.Equals(wanted, renderedProfileName?.Trim(), StringComparison.Ordinal);
    }

    /// <summary>
    /// True when <paramref name="name"/> (a <see cref="KnownSliders"/> or <see cref="OtherChecks"/> name)
    /// is present and changes the image: a number different from its default (<c>LensProfileEnable</c> = 1; a
    /// colour-grade or split-toning hue only with its saturation non-zero; Temperature and Tint only with a white
    /// balance other than As Shot, and also when present but not a number; CropAngle only with HasCrop = True), a
    /// white balance other than As Shot, <c>ConvertToGrayscale</c> = True, a tone curve that is not the identity or
    /// not usable, a non-empty list of local corrections or retouch spots, point colours other than Camera Raw's -1
    /// placeholder, or an active lens blur.
    /// </summary>
    public static bool IsActive(DevelopSettings s, string name)
    {
        switch (name)
        {
            case "Temperature" or "Tint":
                // Only a custom white balance changes the render; the stored value of an as-shot file is not an edit.
                if (s.GetString("WhiteBalance") is not { } wb || IsAsShot(wb)) return false;
                // A stored value that is not a number stops a Custom white balance, so it is active too.
                if (s.GetString(name) is not null && !s.TryGetDouble(name, out _)) return true;
                break;
            case "CropAngle":
                // The angle belongs to the crop: without HasCrop=True there is no crop to rotate.
                if (!s.GetBool("HasCrop")) return false;
                break;
            case "LensProfileEnable":
                return s.TryGetDouble(name, out double enable) && enable == 1;
            case "WhiteBalance":
                return s.GetString(name) is { } balance && !IsAsShot(balance);
            case "ConvertToGrayscale":
                return s.GetBool(name);
            case "ToneCurvePV2012" or "ToneCurvePV2012Red" or "ToneCurvePV2012Green" or "ToneCurvePV2012Blue":
                return ToneCurvePanel.Point(s, name, out string? problem) is not null || problem is not null;
            case "MaskGroupBasedCorrections" or "GradientBasedCorrections" or "CircularGradientBasedCorrections"
                or "PaintBasedCorrections" or "RetouchAreas" or "RemoveAreas":
                return s.Structured.TryGetValue(name, out var list) && list.Items.Count > 0;
            case "PointColors":
                return s.Structured.TryGetValue(name, out var points) && !points.Items.All(IsPointColorPlaceholder);
            case "LensBlur":
                return s.Structured.TryGetValue(name, out var blur)
                    && !(blur.Fields.TryGetValue("Active", out string? active) && active is "false" or "False");
        }

        if (IsHueWithoutSaturation(s, name)) return false;

        if (!s.TryGetDouble(name, out double value)) return false;

        // Camera Raw's defaults for these two are real processing, so the value that does nothing is 0.
        double def = name is "Sharpness" or "ColorNoiseReduction" ? 0 : Defaults.GetValueOrDefault(name, 0);
        return value != def;
    }

    /// <summary>
    /// True when <paramref name="name"/> is a colour-grade or split-toning hue whose saturation is not active in
    /// <paramref name="s"/>: on a grey wheel the hue does nothing, whatever its value.
    /// </summary>
    internal static bool IsHueWithoutSaturation(DevelopSettings s, string name) =>
        HueSaturation.TryGetValue(name, out string? saturation) && !IsActive(s, saturation);

    // As WhiteBalanceResolver matches it.
    private static bool IsAsShot(string whiteBalance) =>
        string.Equals(whiteBalance.Trim(), "As Shot", StringComparison.OrdinalIgnoreCase);

    private static string[] BuildKnownSliders()
    {
        var names = new List<string>
        {
            "Exposure2012", "Contrast2012", "Highlights2012", "Shadows2012", "Whites2012", "Blacks2012",
            "Texture", "Clarity2012", "Dehaze", "Vibrance", "Saturation", "Temperature", "Tint",
        };
        foreach (string prefix in new[] { "HueAdjustment", "SaturationAdjustment", "LuminanceAdjustment" })
        {
            foreach (string colour in Colours) names.Add(prefix + colour);
        }

        names.AddRange(
        [
            "ParametricShadows", "ParametricDarks", "ParametricLights", "ParametricHighlights",
            "Sharpness", "LuminanceSmoothing", "ColorNoiseReduction",
            "PostCropVignetteAmount", "GrainAmount",
            "SplitToningShadowSaturation", "SplitToningHighlightSaturation", "ColorGradeMidtoneSat",
            "CropAngle", "LensProfileEnable", "PerspectiveRotate",
            // colour grading beyond the midtone saturation (hues need their saturation, see IsActive)
            "ColorGradeGlobalHue", "ColorGradeGlobalSat", "ColorGradeGlobalLum", "ColorGradeMidtoneHue",
            "ColorGradeShadowLum", "ColorGradeMidtoneLum", "ColorGradeHighlightLum",
            "SplitToningShadowHue", "SplitToningHighlightHue",
            // aliases of the split-toning shadow and highlight wheels
            "ColorGradeShadowHue", "ColorGradeShadowSat", "ColorGradeHighlightHue", "ColorGradeHighlightSat",
            // lens corrections and perspective
            "PerspectiveVertical", "PerspectiveHorizontal", "PerspectiveAspect", "PerspectiveScale",
            "PerspectiveX", "PerspectiveY", "PerspectiveUpright", "LensManualDistortionAmount",
            "VignetteAmount", "AutoLateralCA", "DefringePurpleAmount", "DefringeGreenAmount",
            // camera calibration
            "ShadowTint", "RedHue", "RedSaturation", "GreenHue", "GreenSaturation", "BlueHue", "BlueSaturation",
            // HDR editing (its SDR sliders only matter in this mode)
            "HDREditMode",
            // newer Camera Raw sliders, 0 in every file of the reference set (presumed to do nothing at 0)
            "Glow", "ReshapeAmount",
        ]);
        return [.. names];
    }

    private static Dictionary<string, double> BuildDefaults()
    {
        var d = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (string name in BuildKnownSliders()) d[name] = 0;

        d["Sharpness"] = 40;
        d["SharpenRadius"] = 1;
        d["SharpenDetail"] = 25;
        d["SharpenEdgeMasking"] = 0;
        d["ColorNoiseReduction"] = 25;
        d["ColorNoiseReductionDetail"] = 50;
        d["ColorNoiseReductionSmoothness"] = 50;
        d["LuminanceNoiseReductionDetail"] = 50;
        d["LuminanceNoiseReductionContrast"] = 0;
        d["ParametricShadowSplit"] = 25;
        d["ParametricMidtoneSplit"] = 50;
        d["ParametricHighlightSplit"] = 75;
        d["ColorGradeBlending"] = 50;
        d["ColorGradeBalance"] = 0;
        d["SplitToningBalance"] = 0;
        d["GrainSize"] = 25;
        d["GrainFrequency"] = 50;
        d["PostCropVignetteMidpoint"] = 50;
        d["PostCropVignetteFeather"] = 50;
        d["PostCropVignetteRoundness"] = 0;
        d["PostCropVignetteStyle"] = 1;
        d["PostCropVignetteHighlightContrast"] = 0;
        d["PerspectiveScale"] = 100;
        d["DefringePurpleHueLo"] = 30;
        d["DefringePurpleHueHi"] = 70;
        d["DefringeGreenHueLo"] = 40;
        d["DefringeGreenHueHi"] = 60;
        d["LensProfileDistortionScale"] = 100;
        d["LensProfileVignettingScale"] = 100;
        d["LensProfileChromaticAberrationScale"] = 100;
        d["ColorVariance"] = -50; // a structured one-item list; inferred from the reference set
        return d;
    }

    // Camera Raw writes an unused point-colour slot as a list of -1 values (inferred from the reference set).
    private static bool IsPointColorPlaceholder(string item) =>
        item.Split(',').All(v => double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && d == -1);
}
