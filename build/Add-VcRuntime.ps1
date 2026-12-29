#Requires -Version 7.0
<#
.SYNOPSIS
    Copies the Visual C++ runtime DLLs into a win-x64 publish folder.

.DESCRIPTION
    Four of the codec tools, and dngSharp's libjxl, need Microsoft's Visual C++
    runtime, which not every PC has. For the folder of mige and the folder of
    each tool, this copies the runtime DLLs that the files in it need from the
    redistributable folder of the newest Visual Studio, the one that the
    Get-*.ps1 scripts build with. Windows only.

.PARAMETER AppDir
    The publish folder, which holds mige.exe and tools.

.EXAMPLE
    build\Add-VcRuntime.ps1 -AppDir publish
#>
[CmdletBinding()]
param([Parameter(Mandatory)][string]$AppDir)

$ErrorActionPreference = "Stop"

. (Join-Path $PSScriptRoot "ToolBuild.ps1")
if (-not $IsWindows) { throw "Add-VcRuntime.ps1 works on Windows only." }
$AppDir = (Resolve-Path -LiteralPath $AppDir).ProviderPath

$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
if (-not (Test-Path $vswhere)) { throw "vswhere.exe not found; is Visual Studio installed?" }
$vsInstall = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $vsInstall) { throw "No Visual Studio installation with the C++ workload was found." }
$version = (Get-Content -Raw (Join-Path $vsInstall "VC\Auxiliary\Build\Microsoft.VCRedistVersion.default.txt")).Trim()
$redistRoot = Join-Path $vsInstall "VC\Redist\MSVC\$version\x64"
$redist = @(Get-Item (Join-Path $redistRoot "Microsoft.VC*.CRT"))
if ($redist.Count -ne 1) { throw "Expected one x64 CRT folder of version $version in $vsInstall, found $($redist.Count)." }
# vcomp140.dll has a folder of its own.
$redist += @(Get-Item (Join-Path $redistRoot "Microsoft.VC*.OpenMP"))

$folders = @($AppDir) + @(Get-ChildItem -Path (Join-Path $AppDir "tools\*\win-x64") -Directory | ForEach-Object FullName)
foreach ($folder in $folders) {
    # Again after each round: a runtime DLL can need another one.
    while ($missing = @(Get-MissingVcRuntime -Directory $folder)) {
        foreach ($name in $missing) {
            $source = $redist | ForEach-Object { Join-Path $_.FullName $name } | Where-Object { Test-Path -LiteralPath $_ } |
                Select-Object -First 1
            if (-not $source) { throw "$name, needed in $folder, is not in the redistributable folder $redistRoot." }
            Copy-Item -LiteralPath $source -Destination (Join-Path $folder $name)
            Write-Host "$name $version -> $folder"
        }
    }
}
