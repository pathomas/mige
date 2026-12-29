#Requires -Version 5.1
<#
.SYNOPSIS
    Fetches and builds libheif (https://github.com/strukturag/libheif) in a
    decode-only configuration and installs the resulting `heif-dec` tool
    where Mige.Codecs.Heif's HeifDecLocator will find it.

.DESCRIPTION
    mige never bundles or vendors libheif's C++ source in-repo. This script
    is the one supported way to obtain a `heif-dec` binary for local
    development or CI:

      1. Vendors a shallow checkout of microsoft/vcpkg, at the ref pinned in
         build\tool-versions.psd1, into build\vendor\vcpkg (git-ignored)
         and bootstraps it. A vcpkg on PATH is not used.
      2. Uses that vcpkg (classic mode, not a manifest) to build only
         `libde265` (the HEVC decoder HEIC needs) and `libpng` (so
         `heif-dec` can write its decoded output as PNG) into a local,
         repo-scoped install tree
         (build\vendor\vcpkg-installed\heif\<triplet>, git-ignored) via
         `--x-install-root`. The triplet builds shared libraries on every
         system (x64-windows, x64-linux-dynamic, arm64-osx-dynamic, ...).
         This deliberately never installs vcpkg's own `libheif` port, because that port always
         builds with `WITH_EXAMPLES=OFF` (no `heif-dec`) and defaults to
         pulling in x265 (the HEVC *encoder*, GPL-2.0-or-later) — neither of
         which this decode-only codec wants. Uses `--overlay-ports` pointing
         at build\vcpkg-overlay\libde265 (checked into the repo, not
         vendored), which layers a small `vcpkg_replace_string` fix on top of
         vcpkg's own libde265 port for a missing `#include <algorithm>` in
         upstream v1.1.1 that fails to compile against some MSVC/STL
         combinations.
      3. Shallow-fetches (or updates) strukturag/libheif into
         build\vendor\libheif (git-ignored) and configures/builds it
         directly with CMake, using the vcpkg install tree above as the
         toolchain file's dependency root:
           -DCMAKE_TOOLCHAIN_FILE=<vcpkg>\scripts\buildsystems\vcpkg.cmake
           -DVCPKG_INSTALLED_DIR=<the --x-install-root from step 2>
           -DWITH_X265=OFF            (no HEVC *encoding* — GPL avoided)
           -DWITH_LIBDE265=ON         (HEVC *decoding*, via vcpkg)
           -DWITH_EXAMPLES=ON         (builds heif-dec/heif-info/heif-enc;
                                       heif-enc will simply be unable to
                                       encode HEVC content without x265)
           and every other optional codec plugin (AV1/AVC/JPEG2000/VVC/...)
           explicitly OFF, since this codec only cares about HEIC decoding
           and disabling them keeps the build fast, deterministic, and free
           of surprise system-library pickups. On Windows this build is
           driven through `vcvars64.bat` (found via `vswhere`, so the
           newest installed Visual Studio's C++ toolset is what actually
           compiles libheif's C++20 code — the system's default `cmake`
           generator resolution can silently pick a much older/incompatible
           MSVC install otherwise) using CMake+Ninja binaries resolved via
           `vcpkg fetch cmake`/`vcpkg fetch ninja` (vcpkg already needs both
           to build ports, so they're guaranteed to be present and modern
           enough — no separate CMake/Ninja install is required).
      4. Copies heif-dec(.exe) and its dependent DLLs/shared libraries,
         VERSION.txt (the sources built in) and licenses\ to
         tools\heif\<rid>\ at the repo root, which is one of the locations
         Mige.Codecs.Heif's HeifDecLocator searches automatically.

    Licensing note: libde265 is LGPL-3.0-or-commercial (dual-licensed). This
    script never builds or links x265 (GPL-2.0-or-later), so HEIC *encoding*
    is not available through this codec — see README.md for details.

.PARAMETER Ref
    git ref (branch/tag/commit) of strukturag/libheif to build. Defaults to
    the LibHeif ref in build\tool-versions.psd1.

.PARAMETER Force
    Re-clone/reconfigure/rebuild even if a heif-dec binary already exists.

.EXAMPLE
    build\Get-Heif.ps1
    # First run: bootstraps vcpkg, builds libde265+libpng, then libheif's
    # heif-dec. Subsequent runs no-op unless -Force is passed. Expect this to
    # take several minutes on first run.

.EXAMPLE
    dotnet build src\Mige.Codecs.Heif -p:FetchHeif=true
    # Runs this script as an opt-in MSBuild step before the project builds.
#>
[CmdletBinding()]
param(
    [string]$Ref = "",
    [switch]$Force
)

$ErrorActionPreference = "Stop"

. (Join-Path $PSScriptRoot "ToolBuild.ps1")
$source = Get-ToolVersion -Name LibHeif
if (-not $Ref) { $Ref = $source.Ref }

$repoRoot = Split-Path -Parent $PSScriptRoot
$rid = Get-MigeRid
$installDir = Join-Path $repoRoot "tools\heif\$rid"
$exeName = if ($rid.StartsWith("win-")) { "heif-dec.exe" } else { "heif-dec" }
$installedExe = Join-Path $installDir $exeName

if (-not $Force -and (Test-ToolInstalled -InstalledExe $installedExe)) {
    Write-Host "heif-dec already present at $installedExe (pass -Force to rebuild)."
    exit 0
}
Assert-BuildPath -RepoRoot $repoRoot

if (-not (Get-Command git -ErrorAction SilentlyContinue)) {
    throw "'git' is required to fetch/build libheif but was not found on PATH."
}
if (-not $rid.StartsWith("win-") -and -not (Get-Command cmake -ErrorAction SilentlyContinue)) {
    throw "'cmake' is required to build libheif on this OS but was not found on PATH."
}

$vcpkgTriplet = Get-VcpkgTriplet -Rid $rid

# --- 1. Bootstrap the pinned, vendored vcpkg. ---
$vcpkg = Get-PinnedVcpkg -RepoRoot $repoRoot -Force:$Force

# --- 2. Use vcpkg (classic mode) to build only libde265 + libpng. ---
# An install root of its own, so that no other codec's libraries get into the
# tool's folder. Always started empty: vcpkg does not upgrade a port that is
# installed, and VERSION.txt would then name a vcpkg that did not build it.
$vcpkgInstallRoot = Join-Path $repoRoot "build\vendor\vcpkg-installed\heif"
if (Test-Path $vcpkgInstallRoot) { Remove-Item $vcpkgInstallRoot -Recurse -Force }
$overlayPorts = Join-Path $repoRoot "build\vcpkg-overlay"
Write-Host "Installing libde265 + libpng via vcpkg ($vcpkgTriplet) ..."
& $vcpkg.Exe install "libde265:$vcpkgTriplet" "libpng:$vcpkgTriplet" `
    "--x-install-root=$vcpkgInstallRoot" "--overlay-ports=$overlayPorts" --disable-metrics
if ($LASTEXITCODE -ne 0) { throw "vcpkg install failed with exit code $LASTEXITCODE" }
$vcpkgTripletDir = Join-Path $vcpkgInstallRoot $vcpkgTriplet
$vcpkgLibraryDir = Join-Path $vcpkgTripletDir $(if ($rid.StartsWith("win-")) { "bin" } else { "lib" })

# --- 3. Check out strukturag/libheif and build heif-dec directly. ---
$vendorDir = Join-Path $repoRoot "build\vendor\libheif"
Sync-Checkout -Url $source.Url -Ref $Ref -Directory $vendorDir

$buildDir = Join-Path $vendorDir "build"
if (Test-Path $buildDir) { Remove-Item $buildDir -Recurse -Force }
New-Item -ItemType Directory -Path $buildDir -Force | Out-Null

$cmakeArgs = @(
    "-DCMAKE_TOOLCHAIN_FILE=$($vcpkg.Toolchain)", "-DVCPKG_TARGET_TRIPLET=$vcpkgTriplet",
    "-DVCPKG_INSTALLED_DIR=$vcpkgInstallRoot",
    "-DCMAKE_BUILD_TYPE=Release",
    "-DBUILD_TESTING=OFF", "-DBUILD_SHARED_LIBS=ON",
    "-DWITH_EXAMPLES=ON", "-DWITH_EXAMPLE_HEIF_THUMB=OFF", "-DWITH_EXAMPLE_HEIF_VIEW=OFF",
    "-DWITH_GDK_PIXBUF=OFF", "-DENABLE_PLUGIN_LOADING=OFF",
    "-DWITH_LIBDE265=ON",
    "-DWITH_X265=OFF", "-DWITH_KVAZAAR=OFF",
    "-DWITH_AOM_DECODER=OFF", "-DWITH_AOM_ENCODER=OFF", "-DWITH_DAV1D=OFF",
    "-DWITH_SvtEnc=OFF", "-DWITH_RAV1E=OFF",
    "-DWITH_X264=OFF", "-DWITH_OpenH264_DECODER=OFF",
    "-DWITH_JPEG_DECODER=OFF", "-DWITH_JPEG_ENCODER=OFF",
    "-DWITH_OpenJPEG_ENCODER=OFF", "-DWITH_OpenJPEG_DECODER=OFF",
    "-DWITH_OPENJPH_ENCODER=OFF",
    "-DWITH_FFMPEG_DECODER=OFF", "-DWITH_VVDEC=OFF", "-DWITH_VVENC=OFF", "-DWITH_UVG266=OFF",
    "-DWITH_UNCOMPRESSED_CODEC=OFF", "-DWITH_WEBCODECS=OFF",
    "-DWITH_LIBSHARPYUV=OFF"
) + @(Get-RunPathArguments -Rid $rid -LibraryDir $vcpkgLibraryDir)
if (-not $rid.StartsWith("win-")) {
    # heif-dec links whatever of these the system has installed; the tool's
    # folder must hold every library it needs, and mige only asks it for PNG.
    $cmakeArgs += @(
        "-DCMAKE_DISABLE_FIND_PACKAGE_JPEG=ON", "-DCMAKE_DISABLE_FIND_PACKAGE_TIFF=ON",
        "-DCMAKE_DISABLE_FIND_PACKAGE_WEBP=ON"
    )
}

if ($rid.StartsWith("win-")) {
    # The system `cmake` (if any) may be too old to even list a "Visual
    # Studio 2022"+ generator, and its default generator resolution can pick
    # up a stale/ancient MSVC install (e.g. leftover VS2017 Build Tools)
    # instead of the newest one — which fails outright on libheif's C++20
    # code (defaulted comparison operators, template lambdas). Rather than
    # rely on a Visual-Studio-bundled CMake/Ninja (the "Desktop development
    # with C++" workload doesn't always include that optional component),
    # use `vcpkg fetch` to resolve known-good CMake/Ninja binaries — vcpkg
    # already depends on both to build ports, so they're guaranteed present
    # once step 2 above has run — and drive configure/build through a single
    # cmd.exe session that also runs the newest Visual Studio's vcvars64.bat
    # first (via vswhere), so the cl.exe actually used to compile is that
    # newest toolset regardless of what CMake would have picked by default.
    $vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
    if (-not (Test-Path $vswhere)) { throw "vswhere.exe not found; is Visual Studio installed?" }
    $vsInstall = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
    if (-not $vsInstall) { throw "No Visual Studio installation with the C++ (VC.Tools.x86.x64) workload was found." }

    $vcvars = Join-Path $vsInstall "VC\Auxiliary\Build\vcvars64.bat"
    if (-not (Test-Path $vcvars)) { throw "vcvars64.bat not found at $vcvars" }

    $cmakeExe = (& $vcpkg.Exe fetch cmake | Select-Object -Last 1).Trim()
    $ninjaExe = (& $vcpkg.Exe fetch ninja | Select-Object -Last 1).Trim()
    if (-not (Test-Path $cmakeExe)) { throw "vcpkg fetch cmake did not resolve to an existing file: '$cmakeExe'" }
    if (-not (Test-Path $ninjaExe)) { throw "vcpkg fetch ninja did not resolve to an existing file: '$ninjaExe'" }
    $ninjaDir = Split-Path -Parent $ninjaExe

    $configureCmd = "`"$cmakeExe`" -S `"$vendorDir`" -B `"$buildDir`" -G Ninja $($cmakeArgs -join ' ')"
    $buildCmd = "`"$cmakeExe`" --build `"$buildDir`" --target heif-dec"

    Write-Host "Configuring libheif (CMake + Ninja, MSVC; decode-only: WITH_LIBDE265=ON, WITH_X265=OFF) ..."
    & $env:ComSpec /c "set `"PATH=$ninjaDir;%PATH%`" && call `"$vcvars`" >nul && $configureCmd"
    if ($LASTEXITCODE -ne 0) { throw "cmake configure failed with exit code $LASTEXITCODE" }

    Write-Host "Building heif-dec (Release) ..."
    & $env:ComSpec /c "set `"PATH=$ninjaDir;%PATH%`" && call `"$vcvars`" >nul && $buildCmd"
    if ($LASTEXITCODE -ne 0) { throw "cmake build failed with exit code $LASTEXITCODE" }
} else {
    Write-Host "Configuring libheif (decode-only: WITH_LIBDE265=ON, WITH_X265=OFF) ..."
    cmake -S $vendorDir -B $buildDir @cmakeArgs
    if ($LASTEXITCODE -ne 0) { throw "cmake configure failed with exit code $LASTEXITCODE" }

    Write-Host "Building heif-dec (Release) ..."
    cmake --build $buildDir --target heif-dec --parallel ([Environment]::ProcessorCount)
    if ($LASTEXITCODE -ne 0) { throw "cmake build failed with exit code $LASTEXITCODE" }
}

$builtExe = Get-ChildItem -Path $buildDir -Recurse -Filter $exeName -File | Select-Object -First 1
if (-not $builtExe) { throw "Build succeeded but $exeName was not found under $buildDir." }

# --- 4. Install the tool and its shared libraries (libheif + vcpkg-built
# libde265, libpng and zlib). ---
Clear-InstallDir -InstallDir $installDir
Copy-Item $builtExe.FullName $installedExe -Force
Copy-SharedLibraries -From $buildDir, $vcpkgLibraryDir -InstallDir $installDir
Write-ToolManifest -InstallDir $installDir -Refs @{ LibHeif = $Ref } -Sources @{
    LibHeif  = $vendorDir
    LibDe265 = Join-Path $vcpkgTripletDir "share\libde265"
    Vcpkg    = @(Get-VcpkgPortDirs -TripletDir $vcpkgTripletDir)
}

Write-Host "heif-dec installed to $installedExe"
