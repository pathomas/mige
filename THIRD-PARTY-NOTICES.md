# Third-party notices

A mige release archive carries mige itself (see `LICENSE`), five codec tools
with their libraries, and the .NET runtime and packages of a self-contained
publish. This file lists those third-party components.

## Bundled codec tools

Each tool is in `tools/<codec>/<rid>/`. The licence files of its sources are in
`tools/<codec>/<rid>/licenses/<source>/`, and `VERSION.txt` beside the tool
names the source refs it was built from. The refs below are those of
`build/tool-versions.psd1`. A library marked "vcpkg" is the version of that
port in <https://github.com/microsoft/vcpkg> at
`04a9d8e5212d01ee1dd9478eadd9caade4f8b0d4`.

The libraries of libheif, libde265 and LibRaw, which are under the GNU Lesser
General Public License, are separate files that may be replaced, and their
source is the release file `mige-<tag>-third-party-sources.tar.gz`.

### cjpegli (`tools/jpegli/<rid>/`)

| Component | Source | Licence | Licence text |
|---|---|---|---|
| jpegli, ref `031a0077f5799a6041004267fc12b956c1f52a20` | <https://github.com/google/jpegli> | BSD-3-Clause, with an additional patent grant (`PATENTS`) | `tools/jpegli/<rid>/licenses/jpegli/` |
| Highway (jpegli submodule) | <https://github.com/google/highway> | Apache-2.0 or BSD-3-Clause, at your choice; `hwy/contrib/random/random-inl.h` is CC0-1.0 | `tools/jpegli/<rid>/licenses/highway/` |
| Little CMS (lcms2, jpegli submodule) | <https://github.com/mm2/Little-CMS> | MIT | `tools/jpegli/<rid>/licenses/lcms/` |
| skcms (jpegli submodule) | <https://skia.googlesource.com/skcms> | BSD-3-Clause | `tools/jpegli/<rid>/licenses/skcms/` |
| libjpeg-turbo (jpegli submodule) | <https://github.com/libjpeg-turbo/libjpeg-turbo> | IJG, BSD-3-Clause (Modified BSD) and zlib | `tools/jpegli/<rid>/licenses/libjpeg-turbo/` |

This software is based in part on the work of the Independent JPEG Group.

### cjxl (`tools/jpegxl/<rid>/`)

| Component | Source | Licence | Licence text |
|---|---|---|---|
| libjxl, ref `v0.11.2` | <https://github.com/libjxl/libjxl> | BSD-3-Clause, with an additional patent grant (`PATENTS`) | `tools/jpegxl/<rid>/licenses/libjxl/` |
| Brotli (libjxl submodule) | <https://github.com/google/brotli> | MIT | `tools/jpegxl/<rid>/licenses/brotli/` |
| Highway (libjxl submodule) | <https://github.com/google/highway> | Apache-2.0 (`LICENSE`) or BSD-3-Clause (`LICENSE-BSD3`) | `tools/jpegxl/<rid>/licenses/highway/` |
| Little CMS (lcms2, libjxl submodule) | <https://github.com/mm2/Little-CMS> | MIT | `tools/jpegxl/<rid>/licenses/lcms/` |
| skcms (libjxl submodule) | <https://skia.googlesource.com/skcms> | BSD-3-Clause | `tools/jpegxl/<rid>/licenses/skcms/` |

### avifenc (`tools/avif/<rid>/`)

| Component | Source | Licence | Licence text |
|---|---|---|---|
| libavif, ref `v1.4.2` | <https://github.com/AOMediaCodec/libavif> | BSD-2-Clause; its `LICENSE` file also gives the terms of files from other projects | `tools/avif/<rid>/licenses/libavif/` |
| aom (vcpkg) | <https://aomedia.googlesource.com/aom> | BSD-2-Clause and the Alliance for Open Media Patent License 1.0; its licence file also gives the terms of code from other projects | `tools/avif/<rid>/licenses/aom/` |
| libyuv (vcpkg) | <https://chromium.googlesource.com/libyuv/libyuv> | BSD-3-Clause | `tools/avif/<rid>/licenses/libyuv/` |
| libjpeg-turbo (vcpkg) | <https://github.com/libjpeg-turbo/libjpeg-turbo> | IJG and BSD-3-Clause (Modified BSD) | `tools/avif/<rid>/licenses/libjpeg-turbo/` |
| libpng (vcpkg) | <http://www.libpng.org/pub/png/libpng.html> | PNG Reference Library License version 2 | `tools/avif/<rid>/licenses/libpng/` |
| zlib (vcpkg) | <https://zlib.net> | Zlib | `tools/avif/<rid>/licenses/zlib/` |

This software is based in part on the work of the Independent JPEG Group.

### heif-dec (`tools/heif/<rid>/`)

| Component | Source | Licence | Licence text |
|---|---|---|---|
| libheif, ref `ee83932b6981b31d7431ba63f2f45b31366dfaa5` | <https://github.com/strukturag/libheif> | GNU Lesser General Public License version 3; the sample applications (heif-dec is one) and the Go and C++ wrappers are MIT | `tools/heif/<rid>/licenses/libheif/` |
| libde265, ref `v1.1.1` (with the patches in `build/vcpkg-overlay/libde265/`) | <https://github.com/strukturag/libde265> | GNU Lesser General Public License version 3; the sample applications are MIT | `tools/heif/<rid>/licenses/libde265/` |
| libpng (vcpkg) | <http://www.libpng.org/pub/png/libpng.html> | PNG Reference Library License version 2 | `tools/heif/<rid>/licenses/libpng/` |
| zlib (vcpkg) | <https://zlib.net> | Zlib | `tools/heif/<rid>/licenses/zlib/` |

libheif and libde265 are separate files that may be replaced, and their source
is the release file `mige-<tag>-third-party-sources.tar.gz`.

### dcraw_emu (`tools/libraw/<rid>/`)

| Component | Source | Licence | Licence text |
|---|---|---|---|
| LibRaw, ref `df226ea4178ccd74245f4f13c23adddfa01411c9` | <https://github.com/LibRaw/LibRaw> | GNU Lesser General Public License version 2.1 (LGPL-2.1) or Common Development and Distribution License 1.0 (CDDL-1.0), at your choice; `COPYRIGHT` also names code from other projects in LibRaw | `tools/libraw/<rid>/licenses/libraw/` |

LibRaw is a separate file that may be replaced, and its source is the release
file `mige-<tag>-third-party-sources.tar.gz`.

## .NET runtime and packages

These are beside `mige` in the archive. Their licence texts are in the NuGet
packages linked below.

| Component | Source | Licence | Licence text |
|---|---|---|---|
| .NET runtime (`Microsoft.NETCore.App.Runtime.<rid>`), including MsQuic | <https://github.com/dotnet/runtime> | MIT, except as noted below | `LICENSE.TXT` and `THIRD-PARTY-NOTICES.TXT` of <https://www.nuget.org/packages/Microsoft.NETCore.App.Runtime.win-x64> (and the `linux-x64` and `osx-arm64` packages) |
| SkiaSharp 4.148.0 | <https://github.com/mono/SkiaSharp> | MIT | `LICENSE.txt` of <https://www.nuget.org/packages/SkiaSharp/4.148.0> |
| Skia, in SkiaSharp's native library (`libSkiaSharp`) | <https://github.com/google/skia> | BSD-3-Clause | `THIRD-PARTY-NOTICES.txt` of <https://www.nuget.org/packages/SkiaSharp.NativeAssets.Win32/4.148.0> (and the `Linux` and `macOS` packages) |
| ILGPU and ILGPU.Algorithms 1.5.3 | <https://github.com/m4rs-mt/ILGPU> | University of Illinois/NCSA Open Source License | `LICENSE.txt` and `LICENSE-3RD-PARTY.txt` of <https://www.nuget.org/packages/ILGPU/1.5.3> |
| DngSharp.Dng.Sdk 0.2.3 | <https://github.com/pathomas/dngSharp> | MIT; the components it contains are listed below | `LICENSE` and `THIRD-PARTY-NOTICES.md` of <https://www.nuget.org/packages/DngSharp.Dng.Sdk/0.2.3> |
| DngSharp.Dng.Sdk.Gpu 0.2.3 | <https://github.com/pathomas/dngSharp> | MIT | `LICENSE` of <https://www.nuget.org/packages/DngSharp.Dng.Sdk.Gpu/0.2.3> |

On Windows, Microsoft lists `coreclr.dll` and
`Microsoft.DiaSymReader.Native.amd64.dll` under the
[.NET Library License](https://dotnet.microsoft.com/dotnet_library_license.htm)
rather than MIT (see
<https://github.com/dotnet/core/blob/main/license-information-windows.md>).

### In DngSharp.Dng.Sdk

As listed in its `THIRD-PARTY-NOTICES.md`, which reproduces each licence in
full. The native libraries (`jxl`, `jxl_cms` and, on Windows, the three
`brotli` files) are separate from those of `cjxl`.

| Component | Source | Licence |
|---|---|---|
| Adobe DNG SDK 1.7.1 (the managed assemblies are a C# port of it) | <https://helpx.adobe.com/camera-raw/digital-negative.html> | Adobe DNG SDK License Agreement |
| libjxl v0.11.2 | <https://github.com/libjxl/libjxl> | BSD-3-Clause, plus the libjxl patent grant |
| Brotli | <https://github.com/google/brotli> | MIT |
| Highway 1.2.0 | <https://github.com/google/highway> | Apache-2.0 or BSD-3-Clause |
| skcms | <https://skia.googlesource.com/skcms> | BSD-3-Clause |

### In SkiaSharp's native library

SkiaSharp's `THIRD-PARTY-NOTICES.txt` covers SkiaSharp and HarfBuzzSharp
together and lists these projects, with the licence text of each. The licences
are as that file states them.

| Component | Licence |
|---|---|
| ANGLE | BSD |
| HarfBuzz | "Old MIT" |
| Skia | BSD-3-Clause |
| etc1 | Apache-2.0 |
| gif | MPL 1.1, GPL 2.0 or LGPL 2.1 |
| libpng | libpng license |
| DNG SDK | DNG SDK License Agreement |
| expat | MIT |
| FreeType | one of two licences, described in its `LICENSE.TXT` |
| ICU | ICU License |
| imgui | MIT |
| jsoncpp | Public Domain or MIT |
| libjpeg-turbo | IJG, BSD-3-Clause (Modified BSD) and zlib |
| libwebp | BSD-3-Clause |
| libmicrohttpd | LGPL 2.1 or eCos |
| piex | Apache-2.0 |
| SDL | zlib |
| sfntly | Apache-2.0 |
| SPIR-V Headers | Khronos (MIT-style) |
| SPIR-V Tools | Apache-2.0 |
| zlib | Zlib |

This software is based in part on the work of the Independent JPEG Group.
