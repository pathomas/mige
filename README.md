# mige — Multi-Image Converter

A small, pluggable image *format conversion* tool and library for .NET 10.
Point it at an image file and it decodes the source format, then re-encodes
it to whatever output format you asked for.

```
mige photo.dng out.jpg
mige photo.dng out.png
mige photo.dng out.webp --format webp
```

Today it can decode **DNG** (via [`Dng.Sdk`](https://github.com/), a managed
.NET port of Adobe's DNG SDK, consumed as the `DngSharp.Dng.Sdk` NuGet
package) and other camera **RAW formats** (CR2, CR3, NEF,
ARW, RAF, RW2, ORF, PEF, SRW, ... via [LibRaw](https://www.libraw.org/)'s
`dcraw_emu`), **HEIC/HEIF** (decode-only, via
[libheif](https://github.com/strukturag/libheif)'s `heif-dec`), ordinary
pictures (JPEG, PNG, WebP, BMP, GIF and [TIFF](#tiff-input)), and encode
**JPEG / PNG / WebP / TIFF / AVIF / JPEG XL** (using SkiaSharp, native
command-line codecs, or the built-in TIFF writer as appropriate). The whole
point of the architecture below is that more decoders and encoders can be
added later — other RAW formats, JPEG XL, more PNG codecs, etc. —
without touching the core or the CLI.

## Install

A release at [github.com/pathomas/mige/releases](https://github.com/pathomas/mige/releases)
has one archive per platform. It holds mige, the .NET runtime (nothing to
install for .NET) and the five codec tools. Download the one for your
platform, unpack it into a folder of its own, and run `mige` from there:

| Platform | Archive | Download size |
|---|---|---|
| Windows x64 | `mige-<tag>-win-x64.zip` | about 53 MB |
| Linux x64 | `mige-<tag>-linux-x64.tar.gz` | about 57 MB |
| macOS on Apple silicon | `mige-<tag>-osx-arm64.tar.gz` | about 50 MB |

```bash
mkdir mige
tar -xzf mige-<tag>-linux-x64.tar.gz -C mige
mige/mige photo.dng out.jpg
```

`mige --version` prints the version. `SHA256SUMS` in the release lists the
checksum of each file.

Requirements:

- **Windows x64.** Nothing to install: the archive also holds the Visual C++
  runtime DLLs that mige and the tools need.
- **Linux x64 with glibc 2.39 or later** (the archive is built on Ubuntu
  24.04), with the fontconfig and ICU libraries, which desktop distributions
  usually have.
- **macOS 14 or later on Apple silicon.** macOS quarantines a downloaded
  archive; remove the mark from the unpacked folder with
  `xattr -dr com.apple.quarantine <folder>`. Reading JPEG XL compressed DNGs is
  not tested on macOS.

### The bundled tools

| Folder | Tool | Used for |
|---|---|---|
| `tools/heif/<rid>/` | `heif-dec` | reading HEIC/HEIF |
| `tools/libraw/<rid>/` | `dcraw_emu` | reading camera RAW files other than DNG |
| `tools/avif/<rid>/` | `avifenc` | writing AVIF |
| `tools/jpegxl/<rid>/` | `cjxl` | writing JPEG XL |
| `tools/jpegli/<rid>/` | `cjpegli` | writing `jpegli` JPEG |

`<rid>` is `win-x64`, `linux-x64` or `osx-arm64`. They are separate programs
with their own licences. Each folder has the licence texts in `licenses/` and,
in `VERSION.txt`, the sources it was built from.
[`THIRD-PARTY-NOTICES.md`](THIRD-PARTY-NOTICES.md), also in the archive, lists
all third-party components; the source of the LGPL libraries (libheif,
libde265, LibRaw) is in the release as
`mige-<tag>-third-party-sources.tar.gz`.

mige looks for each tool in this order, and uses the first it finds:

1. a path set by a host program (`<Tool>Locator.ExplicitPath`);
2. the environment variable `MIGE_HEIF_DEC_PATH`, `MIGE_DCRAW_EMU_PATH`,
   `MIGE_AVIFENC_PATH`, `MIGE_CJXL_PATH` or `MIGE_CJPEGLI_PATH`;
3. `tools/<codec>/<rid>/` beside `mige`;
4. `PATH`;
5. `tools/<codec>/<rid>/` in a folder above `mige` (the repo root, for a build
   from source).

So a release uses its own tools even when others are on `PATH`; set the
variable to use another one. A path set by 1 or 2 that does not exist is an
error.

## Architecture

```
Mige.Core              — format-agnostic abstractions + orchestration
Mige.Codecs.Dng        — IImageDecoder for DNGs (.dng, or named .tif/.tiff) via dngSharp's DngRenderer
Mige.Codecs.Dng.Gpu    — optional CUDA/OpenCL colour render for the DNG decoder (DngSharp.Dng.Sdk.Gpu)
Mige.Codecs.LibRaw     — IImageDecoder for RAW camera files via LibRaw's dcraw_emu
Mige.Codecs.Heif       — IImageDecoder for .heic/.heif/.hif via libheif's heif-dec
Mige.Codecs.Common     — IImageDecoder for jpg/png/webp/bmp/gif + IImageEncoder for jpg/png/webp via SkiaSharp (+ a TIFF reader and writer of its own)
Mige.Codecs.Jpegli     — IImageEncoder for "jpegli" via google/jpegli's cjpegli
Mige.Codecs.Avif       — IImageEncoder for "avif" via AOMediaCodec/libavif's avifenc
Mige.Codecs.JpegXl      — IImageEncoder for "jxl" via libjxl's cjxl
Mige.Cli               — `mige <input> <output> [--format <fmt>] [--bit-depth 8|16] [--color-space <space>] [--all-images] [--gpu <mode>]`
```

### `Mige.Core`

- **`DecodedImage`** — the common currency between every decoder and
  encoder: `Width`, `Height`, and an interleaved R/G/B, row-major pixel buffer
  at one of two depths. `BitDepth` says which: 8 (`Pixels`, a `byte[]`) or 16
  (`Pixels16`, a `ushort[]`). Reading the buffer of the other depth throws, so
  no code narrows an image unnoticed. `ColorSpace` says what the numbers mean:
  sRGB (the default), Display P3, Adobe RGB, ProPhoto RGB or Rec.2020.
- **`IImageDecoder`** — `CanDecode(string path)` / `CanDecode(ReadOnlySpan<byte> header)`
  for extension + magic-byte matching, and `Decode(Stream) → DecodedImage`.
  A decoder whose first bytes are not enough to know a file also overrides
  `CanDecode(Stream)`, which sees all of it.
  `Decode(Stream, DecodeContext)` also gets the source path and the bit depth
  and colour space asked for; a decoder that cannot give 16 bits returns an
  8-bit image, and one that cannot give the colour space says in the image which
  one it has.
- **`IImageEncoder`** — `CanEncode(string format)` and
  `Encode(DecodedImage, EncodeOptions) → byte[]`, plus `MaxBitDepth`, the most
  bits per channel it can write (8 unless it says otherwise). An encoder with
  more than 8 must accept 16-bit images; it writes the depth of the image it is
  given, up to its limit, and tags an image that is not sRGB with its colour
  space.
- **`DecoderRegistry`** / **`EncoderRegistry`** — mutable registries
  (`Register(...)`) that hosts populate at startup; `Resolve(...)` picks a
  decoder by extension (by the content of the file, with `CanDecode(Stream)`,
  when no decoder or several claim the extension) or an encoder by format
  string. When several decoders accept a file, the first one registered gets it.
- **`ImageConverter`** — the single orchestration entry point: resolves a
  decoder and encoder from the registries, decodes, encodes, writes the file.
  `EncodeOptions.BitDepth` (8 by default, or 16) and `EncodeOptions.ColorSpace`
  (sRGB by default; null for that of the source) are passed to the decoder.
  Throws `MigeConversionException` with a clear message when no decoder/
  encoder is registered for a given input/output. `Convert` returns the bits
  per channel written. `ConvertAll` converts every image of a file whose
  decoder is an **`IMultiImageDecoder`** (HEIC, TIFF), one in memory at a time, and
  returns the paths written.
- **Diagnostics:** `ImageConverter`, `BatchConverter` and `BenchmarkRunner`
  take an optional callback for non-fatal notes, such as a source that decodes
  to fewer bits than asked for, or to another colour space. It must not throw, and must be thread-safe:
  `BatchConverter` calls it from several threads at once.

### `Mige.Codecs.Dng`

`DngImageDecoder` reads DNGs, also those named `.tif` or `.tiff`. A DNG is a TIFF
with the tag `DNGVersion`; a file without it is refused here, and a `.tif` or
`.tiff` without it goes to the [TIFF reader](#tiff-input). DNGs are rendered with
dngSharp's `DngRenderer`, the chain dngSharp checks against Adobe's native
`dng_validate`:

`CodecRegistry` (Uncompressed + Deflate + LosslessJpeg, + `JxlDecoder` when
available) → `DngRenderer.Prepare` (Stage 1, OpcodeList 1–3, linearize,
demosaic, crop, transparency and semantic masks; CPU) →
`IRenderBackend.RenderRgb8` (camera profile, exposure ramp, tone curve, look
tables, gain map, RGB tables; GPU when available, else
`DngRenderer.RenderRgb8` on the CPU; `RenderRgb16` on either when 16 bits are
asked for) → `ImageTurn` (Mige's own, upright for
the Orientation tag or its XMP fallback).

The pinned dngSharp 0.2.5 supports bilinear demosaic for Bayer CFA patterns
only. It does not read `ExtraCameraProfiles`, including their per-profile gain
maps; the default IFD 0 profile can still supply a gain map. The original
out-of-gamut clipping report was improved upstream and a saturated-red
synthetic case is now a regression test, but the exact original case was not
reproduced. See the [upgrade tracking notes](TODO.md#5-upstream-and-housekeeping).

When 16 bits are asked for, the post-render steps work on 16-bit samples too.

Another colour space than sRGB is rendered directly, not converted from sRGB, so
it keeps colours that sRGB cannot hold. dngSharp gives every space the curve of
sRGB, which is right for Display P3. For Adobe RGB, ProPhoto RGB and Rec.2020
Mige renders at 16 bits, and puts the curve of the space in after the post-render
steps, also when 8 bits are asked for.

Output matches native `dng_validate` within 1 code (8-bit) on the 31 golden
samples (14 DNG SDK sample files, 17 synthetic), on both CPU and GPU, except
`24_synthetic_triple_illuminant` (within 4). A file whose own camera profile is
an HDR one is different on purpose: native writes linear light clipped to 0–1,
which looks dark. Mige renders it as a normal SDR picture, on the CPU. When it
holds values above white, tones up to 80% of white (in linear light) keep their
value, those above are rolled off softly, and the brightest value becomes white.
The note is
`HDR profile: rendered as SDR, highlights above white rolled off`. This is
checked on synthetic files only, since no real one was available.

dngSharp's warnings (a transparency or semantic mask it had to skip) and
GPU fallbacks are passed to an optional diagnostics callback; the CLI
prints them as `note:` lines on stderr. Each note names the file
(`Dng decoder: <file name>: ...`) when the source path is known, and is given
at most once per file.

### `Mige.Codecs.Dng.Gpu`

`GpuDngRenderBackend` wraps dngSharp's ILGPU backend
(`DngSharp.Dng.Sdk.Gpu`) as a thread-safe `IRenderBackend` for
`DngImageDecoder`. It opens the device on first use, so runs that convert
no DNGs never start ILGPU; it shares one device and pipeline and serializes
renders (batch workers keep decoding and encoding on the CPU meanwhile). It
uses hardware devices only (CUDA, then OpenCL). The decoder renders on the
CPU when there is no device, when the file has an HDR profile (Mige does not
send these to the GPU yet), when dngSharp's GPU backend declines the file
(sRGB-encoded HueSatMaps or look tables), or when a GPU render
fails (e.g. out of device memory). After an out-of-memory failure, files whose
render needs at least as much device memory go straight to the CPU for the
rest of the run and smaller ones still use the GPU. A note says so at the first
file skipped, and again only if a smaller render also fails and lowers the
limit. On an RTX 3060 the colour render of a 60 MP DNG takes
about 0.8 s on the GPU against 1.7 s on the CPU; decode (`Prepare`) and
encoding stay on the CPU. ILGPU is not NativeAOT- or
trim-compatible, so the project is kept separate from `Mige.Codecs.Dng`.

This project references `Dng.Sdk` and `Dng.Sdk.Jxl` via a single
`DngSharp.Dng.Sdk` `PackageReference`, published from the sibling `dngSharp`
repo to nuget.org.

### `Mige.Codecs.LibRaw`

`LibRawImageDecoder` claims common camera RAW extensions — `.cr2`/`.cr3`/
`.crw`, `.nef`/`.nrw`, `.arw`/`.srf`/`.sr2`, `.raf`, `.rw2`, `.orf`, `.pef`/
`.ptx`, `.dcr`/`.kdc`/`.k25`, `.mrw`, `.mos`, `.3fr`/`.fff`, `.iiq`, `.x3f`,
`.erf`, `.mef`, `.rwl`, `.srw`, `.raw` — deliberately **not** `.dng`/`.tif`/
`.tiff`, which belong to the DNG decoder and the TIFF reader, so no two decoders
accept the same file. A camera RAW is known by its extension only. Many are built
like a TIFF (CR2, NEF, ARW, ...); one of those without its extension, or named
`.tif`, is refused with an error that says it is, or may be, a camera RAW.

`LibRawImageDecoder` decodes via [LibRaw](https://www.libraw.org/)'s `dcraw_emu` sample tool, a near-complete
`dcraw` emulator that reads hundreds of RAW formats and demosaics/renders them
to sRGB. Another colour space is converted from that sRGB, so it holds no more
colours.

The repo holds no LibRaw source or binary; a release archive carries
`dcraw_emu` as a separate program. See **"Getting LibRaw"** below for how it is
built from source, and where
`DcrawEmuLocator.Resolve()` looks for it (an explicit override, the
`MIGE_DCRAW_EMU_PATH` environment variable, `tools\libraw\<rid>\` beside
the application, `PATH`, then `tools\libraw\<rid>\` in a folder above
it; see **Install**).
The input RAW file is
decoded via `dcraw_emu -w -g 2.4 12.92 -Z <out.ppm>` (a temp copy of it when the input is a
stream or its path is not plain ASCII; camera white balance,
the sRGB primaries and curve, 8-bit output; `-6` is added for 16 bits), and the
resulting binary PPM (P6) is parsed directly into a `DecodedImage`. Decoding fails with a clear
`LibRawNotAvailableException`/`MigeConversionException` if `dcraw_emu` can't
be found or exits non-zero.

LibRaw is dual-licensed under LGPL 2.1 / CDDL 1.0 — see its repo for details
if you redistribute a built `dcraw_emu`/`libraw` binary.

#### Getting LibRaw

`build\Get-LibRaw.ps1` is the one supported way to obtain `dcraw_emu`:

```powershell
build\Get-LibRaw.ps1            # first run: fetch + build (a couple minutes)
build\Get-LibRaw.ps1            # later runs: no-op, dcraw_emu already installed
build\Get-LibRaw.ps1 -Force     # fetch and build again
```

A script is a no-op only when both the tool and the `VERSION.txt` beside it
are there. It fetches `LibRaw/LibRaw` (a single self-contained repo — no git
submodules needed) at the ref pinned in `build\tool-versions.psd1` into
`build\vendor\libraw` (git-ignored). LibRaw ships no
CMake build upstream (support for it was dropped in 2014), so on Windows this
builds the official `LibRaw.sln`/`buildfiles\dcraw_emu.vcxproj` directly with
MSBuild from the newest installed Visual Studio (auto-discovered with
`vswhere`), overriding the solution's pinned `PlatformToolset`/Windows SDK
version to whatever's actually installed; on Linux/macOS it uses LibRaw's
official autotools build (`autoreconf`, `configure --enable-examples` without
the optional libraries, `make`) and sets the tool to load `libraw` from its own
folder. Either way, only the `dcraw_emu` sample tool (and the `libraw` shared
library it links against) is built — not the dozen other samples in the repo
— and both are copied, with `VERSION.txt` and the licence texts, to
`tools\libraw\<rid>\` (also git-ignored), one of the
locations `DcrawEmuLocator` searches automatically, so no PATH/env var setup
is required afterwards.

This is opt-in, not part of a normal `dotnet build`, since it needs git and a
C++ toolchain, and a from-source native build is too slow to put in every
dev/CI inner loop. To fetch it as part of a build instead of running the
script directly:

```powershell
dotnet build src\Mige.Codecs.LibRaw -p:FetchLibRaw=true
```

On Linux and macOS this needs PowerShell 7 (`pwsh`), as the script itself does.

Requires `git`, and — on Windows — Visual Studio with the "Desktop
development with C++" workload; on Linux/macOS, `autoconf`/`automake`/
`libtool`, `make` and a C++ compiler, plus `patchelf` on Linux and the Xcode
command line tools on macOS.

### `Mige.Codecs.Heif`

`HeifImageDecoder` claims `.heic`/`.heif`/`.hif` (and sniffs the ISOBMFF
`ftyp` box for `heic`/`heix`/`hevc`/`hevx`/`heim`/`heis`/`mif1`/`msf1` brands)
and decodes via [libheif](https://github.com/strukturag/libheif)'s `heif-dec`
sample tool. `heif-dec` only writes PNG output, so the pipeline is: input file
(a temp copy when it is a stream or its path is not plain ASCII) →
`heif-dec --png-compression-level 0 <in> <out.png>` → PNG bytes →
`Mige.Codecs.Common.SkiaImageReader.Decode` (a small shared helper) → RGB
`DecodedImage`. `heif-dec` turns the image as the file says, so an EXIF
orientation is not applied a second time. It does not pass on every colour tag,
so mige reads the colour boxes (`colr`, an ICC profile or `nclx` codes) of each
image from the HEIC itself; see [Colour space](#colour-space).

Of a file over 8 bits, `heif-dec` writes a 16-bit PNG, with the samples shifted up
to 16 bits: white in a 10-bit file is 65472, not 65535. With `--bit-depth 16`
mige keeps those samples; an 8-bit file gives an 8-bit image, with a note. No
real HEIC over 8 bits was available, so this is tested with a stand-in for
`heif-dec` only, not with a real file.

Of a file that holds several images, the main one is converted (the one the
file's `pitm` box names), with a note: `the file holds 2 images; converted the
main one`. `heif-dec` cannot pick an image, so mige runs it a second time on a
temporary copy in which every other item is marked as hidden; your file is only
read. Thumbnails, alpha and depth images, and images the file itself hides, are
not counted. Another image that cannot be decoded does not matter; when it stops
`heif-dec` at once, the note is `heif-dec could not decode the whole file;
converted only its main image`. Of a file with several images, the conversion
still fails when the main one cannot be determined or decoded, when it is only a
thumbnail or auxiliary image of another, and when libheif refuses the file as a
whole. `--all-images` converts every image instead; see
[`Mige.Cli`](#migecli).

**This codec is decode-only, on purpose.** HEIC *encoding* needs the x265
HEVC encoder (GPL-2.0-or-later); to keep mige's dependency licensing
consistent with the rest of its (permissive-ish) codecs, `build\Get-Heif.ps1`
never builds or links x265, so there is no `HeifImageEncoder` and none is
planned unless that licensing calculus changes. HEIC *decoding* only needs
libde265 (dual-licensed LGPL-3.0-or-commercial), which is what this codec
actually builds and links.

The repo holds no libheif source or binary; a release archive carries
`heif-dec` as a separate program. See **"Getting HEIC/HEIF support"** below for
how it is built from source, and where
`HeifDecLocator.Resolve()` looks for it (an explicit override, the
`MIGE_HEIF_DEC_PATH` environment variable, `tools\heif\<rid>\` beside
the application, `PATH`, then `tools\heif\<rid>\` in a folder above
it; see **Install**).
Decoding fails with a clear
`HeifNotAvailableException`/`MigeConversionException` if `heif-dec` can't be
found or exits non-zero.

#### Getting HEIC/HEIF support

`build\Get-Heif.ps1` is the one supported way to obtain `heif-dec`:

```powershell
build\Get-Heif.ps1            # first run: fetch + build (several minutes)
build\Get-Heif.ps1            # later runs: no-op, heif-dec already installed
build\Get-Heif.ps1 -Force     # fetch and build again
```

Unlike jpegli/LibRaw, libheif's own dependency (the HEVC decoder) doesn't
have a trivial single-repo build, so this script uses
[vcpkg](https://github.com/microsoft/vcpkg) to build just that piece: it
vendors + bootstraps vcpkg, at the ref pinned in `build\tool-versions.psd1`,
into `build\vendor\vcpkg` (git-ignored; a `vcpkg` on `PATH` is not used),
then `vcpkg install`s only `libde265`
(the HEVC decoder) and `libpng` (so `heif-dec` can write PNG) as shared
libraries into a repo-local install root of this codec's own
(`build\vendor\vcpkg-installed\heif\`, git-ignored) —
deliberately **not** vcpkg's own `libheif` port, since that port is built
with `WITH_EXAMPLES=OFF` (no `heif-dec`) and defaults to pulling in x265. It
then fetches `strukturag/libheif` at its pinned ref into `build\vendor\libheif`
(git-ignored) and configures/builds it directly with CMake against that
vcpkg install tree, with `WITH_LIBDE265=ON` / `WITH_X265=OFF` and every other
optional codec plugin (AV1, AVC, JPEG 2000, VVC, ...) explicitly off — mige
only needs HEIC decoding, and turning the rest off keeps the build fast and
deterministic. Only the `heif-dec` target is built (not `heif-enc`/
`heif-info`/the GUI tools), and it — plus its dependent
`libheif`/`libde265`/`libpng`/`zlib` shared libraries — is copied, with
`VERSION.txt` and the licence texts, to
`tools\heif\<rid>\` (also git-ignored), one of the locations `HeifDecLocator`
searches automatically, so no PATH/env var setup is required afterwards.

This is opt-in, not part of a normal `dotnet build`, since it needs git and
a C++ toolchain, and a from-source native build is too slow to put in every
dev/CI inner loop. To fetch it as part of a build instead of running the
script directly:

```powershell
dotnet build src\Mige.Codecs.Heif -p:FetchHeif=true
```

Requires `git`, and — on Windows — Visual Studio with the "Desktop
development with C++" workload (its C++ toolset is used to build vcpkg's
ports and libheif itself; CMake/Ninja are resolved automatically via `vcpkg
fetch`, so no separate CMake install is required on Windows). On
Linux/macOS, `cmake` is required on PATH.

### `Mige.Codecs.Common`

SkiaSharp-based `IImageEncoder`s for JPEG, PNG, and WebP. All are SDR; PNG
keeps a 16-bit image at 16 bits, JPEG and WebP hold 8. Pinned to the
same SkiaSharp version (`4.148.0`) as `Dng.Sdk.Preview` so both
solutions can be loaded/built side by side without version conflicts — but
this project does **not** depend on `Dng.Sdk.Preview` itself, keeping output
encoding fully decoupled from any one decoder library.

Also provides `CommonImageDecoder`, an `IImageDecoder` for the same common
raster formats as *input* — `.jpg`/`.jpeg`, `.png`, `.webp`, `.bmp`, `.gif` —
via `SkiaImageReader.Decode` (the same shared helper `Mige.Codecs.Heif` uses
internally to read `heif-dec`'s PNG output). When 16 bits are asked for,
`Png16Reader` reads a 16-bit PNG, because SkiaSharp gives only 8.
Does **not** claim `.tif`/`.tiff`: those go to the [TIFF reader](#tiff-input), or
to the DNG decoder. GIF decodes only the first/static frame (SkiaSharp's
`SKBitmap.Decode` behavior); no animated-GIF support.

A JPEG or WebP with an EXIF orientation (a photo taken with the phone turned) is
turned or mirrored upright, so the output's width and height can be swapped
against the stored ones. The output carries no EXIF data. An orientation in a
PNG (rare) is not applied, because SkiaSharp does not report it. A colour
profile is used, see [Colour space](#colour-space).

Also includes `TiffImageEncoder`, a hand-written baseline/uncompressed TIFF
6.0 writer for the `"tif"`/`"tiff"` output formats — **not** SkiaSharp-based,
since SkiaSharp has no TIFF encoder (`SKEncodedImageFormat` has no `Tiff`
member). No native dependency was needed either: `DecodedImage`'s interleaved
buffer already matches TIFF's baseline chunky-RGB layout
(`PhotometricInterpretation=RGB`, `SamplesPerPixel=3`, `BitsPerSample=8/8/8` or
`16/16/16`, `PlanarConfiguration=1`), so encoding is just a TIFF header +
single strip + IFD wrapped around the existing samples (little-endian at
16 bits). An image whose samples take about 2 GB or more (357.9 MP at 16 bits)
is refused with an error. Always lossless — `EncodeOptions.Quality` is ignored,
same as PNG.

#### TIFF input

`TiffImageDecoder` reads ordinary TIFF pictures (`.tif`, `.tiff`), BigTIFFs too.
It is mige's own code, because SkiaSharp cannot read TIFF; SkiaSharp unpacks only
the JPEG data inside one, and .NET the Deflate data. A DNG named `.tif` still goes
to the DNG decoder.

| | Read | Refused, with an error that names it |
|---|---|---|
| Colours | grey, RGB, palette, YCbCr | CMYK and other inks, Lab, LogLuv, camera RAW data; YCbCr with subsampled colours that is not a JPEG |
| Bits per sample | grey 1, 2, 4, 8, 16; palette 1, 2, 4, 8; RGB 8, 16; YCbCr 8; floating point 16 and 32 in grey and RGB | other depths, signed numbers |
| Compression | none, LZW, Deflate, PackBits, JPEG (also progressive) | CCITT fax, old-style LZW and JPEG, Zstandard, WebP, LERC and others; JPEG with transparency, unless each channel is stored apart |
| Layout | strips and tiles, channels together or apart, both byte orders | – |

- **Bit depth:** with `--bit-depth 16` a 16-bit TIFF keeps its 16 bits; one with
  fewer gives an 8-bit file, with a note. One with floating point samples is read at
  16 bits.
- **Floating point:** the samples are linear light, as Windows reads them too, unless
  the file has a colour profile with a curve. They get the curve of the output, so a
  picture of the night sky that was only stacked, not stretched, stays almost black.
  Samples above 1 are cut to 1, with a note that says how many; those below 0 to 0.
- **Colour profile:** converted as described under [Colour space](#colour-space). One with
  tables cannot be used, so the numbers stay as they are, with a note; floating point
  samples are then linear light.
- **Orientation:** the picture is turned or mirrored upright.
- **Transparency** is dropped. Colours that were multiplied by it are divided by it
  first.
- **Several pages:** the first full picture is converted, with a note that says how
  many there are; `--all-images` converts them all. Small copies and masks are not
  counted. When the file is damaged after the first picture, that one is converted,
  with a note; with `--all-images` it is an error.
- **Damaged files:** a file that is cut off or not in order is an error. Changed
  bytes inside the pixel data are often not noticed, and some of the picture is then
  wrong; only Deflate has a checksum, which finds most of them. JPEG data that is
  missing in the middle while its end is there is not noticed either, as in an
  ordinary `.jpg`; that part of the picture can come out grey.

### `Mige.Codecs.Jpegli`

`JpegliImageEncoder` claims the `"jpegli"` output format (opt-in via
`--format jpegli` — it does **not** claim `jpg`/`jpeg`, which stay mapped to
`Mige.Codecs.Common`'s SkiaSharp encoder) and produces JPEG bytes using
Google's [jpegli](https://github.com/google/jpegli) encoder, which is
libjpeg62 ABI-compatible but generally yields smaller files at equal
perceptual quality than a standard libjpeg encode.

The repo holds no jpegli source or binary; a release archive carries `cjpegli`
as a separate program. See **"Getting jpegli"** below for how it is built from
source, and where
`CjpegliLocator.Resolve()` looks for it (an explicit override, the
`MIGE_CJPEGLI_PATH` environment variable, `tools\jpegli\<rid>\` beside
the application, `PATH`, then `tools\jpegli\<rid>\` in a folder above
it; see **Install**).
`DecodedImage`'s RGB24 buffer is written to a temporary PPM (P6) file — one
of `cjpegli`'s supported inputs — `cjpegli --quality=<N>` is run on it (with
`-x icc_pathname=<file>` for an image that is not sRGB), and
the resulting JPEG bytes are read back and the temp files cleaned up.
Encoding fails with a clear `JpegliNotAvailableException` if `cjpegli` can't
be found or exits non-zero.

#### Getting jpegli

`build\Get-Jpegli.ps1` is the one supported way to obtain `cjpegli`:

```powershell
build\Get-Jpegli.ps1            # first run: fetch + build (a few minutes)
build\Get-Jpegli.ps1            # later runs: no-op, cjpegli already installed
build\Get-Jpegli.ps1 -Force     # fetch and build again
```

It fetches `google/jpegli` at the ref pinned in `build\tool-versions.psd1` (plus just the `highway`, `lcms`, `skcms`
and `libjpeg-turbo` git submodules its CMake build needs — not the full
`googletest`/`testdata` submodules, which are test-only) into
`build\vendor\jpegli` (git-ignored), configures a Release, statically-linked,
tools-only build (no GIF/PNG/WebP/OpenEXR/tests/benchmarks/devtools — mige
only needs PPM in, JPEG out), builds just the `cjpegli` target via CMake +
Ninja (on Windows with the MSVC toolchain, CMake and Ninja of the newest Visual
Studio, found with `vswhere`), and copies the resulting binary, `VERSION.txt`
and the licence texts to `tools\jpegli\<rid>\` (also git-ignored) — one of the
locations `CjpegliLocator` searches automatically, so no PATH/env var setup
is required afterwards.

This is opt-in, not part of a normal `dotnet build`, since it needs git,
CMake, and a C++ toolchain, and a from-source native build is too slow to
put in every dev/CI inner loop. To fetch it as part of a build instead of
running the script directly:

```powershell
dotnet build src\Mige.Codecs.Jpegli -p:FetchJpegli=true
```

Requires `git`, `cmake` on PATH, and — on Windows — Visual Studio with the
"Desktop development with C++" workload.

### `Mige.Codecs.JpegXl`

`JpegXlImageEncoder` claims the `"jxl"` output format (opt-in via
`--format jxl`) and produces JPEG XL bytes using
[libjxl](https://github.com/libjxl/libjxl)'s `cjxl` command-line encoder.
`DecodedImage`'s buffer is written to a temporary binary PPM (P6; a 16-bit
image with maxval 65535), which `cjxl` accepts, then
`cjxl -q <N> <in>.ppm <out>.jxl` is run (with `-x color_space=DisplayP3` or
`-x icc_pathname=<file>` for an image that is not sRGB). The
resulting JXL bytes are read back and the temp files cleaned up;
`EncodeOptions.Quality` maps to cjxl's 1–100 quality scale, where 100 is
lossless.

The repo holds no libjxl source or binary; a release archive carries `cjxl` as
a separate program.
`CjxlLocator.Resolve()` looks for it (an explicit override, the
`MIGE_CJXL_PATH` environment variable, `tools\jpegxl\<rid>\` beside
the application, `PATH`, then `tools\jpegxl\<rid>\` in a folder above
it; see **Install**).
Run `build\Get-JpegXl.ps1` to fetch libjxl at the ref pinned in
`build\tool-versions.psd1` and its required submodules, build `cjxl`, and copy
the executable, its shared libraries, `VERSION.txt` and the licence texts to
`tools\jpegxl\<rid>\`; later runs are a no-op while both the tool and
`VERSION.txt` are there. This is opt-in because it requires `git`, `cmake` on
PATH and a C++ toolchain (on Windows without vcpkg, `ninja` on PATH too), and
takes several minutes:

```powershell
build\Get-JpegXl.ps1
build\Get-JpegXl.ps1 -Force
dotnet build src\Mige.Codecs.JpegXl -p:FetchJpegXl=true
```

### `Mige.Codecs.Avif`

`AvifImageEncoder` claims the `"avif"` output format (opt-in via
`--format avif`) and produces AVIF (AV1 Image File Format) bytes using
[libavif](https://github.com/AOMediaCodec/libavif)'s `avifenc` encoder,
backed by `aom` as the AV1 codec. `avifenc` doesn't accept raw PPM input, so
`DecodedImage` is first written to a temporary PNG via
`Mige.Codecs.Common.PngImageEncoder` (one of avifenc's supported input
formats), then `avifenc --qcolor <N> --qalpha <N> <in>.png <out>.avif` is
run on it (`EncodeOptions.Quality`, 0–100, maps directly onto avifenc's own
0–100 quality scale; 100 is the highest quality, but not lossless, because the
RGB to YUV conversion rounds, at 8 bits too), and the resulting AVIF bytes are
read back and the temp files cleaned up. For a 16-bit image the PNG has 16 bits
and `--depth 12` is added, 12 being the most AVIF holds. An image that is not
sRGB adds `--cicp` or `--icc <file>`.

The repo holds no libavif source or binary; a release archive carries
`avifenc` as a separate program. See **"Getting AVIF support"** below for how it
is built from source, and where
`AvifEncLocator.Resolve()` looks for it (an explicit override, the
`MIGE_AVIFENC_PATH` environment variable, `tools\avif\<rid>\` beside
the application, `PATH`, then `tools\avif\<rid>\` in a folder above
it; see **Install**).
Encoding fails with a clear
`AvifNotAvailableException`/`MigeConversionException` if `avifenc` can't be
found or exits non-zero.

Unlike HEIC, every native dependency this codec pulls in (aom, libyuv,
libjpeg-turbo, libpng, zlib) is permissively licensed (BSD/MIT/ISC/IJG/
zlib-style) — there's no copyleft codec to avoid, so this is a normal
encode-capable codec, not decode-only.

#### Getting AVIF support

`build\Get-Avif.ps1` is the one supported way to obtain `avifenc`:

```powershell
build\Get-Avif.ps1            # first run: fetch + build (several minutes)
build\Get-Avif.ps1            # later runs: no-op, avifenc already installed
build\Get-Avif.ps1 -Force     # fetch and build again
```

Like HEIC, libavif's own AV1 codec backend doesn't have a trivial
single-repo build, so this script uses [vcpkg](https://github.com/microsoft/vcpkg)
to build it: it vendors + bootstraps vcpkg, at the ref pinned in
`build\tool-versions.psd1`, into `build\vendor\vcpkg` (git-ignored; a `vcpkg`
on `PATH` is not used), then
`vcpkg install`s `aom` (the AV1 encoder/decoder), `libyuv` (RGB↔YUV
conversion; pulls in `libjpeg-turbo` transitively), and `libpng` (so
`avifenc` can read the PNG mige hands it) as shared libraries into a
repo-local install root of this codec's own
(`build\vendor\vcpkg-installed\avif\`, git-ignored) — deliberately **not**
vcpkg's own `libavif` port, since that port never passes
`-DAVIF_BUILD_APPS=ON` (so it never builds `avifenc`/`avifdec`). It then
fetches `AOMediaCodec/libavif` at its pinned ref into `build\vendor\libavif`
(git-ignored) and configures/builds it directly with CMake against that
vcpkg install tree, with `-DAVIF_BUILD_APPS=ON` and `-DAVIF_CODEC_AOM=SYSTEM`
(all other AV1 codec backends left off). Only the `avifenc` target is built,
and it — plus the
dependent `libavif`/`aom`/`libyuv`/`libjpeg-turbo`/`libpng`/`zlib` shared
libraries — is copied, with `VERSION.txt` and the licence texts, to
`tools\avif\<rid>\` (also git-ignored), one of the
locations `AvifEncLocator` searches automatically, so no PATH/env var setup
is required afterwards.

This is opt-in, not part of a normal `dotnet build`, since it needs git and
a C++ toolchain, and a from-source native build is too slow to put in every
dev/CI inner loop. To fetch it as part of a build instead of running the
script directly:

```powershell
dotnet build src\Mige.Codecs.Avif -p:FetchAvif=true
```

Requires `git`, and — on Windows — Visual Studio with the "Desktop
development with C++" workload (its C++ toolset is used to build vcpkg's
ports and libavif itself; CMake/Ninja are resolved automatically via `vcpkg
fetch`, so no separate CMake install is required on Windows). On
Linux/macOS, `cmake` is required on PATH.

### Time limit for external tools

Each run of an external tool (`heif-dec`, `dcraw_emu`, `cjpegli`, `avifenc`,
`cjxl`) may take 10 minutes. After that Mige stops the tool and the processes
it started, and the conversion fails with an error that names the tool. (Of a
tool that has itself already ended, the processes it left behind are stopped on
Windows only; Mige does not wait for them on any system.) The
`MIGE_TOOL_TIMEOUT` environment variable sets another limit in whole seconds
(at most 2147483); `0` means no limit. Any other value is an error.

### `Mige.Cli`

```
mige <input> <output> [--format <fmt>] [--bit-depth 8|16]
     [--color-space srgb|p3|adobergb|prophoto|rec2020|source] [--all-images]
     [--gpu auto|cuda|opencl|off] [--xmp-develop] [--exposure <stops>]
     [--recover-highlights] [--linear-negative-exposure] [--set Name=value]...
     [--look-dir <dir>]...
mige <input-glob> [output-dir] --format <fmt> [--jobs <n>] [--bit-depth 8|16]
     [--color-space <space>] [--all-images] [--gpu <mode>] [render options]
mige benchmark <input> [input2 ...] [--output-dir <dir>] [--bit-depth 8|16]
     [--color-space <space>] [--gpu <mode>] [render options]
mige serve [--jobs <n>] [--gpu <mode>] [render options]
mige --version
```

#### JSONL server mode

`mige serve` keeps the process and its registered codecs, GPU, profile caches,
and conversion registries open. It reads one JSON object per line from standard
input and writes one JSON object per line to standard output. The first line
reports `protocol: 1`, `ready: true`, and the mige version.

```json
{"id":1,"command":"convert","input":"photo.dng","output":"photo.png","options":{"bitDepth":8,"colorSpace":"srgb","xmpDevelop":true}}
{"id":1,"ok":true,"width":6000,"height":4000,"bitDepth":8,"colorSpace":"srgb","paths":["photo.png"],"notes":[]}
{"id":2,"command":"ping"}
{"id":2,"ok":true}
{"id":3,"command":"shutdown"}
{"id":3,"ok":true,"shutdown":true}
```

Convert options are per request: `format`, `bitDepth`, `colorSpace`, `allImages`,
`quality`, `lossless`, `xmpDevelop`, `exposure`, `recoverHighlights`,
`linearNegativeExposure`, `set`, and `lookDirs`. `set` is an array of
`Name=value` strings or an object keyed by setting name. `--jobs <n>` is the
startup-wide limit for simultaneous conversions.

Every answer preserves the request `id`. Failures use `ok: false` plus a fixed
`error` code such as `invalid-json`, `invalid-request`, `unknown-command`,
`file-not-found`, `unknown-format`, `damaged-file`, `tool-not-available`,
`out-of-memory`, `time-limit`, `cancelled`, `io-error`, or `internal-error`.
`cancel` accepts the active conversion id, and `shutdown` stops the line loop
after cancelling active work. Closing standard input performs the same shutdown.
Diagnostic text and child-process output remain on standard error; standard
output contains protocol objects only.

Registers the built-in decoders (TIFF, DNG, LibRaw, HEIF, and the common formats
of SkiaSharp) and the JPEG/PNG/WebP/TIFF/jpegli/AVIF/JPEG XL encoders into the default (process-wide) registries at startup,
then calls `ImageConverter`.
`--format` overrides the format inferred from `<output>`'s extension.
`--bit-depth 16` keeps more than 8 bits per channel; see **Bit depth** below.
`--color-space` chooses the colour space of the output; see **Colour space**
below.
`--gpu` (every mode, default `auto`) picks where DNG colour rendering runs:
`auto` tries CUDA then OpenCL and otherwise uses the CPU, `off` is CPU only.
The Camera Raw options are described under **Camera Raw settings**.
Clear,
non-crashing error messages for missing files, unsupported input formats,
and unregistered output formats.

When `<input>` contains `*` or `?`, every matching file is converted
(wildcard mode), two at once by default. `--jobs <n>` sets how many (at least
1). In the measured batches four at once took 10 to 12% less time than two, but
1.6 to 1.9 times the memory; use `--jobs 1` if large files run out of memory.
Eight files of 61.6 MP with develop sliders peaked at 23.7 GB with two at once
(49.5 s) and at 20.4 GB with one (60.9 s). Those batches rendered on the GPU, which takes one file at a time, at 8 bits.
Renders on the CPU (`--gpu off`, no device, or files that fall back) do not
wait for each other, so two can run at once. With 8 files of 24 MP at
`--bit-depth 16` and `--xmp-develop`, two at once peaked at 6.9 to 11.3 GB on
the CPU (25.5 to 38.1 s) and at 8.1 to 9.2 GB on the GPU (15.8 to 17.1 s). See
`docs/batch-performance-2026-12.md` and `docs/16-bit-output-2026-12.md`.
`--jobs` with a single file or with `benchmark` is an error, since both convert
one at a time.

`--all-images` converts every image of a HEIC or TIFF that holds several, to
numbered files, in the order of the file (TIFF) or that of `heif-dec`:
`out.jpg` becomes `out-1.jpg`,
`out-2.jpg`, and so on, and a note says how many were written. It does not say
which one is the main image of a HEIC. A file with one image, or of another format, gives
`out.jpg` as without the option. When `heif-dec` cannot decode every image, or a
page of a TIFF is of a kind that mige does not read, the
conversion fails and writes nothing. When a later step fails, such as encoding
the second image, the images before it stay, and the error says how many.

- A single file overwrites existing files, as without the option.
- In wildcard mode nothing is overwritten: a file fails, with the path in the
  error and nothing written, when one of its numbered names exists or belongs to
  another file of the batch (compared without case). The others are converted.
  So a second run of the same batch fails for the files with several images
  until the numbered files are moved. The `-m` of a taken name comes before the
  number: when `p.jpg` exists, `p.heic` gives `p-m-1.jpg` and `p-m-2.jpg`.
- `benchmark` does not take the option.

`mige benchmark` converts each input to every built-in format, one conversion
at a time, and prints the size and the whole conversion time (decode, render,
encode, write) of each. A second table has one row per input with the DNG
colour-render time on the CPU and on the GPU and the speed-up (CPU time over
GPU time). Both render the same prepared file with the settings of the
conversion, and only that call is timed: the GPU time includes copying the
image to the device and back, and neither includes decode (`Prepare`),
rotation, post steps or encoding. With `--color-space` the render goes into that
space, with the change to its curve, and the render of an HDR profile includes
the roll-off. Each figure is the median of 3 renders after
untimed ones for at least 1 second (device start-up, kernel compilation, the
JIT), so a DNG costs one more `Prepare` and, on each side (CPU and GPU), about
1 second plus up to 4 renders. Without a time the cell is a dash with the reason:
`GPU off`, `no device`, `HDR profile`, `out of memory` (also a file skipped because one
that needed no more device memory ran out of it), `declined` (another profile
the GPU backend does not take), `failed`, `unreadable`, or `not a DNG`. A GPU
render that fell back to the CPU is never shown as a GPU time. The table is
left out when no input is a DNG. With `--bit-depth 16` both times are those of
the 16-bit render, and the first table has a `Bits` column with the depth of
each file written (8 for an 8-bit source).

#### Colour space

`--color-space <space>` (every mode, once, matched in any case) sets the colour
space of the output:

| `<space>` | Output |
|---|---|
| `srgb` (default) | sRGB, without a tag |
| `p3` | Display P3, for screens that show more than sRGB |
| `adobergb` | Adobe RGB (1998) |
| `prophoto` | ProPhoto RGB (ROMM) |
| `rec2020` | Rec.2020, with its own SDR curve |
| `source` | the space of the input when it is one of these five, else sRGB with a note; sRGB for DNG and camera RAW |

- **By default everything becomes sRGB.** A JPEG, PNG, WebP, TIFF or HEIC with a
  colour profile, such as most iPhone photos (Display P3), is converted, so its colours
  look right everywhere; colours outside sRGB are clipped. A file without a
  profile is taken as sRGB, and it and a file tagged as sRGB keep their numbers. A
  [TIFF with floating point samples](#tiff-input) is taken as linear light instead.
- **sRGB output has no tag:** programs take a file without one as sRGB. Output in
  any other space always has one:

  | Format | Tag |
  |---|---|
  | `jpg`, `png`, `webp`, `tiff`, `jpegli` | an ICC profile |
  | `avif` | codes (CICP) for `p3` and `rec2020`, an ICC profile for the others |
  | `jxl` | codes for `p3`, an ICC profile for the others; `cjxl` itself turns that of `adobergb` and `rec2020` into codes in a lossy file |

  Some viewers read the code for Rec.2020's curve as gamma 2.4, so the dark tones
  of a Rec.2020 AVIF or lossy JPEG XL can look a little different in them.
- **A profile that cannot be used never stops a conversion.** The numbers are kept
  as they are, as sRGB, also with another `--color-space`, and a note names the
  file and the reason: a damaged profile, a CMYK one, an HDR one (PQ or HLG), or
  one with tables instead of a matrix and a curve. One with tables is used after
  all for most grey or transparent images read at 8 bits (not a TIFF): they are converted from
  it to sRGB, without a note.
- **Not seen:** Adobe RGB that a camera names only in the EXIF data of a JPEG, a
  profile in a BMP or GIF, and colour that a HEIC names only inside its video
  stream, not in a colour box. Such files are taken as sRGB.
- **DNGs are rendered straight into the space**, so they can use all its colours.
  **Camera RAW is not:** `dcraw_emu` gives sRGB, which is then converted, so the
  file holds no more colours than sRGB. `dcraw_emu` is asked for the curve of sRGB
  (`-g 2.4 12.92`).
- **`prophoto` and `rec2020` need 16 bits.** Their steps at 8 bits are so wide that
  smooth areas can show bands. It works, with one note per run that recommends
  `--bit-depth 16`. That helps only a source with more than 8 bits (DNG, camera
  RAW, 16-bit PNG, TIFF over 8 bits, HEIC over 8 bits); any other stays at 8 bits, never padded.
- **Some Camera Raw settings look different in a wide space**, because they were
  fitted for sRGB. A note names them: the red, green and blue point curves in
  every space but sRGB, `Dehaze` in Adobe RGB, ProPhoto RGB and Rec.2020, and
  colour grading in ProPhoto RGB. Others, such as sharpening, differ slightly,
  without a note.
- **There is no HDR output.** A DNG with an HDR camera profile, and an HDR edit of
  Lightroom (`HDREditMode`), are rendered as SDR in every space; no file is
  written with a PQ or HLG curve.

#### Bit depth

`--bit-depth 8|16` (every mode, default 8) sets the bits per channel. 16 means
as many as the format holds, up to 16:

| Format | `--bit-depth 16` writes, from a DNG, camera RAW, 16-bit PNG, or TIFF or HEIC over 8 bits |
|---|---|
| `png`, `tif`/`tiff`, `jxl` | 16 bits |
| `avif` | 12 bits, the most it holds, with one note per run |
| `jpg`/`jpeg`, `webp`, `jpegli` | nothing: a usage error (exit 2) before any file is decoded |

- **Only DNGs, camera RAW, 16-bit PNGs, and TIFF and HEIC files over 8 bits give
  16 bits.** Every other source (JPEG, WebP, an 8-bit PNG, TIFF or HEIC) is decoded to 8
  bits in Mige, and so is an interlaced 16-bit PNG. It is still converted, to an
  8-bit file, with a note that names it. Camera RAW is rendered by `dcraw_emu`
  (`-6`), and its high bytes are the 8-bit render. Of a 16-bit PNG or TIFF the samples
  are kept as stored, unless its colour profile calls for a conversion (at 16
  bits too) or a TIFF has floating point samples; alpha is dropped. A
  damaged one is an error, where at 8 bits a PNG that is cut off still gives
  the part that is there. A HEIC over 8 bits reaches Mige as such a PNG from
  `heif-dec`; this is untested with real files.
- **`--gpu` works as at 8 bits:** 16-bit renders run on the GPU when it takes
  the file, else on the CPU. On the 31 golden samples the two differ by at most
  1 code of 65535, and by up to 59 on photos with develop settings.
- **`mige benchmark --bit-depth 16`** writes the formats that hold 8 bits at 8,
  with one note that lists them, and the others as in the table.
- The colours are the same as at 8 bits; `--color-space` changes them, not the
  depth.
- Measured (`docs/16-bit-output-2026-12.md`): reduced to 8 bits, a render is
  within 1 code of the 8-bit one on the 31 golden samples. With strong develop
  settings the two differ more (mean about 1 code, at most 16), because the
  8-bit steps round each time. The colour render of a 24 MP file took 0.48 s on
  the GPU and 1.40 s on the CPU, and its whole conversion to TIFF 3.1 s.

## Camera Raw settings

By default a DNG renders as Adobe's native `dng_validate` does (within 1 code
on the golden samples, 4 on one synthetic sample). With
`--xmp-develop`, Mige also reads the Camera Raw (`crs:`) settings of the file
(the `<name>.xmp` sidecar, else the XMP in the file) and applies the ones it
supports. A floating-point (HDR merge) DNG that Camera Raw never processed
(settings with no `crs:ProcessVersion`, or none at all) is rendered as Camera
Raw opens it, with its defaults underneath whatever the file holds (a crop, for
example): the
file's own camera profile with the Adobe Color look (its table and tone curve
from the installed Camera Raw profiles or `--look-dir`), Sharpness 40, colour
noise reduction 25,
HDR editing on (`HDREditMode` 1, `HDRMaxValue` +4) and every other slider at 0,
with the note
`no Camera Raw settings: Camera Raw defaults applied (Adobe Color, Sharpness 40, Colour NR 25, HDR editing)`.
`--set` still beats both. An integer DNG gets no defaults: it renders with what
it holds. In detail:

- **Applied:** the camera profile Mige renders with (the DNG's embedded
  profile) when `CameraProfile` is absent, `Embedded` or names that profile;
  `Exposure2012` (when it plus `--exposure` is negative, split: a share,
  `Tone.NegativeExposureLinearShare` at 0.65 by default, is a uniform linear
  gain on the camera values, after a highlight rebuild and with a black-point
  offset, and the rest is dngSharp's native exposure, with highlight recovery as
  `--recover-highlights` gives; `--linear-negative-exposure` renders all of it
  linearly instead, as share 1 does), the tone sliders (`Contrast2012`, `Highlights2012`,
  `Shadows2012`, `Whites2012`, `Blacks2012`, as one global tone curve, with a
  share of Highlights and Shadows applied locally, see below; SDR profiles
  only), `Vibrance` and `Saturation` (as a profile look
  table; `colour sliders not applied: no camera profile` for a file that has
  none), the look (`crs:Look`, resolved from the Camera Raw profile folders or
  `--look-dir`, at the look's `Amount`) and the crop (`HasCrop`,
  `CropTop`, `CropLeft`, `CropBottom`, `CropRight`, `CropAngle`).
  The crop values apply only with `HasCrop=True`. Crop rectangles that are
  degenerate, outside 0-1 or smaller than a pixel are ignored with a note.
  `CropAngle` (-45 to 45 degrees) is applied as Camera Raw applies it: the
  crop values still give the top-left and bottom-right corners of the crop,
  and the crop is the rectangle between them with its sides turned by the
  angle, so the output has that rectangle's size, not the straight crop's.
  A positive angle turns the content counter-clockwise on screen. Checked
  against one Camera Raw export (same size, mean ΔE2000 1.6). Where the
  rectangle reaches outside the image the edge pixels are repeated, with a
  note; an angle outside the range is noted, reported, and the crop applied
  straight, and so is an angle at which the rectangle has no area.
  With an HDR camera profile the tone sliders are not applied: they are
  reported, with the note `tone sliders not applied: HDR profile` (and
  `... no camera profile` for a file that has none). Camera Raw adjusts
  highlights and shadows locally; a single global curve only approximates it.
  `Contrast2012` and `Whites2012` currently have almost no visible effect,
  because their fitted strengths are near zero (see
  `docs/develop-baseline-2026-12.md`).
  Positive `Vibrance` grows with the square of the slider: its strength and
  that power are set from two single-slider Camera Raw exports (+50 and +100),
  where Camera Raw's +100 does over four times what its +50 does. On the
  reference set, which has only +8 to +15 in whole edits, this scores worse
  than the earlier fit (mean ΔE2000 5.46 against 5.18 on the files with
  Vibrance). The fit did not determine `Saturation`'s strength, which stays at the
  hand-set 1.0. Negative `Vibrance` uses a separate, unfitted strength of
  1.0: at -100 muted colours lose most of their saturation, but outside skin
  hues only true greys reach zero. Negative values have not been
  compared with Camera Raw.
  Also the tone curve panel. The parametric curve (`ParametricShadows`,
  `ParametricDarks`, `ParametricLights`, `ParametricHighlights`, with
  `ParametricShadowSplit`, `ParametricMidtoneSplit`,
  `ParametricHighlightSplit`) is applied, not yet fitted. Each region moves
  its centre by an amount bounded by the room to the next centre, so the curve
  stays smooth and increasing at any setting. It and the point curve
  `ToneCurvePV2012` are composed with the tone sliders into one curve after
  the profile's own (sliders, then parametric, then point); that placement of
  the master point curve has not been verified against Camera Raw. Split points
  that are not increasing inside 0-100 are replaced by 25/50/75, with a note,
  and a point curve that decreases is flattened there, with a note. Like the
  tone sliders, these two are not applied with an HDR camera profile or without
  a camera profile (`tone curve not applied: ...`). The per-channel point
  curves `ToneCurvePV2012Red`, `...Green` and `...Blue` are exact lookup
  tables on the rendered image, after the crop, and apply to HDR-profile
  output too; they may decrease. A point curve with invalid points (fewer than
  two, x not increasing, a value outside 0-255) is not applied: it is
  reported, with a note naming it.
  Also HDR edits (`HDREditMode`), rendered as SDR: one more curve, last in the
  same tone curve, darkens the upper tones (`Hdr.SdrStrength`, `Hdr.SdrStart`,
  `Hdr.SdrEnd`). The curve is **fitted** to the reference set's HDR edits
  (`docs/develop-baseline-2026-12.md`, "M11 Part C"). While the curve applies,
  the `SDR*` sliders (`SDRBrightness`, `SDRContrast`, `SDRClarity`,
  `SDRHighlights`, `SDRShadows`, `SDRWhites`, `SDRBlend`) are not applied and
  are reported when not 0. With an HDR camera profile or without a camera
  profile the curve is not applied (`HDR edit SDR curve not applied: ...`).
  Also the 24 HSL sliders (`HueAdjustment*`, `SaturationAdjustment*`,
  `LuminanceAdjustment*`), applied, not yet fitted, as hue bands of a profile
  look table, HDR profiles included (`HSL not applied: no camera profile` for
  a file that has none). The bands are cut in the HSV hues of the profile's
  working space, which may not be Camera Raw's idea of hue.
  Also sharpening (`Sharpness`, `SharpenRadius`, `SharpenDetail`,
  `SharpenEdgeMasking`) and colour noise reduction (`ColorNoiseReduction`,
  `ColorNoiseReductionDetail`, `ColorNoiseReductionSmoothness`), as CPU steps
  on the rendered image, after the crop. Their coefficients are fitted only at
  Camera Raw's default values (see `docs/develop-baseline-2026-12.md`):
  `SharpenRadius`, `SharpenDetail`, the mappings of
  `ColorNoiseReductionDetail` and `ColorNoiseReductionSmoothness`, and
  `Sharpness` away from 40 are applied but unfitted. `SharpenEdgeMasking` is
  set from two single-slider Camera Raw exports of one picture (50 and 100):
  the mask grows much faster than the slider, so 50 masks little and 100
  leaves only strong edges. Camera Raw's defaults
  (`Sharpness` 40, `ColorNoiseReduction` 25) are applied like any other value;
  0 turns a step off. A value that is out of range or not a number, or a noise radius that
  rounds to 0 pixels on a small image, is named in a `sharpening: ...` or
  `colour noise reduction: ...` note.
  Also white balance (`WhiteBalance`, `Temperature`, `Tint`), as red and blue
  camera gains before the colour render, on both GPU and CPU. `As Shot`, or no
  `WhiteBalance`, leaves the file as it is. The presets `Daylight`, `Cloudy`,
  `Shade`, `Tungsten`, `Fluorescent` and `Flash` (names matched in any case)
  are applied, not yet fitted to Camera Raw; `Temperature` and `Tint` stored
  next to a preset are part of it and ignored; given with `--set` together with
  `--set WhiteBalance=<preset>`, they are not applied and are reported.
  `Custom` uses `Temperature` (2000 to 50000 K) and `Tint` (-150 to +150), and
  a missing one keeps the as-shot value. `--set Temperature=...` or `--set Tint=...` without
  `--set WhiteBalance=...` means `Custom`. White balance is not applied, and
  is reported with a note, for `Auto` or an unknown name, an output-referred
  file (where Camera Raw's sliders are relative), an HDR camera profile, a
  file without a camera colour matrix or without three camera colours, a
  stored value that is not a number, and a value outside the range.
  Known limitation: the gains re-balance the camera values, but the colour
  matrix and the profile's hue/saturation map stay interpolated for the
  as-shot white. With dual- or triple-illuminant profiles, a large move (for
  example tungsten to daylight) keeps the as-shot blend.
  Also the effects and local adjustments of M9, each **applied, not yet
  fitted** to Camera Raw (their coefficients are best guesses; see
  `docs/develop-baseline-2026-12.md`):
  - grayscale and the B&W mix (`ConvertToGrayscale`, `GrayMixerRed` ...
    `GrayMixerMagenta`), as the last edit of the profile look table, on the GPU
    and the CPU. In grayscale mode the 24 HSL sliders do nothing, as in Camera
    Raw, and count as applied. A creative look that turns grayscale on (its
    `Unsupported` list holds `ConvertToGrayscale`) does so with the mixer values
    of its own parameters, unless the file sets `GrayMixer*`; the look's
    `Amount` does not scale the conversion. `--set ConvertToGrayscale=False`
    beats the look and gives a colour render (the look note then names the
    look's `ConvertToGrayscale` and `GrayMixer*`); a file value of `False` next
    to such a look does not. Known limitation: the creative
    look's own table runs after the conversion, and on grey input it can change
    only value, so a look's toning of a black-and-white image is lost and the
    result stays grey. Without a camera profile grayscale is not applied
    (`grayscale not applied: no camera profile`) and is reported;
  - colour grading and split toning (`SplitToningShadowHue`,
    `SplitToningShadowSaturation`, `SplitToningHighlightHue`,
    `SplitToningHighlightSaturation`, `SplitToningBalance`, the
    `ColorGradeMidtone*`, `ColorGradeGlobal*` and `ColorGrade*Lum` values and
    `ColorGradeBlending`). Camera Raw writes the shadow and highlight wheels and
    the balance under the split-toning names; the spellings
    `ColorGradeShadowHue`/`Sat`, `ColorGradeHighlightHue`/`Sat` and
    `ColorGradeBalance` are accepted as aliases and win when present;
  - `Clarity2012`, `Texture` and `Dehaze`;
  - luminance noise reduction (`LuminanceSmoothing`,
    `LuminanceNoiseReductionDetail`, `LuminanceNoiseReductionContrast`), whose
    radius is in pixels of the rendered image, as for sharpening;
  - the post-crop vignette (`PostCropVignetteAmount`, with `...Midpoint`,
    `...Feather`, `...Roundness`, `...Style` 1, 2 or 3 and
    `...HighlightContrast`); another style is not applied, with the note
    `post-crop vignette not applied: unknown style <v>`, and the amount is
    reported;
  - grain (`GrainAmount`, `GrainSize`, `GrainFrequency`). The grain depends
    only on the file's name and the pixel's position: the seed is FNV-1a
    (32 bit) over the UTF-8 of the lower-case file name, without folders (0
    when there is none), and the noise is counter-based, so the same file gets
    the same grain on every run, on the GPU or the CPU, alone or in a batch,
    and two names get different grain.

  All but grayscale are CPU steps on the rendered image, after the crop, in
  the fixed order luminance noise reduction, Dehaze, Clarity/Texture, local
  Highlights/Shadows, colour grading, sharpening, vignette, grain.
  Clarity, Texture, Dehaze, local Highlights/Shadows and grain sizes scale
  with the long edge of the rendered image (`max(W, H) / 6000`). A value
  outside Camera Raw's range for its slider is clamped to it, with a note
  (`PostCropVignetteAmount 500 clamped to 100`); the tone and colour sliders,
  the parametric curve's four regions and the 24 HSL sliders do the same
  (`Contrast2012 150 clamped to 100`).
  `Highlights2012` and `Shadows2012` are now partly **local**: a share of the
  two sliders (`Local.ToneBlend` 0.73954) moves from the global tone curve into
  an edge-aware base/detail step (a guided filter on the luma), and that share,
  its radius and epsilon and the two sliders' strengths are **fitted on the
  reference set** (see the baseline). `Local.ToneEdgeWeight` (1) makes the base
  follow strong edges, for a smaller halo beside them. On a flat region the two parts
  approximately add up to the global curve. Local tone is not applied with an HDR camera profile, like
  the tone sliders.
- **Reported, not applied:** these are named in one line on stderr,
  `note: Camera Raw settings not applied: ...`, when present and not at their
  default:
  - every other numeric setting in the list below: transform
    (`PerspectiveVertical`, `PerspectiveHorizontal`, `PerspectiveRotate`,
    `PerspectiveAspect`, `PerspectiveScale`, `PerspectiveX`, `PerspectiveY`,
    `PerspectiveUpright`), lens (`LensProfileEnable`,
    `LensManualDistortionAmount`, `VignetteAmount` (the lens vignette, not the
    post-crop one), `AutoLateralCA`, `DefringePurpleAmount`,
    `DefringeGreenAmount`), calibration (`ShadowTint`, `RedHue`,
    `RedSaturation`, `GreenHue`, `GreenSaturation`, `BlueHue`,
    `BlueSaturation`), HDR editing (`HDREditMode`, unless its SDR curve is
    applied; see above) and the newer `Glow` and `ReshapeAmount`;
  - the M9 settings in the cases that cannot be applied: grayscale with no
    camera profile, a post-crop vignette of unknown style, and the tone
    sliders (local share included) on HDR output;
  - the tone curve, HSL and crop angle settings when they can't be applied
    (see above; `CropAngle` counts only with `HasCrop=True`);
  - `WhiteBalance`, `Temperature` and `Tint` when the white balance can't be
    applied (see above; `Temperature` and `Tint` count only with a white
    balance other than `As Shot`, or when set with `--set`);
  - local corrections and retouching that are not empty
    (`MaskGroupBasedCorrections`, `GradientBasedCorrections`,
    `CircularGradientBasedCorrections`, `PaintBasedCorrections`,
    `RetouchAreas`, `RemoveAreas`), point colour (`PointColors`) and lens blur
    (`LensBlur`);
  - a `CameraProfile` that names a profile other than the one rendered (its
    `LookTable` goes with it and is not listed separately);
  - every `--set` name that is not applied and not at the value that does
    nothing (for example crop values without `HasCrop=True`; `Texture=0`
    or `HasCrop=False` are not reported).

  Later milestones move settings from this list to the applied one.
- **Unrecognised:** any other `crs:` name with a value (not empty, not
  `False`) that Mige does not know is named in a second line,
  `note: unrecognised Camera Raw settings: ...`, in ordinal order. A
  `ProcessVersion` below 6.7 (Camera Raw's pre-2012 processes, with sliders
  such as `Exposure` and `FillLight`) adds the note
  `process version <v> settings (pre-2012) are not supported`.
- **No effect:** metadata (versions, file name, digests such as
  `CameraProfileDigest`, lens profile names, crop constraints) and modifiers that only shape
  another setting (the parametric splits, the vignette's shape, grain size,
  colour-grade blending and balance, the B&W mix, ...) are never reported on
  their own; those of an applied setting count as applied with it. Each one is listed in `CameraRawDefaults.NoEffect`.

Where the settings come from, highest priority first:

1. `--set Name=value` on the command line;
2. a sidecar `<name>.xmp` next to the input file (it replaces the embedded
   XMP entirely; a sidecar that is not valid XML, is larger than 4 MB or has no
   `crs:` settings at all is ignored with a note, and the embedded XMP is used);
3. the XMP embedded in the DNG;
4. for a floating-point DNG only, Camera Raw's defaults (the Adobe Color look,
   Sharpness 40, colour noise reduction 25, HDR editing, every other slider at
   0), underneath whatever the file holds, when its settings have no
   `crs:ProcessVersion` (a file Camera Raw never processed, or no XMP at all).

Under develop (`--xmp-develop`, `--look-dir` or `--set`), a negative develop
exposure (`--exposure` plus `Exposure2012`) is split, even when the file has no
XMP: by default a share of 0.65 is a linear gain and the rest a native render
exposure, with highlight recovery on; `--linear-negative-exposure` (or a share
of 1, or an HDR profile, where dngSharp does not recover highlights) renders
all of it linearly. A render without develop stays native. A floating-point DNG
with no XMP gets Camera Raw's defaults (item 4 above), so under develop it
renders with the Adobe Color look, sharpening and colour noise reduction; an
integer DNG with no XMP does not. Numbers may be written
with a leading `+` (`+0.50`), as Camera Raw does, as an attribute or an element.

| Option | Effect |
|---|---|
| `--xmp-develop` | Apply the file's Camera Raw settings (implied by `--set` and `--look-dir`). |
| `--exposure <stops>` | Extra exposure in stops, -10 to 10 (added to the XMP exposure). |
| `--recover-highlights` | Rebuild clipped channels instead of the camera-white clip (SDR only). Always on in a develop render with a negative exposure. |
| `--linear-negative-exposure` | dngSharp's linear-negative exposure mode. In a develop render with a negative exposure, renders the whole exposure linearly (as `Tone.NegativeExposureLinearShare` 1 does) instead of the default split: 0.65 of it as a linear gain, the rest native. |
| `--set Name=value` | Override one setting (repeatable); beats the sidecar and the embedded XMP. |
| `--look-dir <dir>` | Extra folder searched for Camera Raw look profiles (repeatable; implies `--xmp-develop`). |

`--set` accepts these names (case-sensitive). Numeric names take a number;
`HasCrop` and `ConvertToGrayscale` take `True` or `False`; `WhiteBalance` takes
a name such as `As Shot` (matched in any case and written as `As Shot`); the
three parametric split points take a number from 0 to 100. The tone and colour
sliders (`Contrast2012`, `Highlights2012`, `Shadows2012`, `Whites2012`,
`Blacks2012`, `Saturation`, `Vibrance`), the parametric curve's regions
(`ParametricShadows`, `ParametricDarks`, `ParametricLights`,
`ParametricHighlights`), the 24 HSL sliders and the M9 sliders and modifiers take a
number in Camera Raw's range: -100 to 100 for the tone and colour sliders, the
parametric regions, the HSL sliders, `Texture`,
`Clarity2012`, `Dehaze`, `PostCropVignetteAmount`,
`PostCropVignetteRoundness`, the balances and the `ColorGrade*Lum` values;
0 to 360 for the hues; -200 to 200 for `GrayMixer*`; 1, 2 or 3 for
`PostCropVignetteStyle`; 0 to 100 for the others (amounts, saturations,
detail, contrast, midpoint, feather, highlight contrast, grain size and
frequency, blending). Unknown names, non-numeric values and values outside
these ranges are usage errors (exit 2). The point tone curves
(`ToneCurvePV2012`, `...Red`, `...Green`, `...Blue`) are lists of points and
cannot be set with `--set`; put them in a sidecar.
Names that are not yet applied are still accepted and are reported in the
"not applied" note unless set to the value that does nothing. The crop values need
`HasCrop=True` to apply.

- Tone and presence: `Exposure2012`, `Contrast2012`, `Highlights2012`,
  `Shadows2012`, `Whites2012`, `Blacks2012`, `Texture`, `Clarity2012`,
  `Dehaze`, `Vibrance`, `Saturation`
- White balance: `Temperature`, `Tint`, `WhiteBalance`
- HSL hue: `HueAdjustmentRed`, `HueAdjustmentOrange`, `HueAdjustmentYellow`, `HueAdjustmentGreen`, `HueAdjustmentAqua`, `HueAdjustmentBlue`, `HueAdjustmentPurple`, `HueAdjustmentMagenta`
- HSL saturation: `SaturationAdjustmentRed`, `SaturationAdjustmentOrange`, `SaturationAdjustmentYellow`, `SaturationAdjustmentGreen`, `SaturationAdjustmentAqua`, `SaturationAdjustmentBlue`, `SaturationAdjustmentPurple`, `SaturationAdjustmentMagenta`
- HSL luminance: `LuminanceAdjustmentRed`, `LuminanceAdjustmentOrange`, `LuminanceAdjustmentYellow`, `LuminanceAdjustmentGreen`, `LuminanceAdjustmentAqua`, `LuminanceAdjustmentBlue`, `LuminanceAdjustmentPurple`, `LuminanceAdjustmentMagenta`
- Parametric curve: `ParametricShadows`, `ParametricDarks`,
  `ParametricLights`, `ParametricHighlights`, `ParametricShadowSplit`,
  `ParametricMidtoneSplit`, `ParametricHighlightSplit`
- Detail: `Sharpness`, `SharpenRadius`, `SharpenDetail`,
  `SharpenEdgeMasking`, `LuminanceSmoothing`,
  `LuminanceNoiseReductionDetail`, `LuminanceNoiseReductionContrast`,
  `ColorNoiseReduction`, `ColorNoiseReductionDetail`,
  `ColorNoiseReductionSmoothness`
- Effects: `PostCropVignetteAmount`, `PostCropVignetteMidpoint`,
  `PostCropVignetteFeather`, `PostCropVignetteRoundness`,
  `PostCropVignetteStyle`, `PostCropVignetteHighlightContrast`,
  `GrainAmount`, `GrainSize`, `GrainFrequency`, `Glow`, `ReshapeAmount`
- Black and white: `ConvertToGrayscale`, `GrayMixerRed`, `GrayMixerOrange`,
  `GrayMixerYellow`, `GrayMixerGreen`, `GrayMixerAqua`, `GrayMixerBlue`,
  `GrayMixerPurple`, `GrayMixerMagenta`
- Colour grading: `SplitToningShadowSaturation`,
  `SplitToningHighlightSaturation`, `ColorGradeMidtoneSat`,
  `ColorGradeGlobalHue`, `ColorGradeGlobalSat`, `ColorGradeGlobalLum`,
  `ColorGradeMidtoneHue`, `ColorGradeShadowLum`, `ColorGradeMidtoneLum`,
  `ColorGradeHighlightLum`, `SplitToningShadowHue`, `SplitToningHighlightHue`,
  `ColorGradeShadowHue`, `ColorGradeShadowSat`, `ColorGradeHighlightHue`,
  `ColorGradeHighlightSat`, `SplitToningBalance`, `ColorGradeBalance`,
  `ColorGradeBlending`
- Geometry and lens: `CropAngle`, `LensProfileEnable`, `PerspectiveRotate`,
  `PerspectiveVertical`, `PerspectiveHorizontal`, `PerspectiveAspect`,
  `PerspectiveScale`, `PerspectiveX`, `PerspectiveY`, `PerspectiveUpright`,
  `LensManualDistortionAmount`, `VignetteAmount`, `AutoLateralCA`,
  `DefringePurpleAmount`, `DefringeGreenAmount`
- Calibration: `ShadowTint`, `RedHue`, `RedSaturation`, `GreenHue`,
  `GreenSaturation`, `BlueHue`, `BlueSaturation`
- HDR: `HDREditMode`
- Crop: `HasCrop`, `CropTop`, `CropLeft`, `CropBottom`, `CropRight`

The list is `CameraRawDefaults.KnownSliders` plus the crop, white-balance,
detail modifier and parametric split names, `ConvertToGrayscale`, the B&W mix
and the M9 modifiers (`CameraRawSet`).

GPU: with no `--gpu` option, Mige renders on the GPU when one is available
(`--gpu auto`) and falls back to the CPU per file, at 8 and at 16 bits. Exposure, the tone sliders,
the parametric and master point curves, Vibrance, Saturation, HSL, white
balance and the look are part of the colour render and work on both;
grayscale and the B&W mix are a look-table edit and work on both too;
the crop (with its angle), the per-channel curves, noise reduction, Dehaze,
Clarity, Texture, local Highlights/Shadows, colour grading, sharpening,
vignette and grain are applied afterwards on the CPU.

## Tools

`tools/DevelopFit` measures the `--xmp-develop` renders against Camera Raw
JPEGs (ΔE2000 per file and per slider group) and sweeps or fits the slider
coefficients; see [`docs/develop-fit.md`](docs/develop-fit.md).

## Adding a new decoder or encoder

1. Create a new class library, reference `Mige.Core` (plus whatever codec
   library you're wrapping — never modify that library, only reference it).
2. Implement `IImageDecoder` or `IImageEncoder`.
3. Register an instance into `DecoderRegistry.Default` /
   `EncoderRegistry.Default` (or a custom registry, for library consumers who
   don't want the shared default) wherever your host app starts up — e.g.
   `Mige.Cli`'s `Program.RegisterBuiltIns()`. For an encoder in the CLI, also
   add its format token to `Program.BuiltInFormats`, which `benchmark` and the
   `--bit-depth` error use.

An encoder that can write more than 8 bits per channel says so in
`MaxBitDepth`. An encoder must write the colour space of an image that is not
sRGB (`DecodedImage.ColorSpace`) into the file, or convert the image to sRGB;
otherwise its colours come out wrong without a note.

No changes to `Mige.Core`, `ImageConverter`, or existing codec projects are
needed to add a new format.

## Status

- ✅ DNG decode (LinearRaw / RGB / Bayer CFA via bilinear demosaic — whatever
  dngSharp's `DngRenderer` supports) → JPEG, PNG, WebP, TIFF, AVIF, JPEG XL,
  with optional GPU colour rendering.
- Validated against native `dng_validate` renders of the 31 golden samples
  (dngSharp's `tests/golden/*/rendered.tif`): within 1 code, CPU and GPU,
  except one synthetic sample (within 4).
- xUnit tests in `tests\Mige.Tests` cover the golden DNG renders, GPU/CPU
  parity, decoder failure behaviour and CLI option parsing (see **Tests**).
- ✅ Ordinary TIFF input of the common kinds; the others are an error, see
  [TIFF input](#tiff-input).

## Tests

```powershell
dotnet test Mige.slnx
```

- Render tests compare against Adobe's native `dng_validate` output using the
  DNG SDK samples and golden TIFFs from a dngSharp checkout at `..\dngSharp`
  (next to this repo) or at the path in `MIGE_DNGSHARP_ROOT`. They skip when
  no checkout is found. A set but invalid `MIGE_DNGSHARP_ROOT` does not fall
  back to the sibling folder.
- `MIGE_GOLDEN_REQUIRED=1` turns a missing checkout into a failure, so a
  misconfigured machine cannot report green by skipping everything.
- GPU parity tests skip when there is no CUDA/OpenCL device.
- The two speed tests assert their time budget in a Release build only. Run them
  with nothing else running (they need the reference set, `tests\testdata` in the
  dngSharp checkout, and fail without it when `MIGE_GOLDEN_REQUIRED=1`):

  ```powershell
  $env:MIGE_GOLDEN_REQUIRED = '1'
  dotnet build Mige.slnx -c Release
  dotnet test tests\Mige.Tests -c Release --no-build --logger "console;verbosity=detailed" --filter "FullyQualifiedName~DetailPerformanceTests|FullyQualifiedName~PostStepBenchmarkTests"
  ```
- CI has neither a dngSharp checkout nor a GPU, so it runs only the
  fake-based and option-parsing tests.

## Build / run

```powershell
dotnet build Mige.slnx
dotnet run --project src\Mige.Cli -- <input> <output> [--format <fmt>] [--bit-depth 8|16] [--gpu <mode>]
```

`Mige.Codecs.Dng` depends on the `DngSharp.Dng.Sdk` NuGet package from
nuget.org, so no extra package-source setup is needed.
