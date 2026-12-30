# Open issues and the order to do them (2026-12-29)

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement M20 task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking. M21 and later get a plan of their own when they are next, as in the [roadmap](2026-12-21-roadmap.md).

**Goal:** Every open issue and leftover finding has a place: a milestone, a thing it waits for, or a reason not to do it. M20 is ready to carry out.

**Spec:** the 29 open GitHub issues (#1 to #11, #22 to #39), `TODO.md`, and the findings deferred in the M19 reviews, each checked against `main` at `d55b913`.

## Summary

| Order | Milestone | Issues | Needs from the user |
|---|---|---|---|
| – | **M20 Release polish**: done (`4b1db20`, draft run 52487517493) | leftovers of M19 (R1 to R8) | – |
| – | Tag `v0.1.0`: pushed 2026-12-29 at the user's word, with M21 and M24 in it | #38, #39 | nothing |
| – | [**M21 16-bit input**](2026-12-29-m21-16-bit-input.md): done | #22, #23 | – |
| – | [**M22 Colour space**](2026-12-29-m22-colour-space.md): done ([design](../specs/2026-12-29-colour-space-design.md)) | #3, #4, #24, N1 | – |
| – | [**M23 Tone refit**](2026-12-29-m23-tone-refit.md): done | #1, #2, #5 | – |
| – | [**M24 Export all images of a HEIC**](2026-12-29-m24-all-images.md): done | #30 | – |
| – | **M26 Camera RAW curve**: done; `dcraw_emu` is asked for the curve of sRGB, mid grey was 104, not 118 | – | – |
| – | [**M27 Ordinary TIFF input**](2026-12-29-m27-tiff-input.md): done | – | – |
| 6 | **M25 Distribution channels** | D1 to D4 | the user: GitHub Releases only for now (2026-12-29) |
| – | Waiting on the user or on dngSharp | #6 to #11, #25 to #27, #29, J1 | see "Waiting" |

M20 comes first because the first public release is the best time to shrink the
Linux download and to leave the deprecated actions. M21 is cheap and every part
of it is already possible. M22 is the most valuable feature, but it touches the
core types, and M21's 16-bit reader is the place where M22 reads profiles. M23
needs hours of full load on a PC that has crashed under load, so it is not in the way
of anything else.

## The issues

### Done, only the issue is open

| Issue | State |
|---|---|
| #31 to #37 | Done in M19 (`2af3b54`). Close them (with the user's OK). |
| #38, #39 | Everything but the `v0.1.0` tag. Close them after the tag. |

### To do

| Issue | What | Checked against the code | Milestone |
|---|---|---|---|
| #22 | 16-bit camera RAW through LibRaw | Done: `dcraw_emu -6`. | M21 |
| #23 | 16-bit PNG input, HEIC over 8 bits | Done. Its open question is answered: `heif-dec` writes a 16-bit PNG for a file over 8 bits (`heifio/encoder_png.cc`), so one 16-bit PNG reader serves both. | M21 |
| #3 | Colour space on `DecodedImage`, tagged AVIF and JXL | Done, but for PQ and HLG output, which the user left out: `DecodedImage.ColorSpace`, and a tag in every format. | M22 |
| #4 (bug) | HDR profiles render linear light, written as sRGB | Done: rendered as SDR with a roll-off above white. Synthetic files only. | M22 |
| #24 | `--color-space` option | Done. | M22 |
| N1 (bug) | **Embedded colour profiles were dropped without a note**, so a Display P3 HEIC (the usual iPhone photo) or an Adobe RGB JPEG came out too dull. | Done: such inputs become sRGB, or the space of `--color-space`. A profile that cannot be used is noted. | M22 |
| #1 | Refit `Tone.ContrastStrength` | Done: alone its optimum is flat; 0.642 -> 0.36068 in the joint fit. | M23 |
| #2 | Refit local Highlights/Shadows on more files | Done: 116 files, share 0.652 -> 0.73954, tone files 5.3401 -> 5.3043; radius 299 kept. | M23 |
| #5 (bug) | Halo of the local step near bright edges | Done: `Local.ToneEdgeWeight` 1; with the refit, on the synthetic edge at the defaults, 10.0 -> 2.8 codes, 29 -> 14 px. Less in images with many strong edges. | M23 |
| #30 | HEIC with several images | Done: the main image in M17, `--all-images` in M24. | M24 |

### Leftovers of M19 (no issue yet)

| Id | What | Size |
|---|---|---|
| R1 | On Linux most libraries are stored under several names: 36 files are copies of another one in the same folder. About 58 of the 88 MB of libraries are copies. macOS has the same names; not measured. | M20 |
| R2 | The GitHub actions target Node.js 20, which GitHub has deprecated. | M20 |
| R3 | Outside Windows a tool build fails late and unclearly when the repo path has a space. | M20 |
| R4 | `-p:Fetch<Codec>=true` calls `powershell`, which Linux and macOS do not have. | M20 |
| R5 | `Add-VcRuntime.ps1` does not look in the OpenMP folder and fails with a bare "Cannot find path". | M20 |
| R6 | No test that `PATH` wins over the folder found by walking up. | M20 |
| R7 | The refs and versions in `THIRD-PARTY-NOTICES.md` are copied by hand, with no test. | M20 |
| R8 | Stale text: "all 14" samples in the README (two places; it is 31), "vcpkg fetch" for jpegli in the instructions; the sources archive does not say where the build scripts are. | M20 |

Looked at and left as it is: `mige --gpu off --version` prints the version
(harmless); `turbojpeg.dll` unused in the avif folder; the tools
cache key without the compiler version (tools and archive are built minutes apart
on the same runner label); `@rpath` accepted by `Test-Tools.ps1` on macOS (the
start of each tool covers a missing library); `inputs.version` in the shell step,
as in dngSharp.

### Waiting

| Issue | Waits for |
|---|---|
| #6, #7, #8 | Single-slider Camera Raw exports from the user (list in the roadmap). They unblock the fits of every M7, M8 and M9 slider: **the biggest gain in fidelity that is not in reach today.** |
| J1 (new) | JPEG XL compressed DNGs in the Linux and macOS archives: a corrected `DngSharp.Dng.Sdk` package (pathomas/dngSharp#21). |
| #9, #11 | A dngSharp API to prepare a file on the GPU; HDR profiles in its GPU backend. |
| #26, #27 | The user's OK to post the offers to dngSharp. The measurements exist (`docs/image-transform-audit-2026-12.md`). |
| #10 | A PC that is stable under load: the last try ended in a bugcheck. |
| #25 | A decision: route raws through Adobe DNG Converter where installed, or apply only gains and post steps to LibRaw's output. |
| #28, #29 | Nothing to build. Checks for every dngSharp bump; keep them open, or move them to the instructions. |

### Distribution (from `TODO.md`, section 6; no issues yet)

D1 package managers (Scoop, Homebrew tap, winget, `dotnet tool`), D2 `.deb`,
`.rpm` and AUR, D3 signing, D4 installers and repositories. All need a published
release first.

## Later milestones in short

**M21 16-bit input.** Done, as planned here: (a) `LibRawImageDecoder`: pass `-6` when
`DecodeContext.BitDepth` is 16; `ReadPpm` takes maxval 65535, big-endian. Check
first that `-6` changes only the depth: the 16-bit image reduced to 8 bits must be within
1 code of today's. (b) `SkiaImageReader`: a 16-bit path for PNG files of 16 bits,
used by `CommonImageDecoder` and `HeifImageDecoder`; everything else stays 8-bit
with today's note. 8-bit output stays byte-identical. Needs a HEIC of 10 bits: the
tests make their own files, so its source has to be settled in the plan.

**M22 Colour space.** Done: tagged inputs become sRGB, `--color-space` chooses
another space and the output is tagged with it, and a DNG with an HDR profile is
rendered as SDR. No PQ or HLG output (the user's decision), until there is an HDR
export from Camera Raw to compare with. HDR profiles on the GPU stay open (#11).

**M23 Tone refit.** Done: a base with a smaller halo, and seven tone coefficients
refitted together on 116 files; all 243 files go 4.5744 -> 4.5497.

**M24 Export all images of a HEIC.** Done: `--all-images`, `photo-1.jpg`,
`photo-2.jpg`, also in batch mode, where existing files are kept.

**M25 Distribution channels.** The user decided on 2026-12-29: only the release on
GitHub for now. The rest waits. D1 first.

---

# M20 Release polish

**Architecture:** changes to the build scripts, the workflows and tests. No C# product code changes. The archive's layout stays the same, except for fewer files in the Linux and macOS tool folders.

**Tech stack:** PowerShell 7 (and 5.1 for the `Get-*.ps1` scripts), GitHub Actions, MSBuild, xUnit.

## Global constraints

- `H:\git\dngSharp` is read only.
- No third-party C or C++ source and no built tool enters the repo. `WITH_X265=OFF` stays.
- The `Get-*.ps1` scripts and `ToolBuild.ps1` work in Windows PowerShell 5.1.
- Temporary files go under `D:\tmp\m20-polish\`, and are deleted at the end.
- `dotnet build Mige.slnx` gives 0 warnings and `dotnet test Mige.slnx` passes after every task that touches C# or a project file.
- Branch `m20-polish` from `main`, one commit per task. **Nothing is pushed without the user's OK.** The `v0.1.0` tag is the user's.
- The PC is unstable under load: one native build or test suite at a time.

## Review focus

1. A library removed in Task 1 that a tool asks for under that very name: the tool then starts here and fails on a clean system. Checks 3 and 4 of `Test-Tools.ps1` cover it, on Linux and macOS.
2. An action whose new major version changes the layout of downloaded artifacts, so that `Place tools` finds nothing. Task 8's draft run covers it.
3. Existing Windows tool folders that count as damaged after Task 1. Its Step 4 runs `Test-Tools.ps1` on them unchanged.

### Task 1: One file per library outside Windows (R1)

**Files:**
- Modify: `build/ToolBuild.ps1` (`Copy-SharedLibraries`), `build/Test-Tools.ps1`

**Interfaces:**
- Produces: `Get-LibraryName -Path <file>` in `ToolBuild.ps1`, returning the name the loader asks for: on Linux the SONAME (`readelf -d`), on macOS the last part of the install name (`otool -D`), and the file's own name when it has neither.

- [x] **Step 1: Write the failing check.** `Test-Tools.ps1` check 6, on every system: no two files directly in a tool's folder have the same SHA-256. Failure text: `<name> is a copy of <other name>`. Add it to the script's description.
- [x] **Step 2: Run it** in WSL on `~/mige-m19/tools`. Expected: failures in avif, heif, jpegxl and libraw: 13, 9, 12 and 2 copies, 36 in all.
- [x] **Step 3: Implement.** Outside Windows `Copy-SharedLibraries` copies each library once, under `Get-LibraryName`. Windows is unchanged.
- [x] **Step 4: Verify.** Rebuild the four tools in WSL with `-Force`, one at a time. `Test-Tools.ps1`: 0 failures in WSL and, without a rebuild, on Windows. Report the size before (88 MB of libraries) and after (about 30 MB expected).
- [x] **Step 5: Commit.**

### Task 2: A clear error for a repo path with a space (R3)

**Files:**
- Modify: `build/ToolBuild.ps1`, the five `build/Get-*.ps1`

LibRaw's autotools build does not support such a path, so the scripts refuse it instead of quoting their way around it.

- [x] **Step 1: Implement** `Assert-BuildPath -RepoRoot <path>`: outside Windows it throws `The path of the repository has a space (<path>); the native builds do not work there.` when the path has whitespace. Each script calls it after the check for an installed tool and before it fetches anything.
- [x] **Step 2: Verify** in WSL from a copy of the repo in `~/m20 space/`: each script ends with that message and creates no `build/vendor`. From `~/mige-m19` each is still a no-op. Delete the copy.
- [x] **Step 3: Commit.**

### Task 3: `-p:Fetch<Codec>=true` outside Windows (R4)

**Files:**
- Modify: `Directory.Build.props`, the five codec `.csproj` files, `README.md`

- [x] **Step 1: Implement.** A property `PowerShellCommand` in `Directory.Build.props`: `powershell` on Windows, otherwise `pwsh`. The five `Exec` commands use it, with `/` in the script path and `-ExecutionPolicy Bypass` on Windows only.
- [x] **Step 2: Verify.** `dotnet build src/Mige.Codecs.LibRaw -p:FetchLibRaw=true` prints "already present" on Windows and in WSL (`~/mige-m19`). README: PowerShell 7 is needed for this outside Windows.
- [x] **Step 3: Commit.**

### Task 4: Current versions of the actions (R2)

**Files:**
- Modify: `.github/workflows/build.yml`, `build-tools.yml`, `publish.yml`

- [x] **Step 1: Change** to `checkout@v7`, `setup-dotnet@v6`, `cache@v6`, `upload-artifact@v7`, `download-artifact@v8`, `softprops/action-gh-release@v3`. Read the release notes of every major version in between and write into the commit message what applies. Known so far: `download-artifact` v5 changes the path of single downloads *by ID* (mige downloads by name and pattern), and v8 fails on a hash mismatch, which is wanted.
- [x] **Step 2: Check** that all three files parse as YAML (WSL has `python3` with `yaml`) and that no `@v4` or `@v2` is left.
- [x] **Step 3: Commit.** Task 8 proves it on GitHub.

### Task 5: Small gaps in tests and scripts (R5, R6)

**Files:**
- Modify: `build/Add-VcRuntime.ps1`
- Test: `tests/Mige.Tests/Codecs/ToolLocatorTests.cs`

- [x] **Step 1: Write the test.** `Path_WinsOverFolderAbove` (five cases): the tool is in `<base>/tools/<codec>/<rid>/` and on `PATH`, the base folder given is `<base>/app`; expect the one on `PATH`.
- [x] **Step 2: Run it.** It passes at once, because it pins existing behaviour. Swap the two steps in one locator, see it fail, and undo that.
- [x] **Step 3: Implement.** `Add-VcRuntime.ps1` also searches `Microsoft.VC*.OpenMP`, and a DLL in neither folder throws `<name>, needed in <folder>, is not in the redistributable folder <path>.`
- [x] **Step 4: Verify.** The full suite passes. The script still copies the same 13 DLLs into a fresh publish folder, and `Test-Release.ps1` reports 0 failures.
- [x] **Step 5: Commit.**

### Task 6: Notices that cannot go stale, and stale text (R7, R8)

**Files:**
- Create: `tests/Mige.Tests/ThirdPartyNoticesTests.cs`
- Modify: `README.md`, `.github/copilot-instructions.md`, `build/Get-ToolSources.ps1`

- [x] **Step 1: Write the tests.** `Names_every_pinned_ref`: each `Ref` in `build/tool-versions.psd1` occurs in `THIRD-PARTY-NOTICES.md`. `Names_every_shipped_package_version`: for `SkiaSharp`, `DngSharp.Dng.Sdk` and `DngSharp.Dng.Sdk.Gpu`, the version in `Directory.Packages.props` occurs in the notices on a line with that name. ILGPU comes with dngSharp's GPU package and is not in that file, so its version stays unchecked.
- [x] **Step 2: Run them.** They should pass. Then change one ref in the notices, see the test fail, and undo it.
- [x] **Step 3: Fix the text.** README: 31 golden samples in both places, with the wider limit of `24_synthetic_triple_illuminant`. Instructions: jpegli takes CMake and Ninja from Visual Studio. The README in the sources archive names the `build` folder of the release's tag.
- [x] **Step 4: Run the full suite and commit.**

### Task 7: The libjxl report for dngSharp (J1)

**Files:**
- Create: `docs/upstream/2026-12-29-dngsharp-libjxl-packages.md`

- [x] **Step 1: Write the report** in the form of `docs/upstream/2026-12-27-dngsharp-gpu-rgb16.md`. Facts, from `DngSharp.Dng.Sdk` 0.2.3: the Linux `libjxl.so` needs `libjxl_cms.so.0.11`, `libbrotlidec.so.1` and `libbrotlienc.so.1`, which are not in the package, and glibc 2.43; the macOS `libjxl.dylib` is built for macOS 26 and needs files that are not in the package. Windows is complete. Proposal: build on `ubuntu-24.04` and with `MACOSX_DEPLOYMENT_TARGET`, ship all libraries with a run path to their own folder, as `build/ToolBuild.ps1` does.
- [x] **Step 2: Commit. Ask the user** before posting it at pathomas/dngSharp.

### Task 8: Draft run

- [x] **Step 1: Run all tests** on Windows (with `MIGE_GOLDEN_REQUIRED=1`), then in WSL.
- [x] **Step 2: Stop and ask the user** to merge into `main`, push and start a draft run of `publish`.
- [x] **Step 3: Check the draft** as in M19 Task 8 Step 5: checksums, `Test-Release.ps1` on Windows and in WSL, no Node.js warning in the log. Write the new archive sizes into the README.
- [x] **Step 4: Update `TODO.md`** and the summary above. The new draft replaces "Manual build 1"; ask before deleting that one.
