#Requires -Version 5.1
# Helpers shared by the build\Get-*.ps1 scripts, which dot-source this file.
# Must work in Windows PowerShell 5.1 and PowerShell 7.

function Get-MigeRid {
    if ($IsWindows -or $null -eq $IsWindows) {
        $arch = if ([System.Environment]::Is64BitOperatingSystem) { "x64" } else { "x86" }
        return "win-$arch"
    } elseif ($IsMacOS) {
        return "osx-$([System.Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture.ToString().ToLowerInvariant())"
    } else {
        return "linux-$([System.Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture.ToString().ToLowerInvariant())"
    }
}

# Refuses a repository path that the native builds cannot work in: outside
# Windows, LibRaw's autotools build does not support a space, nor do the linker
# arguments of the CMake builds.
function Assert-BuildPath {
    param([Parameter(Mandatory)][string]$RepoRoot)

    if (-not (Get-MigeRid).StartsWith("win-") -and $RepoRoot -match '\s') {
        throw "The path of the repository has a space ($RepoRoot); the native builds do not work there."
    }
}

# The entry (Url, Ref) of tool-versions.psd1 with the given key.
function Get-ToolVersion {
    param([Parameter(Mandatory)][string]$Name)

    # Not Import-PowerShellDataFile: Windows PowerShell 5.1 cannot load it when
    # it inherits PSModulePath from pwsh (pwsh -> MSBuild -> cmd -> powershell).
    $data = [scriptblock]::Create((Get-Content -Raw (Join-Path $PSScriptRoot "tool-versions.psd1")))
    # Throws if the file holds anything but data: no commands, no variables.
    $data.CheckRestrictedLanguage([string[]]@(), [string[]]@(), $false)
    $versions = & $data
    if (-not $versions.ContainsKey($Name)) { throw "No entry '$Name' in tool-versions.psd1." }
    return $versions[$Name]
}

# Throws unless the directory is the top of its own git work tree. Without one,
# "git -C" works on the enclosing repository, which here is mige itself.
function Assert-OwnRepository {
    param([Parameter(Mandatory)][string]$Directory)

    # The path from the top of the work tree to the directory: empty at the top.
    $prefix = git -C $Directory rev-parse --show-prefix
    if ($LASTEXITCODE -ne 0 -or $prefix) {
        throw "$Directory is not a git repository of its own; delete it and run the script again."
    }
}

# Makes or updates a shallow checkout of a tag or a commit (git clone --branch
# does not take a commit).
function Sync-Checkout {
    param(
        [Parameter(Mandatory)][string]$Url,
        [Parameter(Mandatory)][string]$Ref,
        [Parameter(Mandatory)][string]$Directory
    )

    if (-not (Test-Path (Join-Path $Directory ".git"))) {
        git init -q $Directory | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "git init of $Directory failed with exit code $LASTEXITCODE" }
    }
    Assert-OwnRepository -Directory $Directory

    # Relative submodule URLs resolve against origin, as after a clone. Set on
    # every run: an interrupted first run or a changed URL is repaired.
    if (@(git -C $Directory remote) -notcontains "origin") {
        git -C $Directory remote add origin $Url | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "git remote add in $Directory failed with exit code $LASTEXITCODE" }
    } elseif ((git -C $Directory config --get remote.origin.url) -cne $Url) {
        git -C $Directory remote set-url origin $Url | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "git remote set-url in $Directory failed with exit code $LASTEXITCODE" }
    }

    Write-Host "Checking out $Url@$Ref in $Directory ..."
    git -C $Directory fetch --depth 1 $Url $Ref | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "git fetch of $Url@$Ref failed with exit code $LASTEXITCODE" }
    git -C $Directory checkout -q FETCH_HEAD | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "git checkout of $Url@$Ref in $Directory failed with exit code $LASTEXITCODE" }
}

# The vendored vcpkg at its pinned ref, bootstrapped. A vcpkg on PATH is not
# used: its version is whatever the machine carries.
function Get-PinnedVcpkg {
    param(
        [Parameter(Mandatory)][string]$RepoRoot,
        [bool]$Force
    )

    $onWindows = (Get-MigeRid).StartsWith("win-")
    $vcpkgDir = Join-Path $RepoRoot "build\vendor\vcpkg"
    $source = Get-ToolVersion -Name Vcpkg
    Sync-Checkout -Url $source.Url -Ref $source.Ref -Directory $vcpkgDir

    $exe = Join-Path $vcpkgDir $(if ($onWindows) { "vcpkg.exe" } else { "vcpkg" })
    if (-not (Test-Path $exe) -or $Force) {
        Write-Host "Bootstrapping vcpkg ..."
        $bootstrap = Join-Path $vcpkgDir $(if ($onWindows) { "bootstrap-vcpkg.bat" } else { "bootstrap-vcpkg.sh" })
        & $bootstrap -disableMetrics | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "vcpkg bootstrap failed with exit code $LASTEXITCODE" }
    }

    $toolchain = Join-Path $vcpkgDir "scripts\buildsystems\vcpkg.cmake"
    if (-not (Test-Path $toolchain)) { throw "vcpkg toolchain file not found at $toolchain" }

    return [pscustomobject]@{ Exe = $exe; Toolchain = $toolchain }
}

# The vcpkg triplet for a RID, with shared libraries on every system. The plain
# Linux and macOS triplets (x64-linux, arm64-osx) are static.
function Get-VcpkgTriplet {
    param([Parameter(Mandatory)][string]$Rid)

    switch ($Rid) {
        "win-x64"     { return "x64-windows" }
        "linux-x64"   { return "x64-linux-dynamic" }
        "linux-arm64" { return "arm64-linux-dynamic" }
        "osx-arm64"   { return "arm64-osx-dynamic" }
        "osx-x64"     { return "x64-osx-dynamic" }
    }
    throw "No vcpkg triplet is known for '$Rid'."
}

# CMake arguments that make the built files look for shared libraries in their
# own folder. None on Windows, which does so anyway. LibraryDir is the folder
# with the libraries that a library of the build itself links to: the Linux
# linker looks for those too, and the run path does not lead it there.
function Get-RunPathArguments {
    param(
        [Parameter(Mandatory)][string]$Rid,
        [string]$LibraryDir = ""
    )

    if ($Rid.StartsWith("linux-")) {
        $arguments = @("-DCMAKE_BUILD_WITH_INSTALL_RPATH=ON", '-DCMAKE_INSTALL_RPATH=$ORIGIN')
        if ($LibraryDir) { $arguments += "-DCMAKE_EXE_LINKER_FLAGS_INIT=-Wl,-rpath-link,$LibraryDir" }
        return $arguments
    } elseif ($Rid.StartsWith("osx-")) {
        return @("-DCMAKE_BUILD_WITH_INSTALL_RPATH=ON", "-DCMAKE_INSTALL_RPATH=@loader_path", "-DCMAKE_MACOSX_RPATH=ON")
    }
}

# True when the tool's folder is complete: Write-ToolManifest writes VERSION.txt
# last, so an executable without it is left from an install that failed (or from
# a script that did not write one yet).
function Test-ToolInstalled {
    param([Parameter(Mandatory)][string]$InstalledExe)

    if (-not (Test-Path -LiteralPath $InstalledExe)) { return $false }
    if (Test-Path -LiteralPath (Join-Path (Split-Path -Parent $InstalledExe) "VERSION.txt")) { return $true }
    Write-Host "$InstalledExe exists without a VERSION.txt beside it, so its install is incomplete; building it again."
    return $false
}

# Makes the folder of a tool, or empties it, so that no file of an earlier build
# stays. Call it only after the new build has succeeded.
function Clear-InstallDir {
    param([Parameter(Mandatory)][string]$InstallDir)

    if (Test-Path -LiteralPath $InstallDir) {
        # First, so that a folder that is emptied only in part is not complete.
        $versionFile = Join-Path $InstallDir "VERSION.txt"
        if (Test-Path -LiteralPath $versionFile) { Remove-Item -LiteralPath $versionFile -Force }
        Get-ChildItem -LiteralPath $InstallDir -Force | Remove-Item -Recurse -Force
    } else {
        New-Item -ItemType Directory -Path $InstallDir -Force | Out-Null
    }
}

# The name under which the loader asks for a shared library, which the library
# records itself: the SONAME on Linux, the install name on macOS. The name of
# the file when it records none, and on Windows.
function Get-LibraryName {
    param([Parameter(Mandatory)][string]$Path)

    $rid = Get-MigeRid
    if ($rid.StartsWith("linux-")) {
        $lines = @(readelf -d $Path)
        if ($LASTEXITCODE -ne 0) { throw "readelf -d failed for $Path" }
        foreach ($line in $lines) {
            if ($line -match '\(SONAME\).*\[(.+)\]') { return $Matches[1] }
        }
    } elseif ($rid.StartsWith("osx-")) {
        # The first line is the path of the file itself.
        $lines = @(otool -D $Path)
        if ($LASTEXITCODE -ne 0) { throw "otool -D failed for $Path" }
        if ($lines.Count -gt 1) { return Split-Path -Leaf $lines[-1].Trim() }
    }
    return Split-Path -Leaf $Path
}

# Copies every shared library in or below the given folders into InstallDir,
# once each. Outside Windows a build leaves a library under several names, one
# file and symbolic links to it (libaom.so, libaom.so.3, libaom.so.3.15.0); only
# the name the loader asks for is kept, as a file.
function Copy-SharedLibraries {
    param(
        [Parameter(Mandatory)][string[]]$From,
        [Parameter(Mandatory)][string]$InstallDir
    )

    $rid = Get-MigeRid
    $pattern = if ($rid.StartsWith("win-")) { '\.dll$' } elseif ($rid.StartsWith("osx-")) { '\.dylib$' } else { '\.so(\.\d+)*$' }
    foreach ($directory in $From) {
        # -Force: libtool builds into .libs, which counts as hidden.
        Get-ChildItem -LiteralPath $directory -Recurse -File -Force |
            Where-Object { $_.Name -match $pattern } |
            ForEach-Object {
                $name = Get-LibraryName -Path $_.FullName
                $target = Join-Path $InstallDir $name
                # The link of that name wins: it leads to the newest build when
                # an older one is still there.
                if ($_.Name -ceq $name -or -not (Test-Path -LiteralPath $target)) {
                    Copy-Item -LiteralPath $_.FullName -Destination $target -Force
                }
            }
    }
}

# The Visual C++ runtime DLLs that the executables and DLLs directly in a folder
# name, and that are not in it. Windows only looks beside the program that is
# started and in the system folders, so each folder needs its own copy.
function Get-MissingVcRuntime {
    param([Parameter(Mandatory)][string]$Directory)

    Get-ChildItem -LiteralPath $Directory -File |
        Where-Object { $_.Extension -in ".exe", ".dll" } |
        ForEach-Object {
            # An import table holds the names as plain ASCII.
            $text = [System.Text.Encoding]::GetEncoding(28591).GetString([System.IO.File]::ReadAllBytes($_.FullName))
            [regex]::Matches($text, '(?i)\b(vcruntime|msvcp|concrt|vccorlib|vcomp)140[a-z0-9_]*\.dll').Value
        } |
        Where-Object { $_ } | ForEach-Object { $_.ToLowerInvariant() } | Sort-Object -Unique |
        Where-Object { -not (Test-Path -LiteralPath (Join-Path $Directory $_)) }
}

# The share/<port> folders of a vcpkg install tree that hold a copyright file.
function Get-VcpkgPortDirs {
    param([Parameter(Mandatory)][string]$TripletDir)

    Get-ChildItem -LiteralPath (Join-Path $TripletDir "share") -Directory |
        Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName "copyright") } |
        ForEach-Object { $_.FullName }
}

# Writes VERSION.txt, one line "<key> <url> <ref>" per source, and copies the
# licence files at the top of each source folder to licenses/<folder name>.
# Sources maps a key of tool-versions.psd1 to one or more folders: a checkout,
# its submodules, or the share/<port> folders of vcpkg. Refs holds the refs
# actually built, by key, where a script was given another than the pinned one.
function Write-ToolManifest {
    param(
        [Parameter(Mandatory)][string]$InstallDir,
        [Parameter(Mandatory)][hashtable]$Sources,
        [hashtable]$Refs = @{}
    )

    $lines = @()
    foreach ($key in $Sources.Keys | Sort-Object) {
        $pin = Get-ToolVersion -Name $key
        $ref = if ($Refs.ContainsKey($key)) { $Refs[$key] } else { $pin.Ref }
        $lines += "$key $($pin.Url) $ref"

        foreach ($directory in $Sources[$key]) {
            $files = @(Get-ChildItem -LiteralPath $directory -File |
                Where-Object { $_.Name -match '^(LICEN[SC]E|COPYING|COPYRIGHT|PATENTS|NOTICE|AUTHORS)' })
            if (-not $files) { throw "No licence file found in $directory." }
            $target = Join-Path (Join-Path $InstallDir "licenses") (Split-Path -Leaf $directory)
            New-Item -ItemType Directory -Path $target -Force | Out-Null
            $files | ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $target $_.Name) -Force }
        }
    }
    [System.IO.File]::WriteAllText((Join-Path $InstallDir "VERSION.txt"), ($lines -join "`n") + "`n")
}
