# The Linux and macOS packages hold only part of libjxl

Draft issue for dngSharp. Found from the dependency lists of the packaged files and from the workflow; no JPEG XL
compressed DNG was decoded on a system without libjxl.

**Status:** posted as <https://github.com/pathomas/dngSharp/issues/21>. Fixed in 0.2.4.

**Version:** DngSharp.Dng.Sdk 0.2.3

## Problem

`runtimes/win-x64/native` has `jxl.dll`, `jxl_cms.dll` and the three Brotli DLLs. The other two platforms have one file
each, and it needs libraries that are not in the package:

| File | Needs, not in the package | Needs of the system |
|---|---|---|
| `runtimes/linux-x64/native/libjxl.so` | `libjxl_cms.so.0.11`, `libbrotlidec.so.1`, `libbrotlienc.so.1` | glibc 2.43 |
| `runtimes/osx-arm64/native/libjxl.dylib` | `@rpath/libjxl_cms.0.11.dylib`, and Brotli by absolute path: `/usr/local/lib/libbrotlidec.1.dylib`, `libbrotlienc.1.dylib` and `libbrotlicommon.1.dylib` | macOS 26 |

So `libjxl.so` loads only where the system has libjxl 0.11 and Brotli installed. `LibJxl.Resolve` then also finds the
system's `libjxl.so.0.11`, which hides the problem on such a machine. Ubuntu 24.04 packages libjxl 0.7, so neither way
works there, and a JPEG XL compressed DNG cannot be decoded.

## Cause

In `.github/workflows/build-libjxl.yml`:

- "Collect output (Linux)" and "Collect output (macOS)" copy only the main library. The Windows step copies all five.
- `ubuntu-latest` and `macos-latest` set the oldest system the files run on. There is no `MACOSX_DEPLOYMENT_TARGET`.

`tools/verify-nuget-native.sh` lists the expected files, so it passes with one file for these platforms.

## Suggested change

1. Copy `libjxl_cms`, `libbrotlicommon`, `libbrotlidec` and `libbrotlienc` too, each under the name that the others ask
   for (its SONAME, or its install name on macOS), and add them to `verify-nuget-native.sh`.
2. Make each library look in its own folder: configure with `-DCMAKE_BUILD_WITH_INSTALL_RPATH=ON` and
   `'-DCMAKE_INSTALL_RPATH=$ORIGIN'` on Linux (quoted, or bash expands it), `@loader_path` and
   `-DCMAKE_MACOSX_RPATH=ON` on macOS. That is not enough for Brotli on macOS: its CMakeLists.txt sets the install name
   to `<prefix>/lib`, so the *installed* files keep the absolute paths. Copy the libraries from the build tree instead,
   or change the names to `@rpath/...` with `install_name_tool -id` and `-change` and sign again with `codesign`.
3. Build on `ubuntu-24.04` (glibc 2.39) and with `MACOSX_DEPLOYMENT_TARGET=14.0`.
4. Change the cache key too: it depends only on libjxl's files, so the old output would be used again.

Mige builds `cjxl` from the same libjxl version this way, copying from the build tree (`build/ToolBuild.ps1`, `Get-RunPathArguments`). Its Linux files
need glibc 2.38 at most, its macOS files macOS 14, and both load every library from their own folder.

## Tests

- On each runner, `ldd` (or `otool -L`) on the packaged files, in a folder of their own, finds no missing library and
  none outside that folder except the C and C++ runtime.
- Decode a JPEG XL compressed DNG in a container without libjxl, such as `ubuntu:24.04`.
