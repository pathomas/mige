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

      1. Vendors a shallow clone of microsoft/vcpkg into
         build\vendor\vcpkg (git-ignored) and bootstraps it, unless a system
         vcpkg is already on PATH.
      2. Uses that vcpkg (classic mode, not a manifest) to build only
         `libde265` (the HEVC decoder HEIC needs) and `libpng` (so
         `heif-dec` can write its decoded output as PNG) into a local,
         repo-scoped install tree (build\vendor\vcpkg-installed\<triplet>,
         git-ignored) via `--x-install-root`. This deliberately never
         installs vcpkg's own `libheif` port, because that port always
         builds with `WITH_EXAMPLES=OFF` (no `heif-dec`) and defaults to
         pulling in x265 (the HEVC *encoder*, GPL-2.0-or-later) — neither of
         which this decode-only codec wants. Uses `--overlay-ports` pointing
         at build\vcpkg-overlay\libde265 (checked into the repo, not
         vendored), which layers a small `vcpkg_replace_string` fix on top of
         vcpkg's own libde265 port for a missing `#include <algorithm>` in
         upstream v1.1.1 that fails to compile against some MSVC/STL
         combinations.
      3. Shallow-clones (or updates) strukturag/libheif into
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
      4. Copies heif-dec(.exe) and its dependent DLLs/shared libraries to
         tools\heif\<rid>\ at the repo root, which is one of the locations
         Mige.Codecs.Heif's HeifDecLocator searches automatically.

    Licensing note: libde265 is LGPL-3.0-or-commercial (dual-licensed). This
    script never builds or links x265 (GPL-2.0-or-later), so HEIC *encoding*
    is not available through this codec — see README.md for details.

.PARAMETER Ref
    git ref (branch/tag/commit) of strukturag/libheif to build. Defaults to
    "master".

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
    [string]$Ref = "master",
    [switch]$Force
)

$ErrorActionPreference = "Stop"

function Get-Rid {
    if ($IsWindows -or $null -eq $IsWindows) {
        $arch = if ([System.Environment]::Is64BitOperatingSystem) { "x64" } else { "x86" }
        return "win-$arch"
    } elseif ($IsMacOS) {
        return "osx-$([System.Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture.ToString().ToLowerInvariant())"
    } else {
        return "linux-$([System.Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture.ToString().ToLowerInvariant())"
    }
}

$repoRoot = Split-Path -Parent $PSScriptRoot
$rid = Get-Rid
$installDir = Join-Path $repoRoot "tools\heif\$rid"
$exeName = if ($rid.StartsWith("win-")) { "heif-dec.exe" } else { "heif-dec" }
$installedExe = Join-Path $installDir $exeName

if ((Test-Path $installedExe) -and -not $Force) {
    Write-Host "heif-dec already present at $installedExe (pass -Force to rebuild)."
    exit 0
}

if (-not (Get-Command git -ErrorAction SilentlyContinue)) {
    throw "'git' is required to fetch/build libheif but was not found on PATH."
}
if (-not $rid.StartsWith("win-") -and -not (Get-Command cmake -ErrorAction SilentlyContinue)) {
    throw "'cmake' is required to build libheif on this OS but was not found on PATH."
}

$vcpkgTriplet = if ($rid.StartsWith("win-")) { "x64-windows" } elseif ($rid.StartsWith("osx-")) { "x64-osx" } else { "x64-linux" }

# --- 1. Bootstrap vcpkg (vendored, unless already on PATH). ---
$systemVcpkg = Get-Command vcpkg -ErrorAction SilentlyContinue
if ($systemVcpkg) {
    Write-Host "Using vcpkg already on PATH: $($systemVcpkg.Source)"
    $vcpkgExe = $systemVcpkg.Source
    $vcpkgToolchain = Join-Path (Split-Path -Parent $vcpkgExe) "scripts\buildsystems\vcpkg.cmake"
} else {
    $vcpkgDir = Join-Path $repoRoot "build\vendor\vcpkg"
    if (Test-Path (Join-Path $vcpkgDir ".git")) {
        Write-Host "Updating existing vcpkg checkout at $vcpkgDir ..."
        git -C $vcpkgDir fetch --depth 1 origin master
        git -C $vcpkgDir checkout -q FETCH_HEAD
    } else {
        Write-Host "Cloning microsoft/vcpkg into $vcpkgDir ..."
        New-Item -ItemType Directory -Path (Split-Path -Parent $vcpkgDir) -Force | Out-Null
        git clone --depth 1 https://github.com/microsoft/vcpkg.git $vcpkgDir
    }

    $vcpkgExe = Join-Path $vcpkgDir $(if ($rid.StartsWith("win-")) { "vcpkg.exe" } else { "vcpkg" })
    if (-not (Test-Path $vcpkgExe) -or $Force) {
        Write-Host "Bootstrapping vcpkg ..."
        $bootstrap = Join-Path $vcpkgDir $(if ($rid.StartsWith("win-")) { "bootstrap-vcpkg.bat" } else { "bootstrap-vcpkg.sh" })
        & $bootstrap -disableMetrics
        if ($LASTEXITCODE -ne 0) { throw "vcpkg bootstrap failed with exit code $LASTEXITCODE" }
    }
    $vcpkgToolchain = Join-Path $vcpkgDir "scripts\buildsystems\vcpkg.cmake"
}

if (-not (Test-Path $vcpkgToolchain)) { throw "vcpkg toolchain file not found at $vcpkgToolchain" }

# --- 2. Use vcpkg (classic mode) to build only libde265 + libpng. ---
$vcpkgInstallRoot = Join-Path $repoRoot "build\vendor\vcpkg-installed"
$overlayPorts = Join-Path $repoRoot "build\vcpkg-overlay"
Write-Host "Installing libde265 + libpng via vcpkg ($vcpkgTriplet) ..."
& $vcpkgExe install "libde265:$vcpkgTriplet" "libpng:$vcpkgTriplet" `
    "--x-install-root=$vcpkgInstallRoot" "--overlay-ports=$overlayPorts" --disable-metrics
if ($LASTEXITCODE -ne 0) { throw "vcpkg install failed with exit code $LASTEXITCODE" }

# --- 3. Clone (or update) strukturag/libheif and build heif-dec directly. ---
$vendorDir = Join-Path $repoRoot "build\vendor\libheif"
if (Test-Path (Join-Path $vendorDir ".git")) {
    Write-Host "Updating existing libheif checkout at $vendorDir ..."
    git -C $vendorDir fetch --depth 1 origin $Ref
    git -C $vendorDir checkout -q FETCH_HEAD
} else {
    Write-Host "Cloning strukturag/libheif@$Ref into $vendorDir ..."
    New-Item -ItemType Directory -Path (Split-Path -Parent $vendorDir) -Force | Out-Null
    git clone --depth 1 --branch $Ref https://github.com/strukturag/libheif.git $vendorDir
}

$buildDir = Join-Path $vendorDir "build"
if ($Force -and (Test-Path $buildDir)) { Remove-Item $buildDir -Recurse -Force }
New-Item -ItemType Directory -Path $buildDir -Force | Out-Null

$cmakeArgs = @(
    "-DCMAKE_TOOLCHAIN_FILE=$vcpkgToolchain", "-DVCPKG_TARGET_TRIPLET=$vcpkgTriplet",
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
)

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

    $cmakeExe = (& $vcpkgExe fetch cmake | Select-Object -Last 1).Trim()
    $ninjaExe = (& $vcpkgExe fetch ninja | Select-Object -Last 1).Trim()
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
    cmake --build $buildDir --target heif-dec --parallel
    if ($LASTEXITCODE -ne 0) { throw "cmake build failed with exit code $LASTEXITCODE" }
}

New-Item -ItemType Directory -Path $installDir -Force | Out-Null

$builtExe = Get-ChildItem -Path $buildDir -Recurse -Filter $exeName -File | Select-Object -First 1
if (-not $builtExe) { throw "Build succeeded but $exeName was not found under $buildDir." }
Copy-Item $builtExe.FullName $installedExe -Force

# Copy dependent shared libraries (libheif + vcpkg-built libde265/libpng/zlib)
# that sit alongside the binary or in vcpkg's installed bin\ dir.
$dllPattern = if ($rid.StartsWith("win-")) { "*.dll" } elseif ($rid.StartsWith("osx-")) { "*.dylib" } else { "*.so*" }
Get-ChildItem -Path $builtExe.DirectoryName -Filter $dllPattern -File -ErrorAction SilentlyContinue |
    ForEach-Object { Copy-Item $_.FullName (Join-Path $installDir $_.Name) -Force }

$vcpkgBinDir = Join-Path $vcpkgInstallRoot "$vcpkgTriplet\bin"
if (Test-Path $vcpkgBinDir) {
    Get-ChildItem -Path $vcpkgBinDir -Filter $dllPattern -File -ErrorAction SilentlyContinue |
        ForEach-Object { Copy-Item $_.FullName (Join-Path $installDir $_.Name) -Force }
}

Write-Host "heif-dec installed to $installedExe"
