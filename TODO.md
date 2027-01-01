# TODO

Consolidated on 2026-12-26, after M12. Mige references `DngSharp.Dng.Sdk` and
`DngSharp.Dng.Sdk.Gpu` 0.2.5 from nuget.org. Milestones and their plans are
in `docs/superpowers/plans/2026-12-21-roadmap.md`. The distance to Camera Raw
over the reference set (ΔE2000, mean over the compared files) is in
`docs/develop-baseline-2026-12.md`; it is 4.5497 (243 files) after M23.

Open items are GitHub issues (https://github.com/pathomas/mige/issues), which
hold their text; they are linked here, most valuable first within each section.
The order to do them in, with the findings that have no issue yet, is in
`docs/superpowers/plans/2026-12-29-open-issues.md`.
What is done is summarised at the end; git history and the milestone plans hold the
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
- [x] Refit `Tone.ContrastStrength`: [#1](https://github.com/pathomas/mige/issues/1).
  Alone its optimum is flat; in M23's joint fit it goes 0.642 -> 0.36068.
- [x] Refit local Highlights/Shadows on more of the reference set: [#2](https://github.com/pathomas/mige/issues/2).
  M23, 116 files instead of 39: the 168 files with tone sliders go 5.3401 -> 5.3043, all 243
  4.5744 -> 4.5497.
- [x] HDR profiles render to linear light but 8-bit encoders treat it as sRGB: [#4](https://github.com/pathomas/mige/issues/4).
  Rendered as SDR now, with what is above white rolled off (M22). Synthetic files only: no real one was available.
- [x] Local Highlights/Shadows: halo near bright edges: [#5](https://github.com/pathomas/mige/issues/5).
  `Local.ToneEdgeWeight` 1: with the refit, on the synthetic edge, the peak goes from 10.0 to 2.8
  codes and its reach from 29 to 14 px (`Local.ToneBlend` 1: 15.2 to 3.7, 29 to 15). An image with many strong edges gains less.

### Waiting on Camera Raw exports (needs the user)

Every slider in the table at the end is applied; these fits and checks need
single-slider Camera Raw exports (`MIGE_DEVELOP_EXPORTS`, roadmap export
items), which the 266-file reference set does not have.

- [ ] Fit the M7, M8 and M9 sliders against Camera Raw exports (Part B): [#6](https://github.com/pathomas/mige/issues/6)
- [ ] Fit negative Vibrance (`Color.VibranceNegativeStrength`): [#7](https://github.com/pathomas/mige/issues/7)
- [ ] Pin slider shapes with Camera Raw exports (Vibrance, sharpening, grain, Texture, Dehaze, crop angle): [#8](https://github.com/pathomas/mige/issues/8)
  The kit exists: `DevelopFit export-kit <base.dng>... --out <folder>` writes the 18 single-slider DNGs per base;
  save them as JPEGs in Camera Raw, set `MIGE_DEVELOP_EXPORTS` to the folder and run `SliderShapeExportTests`
  (`docs/develop-fit.md`, "Export kit").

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

- [ ] Move linearize and demosaic to the GPU: [#9](https://github.com/pathomas/mige/issues/9)
- [x] **Overlap in batch mode.** Measured: batch mode converted one file at a
  time, whatever the worker count. It now converts two at once: 24 files of
  about 24 MP in 24.1 s instead of 32.0, and 41.0 s instead of 52.9 with
  `--xmp-develop` (peak 11.0 GB instead of 5.9). Four were 10-12% faster still,
  but with 61.6 MP files they left under 6 GB free of 48. No pool of
  pipelines: the device is busy 16-19% of the time, a pool could save at most
  3%, and one of 2 with four conversions at once gained nothing. See
  `docs/batch-performance-2026-12.md`.
- [x] Measure batch conversion of 61.6 MP files with develop sliders: [#10](https://github.com/pathomas/mige/issues/10).
  Two at once: 49.5 s and a peak of 23.7 GB; one at a time: 60.9 s and 20.4 GB (8 files, medians of three runs).
- [x] **Skip the GPU after an out-of-memory failure** for files at least that
  large, for the rest of the batch. "Large" is the device memory the render
  holds at once (`DeviceMemoryLimit.RequiredBytes`), not the pixel count alone.
- [x] **Benchmark mode:** a CPU-vs-GPU column, so Mige reports its own
  speed-up. It is a second table with one row per input, since the colour
  render does not depend on the output format.
- [x] **Reuse a `PreparedNegative`** when a batch renders one file several ways.
  Not done: a run writes one output format (several at once were turned down by
  the user, 2026-12-27), and `benchmark` measures whole conversions.
- [x] Render HDR profiles on the GPU: [#11](https://github.com/pathomas/mige/issues/11).
  Within 1 code of the CPU at 8 bits and 6 of 65535 at 16. 24 MP with profile tables: 0.4 s instead of 1.0, roll-off included.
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
- [x] AVIF: write a cheaper temporary PNG: [#12](https://github.com/pathomas/mige/issues/12).
  A 23 MP image to AVIF: 5.45 -> 3.98 s, at 16 bits 8.04 -> 6.32 s.
- [x] Read JPEG, PNG and WebP straight into RGBA: [#13](https://github.com/pathomas/mige/issues/13).
  Opaque images of 23 MP: JPEG 495 -> 324 ms, PNG 420 -> 244, WebP 568 -> 397.
- [x] Turn the image in parallel blocks: [#14](https://github.com/pathomas/mige/issues/14).
  24 MP, by 90 degrees, 8 and 16 bits: 333 -> 18 and 381 -> 33 ms, turned files only.
- [x] Guided filter: less memory traffic: [#15](https://github.com/pathomas/mige/issues/15).
  24 MP, colour noise reduction and local tone filters together: 744 -> 457 ms, with no more planes.
  A whole develop conversion of one file: 3.97 -> 3.41 s.
- [x] White-balance gains in one parallel vector pass: [#16](https://github.com/pathomas/mige/issues/16).
  24 MP: 230 -> 46 ms, only for files whose white balance is changed.
- [x] heif-dec: low PNG compression, and pass the source path instead of a copy: [#17](https://github.com/pathomas/mige/issues/17).
  A 27 MP HEIC: 2.79 -> 1.90 s. `dcraw_emu` gets the source path too: about 18 ms of 2.85 s.
- [x] Faster pixel copies in `SkiaBitmapFactory` and the TIFF encoder: [#18](https://github.com/pathomas/mige/issues/18).
  23 MP, 8 and 16 bits: RGB to RGBX 49 -> 16 and 65 -> 32 ms, TIFF 21 -> 8 and 36 -> 15 ms.
- [x] Cache look tables instead of searching the look files for every file: [#19](https://github.com/pathomas/mige/issues/19).
  1031 look files: 57 -> 0.5 ms for every photo after the first with the same look.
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
- [x] External tools: add a time limit, and kill the tool when reading its output fails: [#20](https://github.com/pathomas/mige/issues/20).
- [x] Mixed out-of-memory failure in a single-file conversion ends in a stack trace: [#21](https://github.com/pathomas/mige/issues/21).

## 4. Output model and CLI

- [x] **16-bit output.** `--bit-depth 16` renders DNGs at 16 bits (on the GPU
  like 8-bit since dngSharp 0.2.3) and writes PNG, TIFF and JPEG XL at 16 bits
  and AVIF at 12; 8-bit sources are converted with a note (user decisions,
  2026-12-27). Verified, steps a to f of Task 9 of
  `docs/superpowers/plans/2026-12-27-16-bit-output.md`: 8-bit TIFFs are
  byte-identical to `2e2ec24` and not slower, and GPU and CPU are within 1 code
  of 65535 on the 31 golden samples. Results, with batch time and memory:
  `docs/16-bit-output-2026-12.md`. Step g is the batch item in section 3.
- [x] 16-bit input from LibRaw raws: [#22](https://github.com/pathomas/mige/issues/22)
- [x] 16-bit PNG input, and HEIC over 8 bits: [#23](https://github.com/pathomas/mige/issues/23).
  HEIC over 8 bits is tested with a stand-in for `heif-dec` only: no real file was available.
- [x] HEIC with several images: [#30](https://github.com/pathomas/mige/issues/30).
  The main image is converted, with a note; `--all-images` converts them all.
- [x] Wide gamut / HDR output: colour space on `DecodedImage`, tagged AVIF and JXL: [#3](https://github.com/pathomas/mige/issues/3).
  M22: profiles of JPEG, PNG, WebP and HEIC input are used, and every output but sRGB is tagged. PQ or HLG
  output is left out (user decision, 2026-12-29): there is no Camera Raw HDR export to compare it with.
- [x] Add a `--color-space` option: [#24](https://github.com/pathomas/mige/issues/24)
- [x] **Pass a `DngHost`** (threads, allocation) so batch conversion can bound
  parallelism. Measured, not done: with four conversions at once, 4 or 8
  threads each gained at most 5% and lost up to 28%, with no clearly lower
  peak, and 8 threads slow a single conversion by 12-15%. dngSharp never reads
  `DngHost.Allocator`. The number of files at once bounds the memory. See
  `docs/batch-performance-2026-12.md`.
- [x] **An ordinary TIFF as input gave a wrong picture**, without an error or a note: `DngImageDecoder`
  claimed every `.tif`/`.tiff`, and dngSharp rendered it as raw data. M27: `TiffImageDecoder` reads the common
  kinds with up to 16 bits, and refuses the others with an error. The DNG decoder takes only files with the tag
  `DNGVersion`.
- [x] TIFF input: floating point samples of 16 and 32 bits (M28), read as linear light. Checked with a stacked
  picture of DeepSkyStacker: at most 3 of 65535 from Windows' reading. 24 and 64 bits are refused.
- [ ] TIFF input: a grey picture with floating point samples takes 18 bytes of memory for each pixel, as many as a
  colour one: 1.8 GB for 100 megapixels.
- [ ] TIFF input: fax compression (CCITT G3 and G4) is refused. SkiaSharp and .NET cannot unpack it, so it needs
  code of its own.
- [ ] TIFF input: tiles much larger than the picture are unpacked whole, so a small crafted file can cost much.
  The limit is 1400 times the size of the file. Measured with a picture of one pixel: 0.9 MB of LZW took 1.7 s
  (1.2 GB unpacked), and 0.6 MB of Deflate in one very wide tile took 600 MB of memory.
- [x] **Camera RAW mid tones were too dark:** `dcraw_emu` writes the BT.709 curve by default
  (`-g 2.222 4.5`), and mige took it as that of sRGB. mige now passes `-g 2.4 12.92`. Every camera RAW
  conversion is lighter than before (mid grey 118, was 104; in the dark tones up to 16 of 255). DNG is not
  changed.
- [ ] Apply Camera Raw edits to non-DNG raws: [#25](https://github.com/pathomas/mige/issues/25)

## 5. Upstream and housekeeping

- [x] Offer the global sliders and a white-balance override to dngSharp: [#26](https://github.com/pathomas/mige/issues/26).
  Posted as https://github.com/pathomas/dngSharp/issues/25 (white balance) and
  https://github.com/pathomas/dngSharp/issues/26 (sliders); texts in
  `docs/upstream/2026-12-30-dngsharp-*.md`.
- [x] White balance through dngSharp 0.2.5's `RenderSettings.WhiteXy` instead of gains on Stage 3. The colour
  matrices and the HueSatMap now follow the new white, and the Stage 3 copy (12 bytes a pixel) is gone. Every render
  with a white balance other than As Shot changes. The preset values are still not fitted.
- [ ] Offer the audit's render speed-ups to dngSharp: [#27](https://github.com/pathomas/mige/issues/27)
- [x] **dngSharp issue:** a 16-bit render through `IRenderBackend` and its GPU
  backend, and a parallel `Quantize16`. Posted as
  https://github.com/pathomas/dngSharp/issues/19 (text in
  `docs/upstream/2026-12-27-dngsharp-gpu-rgb16.md`). Released in 0.2.3:
  16-bit output renders on the GPU like 8-bit.
- [ ] On every dngSharp package bump: check the negative-exposure GPU parity test: [#28](https://github.com/pathomas/mige/issues/28)
- [x] **Speed tests (M6 sharpening, M9 post steps) assert in Release only.** The
  M9 one failed its 4 s budget in Debug (4.27 s; `2e2ec24` takes 3.9 to 4.0 s
  there, and both about 2.6 s in Release). Debug runs only print the times; the
  Release command is in `.github/copilot-instructions.md`.
- [x] Track the known dngSharp gaps Mige inherits: [#29](https://github.com/pathomas/mige/issues/29).
  On each dngSharp upgrade, review these against the new release and update this
  list and the DNG section of the README. Last checked for the bump to 0.2.5:
  no gap below changed.
  - CFA demosaic is bilinear and supports Bayer patterns only.
  - `ExtraCameraProfiles`, including their per-profile gain maps, are not read.
    The default IFD 0 profile and its gain map can still be used.
  - The historical `ShadowScale` / `Stage3Gain` report is stale: 0.2.5 reads
    `ShadowScale` and accounts for `Stage3Gain` in its raw-domain exposure ramp.
  - The historical saturated out-of-gamut clipping discrepancy improved with
    camera clipping and ProPhoto pinning. Upstream pinned a synthetic red-ramp
    regression test, but could not reproduce the exact original case.
  Check the upstream [remaining-work report](https://github.com/pathomas/dngSharp/blob/v0.2.5/docs/plans/remaining-work.md)
  (including its later corrections) and [TODO](https://github.com/pathomas/dngSharp/blob/v0.2.5/TODO.md)
  as well as the new release's sources. Re-run Mige's golden and GPU parity
  tests with the reference set and a device available; investigate any changed
  rendering before updating the recorded status.

## 6. Distribution

GitHub Releases carry one archive per platform. These later steps each point at
those archives; none has a GitHub issue yet.

- [x] JPEG XL compressed DNGs in the Linux and macOS archives. dngSharp's
  package held only part of libjxl there (https://github.com/pathomas/dngSharp/issues/21,
  `docs/upstream/2026-12-29-dngsharp-libjxl-packages.md`); 0.2.5 holds all of
  it. Linux: the three JPEG XL samples of the DNG SDK decode in a published
  mige, with every libjxl and Brotli library from its own folder (glibc 2.38
  at most). macOS: checked from the library lists only (each found beside the
  others, macOS 14), not from a render.
- [ ] Package managers: an own Scoop bucket, an own Homebrew tap, a winget
  portable manifest, and `dotnet tool` on nuget.org through trusted publishing.
  winget needs a local test that mige finds `tools` when started through its
  link.
- [ ] Linux packages: `.deb` and `.rpm` with nfpm, and an AUR `mige-bin`.
- [ ] Code signing: Windows (SignPath, Artifact Signing or Certum), and
  Developer ID with notarization on macOS. Which of these is open or worth its
  price is not decided.
- [ ] Installers and repositories, if users ask: Inno Setup or WiX, a macOS
  `.pkg`, an apt repository, homebrew-core.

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
  `--jobs`, `--bit-depth`, `--color-space`, `--all-images`.
- **Camera Raw develop (M2–M11):** every slider in the table below is applied,
  with "never silently ignore" reporting closed over the 266 reference DNGs
  (`CameraRawClosureTests`). Fitted so far: tone (M4, refitted in M11 Parts B,
  C and D), Saturation/Vibrance (M5), sharpening and colour noise (M6), local
  Highlights/Shadows (M9), the HDR edits' SDR curve (M11 Part C).
- **DevelopFit (M3, M10, M12):** sweeps and fits with proxies, resume,
  progress log and dashboard, compare reports with the spread guard, an
  honest memory budget with streamed full-size cases.
- **Release archives (M19):** a `v*.*.*` tag publishes self-contained archives
  for Windows x64, Linux x64 and macOS on Apple silicon with the five codec
  tools. First draft run on 2026-12-29: all jobs passed.
- **Release polish (M20):** each Linux and macOS library once instead of under
  up to four names (29.9 instead of 88.0 MB on Linux), GitHub actions on
  Node.js 24, a test for the third-party notices, clearer build errors.
  Draft run on 2026-12-29: all jobs passed; the Linux archive shrank from 78 to
  57 MB, the macOS one from 62 to 50.

| Camera Raw setting (`crs:`) | Where it plugs in | GPU | Status |
|---|---|---|---|
| Exposure2012 | `RenderSettings` (+ Stage 3 gain) | yes | negative split: a 0.65 linear Stage 3 gain plus a native remainder (M11 Part D) |
| Look / profile, Look `Amount` | `RenderSettings` | yes | done (M5) |
| Temperature, Tint, `WhiteBalance` presets | `RenderSettings` (the render's white) | yes | applied (M7); presets not fitted |
| Contrast, Highlights, Shadows, Whites, Blacks (2012) | profile tone curve | yes | fitted (M4, M11) |
| Local Highlights/Shadows | post step | no | fitted (M9, M23: `Local.ToneBlend` 0.73954) |
| Point and parametric tone curves, per channel | tone curve / post step | partly | applied (M8), not fitted |
| Saturation, Vibrance | look table | yes | fitted (M5); positive Vibrance from two Camera Raw exports ([#8](https://github.com/pathomas/mige/issues/8)); negative hand-set |
| HSL (8 colours) | look table | yes | applied (M8), not fitted |
| Colour grading / split toning | post step | no | applied (M9), not fitted |
| ConvertToGrayscale, B&W mix | look table | yes | applied (M9), not fitted |
| Clarity2012, Texture, Dehaze | post step | no | applied (M9), not fitted |
| Sharpness and modifiers | post step | no | fitted (M6); edge masking from two Camera Raw exports ([#8](https://github.com/pathomas/mige/issues/8)) |
| ColorNoiseReduction, LuminanceSmoothing | post step | no | colour fitted (M6); luminance applied (M9) |
| PostCropVignette*, Grain* | post step | no | applied (M9), not fitted |
| Crop, `CropAngle`, `HasCrop` | post step | n/a | exact; angle model from a Camera Raw export ([#8](https://github.com/pathomas/mige/issues/8)) |
| HDREditMode (SDR rendering of HDR edits) | profile tone curve | yes | fitted (M11 Part C) |
