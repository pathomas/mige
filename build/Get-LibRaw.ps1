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

      1. Shallow-fetches (or updates) LibRaw/LibRaw into build\vendor\libraw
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
             (`autoreconf --install && ./configure --enable-examples && make`),
             without the optional system libraries (libjpeg, zlib, lcms2,
             OpenMP), which the Windows build does not use either. The run path
             is then set to the tool's own folder, with patchelf on Linux and
             install_name_tool on macOS.
      3. Copies dcraw_emu, its dependent libraw shared library, VERSION.txt (the
         sources built in) and licenses\ to tools\libraw\<rid>\ at the repo root,
         which is one of the locations
         Mige.Codecs.LibRaw's DcrawEmuLocator searches automatically.

.PARAMETER Ref
    git ref (branch/tag/commit) of LibRaw/LibRaw to build. Defaults to the
    LibRaw ref in build\tool-versions.psd1.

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
    [string]$Ref = "",
    [switch]$Force
)

$ErrorActionPreference = "Stop"

. (Join-Path $PSScriptRoot "ToolBuild.ps1")
$source = Get-ToolVersion -Name LibRaw
if (-not $Ref) { $Ref = $source.Ref }

$repoRoot = Split-Path -Parent $PSScriptRoot
$vendorDir = Join-Path $repoRoot "build\vendor\libraw"
$rid = Get-MigeRid
$installDir = Join-Path $repoRoot "tools\libraw\$rid"
$exeName = if ($rid.StartsWith("win-")) { "dcraw_emu.exe" } else { "dcraw_emu" }
$installedExe = Join-Path $installDir $exeName

if (-not $Force -and (Test-ToolInstalled -InstalledExe $installedExe)) {
    Write-Host "dcraw_emu already present at $installedExe (pass -Force to rebuild)."
    exit 0
}
Assert-BuildPath -RepoRoot $repoRoot

if (-not (Get-Command git -ErrorAction SilentlyContinue)) {
    throw "'git' is required to fetch LibRaw but was not found on PATH."
}

# 1. Check out LibRaw/LibRaw.
Sync-Checkout -Url $source.Url -Ref $Ref -Directory $vendorDir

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
    $builtFiles = @("dcraw_emu.exe", "libraw.dll") | ForEach-Object { Join-Path $outDir $_ }
    foreach ($file in $builtFiles) {
        if (-not (Test-Path $file)) { throw "Build succeeded but $file was not found." }
    }
    Clear-InstallDir -InstallDir $installDir
    Copy-Item $builtFiles $installDir -Force
} else {
    $onMac = $rid.StartsWith("osx-")
    $runPathTools = if ($onMac) { @("otool", "install_name_tool", "codesign") } else { @("patchelf") }
    foreach ($tool in @("autoreconf", "make") + $runPathTools) {
        if (-not (Get-Command $tool -ErrorAction SilentlyContinue)) {
            throw "'$tool' is required to build LibRaw from source on this OS but was not found on PATH."
        }
    }

    Write-Host "Configuring LibRaw (autotools) ..."
    Push-Location $vendorDir
    try {
        autoreconf --install
        if ($LASTEXITCODE -ne 0) { throw "autoreconf failed with exit code $LASTEXITCODE" }
        # As in the Windows build, none of the optional libraries: they would
        # have to be installed on every machine that runs the tool.
        $configureArgs = @(
            "--enable-examples", "--disable-static",
            "--disable-jpeg", "--disable-zlib", "--disable-lcms", "--disable-openmp"
        )
        # Room in the file header for the run path that install_name_tool adds.
        if ($onMac) { $configureArgs += "LDFLAGS=-Wl,-headerpad_max_install_names" }
        ./configure @configureArgs
        if ($LASTEXITCODE -ne 0) { throw "configure failed with exit code $LASTEXITCODE" }

        # A library of an earlier ref can have another version in its name; left
        # in lib/.libs, it would be copied along.
        make clean
        if ($LASTEXITCODE -ne 0) { throw "make clean failed with exit code $LASTEXITCODE" }
        foreach ($oldOutput in @("lib/.libs", "bin/.libs")) {
            if (Test-Path $oldOutput) { Remove-Item $oldOutput -Recurse -Force }
        }

        Write-Host "Building dcraw_emu (Release) ..."
        make "bin/dcraw_emu"
        if ($LASTEXITCODE -ne 0) { throw "make failed with exit code $LASTEXITCODE" }
    } finally {
        Pop-Location
    }

    # libtool leaves the real binary under bin/.libs/ (hidden, hence -Force) with
    # a small wrapper script at bin/dcraw_emu: the largest match is the real one.
    $built = Get-ChildItem -Path (Join-Path $vendorDir "bin") -Recurse -Filter "dcraw_emu" -File -Force |
        Sort-Object Length -Descending | Select-Object -First 1
    if (-not $built) { throw "Build succeeded but dcraw_emu was not found under $vendorDir\bin." }

    Clear-InstallDir -InstallDir $installDir
    Copy-Item $built.FullName $installedExe -Force
    Copy-SharedLibraries -From (Join-Path $vendorDir "lib") -InstallDir $installDir
    $libraries = @(Get-ChildItem -LiteralPath $installDir -File | Where-Object { $_.Name -like "libraw*" })
    if (-not $libraries) { throw "Build succeeded but no libraw library was found under $vendorDir\lib." }

    # Make the tool look for libraw in its own folder.
    if ($onMac) {
        install_name_tool -add_rpath "@loader_path" $installedExe
        if ($LASTEXITCODE -ne 0) { throw "install_name_tool -add_rpath failed with exit code $LASTEXITCODE" }
        foreach ($library in $libraries) {
            # The absolute path it would be installed to, also recorded in the tool.
            $installName = "$(otool -D $library.FullName | Select-Object -Last 1)".Trim()
            $newName = "@rpath/$(Split-Path -Leaf $installName)"
            install_name_tool -id $newName $library.FullName
            if ($LASTEXITCODE -ne 0) { throw "install_name_tool -id failed with exit code $LASTEXITCODE" }
            install_name_tool -change $installName $newName $installedExe
            if ($LASTEXITCODE -ne 0) { throw "install_name_tool -change failed with exit code $LASTEXITCODE" }
        }
        # The edits above invalidate the signatures, and arm64 runs signed code only.
        foreach ($file in @($libraries.FullName) + $installedExe) {
            codesign --force -s - $file
            if ($LASTEXITCODE -ne 0) { throw "codesign of $file failed with exit code $LASTEXITCODE" }
        }
    } else {
        patchelf --set-rpath '$ORIGIN' $installedExe
        if ($LASTEXITCODE -ne 0) { throw "patchelf failed with exit code $LASTEXITCODE" }
    }
}

Write-ToolManifest -InstallDir $installDir -Refs @{ LibRaw = $Ref } -Sources @{ LibRaw = $vendorDir }

Write-Host "dcraw_emu installed to $installedExe"
