# mige — Multi-Image Converter

A small, pluggable image *format conversion* tool/library for .NET 10. Point
it at an image file and it decodes the source format, then re-encodes it to
whatever output format was asked for:

```
mige photo.dng out.jpg
mige photo.dng out.png
mige photo.dng out.webp --format webp
```

## Build / run

```powershell
dotnet build Mige.slnx
dotnet run --project src\Mige.Cli -- <input> <output> [--format <fmt>]
```

```powershell
dotnet test Mige.slnx
```

runs the xUnit project `tests\Mige.Tests`. There is no separate lint step —
`dotnet build` (Nullable enabled, `LangVersion=latest`, 0 warnings) and the
tests are the gate.

Render tests read the DNG SDK samples and native `dng_validate` references
from a dngSharp checkout at `..\dngSharp` (next to this repo) or at
`MIGE_DNGSHARP_ROOT`; they skip when it is absent (a set but invalid
`MIGE_DNGSHARP_ROOT` does not fall back to the sibling folder). Set
`MIGE_GOLDEN_REQUIRED=1` to make a missing checkout a failure instead, so a
misconfigured machine cannot report green by skipping. GPU parity tests skip
without a CUDA/OpenCL device. CI has neither a checkout nor a GPU, so it runs
only the fake-based and option-parsing tests; run the full set locally. The
pinned 8-bit hash tests (`PinnedFact`/`PinnedTheory`, `EightBitOutputTests`)
skip outside Windows x64, so CI (Ubuntu) does not run them either: run them
locally after any change to pixel code.
The two speed tests (`DetailPerformanceTests`, `PostStepBenchmarkTests`) assert
their time budget in a Release build only; the Debug gate just prints times. So
run them separately in Release, with nothing else running:

```powershell
$env:MIGE_GOLDEN_REQUIRED = '1'
dotnet build Mige.slnx -c Release
dotnet test tests\Mige.Tests -c Release --no-build --logger "console;verbosity=detailed" --filter "FullyQualifiedName~DetailPerformanceTests|FullyQualifiedName~PostStepBenchmarkTests"
```

Without the reference set they skip, or fail with `MIGE_GOLDEN_REQUIRED=1`; the
other reference-set tests always skip.

Don't copy Adobe's samples or dngSharp's golden TIFFs into this repo.

A normal `dotnet build` never touches git/CMake/native toolchains and never
needs the optional codec tools below to be present — every native codec
project degrades to throwing a `*NotAvailableException` at runtime if its
external tool isn't found. Building/fetching those tools is opt-in (see
"Native codec tools" below) and slow (minutes), so don't run the `Get-*.ps1`
scripts unless you're actually working on that codec or asked to verify it
end-to-end.

`Mige.Codecs.Dng` consumes dngSharp as the `DngSharp.Dng.Sdk` NuGet package
(published from the sibling `H:\git\dngSharp` repo to nuget.org), not a local
`ProjectReference`. `Mige.Codecs.Dng.Gpu` adds the `DngSharp.Dng.Sdk.Gpu`
package (ILGPU), which pins `DngSharp.Dng.Sdk` to the **same exact version**:
bump both together in `Directory.Packages.props`, and recheck
`DeviceMemoryLimit.RequiredBytes` against what `GpuRenderPipeline.Render`
allocates. Treat `H:\git\dngSharp` as
**read-only reference material** — never modify it, and never `git checkout`
in it (read other versions with `git show <tag>:<path>`).

`DngImageDecoder` must render through dngSharp's public `DngRenderer`
(`Prepare` → `IRenderBackend.RenderRgb8` / `DngRenderer.RenderRgb8`, or
`RenderRgb16` of either for 16-bit output), not by
re-wiring dngSharp's pipeline stages itself:
`DngRenderer` is what dngSharp validates against native `dng_validate`. Mige
turns the rendered image upright itself (`ImageTurn`, both depths, in parallel);
`ImageTurnTests` compares it with dngSharp's `OrientedImage.Rotate` for every
orientation. To
check a change, run `dotnet test Mige.slnx` with the dngSharp checkout
present: it renders the 31 golden samples (14 DNG SDK + 17 synthetic) on the CPU
and (with a device) the GPU and diffs both against dngSharp's native renders
(`tests\golden\<sample>\rendered.tif`): within 1 code on all except
`24_synthetic_triple_illuminant` (within 4); GPU-vs-CPU parity is also
checked on 5 samples within 2 codes, and at 16 bits on 7 within 16 codes of
65535. With no `--gpu` option Mige renders on the GPU when one is available
(default `auto`), falling back to the CPU. 16-bit renders (`--bit-depth 16`)
do the same through `RenderRgb16`, never through 8 bits. A file with an HDR
profile is rendered with `RenderLinear`, on either too, rolled off (`HdrRollOff`)
and then quantised, both on the CPU and outside the backend's lock, because
`RenderRgb8/16` give linear light for it, clipped at white
(`DngDevelop.Render8`/`Render16`; `GpuHdrParityTests` compares the devices).

The GPU backend (`GpuDngRenderBackend`) is optional and must never make a
conversion fail: no device, a declined file (`CanRender` false) or a GPU
exception all fall back to the CPU render. After a device out-of-memory error
(`DeviceMemoryLimit.IsOutOfDeviceMemory`, by error code, never by message) it
declines renders that need at least as much device memory for its lifetime, with
a note at the first skip (again at the first skip after a smaller render fails
and lowers the limit), and runs a garbage collection, because dngSharp can leave
an upload buffer that only a finalizer frees. ILGPU does not work under
NativeAOT/trimming (its `Context` fails to initialize), so keep it out of
`Mige.Codecs.Dng` and out of any AOT-published host.

### Decoder overlap rule

At most one decoder accepts a file. Preserve this when adding decoders.

- `Mige.Codecs.Dng`'s `DngImageDecoder` claims `.dng`/`.tif`/`.tiff`, and
  `Mige.Codecs.Common`'s `TiffImageDecoder` claims `.tif`/`.tiff`. The tag
  `DNGVersion` decides (`DngSignature.IsDng` in `Mige.Core`): with it the file is
  a DNG, without it an ordinary TIFF.
- `Mige.Codecs.LibRaw`'s `LibRawImageDecoder` claims every other camera RAW
  extension (`.cr2`, `.nef`, `.arw`, ...) but **never** `.dng`/`.tif`/`.tiff`.
  A camera RAW without its extension that is built like a TIFF is refused by
  `TiffImageDecoder`; its small preview must never come out as the picture.
- When no decoder or several claim an extension, `DecoderRegistry` asks
  `IImageDecoder.CanDecode(Stream)`; override it when the first 16 bytes are not
  enough. The first registered decoder wins a tie (before, it was in practice the
  last). `TiffImageDecoder` is registered before `DngImageDecoder`, so a `.tif`
  that is neither gets its error.

### TIFF input and new packages

Mige reads ordinary TIFFs with its own code (`Tiff*.cs` in `Mige.Codecs.Common`),
because SkiaSharp has no TIFF codec; it uses SkiaSharp for JPEG data and
`ZLibStream` for Deflate. `BitMiracle.LibTiff.NET` is for the tests only, by the
user's decision. **Ask the user before a new package becomes part of what ships**;
`ThirdPartyNoticesTests.Only_these_packages_ship` lists those that do.

### Camera Raw develop (`Mige.Codecs.Dng/Develop`)

`--xmp-develop` (and `--set`) apply Camera Raw `crs:` settings.
`DevelopRenderer.Plan` turns `DevelopSettings` plus `DngDecodeOptions` into a
`DevelopPlan`; `DngDevelop.Render` applies the `--set` overrides and executes
the plan on the GPU or CPU backend. `DngImageDecoder` picks the settings source
(sidecar or embedded XMP) and adds the file-name prefix and dedup to the notes.
A new slider is added by extending `Plan`, never by editing the decoder or CLI.
It plugs into one of four places, the first three of which run on both backends:

1. `RenderSettings` (`Exposure`, `Look`, `RecoverHighlights`, ...). In a
   develop render a negative exposure (`--exposure` plus `Exposure2012`) is
   split, with highlight recovery (`RecoverHighlights`) on: the share
   `Tone.NegativeExposureLinearShare` (default 0.65, fitted on the reference
   set in M11 Part D) is a uniform Stage 3 gain (on a copy, after a highlight
   rebuild and with a black-point offset, both for the render's white) and the rest a
   native render exposure, `LinearNegativeExposure` off. At share 1, with
   `--linear-negative-exposure`, or with an HDR (overrange) profile, where
   dngSharp's render does not recover highlights, the whole exposure renders
   in dngSharp's linear mode instead. Renders without develop stay native.
2. A profile override: a copy of the camera profile with a changed tone curve
   or look (HSV) table, via `RenderSettings.ProfileOverride`. The tone curve
   is one (`Develop/Tone`): `ToneSliders`, `ToneCurvePanel` (parametric and
   master point curve) and `HdrSdrCurve` (the SDR rendering of an HDR edit,
   `HDREditMode`; while it applies, non-zero `SDR*` sliders are reported) are
   composed in the order sliders, parametric, point, HDR edit SDR curve into a
   single `ProfileToneCurve.WithGammaCurve` call, which puts the result after
   the profile's curve; SDR only, once per plan. Look-table edits go
   through `LookTableBuilder.WithEdit` (built on `LookTableBuilder.Compose`),
   composed after any tone override (`Develop/Color`: `ColorSliders` is
   Saturation and Vibrance, then `HslAdjust` is HSL, then `GrayscaleMix` is
   grayscale and the B&W mix, the last edit, which skips HSL; `HueBands` is the
   shared eight-band hue model).
3. The render's white, `RenderSettings.WhiteXy`: white balance
   (`Develop/Balance`: `WhiteBalanceResolver` turns the settings into a target
   white or a "not applied" note; resolved after every profile override). The
   colour matrices, the HueSatMap and the camera white follow it, so anything in
   `Plan` that needs one of them must pass `WhiteXy` on, and Stage 3 is not
   touched. dngSharp ignores an invalid white without a word, so every target must
   be a valid one. `--set Temperature`/`Tint` without
   `WhiteBalance` implies Custom. Preset values are `DevelopTuning` entries.
4. Post-render pixel steps (`IPostRenderStep`): crop (with its angle), the
   per-channel point curves (`ChannelCurveStep`, position 2), spatial filters
   and M9's effects (luminance noise reduction, Dehaze, Clarity/Texture, local
   Highlights/Shadows, colour grading, vignette, grain). CPU only. Post steps
   take their place from `DevelopRenderer.PostStepOrder`, the one list that
   orders them; a new step is inserted at its place there. A step never mutates
   its input and parallelises over rows (`Parallel.For`). It takes 8-bit and
   16-bit images and returns the depth it was given: read and write pixels
   through `PostPixels`/`Luma`, or with one kernel generic over the sample and
   `ISample<T>` (`Sample8`, `Sample16` in `Develop/Post/Samples.cs`), chosen
   once by `DecodedImage.BitDepth`, with no delegate or interface call per
   sample. Nothing on the way may go through 8 bits, and 8-bit output must stay
   byte-identical (`EightBitOutputTests` holds the hashes; never update one to
   make a refactoring pass). Add a new step to `PostStepCases`, which runs it at
   both depths. The shared helpers:
   `PostPixels` (`Develop/Post`: float planes, Rec.709 luma, the luma change
   added to R, G and B, size scaling by `max(W,H)/6000`, slider reading with
   clamp-and-note), `GuidedFilter` (the edge-aware filter; guide and input the
   same array takes a faster path with the same bits, its merged passes must
   give the bits of `ReferenceGuidedFilter` in the tests, and its row kernels
   are `AggressiveOptimization`, or a single conversion runs them unoptimised)
   and `GaussianBlur`
   (`Develop/Detail`). `PlaneScratch` (`Develop/Post`) lends float planes within
   one render, and `DngDevelop.ApplyPostSteps` opens a per-thread scope, which
   holds at most two idle planes (`MaxIdle`, for the peak of a batch): rent
   only a temporary that never leaves its method (not returned, kept in a
   result or captured), write every element before reading it, and return it
   before the method ends. Grain is seeded from `DngDecodeOptions.SourceName` (the
   decoder sets the file name, DevelopFit the case's): FNV-1a 32-bit over the
   UTF-8 of the lower-case name (0 without one), counter-based noise, never
   `string.GetHashCode`. Local Highlights/Shadows: a share `Local.ToneBlend` of
   the two sliders moves from M4's global curve into `LocalToneStep`, a
   base/detail step with the same Shadows and Highlights terms, so on a flat
   grey region the two approximately add up to M4's curve (exactly only with
   Contrast, Whites and Blacks at 0; the fit absorbs the rest). At 0 there is
   no step and the whole of both sliders is in the global curve, with the
   refitted strengths, so not M8's output (M8's `Tone.*` values were
   `HighlightsStrength` 0.158 and `ShadowsStrength` 0.0567, with M4's
   `HighlightsStart` 0.567, `ShadowsEnd` 0.613 and `BlacksStrength` 0.122).
   The share, its radius and epsilon and the two strengths were
   fitted together on the reference set (M9 Part A); M11 Parts B, C and then D
   refitted the `Tone.*` values, the two strengths among them. M23 refitted the
   share (0.73954), the epsilon (0.107866) and the strengths of all five tone
   sliders; the radius (299) stayed. `Local.ToneEdgeWeight` is on (1, the user's
   decision, not fitted): the base's epsilon is divided per window by its variance
   over the image's mean variance, for a smaller halo beside strong edges
   (`GuidedFilter.ApplyWeighted`; at 0 the bits of the plain filter). A refit must
   keep the halo limit in `LocalToneStepTests`. Judge the weight at full size:
   DevelopFit's proxies of cropped files take the mean variance of the whole frame.

**Never silently ignore a setting.** A setting that is present, non-default and
not applied must appear in the single `Camera Raw settings not applied: ...`
note; look and crop problems are separate notes of their own, and so are the
detail steps' (`sharpening: ...`, `colour noise reduction: ...`, for example a
colour noise radius that rounds to 0) and the M9 steps' (a value clamped to
its range, `PostCropVignetteAmount 500 clamped to 100`, or
`post-crop vignette not applied: unknown style <v>`). A tone or colour slider,
a parametric region (`ParametricShadows`, ...) or an HSL slider outside -100 to
100 is clamped with the same kind of note, `Contrast2012 150 clamped to 100`,
when the slider is applied (one that is declined, or HSL in grayscale, gets no
clamp note). Under a Custom white balance that is not
applied, a Temperature or Tint that is present is listed, whatever its value.
`DevelopRenderer.Plan` builds the list from `CameraRawDefaults.IsActive` over
`CameraRawDefaults.KnownSliders` (numeric sliders, with a default each; a
colour-grade or split-toning hue counts only with its saturation) and
`CameraRawDefaults.OtherChecks` (white balance other than As Shot,
`ConvertToGrayscale`, point tone curves that are not the identity or not
usable, and non-empty masks, retouching, point colour and lens blur, read from
`DevelopSettings.Structured`; a curve, white balance or grayscale conversion
the plan applies is filtered out again through its applied set, so only one
that cannot be applied, such as grayscale without a camera profile, or an
invalid curve is reported), a
`CameraProfile` other than the rendered profile (`PreparedNegative.Profile.Name`; its `LookTable` goes with it), plus
every `--set` name the plan did not apply whose value is not the one that does
nothing.
Names that change nothing on their own (metadata, and modifiers of another
slider) are listed in `CameraRawDefaults.NoEffect`. Any other `crs:` name
that is present (not empty, not `False`) and in none of those lists nor applied
(an inline look table, `crs:Table_<digest>`, counts as applied with the look)
goes in a separate `unrecognised Camera Raw settings: ...` note
(`DevelopPlan.Unrecognised`), and a `ProcessVersion` below 6.7 (pre-2012) gets
its own note. The reference-set test `CameraRawClosureTests` fails when any
`crs:` name with a non-default value in the 266 reference DNGs is in none of
applied, reported or `NoEffect`, or when the catch-all reports anything there;
extend one of those lists when it does. When a slider becomes applied, remove it from
the reported checks in the same change. Source order: `--set` >
sidecar `<name>.xmp` > embedded XMP > Camera Raw defaults (floating-point DNGs
only); a broken sidecar
falls back to the embedded XMP with a note and never fails the conversion, and
so does a sidecar with no `crs:` content at all. A floating-point DNG
(`DngSource.IsFloatingPoint`) whose settings have no
`crs:ProcessVersion` (a file Camera Raw never processed, or no XMP at all) gets
`CameraRawDefaults.Unprocessed` underneath (`DevelopSettings.Under`, applied
last in `XmpSidecar.ReadSettings`): the Adobe Color look, named by name, UUID
and table digest only (no top-level `CameraProfile`, so the file's own profile
renders), Sharpness 40, colour noise reduction 25, HDR editing (`HDREditMode` 1,
`HDRMaxValue` +4) and every other slider at 0, with the note
`no Camera Raw settings: Camera Raw defaults applied (...)`. An integer DNG gets
no defaults and no note (the user's decision: the gain was measured on
floating-point files only). A look without a
point curve in its packet (the defaults' Adobe Color, for one) takes the
`crs:ToneCurvePV2012` of the installed look preset with its UUID (else its table
digest) from the look directories (`LookPresetCurve`, cached per directory
set). `LookReader` finds a look's table in those directories and keeps it per
table digest and directory set; a table not found is searched again for the
next photo, because dngSharp skips a locked file without a word. For the defaults' look a missing curve is the note
`look 'Adobe Color': tone curve not found; install Camera Raw profiles or pass --look-dir`.
Never copy a preset's data into the repo: tests make their own. Every decoder note names the file
(`Dng decoder: <file name>: ...`). The `--set` names in
the README come from `CameraRawDefaults.KnownSliders` plus the crop,
white-balance, detail-modifier, parametric-split, grayscale, B&W-mix and M9
modifier names in `src/Mige.Codecs.Dng/Develop/CameraRawSet.cs`, which also
holds the ranges of the M9 names and of the tone and colour sliders
(Contrast2012, Highlights2012, Shadows2012, Whites2012, Blacks2012, Saturation
and Vibrance), the four parametric regions and the 24 HSL sliders, all -100 to
100 (`CameraRawSet.TryGetRange`); keep them in sync.

**Fitting harness.** `tools/DevelopFit` renders the reference set through
`DngDevelop` and reports ΔE2000 per file and per slider group, and sweeps or
fits coefficients (usage: `docs/develop-fit.md`). Coefficients live in the
`DevelopTuning` registry, which `DngDecodeOptions.Tuning` carries: a new
slider's coefficients go in `DevelopTuning.Known` and are fitted with
DevelopFit. A fitted value becomes the parameter's `Default`, and the fit's
`fit.md` goes into the commit message.

Reference set: `H:\git\dngSharp\tests\testdata` holds 266 DNGs with embedded
Camera Raw XMP and, for most, a Camera Raw reference JPEG `<name>.jpg`
(ignore the `*.cpu.test.jpg`/`*.gpu.test.jpg` files, which are dngSharp's own
renders). It is **read only**: never write into it or into any part of
`H:\git\dngSharp`; write conversion output to a scratch folder. The current
distance to those references is in `docs/develop-baseline-2026-12.md`.

## Native codec tools ("shell out to a CLI, don't vendor C/C++")

This is the load-bearing convention of the whole codebase: **mige never
vendors or statically links third-party C/C++ image codec source.** Instead,
each native-backed codec project follows this exact pattern (see
`Mige.Codecs.Jpegli`, `Mige.Codecs.LibRaw`, `Mige.Codecs.Heif`,
`Mige.Codecs.Avif` for four working examples):

1. **`<Codec>ImageEncoder`/`<Codec>ImageDecoder`** — implements the
   `Mige.Core` interface, writes the `DecodedImage` to a temp file in
   whatever format the CLI tool accepts (PPM, PNG, ...), shells out to the
   tool via `ExternalTool.Run` (`Mige.Core`), reads the result back, cleans up temp files.
   Throws `<Codec>NotAvailableException` (a small custom exception per
   codec) if the process fails to start; an encoder also if it exits
   non-zero, where a decoder (HEIF, LibRaw) throws `MigeConversionException`.
   A decoder that reads its tool's output with `SkiaImageReader` passes
   `applyOrientation: false` when the tool has already turned the image.
   HEIF: when `heif-dec` writes numbered files (several images) or fails
   without writing any, a second run
   on a temporary copy, with every item but the `pitm` one hidden
   (`HeifMainImage`), gives the main image; never guess which numbered file it is.
   For `--all-images`, `DecodeAll` (`IMultiImageDecoder`) reads the numbered files
   of the one run, in number order, and fails before the first image when any is
   missing or not decoded.
2. **`<Tool>Locator`** — a static resolver with a fixed lookup order:
   explicit override property → a `MIGE_<TOOL>_PATH` environment variable →
   `tools\<codec>\<rid>\<tool>(.exe)` beside the application (the copy a
   release carries, which wins over `PATH`) → `PATH` → a repo-local
   `tools\<codec>\<rid>\<tool>(.exe)` path (found by walking up from
   `AppContext.BaseDirectory`).
3. **`<Codec>.csproj`** — `IsAotCompatible=false` (Process shell-out, no
   native interop), a `RepoRoot` MSBuild property, and an opt-in
   `Fetch<Codec>` property (default `false`) wired to a `Get<Codec>`
   `BeforeTargets="Build"` target that runs `build\Get-<Codec>.ps1` only
   when `-p:Fetch<Codec>=true` is passed.
4. **`build\Get-<Codec>.ps1`** — the one supported way to obtain the tool.
   Idempotent (no-ops only when both the tool and the `VERSION.txt` beside it
   are there; `-Force` rebuilds). Fetches the upstream repo, at the ref pinned
   in `build\tool-versions.psd1`, into `build\vendor\` (git-ignored), builds
   it (via the vendored, pinned vcpkg for dependencies + a direct CMake/MSBuild/autotools build of
   the actual tool — **vcpkg's own ports for these libraries frequently
   don't build the CLI apps you need**, e.g. neither `libheif` nor `libavif`
   vcpkg ports pass the flag that builds `heif-dec`/`avifenc`, so those must
   be built directly against vcpkg-supplied dependency libraries instead of
   through vcpkg's port), and copies the resulting binary + dependent shared
   libraries, `VERSION.txt` and the licence texts to `tools\<codec>\<rid>\`
   (git-ignored — see `.gitignore`). The helpers are in `build\ToolBuild.ps1`.

`ExternalTool.Run` gives each run a time limit (10 minutes, or
`MIGE_TOOL_TIMEOUT` seconds) and kills the tool and its process tree at it or
when reading its output fails (of a tool that has already ended, its children are
found on Windows only); its time-out is a `MigeConversionException` with a `TimeoutException`
inside, which a decoder must not replace with another error.

Run one directly when you need a working tool for local testing:

```powershell
build\Get-Jpegli.ps1     # cjpegli  (google/jpegli, JPEG encoder)
build\Get-LibRaw.ps1     # dcraw_emu (LibRaw, RAW decoder)
build\Get-Heif.ps1       # heif-dec  (libheif, HEIC/HEIF decoder; decode-only, see below)
build\Get-Avif.ps1       # avifenc   (AOMediaCodec/libavif, AVIF encoder)
build\Get-JpegXl.ps1     # cjxl      (libjxl, JPEG XL encoder)
```

Each takes several minutes on first run (native build from source) and is a
no-op on rerun unless `-Force` is passed. All of them require `git`, and on
Windows a Visual Studio C++ workload (CMake/Ninja are resolved via `vcpkg
fetch cmake`/`vcpkg fetch ninja` rather than relying on a system install,
but `Get-Jpegli.ps1` uses the ones of Visual Studio, `Get-JpegXl.ps1` takes both
from `PATH` when no vcpkg is there yet, and these two always want a `cmake` on
`PATH` —
see any `Get-*.ps1` for the exact `vswhere`/`vcvars64.bat` dance used to pin
the newest installed MSVC toolset).

**Licensing matters here and is deliberate:** `Mige.Codecs.Heif` is
**decode-only** on purpose — HEIC *encoding* needs the GPL-2.0-or-later x265
HEVC encoder, and `Get-Heif.ps1` never builds/links it to keep mige's
dependency licensing permissive-ish; only libde265 (LGPL/commercial dual)
is built. When adding a new native codec, check the licensing of anything
you'd need to link and prefer the permissive path (mirroring how
`Mige.Codecs.Avif`'s dependency chain — aom/libyuv/libjpeg-turbo/libpng/zlib
— is entirely BSD/MIT/ISC/IJG/zlib-licensed) or make the same
decode-only/encode-only tradeoff HEIC made if there's no way around a
copyleft dependency.

## Release

A tag `v*.*.*` starts `.github/workflows/publish.yml`; a manual run of it makes
a draft prerelease. It calls `build-tools.yml`, which builds the five tools for
`win-x64`, `linux-x64` and `osx-arm64` and checks them with
`build\Test-Tools.ps1`. It then publishes mige self-contained (no AOT, no
trimming), puts the tools in (on Windows also the Visual C++ runtime DLLs that
each folder needs, `build\Add-VcRuntime.ps1`), checks the unpacked archive with
`build\Test-Release.ps1`, and attaches the three archives, the source of the
LGPL libraries (`build\Get-ToolSources.ps1`) and `SHA256SUMS` to a GitHub
Release. A tag with `-` in it is a prerelease.

`build\tool-versions.psd1` pins every source the scripts fetch: bump a tool by
changing it. `LibDe265` must match the overlay port in `build\vcpkg-overlay`.
`THIRD-PARTY-NOTICES.md` repeats the refs and the package versions by hand, so
change it in the same commit, also for a package bump.

The runtime DLLs come from the Visual Studio of the machine that publishes, so a
runtime fix reaches users with the next release.

## Key conventions

- **Central package management**: package versions live in
  `Directory.Packages.props`, not individual `.csproj` files. SkiaSharp is
  pinned to `4.148.0` specifically to match `H:\git\dngSharp`'s
  `Directory.Packages.props` so both solutions can be built side by side
  without conflicts.
- **`Mige.slnx`** (the new XML slnx solution format, not `.sln`) must be
  updated with a `<Project Path="..."/>` entry for every new project.
- **EncodeOptions.Quality** (0–100, higher = better) is the single quality
  knob every encoder maps onto its own tool's quality flag (e.g. jpegli's
  `--quality`, avifenc's `--qcolor`/`--qalpha`) — reuse this convention
  rather than adding per-codec quality types.
- **Bit depth**: `DecodedImage` holds 8-bit (`Pixels`) or 16-bit (`Pixels16`)
  samples, and reading the wrong one throws. `EncodeOptions.BitDepth` (8 or 16)
  reaches the decoder in `DecodeContext.BitDepth`; a decoder that cannot give 16
  returns an 8-bit image, never a padded one, and `ImageConverter` notes it.
  Camera RAW gets 16 from `dcraw_emu -6`; a 16-bit PNG, also the one `heif-dec`
  writes for a HEIC over 8 bits, is read with `SkiaImageReader.Decode`, because
  SkiaSharp gives only 8. A 16-bit TIFF keeps its bits in `TiffImageDecoder`; one
  with floating point samples is linear light, unless a usable profile has a curve,
  and gets the curve of sRGB before it becomes 16-bit numbers, or its dark tones
  would be lost. An
  encoder states its limit in `IImageEncoder.MaxBitDepth` (default 8); with more
  than 8 it must accept 16-bit images and reduce them itself (AVIF to 12). The
  CLI's `BitDepthOption.Check` reads that limit, so a new format needs only to
  be registered in `Program.RegisterBuiltIns` and listed in
  `Program.BuiltInFormats`.
- **Colour space**: `EncodeOptions.ColorSpace` (sRGB by default; null for that of
  the source) reaches the decoder in `DecodeContext.ColorSpace`.
  - **The decoder converts, the encoder only tags.** A decoder gives the image in
    the space asked for and says so in `DecodedImage.ColorSpace`; an encoder never
    changes numbers, tags every space but sRGB (`IccProfile.For`, `ProfileTag`, or
    codes), and writes sRGB with the same bytes and tool arguments as ever, without
    a tag.
  - `ImageConverter` notes an image in another space than asked for. A decoder that
    has given a note of its own sets `DecodedImage.ColorSpaceNoted`.
  - A profile that cannot be used never fails a conversion: `ColorConversion.NotUsed`
    keeps the numbers as sRGB, with a note. An untagged or sRGB input keeps its
    exact numbers (floating point TIFFs are the exception to both). Read profiles with `ColorTag`, `FromIcc`, `FromCicp` and
    `FromTagged` (`Mige.Codecs.Common`), which hold these rules.
  - Mige makes its own ICC profiles; no profile file of others enters the repo or a
    release. Conversions use mige's own numbers (`RgbNumbers`), because Skia's are
    less exact. `ColorConversion.Skia` gives a new object per call, which the caller
    may dispose; never share one.
  - DNGs render into the space through `RenderSettings.ColorSpace`. dngSharp uses the
    curve of sRGB for all, and the post steps were fitted for it, so a space with
    another curve (`DngDevelop.HasOwnCurve`) renders at 16 bits and gets its curve
    after the post steps (`ColorConversion.FromSrgbCurve`), the last thing done. A
    post step that looks different in a wide space is named in the
    `fitted for sRGB` note in `DngDevelop.Render`.
  - The tests read AVIF and JPEG XL files with the tools' own libraries at fixed
    struct offsets, for one version each: after a bump of `LibAvif` or `LibJxl`,
    check the offsets and the versions in `tests/Mige.Tests/Support/ToolReaders.cs`,
    or those tests only skip.
- **All images**: a decoder of a format that can hold several images also
  implements `IMultiImageDecoder`, and gives them one at a time.
  `ImageConverter.ConvertAll` writes them to `<name>-1.<ext>`, `<name>-2.<ext>`, ...
  A single file overwrites; `BatchConverter` never does: it claims every input and
  planned output first, and an item whose numbered name exists or is claimed
  (compared without case) fails with nothing written.
- **CLI options** that change how files are converted are tested through
  `Program.RunAsync` with fake codecs (`ProgramRunTests`), so a parsed value that
  never reaches the converter fails a test.
- **`Mige.Codecs.Common`** holds the SkiaSharp-based encoders (jpg/png/webp)
  and is also referenced by other codec projects that need a throwaway
  intermediate format — e.g. `Mige.Codecs.Avif` reuses its `PngImageEncoder`
  to produce a temp PNG before handing it to `avifenc`, since `avifenc`
  doesn't reliably accept raw PPM.
- Format tokens passed to `--format`/`CanEncode` are matched
  case-insensitively and are plain lowercase strings (`"jpg"`, `"png"`,
  `"webp"`, `"jpegli"`, `"avif"`, `"jxl"`) — not file extensions with dots.
