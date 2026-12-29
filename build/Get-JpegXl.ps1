#Requires -Version 5.1
<#
.SYNOPSIS
    Fetches and builds libjxl's cjxl encoder for Mige.Codecs.JpegXl.

.DESCRIPTION
    Checks out libjxl into build\vendor\libjxl, fetches the required submodules,
    builds the cjxl command-line tool, and copies cjxl, its runtime libraries,
    VERSION.txt (the sources built in) and licenses\ to tools\jpegxl\<rid>\.
    The native build is opt-in because it requires git, CMake, and a C++
    toolchain.

.PARAMETER Ref
    libjxl git ref. Defaults to the LibJxl ref in build\tool-versions.psd1.

.PARAMETER Force
    Reconfigure and rebuild even when cjxl already exists.
#>
[CmdletBinding()]
param(
    [string]$Ref = "",
    [switch]$Force
)

$ErrorActionPreference = "Stop"

. (Join-Path $PSScriptRoot "ToolBuild.ps1")
$source = Get-ToolVersion -Name LibJxl
if (-not $Ref) { $Ref = $source.Ref }

$repoRoot = Split-Path -Parent $PSScriptRoot
$rid = Get-MigeRid
$vendorDir = Join-Path $repoRoot "build\vendor\libjxl"
$buildDir = Join-Path $vendorDir "build"
$installDir = Join-Path $repoRoot "tools\jpegxl\$rid"
$exeName = if ($rid.StartsWith("win-")) { "cjxl.exe" } else { "cjxl" }
$installedExe = Join-Path $installDir $exeName

if (-not $Force -and (Test-ToolInstalled -InstalledExe $installedExe)) {
    Write-Host "cjxl already present at $installedExe (pass -Force to rebuild)."
    exit 0
}
Assert-BuildPath -RepoRoot $repoRoot

foreach ($tool in @("git", "cmake")) {
    if (-not (Get-Command $tool -ErrorAction SilentlyContinue)) {
        throw "'$tool' is required to fetch/build libjxl but was not found on PATH."
    }
}

Sync-Checkout -Url $source.Url -Ref $Ref -Directory $vendorDir

Write-Host "Fetching required libjxl submodules ..."
$submodules = @(
    "third_party/brotli",
    "third_party/highway",
    "third_party/lcms",
    "third_party/skcms"
)
git -C $vendorDir submodule update --init --depth 1 -- $submodules
if ($LASTEXITCODE -ne 0) { throw "libjxl submodule update failed with exit code $LASTEXITCODE" }

if (Test-Path $buildDir) {
    Remove-Item $buildDir -Recurse -Force
}
New-Item -ItemType Directory -Path $buildDir -Force | Out-Null

$cmakeArgs = @(
    "-DCMAKE_BUILD_TYPE=Release",
    "-DBUILD_SHARED_LIBS=ON",
    "-DBUILD_TESTING=OFF",
    "-DJPEGXL_ENABLE_TOOLS=ON",
    "-DJPEGXL_ENABLE_TESTS=OFF",
    "-DJPEGXL_ENABLE_BENCHMARK=OFF",
    "-DJPEGXL_ENABLE_EXAMPLES=OFF",
    "-DJPEGXL_ENABLE_MANPAGES=OFF",
    "-DJPEGXL_ENABLE_JNI=OFF",
    "-DJPEGXL_ENABLE_JPEGLI=OFF",
    "-DJPEGXL_ENABLE_VIEWERS=OFF",
    "-DJPEGXL_ENABLE_SJPEG=OFF",
    "-DJPEGXL_FORCE_SYSTEM_BROTLI=OFF",
    "-DJPEGXL_FORCE_SYSTEM_HWY=OFF"
) + @(Get-RunPathArguments -Rid $rid)
if (-not $rid.StartsWith("win-")) {
    # cjxl links whatever of these the system has installed; the tool's folder
    # must hold every library it needs, and mige only gives it PPM.
    $cmakeArgs += @(
        "-DCMAKE_DISABLE_FIND_PACKAGE_GIF=ON", "-DCMAKE_DISABLE_FIND_PACKAGE_JPEG=ON",
        "-DCMAKE_DISABLE_FIND_PACKAGE_PNG=ON",
        "-DJPEGXL_ENABLE_OPENEXR=OFF", "-DJPEGXL_ENABLE_TCMALLOC=OFF"
    )
}

if ($rid.StartsWith("win-")) {
    $vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
    if (-not (Test-Path $vswhere)) { throw "vswhere.exe not found; is Visual Studio installed?" }
    $vsInstall = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
    if (-not $vsInstall) { throw "No Visual Studio installation with the C++ workload was found." }
    $vcvars = Join-Path $vsInstall "VC\Auxiliary\Build\vcvars64.bat"
    if (-not (Test-Path $vcvars)) { throw "vcvars64.bat not found at $vcvars" }

    $vcpkg = Get-Command vcpkg -ErrorAction SilentlyContinue
    $vcpkgExe = if ($vcpkg) {
        $vcpkg.Source
    } elseif (Test-Path (Join-Path $repoRoot "build\vendor\vcpkg\vcpkg.exe")) {
        Join-Path $repoRoot "build\vendor\vcpkg\vcpkg.exe"
    }
    if ($vcpkgExe) {
        $cmakeExe = (& $vcpkgExe fetch cmake | Select-Object -Last 1).Trim()
        $ninjaExe = (& $vcpkgExe fetch ninja | Select-Object -Last 1).Trim()
        $ninjaDir = Split-Path -Parent $ninjaExe
    } else {
        $cmakeExe = (Get-Command cmake).Source
        $ninjaDir = Split-Path -Parent (Get-Command ninja -ErrorAction Stop).Source
    }

    $configure = "`"$cmakeExe`" -S `"$vendorDir`" -B `"$buildDir`" -G Ninja $($cmakeArgs -join ' ')"
    $build = "`"$cmakeExe`" --build `"$buildDir`" --target cjxl"
    & $env:ComSpec /c "set `"PATH=$ninjaDir;%PATH%`" && call `"$vcvars`" >nul && $configure"
    if ($LASTEXITCODE -ne 0) { throw "cmake configure failed with exit code $LASTEXITCODE" }
    & $env:ComSpec /c "set `"PATH=$ninjaDir;%PATH%`" && call `"$vcvars`" >nul && $build"
    if ($LASTEXITCODE -ne 0) { throw "cmake build failed with exit code $LASTEXITCODE" }
} else {
    cmake -S $vendorDir -B $buildDir @cmakeArgs
    if ($LASTEXITCODE -ne 0) { throw "cmake configure failed with exit code $LASTEXITCODE" }
    cmake --build $buildDir --target cjxl --parallel ([Environment]::ProcessorCount)
    if ($LASTEXITCODE -ne 0) { throw "cmake build failed with exit code $LASTEXITCODE" }
}

$builtExe = Get-ChildItem -Path $buildDir -Recurse -Filter $exeName -File | Select-Object -First 1
if (-not $builtExe) { throw "Build succeeded but $exeName was not found under $buildDir." }

Clear-InstallDir -InstallDir $installDir
Copy-Item $builtExe.FullName $installedExe -Force
Copy-SharedLibraries -From $buildDir -InstallDir $installDir
Write-ToolManifest -InstallDir $installDir -Refs @{ LibJxl = $Ref } -Sources @{
    LibJxl = @($vendorDir) + @($submodules | ForEach-Object { Join-Path $vendorDir $_ })
}

Write-Host "cjxl installed to $installedExe"
