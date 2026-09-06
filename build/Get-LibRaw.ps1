#Requires -Version 5.1
<#
.SYNOPSIS
    Fetches and builds LibRaw (https://www.libraw.org/) and installs the
    resulting `dcraw_emu` tool where Mige.Codecs.LibRaw's DcrawEmuLocator will
    find it.

.DESCRIPTION
    mige never bundles or vendors LibRaw's C++ source in-repo. This script is
    the one supported way to obtain a `dcraw_emu` binary for local development
    or CI:

      1. Shallow-clones (or updates) LibRaw/LibRaw into build\vendor\libraw
         (git-ignored — see .gitignore). LibRaw is a single self-contained
         repo with no required git submodules for a basic build.
      2. Builds only the `dcraw_emu` sample tool (and the `libraw` shared
         library it depends on) in Release:
           - On Windows: via the official `LibRaw.sln`/`dcraw_emu.vcxproj`
             using MSBuild from the newest installed Visual Studio (found via
             vswhere), overriding the pinned PlatformToolset/Windows SDK to
             whatever's actually installed. LibRaw ships no CMake build
             upstream (dropped in 2014) — the `.sln` is the official, tested
             Windows build path.
           - On Linux/macOS: via the official autotools build
             (`autoreconf --install && ./configure --enable-examples && make`).
      3. Copies dcraw_emu (and its dependent libraw shared library) to
         tools\libraw\<rid>\ at the repo root, which is one of the locations
         Mige.Codecs.LibRaw's DcrawEmuLocator searches automatically.

.PARAMETER Ref
    git ref (branch/tag/commit) of LibRaw/LibRaw to build. Defaults to "master".

.PARAMETER Force
    Re-clone/reconfigure/rebuild even if a dcraw_emu binary already exists.

.EXAMPLE
    build\Get-LibRaw.ps1
    # First run: clones + builds. Subsequent runs no-op unless -Force is passed.

.EXAMPLE
    dotnet build src\Mige.Codecs.LibRaw -p:FetchLibRaw=true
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
$vendorDir = Join-Path $repoRoot "build\vendor\libraw"
$rid = Get-Rid
$installDir = Join-Path $repoRoot "tools\libraw\$rid"
$exeName = if ($rid.StartsWith("win-")) { "dcraw_emu.exe" } else { "dcraw_emu" }
$installedExe = Join-Path $installDir $exeName

if ((Test-Path $installedExe) -and -not $Force) {
    Write-Host "dcraw_emu already present at $installedExe (pass -Force to rebuild)."
    exit 0
}

if (-not (Get-Command git -ErrorAction SilentlyContinue)) {
    throw "'git' is required to fetch LibRaw but was not found on PATH."
}

# 1. Clone or update LibRaw/LibRaw.
if (Test-Path (Join-Path $vendorDir ".git")) {
    Write-Host "Updating existing LibRaw checkout at $vendorDir ..."
    git -C $vendorDir fetch --depth 1 origin $Ref
    git -C $vendorDir checkout -q FETCH_HEAD
} else {
    Write-Host "Cloning LibRaw/LibRaw@$Ref into $vendorDir ..."
    New-Item -ItemType Directory -Path (Split-Path -Parent $vendorDir) -Force | Out-Null
    git clone --depth 1 --branch $Ref https://github.com/LibRaw/LibRaw.git $vendorDir
}

New-Item -ItemType Directory -Path $installDir -Force | Out-Null

if ($rid.StartsWith("win-")) {
    # LibRaw ships no CMake build upstream (CMake support was dropped in
    # 2014) — the official, tested Windows build path is the checked-in
    # LibRaw.sln/buildfiles\*.vcxproj, built directly with MSBuild. The
    # vcxproj files pin PlatformToolset=v142 and an exact Windows SDK version
    # that may not be installed; both are overridden below to whatever the
    # newest installed Visual Studio actually has.
    $vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
    if (-not (Test-Path $vswhere)) { throw "vswhere.exe not found; is Visual Studio installed?" }
    $vsInstall = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
    if (-not $vsInstall) { throw "No Visual Studio installation with the C++ (VC.Tools.x86.x64) workload was found." }

    $msbuild = Join-Path $vsInstall "MSBuild\Current\Bin\MSBuild.exe"
    if (-not (Test-Path $msbuild)) { throw "MSBuild.exe not found under $vsInstall." }

    $toolsetDir = Get-ChildItem (Join-Path $vsInstall "VC\Tools\MSVC") -Directory -ErrorAction SilentlyContinue |
        Sort-Object Name -Descending | Select-Object -First 1
    if (-not $toolsetDir) { throw "No MSVC toolset found under $vsInstall\VC\Tools\MSVC." }
    # The PlatformToolset moniker (v142/v143/v145/...) isn't derivable from the
    # MSVC compiler version alone — Microsoft has kept the same moniker across
    # many compiler minor updates, then introduced new ones for newer VS major
    # versions. Ask MSBuild itself: each MSBuild\Microsoft\VC\v<ver> directory
    # ships a Platforms\x64\PlatformToolsets\<moniker> folder naming the
    # toolset(s) it supports. Use the newest VC directory's moniker.
    $vcDir = Get-ChildItem (Join-Path $vsInstall "MSBuild\Microsoft\VC") -Directory -ErrorAction SilentlyContinue |
        Sort-Object Name -Descending | Select-Object -First 1
    if (-not $vcDir) { throw "No MSBuild\Microsoft\VC\v<ver> directory found under $vsInstall." }
    $platformToolsetDir = Get-ChildItem (Join-Path $vcDir.FullName "Platforms\x64\PlatformToolsets") -Directory -ErrorAction SilentlyContinue |
        Sort-Object Name -Descending | Select-Object -First 1
    if (-not $platformToolsetDir) { throw "No PlatformToolsets found under $($vcDir.FullName)\Platforms\x64\PlatformToolsets." }
    $platformToolset = $platformToolsetDir.Name

    $sdkDir = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\Include" -Directory -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -match '^10\.' } | Sort-Object Name -Descending | Select-Object -First 1
    if (-not $sdkDir) { throw "No Windows 10 SDK found under Windows Kits\10\Include." }
    $windowsSdkVersion = $sdkDir.Name

    Write-Host "Building dcraw_emu (MSBuild, PlatformToolset=$platformToolset, WindowsTargetPlatformVersion=$windowsSdkVersion) ..."
    & $msbuild (Join-Path $vendorDir "LibRaw.sln") `
        /t:dcraw_emu /p:Configuration=Release /p:Platform=x64 `
        /p:PlatformToolset=$platformToolset /p:WindowsTargetPlatformVersion=$windowsSdkVersion `
        /nologo /v:minimal
    if ($LASTEXITCODE -ne 0) { throw "MSBuild build failed with exit code $LASTEXITCODE" }

    $outDir = Join-Path $vendorDir "buildfiles\release-x86_64"
    Copy-Item (Join-Path $outDir "dcraw_emu.exe") (Join-Path $installDir "dcraw_emu.exe") -Force
    Copy-Item (Join-Path $outDir "libraw.dll") (Join-Path $installDir "libraw.dll") -Force
} else {
    foreach ($tool in @("autoreconf", "make")) {
        if (-not (Get-Command $tool -ErrorAction SilentlyContinue)) {
            throw "'$tool' is required to build LibRaw from source on this OS but was not found on PATH."
        }
    }

    Write-Host "Configuring LibRaw (autotools) ..."
    Push-Location $vendorDir
    try {
        autoreconf --install
        ./configure --enable-examples --disable-static
        if ($LASTEXITCODE -ne 0) { throw "configure failed with exit code $LASTEXITCODE" }

        Write-Host "Building dcraw_emu (Release) ..."
        make "bin/dcraw_emu"
        if ($LASTEXITCODE -ne 0) { throw "make failed with exit code $LASTEXITCODE" }
    } finally {
        Pop-Location
    }

    # libtool may leave the real binary under bin/.libs/ with a small wrapper
    # script at bin/dcraw_emu — pick the largest match, which is the real one.
    $built = Get-ChildItem -Path (Join-Path $vendorDir "bin") -Recurse -Filter "dcraw_emu" -File |
        Sort-Object Length -Descending | Select-Object -First 1
    if (-not $built) { throw "Build succeeded but dcraw_emu was not found under $vendorDir\bin." }
    Copy-Item $built.FullName (Join-Path $installDir "dcraw_emu") -Force

    $sharedLibs = Get-ChildItem -Path (Join-Path $vendorDir "lib") -Recurse -Include "libraw.so*", "libraw*.dylib" -File `
        -ErrorAction SilentlyContinue
    foreach ($lib in $sharedLibs) {
        Copy-Item $lib.FullName (Join-Path $installDir $lib.Name) -Force
    }
}

Write-Host "dcraw_emu installed to $installedExe"
