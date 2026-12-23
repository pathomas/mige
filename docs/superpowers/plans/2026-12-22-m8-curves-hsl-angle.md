# M8 Tone curve panel, HSL, crop angle Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Apply Camera Raw's tone curve panel (master point curve, parametric curve, per-channel point curves), the 24 HSL sliders and the crop angle, with best-guess coefficients now (Part A) and a fit against the user's exports later (Part B).

**Architecture:** The parametric and master point curves are gamma-space functions composed after M4's slider curve (sliders, then parametric, then point, as Camera Raw draws them) and handed to M4's `ProfileToneCurve.WithGammaCurve` once, so they run on either backend (hook 2). HSL is a hue-band edit composed into the profile's look table with M5's `LookTableBuilder.Compose` (hook 2); its band model is a public helper, `HueBands.Weights`, that M9's B&W mix reuses. The per-channel curves are an exact 256-entry LUT post step, `ChannelCurveStep`, at position 2 of `DevelopRenderer.PostStepOrder` (hook 4), and `CropStep` gains a bilinear rotation for `CropAngle` (hook 4, position 1). Nothing in the reference set exercises these settings, so Part B (export item 3) fits `Curve.ParametricStrength` and `Hsl.*` and verifies the crop-angle model.

Decisions this plan makes (the brief left them open):
- Parametric regions are `[0,s1]`, `[s1,s2]`, `[s2,s3]`, `[s3,1]`; each weight is a sin² rise from the previous region's centre to its own and a cos² fall to the next one's, with 0 and 1 as the outer centres. The four weights sum to 1 between the first and last centres, and the curve's end points stay fixed.
- Split points that are not `0 < s1 < s2 < s3 < 1` fall back to 25/50/75, with a note.
- A master point curve that decreases is made non-decreasing (M4's running maximum) and gets a note. The per-channel curves are exact and may decrease.
- Per-channel curves also run on HDR-profile output, because the step works on the 8-bit output whatever the profile. The master and parametric curves follow M4's HDR rule.
- HSL is applied whenever a camera profile exists, including HDR profiles, because it is a look-table edit and not part of the tone curve. The GPU declines HDR profiles and the CPU renders them.
- HSL hues are the look table's HSV hues in the profile's working space, not Camera Raw's perceptual hue. This is a hypothesis for Part B.
- Positive `CropAngle` rotates the content clockwise on screen (y down). Samples outside the image clamp to the edge, with a note. An angle outside −45…45 is noted and the crop applied straight. Both the sign and the frame are checked in Part B.
- DevelopFit groups gain family tokens `ToneCurve`, `Parametric`, `HSL`, `CropAngle` so Part B can select the exports with `--group-contains`.

**Tech Stack:** .NET 10, dngSharp 0.2.2 (`SplineSolver`, `HueSatMap`/`HsbModify`, `DngCameraProfile.CopyForEdit`, `Stage3Renderer.SrgbGamma/SrgbLinear`), M4 (`ToneSliders`, `ProfileToneCurve`), M5 (`LookTableBuilder`), M6 (`PostStepOrder`), xUnit, DevelopFit (M3).

**Spec:** `docs/superpowers/plans/2026-12-21-roadmap.md` (row M8; "Still needed from the user" item 3), `TODO.md` Focus B (slider table rows "ToneCurvePV2012 (+ Red/Green/Blue), parametric curve", "HSL", "Crop … CropAngle"; implementation order items 4 and 5), `docs/develop-baseline-2026-12.md` (the latest section is the baseline Part A must not change).

## Global Constraints

- Default output must not change: M1 golden tests pass unchanged; with `--xmp-develop` and every M8 setting at its default (or absent), the output is byte-identical to the previous milestone's.
- Never modify or write into `H:\git\dngSharp`; never run git there.
- Never silently ignore a setting: a setting leaves `DevelopPlan.Unapplied` in the same change that applies it. A case it cannot apply (HDR profile, no profile, an invalid curve or angle) stays reported and gets a note.
- The GPU must accept every hook-2 plan this milestone produces for an SDR profile with linear-encoded tables (`GpuDngRenderBackend.CanRender` true); GPU vs CPU within 2 codes.
- Coefficients live only in `DevelopTuning.Known` (no literals in the curve or HSL code).
- `dotnet build Mige.slnx`: 0 warnings. `dotnet test Mige.slnx`: all pass, including `CameraRawClosureTests`.
- Commit trailer: `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`. Never push.
- Blocked on export item 3. Part A (Tasks 1–6) runs now. Part B (Task 7) runs only when `MIGE_DEVELOP_EXPORTS` names an existing folder. Until then the parametric curve and HSL keep their best-guess defaults, the README marks them "applied, not yet fitted", and it marks the crop angle "applied, model not yet verified".

## Review Focus

- A point curve Camera Raw would never write (one point, x not strictly increasing, a value outside 0–255, text that does not parse): it is not applied, it stays reported with a note naming the curve, and it never throws. Tested in Task 1.
- An inverted or S-shaped master curve that dips: the render uses a non-decreasing version, with a note, and an inverted per-channel curve is applied exactly. Tested in Tasks 1 and 3.
- Hues across the 0°/360° seam (magenta-red): the band weights are continuous there, and a negative Red hue shift moves toward Magenta, wrapping below 0°. Tested in Task 4.
- A ±45° crop angle whose rectangle reaches outside the image: the output has the straight-crop size, the edge is clamped, a note is given and nothing throws. On an orientation-6 file the angle applies in the upright frame. Tested in Task 5.
- `--set HueAdjustmentRed=0` over an XMP value of +20 (or every HSL value 0 with a parametric curve set): there is no look-table override, and nothing is reported for HSL. Tested in Task 4.

---

## File Structure

- `src/Mige.Codecs.Dng/Develop/Tone/ToneCurvePanel.cs`: the parametric curve, point-curve parsing and curve composition.
- `src/Mige.Codecs.Dng/Develop/ChannelCurveStep.cs`: the per-channel LUT post step.
- `src/Mige.Codecs.Dng/Develop/Color/HueBands.cs`: the eight-band hue weights (shared with M9).
- `src/Mige.Codecs.Dng/Develop/Color/HslAdjust.cs`: the HSL edit for `LookTableBuilder.Compose`.
- `src/Mige.Codecs.Dng/Develop/CropStep.cs`: rotation.
- `src/Mige.Codecs.Dng/Develop/DevelopTuning.cs`: `Curve.*`, `Hsl.*`.
- `src/Mige.Codecs.Dng/Develop/DevelopRenderer.cs`: wiring, the applied set, notes.
- `tools/DevelopFit/ReferenceSet.cs`: group family tokens.
- `tests/Mige.Tests/Develop/{Tone,Color}/*`, `tests/Mige.Tests/Develop/CropStepTests.cs`, `tests/Mige.Tests/Develop/ChannelCurveStepTests.cs`: tests.

## Part A

### Task 1: Parametric and point curves

**Files:**
- Create: `src/Mige.Codecs.Dng/Develop/Tone/ToneCurvePanel.cs`
- Modify: `src/Mige.Codecs.Dng/Develop/DevelopTuning.cs`
- Test: `tests/Mige.Tests/Develop/Tone/ToneCurvePanelTests.cs`

**Interfaces:**
- Consumes: `DevelopSettings.GetDouble`, `DevelopSettings.Structured` (`StructuredSetting.Items`, each `"x, y"` in 0–255), `SplineSolver(points)`/`Evaluate`, `DevelopTuning`.
- Produces:
  - `public static readonly IReadOnlyList<string> ToneCurvePanel.ParametricNames = ["ParametricShadows", "ParametricDarks", "ParametricLights", "ParametricHighlights"]`.
  - `public static Func<double, double>? ToneCurvePanel.Parametric(DevelopSettings s, DevelopTuning t, out string? problem)`: null when all four are 0 or absent. `problem` is `"parametric curve: split points invalid, 25/50/75 used"` when the splits fall back.
  - `public static Func<double, double>? ToneCurvePanel.Point(DevelopSettings s, string name, out string? problem)`: `name` is `ToneCurvePV2012` or its `Red`/`Green`/`Blue` variant. Null when the curve is absent or the identity. Null with `problem = "tone curve <name> ignored: invalid points"` when there are fewer than 2 points, the x values are not strictly increasing, a value is outside 0–255 or not a number. Otherwise the result is `x => clamp01(spline.Evaluate(x))` on `(x/255, y/255)`, not made monotone.
  - `public static bool ToneCurvePanel.Decreases(Func<double, double> curve)`: true when, over 1025 uniform samples, some sample falls more than 1/255 below the running maximum.
  - `public static Func<double, double>? ToneCurvePanel.Compose(params Func<double, double>?[] inOrder)`: null when every entry is null, else the nulls are skipped and the rest applied first to last.
  - `DevelopTuning.Known` gains:

| Name | Default | Min | Max |
|---|---|---|---|
| `Curve.ParametricStrength` | 0.25 | 0 | 1 |

- The parametric curve. The splits are s1, s2, s3 = `ParametricShadowSplit`, `ParametricMidtoneSplit` and `ParametricHighlightSplit` divided by 100 (defaults 25/50/75). The region bounds are t = (0, s1, s2, s3, 1). The centres are m_0 = 0, m_k = (t_{k−1} + t_k)/2 for k = 1…4, and m_5 = 1. The weight of region k (1 Shadows, 2 Darks, 3 Lights, 4 Highlights) is:
  - `sin²(π/2·(x − m_{k−1})/(m_k − m_{k−1}))` on [m_{k−1}, m_k];
  - `cos²(π/2·(x − m_k)/(m_{k+1} − m_k))` on [m_k, m_{k+1}];
  - 0 elsewhere.

  Then `y = x + ParametricStrength·Σ_k (P_k/100)·w_k(x)`, clamped to [0, 1]. The result is sampled into a 4097-entry table made monotone by a running maximum, as M4's `Build` does.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public void All_zero_parametric_is_null() => Assert.Null(ToneCurvePanel.Parametric(Xmp("""crs:ParametricShadows="0" """), DevelopTuning.Defaults, out _));
[Fact] public void Parametric_shadows_lift_shadows_and_keep_the_ends() { var f = P("""crs:ParametricShadows="+100" """); Assert.True(f(0.125) > 0.125); Assert.Equal(0.0, f(0), 9); Assert.Equal(1.0, f(1), 9); Assert.Equal(0.8, f(0.8), 9); }
[Fact] public void Parametric_highlights_minus_darkens_only_the_top() { var f = P("""crs:ParametricHighlights="-100" """); Assert.True(f(0.875) < 0.875); Assert.Equal(0.3, f(0.3), 9); }
[Fact] public void Equal_regions_lift_the_middle_uniformly() { /* all four +40: f(x) - x equal (1e-9) for x in [0.125, 0.875] step 0.05 */ }
[Fact] public void Splits_move_the_regions() { /* ParametricShadowSplit=40, MidtoneSplit=60: Shadows +100 lifts f(0.2) more than with defaults */ }
[Fact] public void Invalid_splits_fall_back_with_a_problem() { /* ShadowSplit=60, MidtoneSplit=50 → same curve as defaults; problem == "parametric curve: split points invalid, 25/50/75 used" */ }
[Fact] public void Point_curve_passes_through_its_points() { var f = Pt("0, 0", "64, 96", "255, 255"); Assert.Equal(96 / 255.0, f(64 / 255.0), 6); }
[Fact] public void Identity_and_absent_point_curves_are_null() { /* "0, 0","255, 255" → null, problem null; no element → null */ }
[Theory]
[InlineData(new[] { "0, 0" })]
[InlineData(new[] { "0, 0", "128, 100", "128, 140", "255, 255" })]
[InlineData(new[] { "0, 0", "300, 255" })]
[InlineData(new[] { "0, 0", "a, b" })]
public void Invalid_point_curves_are_null_with_a_problem(string[] points) { /* Point(...) null, problem == "tone curve ToneCurvePV2012 ignored: invalid points" */ }
[Fact] public void An_inverted_curve_is_reported_as_decreasing() => Assert.True(ToneCurvePanel.Decreases(Pt("0, 255", "255, 0")));
[Fact] public void Compose_applies_in_order_and_skips_nulls() { var f = ToneCurvePanel.Compose(x => x / 2, null, x => x + 0.25)!; Assert.Equal(0.5, f(0.5), 12); Assert.Null(ToneCurvePanel.Compose(null, null)); }
```

- [ ] **Step 2: Run to verify they fail.** Run `dotnet test tests/Mige.Tests --filter ToneCurvePanelTests`.
- [ ] **Step 3: Implement.** Parse the point items with the invariant culture. Use `SplineSolver` as it is: it is native's `dng_spline_solver`, the same one Camera Raw's curves use.
- [ ] **Step 4: Run to verify they pass**, then run `dotnet test Mige.slnx`.
- [ ] **Step 5: Commit** with the message `dng: parametric and point tone curves`.

### Task 2: Compose the master curves into the profile tone curve

**Files:**
- Modify: `src/Mige.Codecs.Dng/Develop/DevelopRenderer.cs`
- Test: `tests/Mige.Tests/Develop/Tone/ToneCurveDevelopTests.cs`

**Interfaces:**
- Consumes: Task 1; M4's `ToneSliders.Build`, `ProfileToneCurve.WithGammaCurve(n, settings, gammaCurve)`, the M4 applied set and HDR rule.
- Produces: in `Plan`, M4's single `WithGammaCurve` call now takes `ToneCurvePanel.Compose(ToneSliders.Build(...), ToneCurvePanel.Parametric(...), ToneCurvePanel.Point(settings, "ToneCurvePV2012", ...))` and runs when that is not null. Branches:
  - SDR output and a profile present: the override is applied. The active `ParametricNames` and `ToneCurvePV2012` join the applied set. A `problem` from Task 1 becomes a note: an invalid point curve stays in `Unapplied`, while invalid splits are still applied. When `Decreases(point)` is true, add the note `"tone curve ToneCurvePV2012: decreasing parts flattened"`.
  - HDR output: nothing is applied, M4's note stays for M4's sliders, and when a parametric or master point curve is active the note `"tone curve not applied: HDR profile"` is added and those names stay in `Unapplied`.
  - No profile: the same, with the note `"tone curve not applied: no camera profile"`.
- Order matters: sliders, then parametric, then point. One `WithGammaCurve` call per plan, never two stacked overrides.

- [ ] **Step 1: Write the failing tests:**
  - `Point_curve_gives_an_override_and_is_not_reported`;
  - `Parametric_alone_gives_an_override_and_is_not_reported`;
  - `Identity_point_curve_and_zero_parametric_give_no_override` (`plan.Settings.ProfileOverride` null; output byte-identical to the plan without them);
  - `Point_curve_runs_after_the_sliders`: on `21_orientation_6`, with sidecars on temp copies, Shadows2012=+50 plus the point curve `0,0 / 128,64 / 255,255` renders within 1 code of a plan whose override is `WithGammaCurve(n, s, x => point(ToneSliders.Build(...)(x)))`, and differs from the reverse order by more than 2 codes somewhere;
  - `Invalid_point_curve_is_reported_with_its_note`;
  - `Decreasing_master_curve_is_applied_with_a_note`;
  - `Hdr_profile_reports_the_curve_and_notes`, built as in M4's HDR test;
  - `Gpu_accepts_and_matches_cpu_within_2_codes`: `[GpuTheory]` on `21_orientation_6` and `16_synthetic_rgbtables_background`, with a point curve, ParametricLights=+50 and the M4 median sliders; assert `CanRender` and max diff ≤ 2.
- [ ] **Step 2: Run to verify they fail.**
- [ ] **Step 3: Implement** by extending M4's applied set and HDR branch, without a second code path.
- [ ] **Step 4: Run to verify they pass**, then run `dotnet test Mige.slnx` (`CameraRawClosureTests` included).
- [ ] **Step 5: Commit** with the message `dng: apply the parametric and master point curves through the profile tone curve`.

### Task 3: Per-channel curves as a post step

**Files:**
- Create: `src/Mige.Codecs.Dng/Develop/ChannelCurveStep.cs`
- Modify: `src/Mige.Codecs.Dng/Develop/DevelopRenderer.cs` (`PostStepOrder` position 2, the applied set)
- Test: `tests/Mige.Tests/Develop/ChannelCurveStepTests.cs`

**Interfaces:**
- Consumes: `ToneCurvePanel.Point` (Task 1); `IPostRenderStep`; `DevelopRenderer.PostStepOrder` (M6).
- Produces:
  - `public sealed class ChannelCurveStep : IPostRenderStep` with `Name => "channel curves"` and `public static ChannelCurveStep? TryCreate(DevelopSettings s, Action<string> problem)`. It returns null when all three curves are null. An invalid channel curve passes its problem text to `problem` and is left as the identity. It holds three `byte[256]` LUTs, `lut[i] = (byte)Math.Round(255·f(i/255), MidpointRounding.AwayFromZero)`, with the identity for a missing curve.
  - `Apply` maps R, G and B through their LUTs into a new image (`Parallel.For` over rows), and returns the input unchanged when all three LUTs are the identity.
  - It is inserted at position 2 of `PostStepOrder`, between crop and colour noise reduction, as `typeof(ChannelCurveStep)` at index 1 of M6's `IReadOnlyList<Type>`. The valid, active `ToneCurvePV2012Red/Green/Blue` join the applied set, and invalid ones stay in `Unapplied` with their note. It applies on HDR output too (the Architecture decision).

- [ ] **Step 1: Write the failing tests:**
  - `Red_curve_changes_only_red` (in-memory 16×16 image; G and B bytes equal to the input);
  - `Lut_matches_the_spline_exactly` (each `lut[i]` equals the rounded spline value);
  - `Inverted_blue_curve_inverts_blue` (`0,255 / 255,0` → B' = 255 − B);
  - `Input_is_not_mutated`;
  - `No_active_channel_curve_gives_no_step`;
  - `Step_runs_after_crop`: the plan's `PostSteps` order is crop then channel curves;
  - `Invalid_channel_curve_is_reported_with_its_note`.
- [ ] **Step 2: Run to verify they fail.**
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run to verify they pass**, then run `dotnet test Mige.slnx`.
- [ ] **Step 5: Commit** with the message `dng: per-channel tone curves as an exact 8-bit LUT post step`.

### Task 4: HSL through the look table

**Files:**
- Create: `src/Mige.Codecs.Dng/Develop/Color/HueBands.cs`, `src/Mige.Codecs.Dng/Develop/Color/HslAdjust.cs`
- Modify: `src/Mige.Codecs.Dng/Develop/DevelopTuning.cs`, `src/Mige.Codecs.Dng/Develop/DevelopRenderer.cs`
- Test: `tests/Mige.Tests/Develop/Color/HueBandsTests.cs`, `tests/Mige.Tests/Develop/Color/HslAdjustTests.cs`, `tests/Mige.Tests/Develop/Color/HslDevelopTests.cs`

**Interfaces:**
- Consumes: `public static HueSatMap LookTableBuilder.Compose(HueSatMap? existing, Func<double hueDeg, double sat01, double val01, HueSatMap.HsbModify> edit, int hueDivisions = 90, int satDivisions = 16)` (M5). M5's placement rule is a `CopyForEdit()` of `settings.ProfileOverride ?? n.Profile` with its `LookTable` replaced and `LookTableEncoding` kept.
- Produces:
  - `public static double[] HueBands.Weights(double hueDeg)`: 8 weights in the order Red, Orange, Yellow, Green, Aqua, Blue, Purple, Magenta, summing to 1. M9's B&W mix reuses it.
  - `public static readonly IReadOnlyList<double> HueBands.Centres = [0, 30, 60, 120, 180, 240, 270, 300]` and `public static readonly IReadOnlyList<string> HueBands.Names = ["Red", "Orange", "Yellow", "Green", "Aqua", "Blue", "Purple", "Magenta"]`.
  - `public static readonly IReadOnlyList<string> HslAdjust.Names`: the 24 names `HueAdjustment<Band>`, `SaturationAdjustment<Band>`, `LuminanceAdjustment<Band>`, in that order.
  - `public static Func<double, double, double, HueSatMap.HsbModify>? HslAdjust.Edit(DevelopSettings s, DevelopTuning t)`: null when all 24 are 0 or absent.
  - `DevelopTuning.Known` gains:

| Name | Default | Min | Max |
|---|---|---|---|
| `Hsl.HueStrength` | 1 | 0 | 3 |
| `Hsl.SatStrength` | 1 | 0 | 1.5 |
| `Hsl.LumStrength` | 0.5 | 0 | 1.5 |
| `Hsl.LumSatPower` | 1 | 0 | 4 |

- Band weights. Hue h is taken mod 360 into [0, 360). With consecutive centres c_k < c_{k+1} around the circle (Magenta 300 to Red 360), u = (h − c_k)/(c_{k+1} − c_k), w_k = cos²(π/2·u), w_{k+1} = sin²(π/2·u), and all other weights 0.
- The edit at (h, sat, val), with H_k, S_k and L_k the slider values divided by 100:
  - `HueShift = Σ_k w_k·HueStrength·H_k·g_k`, where g_k is half the gap from c_k to the next centre when H_k > 0 and to the previous centre when H_k < 0 (Red: +15°, −30°).
  - `SatScale = Π_k max(0, 1 + w_k·SatStrength·S_k)`.
  - `ValScale = Π_k max(0, 1 + w_k·LumStrength·L_k·sat^LumSatPower)`.

  `val` is unused.
- Wiring in `Plan`, after M5's colour edit: when `Edit` is not null and a profile exists, take `p = (renderSettings.ProfileOverride ?? negative.Profile).CopyForEdit()`, set `p.LookTable = LookTableBuilder.Compose(p.LookTable, edit)` keeping `LookTableEncoding`, then `renderSettings = renderSettings with { ProfileOverride = p }`. The active `HslAdjust.Names` join the applied set. With no profile they stay in `Unapplied` with the note `"HSL not applied: no camera profile"`.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public void Weights_sum_to_one_everywhere() { /* h = 0, 0.5, ..., 719.5 (wraps): |Σ − 1| < 1e-12, all ≥ 0 */ }
[Fact] public void Centre_belongs_to_its_band() { /* Weights(240)[5] == 1 */ }
[Fact] public void Halfway_is_shared() { var w = HueBands.Weights(15); Assert.Equal(0.5, w[0], 12); Assert.Equal(0.5, w[1], 12); }
[Fact] public void Weights_are_continuous_across_the_seam() { /* Weights(359.999) vs Weights(0.001): each within 1e-4 */ }
[Fact] public void Red_hue_plus_moves_toward_orange_and_minus_toward_magenta() { Assert.Equal(15, E("""crs:HueAdjustmentRed="+100" """)(0, 1, 1).HueShift, 4); Assert.Equal(-30, E("""crs:HueAdjustmentRed="-100" """)(0, 1, 1).HueShift, 4); }
[Fact] public void Blue_saturation_minus_100_desaturates_blue_only() { var e = E("""crs:SaturationAdjustmentBlue="-100" """); Assert.Equal(0, e(240, 1, 1).SatScale, 6); Assert.Equal(1, e(60, 1, 1).SatScale, 6); }
[Fact] public void Luminance_leaves_greys() { var e = E("""crs:LuminanceAdjustmentAqua="-100" """); Assert.Equal(1, e(180, 0, 1).ValScale, 9); Assert.Equal(0.5, e(180, 1, 1).ValScale, 6); }
[Fact] public void All_zero_is_null() => Assert.Null(HslAdjust.Edit(Xmp("""crs:HueAdjustmentRed="0" """), DevelopTuning.Defaults));
```

  `HslDevelopTests`, with sidecars on temp golden copies:
  - `Hsl_gives_a_look_table_override_and_is_not_reported`;
  - `Zero_override_wins_over_xmp` (`--set HueAdjustmentRed=0` via `DngDecodeOptions.Overrides`, XMP +20, nothing else set: `ProfileOverride` null and `Unapplied` empty);
  - `Desaturating_every_band_gives_grey` (all 8 `SaturationAdjustment*` = −100 on `21_orientation_6`: mean of max−min channel spread < 2 codes);
  - `Hsl_composes_with_the_tone_curve_override` (point curve plus HSL: the override's `ToneCurve` is the Task 2 curve and its `LookTable` is not null);
  - `Gpu_accepts_and_matches_cpu_within_2_codes` (`[GpuTheory]`, `21_orientation_6`, Red hue +40, Blue saturation −50, Green luminance +30).
- [ ] **Step 2: Run to verify they fail.**
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run to verify they pass**, then run `dotnet test Mige.slnx`.
- [ ] **Step 5: Commit** with the message `dng: HSL sliders as hue-band look-table edits (HueBands shared)`.

### Task 5: Crop angle

**Files:**
- Modify: `src/Mige.Codecs.Dng/Develop/CropStep.cs`, `src/Mige.Codecs.Dng/Develop/DevelopRenderer.cs` (`CropAngle` leaves the reported set; fix the M2 comment that says the angle is not applied)
- Test: `tests/Mige.Tests/Develop/CropStepTests.cs` (extend; existing tests unchanged), `tests/Mige.Tests/Develop/DevelopRendererTests.cs`

**Interfaces:**
- Produces:
  - `public CropStep(double top, double left, double bottom, double right, double angleDegrees = 0)`, which throws `ArgumentOutOfRangeException` outside [−45, 45] or for NaN, and `public double AngleDegrees { get; }`.
  - `TryCreate(DevelopSettings s, out string? problem)` keeps its signature and reads `CropAngle` (absent means 0). An angle that is not a finite number in [−45, 45] gives a straight crop and `problem = "crop angle ignored: <value> is outside -45..45"`, so a non-null crop with a non-null problem is now possible. `Plan` adds the note, and `CropAngle` counts as applied only when the crop is not null and `problem` is null.
- The model (a hypothesis until Task 7). Take x0, x1, y0, y1 from M2's `Px`, w = x1 − x0, h = y1 − y0, the centre c = ((x0 + x1)/2, (y0 + y1)/2) and θ = angle·π/180. Output pixel (u, v) has the point d = (x0 + u + 0.5, y0 + v + 0.5). It samples the source at `s = c + [[cos θ, sin θ], [−sin θ, cos θ]]·(d − c)`, bilinear on pixel centres (index s − 0.5), each channel rounded to nearest, with coordinates clamped to the edge. When any output corner's s lies more than 1 px outside the image, note `"crop extends outside the rotated image; edges repeated"` once. Angle 0 (or |θ| < 1e-9) takes the existing copy path, so M2's output is byte-identical. Use `Parallel.For` over rows.

- [ ] **Step 1: Write the failing tests:**
  - `Angle_zero_is_the_straight_crop` (byte-equal to the 4-argument constructor);
  - `Angled_output_has_the_straight_crop_size` (10°);
  - `Angled_crop_samples_the_rotated_source`: a 256×256 image with R = x and G = y, a centred crop 0.25…0.75 at 30°, and every interior output pixel's (R, G) within 1 code of the formula's s. This pins the sign;
  - `Positive_angle_turns_content_clockwise`: a vertical white line through the centre comes out leaning with its top to the right for +10°;
  - `Outside_samples_clamp_and_note` (a full-frame crop at 45°: no throw, the note given once);
  - `Input_is_not_mutated`;
  - `Invalid_angle_is_noted_and_reported` (`DevelopRendererTests`: CropAngle=60 gives a straight crop step, the note, and `CropAngle` in `Unapplied`);
  - `Valid_angle_is_applied_and_not_reported`;
  - `Angle_applies_in_the_upright_frame` (decode `21_orientation_6` with HasCrop and CropAngle=5: output size equals the straight crop of the upright image).
- [ ] **Step 2: Run to verify they fail.**
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run to verify they pass.** Every existing `CropStepTests` passes unedited. Then run `dotnet test Mige.slnx`.
- [ ] **Step 5: Commit** with the message `dng: apply the crop angle (bilinear rotation about the crop centre)`.

### Task 6: Measure (no change on the reference set) and document

**Files:**
- Modify: `tools/DevelopFit/ReferenceSet.cs`, `tests/Mige.Tests/DevelopFit/ReferenceSetScanTests.cs`, `README.md` (Camera Raw section: the curve panel, HSL and crop angle move from Reported to Applied; parametric and HSL marked "applied, not yet fitted"; crop angle marked "applied, model not yet verified"), `.github/copilot-instructions.md` (hook 2: curves compose into one `WithGammaCurve` call in the order sliders, parametric, point; HSL via `LookTableBuilder.Compose`; `HueBands` is the shared band model; hook 4: `ChannelCurveStep` at `PostStepOrder` 2), `docs/develop-baseline-2026-12.md`, `TODO.md`, `docs/superpowers/plans/2026-12-21-roadmap.md`

- [ ] **Step 1: Add group family tokens.** After the `GroupNames` tokens and before `+Look`, `Group` appends:
  - `+ToneCurve` when any of the four point curves is active;
  - `+Parametric` when any `ParametricNames` value is active;
  - `+HSL` when any `HslAdjust.Names` value is active;
  - `+CropAngle` when `CropAngle` is active.

  Test: `Family_tokens_follow_the_fixed_order` (a sidecar with Shadows2012, ParametricDarks, SaturationAdjustmentRed and crs:Look gives `"Shadows2012+Parametric+HSL+Look"`).
- [ ] **Step 2: Check the premise with `[ReferenceSetFact] No_reference_file_uses_the_M8_settings`.** It counts reference files with any of these tokens and asserts 0. If it is not 0, list the files in the baseline section and drop the assertion to a report.
- [ ] **Step 3: Full-size run.** Run `DevelopFit H:\git\dngSharp\tests\testdata --out <scratch>\m8-parta`. Expected: every group identical to the latest baseline section, because the renders are byte-identical. Any difference is a bug, so stop and fix it.
- [ ] **Step 4: Record and document.** Add an "M8 Part A: tone curve panel, HSL, crop angle" section to `docs/develop-baseline-2026-12.md`: the command, "no change" per group, the tuning defaults (best guesses), and the hypotheses (HSL hue in profile HSV, crop-angle sign and frame). Tick the TODO items as "applied, not yet fitted". The roadmap row M8 links this plan. Update the README and copilot-instructions as listed above.
- [ ] **Step 5: Run `dotnet test Mige.slnx`, then commit** with the message `dng: M8 Part A docs and reference-set check`.

## Part B

### Task 7: Fit against the exports

**Precondition:** `MIGE_DEVELOP_EXPORTS` is set and names an existing folder holding export item 3 (a point curve, a parametric curve, a few HSL moves, an angled crop), plus each base's unedited export, as DNG + same-name JPEG pairs. If not, record the ledger Ruling "Part B deferred: exports not available", mark the plan complete with Part B parked, and stop.

**Files:**
- Modify: `src/Mige.Codecs.Dng/Develop/DevelopTuning.cs` (fitted defaults), `src/Mige.Codecs.Dng/Develop/CropStep.cs` (only if the angle model fails), `README.md` (drop "not yet fitted"/"not yet verified"), `docs/develop-baseline-2026-12.md`, `TODO.md`

- [ ] **Step 1: Baseline the exports.** Run `DevelopFit %MIGE_DEVELOP_EXPORTS% --out <scratch>\m8-before`. Record each case's `MeanDeltaE` and the base (unedited) exports' figures.
- [ ] **Step 2: Fit the parametric curve.** Run `DevelopFit %MIGE_DEVELOP_EXPORTS% --out <scratch>\m8-param --group-contains Parametric --sdr-only --fit Curve.ParametricStrength --proxy 4 --iterations 3`.
- [ ] **Step 3: Fit HSL.** Run `DevelopFit %MIGE_DEVELOP_EXPORTS% --out <scratch>\m8-hsl --group-contains HSL --fit Hsl.HueStrength,Hsl.SatStrength,Hsl.LumStrength,Hsl.LumSatPower --proxy 4 --iterations 3`. Set both fits' values as the `Default`s, rounded to 3 significant figures. A value on its `Min` or `Max` is widened once and refitted. If it lands on the bound again, keep it and say so.
- [ ] **Step 4: Verify the crop angle.** Each `CropAngle` case must be `Compared`, not `Skipped`: its size is within 1 px of the JPEG. Its `MeanDeltaE` must be at most its base export's + 1.0. If either fails, try the angle negated, then the fractions measured in the rotated image's bounding box. Keep the first that passes, fix `Angled_crop_samples_the_rotated_source` to match, and record which one won.
- [ ] **Step 5: Acceptance.** Run `DevelopFit %MIGE_DEVELOP_EXPORTS% --out <scratch>\m8-after` at full size. Expected:
  - each edited export's `MeanDeltaE` ≤ its base export's + 1.0, and the mean over the edited exports ≤ the base mean + 0.5;
  - the point-curve cases meet this with no fitting, and if not, the placement after the look is the suspect, recorded rather than tuned;
  - the reference set is unchanged from Task 6.
- [ ] **Step 6: Record and commit.** Add an "M8 Part B: fitted against export item 3" section to the baseline doc with the commands, the `fit.md` final values, a before/after table per case and the angle-model result. Update the README and TODO. Run `dotnet test Mige.slnx`, then commit with the message `dng: fitted parametric and HSL coefficients; crop angle verified` and both `fit.md` `--tune` lines in the body.
