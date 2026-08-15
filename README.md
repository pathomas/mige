# mige — Multi-Image Converter

A small, pluggable image *format conversion* tool and library for .NET 10.
Point it at an image file and it decodes the source format, then re-encodes
it to whatever output format you asked for.

```
mige photo.dng out.jpg
mige photo.dng out.png
mige photo.dng out.webp --format webp
```

Today it can decode **DNG** (via the sibling
[`Dng.Sdk`](https://github.com/) .NET port of Adobe's DNG SDK, referenced
read-only from `D:\git\dng`) and encode **JPEG / PNG / WebP**. The whole
point of the architecture below is that more decoders and encoders can be
added later — other RAW formats, HEIC, more PNG/TIFF codecs, etc. — without
touching the core or the CLI.

## Architecture

```
Mige.Core              — format-agnostic abstractions + orchestration
Mige.Codecs.Dng        — IImageDecoder for .dng/.tif via Dng.Sdk + Dng.Sdk.Jxl
Mige.Codecs.Common     — IImageEncoder for jpg/png/webp via SkiaSharp
Mige.Codecs.Jpegli     — IImageEncoder for "jpegli" via google/jpegli's cjpegli
Mige.Cli               — `mige <input> <output> [--format <fmt>]`
```

### `Mige.Core`

- **`DecodedImage`** — the common currency between every decoder and
  encoder: `Width`, `Height`, and an RGB24 (`byte[]`, interleaved R/G/B,
  row-major) pixel buffer.
- **`IImageDecoder`** — `CanDecode(string path)` / `CanDecode(ReadOnlySpan<byte> header)`
  for extension + magic-byte matching, and `Decode(Stream) → DecodedImage`.
- **`IImageEncoder`** — `CanEncode(string format)` and
  `Encode(DecodedImage, EncodeOptions) → byte[]`.
- **`DecoderRegistry`** / **`EncoderRegistry`** — mutable registries
  (`Register(...)`) that hosts populate at startup; `Resolve(...)` picks a
  decoder by extension (falling back to TIFF/DNG magic-byte sniffing for
  ambiguous/extension-less files) or an encoder by format string.
- **`ImageConverter`** — the single orchestration entry point: resolves a
  decoder and encoder from the registries, decodes, encodes, writes the file.
  Throws `MigeConversionException` with a clear message when no decoder/
  encoder is registered for a given input/output.

### `Mige.Codecs.Dng`

`DngImageDecoder` claims `.dng`/`.tif`/`.tiff` files (confirmed via TIFF
magic bytes `II*\0` / `MM\0*`) and drives the `Dng.Sdk` render pipeline the
same way `Dng.Validate`'s `RenderAndSave` does:

`CodecRegistry` (Uncompressed + Deflate + LosslessJpeg, + `JxlDecoder` when
available) → `StripReader.ReadStage1` → `Stage3Builder.CanBuild` guard →
`Stage2Builder.Build` (linearize) → `Stage3Builder.Build` (demosaic/
passthrough) → `OpcodeList3Applier.Apply` (lens-CA correction) →
`ImageCrop.Crop` (DefaultCropArea ?? ActiveArea) →
`Stage3Renderer.ResolveCameraToXyzD50` + `Stage3Renderer.Render` (camera
color transform) → `HdrToneMapper.Apply` (HDR → SDR) →
`Stage3Renderer.GammaAndQuantize` (final RGB24 buffer).

Transparency-mask compositing (native's depth/portrait-mode handling) is
intentionally **not** ported — decode still works correctly without it; it's
a nice-to-have for later, not required for format conversion.

This project references `Dng.Sdk` and `Dng.Sdk.Jxl` by `ProjectReference` to
their `.csproj` files under `D:\git\dng\src\`. That checkout is treated as
read-only reference material — mige never modifies it.

### `Mige.Codecs.Common`

SkiaSharp-based `IImageEncoder`s for JPEG, PNG, and WebP (SDR, 8-bit). Pinned
to the same SkiaSharp version (`4.148.0`) as `Dng.Sdk.Preview` so both
solutions can be loaded/built side by side without version conflicts — but
this project does **not** depend on `Dng.Sdk.Preview` itself, keeping output
encoding fully decoupled from any one decoder library.

### `Mige.Codecs.Jpegli`

`JpegliImageEncoder` claims the `"jpegli"` output format (opt-in via
`--format jpegli` — it does **not** claim `jpg`/`jpeg`, which stay mapped to
`Mige.Codecs.Common`'s SkiaSharp encoder) and produces JPEG bytes using
Google's [jpegli](https://github.com/google/jpegli) encoder, which is
libjpeg62 ABI-compatible but generally yields smaller files at equal
perceptual quality than a standard libjpeg encode.

mige doesn't build or bundle jpegli in-repo — see **"Getting jpegli"** below
for how a `cjpegli` binary is fetched/built, and where
`CjpegliLocator.Resolve()` looks for it (an explicit override, the
`MIGE_CJPEGLI_PATH` environment variable, `PATH`, then
`tools\jpegli\<rid>\` at the repo root).
`DecodedImage`'s RGB24 buffer is written to a temporary PPM (P6) file — one
of `cjpegli`'s supported inputs — `cjpegli --quality=<N>` is run on it, and
the resulting JPEG bytes are read back and the temp files cleaned up.
Encoding fails with a clear `JpegliNotAvailableException` if `cjpegli` can't
be found or exits non-zero.

#### Getting jpegli

`build\Get-Jpegli.ps1` is the one supported way to obtain `cjpegli`:

```powershell
build\Get-Jpegli.ps1            # first run: fetch + build (a few minutes)
build\Get-Jpegli.ps1            # later runs: no-op, cjpegli already present
build\Get-Jpegli.ps1 -Force     # re-fetch + rebuild from scratch
```

It shallow-clones `google/jpegli` (plus just the `highway`, `lcms`, `skcms`
and `libjpeg-turbo` git submodules its CMake build needs — not the full
`googletest`/`testdata` submodules, which are test-only) into
`build\vendor\jpegli` (git-ignored), configures a Release, statically-linked,
tools-only build (no GIF/PNG/WebP/OpenEXR/tests/benchmarks/devtools — mige
only needs PPM in, JPEG out), builds just the `cjpegli` target via CMake +
Ninja using the MSVC toolchain VS2022 already provides (auto-discovered with
`vswhere`, no separate CMake/Ninja install needed), and copies the resulting
binary to `tools\jpegli\<rid>\cjpegli.exe` (also git-ignored) — one of the
locations `CjpegliLocator` searches automatically, so no PATH/env var setup
is required afterwards.

This is opt-in, not part of a normal `dotnet build`, since it needs git,
CMake, and a C++ toolchain, and a from-source native build is too slow to
put in every dev/CI inner loop. To fetch it as part of a build instead of
running the script directly:

```powershell
dotnet build src\Mige.Codecs.Jpegli -p:FetchJpegli=true
```

Requires `git`, `cmake`, and — on Windows — Visual Studio 2022 with the
"Desktop development with C++" workload.

### `Mige.Cli`

```
mige <input> <output> [--format <fmt>]
```

Registers the built-in DNG decoder and JPEG/PNG/WebP/jpegli encoders into
the default (process-wide) registries at startup, then calls `ImageConverter`.
`--format` overrides the format inferred from `<output>`'s extension. Clear,
non-crashing error messages for missing files, unsupported input formats,
and unregistered output formats.

## Adding a new decoder or encoder

1. Create a new class library, reference `Mige.Core` (plus whatever codec
   library you're wrapping — never modify that library, only reference it).
2. Implement `IImageDecoder` or `IImageEncoder`.
3. Register an instance into `DecoderRegistry.Default` /
   `EncoderRegistry.Default` (or a custom registry, for library consumers who
   don't want the shared default) wherever your host app starts up — e.g.
   `Mige.Cli`'s `Program.RegisterBuiltIns()`.

No changes to `Mige.Core`, `ImageConverter`, or existing codec projects are
needed to add a new format.

## Status

- ✅ DNG decode (LinearRaw / RGB / Bayer CFA via bilinear demosaic — whatever
  `Dng.Sdk`'s `Stage3Builder.CanBuild` currently supports) → JPEG, PNG, WebP.
- Validated end-to-end against real sample DNGs (iPhone HDR ProRAW, 6000×4000)
  from `D:\git\dng\images\` and `D:\git\dng\dng_sdk_1_7_1\sample_files\`.
- No test project yet — can be added following `Dng.Sdk.Tests`'s xUnit setup
  if/when needed.

## Build / run

```powershell
dotnet build Mige.slnx
dotnet run --project src\Mige.Cli -- <input> <output> [--format <fmt>]
```

Requires the sibling `D:\git\dng` checkout to exist locally (for
`Mige.Codecs.Dng`'s `ProjectReference`s to `Dng.Sdk`/`Dng.Sdk.Jxl`).
