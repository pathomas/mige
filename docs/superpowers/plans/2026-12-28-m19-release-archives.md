# M19 Release archives Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Pushing a tag `v*.*.*` produces a GitHub Release with one self-contained mige archive per platform (win-x64, linux-x64, osx-arm64), each carrying the five codec tools.

**Architecture:** `.github/workflows/publish.yml` mirrors dngSharp's `publish.yml` job for job (version step, three-RID matrix, publish, archive, smoke run, softprops release). A reusable `.github/workflows/build-tools.yml`, the counterpart of dngSharp's `build-libjxl.yml`, runs the existing `build\Get-*.ps1` scripts on each runner and hands one artifact per RID to `publish.yml`, which unpacks it into `tools/<codec>/<rid>/` of the publish folder. Two PowerShell scripts check the result: `Test-Tools.ps1` (each tool loads from its own folder) and `Test-Release.ps1` (the published mige converts through them).

**Tech stack:** .NET 10, GitHub Actions (`checkout@v4`, `setup-dotnet@v4`, `cache@v4`, `upload-artifact@v4`, `download-artifact@v4`, `softprops/action-gh-release@v2`), PowerShell 7, vcpkg, CMake, autotools, xUnit.

**Spec:** `reports/Mige installers Windows Linux macOS.md`, sections "The release process mirrors dngSharp's" and "Decision: the codec tools are bundled" (phase 1 of its table). The model is `H:\git\dngSharp\.github\workflows\publish.yml` and `build-libjxl.yml` at commit `81da298`: read them, never change them.

**Out of scope:** winget, Scoop, Homebrew, `dotnet tool`/NuGet, `.deb`/`.rpm`, code signing, notarization, attestation, installers, other architectures, calling `build-tools.yml` from `build.yml`.

## What was checked

- **Locators already find bundled tools.** Each walks up from `AppContext.BaseDirectory`, starting at that folder, looking for `tools/<codec>/<rid>/<exe>`. A publish folder with a `tools` folder beside `mige` works without a code change. But `PATH` is searched first.
- **The scripts have Linux and macOS branches** that have never run. Read from them, these will not work as they are:
  - `Get-Avif.ps1` and `Get-Heif.ps1` take the triplets `x64-linux` and `x64-osx`. Both are static, and `x64-osx` is Intel. They copy libraries only from `<triplet>\bin`, which exists on Windows only.
  - No script sets a run path, so on Linux and macOS a tool would not find the libraries copied beside it. LibRaw's libtool build puts the build folder into the binary.
  - Both vcpkg scripts install into one tree, `build\vendor\vcpkg-installed`, and copy every library in it. That is how `libde265.dll` got into `tools\avif\win-x64`.
  - A system `vcpkg` on `PATH` wins over the vendored one. The runners have one, at whatever version the image carries.
- **Three refs move.** `Get-Heif.ps1` (`master`), `Get-Jpegli.ps1` (`main`), `Get-LibRaw.ps1` (`master`), and vcpkg (`master`). The checkouts under `build\vendor` that built the tools on this machine are at the commits in Task 3; `git clone --branch` does not take a commit.
- **`upload-artifact` drops the executable bit** and symlinks. Tools travel as a tar file inside the artifact.
- **mige has no version.** No tag, no `Version` property, no `--version` option.
- **Not checked:** whether SkiaSharp 4.148.0 and ILGPU start on `osx-arm64`, archive sizes, and whether the `ubuntu-22.04` runner label still exists. Task 8's first run answers all three.

## Decisions

1. **Three RIDs:** `win-x64`, `linux-x64`, `osx-arm64`, the ones `DngSharp.Dng.Sdk` carries libjxl for.
2. **Self-contained folder publish**, not single-file, not trimmed, not AOT (ILGPU).
3. **Archive names:** `mige-<tag>-<rid>.zip` for Windows, `.tar.gz` for the others. The files sit at the archive root, as in dngSharp.
4. **A bundled tool wins over `PATH`.** New lookup order: explicit path, `MIGE_<TOOL>_PATH`, `tools/<codec>/<rid>/` beside the application, `PATH`, the repo-local folder. A release then runs the tool versions it was tested with. This changes the order documented in `.github/copilot-instructions.md`.
5. **Pins live in one file,** `build/tool-versions.psd1`. The scripts' `-Ref` defaults, the cache key and the source archives read it.
6. **Tools stay separate shared libraries on every RID** (dynamic vcpkg triplets), so the LGPL libraries (`libheif`, `libde265`, `libraw`) are replaceable files.
7. **LGPL sources:** one extra release file, `mige-<tag>-third-party-sources.tar.gz`, with the source of libheif, libde265 (and the two patches of the overlay port) and LibRaw at the pinned refs.
8. **Licence texts** are copied from each pinned source tree into `tools/<codec>/<rid>/licenses/` by the build scripts. `THIRD-PARTY-NOTICES.md` at the repo root lists the components and points there.
9. **Checksums:** the release job adds `SHA256SUMS`. dngSharp has none; this is the one addition.
10. **Linux tools are built on `ubuntu-22.04`** (glibc 2.35), so the archive runs on older systems than the runner's newest image. If the label is gone, use `ubuntu-24.04` and write glibc 2.39 in the README.
11. **No NuGet and no nuget.org job.** mige publishes no package; those dngSharp jobs have no counterpart.

12. **The Visual C++ runtime ships in the Windows archive** (user, 2026-12-28): `build/Add-VcRuntime.ps1` copies the DLLs each folder needs, `Test-Release.ps1` checks them.
13. **v0.1.0 ships with the JPEG XL limit** on Linux and macOS stated in the README (user, 2026-12-28); the fix is a TODO item.

## Global constraints

- `H:\git\dngSharp` is read only: never write there, never run `git checkout` there.
- No third-party C or C++ source and no built tool enters the repo. `tools/<codec>/` and `build/vendor/` stay git-ignored.
- `Get-Heif.ps1` never builds or links x265; `WITH_X265=OFF` stays.
- Temporary files go under `D:\tmp\m19-release\`, and are deleted at the end.
- `dotnet build Mige.slnx` gives 0 warnings and `dotnet test Mige.slnx` passes after every task that touches C#.
- Work on a branch `m19-release` cut from `main`. One commit per task, ending with the attribution line in force. **Never push.** Task 8 needs the workflows on `main` at GitHub: stop there and ask the user.
- The PC is unstable under load: build one native tool at a time, with nothing else running.
- Existing Windows behaviour of the five scripts must not change, except where a task says so.

## Review focus

1. A tool that starts on the build machine but not from an unpacked archive (run path, missing library). Task 4's `Test-Tools.ps1` runs each tool from another folder with a bare environment.
2. A system tool on `PATH` used in place of the bundled one. Task 2's locator tests.
3. An archive that lost the executable bit. Task 6's `Test-Release.ps1` runs from the unpacked archive, not from the publish folder.
4. A manual run that publishes as a real release, or a tag with `-` that becomes "Latest". Task 7 copies dngSharp's `draft` and `prerelease` expressions; Task 8 checks the draft.
5. A release whose LGPL source does not match the binaries. Task 5's source script and the tools' `VERSION.txt` both read `tool-versions.psd1`; Task 4's test compares them.

---

### Task 1: Version and build properties

**Files:**
- Modify: `Directory.Build.props`, `src/Mige.Cli/Program.cs`
- Test: `tests/Mige.Tests/Cli/ProgramRunTests.cs`

**Interfaces:**
- Produces: `mige --version` prints one line, `mige <version>`, and exits 0. `-p:Version=<semver>` at publish sets it.

- [ ] **Step 1: Write the failing test** in `ProgramRunTests`: `Version_PrintsNameAndVersion`. `Program.RunAsync(["--version"])` returns 0 and standard output is exactly `mige ` followed by the `AssemblyInformationalVersionAttribute` of the `Program` assembly, cut at the first `+`, and a line end. Nothing on standard error.
- [ ] **Step 2: Run it** (`dotnet test tests\Mige.Tests --filter "FullyQualifiedName~Version_PrintsNameAndVersion"`). Expected: fails, usage is printed.
- [ ] **Step 3: Implement.** `--version` as the only argument, handled before any other parsing; add it to `PrintUsage`.
- [ ] **Step 4: Add to `Directory.Build.props`**, as dngSharp's has them: `Deterministic` true, `ContinuousIntegrationBuild` true when `GITHUB_ACTIONS` is `true`, `VersionPrefix` `0.0.0`, `VersionSuffix` `dev`. No package metadata and no Source Link.
- [ ] **Step 5: Run** `dotnet build Mige.slnx` and `dotnet test Mige.slnx`. Expected: 0 warnings, all pass; `dotnet run --project src\Mige.Cli -- --version` prints `mige 0.0.0-dev`.
- [ ] **Step 6: Commit.**

### Task 2: A bundled tool wins over PATH

**Files:**
- Modify: `AvifEncLocator.cs`, `HeifDecLocator.cs`, `CjxlLocator.cs`, `CjpegliLocator.cs`, `DcrawEmuLocator.cs` (each in its `src/Mige.Codecs.*` project); those projects' `.csproj` if `InternalsVisibleTo` for `Mige.Tests` is missing
- Test: create `tests/Mige.Tests/Codecs/ToolLocatorTests.cs`

**Interfaces:**
- Produces: in each locator, `internal static string Resolve(string baseDirectory, string? pathVariable)`. The public `Resolve()` calls it with `AppContext.BaseDirectory` and the `PATH` variable. Order inside: explicit path, environment variable, `<baseDirectory>/tools/<codec>/<rid>/<exe>` (that folder only), `pathVariable`, then the existing walk upwards.

- [ ] **Step 1: Write the failing tests**, one theory over the five locators (codec folder names `avif`, `heif`, `jpegxl`, `jpegli`, `libraw`; tool names `avifenc`, `heif-dec`, `cjxl`, `cjpegli`, `dcraw_emu`, with `.exe` on Windows). Each case makes two temporary folders with an empty file of the tool's name:
  - `Bundled_WinsOverPath`: one file at `<base>/tools/<codec>/<rid>/`, one in a folder given as `pathVariable`. The result is the bundled file.
  - `Path_UsedWithoutBundled`: only the second file. The result is that file.
  - `EnvironmentVariable_WinsOverBundled` is not written: the variable is process-wide and the existing behaviour is unchanged.
- [ ] **Step 2: Run them.** Expected: do not compile.
- [ ] **Step 3: Implement** the overload in the five locators. No shared helper: the locators are deliberate copies of one pattern.
- [ ] **Step 4: Update the lookup order** in each locator's XML comments and exception message, and in `.github/copilot-instructions.md` ("`<Tool>Locator`" paragraph).
- [ ] **Step 5: Run** `dotnet build Mige.slnx` and `dotnet test Mige.slnx`. Expected: 0 warnings, all pass.
- [ ] **Step 6: Commit.**

### Task 3: Pin every source

**Files:**
- Create: `build/tool-versions.psd1`, `build/ToolBuild.ps1`
- Modify: the five `build/Get-*.ps1`

**Interfaces:**
- Produces: `build/tool-versions.psd1`, a hashtable with exactly these entries (`Url`, `Ref`):

  | Key | Url | Ref |
  |---|---|---|
  | `Jpegli` | `https://github.com/google/jpegli.git` | `031a0077f5799a6041004267fc12b956c1f52a20` |
  | `LibAvif` | `https://github.com/AOMediaCodec/libavif.git` | `v1.4.2` |
  | `LibHeif` | `https://github.com/strukturag/libheif.git` | `ee83932b6981b31d7431ba63f2f45b31366dfaa5` |
  | `LibJxl` | `https://github.com/libjxl/libjxl.git` | `v0.11.2` |
  | `LibRaw` | `https://github.com/LibRaw/LibRaw.git` | `df226ea4178ccd74245f4f13c23adddfa01411c9` |
  | `Vcpkg` | `https://github.com/microsoft/vcpkg.git` | `04a9d8e5212d01ee1dd9478eadd9caade4f8b0d4` |
  | `LibDe265` | `https://github.com/strukturag/libde265.git` | `v1.1.1` (the overlay port's version) |

- Produces: `build/ToolBuild.ps1`, dot-sourced by the five scripts, with
  - `Get-MigeRid` → string (the existing `Get-Rid` body),
  - `Get-ToolVersion -Name <key>` → the entry,
  - `Sync-Checkout -Url <string> -Ref <string> -Directory <string>`: makes or updates a checkout at a tag **or a commit** (`git init`, `git fetch --depth 1 <url> <ref>`, `git checkout -q FETCH_HEAD`), throws when git fails,
  - `Get-PinnedVcpkg -RepoRoot <string> -Force:<bool>` → an object with `Exe` and `Toolchain`: always the checkout `build\vendor\vcpkg` at the pinned ref, bootstrapped when its executable is missing. A `vcpkg` on `PATH` is no longer used.

- [ ] **Step 1: Write the two files.**
- [ ] **Step 2: Change the five scripts** to dot-source `ToolBuild.ps1`, take `-Ref` with the pinned value as default, and use `Sync-Checkout` and `Get-PinnedVcpkg` in place of their own clone and vcpkg blocks. Nothing else changes in this task.
- [ ] **Step 3: Check on Windows without building.** Each script parses (`pwsh -NoProfile -Command "$null = [scriptblock]::Create((Get-Content -Raw build\Get-Avif.ps1))"`, for all five and `ToolBuild.ps1`), and each still no-ops: `build\Get-Avif.ps1` prints `avifenc already present ...` and exits 0, likewise the other four.
- [ ] **Step 4: Check `Sync-Checkout` against a commit:** into `D:\tmp\m19-release\libraw-pin`, with the `LibRaw` entry. Expected: `git -C <dir> rev-parse HEAD` prints `df226ea4178ccd74245f4f13c23adddfa01411c9`. Delete the folder.
- [ ] **Step 5: Commit.**

### Task 4: Tools that run from their own folder, on three systems

**Files:**
- Create: `build/Test-Tools.ps1`
- Modify: the five `build/Get-*.ps1`, `build/ToolBuild.ps1`

**Interfaces:**
- Consumes: Task 3's functions.
- Produces: every `tools/<codec>/<rid>/` holds the tool, the shared libraries it loads and nothing else's, a `licenses/` folder and a `VERSION.txt` with one line per source built into it, `<key> <url> <ref>`.
- Produces: `build/Test-Tools.ps1 -ToolsRoot <folder holding avif, heif, ...> [-Rid <rid>]`, exit code 0 when all checks pass, otherwise 1 with one line per failure. Used by Task 6 and Task 7.

- [ ] **Step 1: Write `Test-Tools.ps1` first.** For each of the five tools it checks:
  1. The executable exists, and outside Windows has the executable bit.
  2. `licenses/` has at least one file, and `VERSION.txt` lines match `build/tool-versions.psd1` for their keys.
  3. Started with no arguments from a new empty folder, with `PATH` cut to the system folders and `LD_LIBRARY_PATH`, `DYLD_LIBRARY_PATH` and `DYLD_FALLBACK_LIBRARY_PATH` removed, it prints something, the output contains none of `error while loading shared libraries`, `Library not loaded`, `dyld[`, and on Windows the exit code is not `-1073741515`.
  4. Linux: `ldd` of the executable and of each library beside it has no `not found` line and no path containing `build/vendor`. macOS: the same with `otool -L`, and also no `/opt/homebrew` or `/usr/local`.
  5. `avif` holds no file whose name contains `de265`; `heif` holds none containing `x265`, `aom` or `kvazaar`.
- [ ] **Step 2: Run it on the existing Windows tools:** `build\Test-Tools.ps1 -ToolsRoot tools`. Expected: fails on check 2 for all five and on check 5 for `avif`; checks 1 and 3 pass.
- [ ] **Step 3: Fix the scripts for all systems.**
  - vcpkg triplet by system and architecture: `x64-windows`, `x64-linux-dynamic`, `arm64-osx-dynamic` (and `x64-osx-dynamic` on Intel).
  - One install root per codec: `build\vendor\vcpkg-installed\avif` and `...\heif`. Copy libraries from `<triplet>\bin` on Windows and `<triplet>/lib` elsewhere, following symlinks, files only.
  - CMake builds (avif, heif, jpegxl) outside Windows get `-DCMAKE_BUILD_WITH_INSTALL_RPATH=ON` and `-DCMAKE_INSTALL_RPATH=$ORIGIN` (Linux) or `@loader_path` (macOS).
  - LibRaw outside Windows: after the copy, set the run path with `patchelf --set-rpath '$ORIGIN'` (Linux) or `install_name_tool` (`-add_rpath @loader_path` on the tool, `-change` of the library's absolute install name to `@rpath/<name>`, `-id @rpath/<name>` on the library) followed by `codesign --force -s -` on both files (macOS). Add `patchelf` to the tools the Linux branch requires.
  - Every script ends by writing `VERSION.txt` and copying the upstream licence files from the checkouts (and, for vcpkg libraries, each `share/<port>/copyright`) into `licenses/`, one sub-folder per source. A new `ToolBuild.ps1` function does both: `Write-ToolManifest -InstallDir <string> -Sources <hashtable of key → checkout or copyright path>`.
- [ ] **Step 4: Rebuild on Windows, one script at a time,** with `-Force`, in the order jpegli, libraw, jpegxl, heif, avif. After each: `build\Test-Tools.ps1 -ToolsRoot tools` reports no failure for that codec.
- [ ] **Step 5: Run the tests that use the tools:** `dotnet test Mige.slnx`. Expected: all pass, as before the rebuild.
- [ ] **Step 6: Build on Linux in WSL Ubuntu,** one script at a time, from a clone of the branch inside the WSL file system (not on `/mnt/h`), after `sudo apt-get install -y cmake ninja-build nasm autoconf automake libtool pkg-config patchelf` and PowerShell 7. Then `pwsh build/Test-Tools.ps1 -ToolsRoot tools`. Expected: exit code 0. Fix the scripts until it is; every fix is in the scripts, none by hand in `tools/`.
- [ ] **Step 7: Commit.** macOS is first run in Task 8.

### Task 5: Notices and LGPL sources

**Files:**
- Create: `THIRD-PARTY-NOTICES.md`, `build/Get-ToolSources.ps1`
- Modify: `src/Mige.Cli/Mige.Cli.csproj`

**Interfaces:**
- Produces: `build/Get-ToolSources.ps1 -OutFile <path.tar.gz>`: downloads `<repo>/archive/<ref>.tar.gz` for `LibHeif`, `LibDe265` and `LibRaw` from `tool-versions.psd1`, adds `build/vcpkg-overlay/libde265/` and a `README.txt` naming each ref, and writes one tar.gz.
- Produces: `LICENSE` and `THIRD-PARTY-NOTICES.md` in every publish folder.

- [ ] **Step 1: Write `THIRD-PARTY-NOTICES.md`.** One entry per component with name, project URL, licence identifier and where its text is: the bundled tools (jpegli; libjxl with brotli, highway, lcms2, skcms; libavif with aom, libyuv, libjpeg-turbo, libpng, zlib; libheif with libde265, libpng, zlib; LibRaw) pointing at `tools/<codec>/<rid>/licenses/`, and the managed and native packages in the publish folder (.NET runtime, SkiaSharp and Skia, ILGPU, DngSharp.Dng.Sdk with what its own notices list). Required wording: the AOM patent licence is named for aom, the IJG sentence "This software is based in part on the work of the Independent JPEG Group" for libjpeg-turbo, and for the three LGPL libraries a sentence that they are separate files that may be replaced and that their source is the release file `mige-<tag>-third-party-sources.tar.gz`. Take each licence identifier from the checkout's own licence file, not from memory; where a file is unclear, quote its first line.
- [ ] **Step 2: Add both files to the publish output** in `Mige.Cli.csproj` (`Content` items linked from the repo root, `CopyToPublishDirectory`, not copied to the build output).
- [ ] **Step 3: Write `Get-ToolSources.ps1` and run it:** `build\Get-ToolSources.ps1 -OutFile D:\tmp\m19-release\sources.tar.gz`. Expected: the archive lists three source archives, the overlay folder and `README.txt`. Delete it.
- [ ] **Step 4: Run** `dotnet publish src\Mige.Cli -c Release -r win-x64 --self-contained -o D:\tmp\m19-release\publish`. Expected: `LICENSE` and `THIRD-PARTY-NOTICES.md` are beside `mige.exe`; `dotnet build Mige.slnx` still gives 0 warnings.
- [ ] **Step 5: Commit.**

### Task 6: The release smoke test

**Files:**
- Create: `build/Test-Release.ps1`, `build/smoke/linear-raw.dng`
- Test: `tests/Mige.Tests/Cli/SmokeFixtureTests.cs`

**Interfaces:**
- Consumes: `Test-Tools.ps1` (Task 4), `mige --version` (Task 1).
- Produces: `build/Test-Release.ps1 -AppDir <unpacked archive> -ExpectedVersion <semver>`, exit code 0 or 1 with one line per failure.

- [ ] **Step 1: Write the fixture test** `SmokeFixture_IsTheSyntheticDng`: the bytes of `build/smoke/linear-raw.dng` (found by walking up from the test assembly) equal `SyntheticDng.LinearRaw(16, 16, samples)` with `samples[i] = (ushort)(i * 85)`. Run it: fails, no file.
- [ ] **Step 2: Create the fixture** from that call (a throwaway test or script; do not keep the generator), run the test again: passes. The file is mige's own data, about 2 KB.
- [ ] **Step 3: Write `Test-Release.ps1`.** With `PATH` cut to the system folders and no `MIGE_*` variable set, it checks:
  1. `LICENSE` and `THIRD-PARTY-NOTICES.md` exist in `AppDir`.
  2. `Test-Tools.ps1 -ToolsRoot <AppDir>/tools` exits 0.
  3. `mige --version` prints `mige <ExpectedVersion>`.
  4. `mige build/smoke/linear-raw.dng <out>` exits 0 and writes a file with the right first bytes, for: `out.png` (`89 50 4E 47`), `out.jpg --format jpegli` (`FF D8`), `out.avif` (bytes 4 to 11 are `ftypavif`), `out.jxl` (`FF 0A`, or `00 00 00 0C 4A 58 4C 20`).
  Outputs go to a new temporary folder, removed at the end. `dcraw_emu` and `heif-dec` are covered by check 2 only: no RAW or HEIC input can be made here.
- [ ] **Step 4: Run it on Windows:** copy `tools\avif`, `heif`, `jpegli`, `jpegxl`, `libraw` into `D:\tmp\m19-release\publish\tools\` (Task 5's publish folder), then `build\Test-Release.ps1 -AppDir D:\tmp\m19-release\publish -ExpectedVersion 0.0.0-dev`. Expected: exit code 0. Then rename `tools\jpegli` there and run again. Expected: exit code 1, naming jpegli. Delete `D:\tmp\m19-release`.
- [ ] **Step 5: Run** `dotnet test Mige.slnx`, then **commit.**

### Task 7: The two workflows

**Files:**
- Create: `.github/workflows/build-tools.yml`, `.github/workflows/publish.yml`

**Interfaces:**
- Consumes: Tasks 3 to 6.
- Produces: artifacts `tools-<rid>` (one file `tools-<rid>.tar`), `tool-sources` (one tar.gz), `mige-<rid>` (one archive).

- [ ] **Step 1: Write `build-tools.yml`,** shaped like `build-libjxl.yml`: `on: workflow_call` with the boolean input `include_macos` (default true), `permissions: contents: read`, the same three `DOTNET_*` variables, a `set-matrix` job, and a `build-tools` job with `fail-fast: false` over `windows-latest`/`win-x64`, `ubuntu-22.04`/`linux-x64`, `macos-latest`/`osx-arm64`. Its steps:
  1. `actions/checkout@v4`.
  2. `actions/cache@v4` on `tools/avif`, `tools/heif`, `tools/jpegli`, `tools/jpegxl`, `tools/libraw`, key `tools-${{ matrix.rid }}-${{ hashFiles('build/Get-*.ps1', 'build/ToolBuild.ps1', 'build/tool-versions.psd1', 'build/vcpkg-overlay/**') }}`.
  3. On a cache miss, the build tools: Linux `sudo apt-get install -y ninja-build nasm autoconf automake libtool pkg-config patchelf`; macOS `brew install ninja nasm autoconf automake libtool pkg-config`, with `MACOSX_DEPLOYMENT_TARGET: "14.0"` for the job.
  4. On a cache miss, the five scripts, one step each, `shell: pwsh`.
  5. Always: `pwsh build/Test-Tools.ps1 -ToolsRoot tools`.
  6. `tar -cf tools-${{ matrix.rid }}.tar -C tools avif heif jpegli jpegxl libraw` (`shell: bash`), then `upload-artifact@v4` as `tools-${{ matrix.rid }}`, `if-no-files-found: error`.

  A second job `tool-sources` on `ubuntu-latest` runs `build/Get-ToolSources.ps1 -OutFile third-party-sources.tar.gz` and uploads it as `tool-sources`.
- [ ] **Step 2: Write `publish.yml`,** copied from dngSharp's and reduced: the same `on:` block (tag `v*.*.*`, `workflow_dispatch` with `version`, default `dev`), `permissions: contents: write` only, the same `env`. Jobs:
  - `build-tools`: `uses: ./.github/workflows/build-tools.yml`.
  - `publish` (`needs: build-tools`, the same matrix with `exe: mige.exe` or `mige`, Linux on `ubuntu-22.04`): checkout, setup .NET 10, the **"Determine version" step copied unchanged**, then
    `dotnet publish src/Mige.Cli/Mige.Cli.csproj -c Release -r <rid> --self-contained -p:Version=<semver> -o publish`;
    download `tools-<rid>` and `tar -xf` it into `publish/tools`; package `publish` as `dist/mige-<version>-<rid>.zip` (7z) or `.tar.gz`, as dngSharp's "Package archive" step does; unpack that archive into a new folder and run `pwsh build/Test-Release.ps1 -AppDir <folder> -ExpectedVersion <semver>`; print the archive's size; upload as `mige-<rid>`.
  - `release` (`needs: [publish]`, `ubuntu-latest`): download `mige-*` with `merge-multiple: true` into `dist`, download `tool-sources` and rename it to `dist/mige-<version>-third-party-sources.tar.gz` (the version step again), write `dist/SHA256SUMS` with `sha256sum` over the other files, then `softprops/action-gh-release@v2` with dngSharp's `tag_name`, `name`, `draft`, `prerelease`, `generate_release_notes`, `files: dist/*` and `fail_on_unmatched_files` **copied unchanged**.
- [ ] **Step 3: Check the syntax** of both files (`actionlint` if installed, otherwise load each with a YAML parser) and compare `publish.yml` side by side with dngSharp's: every step that exists in both has the same name.
- [ ] **Step 4: Commit.**

### Task 8: First run, documentation, first tag

**Files:**
- Modify: `README.md`, `.github/copilot-instructions.md`, `TODO.md`; whatever the runs show to be wrong

- [ ] **Step 1: Write the documentation.** README: a section "Install" before the build section (download the archive for the platform, unpack, run `mige`; requirements Windows x64, Linux x64 with glibc 2.39 or later (built on `ubuntu-24.04`, because GitHub retires the 22.04 runner on 2027-04-17), macOS 14 or later on Apple silicon; on macOS a downloaded archive is quarantined, removed with `xattr -dr com.apple.quarantine <folder>`; the bundled tools and where their licences are; the new lookup order). Also correct what Tasks 2 and 3 left stale in the README: the five places that give the old lookup order (`PATH` before `tools\<codec>\<rid>\`), the two that say a system `vcpkg` on `PATH` is used, and in the locators' class summaries the statement that mige never bundles the tools. In `copilot-instructions.md`, a build script now no-ops only when both the tool and its `VERSION.txt` are there. Before the tag, the user decides how the Visual C++ runtime gets to the Windows tools: a runner has it, so the workflow cannot show that it is missing. `copilot-instructions.md`: a short "Release" section (tag `v*.*.*`, the two workflows, the pin file, "bump a tool by changing `tool-versions.psd1`"). `TODO.md`: phases 2 to 6 of the report as open items. Commit.
- [ ] **Step 2: Stop and ask the user** to merge `m19-release` into `main` and push, after the tests have run in WSL Ubuntu (`dotnet test Mige.slnx`), as before every push.
- [ ] **Step 3: Start a manual run** of `publish` (`gh workflow run publish.yml`), version `dev`. Expected at the end: three `publish` jobs green and a **draft** release `Manual build <n>` with five files: three archives, the sources and `SHA256SUMS`.
- [ ] **Step 4: Fix what fails, one commit per cause,** each pushed only with the user's go-ahead. macOS is new ground: expect failures in `Test-Tools.ps1` checks 3 and 4. A tool that cannot be made to work on one RID is reported to the user, not skipped.
- [ ] **Step 5: Check the draft's archives by hand** on Windows and in WSL: download, unpack, `build/Test-Release.ps1 -AppDir <folder> -ExpectedVersion 0.0.0-dev` exits 0. Write the three archive sizes into the README. Tell the user that the draft release can be deleted.
- [ ] **Step 6: Ask the user to tag** `v0.1.0` on `main` and push the tag. Expected: a published release `v0.1.0`, marked latest, with the five files. The tag is the user's to push.
