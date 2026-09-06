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

There is **no test project yet**. There is no separate lint step — `dotnet
build` (Nullable enabled, `LangVersion=latest`) is the only gate.

A normal `dotnet build` never touches git/CMake/native toolchains and never
needs the optional codec tools below to be present — every native codec
project degrades to throwing a `*NotAvailableException` at runtime if its
external tool isn't found. Building/fetching those tools is opt-in (see
"Native codec tools" below) and slow (minutes), so don't run the `Get-*.ps1`
scripts unless you're actually working on that codec or asked to verify it
end-to-end.

`Mige.Codecs.Dng` consumes `Dng.Sdk`/`Dng.Sdk.Jxl` as the `DngSharp.Dng.Sdk`
NuGet package (published from the sibling `D:\git\dng` (dngSharp) repo to
GitHub Packages), not a local `ProjectReference`. GitHub Packages requires
authentication to restore even public packages — see `nuget.config`'s
`github-dngsharp` source; restoring requires a registered PAT with
`read:packages` scope (`dotnet nuget update source github-dngsharp
--username <user> --password <PAT> --store-password-in-clear-text`). Treat
`D:\git\dng` as **read-only reference material** if you ever need to consult
it — never modify it from this repo's sessions.

## Architecture

```
Mige.Core              — format-agnostic abstractions + orchestration
Mige.Codecs.Dng        — IImageDecoder for .dng/.tif via Dng.Sdk + Dng.Sdk.Jxl (DngSharp.Dng.Sdk NuGet package)
Mige.Codecs.LibRaw     — IImageDecoder for RAW camera files via LibRaw's dcraw_emu
Mige.Codecs.Heif       — IImageDecoder for .heic/.heif/.hif via libheif's heif-dec
Mige.Codecs.Common     — IImageEncoder for jpg/png/webp via SkiaSharp
Mige.Codecs.Jpegli     — IImageEncoder for "jpegli" via google/jpegli's cjpegli
Mige.Codecs.Avif       — IImageEncoder for "avif" via AOMediaCodec/libavif's avifenc
Mige.Codecs.JpegXl     — IImageEncoder for "jxl" via libjxl's cjxl
Mige.Cli               — `mige <input> <output> [--format <fmt>]`
```

**Everything flows through `Mige.Core`:**

- **`DecodedImage`** — the common currency between every decoder and encoder:
  `Width`, `Height`, and an RGB24 (`byte[]`, interleaved R/G/B, row-major)
  pixel buffer. Every decoder must produce this; every encoder must consume it.
- **`IImageDecoder`** — `CanDecode(string path)` (extension match) /
  `CanDecode(ReadOnlySpan<byte> header)` (magic-byte sniff) + `Decode(Stream)`.
- **`IImageEncoder`** — `CanEncode(string format)` (lowercase format token,
  matched case-insensitively) + `Encode(DecodedImage, EncodeOptions) → byte[]`.
- **`DecoderRegistry`/`EncoderRegistry`** — mutable, process-wide `Default`
  registries populated once at host startup (`Mige.Cli.Program.RegisterBuiltIns()`).
  `DecoderRegistry.Resolve(path)` tries extension match first; if zero or
  multiple decoders claim the extension, it falls back to magic-byte sniffing
  to disambiguate (see `Mige.Codecs.Dng` vs `Mige.Codecs.LibRaw` below).
- **`ImageConverter`** — the single orchestration entry point: resolve
  decoder + encoder from the registries, decode, encode, write the file.
  Throws `MigeConversionException` with a clear message when nothing is
  registered for the input/output.

**Adding a new decoder or encoder never requires touching `Mige.Core`,
`ImageConverter`, or any existing codec project** — create a new class
library, reference `Mige.Core` (+ whatever native tool you're wrapping),
implement `IImageDecoder`/`IImageEncoder`, and register an instance in
`Mige.Cli.Program.RegisterBuiltIns()`.

### Decoder overlap rule

`Mige.Codecs.Dng`'s `DngImageDecoder` claims `.dng`/`.tif`/`.tiff` (TIFF
magic bytes `II*\0`/`MM\0*`). `Mige.Codecs.LibRaw`'s `LibRawImageDecoder`
deliberately claims every other camera RAW extension (`.cr2`, `.nef`, `.arw`,
`.raf`, `.rw2`, `.orf`, ...) but **never** `.dng`/`.tif`/`.tiff`, so the two
decoders never compete for the same file. Preserve this split when adding
new RAW-ish decoders.

## Native codec tools ("shell out to a CLI, don't vendor C/C++")

This is the load-bearing convention of the whole codebase: **mige never
vendors or statically links third-party C/C++ image codec source.** Instead,
each native-backed codec project follows this exact pattern (see
`Mige.Codecs.Jpegli`, `Mige.Codecs.LibRaw`, `Mige.Codecs.Heif`,
`Mige.Codecs.Avif` for four working examples):

1. **`<Codec>ImageEncoder`/`<Codec>ImageDecoder`** — implements the
   `Mige.Core` interface, writes the `DecodedImage` to a temp file in
   whatever format the CLI tool accepts (PPM, PNG, ...), shells out to the
   tool via `Process.Start`, reads the result back, cleans up temp files.
   Throws `<Codec>NotAvailableException` (a small custom exception per
   codec) if the process fails to start or exits non-zero.
2. **`<Tool>Locator`** — a static resolver with a fixed lookup order:
   explicit override property → a `MIGE_<TOOL>_PATH` environment variable →
   `PATH` → a repo-local `tools\<codec>\<rid>\<tool>(.exe)` path (found by
   walking up from `AppContext.BaseDirectory`).
3. **`<Codec>.csproj`** — `IsAotCompatible=false` (Process shell-out, no
   native interop), a `RepoRoot` MSBuild property, and an opt-in
   `Fetch<Codec>` property (default `false`) wired to a `Get<Codec>`
   `BeforeTargets="Build"` target that runs `build\Get-<Codec>.ps1` only
   when `-p:Fetch<Codec>=true` is passed.
4. **`build\Get-<Codec>.ps1`** — the one supported way to obtain the tool.
   Idempotent (no-ops if the binary already exists; `-Force` rebuilds).
   Clones the upstream repo into `build\vendor\<codec>` (git-ignored), builds
   it (via vcpkg for dependencies + a direct CMake/MSBuild/autotools build of
   the actual tool — **vcpkg's own ports for these libraries frequently
   don't build the CLI apps you need**, e.g. neither `libheif` nor `libavif`
   vcpkg ports pass the flag that builds `heif-dec`/`avifenc`, so those must
   be built directly against vcpkg-supplied dependency libraries instead of
   through vcpkg's port), and copies the resulting binary + dependent shared
   libraries to `tools\<codec>\<rid>\` (git-ignored — see `.gitignore`).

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
fetch cmake`/`vcpkg fetch ninja` rather than relying on a system install —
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

## Key conventions

- **Central package management**: package versions live in
  `Directory.Packages.props`, not individual `.csproj` files. SkiaSharp is
  pinned to `4.148.0` specifically to match `D:\git\dng`'s
  `Directory.Packages.props` so both solutions can be built side by side
  without conflicts.
- **`Mige.slnx`** (the new XML slnx solution format, not `.sln`) must be
  updated with a `<Project Path="..."/>` entry for every new project.
- **EncodeOptions.Quality** (0–100, higher = better) is the single quality
  knob every encoder maps onto its own tool's quality flag (e.g. jpegli's
  `--quality`, avifenc's `--qcolor`/`--qalpha`) — reuse this convention
  rather than adding per-codec quality types.
- **`Mige.Codecs.Common`** holds the SkiaSharp-based encoders (jpg/png/webp)
  and is also referenced by other codec projects that need a throwaway
  intermediate format — e.g. `Mige.Codecs.Avif` reuses its `PngImageEncoder`
  to produce a temp PNG before handing it to `avifenc`, since `avifenc`
  doesn't reliably accept raw PPM.
- Format tokens passed to `--format`/`CanEncode` are matched
  case-insensitively and are plain lowercase strings (`"jpg"`, `"png"`,
  `"webp"`, `"jpegli"`, `"avif"`, `"jxl"`) — not file extensions with dots.
