# TODO

Consolidated on 2026-12-26, after M12. Mige references `DngSharp.Dng.Sdk` and
`DngSharp.Dng.Sdk.Gpu` 0.2.2 from nuget.org. Milestones and their plans are
in `docs/superpowers/plans/2026-12-21-roadmap.md`. The distance to Camera Raw
over the reference set (ΔE2000, mean over the compared files) is in
`docs/develop-baseline-2026-12.md`; it was 4.8951 after M11 Part C.

Open items come first, most valuable first within each section. What is done
is summarised at the end; git history and the milestone plans hold the
detail.

## 1. Render fidelity against Camera Raw (the biggest lever)

- [ ] **M11 Part D: the base render's tone.** To plan. The largest remaining
  bias.
  - The profile tone curve, baseline exposure and Look: the 18 files without
    tone sliders that are not HDR edits are still 5.1 L* brighter than Camera
    Raw's.
  - A partial negative-exposure mode (dngSharp 0.2.2 has none): the merges are
    still darker than their references (`LumaShift` -0.66 on the 18, -2.76 on
    the other 12). Refit `Tone.*` after it.
- [ ] **Refit on more of the set, now that M12 lifted the memory limit.**
  Part B and Part C fitted `Tone.*` on `--limit 16` selections (34–37 cases)
  because of the 8 GB budget; the whole Contrast2012 group (121 cases) now
  runs at 8 GB.
  - Local Highlights/Shadows at `--limit 48` (95 files), still open from M10:
    there the radius went to its 600 bound and the tone files gained only
    0.0196 (below the 0.02 rule), so 299 stays. Perhaps a different base than
    a wider radius. 40 of 168 tone files got worse at M9, and the small tone
    groups did (3.21 → 3.69, 5.36 → 5.56).
  - `Tone.*` on whole groups instead of `--limit 16`, after Part D.
  - Proxies now render without sharpening, which moves a fit's optimum on a
    flat objective (M12: `Tone.ContrastStrength` 0.407 → 0.616 for a 0.0005
    change at full size). Judge every refit by its closing full-size run and
    the spread guard.
- [ ] **HDR profiles render to linear light** (native behaviour), but the 8-bit
  encoders treat the output as sRGB, so such files likely look dark (not yet
  checked by eye). Decide: tone-map HDR to SDR for 8-bit output
  (`DngRenderer.RenderLinear` plus Mige's own curve), or wait for the
  wide-gamut/HDR model (section 4). Related: HSL, Saturation and Vibrance on
  an HDR profile are applied on the CPU with no note and are not checked
  against Camera Raw.
- [ ] **Local Highlights/Shadows halo.** It lifts dark pixels near bright edges
  (Shadows +100, `Local.ToneBlend` 1: up to about 14 codes within about
  40 px), and a wider `Local.ToneRadius` widens it (M10: 32 px at 299, 68 px
  at 600 on a 400 px test image).

### Waiting on Camera Raw exports (needs the user)

Every slider in the table at the end is applied; these fits and checks need
single-slider Camera Raw exports (`MIGE_DEVELOP_EXPORTS`, roadmap export
items), which the 266-file reference set does not have.

- [ ] **Part B fits** parked in M7 (white-balance presets), M8 (parametric
  curve, HSL, crop angle) and M9 (every M9 effect: vignette, grain,
  grayscale/B&W mix, colour grading, Clarity, Texture, Dehaze, luminance
  noise reduction). Run each plan's Part B task.
- [ ] **Negative Vibrance:** `Color.VibranceNegativeStrength` is a hand-set 1.0;
  fit it on Vibrance -50 and -100 references.
- [ ] **Shapes the exports must pin:** the Vibrance skin window (15–55°) and
  Vibrance +100 scaling near-greys by 2.8; sharpening edge masking
  (`EdgeMaskScale`); grain amplitude and midtone weighting; the Texture floor
  gate, radius and amplitude; Dehaze `Omega`/`MinTransmission` (positive
  Dehaze is tested only for direction); the crop-angle model.

## 2. DevelopFit

- [ ] **Memory, deferred from M12** (`docs/develop-fit-memory-2026-12.md`,
  section 5; figures for 24 MP files). Planned as M13. Reassessed after M12:
  full-size cases are streamed and about 90% of cases are now proxies, so
  what is left is the proxy's size and the GC churn of each render.
  - [ ] #5 **Pooled post-step scratch** for `ColorNoiseStep`,
    `LocalToneStep`, `SharpenStep` and `CropStep` (`PostPixels`,
    `GuidedFilter`, `GaussianBlur`), never mutating the input. About 1.7 of
    the 2.16 GB allocated per full-size render (about 110 of 154 MB per proxy
    render). Not held memory but the churn behind the process sitting 3–4 GB
    above the budget at its peak; it helps plain conversions too. In
    `Mige.Codecs.Dng`, bit-exact, guarded by the golden tests.
  - [ ] #7 **UInt16 proxy mask** instead of Float32 in
    `ProxyNegative.BoxAverage`: 2.9 MB per proxy with a mask (27.2 → 24.4 MB,
    −11%). Error below 1e-5; check that the GPU backend takes a UInt16 mask.
  - [ ] #4 **Half Stage 3 for proxies:** hold a proxy's Stage 3 as float16 and
    expand it per render. 8.6 MB per proxy (about a third of it). Not
    bit-exact (relative error ≤ 2⁻¹¹), so it changes proxy scores. Since M12
    it no longer applies to full-size cases, which are streamed; the smallest
    gain of the three.
- [ ] **Tests to add:** an end-to-end check of `--linear-negative-exposure` in
  `RunnerTests` (only its pass-through is tested); `--resume` refusals for a
  changed backend, `--look-dir` or assembly MVID, and for a damaged middle row
  of `scores.csv`.
- [ ] **Tidy-up from the M12 reviews:** move the held/streamed case code
  (`Prepared`, `PrepareCase`, `ChooseProxy`, `RenderHeld`, `HeldBytes`,
  `ImageBytes`, `Compact`, `ProxiesSharpen`) out of `Runner.cs` (1099 lines)
  into its own file; assert in `RenderHeld` that a streamed case has no crop
  and is not unsharpened; `develop-fit.md`'s "3–4 GB above the budget" is
  true of the peak only (the mean is about 0.8 GB above).

## 3. GPU and speed

- [ ] **Move more work to the device.** `Prepare` (decode, demosaic, 1.2–3.5 s
  on the CPU) now dominates; the colour render of a 60 MP file is 0.74–0.83 s
  on an RTX 3060 against 1.7 s on the CPU. dngSharp's `GpuRenderPipeline` can
  linearize and demosaic on the device for files with no opcode lists. Needs
  an upstream API that takes a Stage 1 image plus the prepared metadata, or a
  `DngRenderer.Prepare` overload with a GPU backend.
- [ ] **Overlap in batch mode.** Renders are serialized behind one lock.
  Measure GPU utilisation in a batch; if the device idles, use a small pool of
  `GpuRenderPipeline`s sized from `GpuDevice.MemorySize` and the image size.
- [ ] **Skip the GPU after an out-of-memory failure** for files at least that
  large, for the rest of the batch.
- [ ] **Benchmark mode:** a CPU-vs-GPU column, so Mige reports its own
  speed-up.
- [ ] **Reuse a `PreparedNegative`** when a batch renders one file several ways
  (benchmarks, several formats).
- [ ] HDR profiles always render on the CPU (`CanRender` declines them);
  upstream item if HDR files become common.

## 4. Output model and CLI

- [ ] **16-bit output.** `DngRenderer.RenderRgb16` gives 16-bit sRGB, but
  `DecodedImage` is fixed at RGB24; a 16-bit variant would let PNG, TIFF,
  AVIF and JPEG XL keep the precision of raw sources.
- [ ] **Wide gamut / HDR.** `RenderLinear` and `DngRenderer.IsHdrOutput` give
  linear float output for HDR profiles and P3/Rec.2020 primaries. Needs
  `DecodedImage` to carry a colour space and the AVIF/JXL encoders to tag it
  (CICP/ICC).
- [ ] `--color-space srgb|adobergb|prophoto|p3|rec2020` →
  `RenderSettings.ColorSpace`, after the wide-gamut item (ICC tagging).
- [ ] **Pass a `DngHost`** (threads, allocation) so batch conversion can bound
  parallelism.
- [ ] **Camera Raw edits on non-DNG raws.** LibRaw's `dcraw_emu` ignores them.
  Route raws with a sidecar through the DNG path (raw → DNG in memory if
  dngSharp gains that, or Adobe DNG Converter where installed), or apply only
  the gains and post steps to LibRaw output.

## 5. Upstream and housekeeping

- [ ] **Upstream offers:** the global sliders to dngSharp's
  `lightroom-basic-sliders` item once they measure well; a public
  white-balance override in `RenderSettings` (Mige must use `ProfileEdits`
  gains, since `DngShared` has no public copy for `SetAsShotNeutral`).
- [ ] **On the next package bump:** check
  `tests/Mige.Tests/Dng/GpuParityTests.cs:41`, which repeats dngSharp's
  total-exposure gate for linear negative exposure.
- [ ] The Debug speed tests (M6 sharpening, M9 post steps) have about 10%
  headroom; switch to a Release-only assert if they flake.
- [ ] Known upstream gaps Mige inherits (track on upgrade): only Bayer CFA
  demosaic (bilinear); ShadowScale and Stage3Gain fixed at 1.0; per-profile
  gain maps in `ExtraCameraProfiles` not read; saturated out-of-gamut colours
  clip differently from native. See dngSharp's `docs/plans/remaining-work.md`.

## Not planned

Lens profile correction, `PerspectiveUpright`/Transform, masks, healing and
the AI features. Mige reports them when a file uses them ("never silently
ignore").

## Done (summary)

- **DNG decoding:** renders through dngSharp's `DngRenderer` (within 1 code of
  native `dng_validate` on 31 golden samples), orientation, dngSharp warnings
  as notes, typed conversion errors.
- **GPU:** `Mige.Codecs.Dng.Gpu` with per-file CPU fallback, `--gpu
  auto|cuda|opencl|off` (default `auto`), GPU-vs-CPU parity tests.
- **CLI options:** `--exposure`, `--recover-highlights`,
  `--linear-negative-exposure`, `--xmp-develop`, `--set`, `--look-dir`.
- **Camera Raw develop (M2–M11):** every slider in the table below is applied,
  with "never silently ignore" reporting closed over the 266 reference DNGs
  (`CameraRawClosureTests`). Fitted so far: tone (M4, refitted in M11 Parts B
  and C), Saturation/Vibrance (M5), sharpening and colour noise (M6), local
  Highlights/Shadows (M9), the HDR edits' SDR curve (M11 Part C).
- **DevelopFit (M3, M10, M12):** sweeps and fits with proxies, resume,
  progress log and dashboard, compare reports with the spread guard, an
  honest memory budget with streamed full-size cases.

| Camera Raw setting (`crs:`) | Where it plugs in | GPU | Status |
|---|---|---|---|
| Exposure2012 | `RenderSettings` | yes | exact (native exposure) |
| Look / profile, Look `Amount` | `RenderSettings` | yes | done (M5) |
| Temperature, Tint, `WhiteBalance` presets | Stage 3 gains | yes | applied (M7); presets not fitted |
| Contrast, Highlights, Shadows, Whites, Blacks (2012) | profile tone curve | yes | fitted (M4, M11) |
| Local Highlights/Shadows | post step | no | fitted (M9, `Local.ToneBlend` 0.652) |
| Point and parametric tone curves, per channel | tone curve / post step | partly | applied (M8), not fitted |
| Saturation, Vibrance | look table | yes | fitted (M5); negative Vibrance hand-set |
| HSL (8 colours) | look table | yes | applied (M8), not fitted |
| Colour grading / split toning | post step | no | applied (M9), not fitted |
| ConvertToGrayscale, B&W mix | look table | yes | applied (M9), not fitted |
| Clarity2012, Texture, Dehaze | post step | no | applied (M9), not fitted |
| Sharpness and modifiers | post step | no | fitted (M6); edge masking not fitted |
| ColorNoiseReduction, LuminanceSmoothing | post step | no | colour fitted (M6); luminance applied (M9) |
| PostCropVignette*, Grain* | post step | no | applied (M9), not fitted |
| Crop, `CropAngle`, `HasCrop` | post step | n/a | exact; angle model not verified (M8) |
| HDREditMode (SDR rendering of HDR edits) | profile tone curve | yes | fitted (M11 Part C) |
