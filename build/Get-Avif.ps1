#Requires -Version 5.1
<#
.SYNOPSIS
    Fetches and builds libavif (https://github.com/AOMediaCodec/libavif) and
    installs the resulting `avifenc` tool where Mige.Codecs.Avif's
    AvifEncLocator will find it.

.DESCRIPTION
    mige never bundles or vendors libavif's C source in-repo. This script is
    the one supported way to obtain an `avifenc` binary for local development
    or CI:

      1. Vendors a shallow checkout of microsoft/vcpkg, at the ref pinned in
         build\tool-versions.psd1, into build\vendor\vcpkg (git-ignored)
         and bootstraps it. A vcpkg on PATH is not used.
      2. Uses that vcpkg (classic mode, not a manifest) to build `aom` (the
         AV1 codec backend — reference encoder/decoder, BSD/MIT/ISC
         licensed), `libyuv` (RGB<->YUV color conversion; pulls in
         libjpeg-turbo transitively), and `libpng` (so avifenc can read the
         PNG mige hands it) into a local, repo-scoped install tree
         (build\vendor\vcpkg-installed\avif\<triplet>, git-ignored) via
         `--x-install-root`. The triplet builds shared libraries on every
         system (x64-windows, x64-linux-dynamic, arm64-osx-dynamic, ...).
         This deliberately never installs vcpkg's own `libavif` port, because
         that port never passes `-DAVIF_BUILD_APPS=ON` (so it never builds
         `avifenc`/`avifdec`).
      3. Shallow-fetches (or updates) AOMediaCodec/libavif into
         build\vendor\libavif (git-ignored) and configures/builds it
         directly with CMake, using the vcpkg install tree above as the
         toolchain file's dependency root:
           -DCMAKE_TOOLCHAIN_FILE=<vcpkg>\scripts\buildsystems\vcpkg.cmake
           -DVCPKG_INSTALLED_DIR=<the --x-install-root from step 2>
           -DAVIF_BUILD_APPS=ON       (builds avifenc/avifdec; both OFF by
                                       default upstream)
           -DAVIF_CODEC_AOM=SYSTEM    (AV1 encode+decode via vcpkg's aom)
           and AVIF_ZLIBPNG/AVIF_JPEG/AVIF_LIBYUV left at their upstream
           SYSTEM defaults, resolved against the same vcpkg install tree.
           On Windows this build is driven through `vcvars64.bat` (found via
           `vswhere`, so the newest installed Visual Studio's C++ toolset is
           what actually compiles) using CMake+Ninja binaries resolved via
           `vcpkg fetch cmake`/`vcpkg fetch ninja` (vcpkg already needs both
           to build ports, so they're guaranteed to be present and modern
           enough — no separate CMake/Ninja install is required; this avoids
           relying on whatever, possibly ancient, `cmake` is on PATH).
      4. Copies avifenc(.exe) and its dependent DLLs/shared libraries,
         VERSION.txt (the sources built in) and licenses\ to
         tools\avif\<rid>\ at the repo root, which is one of the locations
         Mige.Codecs.Avif's AvifEncLocator searches automatically.

    Licensing note: every native dependency built here (aom, libyuv,
    libjpeg-turbo, libpng, zlib) is permissively licensed (BSD/MIT/ISC/IJG/
    zlib-style) — unlike the HEIC/HEIF codec, there's no copyleft dependency
    to avoid, so this script builds both avifenc and avifdec, even though
    Mige.Codecs.Avif currently only wires up encoding.

.PARAMETER Ref
    git ref (branch/tag/commit) of AOMediaCodec/libavif to build. Defaults to
    the LibAvif ref in build\tool-versions.psd1.

.PARAMETER Force
    Re-clone/reconfigure/rebuild even if an avifenc binary already exists.

.EXAMPLE
    build\Get-Avif.ps1
    # First run: bootstraps vcpkg, builds aom+libyuv+libpng, then libavif's
    # avifenc. Subsequent runs no-op unless -Force is passed. Expect this to
    # take several minutes on first run.

.EXAMPLE
    dotnet build src\Mige.Codecs.Avif -p:FetchAvif=true
    # Runs this script as an opt-in MSBuild step before the project builds.
#>
[CmdletBinding()]
param(
    [string]$Ref = "",
    [switch]$Force
)

$ErrorActionPreference = "Stop"

. (Join-Path $PSScriptRoot "ToolBuild.ps1")
$source = Get-ToolVersion -Name LibAvif
if (-not $Ref) { $Ref = $source.Ref }

$repoRoot = Split-Path -Parent $PSScriptRoot
$rid = Get-MigeRid
$installDir = Join-Path $repoRoot "tools\avif\$rid"
$exeName = if ($rid.StartsWith("win-")) { "avifenc.exe" } else { "avifenc" }
$installedExe = Join-Path $installDir $exeName

if (-not $Force -and (Test-ToolInstalled -InstalledExe $installedExe)) {
    Write-Host "avifenc already present at $installedExe (pass -Force to rebuild)."
    exit 0
}
Assert-BuildPath -RepoRoot $repoRoot

if (-not (Get-Command git -ErrorAction SilentlyContinue)) {
    throw "'git' is required to fetch/build libavif but was not found on PATH."
}
if (-not $rid.StartsWith("win-") -and -not (Get-Command cmake -ErrorAction SilentlyContinue)) {
    throw "'cmake' is required to build libavif on this OS but was not found on PATH."
}

$vcpkgTriplet = Get-VcpkgTriplet -Rid $rid

# --- 1. Bootstrap the pinned, vendored vcpkg. ---
$vcpkg = Get-PinnedVcpkg -RepoRoot $repoRoot -Force:$Force

# --- 2. Use vcpkg (classic mode) to build aom + libyuv + libpng. ---
# An install root of its own, so that no other codec's libraries get into the
# tool's folder. Always started empty: vcpkg does not upgrade a port that is
# installed, and VERSION.txt would then name a vcpkg that did not build it.
$vcpkgInstallRoot = Join-Path $repoRoot "build\vendor\vcpkg-installed\avif"
if (Test-Path $vcpkgInstallRoot) { Remove-Item $vcpkgInstallRoot -Recurse -Force }
Write-Host "Installing aom + libyuv + libpng via vcpkg ($vcpkgTriplet) ..."
& $vcpkg.Exe install "aom:$vcpkgTriplet" "libyuv:$vcpkgTriplet" "libpng:$vcpkgTriplet" `
    "--x-install-root=$vcpkgInstallRoot" --disable-metrics
if ($LASTEXITCODE -ne 0) { throw "vcpkg install failed with exit code $LASTEXITCODE" }
$vcpkgTripletDir = Join-Path $vcpkgInstallRoot $vcpkgTriplet
$vcpkgLibraryDir = Join-Path $vcpkgTripletDir $(if ($rid.StartsWith("win-")) { "bin" } else { "lib" })

# --- 3. Check out AOMediaCodec/libavif and build avifenc directly. ---
$vendorDir = Join-Path $repoRoot "build\vendor\libavif"
Sync-Checkout -Url $source.Url -Ref $Ref -Directory $vendorDir

$buildDir = Join-Path $vendorDir "build"
if (Test-Path $buildDir) { Remove-Item $buildDir -Recurse -Force }
New-Item -ItemType Directory -Path $buildDir -Force | Out-Null

$cmakeArgs = @(
    "-DCMAKE_TOOLCHAIN_FILE=$($vcpkg.Toolchain)", "-DVCPKG_TARGET_TRIPLET=$vcpkgTriplet",
    "-DVCPKG_INSTALLED_DIR=$vcpkgInstallRoot",
    "-DCMAKE_BUILD_TYPE=Release",
    "-DBUILD_SHARED_LIBS=ON",
    "-DAVIF_BUILD_APPS=ON", "-DAVIF_BUILD_TESTS=OFF",
    "-DAVIF_CODEC_AOM=SYSTEM"
) + @(Get-RunPathArguments -Rid $rid -LibraryDir $vcpkgLibraryDir)

if ($rid.StartsWith("win-")) {
    # Same rationale as build\Get-Heif.ps1: the system `cmake` (if any) may
    # default to a stale/ancient MSVC generator that can't compile modern
    # code, and VS's bundled CMake/Ninja optional component isn't always
    # installed. Use `vcpkg fetch` to resolve known-good CMake/Ninja (vcpkg
    # already depends on both once step 2 has run) and drive configure/build
    # through a single cmd.exe session that also runs the newest Visual
    # Studio's vcvars64.bat first (via vswhere), so the cl.exe actually used
    # to compile is that newest toolset regardless of what CMake would have
    # picked by default.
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
    $buildCmd = "`"$cmakeExe`" --build `"$buildDir`" --target avifenc"

    Write-Host "Configuring libavif (CMake + Ninja, MSVC; AVIF_CODEC_AOM=SYSTEM) ..."
    & $env:ComSpec /c "set `"PATH=$ninjaDir;%PATH%`" && call `"$vcvars`" >nul && $configureCmd"
    if ($LASTEXITCODE -ne 0) { throw "cmake configure failed with exit code $LASTEXITCODE" }

    Write-Host "Building avifenc (Release) ..."
    & $env:ComSpec /c "set `"PATH=$ninjaDir;%PATH%`" && call `"$vcvars`" >nul && $buildCmd"
    if ($LASTEXITCODE -ne 0) { throw "cmake build failed with exit code $LASTEXITCODE" }
} else {
    Write-Host "Configuring libavif (AVIF_CODEC_AOM=SYSTEM) ..."
    cmake -S $vendorDir -B $buildDir @cmakeArgs
    if ($LASTEXITCODE -ne 0) { throw "cmake configure failed with exit code $LASTEXITCODE" }

    Write-Host "Building avifenc (Release) ..."
    cmake --build $buildDir --target avifenc --parallel ([Environment]::ProcessorCount)
    if ($LASTEXITCODE -ne 0) { throw "cmake build failed with exit code $LASTEXITCODE" }
}

$builtExe = Get-ChildItem -Path $buildDir -Recurse -Filter $exeName -File | Select-Object -First 1
if (-not $builtExe) { throw "Build succeeded but $exeName was not found under $buildDir." }

# --- 4. Install the tool and its shared libraries (libavif + vcpkg-built aom,
# libyuv, libpng, libjpeg-turbo and zlib). ---
Clear-InstallDir -InstallDir $installDir
Copy-Item $builtExe.FullName $installedExe -Force
Copy-SharedLibraries -From $buildDir, $vcpkgLibraryDir -InstallDir $installDir
Write-ToolManifest -InstallDir $installDir -Refs @{ LibAvif = $Ref } -Sources @{
    LibAvif = $vendorDir
    Vcpkg   = @(Get-VcpkgPortDirs -TripletDir $vcpkgTripletDir)
}

Write-Host "avifenc installed to $installedExe"
