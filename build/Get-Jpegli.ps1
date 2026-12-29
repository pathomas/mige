#Requires -Version 5.1
<#
.SYNOPSIS
    Fetches and builds Google's jpegli (https://github.com/google/jpegli) and
    installs the resulting `cjpegli` tool where Mige.Codecs.Jpegli's
    CjpegliLocator will find it.

.DESCRIPTION
    mige never bundles or vendors jpegli's C++ source in-repo. This script is
    the one supported way to obtain a `cjpegli` binary for local development
    or CI:

      1. Shallow-fetches (or updates) google/jpegli into build\vendor\jpegli
         (git-ignored — see .gitignore), plus just the git submodules jpegli's
         CMake build needs (highway, lcms, skcms; sjpeg is explicitly disabled
         below so its submodule isn't required).
      2. Configures and builds only the `cjpegli` CMake target in Release,
         statically linked (no extra runtime DLLs to distribute), with the
         optional extras (tools/tests/benchmarks/other formats) mige doesn't
         need turned off to keep the build fast and dependency-light.
      3. Copies the resulting executable, VERSION.txt (the sources built in)
         and licenses\ to tools\jpegli\<rid>\ at the repo
         root, which is one of the locations
         Mige.Codecs.Jpegli's CjpegliLocator searches automatically.

.PARAMETER Ref
    git ref (branch/tag/commit) of google/jpegli to build. Defaults to the
    Jpegli ref in build\tool-versions.psd1.

.PARAMETER Force
    Re-clone/reconfigure/rebuild even if a cjpegli binary already exists.

.EXAMPLE
    build\Get-Jpegli.ps1
    # First run: clones + builds. Subsequent runs no-op unless -Force is passed.

.EXAMPLE
    dotnet build src\Mige.Codecs.Jpegli -p:FetchJpegli=true
    # Runs this script as an opt-in MSBuild step before the project builds.
#>
[CmdletBinding()]
param(
    [string]$Ref = "",
    [switch]$Force
)

$ErrorActionPreference = "Stop"

. (Join-Path $PSScriptRoot "ToolBuild.ps1")
$source = Get-ToolVersion -Name Jpegli
if (-not $Ref) { $Ref = $source.Ref }

$repoRoot = Split-Path -Parent $PSScriptRoot
$vendorDir = Join-Path $repoRoot "build\vendor\jpegli"
$buildDir = Join-Path $vendorDir "build"
$rid = Get-MigeRid
$installDir = Join-Path $repoRoot "tools\jpegli\$rid"
$exeName = if ($rid.StartsWith("win-")) { "cjpegli.exe" } else { "cjpegli" }
$installedExe = Join-Path $installDir $exeName

if (-not $Force -and (Test-ToolInstalled -InstalledExe $installedExe)) {
    Write-Host "cjpegli already present at $installedExe (pass -Force to rebuild)."
    exit 0
}
Assert-BuildPath -RepoRoot $repoRoot

foreach ($tool in @("git", "cmake")) {
    if (-not (Get-Command $tool -ErrorAction SilentlyContinue)) {
        throw "'$tool' is required to fetch/build jpegli but was not found on PATH."
    }
}

# 1. Check out google/jpegli.
Sync-Checkout -Url $source.Url -Ref $Ref -Directory $vendorDir

# 2. Fetch just the submodules the CMake build actually needs for a
#    tools-only (cjpegli/djpegli), no-extra-formats build: highway (SIMD),
#    lcms + skcms (color management — the build picks whichever it needs),
#    and libjpeg-turbo (jpegli generates its libjpeg62-ABI-compatible headers
#    from libjpeg-turbo's templates even when not building the libjpeg.so
#    shim itself).
Write-Host "Fetching required submodules (highway, lcms, skcms, libjpeg-turbo) ..."
$submodules = @(
    "third_party/highway",
    "third_party/lcms",
    "third_party/skcms",
    "third_party/libjpeg-turbo"
)
git -C $vendorDir submodule update --init --depth 1 -- $submodules
if ($LASTEXITCODE -ne 0) { throw "jpegli submodule update failed with exit code $LASTEXITCODE" }

# 3. Configure and build just the cjpegli target, Release, statically linked.
if (Test-Path $buildDir) { Remove-Item $buildDir -Recurse -Force }
$cmakeArgs = @(
    "-DCMAKE_BUILD_TYPE=Release",
    "-DBUILD_TESTING=OFF",
    "-DJPEGLI_STATIC=ON",
    "-DJPEGLI_ENABLE_TOOLS=ON",
    "-DJPEGLI_ENABLE_DEVTOOLS=OFF",
    "-DJPEGLI_ENABLE_BENCHMARK=OFF",
    "-DJPEGLI_ENABLE_FUZZERS=OFF",
    "-DJPEGLI_ENABLE_JNI=OFF",
    "-DJPEGLI_ENABLE_OPENEXR=OFF",
    "-DJPEGLI_ENABLE_SJPEG=OFF",
    "-DJPEGLI_ENABLE_DOXYGEN=OFF",
    "-DJPEGLI_ENABLE_MANPAGES=OFF",
    "-DJPEGLI_ENABLE_JPEGLI_LIBJPEG=OFF"
)
if (-not $rid.StartsWith("win-")) {
    # cjpegli links whatever of these the system has installed; it must not
    # need a library that is not in its folder, and mige only gives it PPM.
    $cmakeArgs += @(
        "-DCMAKE_DISABLE_FIND_PACKAGE_GIF=ON", "-DCMAKE_DISABLE_FIND_PACKAGE_JPEG=ON",
        "-DCMAKE_DISABLE_FIND_PACKAGE_PNG=ON", "-DJPEGLI_ENABLE_TCMALLOC=OFF"
    )
}

if ($rid.StartsWith("win-")) {
    # MSVC has no CLI on PATH by default, and CMake's "Visual Studio" generator
    # names/support vary a lot by installed CMake version — instead, drive
    # everything (env setup, configure, build) through a single cmd.exe
    # session using vswhere to find VS2022's own bundled CMake+Ninja, which
    # are known-good versions and avoid a separate CMake/Ninja install.
    $vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
    if (-not (Test-Path $vswhere)) { throw "vswhere.exe not found; is Visual Studio installed?" }
    $vsInstall = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
    if (-not $vsInstall) { throw "No Visual Studio installation with the C++ (VC.Tools.x86.x64) workload was found." }

    $bundledCMake = Join-Path $vsInstall "Common7\IDE\CommonExtensions\Microsoft\CMake\CMake\bin\cmake.exe"
    $bundledNinjaDir = Join-Path $vsInstall "Common7\IDE\CommonExtensions\Microsoft\CMake\Ninja"
    $cmakeExe = if (Test-Path $bundledCMake) { $bundledCMake } else { "cmake" }
    $vcvars = Join-Path $vsInstall "VC\Auxiliary\Build\$(if ($rid.EndsWith('x64')) { 'vcvars64.bat' } else { 'vcvars32.bat' })"
    if (-not (Test-Path $vcvars)) { throw "vcvars script not found at $vcvars" }

    $configureCmd = "`"$cmakeExe`" -S `"$vendorDir`" -B `"$buildDir`" -G Ninja $($cmakeArgs -join ' ')"
    $buildCmd = "`"$cmakeExe`" --build `"$buildDir`" --target cjpegli"

    Write-Host "Configuring jpegli (CMake + Ninja, MSVC) ..."
    & $env:ComSpec /c "set `"PATH=$bundledNinjaDir;%PATH%`" && call `"$vcvars`" >nul && $configureCmd"
    if ($LASTEXITCODE -ne 0) { throw "cmake configure failed with exit code $LASTEXITCODE" }

    Write-Host "Building cjpegli (Release) ..."
    & $env:ComSpec /c "set `"PATH=$bundledNinjaDir;%PATH%`" && call `"$vcvars`" >nul && $buildCmd"
    if ($LASTEXITCODE -ne 0) { throw "cmake build failed with exit code $LASTEXITCODE" }
} else {
    Write-Host "Configuring jpegli (CMake) ..."
    cmake -S $vendorDir -B $buildDir @cmakeArgs
    if ($LASTEXITCODE -ne 0) { throw "cmake configure failed with exit code $LASTEXITCODE" }

    Write-Host "Building cjpegli (Release) ..."
    cmake --build $buildDir --target cjpegli --parallel ([Environment]::ProcessorCount)
    if ($LASTEXITCODE -ne 0) { throw "cmake build failed with exit code $LASTEXITCODE" }
}

# 4. Install: copy the built binary and its manifest to <repoRoot>\tools\jpegli\<rid>\.
$built = Get-ChildItem -Path $buildDir -Recurse -Filter $exeName -File | Select-Object -First 1
if (-not $built) { throw "Build succeeded but $exeName was not found under $buildDir." }

Clear-InstallDir -InstallDir $installDir
Copy-Item $built.FullName $installedExe -Force
Write-ToolManifest -InstallDir $installDir -Refs @{ Jpegli = $Ref } -Sources @{
    Jpegli = @($vendorDir) + @($submodules | ForEach-Object { Join-Path $vendorDir $_ })
}
Write-Host "cjpegli installed to $installedExe"
