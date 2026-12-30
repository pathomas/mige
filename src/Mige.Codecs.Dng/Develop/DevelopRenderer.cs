using System.Diagnostics;
using System.Globalization;
using DngSharp.Dng.Sdk.Color;
using DngSharp.Dng.Sdk.Imaging;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Math;
using DngSharp.Dng.Sdk.Pixels;
using DngSharp.Dng.Sdk.Render;
using Mige.Codecs.Dng.Develop.Balance;
using Mige.Codecs.Dng.Develop.Color;
using Mige.Codecs.Dng.Develop.Detail;
using Mige.Codecs.Dng.Develop.Effects;
using Mige.Codecs.Dng.Develop.Local;
using Mige.Codecs.Dng.Develop.Tone;

namespace Mige.Codecs.Dng.Develop;

/// <summary>Turns Camera Raw settings and render options into a <see cref="DevelopPlan"/>.</summary>
public static class DevelopRenderer
{
    /// <summary>
    /// The order post-render steps run in; <see cref="Plan"/> sorts by it. The whole fixed order, so that
    /// a later step goes in at its place:
    /// <list type="number">
    /// <item>Crop (rotation included, M8)</item>
    /// <item>Per-channel point curves (M8)</item>
    /// <item>Colour noise reduction (M6)</item>
    /// <item>Luminance noise reduction (M9)</item>
    /// <item>Dehaze (M9)</item>
    /// <item>Clarity / Texture (M9)</item>
    /// <item>Local Highlights/Shadows (M9)</item>
    /// <item>Colour grading (M9)</item>
    /// <item>Sharpening (M6)</item>
    /// <item>Vignette (M9)</item>
    /// <item>Grain (M9)</item>
    /// </list>
    /// Only implemented steps are listed, so a step missing here is a failure and not a silent no-op.
    /// </summary>
    public static IReadOnlyList<Type> PostStepOrder { get; } =
    [
        typeof(CropStep),
        typeof(ChannelCurveStep),
        typeof(ColorNoiseStep),
        typeof(LuminanceNoiseStep),
        typeof(DehazeStep),
        typeof(LocalContrastStep),
        typeof(LocalToneStep),
        typeof(ColorGradeStep),
        typeof(SharpenStep),
        typeof(VignetteStep),
        typeof(GrainStep),
    ];

    public static DevelopPlan Plan(PreparedNegative negative, DevelopSettings settings, DngDecodeOptions options)
    {
        ArgumentNullException.ThrowIfNull(negative);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(options);

        bool develop = options.DevelopEnabled;
        double exposure = options.Exposure + (develop ? settings.GetDouble("Exposure2012", 0) : 0);
        // dngSharp's native render keeps white at white under a negative exposure; Camera Raw appears to move the
        // white point and bring highlights back. dngSharp's linear mode (with recovery) overcorrects
        // (docs/develop-baseline-2026-12.md, M11 Part B), so a develop render that darkens splits the exposure: the
        // share Tone.NegativeExposureLinearShare (0.65 by default, fitted in M11 Part D) is a uniform Stage 3 gain,
        // which darkens linearly, values above white included, and the rest renders natively, with recovery on.
        bool developDarkens = develop && exposure < 0;
        // Share 1 keeps dngSharp's linear mode exactly: the gain path differs from it by up to 24 codes
        // on the golden samples at -2 (its shadow ramp, highlight recovery and gain-map tables work on the scaled
        // values). The --linear-negative-exposure switch keeps the whole of it in the linear mode, and so does a
        // Stage 3 that is not Float32, which Prepare never gives.
        // So does an HDR (overrange) profile: dngSharp's render recovers highlights only in the SDR native order
        // without overrange (Stage3Renderer: recoverHighlights && native && !overrange; the GPU declines HDR
        // profiles), and both backends always render in the native order, so overrange (IsHdrOutput, the same
        // profile test BuildInputs makes) is the one case where neither share 0 nor share 1 recovers. The gain path's
        // rebuild below would then make the split leave the range the two ends span. Profile overrides are copies of
        // the camera profile and keep its dynamic range.
        double share = options.EffectiveTuning["Tone.NegativeExposureLinearShare"];
        bool renderRecovers = !DngRenderer.IsHdrOutput(negative, new RenderSettings());
        bool split = developDarkens && share < 1 && !options.LinearNegativeExposure && renderRecovers;
        if (split)
        {
            Debug.Assert(negative.Stage3.PixelType == PixelType.Float32, "Prepare gives a Float32 Stage 3");
            split = negative.Stage3.PixelType == PixelType.Float32;
        }
        double linearGain = split ? Math.Pow(2, share * exposure) : 1;
        var renderSettings = new RenderSettings
        {
            Exposure = split ? (1 - share) * exposure : exposure,
            RecoverHighlights = options.RecoverHighlights || developDarkens,
            LinearNegativeExposure = options.LinearNegativeExposure || (developDarkens && !split),
        };

        if (!develop)
        {
            return new DevelopPlan(negative, renderSettings, [], [], [], []);
        }

        var notes = new List<string>();
        var steps = new List<IPostRenderStep>();

        // Process versions before 2012 (PV2010 and older) use other sliders (Exposure, FillLight, ...),
        // which the catch-all below lists as unrecognised.
        if (settings.GetString("ProcessVersion") is { } pv && IsPre2012(pv))
        {
            notes.Add($"process version {pv.Trim()} settings (pre-2012) are not supported");
        }

        CreativeLook? look = null;
        bool curveNotFound = false; // of Camera Raw's defaults, whose look has one
        if (!settings.Packet.IsEmpty)
        {
            try
            {
                look = LookReader.FromXmp(settings.Packet.Span, options.LookDirectories ?? XmpLook.DefaultSearchDirectories);
            }
            catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
            {
                notes.Add($"look could not be read: {ex.Message}");
            }

            // A look named only by its UUID and table (Camera Raw's defaults name Adobe Color so) has its point
            // curve in the installed look preset, not in the packet.
            if (look is not null && look.ToneCurve is null)
            {
                string? uuid = settings.Structured.TryGetValue("Look", out var entry) ? entry.Fields.GetValueOrDefault("UUID") : null;
                string? table = LookParameters.Read(settings.Packet.Span).GetValueOrDefault("LookTable");
                (double X, double Y)[]? curve = null;
                bool presetsFailed = false;
                try
                {
                    curve = LookPresetCurve.Find(uuid, table, options.LookDirectories ?? XmpLook.DefaultSearchDirectories);
                }
                catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
                {
                    notes.Add($"look '{look.Name}': installed look presets could not be read: {ex.Message}");
                    presetsFailed = true;
                }

                if (curve is not null)
                {
                    look = look with { ToneCurve = curve };
                }
                else if (!presetsFailed && CameraRawDefaults.IsUnprocessedPacket(settings.Packet))
                {
                    curveNotFound = true;
                }
            }
        }

        // Grayscale (from the settings or the look) is a look-table edit, so it needs a profile to carry it.
        // A --set ConvertToGrayscale beats the look's.
        double[]? mixer = GrayscaleMix.Mixer(settings, look, settings.Packet.Span, options.Overrides);
        bool grayscale = mixer is not null && negative.Profile is not null;

        if (look is not null)
        {
            renderSettings = renderSettings with { Look = LookAmount.Apply(look, Amount(look, notes)) };
            // dngSharp leaves the curve out with an HDR profile, so installing the presets would change nothing.
            if (!CreativeLook.CurveApplies(negative, renderSettings))
            {
                if (curveNotFound || renderSettings.Look.ToneCurve?.Any(p => p.Input != p.Output) == true)
                {
                    notes.Add($"look '{look.Name}': tone curve not applied: HDR profile");
                }
            }
            else if (curveNotFound)
            {
                notes.Add($"look '{look.Name}': tone curve not found; install Camera Raw profiles or pass --look-dir");
            }

            if (look.MissingTableDigest is { } digest)
            {
                notes.Add($"look '{look.Name}': table not found (digest {digest}); install Camera Raw profiles or pass --look-dir");
            }

            // The look's grayscale and mix are applied below, with the settings'.
            var unsupported = (look.Unsupported ?? [])
                .Where(name => !grayscale || !(name == "ConvertToGrayscale" || GrayscaleMix.Names.Contains(name)))
                .ToList();
            if (unsupported.Count > 0)
            {
                notes.Add($"look '{look.Name}': not applied: {string.Join(", ", unsupported)}");
            }
        }

        // The names this plan applies; each part adds its own. The detail amounts are applied or say in a note
        // why not; their modifiers are applied with their step.
        var applied = new HashSet<string>(StringComparer.Ordinal) { "Sharpness", "ColorNoiseReduction", "Exposure2012", "CameraProfile" };

        // The tone sliders, the parametric curve and the master point curve, in the order Camera Raw draws
        // them: one curve after the profile's own, in a copy of the profile. After the look, whose settings
        // the copy is made for.
        // A share Local.ToneBlend of Highlights2012 and Shadows2012 goes to a base/detail step instead, which
        // works on the same sRGB gamma values and so has the same limits.
        var sliders = ToneSliders.Build(settings, options.EffectiveTuning, options.EffectiveTuning["Local.ToneBlend"]);
        var localTone = LocalToneStep.TryCreate(settings, options.EffectiveTuning);
        var parametric = ToneCurvePanel.Parametric(settings, options.EffectiveTuning, out string? splitProblem, out bool parametricFlattened);
        var point = ToneCurvePanel.Point(settings, MasterCurve, out string? pointProblem);
        if (pointProblem is not null) notes.Add(pointProblem);
        // Last, the SDR rendering of an HDR edit: it works on the edited tones.
        var hdr = HdrSdrCurve.Build(settings, options.EffectiveTuning);
        var toneCurve = ToneCurvePanel.Compose(sliders, parametric, point, hdr);
        if (toneCurve is not null || localTone is not null)
        {
            // The curve works on [0, 1], so it would clip an HDR render.
            string? declined = DngRenderer.IsHdrOutput(negative, renderSettings) ? "HDR profile"
                : negative.Profile is null ? "no camera profile"
                : null;
            if (declined is not null)
            {
                if (ToneSliders.IsActive(settings)) notes.Add($"tone sliders not applied: {declined}");
                if (parametric is not null || point is not null) notes.Add($"tone curve not applied: {declined}");
                if (hdr is not null) notes.Add($"HDR edit SDR curve not applied: {declined}");
            }
            else
            {
                if (toneCurve is not null)
                {
                    renderSettings = renderSettings with { ProfileOverride = ProfileToneCurve.WithGammaCurve(negative, renderSettings, toneCurve) };
                }

                if (sliders is not null) applied.UnionWith(ToneSliders.Names);
                if (hdr is not null) applied.Add(HdrSdrCurve.ModeName);
                if (localTone is not null)
                {
                    steps.Add(localTone);
                    applied.UnionWith(LocalToneStep.Names);
                }

                if (parametric is not null)
                {
                    applied.UnionWith(ToneCurvePanel.ParametricNames.Where(name => CameraRawDefaults.IsActive(settings, name)));
                    // Invalid splits fall back to 25/50/75, so the given ones are not applied.
                    if (splitProblem is null) applied.UnionWith(ToneCurvePanel.SplitNames);
                }

                if (point is not null) applied.Add(MasterCurve);
                if (splitProblem is not null) notes.Add(splitProblem);
                // The override keeps a running maximum, so a dip is not rendered as drawn.
                if (point is not null && ToneCurvePanel.Decreases(point)) notes.Add($"tone curve {MasterCurve}: decreasing parts flattened");
                if (parametricFlattened) notes.Add("parametric curve: decreasing parts flattened");
            }
        }

        // Saturation and Vibrance: one edit of the look table, in a copy of the profile. After the tone
        // override, so that one copy carries both. A table has no gamma-space placement, so HDR is fine.
        if (ColorSliders.Build(settings, options.EffectiveTuning) is { } colourEdit)
        {
            if ((renderSettings.ProfileOverride ?? negative.Profile) is null)
            {
                notes.Add("colour sliders not applied: no camera profile");
            }
            else
            {
                renderSettings = renderSettings with { ProfileOverride = LookTableBuilder.WithEdit(negative, renderSettings, colourEdit) };
                applied.UnionWith(ColorSliders.Names);
                if (DngRenderer.IsHdrOutput(negative, renderSettings)) notes.Add($"colour sliders {UncheckedOnHdr}");
            }
        }

        // HSL: one more edit of the look table, after the colour sliders', so that the copy carries all
        // of them. As in Camera Raw, it has no effect in grayscale mode, so it is skipped there and its
        // names count as applied (below).
        if (!grayscale && HslAdjust.Edit(settings, options.EffectiveTuning) is { } hslEdit)
        {
            if ((renderSettings.ProfileOverride ?? negative.Profile) is null)
            {
                notes.Add("HSL not applied: no camera profile");
            }
            else
            {
                renderSettings = renderSettings with { ProfileOverride = LookTableBuilder.WithEdit(negative, renderSettings, hslEdit) };
                // Not a --set value that is not a number: it did not go into the edit.
                applied.UnionWith(HslAdjust.Names.Where(name => settings.GetDouble(name, 0) != 0));
                if (DngRenderer.IsHdrOutput(negative, renderSettings)) notes.Add($"HSL {UncheckedOnHdr}");
            }
        }

        // Only for the sliders applied above: a declined one has its own note. Before grayscale, which marks
        // the HSL names applied without using them.
        DevelopSliders.NoteClamped(settings,
            ToneSliders.Names.Concat(ToneCurvePanel.ParametricNames).Concat(ColorSliders.Names).Concat(HslAdjust.Names)
                .Where(applied.Contains),
            notes.Add);

        // Grayscale and the B&W mix: the last edit of the look table, so that its zero saturation follows
        // the colour sliders'. The creative look's own table runs after it, but on grey it changes only value.
        if (mixer is not null)
        {
            if (!grayscale)
            {
                notes.Add("grayscale not applied: no camera profile");
            }
            else
            {
                ClampMixer(settings, mixer, notes);
                var profile = (renderSettings.ProfileOverride ?? negative.Profile)!;
                var table = profile.LookTable;
                var encoding = table?.ValueEncoding ?? ProfileTableEncoding.Linear;
                // With one value division the cell has no value of its own; mid-grey stands for it.
                const double OneValueDivision = 0.5;
                bool oneValue = (table?.ValDivisions ?? 1) == 1;
                var tuning = options.EffectiveTuning;
                renderSettings = renderSettings with
                {
                    ProfileOverride = LookTableBuilder.WithEdit(negative, renderSettings,
                        (h, s, v) => GrayscaleMix.Edit(h, s, oneValue ? OneValueDivision : v, mixer, tuning, encoding)),
                };
                if (DngRenderer.IsHdrOutput(negative, renderSettings)) notes.Add($"grayscale and the B&W mix {UncheckedOnHdr}");
                applied.Add("ConvertToGrayscale");
                applied.UnionWith(GrayscaleMix.Names);
                applied.UnionWith(HslAdjust.Names);
            }
        }

        // A crop with HasCrop=True is either applied or noted; its values are dealt with either way.
        bool cropHandled = settings.GetBool("HasCrop");
        bool angleMissed = false;
        if (cropHandled)
        {
            var crop = CropStep.TryCreate(settings, out string? problem);
            if (crop is not null) steps.Add(crop);
            if (problem is not null) notes.Add(problem);
            CropStep.ReadAngle(settings, out string? angleProblem);
            // With an unusable rectangle the problem above does not mention the angle.
            if (crop is null && angleProblem is not null) notes.Add(angleProblem);
            applied.UnionWith(["HasCrop", "CropTop", "CropLeft", "CropBottom", "CropRight"]);
            if (crop is not null && angleProblem is null) applied.Add("CropAngle");
            // An unusable angle is listed even when it is not a number.
            angleMissed = angleProblem is not null;
        }

        // The per-channel point curves work on the rendered image, at 8 or 16 bits, so no profile (HDR included) is in the way.
        if (ChannelCurveStep.TryCreate(settings, notes.Add) is { } channels)
        {
            steps.Add(channels);
            applied.UnionWith(channels.CurveNames);
        }

        // The detail steps. Noise is reduced before the crop in Camera Raw, so its radius follows the whole frame.
        var frame = negative.Stage3.Bounds;
        if (ColorNoiseStep.TryCreate(settings, options.EffectiveTuning, (int)Math.Max(frame.W, frame.H),
                note => notes.Add($"colour noise reduction: {note}")) is { } noise)
        {
            steps.Add(noise);
            applied.UnionWith(["ColorNoiseReductionDetail", "ColorNoiseReductionSmoothness"]);
        }

        if (LuminanceNoiseStep.TryCreate(settings, options.EffectiveTuning, notes) is { } luminance)
        {
            steps.Add(luminance);
            applied.UnionWith(["LuminanceSmoothing", "LuminanceNoiseReductionDetail", "LuminanceNoiseReductionContrast"]);
        }

        if (DehazeStep.TryCreate(settings, options.EffectiveTuning, notes) is { } dehaze)
        {
            steps.Add(dehaze);
            applied.Add("Dehaze");
        }

        if (LocalContrastStep.TryCreate(settings, options.EffectiveTuning, notes) is { } contrast)
        {
            steps.Add(contrast);
            applied.UnionWith(["Clarity2012", "Texture"]);
        }

        var grade = ColorGradeStep.TryCreate(settings, options.EffectiveTuning, notes, options.Overrides);
        if (grade is not null) steps.Add(grade);
        ColorGradeStep.MarkApplied(settings, options.Overrides, grade is not null, applied);

        if (SharpenStep.TryCreate(settings, options.EffectiveTuning, note => notes.Add($"sharpening: {note}")) is { } sharpen)
        {
            steps.Add(sharpen);
            applied.UnionWith(["SharpenRadius", "SharpenDetail", "SharpenEdgeMasking"]);
        }

        if (VignetteStep.TryCreate(settings, options.EffectiveTuning, notes) is { } vignette)
        {
            steps.Add(vignette);
            applied.Add("PostCropVignetteAmount");
            applied.UnionWith(VignetteStep.ModifierNames);
        }

        if (GrainStep.TryCreate(settings, options.EffectiveTuning, options.SourceName, notes) is { } grain)
        {
            steps.Add(grain);
            applied.Add("GrainAmount");
            applied.UnionWith(GrainStep.ModifierNames);
        }

        // White balance: red and blue gains on Stage 3. After every profile override, so that the camera
        // white is the rendered profile's. As Shot, or nothing to apply, keeps the negative itself.
        var balanced = negative;
        var wb = WhiteBalanceResolver.Resolve(negative, renderSettings, settings, options.Overrides, options.EffectiveTuning);
        if (wb.Target is { } target)
        {
            var profile = (renderSettings.ProfileOverride ?? negative.Profile)!; // the resolver checked it
            var (red, blue) = WhiteBalanceGains.For(profile, negative.Shared, target);
            balanced = WhiteBalanceGains.Apply(negative, profile, red, blue);
        }
        else if (wb.Note is not null)
        {
            notes.Add(wb.Note);
        }

        // The linear share of a negative exposure, with the white-balance gains. The highlights are rebuilt first,
        // as the render's recovery does at both shares 0 and 1 (RecoverHighlights is on whenever the develop
        // exposure is negative, and the split is used only where the render recovers: SDR, native order, no
        // overrange; see above): scaled first, a blown pixel would sit below the camera-white clip and recovery's
        // thresholds and render with the camera's cast (IMG_0908-HDR at share 0.75: MeanDeltaE 6.18 at share 1,
        // 17.25 without the rebuild). Channels below the saturation band are unchanged; saturated ones,
        // values above 1 included, are rebuilt as the render's recovery does at shares 0 and 1. After the gain,
        // the render's own rebuild sees the result again. It is nearly idempotent: it touches only channels
        // still above recovery's start (0.9) after the gain, and moves them towards
        // the same mean of the unsaturated channels the first rebuild used, which a rebuilt channel already
        // reaches; a rebuilt blown pixel moves at most 1 - gain towards white, neutrally (a test checks share 0.02).
        // The render's shadow ramp subtracts its black point after the gain, where it would weigh 1/gain as much as
        // in the linear mode and darken the shadows below both shares 0 and 1. A neutral offset of black * (1 - gain),
        // in camera values that the colour matrix turns into that much in every ProPhoto channel, keeps the black
        // where the linear mode puts it: gain * (x - black) + black. When the gain is below 0.5 (share * |E| above
        // 1), the offset puts a true camera black inside the ramp's rounded toe (which starts at half the black),
        // so it renders slightly above 0, at most about 1 code.
        if (linearGain != 1)
        {
            Debug.Assert(!DngRenderer.IsHdrOutput(balanced, renderSettings), "the split is used only where the render recovers");
            var white = Stage3Renderer.ResolveCameraWhite(renderSettings.ProfileOverride ?? negative.Profile, negative.Shared);
            var inputs = DngRenderer.BuildInputs(balanced, renderSettings);
            var offset = BlackOffset(inputs.CameraToXyzD50, inputs.Ramp.Black * (1 - linearGain));
            balanced = ScaleStage3(balanced, linearGain, white, offset, inPlace: !ReferenceEquals(balanced, negative));
        }

        // A preset sets the white by itself. Temperature and Tint stored next to it are part of the preset, but
        // one given with --set is not applied, so it stays listed.
        if (wb.Applied)
        {
            applied.UnionWith(WhiteBalanceNames.Where(name =>
                name == "WhiteBalance" || wb.Mode == "Custom" || options.Overrides?.ContainsKey(name) != true));
        }

        // Under a Custom white balance that is not applied, a Temperature or Tint that is present is not applied
        // either, whatever its value and whether or not the file itself says Custom (--set can imply it).
        string[] balanceMissed = wb is { Mode: "Custom", Applied: false }
            ? [.. WhiteBalanceNames.Where(name => name != "WhiteBalance" && settings.GetString(name) is not null)]
            : [];

        string[] missed = angleMissed ? [.. balanceMissed, "CropAngle"] : balanceMissed;
        var unapplied = Unapplied(settings, options.Overrides, applied, missed);
        // The SDR sliders shape the SDR rendering of an HDR edit, which the curve does without them. A --set one
        // is listed already.
        if (applied.Contains(HdrSdrCurve.ModeName))
        {
            unapplied.AddRange(HdrSdrCurve.SdrNames
                .Where(name => CameraRawDefaults.IsActive(settings, name) && !unapplied.Contains(name)));
        }

        // The camera profile: applied when it is the one rendered (or "Embedded"); its LookTable goes with it.
        if (CameraRawDefaults.IsOtherProfile(settings.GetString("CameraProfile"), negative.Profile?.Name))
        {
            unapplied.Add("CameraProfile");
        }

        return new DevelopPlan(balanced, renderSettings, steps.OrderBy(Position).ToList(), unapplied, notes, Unrecognised(settings));
    }

    // Every Stage 3 value times gain, plus offset on the first three planes, in a copy unless the negative's Stage 3
    // is already one of this plan's own. The three planes of an RGB image go through highlight recovery's rebuild
    // with the camera white first.
    private static PreparedNegative ScaleStage3(PreparedNegative n, double gain, DngVector white, double[] offset, bool inPlace)
    {
        var source = n.Stage3;
        var image = inPlace ? source : new SimpleImage(source.Bounds, source.Planes, source.PixelType);
        var from = source.Buffer;
        var to = image.Buffer;
        var area = source.Bounds;
        uint planes = source.Planes;
        bool rgb = planes == 3;
        double wr = white[0], wg = white[1], wb = white[2];
        Parallel.For((int)area.T, (int)area.B, row =>
        {
            var src = from.AsTypedSpan<float>();
            var dst = to.AsTypedSpan<float>();
            Span<double> pixel = stackalloc double[(int)planes];
            for (int col = (int)area.L; col < (int)area.R; col++)
            {
                for (uint plane = 0; plane < planes; plane++) pixel[(int)plane] = src[Index(from, row, col, plane)];
                if (rgb) HighlightRecovery.Reconstruct(ref pixel[0], ref pixel[1], ref pixel[2], wr, wg, wb);
                for (uint plane = 0; plane < planes; plane++)
                {
                    double added = rgb ? offset[plane] : 0;
                    dst[Index(to, row, col, plane)] = (float)(pixel[(int)plane] * gain + added);
                }
            }
        });

        return inPlace ? n : n.WithStage3(image);
    }

    // The camera values that the colour matrix turns into amount in every ProPhoto channel: ProPhoto's white is D50.
    private static double[] BlackOffset(DngMatrix cameraToXyzD50, double amount)
    {
        if (amount == 0 || cameraToXyzD50.Rows != 3 || cameraToXyzD50.Cols != 3) return [0, 0, 0];
        var camera = DngMatrix.Invert(cameraToXyzD50) * XyCoord.D50.ToXyz();
        return [camera[0] * amount, camera[1] * amount, camera[2] * amount];
    }

    private static int Index(PixelBuffer buffer, int row, int col, uint plane) =>
        (int)(buffer.OffsetBytes(row, col, plane) / sizeof(float));

    private static int Position(IPostRenderStep step)
    {
        for (int i = 0; i < PostStepOrder.Count; i++)
        {
            if (PostStepOrder[i] == step.GetType()) return i;
        }

        throw new InvalidOperationException($"post step {step.GetType().Name} is not in {nameof(PostStepOrder)}");
    }

    // The look's Amount, in Camera Raw's range of 0 to 2; a value that is not a number is the full look.
    internal static double Amount(CreativeLook look, List<string> notes)
    {
        double amount = double.IsFinite(look.Amount) ? look.Amount : 1;
        double clamped = Math.Clamp(amount, 0, 2);
        if (clamped != amount)
        {
            notes.Add(string.Create(CultureInfo.InvariantCulture, $"look '{look.Name}': amount {amount:G} clamped to {clamped:G}"));
        }

        return clamped;
    }

    // Clamps each mixer value to Camera Raw's range, with a note when it was outside; a top-level value that is
    // not a number is named too (the look's value, or 0, is used instead).
    private static void ClampMixer(DevelopSettings settings, double[] mixer, List<string> notes)
    {
        for (int i = 0; i < mixer.Length; i++)
        {
            string name = GrayscaleMix.Names[i];
            if (settings.GetString(name) is { } text && !settings.TryGetDouble(name, out _))
            {
                notes.Add($"grayscale: {name} '{text}' is not a number; ignored");
            }

            double clamped = Math.Clamp(mixer[i], GrayscaleMix.MixerMin, GrayscaleMix.MixerMax);
            if (clamped != mixer[i])
            {
                notes.Add(string.Create(CultureInfo.InvariantCulture, $"{name} {mixer[i]} clamped to {clamped}"));
                mixer[i] = clamped;
            }
        }
    }

    private const string MasterCurve = "ToneCurvePV2012";

    private const string UncheckedOnHdr = "on an HDR profile: applied, but not checked against Camera Raw";

    // Read by the detail steps, which apply them or say in a note why not; never unrecognised.
    private static readonly string[] DetailNames =
    [
        "Sharpness", "SharpenRadius", "SharpenDetail", "SharpenEdgeMasking",
        "ColorNoiseReduction", "ColorNoiseReductionDetail", "ColorNoiseReductionSmoothness",
    ];

    // WhiteBalanceResolver reads all three and gives one target white or none.
    private static readonly string[] WhiteBalanceNames = ["WhiteBalance", "Temperature", "Tint"];

    // Names Plan applies outside KnownSliders and OtherChecks (CameraProfile goes with LookTable).
    private static readonly HashSet<string> AppliedElsewhere = new(DetailNames, StringComparer.Ordinal)
    {
        "Exposure2012", "HasCrop", "CropTop", "CropLeft", "CropBottom", "CropRight", "Look", "CameraProfile", "LookTable",
    };

    // An inline look table, crs:Table_<digest>: the data of the look that crs:Look names. It is
    // applied with the look, and a table no look names has no effect of its own.
    private const string InlineTablePrefix = "Table_";

    // The catch-all: a crs: name, scalar or structured, present with a value that is not empty and
    // not "False", that Mige neither applies, checks, nor knows to have no effect. Ordinal order.
    private static List<string> Unrecognised(DevelopSettings settings)
    {
        bool Known(string name) => AppliedElsewhere.Contains(name) || name.StartsWith(InlineTablePrefix, StringComparison.Ordinal)
            || CameraRawDefaults.NoEffect.Contains(name)
            || CameraRawDefaults.KnownSliders.Contains(name) || CameraRawDefaults.OtherChecks.Contains(name);

        return settings.Names
            .Where(name => settings.GetString(name)!.Trim() is { Length: > 0 } value && value is not ("False" or "false"))
            .Concat(settings.Structured.Keys)
            .Where(name => !Known(name))
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    // ProcessVersion 6.7 is PV2012; anything below is an older process.
    private static bool IsPre2012(string processVersion) =>
        Version.TryParse(processVersion.Trim(), out var v) && v < new Version(6, 7);

    // Applied (the set Plan builds): Exposure2012, the tone sliders when their curve was built, HDREditMode when
    // the HDR edit's SDR curve was, the parametric (with its valid splits), master and per-channel point curve names, Saturation and Vibrance when their
    // look table was, the HSL names that went into theirs (all 24 in grayscale mode), ConvertToGrayscale and the
    // GrayMixer names when the grayscale edit was made, Sharpness and ColorNoiseReduction (their modifiers
    // with their step), the post-crop vignette, grain, colour grading, luminance noise reduction, Dehaze,
    // Clarity and Texture names, and Highlights2012 and Shadows2012 (local tone), when their step was made, the
    // white-balance names that went into the target white, the crop names when HasCrop is True, and CropAngle
    // when the crop was made with it.
    // Order: KnownSliders, then OtherChecks, then any other --set name, ordinal (Plan appends the SDR sliders of
    // an applied HDR edit, then CameraProfile). A --set name the plan does not apply is listed unless its value
    // is the one that does nothing, so an explicit override is never dropped silently. The names in missed are listed as well.
    private static List<string> Unapplied(DevelopSettings settings, IReadOnlyDictionary<string, string>? overrides,
        ISet<string> applied, string[] missed)
    {
        // A hue on a grey wheel does nothing, whatever its value.
        bool Overridden(string name) => overrides is not null && overrides.TryGetValue(name, out string? value)
            && !applied.Contains(name) && !CameraRawDefaults.IsDefaultValue(name, value)
            && !ColorGradeStep.IsHueOnGreyWheel(settings, overrides, name);

        var unapplied = CameraRawDefaults.KnownSliders.Concat(CameraRawDefaults.OtherChecks)
            .Where(name => !applied.Contains(name)
                && (missed.Contains(name) || CameraRawDefaults.IsActive(settings, name) || Overridden(name)))
            .ToList();
        if (overrides is not null)
        {
            unapplied.AddRange(overrides.Keys.Where(Overridden).Except(unapplied).Order(StringComparer.Ordinal));
        }

        return unapplied;
    }
}
