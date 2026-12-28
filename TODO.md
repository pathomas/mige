# TODO

Consolidated on 2026-12-26, after M12. Mige references `DngSharp.Dng.Sdk` and
`DngSharp.Dng.Sdk.Gpu` 0.2.3 from nuget.org. Milestones and their plans are
in `docs/superpowers/plans/2026-12-21-roadmap.md`. The distance to Camera Raw
over the reference set (ΔE2000, mean over the compared files) is in
`docs/develop-baseline-2026-12.md`; it was 4.5744 (243 files) after M11 Part D.

Open items come first, most valuable first within each section. What is done
is summarised at the end; git history and the milestone plans hold the
detail.

## 1. Render fidelity against Camera Raw (the biggest lever)

- [x] **M11 Part D: base tone.** Done: all files go 4.8951 -> 4.5784 on the
  242 files that decoded in the last run. With `IMG_8734-HDR` (3.6197) added to
  that result it is 4.5744 over 243 files; that is computed, not a fresh full
  run. Camera Raw's defaults for
  unprocessed files (4.6719), a split negative exposure, share 0.65 (4.6123),
  and `Tone.*` refitted on the whole Contrast2012 group (4.5784). The defaults
  apply to floating-point DNGs only (user decision, 2026-12-26).
- [x] **`IMG_8734-HDR` and `IMG_8776-HDR` did not decode** (`Unexpected
  JxlDecoderStatus Error (1) during ProcessInput`). Resolved, no restore needed:
  the files were never damaged. The error came from corrupted file data in the
  PC's memory (inferred for these two, seen directly on `IMG_9630-HDR`), and
  both decode again since a restart. See `docs/develop-baseline-2026-12.md`,
  "Files that stopped decoding for a while".
- [ ] **`Tone.ContrastStrength` has not converged** (0.207 -> 0.642 over three
  passes, still rising): a later refit with more passes.
- [ ] **Refit local Highlights/Shadows on more of the set, now that M12 lifted
  the memory limit.**
  - At `--limit 48` (95 files), still open from M10: there the radius went to
    its 600 bound and the tone files gained only 0.0196 (below the 0.02 rule),
    so 299 stays. Perhaps a different base than a wider radius. 40 of 168 tone
    files got worse at M9, and the small tone groups did (3.21 → 3.69, 5.36 →
    5.56).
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

- [x] **Memory, deferred from M12** (`docs/develop-fit-memory-2026-12.md`,
  section 5 and "M13 result"). Done in M13: on the whole Contrast2012
  one-value sweep the budget counts 1.86 GB instead of 2.96 GB, and private
  bytes peak at 5.6 GB (mean 3.3 GB) instead of 7.0 GB (3.9 GB), in the same
  time and with the same MeanDeltaE.
  - [x] #5 **Post-step scratch lent within a render** (`PlaneScratch`:
    `GuidedFilter`, `GaussianBlur`, `LocalContrastStep`, `DehazeStep`),
    bit-identical: a six-step chain at 1200×800 allocates 139.4 instead of
    246.9 MB (56.5%).
  - [x] #7 **UInt16 proxy mask:** 5.7 → 2.9 MB per 24 MP proxy with a mask;
    the GPU takes it.
  - [x] #4 **Half Stage 3 for proxies:** 17.2 → 8.6 MB per 24 MP proxy,
    expanded into one reused Float32 image (not counted by the budget). A
    proxy averages 15.3 MB instead of 26.6 MB. Identical results on the
    7-case fit; on the group 45 of 100 proxy scores moved, by at most 0.0003.
- [x] **Memory follow-ups from M13:** `GrainStep`'s noise and delta planes are
  lent from `PlaneScratch` too, bit-identical; a `--resume` refusal test for a
  changed `proxy-stage3` part; disposing a `PlaneScratch` scope out of order
  (last in, first out) throws.
- [x] **Measure the batch-mode peak with `PlaneScratch`:** (these runs, meant
  as 8 at once, converted one file after another: see "Overlap in batch mode")
  with 8 conversions of a 61.6 MP file, with Clarity, Dehaze and local tone, a typical run
  peaks about 1.8 GB higher with it: median private bytes 19.6 GB against
  17.8 GB, and 12 of 18 runs above the highest of the 14 without it. The rule
  for a change (higher by more than the spread between runs) is not met on the
  mean, 18.0 against 17.8 GB, which three runs at 12.8 GB pull back. The
  result depends on the statistic and on whose spread is used: 0.5 GB without
  it, 6.9 GB with it, mostly from those three runs. The control without the
  sliders (+2.1 and +2.8 GB, two runs each) would meet the condition. See `docs/develop-fit-memory-2026-12.md`,
  "Batch-mode peak with PlaneScratch".
- [x] **Cap `PlaneScratch` at 2 idle planes** (the user's decision,
  2026-12-26): in the same measurement a cap brought the median private peak to
  18.2 GB (8 runs) at no cost in time; three runs of the real build peaked at
  17.9 to 18.1 GB. Output is bit-identical.
- [x] **Tests to add:** an end-to-end check of `--linear-negative-exposure` in
  `RunnerTests`; `--resume` refusals for a changed backend, `--look-dir` or
  assembly MVID, and for a damaged middle row of `scores.csv` (one that still
  parsed was accepted; it is refused now).
- [x] **Tidy-up from the M12 reviews:** the held/streamed case code is out of
  `Runner.cs`, in `HeldCases.cs` (loading and rendering a case are in
  `CaseRenderer.cs`); `RenderHeld` asserts that a streamed case has no crop
  and is not unsharpened.

## 3. GPU and speed

- [ ] **Move more work to the device.** `Prepare` (decode, demosaic, 1.2–3.5 s
  on the CPU) now dominates; the colour render of a 60 MP file is 0.74–0.83 s
  on an RTX 3060 against 1.7 s on the CPU. dngSharp's `GpuRenderPipeline` can
  linearize and demosaic on the device for files with no opcode lists. Needs
  an upstream API that takes a Stage 1 image plus the prepared metadata, or a
  `DngRenderer.Prepare` overload with a GPU backend.
- [x] **Overlap in batch mode.** Measured: batch mode converted one file at a
  time, whatever the worker count. It now converts two at once: 24 files of
  about 24 MP in 24.1 s instead of 32.0, and 41.0 s instead of 52.9 with
  `--xmp-develop` (peak 11.0 GB instead of 5.9). Four were 10-12% faster still,
  but with 61.6 MP files they left under 6 GB free of 48. No pool of
  pipelines: the device is busy 16-19% of the time, a pool could save at most
  3%, and one of 2 with four conversions at once gained nothing. See
  `docs/batch-performance-2026-12.md`.
- [ ] **Finish the batch check on large files:** 61.6 MP files with develop
  sliders, two at once against one. The shipped build has never completed such
  a batch: Windows stopped (bugcheck 0x0000000A, 2026-12-26 23:44) most likely
  during or just before its first run. The cause is not known; the PC had five
  earlier bugchecks since 2026-12-10 and suspected faulty memory. Single
  exploratory runs, two at once on an instrumented build, gave 53 s and 24.6 GB
  against 64 s and 18.3 GB. `--jobs 1` converts one at a time. This is the
  optional last step (g) of Task 9 in
  `docs/superpowers/plans/2026-12-27-16-bit-output.md`; it was not run
  with steps a to f, so the item stays open. A batch rendered on the CPU
  (`--gpu off`) is measured, with 24 MP files at 16 bits: two at once peaked at
  6.9 to 11.3 GB (`docs/16-bit-output-2026-12.md`).
- [x] **Skip the GPU after an out-of-memory failure** for files at least that
  large, for the rest of the batch. "Large" is the device memory the render
  holds at once (`DeviceMemoryLimit.RequiredBytes`), not the pixel count alone.
- [x] **Benchmark mode:** a CPU-vs-GPU column, so Mige reports its own
  speed-up. It is a second table with one row per input, since the colour
  render does not depend on the output format.
- [x] **Reuse a `PreparedNegative`** when a batch renders one file several ways.
  Not done: a run writes one output format (several at once were turned down by
  the user, 2026-12-27), and `benchmark` measures whole conversions.
- [ ] HDR profiles always render on the CPU (`CanRender` declines them);
  upstream item if HDR files become common.
- [x] **Audit every image transformation for unsafe code, shared memory and
  intrinsics** (requested by the user, 2026-12-26). An analysis first: list
  each transformation, measure it, and rank the opportunities; each change
  worth making becomes its own item.
  - Scope: everything that reads or writes pixels. The post steps (crop,
    channel curves, detail, local, colour grading, vignette, grain and the
    `PostPixels`/`Luma` conversions), the white-balance gains and Stage 3
    copies, look-table building, and the decoders' and encoders' pixel copies.
    dngSharp's own stages are read only: findings there are upstream offers.
  - **Intrinsics:** only `GaussianBlur`, `GuidedFilter` and `DehazeStep` use
    `Vector<T>` today; the other `Parallel.For` pixel loops are scalar. Weigh
    `Vector<T>` against `Vector256`/`Vector512` and FMA. FMA and reordered sums
    change the rounding, so say which steps can stay bit-identical.
  - **Unsafe code:** only `SkiaBitmapFactory` and `SkiaImageReader` use it.
    Measure what bounds checks cost before proposing more, and try spans and
    `MemoryMarshal`/`Unsafe` first.
  - **Shared memory:** copies between stages that could share a buffer; pooled
    or lent buffers beyond `PlaneScratch`; and memory-mapped or piped data in
    place of the temporary files handed to the external codecs (`cjpegli`,
    `avifenc`, `cjxl`, `heif-dec`, `dcraw_emu`), where the tool accepts it.
  - For each: time and allocations at 24 and 60 MP in a Release build, share
    of a whole conversion, expected gain, risk, and how to test it.
  - **Done (2026-12-27):** `docs/image-transform-audit-2026-12.md` has the
    inventory, the timings (section 5) and the final ranking (section 4). The
    changes worth building in Mige are the next seven items, best first; three
    more are upstream offers (section 5 below). Times are for 24 MP and 8 bits,
    and every prototype gave the same bytes as the present code.
- [ ] **Cheap temporary PNG for AVIF:** level 1 with the `Sub` filter only,
  through `SKPngEncoderOptions`. PNG and `avifenc` together 4.58 -> 3.00 s, at
  16 bits 7.65 -> 5.03 s; level 0 is slower. Effort: small; the `.png` output
  must keep its own settings. Test: the PNG decodes to the same pixels at both
  depths, and the AVIF files are equal to today's.
- [ ] **Read JPEG, PNG and WebP straight into RGBA** (`SkiaImageReader`), with a
  byte shuffle to RGB: 315 -> 131 ms for a JPEG. Opaque images only; images with
  transparency keep the present path, because rounding can differ. Effort:
  small to medium. Test: same pixels for JPEG, PNG and WebP, all eight
  orientations, transparent images and small sizes. Only a JPEG was timed.
- [ ] **Turn the image in parallel blocks** instead of `OrientedImage.Rotate`
  and `Rotate16`: 193 -> 14 ms by 90 degrees, 248 -> 22 ms at 16 bits; turned
  files only. The project rule names `OrientedImage.Rotate`, so change that rule
  with it, or offer it to dngSharp instead. Effort: small. Test: eight
  orientations, both depths, sizes from 1 x 1, against dngSharp's method.
- [ ] **Less memory traffic in the guided filter:** first `Strip` 64 -> 512 (one
  constant, saves 82 ms over the filters of colour noise reduction and local
  Highlights/Shadows), then fewer passes over the planes: 664 -> 426 ms
  together, about 12% of a develop conversion. The second needs one more plane
  (4 B/px), so measure the peak of a batch again. Effort: small, then medium.
  Test: bit comparison with the present filter for radii 1 to 600 and sizes from
  1 x 1, and `EightBitOutputTests`.
- [ ] **White-balance gains in one parallel vector pass:** 227 -> 44 ms, only for
  files whose white balance is changed. Effort: small. Test: Stage 3 bytes equal
  to `ProfileEdits.ApplyGains`, with three and four planes and NaN.
- [ ] **`heif-dec --png-compression-level` 0 or 1,** and give it the source path
  instead of a copy (20 ms for 41 MB; the same for `dcraw_emu`). The tool took
  about half the time on a small example. Effort: small. Test: same pixels, a
  path with unusual characters, a stream without a path; time a phone photo.
- [ ] **Small copies in the encoders:** RGB to RGBX by a byte shuffle in
  `SkiaBitmapFactory` (41 -> 17 ms) and one array of the final size in the TIFF
  encoder (44 -> 12 ms at 16 bits). Effort: small. Test: same bytes, at both
  depths, sizes from 1 x 1.
- [ ] **Look files are searched again for every file:** `CreativeLook.FromXmp`
  takes about 50 ms with 1031 installed look files. Keep the table found, per
  digest and directory set, as `LookPresetCurve` does. No prototype yet, so
  measure it. Effort: small.
- [x] **External tools could hang a conversion:** all five wrappers read the error
  text to its end before the normal output, so a tool that filled the other pipe
  blocked forever. `ExternalTool` (Mige.Core) now reads both at the same time, and
  a path that is not a program is the codec's own exception, no longer a
  `Win32Exception`. Found by the audit.
- [x] **JPEG and WebP input: EXIF orientation.** `SkiaImageReader` ignored it and
  no encoder writes metadata, so a turned phone photo came out sideways. All
  eight orientations are applied now. HEIC was right already: `heif-dec` turns the
  image itself, so its PNG is never turned again. Not covered: an orientation in
  a PNG, which SkiaSharp 4.148.0 does not report. Found by the audit.
- [ ] **External tools, rare cases:** no time limit, so a tool that hangs by
  itself blocks Mige; and a tool is not killed when reading its output throws.
- [ ] **Single-file errors:** a parallel failure that mixes out-of-memory with
  another error still ends in a stack trace.

## 4. Output model and CLI

- [x] **16-bit output.** `--bit-depth 16` renders DNGs at 16 bits (on the GPU
  like 8-bit since dngSharp 0.2.3) and writes PNG, TIFF and JPEG XL at 16 bits
  and AVIF at 12; 8-bit sources are converted with a note (user decisions,
  2026-12-27). Verified, steps a to f of Task 9 of
  `docs/superpowers/plans/2026-12-27-16-bit-output.md`: 8-bit TIFFs are
  byte-identical to `2e2ec24` and not slower, and GPU and CPU are within 1 code
  of 65535 on the 31 golden samples. Results, with batch time and memory:
  `docs/16-bit-output-2026-12.md`. Step g is the batch item in section 3.
- [ ] **16-bit LibRaw raws** (the cheapest next source): `dcraw_emu -6` writes
  16-bit output; `ReadPpm` would have to accept maxval 65535, big-endian.
- [ ] **16-bit PNG input, and HEIC over 8 bits:** `SkiaImageReader` needs a
  16-bit path. Whether `heif-dec` writes a 16-bit PNG for such files is not
  checked. JPEG, WebP, GIF and BMP inputs stay at 8 bits.
- [ ] **Wide gamut / HDR.** `RenderLinear` and `DngRenderer.IsHdrOutput` give
  linear float output for HDR profiles and P3/Rec.2020 primaries. Needs
  `DecodedImage` to carry a colour space and the AVIF/JXL encoders to tag it
  (CICP/ICC).
- [ ] `--color-space srgb|adobergb|prophoto|p3|rec2020` →
  `RenderSettings.ColorSpace`, after the wide-gamut item (ICC tagging).
- [x] **Pass a `DngHost`** (threads, allocation) so batch conversion can bound
  parallelism. Measured, not done: with four conversions at once, 4 or 8
  threads each gained at most 5% and lost up to 28%, with no clearly lower
  peak, and 8 threads slow a single conversion by 12-15%. dngSharp never reads
  `DngHost.Allocator`. The number of files at once bounds the memory. See
  `docs/batch-performance-2026-12.md`.
- [ ] **Camera Raw edits on non-DNG raws.** LibRaw's `dcraw_emu` ignores them.
  Route raws with a sidecar through the DNG path (raw → DNG in memory if
  dngSharp gains that, or Adobe DNG Converter where installed), or apply only
  the gains and post steps to LibRaw output.

## 5. Upstream and housekeeping

- [ ] **Upstream offers:** the global sliders to dngSharp's
  `lightroom-basic-sliders` item once they measure well; a public
  white-balance override in `RenderSettings` (Mige must use `ProfileEdits`
  gains, since `DngShared` has no public copy for `SetAsShotNeutral`).
- [ ] **Upstream offers from the audit** (`docs/image-transform-audit-2026-12.md`;
  24 MP, same bytes as now):
  - the 8-bit quantise by a table of thresholds: 110 -> 20 ms, about 10% of a
    plain conversion. All 2^32 float values give the same byte.
  - linearise by a table and demosaic with vectors for Bayer files: 224 -> 58 ms
    (demosaic 169 -> 43). Linearise for three float planes: 81 -> 45 ms.
  - no copy when the default crop is the whole image, as in both merged photos
    measured: up to 45 ms. Not built as a prototype.
- [x] **dngSharp issue:** a 16-bit render through `IRenderBackend` and its GPU
  backend, and a parallel `Quantize16`. Posted as
  https://github.com/pathomas/dngSharp/issues/19 (text in
  `docs/upstream/2026-12-27-dngsharp-gpu-rgb16.md`). Released in 0.2.3, which
  Mige uses: 16-bit output renders on the GPU like 8-bit.
- [ ] **On every package bump:** check `Gpu_negative_exposure_matches_cpu` in
  `tests/Mige.Tests/Dng/GpuParityTests.cs`, which repeats dngSharp's
  total-exposure gate for linear negative exposure. Unchanged in 0.2.3.
- [x] **Speed tests (M6 sharpening, M9 post steps) assert in Release only.** The
  M9 one failed its 4 s budget in Debug (4.27 s; `2e2ec24` takes 3.9 to 4.0 s
  there, and both about 2.6 s in Release). Debug runs only print the times; the
  Release command is in `.github/copilot-instructions.md`.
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
  `--linear-negative-exposure`, `--xmp-develop`, `--set`, `--look-dir`,
  `--jobs`, `--bit-depth`.
- **Camera Raw develop (M2–M11):** every slider in the table below is applied,
  with "never silently ignore" reporting closed over the 266 reference DNGs
  (`CameraRawClosureTests`). Fitted so far: tone (M4, refitted in M11 Parts B,
  C and D), Saturation/Vibrance (M5), sharpening and colour noise (M6), local
  Highlights/Shadows (M9), the HDR edits' SDR curve (M11 Part C).
- **DevelopFit (M3, M10, M12):** sweeps and fits with proxies, resume,
  progress log and dashboard, compare reports with the spread guard, an
  honest memory budget with streamed full-size cases.

| Camera Raw setting (`crs:`) | Where it plugs in | GPU | Status |
|---|---|---|---|
| Exposure2012 | `RenderSettings` (+ Stage 3 gain) | yes | negative split: a 0.65 linear Stage 3 gain plus a native remainder (M11 Part D) |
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
