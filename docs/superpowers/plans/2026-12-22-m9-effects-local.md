# M9 Effects and local adjustments Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Apply Camera Raw's post-crop vignette, grain, grayscale and B&W mix, colour grading and split toning, Clarity, Texture, Dehaze, local Highlights/Shadows and luminance noise reduction, with best-guess coefficients now (Part A), then fitted against the user's effect exports (Part B).

**Architecture:** Grayscale and the B&W mix are a look-table edit (hook 2, via M5's `LookTableBuilder.Compose` and M8's hue bands) and run on the GPU or the CPU. Every other effect is an `IPostRenderStep` (hook 4) on the 8-bit sRGB `DecodedImage` after orientation, inserted at its fixed place in M6's `DevelopRenderer.PostStepOrder`. The steps share one set of helpers: float planes, a separable Gaussian, a guided filter and size scaling. Local Highlights/Shadows splits M4's global curve: a share `Local.ToneBlend` of the two sliders moves from the curve into a base/detail step. Every coefficient is a `DevelopTuning.Known` entry. With every M9 slider at its default and `Local.ToneBlend` = 0, output is byte-identical to M8's.

Decisions this plan makes (the brief left them open):
- **Luma and chroma.** Local steps (Clarity, Texture, Dehaze refine, local tone, luminance NR, grain, colour grading) work on Rec.709 luma of the gamma-encoded values, Y = 0.2126R + 0.7152G + 0.0722B. They return a luma change ΔY that is added to each of R, G and B, then clamped, as M6's sharpening does.
- **Out-of-range values.** A value outside Camera Raw's range for its slider is clamped to the range, and a note names it (`PostCropVignetteAmount 500 clamped to 100`).
- **Grain seed.** `DngDecodeOptions` gains `string? SourceName`. The decoder sets it to `Path.GetFileName(context.SourcePath)` and DevelopFit sets it to the case's file name. The seed is FNV-1a 32-bit over the UTF-8 of `SourceName.ToLowerInvariant()`, or 0 when there is no name. The noise is counter-based (SplitMix64 of `seed·2^32 + y·W + x`), so it does not depend on thread order. It never comes from `string.GetHashCode`, which .NET randomises per process.
- **Colour-grade names.** Camera Raw writes the colour-grade shadow and highlight wheels and the balance as `SplitToning{Shadow,Highlight}{Hue,Saturation}` and `SplitToningBalance` (PV2012 colour grading reuses the split-toning names). Camera Raw writes no `ColorGrade{Shadow,Highlight}{Hue,Sat}` or `ColorGradeBalance`. The step reads the Camera Raw names, and it accepts the brief's `ColorGradeShadowHue/Sat`, `ColorGradeHighlightHue/Sat` and `ColorGradeBalance` as aliases, which win when present.
- **B&W in grayscale mode.** As Camera Raw does, M8's HSL edit is skipped when grayscale is applied. The 24 HSL names then count as applied, because they have no effect in that mode. Vibrance and Saturation still compose, but the final SatScale of 0 cancels them.
- **The look's grayscale.** A look whose `Unsupported` list holds `ConvertToGrayscale` turns grayscale on. Its mixer values are read from the look's `crs:Parameters` by a new `LookParameters.Read(packet)`, because `DevelopSettings.Structured` reads only one level deep. Top-level `GrayMixer*` values win when present. The look's `Amount` does not scale the conversion.
- **Unknown vignette style.** A Style other than 1, 2 or 3 is not applied. `PostCropVignetteAmount` stays reported, with the note `post-crop vignette not applied: unknown style <v>`.
- **Sizes.** Clarity, Texture, Dehaze, local tone and grain are scaled by `max(W,H)/6000`, applied to the rendered (cropped) image. The luminance noise reduction radius is in pixels and is not scaled, as M6 does for sharpening. A scaled radius is at least 1 px and at most `min(W,H)/2`.
- **What Part B cannot fit.** Export items 1–4 contain no grayscale, colour-grading or luminance-NR exports. Those three stay "applied, not yet fitted" after Part B, and Part B adds a fifth export item for them to the roadmap's "Still needed".

Still reported after this milestone, unchanged, each in the `Camera Raw settings not applied` note when active:
- Transform: `PerspectiveVertical`, `PerspectiveHorizontal`, `PerspectiveRotate`, `PerspectiveAspect`, `PerspectiveScale`, `PerspectiveX`, `PerspectiveY`, `PerspectiveUpright`.
- Lens: `LensProfileEnable`, `LensManualDistortionAmount`, `VignetteAmount` (the lens vignette, not the post-crop one), `AutoLateralCA`, `DefringePurpleAmount`, `DefringeGreenAmount`.
- Local corrections and retouching: `MaskGroupBasedCorrections`, `GradientBasedCorrections`, `CircularGradientBasedCorrections`, `PaintBasedCorrections`, `RetouchAreas`, `RemoveAreas`, `PointColors`, `LensBlur`.
- Calibration: `ShadowTint`, `RedHue`, `RedSaturation`, `GreenHue`, `GreenSaturation`, `BlueHue`, `BlueSaturation`.
- HDR editing: `HDREditMode`. Newer sliders: `Glow`, `ReshapeAmount`.
- Cases this plan cannot apply: grayscale with no camera profile, an unknown vignette style, local tone on HDR output.

**Tech Stack:** .NET 10, `System.Threading.Tasks.Parallel`, dngSharp 0.2.2 (`HueSatMap`, `DngCameraProfile.CopyForEdit`, `CreativeLook`, `DngRenderer.IsHdrOutput`), xUnit, DevelopFit (M3, with M6's `--objective detail`).

**Spec:** `docs/superpowers/plans/2026-12-21-roadmap.md` (row M9, and "Still needed from the user" items 1 and 4); `TODO.md` Focus B slider table (rows Highlights/Shadows phase 2; Colour grading / split toning; ConvertToGrayscale and B&W mix; Clarity2012, Texture, Dehaze; LuminanceSmoothing; PostCropVignette* and Grain*); `docs/develop-baseline-2026-12.md` (the M8 section is the baseline).

## Global Constraints

- Default output must not change: M1 golden tests pass unchanged; with `--xmp-develop` and every M9 slider at its default (or absent), and `Local.ToneBlend` at 0, the output is byte-identical to M8's.
- Never modify or write into `H:\git\dngSharp`; never run git there. Read it only with `git -C H:\git\dngSharp show v0.2.2:<path>`.
- Never silently ignore a setting: a slider that is active and not applied stays in `DevelopPlan.Unapplied` and gets a note; when applied it leaves `Unapplied` in the same change.
- The GPU must accept every grayscale plan for an SDR profile with linear-encoded tables (`GpuDngRenderBackend.CanRender` true); GPU vs CPU within 2 codes. Post steps run on the CPU after either backend.
- Coefficients live only in `DevelopTuning.Known` (no literals in the effect code). Colorimetric constants (Rec.709 and ProPhoto luminance weights) and the brief's fixed values (airlight fraction 0.1%) are named constants, not coefficients.
- An `IPostRenderStep` never mutates its input image, and it parallelises over rows with `Parallel.For`.
- `dotnet build Mige.slnx`: 0 warnings. `dotnet test Mige.slnx`: all pass, including `CameraRawClosureTests`.
- Commit trailer: `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`. Never push.

## Review Focus

- A tiny image: a crop to a few pixels, or a 1×1 proxy, goes through every M9 step with no exception and no NaN, and the radii clamp to the image. Test: `Tiny_images_pass_through_every_step` (Task 2 creates the theory; each later task adds its step).
- Values outside the slider range (`PostCropVignetteAmount=500`, `GrainSize=-5`, `Dehaze=-300`) are clamped with a note, never thrown, never ignored. Test: `ReadSlider_clamps_and_notes` (Task 1), plus `Unknown_style_is_reported` (Task 2).
- Grain is stable: the same file decoded twice, on the GPU or the CPU, or alone or in a batch, gives byte-identical grain, and two file names give different grain. Test: `Grain_is_identical_across_runs_and_backends` (Task 3).
- Grayscale on a look whose table is sRGB-encoded, or with HSL values present, is still grey (CPU fallback), and the HSL names are not reported. Test: `Grayscale_with_srgb_look_and_hsl_is_grey_and_quiet` (Task 4).
- `Local.ToneBlend` = 1 with only `Highlights2012` set gives a null global curve, but the slider is still applied locally and is not reported. Test: `Full_local_share_still_applies_and_does_not_report` (Task 8).

---

## File Structure

- `src/Mige.Codecs.Dng/Develop/Post/PostPixels.cs`: float planes, luma, ΔY application, size scaling, slider reading (Task 1).
- `src/Mige.Codecs.Dng/Develop/Detail/GaussianBlur.cs`, `Detail/GuidedFilter.cs`: M6's, created here only if M6 did not ship them (Task 1).
- `src/Mige.Codecs.Dng/Develop/Color/HueBands.cs`: M8's, created here only if absent (Task 1).
- `src/Mige.Codecs.Dng/Develop/Effects/VignetteStep.cs`, `Effects/GrainStep.cs`.
- `src/Mige.Codecs.Dng/Develop/Color/GrayscaleMix.cs`, `Color/LookParameters.cs`, `Color/ColorGradeStep.cs`.
- `src/Mige.Codecs.Dng/Develop/Local/LocalContrastStep.cs` (Clarity and Texture), `Local/DehazeStep.cs`, `Local/LocalToneStep.cs`.
- `src/Mige.Codecs.Dng/Develop/Detail/LuminanceNoiseStep.cs`.
- Modify: `DevelopRenderer.cs` (wiring, applied set, `PostStepOrder` entries), `DevelopTuning.cs`, `CameraRawDefaults.cs`, `DngDecodeOptions.cs`, `Tone/ToneSliders.cs` (M4), `DngImageDecoder.cs`, `tools/DevelopFit` (SourceName).
- Tests: `tests/Mige.Tests/Develop/Post/*`, `Develop/Effects/*`, `Develop/Color/GrayscaleMixTests.cs`, `Develop/Color/ColorGradeStepTests.cs`, `Develop/Local/*`, `Develop/Detail/LuminanceNoiseStepTests.cs`, `Develop/EffectsDevelopTests.cs` (decode level).

### Task 1: Shared post-step helpers

**Files:**
- Create: `src/Mige.Codecs.Dng/Develop/Post/PostPixels.cs`, `tests/Mige.Tests/Develop/Post/TestImages.cs`, `tests/Mige.Tests/Develop/Post/PostPixelsTests.cs`
- Create only if absent: `src/Mige.Codecs.Dng/Develop/Detail/GaussianBlur.cs`, `Detail/GuidedFilter.cs`, `Color/HueBands.cs`, with tests `Develop/Post/FilterTests.cs`

**Interfaces:**
- Consumes (from M6, introduced for sharpening and colour noise reduction):
  - `public static float[] GaussianBlur.Apply(ReadOnlySpan<float> input, int width, int height, double sigma)`: separable, edge-replicate borders, kernel half-width ⌈3σ⌉; σ ≤ 0 returns a copy (M6's exact signature).
  - `public static float[] GuidedFilter.Apply(ReadOnlySpan<float> guide, ReadOnlySpan<float> input, int width, int height, int radius, float epsilon)`: He et al.'s guided filter with box means (running sums, O(1) per pixel), windows clipped at the borders (M6's exact signature; M9 callers pass `float[]`, which converts, and cast ε to `float`).
- Consumes (from M8, for HSL): `public static double[] HueBands.Weights(double hueDeg)`: 8 weights in band order Red, Orange, Yellow, Green, Aqua, Blue, Purple, Magenta; centres 0, 30, 60, 120, 180, 240, 270 and 300°; a raised cosine between neighbouring centres; the weights sum to 1.
- **Rule for the consumed helpers:** before Step 1, search for each by class name (`class GaussianBlur`, `class GuidedFilter`, `class HueBands`).
  - If one exists, use it. If its signature differs from the above, write this plan's calls against the existing signature and record that in the task report. Never add a second one.
  - If one is missing, create it at the path above with the contract above, and add its tests to `FilterTests.cs`: `Gaussian_preserves_a_constant`, `Gaussian_sigma_1_matches_the_analytic_kernel_within_1e_4`, `Guided_filter_preserves_a_constant_and_a_hard_step_with_small_epsilon` (a 0.2→0.8 step stays within 0.01 more than 2 px from the edge at ε = 1e-4), `Guided_filter_with_large_epsilon_approaches_box_mean`, `Hue_weights_sum_to_1_every_degree`, `Hue_weight_is_1_at_each_centre`.
- Produces (`PostPixels`, static):
  - `float[] ToGamma(DecodedImage image)`: interleaved RGB in [0, 1], `byte/255f`.
  - `DecodedImage FromGamma(float[] rgb, int width, int height)`: clamp to [0, 1], `round(v·255)` away from zero.
  - `float[] Luma(float[] rgb, int width, int height)`: Rec.709 on gamma values.
  - `void AddLuma(float[] rgb, float[] deltaY)`: adds ΔY to each channel, in place on the float copy.
  - `float Linear(float gamma)` and `float Gamma(float linear)`: sRGB, the same formulas as dngSharp's `Stage3Renderer.SrgbLinear/SrgbGamma`.
  - `int ScaledRadius(double nominalAt6000, int width, int height)`: `round(nominal·max(W,H)/6000)`, clamped to [1, max(1, min(W,H)/2)].
  - `bool TryReadSlider(DevelopSettings s, string name, double min, double max, out double value, List<string> notes)`: false when absent or not a finite number; clamps to [min, max] and adds the note `"{name} {raw} clamped to {bound}"` (invariant culture).
- `TestImages` (tests): `Solid(w, h, r, g, b)`, `Ramp(w)` (w×1 grey ramp, value `round(255·x/(w−1))`), `Checker(w, h, cell, lo, hi)`, `Noise(w, h, mean, sd, seed)`, `Settings(string crsAttributes)` (a `DevelopSettings` parsed from a one-Description packet, like M4's `Xmp`).

- [ ] **Step 1: Write the failing tests**: `Gamma_round_trip_is_exact_for_every_byte`, `Luma_of_pure_green_is_0_7152`, `ScaledRadius_is_nominal_at_6000_and_half_at_3000` (`ScaledRadius(40, 6000, 4000) == 40`, `ScaledRadius(40, 3000, 2000) == 20`, `ScaledRadius(40, 30, 2) == 1`), `ReadSlider_clamps_and_notes` (`PostCropVignetteAmount="500"` with [−100, 100] gives 100 and the note `PostCropVignetteAmount 500 clamped to 100`; `"abc"` gives false and no note), plus any `FilterTests` that the rule above requires.
- [ ] **Step 2: Run to verify they fail**: `dotnet test tests/Mige.Tests --filter "PostPixelsTests|FilterTests"`.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run to verify they pass**; `dotnet test Mige.slnx`.
- [ ] **Step 5: Commit**: `dng: shared helpers for the M9 post steps`.

### Task 2: Post-crop vignette

**Files:**
- Create: `src/Mige.Codecs.Dng/Develop/Effects/VignetteStep.cs`, `tests/Mige.Tests/Develop/Effects/VignetteStepTests.cs`, `tests/Mige.Tests/Develop/Post/PostStepContractTests.cs`, `tests/Mige.Tests/Develop/EffectsDevelopTests.cs`
- Modify: `DevelopRenderer.cs`, `DevelopTuning.cs`

**Interfaces:**
- Consumes: Task 1; `DevelopRenderer.PostStepOrder` (M6); the applied set in `DevelopRenderer` (M4).
- Produces: `public static VignetteStep? VignetteStep.TryCreate(DevelopSettings s, DevelopTuning tuning, List<string> notes)`. It returns null when Amount is 0 or absent, and when the style is unknown (with the note). `Name => "post-crop vignette"`. `PostStepOrder` gains `VignetteStep` at position 10. `PostCropVignetteAmount` joins the applied set exactly when a step is created. The modifiers stay in `NoEffect`.
- Settings and ranges: Amount −100…100; Midpoint 0…100 (default 50); Roundness −100…100 (0); Feather 0…100 (50); Style 1/2/3 (default 1); HighlightContrast 0…100 (0).
- Tuning:

| Name | Default | Min | Max |
|---|---|---|---|
| `Effects.VignetteStops` | 2 | 0 | 4 |
| `Effects.VignetteMidpointBase` | 0.25 | 0 | 1 |
| `Effects.VignetteMidpointGain` | 0.9 | 0 | 2 |
| `Effects.VignetteFeatherMin` | 0.02 | 0.001 | 0.5 |
| `Effects.VignetteFeatherWidth` | 1 | 0.1 | 3 |
| `Effects.VignetteRectPower` | 6 | 0 | 20 |
| `Effects.VignetteHighlightKnee` | 0.5 | 0 | 0.95 |
| `Effects.VignettePaintStrength` | 1 | 0 | 2 |

- The mask, on the image as given (already cropped, at position 10), with a = Amount/100, m = Midpoint/100, ρ = Roundness/100, f = Feather/100, hc = HighlightContrast/100:
  1. u = (x + 0.5 − W/2)/(W/2) and v = (y + 0.5 − H/2)/(H/2).
  2. For ρ > 0, blend toward a circle: u ← u·(1 + ρ·(W/max(W,H) − 1)) and v ← v·(1 + ρ·(H/max(W,H) − 1)).
  3. p = 2 for ρ ≥ 0, and p = 2 + (−ρ)·VignetteRectPower for ρ < 0. r = (|u|^p + |v|^p)^(1/p).
  4. r0 = VignetteMidpointBase + VignetteMidpointGain·m, wd = VignetteFeatherMin + VignetteFeatherWidth·f, and M = smoothstep(r0, r0 + wd, r), with `smoothstep(e0,e1,x) = t²(3−2t)`, t = clamp((x−e0)/(e1−e0)).
- The effect, with G = 2^(VignetteStops·a·M):
  - Style 1, highlight priority. In linear light with L = Rec.709 luminance of the linear RGB, G1 = G + (1 − G)·hc·smoothstep(VignetteHighlightKnee, 1, L). Multiply RGB_lin by G1, clamp each channel to [0, 1], and re-encode.
  - Style 2, colour priority. Multiply RGB_lin by G. If max(RGB) > 1, divide all three by it, which keeps hue and saturation.
  - Style 3, paint overlay. In gamma space, c' = c + (T − c)·|a|·M·VignettePaintStrength, with T = 0 for a < 0 and T = 1 for a > 0, clamped.

- [ ] **Step 1: Write the failing tests**
  - `VignetteStepTests`: `Zero_amount_is_null`; `Negative_amount_darkens_corners_not_centre` (Solid 600×400 at 128: the corner < 128 and the centre = 128); `Positive_amount_brightens_corners`; `Higher_midpoint_leaves_more_untouched` (count of changed pixels at m = 1 < at m = 0); `Roundness_100_is_circular` (on 600×300, the pixels at 140 px right and 140 px down of the centre are equal within 1 code); `Roundness_minus_100_darkens_edges_more_evenly` (edge midpoint vs corner difference smaller than at 0); `Feather_0_is_a_hard_edge` (at most 2 px between unchanged and fully applied along a ray); `Style_1_protects_highlights` (a 250-grey corner changes less at HighlightContrast 100 than at 0); `Style_2_keeps_hue_when_brightening_a_saturated_corner` (hue of (200, 60, 40) within 2° after +100); `Style_3_moves_toward_white`; `Unknown_style_is_reported` (Style 4: null and the note `post-crop vignette not applied: unknown style 4`).
  - `PostStepContractTests`: `[Theory, MemberData(nameof(Steps))] Steps_do_not_mutate_input` (input pixel array unchanged byte for byte) and `Tiny_images_pass_through_every_step` (1×1, 2×3, 8×1: no exception, output dimensions equal). `Steps` yields an active `VignetteStep` for each style; later tasks add theirs.
  - `EffectsDevelopTests` (decode level, golden `21_orientation_1` temp copy with a sidecar, the same `Copy`/`Sidecar` pattern as `DevelopDecodeTests`): `Vignette_is_applied_and_not_reported` (`PostCropVignetteAmount="-50"`: pixels differ from without, `Unapplied` empty); `Vignette_centre_is_the_crop_centre` (with an off-centre crop, the left and right edge midpoints of the output are darkened equally within 2 codes); `Post_steps_follow_PostStepOrder` (a plan with every M9 step active lists them in `PostStepOrder` order; later tasks extend its sidecar).
- [ ] **Step 2: Run to verify they fail.**
- [ ] **Step 3: Implement**; add the tuning rows.
- [ ] **Step 4: Run to verify they pass**; `dotnet test Mige.slnx`.
- [ ] **Step 5: Commit**: `dng: post-crop vignette (highlight priority, colour priority, paint overlay)`.

### Task 3: Grain

**Files:**
- Create: `src/Mige.Codecs.Dng/Develop/Effects/GrainStep.cs`, `tests/Mige.Tests/Develop/Effects/GrainStepTests.cs`
- Modify: `DngDecodeOptions.cs` (`string? SourceName = null`, last parameter), `DngImageDecoder.cs` (sets it per file), `tools/DevelopFit` runner (sets it per case), `DevelopRenderer.cs`, `DevelopTuning.cs`, `PostStepContractTests.cs`, `EffectsDevelopTests.cs`

**Interfaces:**
- Consumes: Task 1.
- Produces:
  - `public static GrainStep? GrainStep.TryCreate(DevelopSettings s, DevelopTuning tuning, string? sourceName, List<string> notes)`: null when GrainAmount is 0 or absent. `Name => "grain"`.
  - `public static uint GrainStep.Seed(string? sourceName)`: the FNV-1a seed from the Architecture.
  - `PostStepOrder` gains `GrainStep` at position 11. `GrainAmount` joins the applied set; `GrainSize` and `GrainFrequency` stay in `NoEffect`.
- Settings: GrainAmount 0…100; GrainSize 0…100 (default 25); GrainFrequency 0…100 (default 50, roughness).
- Tuning:

| Name | Default | Min | Max |
|---|---|---|---|
| `Effects.GrainStrength` | 0.08 | 0 | 0.5 |
| `Effects.GrainSizeBase` | 0.5 | 0.1 | 3 |
| `Effects.GrainSizeGain` | 2.5 | 0 | 10 |
| `Effects.GrainRoughRatio` | 0.35 | 0.1 | 1 |
| `Effects.GrainMidtonePower` | 1 | 0 | 4 |

- The grain, with amount g = GrainAmount/100 and roughness q = GrainFrequency/100:
  1. n0(x, y) is a standard normal by Box–Muller from two uniforms. They are the two halves of SplitMix64(seed·2^32 + y·W + x), mapped to (0, 1].
  2. σ = max(0.3, (GrainSizeBase + GrainSizeGain·GrainSize/100)·max(W,H)/6000).
  3. n = (1 − q)·G_σ(n0) + q·G_{σ·GrainRoughRatio}(n0), divided by its standard deviation over the image (no division when that is 0).
  4. ΔY = GrainStrength·g·n·(4Y(1−Y))^GrainMidtonePower, applied with `AddLuma`.

- [ ] **Step 1: Write the failing tests**
  - `Zero_amount_is_null`.
  - `Same_name_same_grain_and_different_name_different_grain`: byte-equal for the same name, and different for "a.dng" and "b.dng".
  - `Seed_is_fixed`: `Seed("IMG_0001.dng") == Seed("img_0001.DNG")`, and the value equals the FNV-1a constant computed by hand in the test.
  - `Mean_is_preserved`: on Solid 512×512 at 128 with amount 50, the mean is within 0.5 code.
  - `Black_and_white_are_untouched`: 0 and 255 stay exactly.
  - `Larger_size_is_smoother`: the mean |horizontal neighbour difference| at GrainSize 100 is below the value at GrainSize 0.
  - `Higher_roughness_is_rougher`.
  - `Grain_is_identical_across_runs_and_backends`: decode level, `GrainAmount="40"`. Two CPU decodes, through two decoder instances, are byte-equal. A batch of two files (`Mige.Cli` batch path or two `Decode` calls on one decoder) gives each file the same bytes as decoding it alone. Under `[GpuTheory]`, the GPU decode with grain is within 3 codes of the CPU decode with grain (2 for the render, 1 for rounding). The noise field does not depend on the backend, because the step sees only `SourceName` and the pixel coordinates.
  - Add `GrainStep` to `PostStepContractTests.Steps`.
- [ ] **Step 2: Run to verify they fail.**
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run to verify they pass**; `dotnet test Mige.slnx`.
- [ ] **Step 5: Commit**: `dng: deterministic film grain seeded from the file name`.

### Task 4: Grayscale and B&W mix (hook 2, GPU)

**Files:**
- Create: `src/Mige.Codecs.Dng/Develop/Color/GrayscaleMix.cs`, `Color/LookParameters.cs`, `tests/Mige.Tests/Develop/Color/GrayscaleMixTests.cs`
- Modify: `DevelopRenderer.cs` (compose after M5 and M8; the look note filters `ConvertToGrayscale` and `GrayMixer*` when applied; HSL skipped in grayscale mode), `CameraRawDefaults.cs` (`GrayMixerRed`…`GrayMixerMagenta` added to `NoEffect` as modifiers of `ConvertToGrayscale`), `DevelopTuning.cs`, `EffectsDevelopTests.cs`

**Interfaces:**
- Consumes: `LookTableBuilder.Compose(HueSatMap? existing, Func<double, double, double, HueSatMap.HsbModify> edit, int hueDivisions = 90, int satDivisions = 16)` (M5); `HueBands.Weights` (M8, or Task 1); `DngCameraProfile.CopyForEdit()`, `LookTable`, `LookTableEncoding`.
- Produces:
  - `public static IReadOnlyDictionary<string, string> LookParameters.Read(ReadOnlySpan<byte> packet)`: the `crs:` fields (attributes and leaf elements) of `crs:Look/…/crs:Parameters`, or empty when there is no look or the packet is broken.
  - `public static double[]? GrayscaleMix.Mixer(DevelopSettings s, CreativeLook? look, ReadOnlySpan<byte> packet)`: the 8 mixer values (−200…200, clamped with a note by the caller) when grayscale is on (`crs:ConvertToGrayscale` True, or the look's `Unsupported` holds `ConvertToGrayscale`), else null. Per colour, the top-level `GrayMixer<colour>` wins, then the look's parameter, then 0.
  - `public static HueSatMap.HsbModify GrayscaleMix.Edit(double hueDeg, double sat01, double val01, double[] mixer, DevelopTuning tuning, ProfileTableEncoding encoding)`.
  - In `Plan`, after M5's and M8's look-table edits: when `Mixer` is not null and a profile exists, set `ProfileOverride` to a `CopyForEdit` of `settings.ProfileOverride ?? n.Profile`. Its `LookTable` is `Compose(that profile's LookTable, Edit…)`, and the profile's `LookTableEncoding` is kept. `ConvertToGrayscale` and the eight `GrayMixer*` then join the applied set, and so do the 24 HSL names, whose edit M8 skips in this mode. With no profile, nothing is applied, `ConvertToGrayscale` stays reported, and the note is `grayscale not applied: no camera profile`.
- Tuning:

| Name | Default | Min | Max |
|---|---|---|---|
| `Bw.MixStrength` | 1 | 0 | 3 |
| `Bw.MixSatPower` | 1 | 0 | 3 |

- The edit (table space is linear ProPhoto HSV; the hue is in degrees; the mixer values are divided by 100):
  1. Yrel(h, s) = ProPhoto luminance of the HSV colour (h, s, 1), with weights (0.2880402, 0.7118741, 0.0000857).
  2. k = Yrel·(1 + Bw.MixStrength·s^Bw.MixSatPower·Σ_i w_i(h)·M_i), floored at 0.
  3. For a linear encoding, `HsbModify(0, 0, k)`. For an sRGB encoding, ValScale = SrgbGamma(k·SrgbLinear(v_c))/v_c at the cell's value v_c, with v_c = 0.5 when the table has one value division.
  At s = 0, k = 1 and SatScale = 0, so greys are unchanged.
- Known limitation, to state in the README: the creative look's own table runs after this one. On grey input it can change only value, so the result stays grey.

- [ ] **Step 1: Write the failing tests**
  - `Greys_are_unchanged` (`Edit(h, 0, v, …)` gives (0, 0, 1) for any h).
  - `Mix_zero_is_prophoto_luminance` (`Edit(0, 1, 1, zeros)` ValScale 0.2880 ± 1e-3; `Edit(120, 1, 1, zeros)` 0.7119 ± 1e-3).
  - `Red_mix_raises_red` (the ValScale at h = 0, s = 1 with Red +100 is above the value with 0).
  - `LookParameters_reads_nested_parameters` (a packet with `crs:Look/crs:Parameters` holding `ConvertToGrayscale="True" GrayMixerRed="+20"`).
  - Decode level:
    - `Grayscale_render_is_grey` (`ConvertToGrayscale="True"`: max channel spread ≤ 2 codes over every pixel).
    - `GrayMixer_red_brightens_red_areas` (the mean output over the pixels that are red in the colour render is higher with `GrayMixerRed="+100"`).
    - `GrayMixer_without_grayscale_is_not_reported` (not in `Unapplied`, not in `Unrecognised`).
    - `Look_grayscale_is_applied_and_left_out_of_the_look_note`.
    - `Grayscale_with_srgb_look_and_hsl_is_grey_and_quiet` (a profile copy with `LookTableEncoding` sRGB, plus `HueAdjustmentRed="+40"`: grey ≤ 2 codes, `Unapplied` empty, `gpu.CanRender` false is fine).
    - `Grayscale_without_profile_is_reported`.
    - `[GpuTheory] Grayscale_gpu_matches_cpu_within_2_codes` (`21_orientation_6`, ConvertToGrayscale plus `GrayMixerBlue="-40"`; asserts `gpu.CanRender(prepared, plan.Settings)`).
- [ ] **Step 2: Run to verify they fail.**
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run to verify they pass**; `dotnet test Mige.slnx`. `CameraRawClosureTests` must pass.
- [ ] **Step 5: Commit**: `dng: grayscale and B&W mix as a look-table edit on GPU and CPU`.

### Task 5: Colour grading and split toning

**Files:**
- Create: `src/Mige.Codecs.Dng/Develop/Color/ColorGradeStep.cs`, `tests/Mige.Tests/Develop/Color/ColorGradeStepTests.cs`
- Modify: `DevelopRenderer.cs`, `CameraRawDefaults.cs` (the aliases: `ColorGradeShadowHue`, `ColorGradeShadowSat`, `ColorGradeHighlightHue` and `ColorGradeHighlightSat` join `KnownSliders`, with the two hues paired with their saturations in the hue-only rule; `ColorGradeBalance` joins `NoEffect` beside `SplitToningBalance`), `DevelopTuning.cs`, `PostStepContractTests.cs`, `EffectsDevelopTests.cs`

**Interfaces:**
- Produces: `public static ColorGradeStep? ColorGradeStep.TryCreate(DevelopSettings s, DevelopTuning tuning, List<string> notes)`: null when every zone has saturation 0 and lum 0. `Name => "colour grading"`. `PostStepOrder` gains it at position 8. Applied when a step is created: `SplitToningShadowHue`, `SplitToningShadowSaturation`, `SplitToningHighlightHue`, `SplitToningHighlightSaturation`, `ColorGradeMidtoneHue`, `ColorGradeMidtoneSat`, `ColorGradeGlobalHue`, `ColorGradeGlobalSat`, `ColorGradeShadowLum`, `ColorGradeMidtoneLum`, `ColorGradeHighlightLum`, `ColorGradeGlobalLum`, and the four aliases.
- Zones z ∈ {shadow, midtone, highlight, global}. Each has a hue H_z (0…360), a saturation S_z (0…100) and a lum L_z (−100…100). The shadow zone reads `ColorGradeShadowHue/Sat`, else `SplitToningShadowHue/Saturation`, and the highlight zone likewise. The balance b = (`ColorGradeBalance`, else `SplitToningBalance`)/100. The blending β = `ColorGradeBlending`/100, default 0.5.
- Tuning:

| Name | Default | Min | Max |
|---|---|---|---|
| `Grade.TintStrength` | 0.15 | 0 | 0.5 |
| `Grade.LumStrength` | 0.15 | 0 | 0.5 |
| `Grade.BalanceShift` | 0.6 | 0 | 1 |
| `Grade.BlendingPower` | 2 | 0 | 6 |

- The step, in gamma space, with Y = luma:
  1. p = clamp(0.5 − 0.5·BalanceShift·b, 0.05, 0.95).
  2. L_s = 1 − smoothstep(0, p, Y), L_h = smoothstep(p, 1, Y), and L_m = 1 − L_s − L_h.
  3. γ = 2^(BlendingPower·(0.5 − β)). The weights are w_s = L_s^γ, w_m = L_m^γ, w_h = L_h^γ and w_g = 1.
  4. The unit chroma vector ĉ(H) = c/|c|, with c = hsv(H, 1, 1) − Y709(hsv(H, 1, 1)) in gamma RGB.
  5. RGB' = clamp(RGB + Σ_z w_z·(TintStrength·S_z/100·ĉ(H_z) + LumStrength·L_z/100)).
  The hue-only rule holds by construction, since S_z = 0 contributes nothing. It also holds in `IsActive` (M2) and in `TryCreate`: a hue with no saturation and no lum creates no step.

- [ ] **Step 1: Write the failing tests** (on `TestImages.Ramp(256)`, plus one decode-level test)
  - `Hue_without_saturation_is_inactive` (null, and not reported at decode level).
  - `Shadow_tint_tints_darks_and_leaves_white` (shadow hue 240, sat 100: at x = 0.15, B > R; at 255, unchanged).
  - `Highlight_tint_leaves_black`.
  - `Midtone_lum_raises_mid_greys_most` (the change at 128 is above the changes at 20 and 235).
  - `Positive_balance_widens_highlights` (the highlight weight at Y = 0.4 is larger at b = +1 than at 0).
  - `Low_blending_narrows_the_midtones` (the midtone weight at Y = 0.2 is smaller at β = 0 than at β = 1).
  - `Global_lum_moves_everything_but_clamps`.
  - `Aliases_win_over_split_toning_names` (both present with different values: the output equals the one with only the alias).
  - `Split_toning_alone_is_applied_and_not_reported` (decode level).
  - Add the step to `PostStepContractTests.Steps`.
- [ ] **Step 2: Run to verify they fail.**
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run to verify they pass**; `dotnet test Mige.slnx`.
- [ ] **Step 5: Commit**: `dng: colour grading and split toning by luminance zone`.

### Task 6: Clarity and Texture

**Files:**
- Create: `src/Mige.Codecs.Dng/Develop/Local/LocalContrastStep.cs`, `tests/Mige.Tests/Develop/Local/LocalContrastStepTests.cs`
- Modify: `DevelopRenderer.cs`, `DevelopTuning.cs`, `PostStepContractTests.cs`, `EffectsDevelopTests.cs`

**Interfaces:**
- Produces: `public static LocalContrastStep? LocalContrastStep.TryCreate(DevelopSettings s, DevelopTuning tuning, List<string> notes)`: null when `Clarity2012` and `Texture` are both 0. `Name => "clarity and texture"`. `PostStepOrder` gains it at position 6. `Clarity2012` and `Texture` (each −100…100) join the applied set.
- Tuning:

| Name | Default | Min | Max |
|---|---|---|---|
| `Local.ClarityRadius` | 40 | 5 | 200 |
| `Local.ClarityEpsilon` | 0.01 | 0.0001 | 0.1 |
| `Local.ClarityStrength` | 0.8 | 0 | 3 |
| `Local.ClarityMidtonePower` | 1 | 0 | 4 |
| `Local.TextureRadius` | 4 | 1 | 20 |
| `Local.TextureEpsilon` | 0.001 | 0.00001 | 0.05 |
| `Local.TextureStrength` | 1 | 0 | 3 |
| `Local.TextureFloor` | 0.005 | 0 | 0.05 |

- The step, on luma Y, with t = Texture/100 and c = Clarity2012/100; both radii are `ScaledRadius`:
  1. Texture: D_t = Y − GF(Y, Y, r_t, TextureEpsilon). rms = sqrt(G_{r_t}(D_t²)), using `GaussianBlur` with σ = r_t. s = smoothstep(TextureFloor, 2·TextureFloor, rms) for t > 0, else 1. ΔY_t = max(TextureStrength·t, −1)·D_t·s.
  2. Clarity on Y1 = Y + ΔY_t: D_c = Y1 − GF(Y1, Y1, r_c, ClarityEpsilon). ΔY_c = max(ClarityStrength·c, −1)·D_c·(4·Y1·(1 − Y1))^ClarityMidtonePower.
  3. `AddLuma(ΔY_t + ΔY_c)`.

- [ ] **Step 1: Write the failing tests**
  - `Both_zero_is_null`.
  - `Positive_clarity_raises_local_contrast` (a mid-grey sine with a 200 px period on 1200×200: std up).
  - `Negative_clarity_lowers_it`.
  - `Clarity_leaves_black_and_white`.
  - `Clarity_halo_at_a_hard_edge_is_small` (a 0.2→0.8 step at +100: overshoot ≤ 6 codes beyond 3 px from the edge).
  - `Texture_skips_flat_areas` (Solid 128 with ±1-code noise, +100: every pixel within 1 code).
  - `Texture_boosts_a_fine_checker` (cell 3 px, lo 110, hi 146: std up).
  - `Radius_scales_with_image_size` (at 3000 px wide, the effective radius is half the 6000 px one: check through `ScaledRadius` in the step's diagnostic property `int ClarityRadiusPx`).
  - Add the step to `PostStepContractTests.Steps`.
- [ ] **Step 2: Run to verify they fail.**
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run to verify they pass**; `dotnet test Mige.slnx`.
- [ ] **Step 5: Commit**: `dng: Clarity and Texture by guided-filter base/detail split`.

### Task 7: Dehaze

**Files:**
- Create: `src/Mige.Codecs.Dng/Develop/Local/DehazeStep.cs`, `tests/Mige.Tests/Develop/Local/DehazeStepTests.cs`
- Modify: `DevelopRenderer.cs`, `DevelopTuning.cs`, `PostStepContractTests.cs`, `EffectsDevelopTests.cs`

**Interfaces:**
- Produces: `public static DehazeStep? DehazeStep.TryCreate(DevelopSettings s, DevelopTuning tuning, List<string> notes)`: null at 0. `Name => "dehaze"`. `public static (float R, float G, float B) DehazeStep.EstimateAirlight(float[] rgb, float[] dark, int width, int height)`. `PostStepOrder` gains it at position 5. `Dehaze` (−100…100) joins the applied set.
- Tuning (the airlight fraction 0.001 is the brief's fixed value, a named constant):

| Name | Default | Min | Max |
|---|---|---|---|
| `Local.DehazePatch` | 15 | 3 | 61 |
| `Local.DehazeOmega` | 0.95 | 0 | 1 |
| `Local.DehazeMinTransmission` | 0.1 | 0.01 | 0.5 |
| `Local.DehazeRefineRadius` | 30 | 4 | 120 |
| `Local.DehazeEpsilon` | 0.001 | 0.00001 | 0.1 |
| `Local.DehazeHazeStrength` | 0.6 | 0 | 1 |

- The step, in gamma RGB I, with a = Dehaze/100:
  1. The patch radius is ρ = `ScaledRadius(DehazePatch/2)`. dark(x) = min over the (2ρ+1)² patch of min_c I_c, a separable sliding minimum.
  2. A = the per-channel mean of I over the pixels whose dark value is in the top 0.1% (at least 1 pixel, ties by index). Each channel is floored at 0.05.
  3. a > 0:
     - ω = DehazeOmega·a.
     - d̃ = the patch minimum of min_c(I_c/A_c).
     - t = 1 − ω·d̃, refined by GF(Y, t, `ScaledRadius(DehazeRefineRadius)`, DehazeEpsilon) and clamped to [DehazeMinTransmission, 1].
     - J_c = (I_c − A_c)/t + A_c.
  4. a < 0: J = I + DehazeHazeStrength·|a|·(A − I).
  5. Clamp to [0, 1].

- [ ] **Step 1: Write the failing tests**
  - `Zero_is_null`.
  - `Airlight_is_the_brightest_dark_channel` (a 100×100 image, one 3×3 patch at (230, 235, 240) over a 60-grey field: A within 1/255 of that patch).
  - `Dehaze_recovers_a_synthetic_haze` (J = `Checker(200, 200, 10, 40, 200)`, I = 0.6·J + 0.4·0.9: the mean |out − J| at +100 is below the mean |I − J|).
  - `Negative_moves_toward_airlight` (the mean |out − A| is below the mean |I − A|).
  - `Uniform_image_has_no_nan_and_moves_at_most_the_expected_amount`.
  - Add the step to `PostStepContractTests.Steps`.
- [ ] **Step 2: Run to verify they fail.**
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run to verify they pass**; `dotnet test Mige.slnx`.
- [ ] **Step 5: Commit**: `dng: Dehaze by dark-channel prior with guided-filter refinement`.

### Task 8: Local Highlights/Shadows (PV2012 phase 2)

**Files:**
- Create: `src/Mige.Codecs.Dng/Develop/Local/LocalToneStep.cs`, `tests/Mige.Tests/Develop/Local/LocalToneStepTests.cs`
- Modify: `src/Mige.Codecs.Dng/Develop/Tone/ToneSliders.cs` (M4), `DevelopRenderer.cs`, `DevelopTuning.cs`, `PostStepContractTests.cs`, `EffectsDevelopTests.cs`

**Interfaces:**
- Consumes: `ToneSliders.Build(DevelopSettings, DevelopTuning)` and `Tone.HighlightsStrength`, `Tone.HighlightsStart`, `Tone.ShadowsStrength`, `Tone.ShadowsEnd`, and M4's `bump(x, a, e) = sin²(π·(x−a)/(e−a))` (M4).
- Produces:
  - `public static Func<double, double>? ToneSliders.Build(DevelopSettings settings, DevelopTuning tuning, double localShare)`: M4's curve with the Shadows term (step 3) and the Highlights term (step 4) multiplied by (1 − localShare). The existing two-argument overload calls it with 0, so M4's behaviour and tests are unchanged. It returns null when every term is 0 after scaling.
  - `public static LocalToneStep? LocalToneStep.TryCreate(DevelopSettings s, DevelopTuning tuning)`: null when `Local.ToneBlend` is 0 or both sliders are 0. `Name => "local highlights and shadows"`. `PostStepOrder` gains it at position 7.
- **The rule in `Plan`.** Let t = `tuning["Local.ToneBlend"]`. When M4's conditions for applying the tone sliders hold (SDR output, a profile present):
  - Build the global curve with `localShare = t`.
  - Add `LocalToneStep` when t > 0 and Highlights2012 or Shadows2012 is non-zero.
  - Highlights2012 and Shadows2012 count as applied when either part applies them, so they are applied even when the curve is null.
  When M4's conditions fail (HDR, no profile), neither part applies. M4's note and reporting are unchanged, and no step is created.
- Tuning:

| Name | Default | Min | Max |
|---|---|---|---|
| `Local.ToneBlend` | 0 | 0 | 1 |
| `Local.ToneRadius` | 60 | 5 | 300 |
| `Local.ToneEpsilon` | 0.01 | 0.0001 | 0.2 |

- The step, on luma Y, with h = Highlights2012/100, s = Shadows2012/100 and t = ToneBlend:
  1. B = GF(Y, Y, `ScaledRadius(ToneRadius)`, ToneEpsilon).
  2. ΔB = t·(ShadowsStrength·s·bump(B, 0, ShadowsEnd) + HighlightsStrength·h·bump(B, HighlightsStart, 1)).
  3. `AddLuma(ΔB)`: the detail Y − B is carried unchanged.
  The global curve and this step both work on output sRGB gamma values (M4's curve is composed after the profile's base curve), so the shares add up to the M4 effect on flat regions.

- [ ] **Step 1: Write the failing tests**
  - `Blend_0_is_M4_exactly` (decode level: the plan's `ProfileOverride.ToneCurve` is pointwise equal to the M4 one, no `LocalToneStep`, and the pixels are byte-equal to M8).
  - `Local_share_scales_the_global_terms` (`Build(s, t, 0.5)` at x = 0.25 with Shadows +100 lifts half as much as `Build(s, t, 0)`, within 1e-6).
  - `Full_local_share_still_applies_and_does_not_report` (`Local.ToneBlend=1`, only `Highlights2012="-60"`: curve null, a `LocalToneStep` present, `Unapplied` empty).
  - `Local_shadows_lift_a_dark_region_and_keep_its_detail` (in memory: a 400×400 region at 0.15 with ±0.03 sine detail with a 6 px period; at t = 1 and Shadows +100, the mean rises and the detail amplitude stays within 10%).
  - `Hdr_output_creates_no_local_step`.
  - `Tuning_ToneBlend_changes_the_decode` (`DngDecodeOptions.Tuning = Defaults.With("Local.ToneBlend", 0.5)`: pixels differ).
  - Add the step to `PostStepContractTests.Steps`.
- [ ] **Step 2: Run to verify they fail.**
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run to verify they pass**; `dotnet test Mige.slnx` (M4's `ToneSlidersTests` unchanged and passing).
- [ ] **Step 5: Commit**: `dng: local Highlights/Shadows as a base/detail step sharing M4's curve`.

### Task 9: Luminance noise reduction

**Files:**
- Create: `src/Mige.Codecs.Dng/Develop/Detail/LuminanceNoiseStep.cs`, `tests/Mige.Tests/Develop/Detail/LuminanceNoiseStepTests.cs`
- Modify: `DevelopRenderer.cs`, `DevelopTuning.cs`, `PostStepContractTests.cs`, `EffectsDevelopTests.cs`

**Interfaces:**
- Produces: `public static LuminanceNoiseStep? LuminanceNoiseStep.TryCreate(DevelopSettings s, DevelopTuning tuning, List<string> notes)`: null when `LuminanceSmoothing` is 0. `Name => "luminance noise reduction"`. `PostStepOrder` gains it at position 4. `LuminanceSmoothing` (0…100) joins the applied set. `LuminanceNoiseReductionDetail` (default 50) and `LuminanceNoiseReductionContrast` (default 0) stay in `NoEffect`.
- Tuning (in the `Detail` family, beside M6's chroma entries):

| Name | Default | Min | Max |
|---|---|---|---|
| `Detail.LumaRadius` | 2 | 1 | 8 |
| `Detail.LumaNoiseSigma` | 0.04 | 0.001 | 0.2 |
| `Detail.LumaDetailPower` | 4 | 0 | 10 |
| `Detail.LumaStrength` | 1 | 0 | 2 |
| `Detail.LumaContrastRestore` | 0.5 | 0 | 1 |

- The step, with a = amount/100, d = detail/100 and c = contrast/100:
  1. r = max(1, round(LumaRadius·(0.5 + a))), not size-scaled.
  2. ε = (LumaNoiseSigma·a)²·2^(−LumaDetailPower·(d − 0.5)).
  3. F = GF(Y, Y, r, ε).
  4. k = min(1, LumaStrength·a) and ρ = LumaContrastRestore·c.
  5. ΔY = k·(1 − ρ)·(F − Y), applied with `AddLuma`.

- [ ] **Step 1: Write the failing tests**
  - `Zero_is_null`.
  - `Reduces_noise_on_a_flat_patch` (`Noise(256, 256, 128, 6, 1)` at amount 50: std down at least 40%).
  - `Keeps_a_strong_edge` (a 50→200 step: pixels more than r + 1 from the edge within 1 code).
  - `Higher_detail_keeps_more_noise`.
  - `Contrast_restores_part_of_the_detail`.
  - Add the step to `PostStepContractTests.Steps`.
- [ ] **Step 2: Run to verify they fail.**
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run to verify they pass**; `dotnet test Mige.slnx`.
- [ ] **Step 5: Commit**: `dng: luminance noise reduction by guided filter`.

### Task 10: Part A: measure, fit local tone on the reference set, document

**Files:**
- Modify: `DevelopTuning.cs` (the `Local.Tone*` defaults, if the fit is accepted), `docs/develop-baseline-2026-12.md`, `README.md`, `.github/copilot-instructions.md`, `TODO.md`, `docs/superpowers/plans/2026-12-21-roadmap.md`
- Test: `tests/Mige.Tests/Develop/Post/PostStepBenchmarkTests.cs`

- [ ] **Step 1: Benchmark**: `[Fact, Trait("Category","Slow")] All_M9_steps_on_24MP_under_4_s`. On 6000×4000 `TestImages.Noise`, run every M9 post step, active at ±50, in `PostStepOrder` order, and take the median of 3 runs. If it fails, profile and fix the slowest step before moving on, and record the timings in the baseline doc.
- [ ] **Step 2: No-regression run** (Release, `Local.ToneBlend` = 0): `DevelopFit H:\git\dngSharp\tests\testdata --out <scratch>\m9-a0`. Expected: every group is identical to the M8 section of the baseline, because no M9 slider is active in the reference set. Any difference is a bug: stop and fix it.
- [ ] **Step 3: Fit local tone on the reference set** (this runs now, without exports):

```
DevelopFit H:\git\dngSharp\tests\testdata --out <scratch>\m9-tone --limit 48 --proxy 4
  --group-contains Highlights2012 --sdr-only
  --fit Local.ToneBlend,Local.ToneRadius,Local.ToneEpsilon,Tone.HighlightsStrength,Tone.ShadowsStrength
  --iterations 3
```

  Accept the fitted values as defaults (3 significant figures) only if the full-size tone group's mean `MeanDeltaE` falls by at least 0.05 against the M8 section. Otherwise keep `Local.ToneBlend` = 0 and record the result. The reference set has Highlights < 0 and Shadows > 0 only. The single-slider check of both signs needs export item 1 (Part B).
- [ ] **Step 4: Record and document**
  - `docs/develop-baseline-2026-12.md`: an "M9 Part A: effects and local" section with the benchmark, the no-regression result, the local-tone fit command, `fit.md`'s final values, a before/after table for the tone group, and the five worst files.
  - README, Camera Raw section: vignette, grain, grayscale/B&W mix, colour grading and split toning, Clarity, Texture, Dehaze and luminance noise reduction move from Reported to Applied, each marked "applied, not yet fitted". Local Highlights/Shadows is marked "fitted on the reference set" or "global only (`Local.ToneBlend` 0)". Add the grain-seed rule and the creative-look limitation. Keep the "still reported" list from this plan's Architecture.
  - `.github/copilot-instructions.md`, Camera Raw develop section: the post-step helpers (`PostPixels`, `GuidedFilter`, `GaussianBlur`), "post steps take their place from `DevelopRenderer.PostStepOrder`", the grain seed and `DngDecodeOptions.SourceName`, and the local-tone share rule.
  - `TODO.md`: tick the effect rows as "Part A", and the Highlights/Shadows phase 2 row.
  - Roadmap row M9: link this plan.
- [ ] **Step 5: `dotnet test Mige.slnx`, then commit**: `dng: M9 Part A baseline, local tone fit, docs`, with the tone fit's `--tune` line (or "ToneBlend kept at 0") in the message body.

### Task 11: Part B: fit against the exports

**Precondition:** the environment variable `MIGE_DEVELOP_EXPORTS` names a folder of DNG + same-name JPEG pairs (the reference-set layout). If the variable is unset or the folder does not exist:
1. Record a ledger Ruling: "Part B deferred: exports not available".
2. Mark this plan complete with Part B parked.
3. Stop.
Until this task runs, the M9 sliders keep their best-guess defaults, and the README keeps them "applied, not yet fitted".

**Needs:**
- Export item 4: vignette, grain, Clarity, Texture and Dehaze, each at −50 and +50.
- Export item 1, for the local tone check: Highlights and Shadows each at −100, −50, +50 and +100, plus one unedited export per base.

**Files:**
- Modify: `DevelopTuning.cs`, `docs/develop-baseline-2026-12.md`, `README.md`, `TODO.md`, `docs/superpowers/plans/2026-12-21-roadmap.md`

- [ ] **Step 1: Baseline the exports**: `DevelopFit $env:MIGE_DEVELOP_EXPORTS --out <scratch>\m9-b0`. Record per group the `MeanDeltaE` of the Part A defaults, and of the effect switched off (`--tune Effects.VignetteStops=0`, `Effects.GrainStrength=0`, `Local.ClarityStrength=0`, `Local.TextureStrength=0`, `Local.DehazeOmega=0 --tune Local.DehazeHazeStrength=0`, each in its own run).
- [ ] **Step 2: Fit each effect on its group** (`--proxy 2`, `--iterations 3`, `--group-contains <slider>`). `--proxy 2` keeps grain and texture closer to full scale.
  - Vignette (`PostCropVignetteAmount`): `--fit Effects.VignetteStops,Effects.VignetteMidpointBase,Effects.VignetteFeatherWidth`. The Midpoint and Feather in the exports are at their defaults, so `MidpointGain` and `RectPower` stay best-guess. Record that.
  - Grain (`GrainAmount`): `--objective detail --fit Effects.GrainStrength,Effects.GrainSizeGain`.
  - Clarity (`Clarity2012`): `--fit Local.ClarityStrength,Local.ClarityRadius,Local.ClarityEpsilon`.
  - Texture (`Texture`): `--objective detail --fit Local.TextureStrength,Local.TextureRadius,Local.TextureFloor`.
  - Dehaze (`Dehaze`): `--fit Local.DehazeOmega,Local.DehazeHazeStrength,Local.DehazeRefineRadius`.
  - Local tone (`Highlights2012`, then `Shadows2012`, from item 1): `--fit Local.ToneBlend,Local.ToneRadius,Tone.HighlightsStrength,Tone.ShadowsStrength`. Then rerun the reference-set tone group at full size. The new values are kept only if that group does not get worse by more than 0.05 against Task 10.
- [ ] **Step 3: Set the fitted defaults** (3 significant figures). A value on its bound is widened once and refitted, and is kept and noted if it lands on the bound again.
- [ ] **Step 4: Acceptance** (full size):
  - for each effect group, mean `MeanDeltaE` with the fitted values is below both the Part A value and the effect-off value from Step 1;
  - for grain and texture, mean |log DetailRatio| is below the effect-off value, with `MeanDeltaE` not more than 0.05 above it;
  - for local tone, both signs of item 1 improve on M8;
  - the reference set is unchanged from Task 10, except the tone group when the local tone values changed.
  A group that misses is recorded with its numbers, and its sliders stay "applied, not yet fitted".
- [ ] **Step 5: Record**
  - Baseline doc: an "M9 Part B" section with the commands, the values and the before/after tables per group.
  - README: the fitted sliders lose "not yet fitted". Grayscale/B&W mix, colour grading and luminance NR keep it.
  - Roadmap "Still needed": add item 5 (B&W mix moves, colour-grade wheels with blending and balance, luminance NR at 25/50/100).
  - TODO: tick the effect rows.
- [ ] **Step 6: `dotnet test Mige.slnx`, then commit**: `dng: M9 Part B, effects fitted against the exports`, with each `fit.md`'s final `--tune` line in the body.
