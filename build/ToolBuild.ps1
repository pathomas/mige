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
