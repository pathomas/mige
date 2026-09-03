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

      1. Vendors a shallow clone of microsoft/vcpkg into
         build\vendor\vcpkg (git-ignored) and bootstraps it, unless a system
         vcpkg is already on PATH.
      2. Uses that vcpkg (classic mode, not a manifest) to build `aom` (the
         AV1 codec backend — reference encoder/decoder, BSD/MIT/ISC
         licensed), `libyuv` (RGB<->YUV color conversion; pulls in
         libjpeg-turbo transitively), and `libpng` (so avifenc can read the
         PNG mige hands it) into a local, repo-scoped install tree
         (build\vendor\vcpkg-installed\<triplet>, git-ignored) via
         `--x-install-root`. This deliberately never installs vcpkg's own
         `libavif` port, because that port never passes
         `-DAVIF_BUILD_APPS=ON` (so it never builds `avifenc`/`avifdec`).
      3. Shallow-clones (or updates) AOMediaCodec/libavif into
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
      4. Copies avifenc(.exe) and its dependent DLLs/shared libraries to
         tools\avif\<rid>\ at the repo root, which is one of the locations
         Mige.Codecs.Avif's AvifEncLocator searches automatically.

    Licensing note: every native dependency built here (aom, libyuv,
    libjpeg-turbo, libpng, zlib) is permissively licensed (BSD/MIT/ISC/IJG/
    zlib-style) — unlike the HEIC/HEIF codec, there's no copyleft dependency
    to avoid, so this script builds both avifenc and avifdec, even though
    Mige.Codecs.Avif currently only wires up encoding.

.PARAMETER Ref
    git ref (branch/tag/commit) of AOMediaCodec/libavif to build. Defaults to
    "v1.4.2" (the version vcpkg's own libavif port currently pairs with the
    aom version installed below).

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
    [string]$Ref = "v1.4.2",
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
$installDir = Join-Path $repoRoot "tools\avif\$rid"
$exeName = if ($rid.StartsWith("win-")) { "avifenc.exe" } else { "avifenc" }
$installedExe = Join-Path $installDir $exeName

if ((Test-Path $installedExe) -and -not $Force) {
    Write-Host "avifenc already present at $installedExe (pass -Force to rebuild)."
    exit 0
}

if (-not (Get-Command git -ErrorAction SilentlyContinue)) {
    throw "'git' is required to fetch/build libavif but was not found on PATH."
}
if (-not $rid.StartsWith("win-") -and -not (Get-Command cmake -ErrorAction SilentlyContinue)) {
    throw "'cmake' is required to build libavif on this OS but was not found on PATH."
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

# --- 2. Use vcpkg (classic mode) to build aom + libyuv + libpng. ---
$vcpkgInstallRoot = Join-Path $repoRoot "build\vendor\vcpkg-installed"
Write-Host "Installing aom + libyuv + libpng via vcpkg ($vcpkgTriplet) ..."
& $vcpkgExe install "aom:$vcpkgTriplet" "libyuv:$vcpkgTriplet" "libpng:$vcpkgTriplet" `
    "--x-install-root=$vcpkgInstallRoot" --disable-metrics
if ($LASTEXITCODE -ne 0) { throw "vcpkg install failed with exit code $LASTEXITCODE" }

# --- 3. Clone (or update) AOMediaCodec/libavif and build avifenc directly. ---
$vendorDir = Join-Path $repoRoot "build\vendor\libavif"
if (Test-Path (Join-Path $vendorDir ".git")) {
    Write-Host "Updating existing libavif checkout at $vendorDir ..."
    git -C $vendorDir fetch --depth 1 origin $Ref
    git -C $vendorDir checkout -q FETCH_HEAD
} else {
    Write-Host "Cloning AOMediaCodec/libavif@$Ref into $vendorDir ..."
    New-Item -ItemType Directory -Path (Split-Path -Parent $vendorDir) -Force | Out-Null
    git clone --depth 1 --branch $Ref https://github.com/AOMediaCodec/libavif.git $vendorDir
}

$buildDir = Join-Path $vendorDir "build"
if ($Force -and (Test-Path $buildDir)) { Remove-Item $buildDir -Recurse -Force }
New-Item -ItemType Directory -Path $buildDir -Force | Out-Null

$cmakeArgs = @(
    "-DCMAKE_TOOLCHAIN_FILE=$vcpkgToolchain", "-DVCPKG_TARGET_TRIPLET=$vcpkgTriplet",
    "-DVCPKG_INSTALLED_DIR=$vcpkgInstallRoot",
    "-DCMAKE_BUILD_TYPE=Release",
    "-DBUILD_SHARED_LIBS=ON",
    "-DAVIF_BUILD_APPS=ON", "-DAVIF_BUILD_TESTS=OFF",
    "-DAVIF_CODEC_AOM=SYSTEM"
)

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

    $cmakeExe = (& $vcpkgExe fetch cmake | Select-Object -Last 1).Trim()
    $ninjaExe = (& $vcpkgExe fetch ninja | Select-Object -Last 1).Trim()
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
    cmake --build $buildDir --target avifenc --parallel
    if ($LASTEXITCODE -ne 0) { throw "cmake build failed with exit code $LASTEXITCODE" }
}

New-Item -ItemType Directory -Path $installDir -Force | Out-Null

$builtExe = Get-ChildItem -Path $buildDir -Recurse -Filter $exeName -File | Select-Object -First 1
if (-not $builtExe) { throw "Build succeeded but $exeName was not found under $buildDir." }
Copy-Item $builtExe.FullName $installedExe -Force

# Copy dependent shared libraries (libavif + vcpkg-built aom/libyuv/libpng/
# libjpeg-turbo/zlib) that sit alongside the binary or in vcpkg's installed
# bin\ dir.
$dllPattern = if ($rid.StartsWith("win-")) { "*.dll" } elseif ($rid.StartsWith("osx-")) { "*.dylib" } else { "*.so*" }
Get-ChildItem -Path $builtExe.DirectoryName -Filter $dllPattern -File -ErrorAction SilentlyContinue |
    ForEach-Object { Copy-Item $_.FullName (Join-Path $installDir $_.Name) -Force }

$vcpkgBinDir = Join-Path $vcpkgInstallRoot "$vcpkgTriplet\bin"
if (Test-Path $vcpkgBinDir) {
    Get-ChildItem -Path $vcpkgBinDir -Filter $dllPattern -File -ErrorAction SilentlyContinue |
        ForEach-Object { Copy-Item $_.FullName (Join-Path $installDir $_.Name) -Force }
}

Write-Host "avifenc installed to $installedExe"
