# TODO

Built from a review of dngSharp `v0.1.4..v0.2.1` (188 commits), updated for
0.2.2, which adds the `DngSharp.Dng.Sdk.Gpu` package. Mige references
`DngSharp.Dng.Sdk` and `DngSharp.Dng.Sdk.Gpu` 0.2.2 from nuget.org.

## P1 — Render fidelity (DNG decoder)

- [x] **`DngImageDecoder` renders through `DngRenderer`** (`Prepare` →
  `RenderRgb8`) instead of a hand-built copy of an old pipeline. This brings
  OpcodeList 1–3 in native order, HueSatMap at the render white, exposure
  ramp, camera-white clip, look table, gain table maps, masked RGB tables,
  output-referred tone, the transparency mask, and native's linear output
  for HDR profiles. Measured on the 14 DNG SDK samples against native
  `dng_validate`: mean error went from 2–147 codes to ≤ 0.1, max 1.
- [x] **Orientation** applied with `OrientedImage.Rotate` (Orientation tag
  or XMP fallback).
- [x] **dngSharp warnings** (`MaskWarning`, `SemanticMaskWarning`) go to the
  decoder's diagnostics callback; the CLI prints them as `note:` lines.
- [x] **`DngException` → `MigeConversionException`** (with the inner
  exception).
- [x] **Regression test project** (`tests\Mige.Tests`, xUnit). Golden tests
  of 31 samples (14 DNG SDK + 17 synthetic) against dngSharp's native renders
  (≤ 1 code, except `24_synthetic_triple_illuminant` ≤ 4) on the CPU and, with
  a device, the GPU; GPU-vs-CPU parity on 5 samples within 2 codes, decoder failure and CLI option
  tests. Golden tests skip without a dngSharp checkout; see README "Tests".
- [ ] **HDR profiles render to linear light** (native behaviour, now Mige's
  too), but the 8-bit encoders treat output as sRGB, so such files likely
  look dark (not yet checked by eye).
  Decide: tone-map HDR to SDR for 8-bit output (`DngRenderer.RenderLinear`
  + Mige's own curve), or wait for the P3 wide-gamut/HDR model.

## Focus A — GPU rendering

Done in this round:
- [x] `DngSharp.Dng.Sdk.Gpu` published upstream (0.2.2); referenced from a
  new `Mige.Codecs.Dng.Gpu` project, so ILGPU stays out of the CPU decoder.
- [x] `GpuDngRenderBackend`: thread-safe `IRenderBackend`, lazy device
  open (no ILGPU start-up unless a DNG is rendered), one shared device and
  pipeline, renders serialized. Hardware devices only.
- [x] Per-file CPU fallback: no device, `CanRender` false (HDR profiles,
  sRGB-encoded tables), or any GPU exception (e.g. out of memory).
- [x] CLI `--gpu auto|cuda|opencl|off` (default `auto`), in every mode
  including `benchmark`.
- [x] Verified on an RTX 3060: GPU output equals CPU within 1 code and
  native within 1 code on all 14 samples; colour render of a 60 MP file
  0.74–0.83 s on GPU vs 1.7 s on CPU (about 2.2×). `Prepare` (decode,
  demosaic) is 1.2–3.5 s on the CPU and now dominates.

Next:
- [ ] **Move more work to the device.** The render is now the smaller part;
  `Prepare` dominates on large files. dngSharp's `GpuRenderPipeline` can
  also linearize and demosaic on the device for files with no opcode lists
  (upload Stage 1 once). Needs an upstream API that takes a Stage 1 image
  plus the prepared metadata, or a `DngRenderer.Prepare` overload with a
  GPU backend.
- [ ] **Overlap in batch mode.** Renders are serialized behind one lock. Measure
  GPU utilisation in a batch; if the device idles, use a small pool of
  `GpuRenderPipeline`s (each holds its own buffers, so size the pool from
  `GpuDevice.MemorySize` and the image size).
- [ ] **Benchmark mode:** add a CPU-vs-GPU column (render the same file both
  ways) so Mige reports its own speed-up.
- [ ] **Once a GPU render fails with out-of-memory, skip the GPU** for files at least
  that large for the rest of the batch, instead of trying each time.
- [ ] HDR profiles always use the CPU (`CanRender` declines them); upstream
  item if HDR files become common.

## Focus B — Photoshop / Camera Raw sliders (Mige implements them)

**Decision:** Mige supports as many Camera Raw / Lightroom develop settings
as it can, itself. dngSharp only applies a few (exposure, look, highlight
recovery) and its own slider work is still undecided, so Mige does not
wait for it. Default output stays dngSharp's native render; sliders apply
only when asked (`--xmp-develop`, plus per-slider CLI overrides).

Adobe does not publish the Process Version 2012+ algorithms, so every
slider beyond exposure is an approximation. Each one is fitted and measured
against Photoshop-exported JPEGs (mean ΔE), not just "looks right".

### Where each slider plugs in

dngSharp's public API leaves four places to change a render without
forking it. The first two run on CPU **and** GPU, because the GPU backend
uses the same profile and settings:

1. **`RenderSettings`:** `Exposure`, `Look`, `RecoverHighlights`.
2. **Profile override** (`RenderSettings.ProfileOverride` = a copy of the
   profile): `DngCameraProfile.ToneCurve` and `LookTable` are settable.
   A global tone slider becomes extra points composed into the tone curve.
   A colour slider becomes edits to the 3-D HSV look table (hue shift, sat
   scale, value scale per hue/sat/value cell).
3. **Stage 3 gains:** `ProfileEdits(RedGain, BlueGain).ApplyGains(prepared)`
   scales camera values before the colour matrix, which is how white
   balance changes in a real DNG (matches `DngCopier` output).
4. **Post-render pixels:** `DngRenderer.RenderLinear` (float, linear) or
   the 8/16-bit output, in Mige: spatial filters, geometry and anything
   local. CPU only unless Mige adds its own GPU kernels.

| Camera Raw setting (`crs:`) | Hook | GPU | Fidelity tier |
|---|---|---|---|
| Exposure2012 | 1 | yes | exact (native exposure) |
| Look / profile (`Look`) | 1 | yes | dngSharp's; Look `Amount` scales its table and curve. **Done (M5)** |
| Temperature, Tint (custom WB), `WhiteBalance` presets | 3 | yes | well defined: Temperature/Tint → xy (dngSharp has the `dng_temperature` port) → camera neutral → red/blue gains. **Done (M7): applied (presets not yet fitted)** |
| Contrast2012 | 2 | yes | global S-curve around mid-grey; fit |
| Whites2012, Blacks2012 | 2 | yes | curve end points / toe and shoulder; fit |
| Highlights2012, Shadows2012 | 2, then 4 | yes / no | phase 1: global curve (fast, GPU); phase 2: local, edge-aware (guided or bilateral filter on luminance) as in PV2012. **Phase 2 done (M9 Part A)**: `LocalToneStep` takes a share `Local.ToneBlend` of the two sliders as a guided-filter base/detail step; fitted on the reference set with the radius, epsilon and both strengths (`Local.ToneBlend` 0.652; tone files -0.30 `MeanDeltaE` on the fitted 39, see the baseline) |
| ToneCurvePV2012 (+ Red/Green/Blue), parametric curve (`ParametricShadows`…, split points) | 2 | yes | exact maths, placement approximated (dngSharp already does this for a Look's curve). **Done (M8): applied, not yet fitted**; per-channel curves are a CPU post step (4); the parametric shifts are bounded by their room (tanh), so Part B checks the shape at large values, not only `Curve.ParametricStrength` |
| Saturation, Vibrance | 2 | yes | look-table sat scale; Vibrance weighted towards low saturation with skin-hue protection. **Done (M5)** |
| HSL: `HueAdjustment*`, `SaturationAdjustment*`, `LuminanceAdjustment*` (8 colours) | 2 | yes | look-table cells by hue band; good fit expected. **Done (M8): applied, not yet fitted** |
| Colour grading / split toning (`SplitToning*`, `ColorGrade*`) | 2 or 4 | partly | tint by luminance band. **Done (M9 Part A): applied, not yet fitted** (CPU post step, 4); needs export item 5 |
| ConvertToGrayscale, B&W mix (`GrayMixer*`) | 2 or 4 | partly | **Done (M9 Part A): applied, not yet fitted**, as a look-table edit (2) on GPU and CPU; needs export item 5 |
| Clarity2012, Texture, Dehaze | 4 | no | local contrast at different radii; Dehaze needs a dark-channel estimate. Approximate. **Done (M9 Part A): applied, not yet fitted** (guided-filter base/detail; dark channel prior) |
| Sharpness, `SharpenRadius/Detail/EdgeMasking` | 4 | no | unsharp mask with edge mask. **Done (M6)**; edge masking is not fitted |
| LuminanceSmoothing, ColorNoiseReduction | 4 | no | approximate denoise. ColorNoiseReduction **done (M6)**; LuminanceSmoothing **done (M9 Part A): applied, not yet fitted**; needs export item 5 |
| PostCropVignette*, Grain* | 4 | no | well defined enough to match closely. **Done (M9 Part A): applied, not yet fitted**; grain seeded from the file name |
| Crop (`CropTop/Left/Bottom/Right`, `CropAngle`), `HasCrop` | 4 | n/a | exact: crop and rotate after render (after orientation). **Done (M2; angle M8: applied, model not yet verified)** |
| `PerspectiveUpright`, Transform | — | — | out of scope |
| Masks, healing, AI features | — | — | out of scope |

### Steps

M2 (exposure, look, straight crop, reporting, CLI) is done; the baseline it
must be beaten against is in `docs/develop-baseline-2026-12.md`. The open
items below are scheduled in
`docs/superpowers/plans/2026-12-21-roadmap.md`.

- [x] **Prereq:** P1 `DngRenderer` switch (all hooks need
  `PreparedNegative`).
- [x] **XMP model.** `Mige.Codecs.Dng/Develop/DevelopSettings` parsed from
  the `crs:` namespace; defaults in `CameraRawDefaults`. Source order: CLI
  override > sidecar `<name>.xmp` > XMP embedded in the DNG. Every active
  slider in `CameraRawDefaults.KnownSliders` that is not applied is reported
  in one `note:` line.
- [x] **Report the rest.** Settings outside `KnownSliders` are checked too:
  `CameraRawDefaults.OtherChecks` (white balance, grayscale, point tone
  curves, masks, retouching, point colour, lens blur) go in the "not applied"
  note; `CameraRawDefaults.NoEffect` lists metadata and modifiers that change
  nothing alone; any other `crs:` name with a value goes in a separate
  "unrecognised Camera Raw settings" note (the catch-all), with a note for
  pre-2012 process versions. `CameraRawClosureTests` checks every non-default
  name in the 266 reference DNGs against these classes and fails on a gap or
  on a catch-all report.
- [x] **Develop pipeline** (exposure, look, crop wired; the sliders below
  plug into `DevelopRenderer.Plan`). One `DevelopRenderer` that turns
  `(PreparedNegative, DevelopSettings)` into gains (hook 3), a profile
  override (hook 2), `RenderSettings` (hook 1) and a post-render step list
  (hook 4), then renders through the chosen backend (CPU or GPU). Each
  slider is its own small, testable class.
- [x] **Reference set and fitting harness.** DNGs with Photoshop edits +
  Photoshop's JPEG exports for each, including one file per slider at
  ±50/±100 with everything else at 0. A `tools/` script renders each with
  `--xmp-develop` and reports mean/p99 ΔE per slider. Fit curve shapes to
  these single-slider files, then check the combined files. dngSharp's
  test pairs (266 files) may be reusable — ask upstream.
  Done (M3) with the 266 files: `tools/DevelopFit`, usage in
  `docs/develop-fit.md`, ΔE baseline in `docs/develop-baseline-2026-12.md`.
  Still missing: the single-slider exports (roadmap, M7–M9 Part B).
- [ ] Implementation order (most used first, cheapest first, GPU-friendly
  first):
  1. Exposure + Look (+ Look amount) + Crop/angle — mostly wiring.
     Done (M2; Look amount M5; crop angle M8: applied, model not yet
     verified).
  2. Temperature/Tint and WB presets.
     Done (M7): applied (presets not yet fitted; `docs/develop-baseline-2026-12.md`).
  3. Whites, Blacks, Contrast, then Highlights/Shadows as global curves.
     Done (M4) as one curve, but Contrast and Whites fitted to near zero, so
     they currently have almost no effect; this most likely points to a bias in
     the base render that they absorb (unverified;
     `docs/develop-baseline-2026-12.md`).
  4. Tone curve panel (point and parametric, per channel).
     Done (M8): applied, not yet fitted.
  5. Saturation, Vibrance, HSL.
     Saturation and Vibrance done (M5,
     `docs/develop-baseline-2026-12.md`); HSL done (M8): applied, not yet
     fitted.
  6. Vignette, grain, grayscale/B&W mix, colour grading.
     Done (M9 Part A): applied, not yet fitted.
  7. Sharpening, Clarity, Texture, Dehaze, local Highlights/Shadows.
     Sharpening done (M6); Clarity, Texture, Dehaze done (M9 Part A):
     applied, not yet fitted; local Highlights/Shadows (M9 Part A):
     fitted (`Local.ToneBlend` 0.652).
  8. Noise reduction.
     Colour done (M6); luminance done (M9 Part A): applied, not yet fitted.
- [ ] **Fit negative Vibrance.** `Color.VibranceNegativeStrength` is a
  hand-set 1.0 because the reference set has no negative `Vibrance`. Fit it
  once Camera Raw references at Vibrance -50 and -100 exist.
- [x] **Why do Contrast and Whites fit to ~0?** Evidence: a fit allowed below
  zero reverses both (Contrast -0.45, Whites -0.29) and lowers ΔE2000 over the
  set from 7.97 to 7.59, so something else (likely the base render's
  brightness or tone) is probably wrong. Find it, then refit the `Tone.*`
  coefficients. M11 Part A verdict by the plan's rules: **H1**, the base
  render's tone. Without any tone slider Mige's render is brighter (+4.9 L*)
  and more contrasty (L* contrast ratio 1.19) than Camera Raw's, mostly in
  the highlights; not a metric artefact (the coarse ΔE gains as much as the
  per-pixel one). Separately, the reversed probe's whole net gain comes from
  18 `IMG_09xx-HDR` files with `Exposure2012` below -2.5 that render about
  25 L* too bright; on the other 150 tone files it does not help. So most
  likely the reversal is driven by those files, not by a general base bias.
  Part B done (`docs/develop-baseline-2026-12.md`, "M11 Part B: negative
  exposure" and "M11 Part B: tone refit"). Develop renders with a negative
  exposure now use dngSharp's linear mode and highlight recovery, and the
  `Tone.*` values are refitted: ΔE2000 over the set 7.0604 → 6.2662 → 6.0062.
  The 6.0062 run used the unrounded fitted values; the rounded defaults give
  6.0058 (no file differs by more than 0.0144).
  Contrast and Whites still fit to about 0 (their `Min` is 0 again).
  Part C: after the HDR edits' SDR curve and the wider `HighlightsStart`
  bound, the refit gives Contrast 0.207 and Whites 0.154, so they no longer
  fit to about 0. The cause was not isolated: the bound was widened in the
  same refit, and `ContrastStrength` moved off ~0 only in pass 3 of a fit that
  had not converged.
- [x] **M11 Part C: HDR edits' SDR rendering and tone refit**
  (`docs/develop-baseline-2026-12.md`, "M11 Part C: HDR edits' SDR rendering"
  and "M11 Part C: tone refit"). Both accepted. HDR edits now get an SDR curve
  (`Hdr.Sdr*`), and the `Tone.*` values are refitted on it, with
  `Tone.HighlightsStart` allowed up to 0.95 (fitted 0.864): ΔE2000 over the set
  6.0058 → 5.5379 (curve) → 4.8948 (refit, unrounded; the rounded defaults
  give 4.8951).
  Contrast and Whites now fit to 0.207 and 0.154, not about 0.
- [ ] **M11 Part D: the base render's tone.** To plan.
  - The profile tone curve, baseline exposure and Look: the 18 files without
    tone sliders that are not HDR edits are still 5.1 L* brighter than Camera
    Raw's.
  - A partial negative-exposure mode (dngSharp 0.2.2 has none): the merges are
    still darker than their references (`LumaShift` -0.66 on the 18, -2.76 on
    the other 12). Refit `Tone.*` after it.
- [x] **CLI.** `--xmp-develop` (apply the file's settings), `--set
  Name=value` overrides, `--look-dir` for Camera Raw profile folders on
  machines without Photoshop. Without `--xmp-develop` the XMP is ignored, so
  no `--no-xmp` is needed.
- [ ] **Non-DNG raws.** LibRaw's `dcraw_emu` ignores Camera Raw edits. Route
  raws with a sidecar through the DNG path (convert raw → DNG in memory if
  dngSharp gains that, or with Adobe DNG Converter where installed), or
  apply only hooks 3–4 to LibRaw output. Decide after the DNG path works.
- [ ] **Upstream.** Offer the global sliders back to dngSharp's
  `lightroom-basic-sliders` item once they measure well, so both share one
  implementation. Ask upstream for a public white-balance override in
  `RenderSettings`. Today Mige must use `ProfileEdits` gains: `DngShared`
  has no public copy, which rules out calling its public `SetAsShotNeutral`
  on a per-render copy.

## Deferred from the milestone reviews (M1–M9)

Items the per-task and final reviews of M1–M9 left open, checked against
the code on 2026-12-24 (items fixed since are left out). The source lists
are in the git-ignored `.superpowers/*-rulings-and-deferred.md` files.

### Fits waiting on data or memory

- [ ] **Part B fits (Camera Raw exports).** Parked in M7 (white-balance
  presets), M8 (parametric curve, HSL, crop angle) and M9 (every M9 effect),
  because `MIGE_DEVELOP_EXPORTS` is unset. Run each plan's Part B task once
  the single-slider exports exist (roadmap export items).
- [ ] **Refit local Highlights/Shadows at `--limit 48`.** M10 raised the
  `Local.ToneRadius` bound to 600 and refitted on 36 of M9's 39 files,
  after 3 duplicates (`--limit 16`, 28 GB heap): the radius went to 598 (its bound again) and
  the tone files gained only 0.0196 `MeanDeltaE` at full size, below the 0.02
  rule, so the refit was rejected and 299 stays (baseline doc, "M10"). The fit's
  own 36 files gained 0.0385 at full size, the other 136 only 0.0146. Still
  open: the `--limit 48` fit (95 files), and perhaps a different base than a
  wider radius. Since M12 the fit is no longer blocked by the 8 GB budget:
  full-size cases are streamed (their JPEG bytes held, about 18 MB each) and
  most proxies pass once they render without sharpening (the whole
  Contrast2012 group, 121 cases, ran at 8 GB; `docs/develop-fit-memory-2026-12.md`,
  "M12 result"). 40 of 168 tone files got worse at M9, and the small tone
  groups did (3.21 → 3.69, 5.36 → 5.56).
- [ ] **DevelopFit memory, deferred from M12** (`docs/develop-fit-memory-2026-12.md`,
  section 5; per-case figures for 24 MP files):
  - [ ] #4 **Half Stage 3**: hold a full-size Stage 3 as float16 and expand it
    into one reusable Float32 image per size before each render. Saves 137 MB
    per held full-size case (366 → 229 MB) and 8.6 MB per proxy. Not
    bit-exact (relative error ≤ 2⁻¹¹). M12 streams full-size cases, so only
    the proxy saving is left to gain.
  - [ ] #5 **Pooled post-step scratch** for `ColorNoiseStep`, `LocalToneStep`,
    `SharpenStep` and `CropStep` (`PostPixels`, `GuidedFilter`,
    `GaussianBlur`), still never mutating the input. Saves about 1.7 of the
    2.16 GB allocated per full-size render (about 110 of 154 MB per proxy
    render): GC churn, not held memory. In `Mige.Codecs.Dng`.
  - [ ] #7 **UInt16 proxy mask** instead of Float32 in
    `ProxyNegative.BoxAverage`. Saves 2.9 MB per proxy with a mask
    (27.2 → 24.4 MB, −11%; 4.3 MB as UInt8). Check that the GPU backend takes
    a UInt16 mask.
- [ ] HSL, Saturation and Vibrance on an HDR profile are applied on the CPU
  with no note; not yet checked against Camera Raw.
- [ ] Local Highlights/Shadows lifts dark pixels near bright edges (Shadows
  +100, `Local.ToneBlend` 1: up to about 14 codes within about 40 px); a wider
  `Local.ToneRadius` widens it (M10: 32 px at 299, 68 px at 600 on a
  400 px test image; baseline doc, "M10").
- [x] **Detail fits:** `--exclude-name` leaves out the `-Enhanced-NR` files
  (denoising is baked into their references); the detail guard's failing-start
  path is tested.
- [x] **Detail fits:** drop inert duplicate files from detail-fit selection
  (every sweep and fit now scores a duplicate case once; `--keep-duplicates`).
- [ ] **Unverified by exports:** the Vibrance skin window (15–55°) and
  Vibrance +100 scaling near-greys by 2.8; sharpening edge masking
  (`EdgeMaskScale` unpinned).
- [ ] **Pin the M9 effect shapes after Part B:** grain amplitude and
  midtone weighting, Texture floor gate, radius and amplitude, Dehaze
  `Omega`/`MinTransmission` (positive Dehaze is tested only for direction).

### "Never silently ignore" gaps

- [x] Out-of-range tone values (`Contrast2012`, `Highlights2012`, ...) are
  noted when clamped from the file (colour sliders too) and are usage errors
  with `--set` (`DevelopSliders`).
- [x] `--set SharpenRadius=2` (or another sharpening or colour noise
  modifier) with no step to apply it is reported; a file's modifier on its
  own still changes nothing and is not.
- [x] A stored `Temperature="warm"` with As Shot white balance plus
  `--set Tint=10` lists both `Temperature` and `Tint` (already did; pinned by
  `Stored_text_temperature_under_an_implied_Custom_is_reported`).
- [x] A `--set` hue on a saturation-0 colour-grade wheel does nothing and is
  not reported, whether or not another zone makes the step.
- [x] `--set ConvertToGrayscale=True` on a B&W look: no change needed. It uses
  the file's `GrayMixer*` first, then the look's, as Camera Raw stores a look's
  mixer in the look.
- [x] Grayscale mode marking all 24 HSL names applied for a non-numeric
  override: cannot happen, because `--set` rejects non-numbers.
- [x] The four parametric regions and the 24 HSL sliders: a file value
  outside -100 to 100 is clamped with a note when the slider is applied, and
  `--set` outside that range is a usage error (M10 final review).

### Tests to add

- [ ] The DevelopFit `--linear-negative-exposure` switch lost its end-to-end
  check in `RunnerTests` (only the pass-through to the decode options is
  tested there; M11 Part B).
- [ ] `tests/Mige.Tests/Dng/GpuParityTests.cs:41` repeats dngSharp's
  total-exposure gate for linear negative exposure; check it when the package
  is next bumped (M11 Part B).
- [x] Golden support: always-on `ReferenceImage` tests, and reject float
  `SAMPLEFORMAT`/tiled TIFFs; the corruption test's failure message names
  the case.
- [x] XMP: decode-level tests for an unreadable sidecar, malformed embedded
  XMP, and overrides without `--xmp-develop`; several top-level
  `rdf:Description` elements; NaN/Infinity `--exposure` rows.
- [x] Tone: a plan-level look + tone test (and GPU `CanRender` with both);
  the closure test lists the tone names as literals (use
  `ToneSliders.Names`); pin the tuning in the Whites half of
  `Whites_and_blacks_move_the_ends`.
- [x] Colour: `LookTableBuilder` node check compares only SatScale (compare
  all three) and has no one-saturation-division case; give the NaN Look
  Amount guard a direct test; route `Override_to_zero_wins_over_xmp` through
  `DngDevelop.Render`; `GpuFactAttribute` probes for a device twice.
- [x] White balance: pin the green normalisation in `WhiteBalanceGains`;
  the implied-Custom test does not assert the other slider; `Range_ends_apply`
  checks only `Applied`, not the target values.
- [x] HSL on an HDR profile; HSL composed with Saturation/Vibrance; the
  1/255 tolerance in the curve `Decreases` check.
- [x] M9: the one-value-division sRGB grayscale path (`v_c = 0.5`); the
  tiny-image NaN test passes if a flat image gives NaN at every size; the
  local-tone detail test uses a loose whole-image tolerance.
- [ ] DevelopFit resume (M10 Task 6a): no tests that a changed backend,
  `--look-dir` or assembly MVID refuses a resume, and none for a damaged
  middle row of `scores.csv`.

### Code and docs tidy-up

- [x] Share one slider reader (`DevelopSliders`) and one hardened XML loader
  (`XmpXml`).
- [x] `Hsl.LumSatPower` minimum raised to 0.1 (at 0, `pow(0, 0) = 1` scaled
  greys).
- [x] `VignetteStep` checks 64 floats on each side of every encode threshold
  when it builds them and falls back to the direct encoding if one fails.
- [x] Epsilon wording: every `*Epsilon` description and the `GuidedFilter`
  comment call it a regulariser.
- [x] `OneValueDivision` placement and the `Compose` doc (value 1 vs 0.5).
- [x] Lines over 150 characters in `Develop` and `DevelopFit`.
- [x] `docs/develop-baseline-2026-12.md`: which ratio is monotone over which
  slider.
- [x] copilot-instructions "Never silently ignore" states the rule for listing
  a Custom white balance that is not applied.
- [ ] The Debug speed tests (M6 sharpening, M9 post steps) have about 10%
  headroom; switch to a Release-only assert if they flake.

## P2 — New options worth exposing in the CLI

All are opt-in fields on `RenderSettings`; defaults match native.

- [x] `--exposure <stops>` → `RenderSettings.Exposure` (native
  `SetExposure`).
- [x] `--recover-highlights` → `RecoverHighlights` (rebuilds clipped channels
  instead of the camera-white clip; SDR only).
- [x] `--linear-negative-exposure` → `LinearNegativeExposure`.
- XMP exposure and Lightroom look: see Focus B (`--xmp-develop`).
- [ ] `--color-space srgb|adobergb|prophoto|p3|rec2020` →
  `RenderSettings.ColorSpace`. Needs ICC tagging in the encoders, so it
  depends on the wide-gamut item below.
- [ ] Batch mode: `Prepare` once per file is the slow part. If a batch ever
  renders one file several ways (benchmarks, multiple formats), reuse the
  `PreparedNegative`.

## P3 — Core model (unlocks higher-quality output)

- [ ] **16-bit output.** `DngRenderer.RenderRgb16` gives 16-bit sRGB, but
  `DecodedImage` is fixed at RGB24. Adding a 16-bit variant would let
  PNG/TIFF/AVIF/JPEG XL keep the extra precision from raw sources.
- [ ] **Wide gamut / HDR.** `RenderLinear` + `DngRenderer.IsHdrOutput` give
  linear float output for HDR profiles and P3/Rec.2020 primaries. Needs
  `DecodedImage` to carry a colour space and the AVIF/JXL encoders to tag
  it (CICP/ICC).
- [ ] **Pass a `DngHost`.** All render entry points take an optional
  `DngHost` for threads and allocation; batch conversion could share one to
  bound parallelism.

## P4 — Housekeeping

- [ ] Known upstream gaps Mige inherits (no action here, track on upgrade):
  only Bayer CFA demosaic (bilinear); ShadowScale and Stage3Gain fixed at
  1.0; per-profile gain maps in `ExtraCameraProfiles` not read; saturated
  out-of-gamut colours clip differently from native. See dngSharp's
  `docs/plans/remaining-work.md`.
