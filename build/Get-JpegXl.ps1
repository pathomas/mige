#Requires -Version 5.1
<#
.SYNOPSIS
    Fetches and builds libjxl's cjxl encoder for Mige.Codecs.JpegXl.

.DESCRIPTION
    Clones libjxl into build\vendor\libjxl, fetches the required submodules,
    builds the cjxl command-line tool, and copies cjxl plus its runtime
    libraries to tools\jpegxl\<rid>\. The native build is opt-in because it
    requires git, CMake, and a C++ toolchain.

.PARAMETER Ref
    libjxl git ref. Defaults to the stable 0.11.2 release.

.PARAMETER Force
    Reconfigure and rebuild even when cjxl already exists.
#>
[CmdletBinding()]
param(
    [string]$Ref = "v0.11.2",
    [switch]$Force
)

$ErrorActionPreference = "Stop"

function Get-Rid {
    if ($IsWindows -or $null -eq $IsWindows) {
        return "win-" + $(if ([Environment]::Is64BitOperatingSystem) { "x64" } else { "x86" })
    }
    if ($IsMacOS) { return "osx-" + [Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture.ToString().ToLowerInvariant() }
    return "linux-" + [Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture.ToString().ToLowerInvariant()
}

$repoRoot = Split-Path -Parent $PSScriptRoot
$rid = Get-Rid
$vendorDir = Join-Path $repoRoot "build\vendor\libjxl"
$buildDir = Join-Path $vendorDir "build"
$installDir = Join-Path $repoRoot "tools\jpegxl\$rid"
$exeName = if ($rid.StartsWith("win-")) { "cjxl.exe" } else { "cjxl" }
$installedExe = Join-Path $installDir $exeName

if ((Test-Path $installedExe) -and -not $Force) {
    Write-Host "cjxl already present at $installedExe (pass -Force to rebuild)."
    exit 0
}

foreach ($tool in @("git", "cmake")) {
    if (-not (Get-Command $tool -ErrorAction SilentlyContinue)) {
        throw "'$tool' is required to fetch/build libjxl but was not found on PATH."
    }
}

if (Test-Path (Join-Path $vendorDir ".git")) {
    Write-Host "Updating existing libjxl checkout at $vendorDir ..."
    git -C $vendorDir fetch --depth 1 origin $Ref
    git -C $vendorDir checkout -q FETCH_HEAD
} else {
    Write-Host "Cloning libjxl@$Ref into $vendorDir ..."
    New-Item -ItemType Directory -Path (Split-Path -Parent $vendorDir) -Force | Out-Null
    git clone --depth 1 --branch $Ref https://github.com/libjxl/libjxl.git $vendorDir
}

Write-Host "Fetching required libjxl submodules ..."
$submodules = @(
    "third_party/brotli",
    "third_party/highway",
    "third_party/lcms",
    "third_party/skcms"
)
git -C $vendorDir submodule update --init --depth 1 -- $submodules
if ($LASTEXITCODE -ne 0) { throw "libjxl submodule update failed with exit code $LASTEXITCODE" }

if ($Force -and (Test-Path $buildDir)) {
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
)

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
    cmake --build $buildDir --target cjxl --parallel
    if ($LASTEXITCODE -ne 0) { throw "cmake build failed with exit code $LASTEXITCODE" }
}

$builtExe = Get-ChildItem -Path $buildDir -Recurse -Filter $exeName -File | Select-Object -First 1
if (-not $builtExe) { throw "Build succeeded but $exeName was not found under $buildDir." }

New-Item -ItemType Directory -Path $installDir -Force | Out-Null
Copy-Item $builtExe.FullName $installedExe -Force

$libraryPattern = if ($rid.StartsWith("win-")) { "*.dll" } elseif ($rid.StartsWith("osx-")) { "*.dylib" } else { "*.so*" }
Get-ChildItem -Path $buildDir -Recurse -Filter $libraryPattern -File -ErrorAction SilentlyContinue |
    ForEach-Object { Copy-Item $_.FullName (Join-Path $installDir $_.Name) -Force }

Write-Host "cjxl installed to $installedExe"
