#Requires -Version 5.1
<#
.SYNOPSIS
    Packs the source of the LGPL libraries that a mige release carries
    (libheif, libde265 and LibRaw) into one tar.gz.

.DESCRIPTION
    Downloads the source archive of each library from GitHub at the ref pinned
    in build\tool-versions.psd1, adds the vcpkg overlay port of libde265
    (build\vcpkg-overlay\libde265, with its patches) and a README.txt naming
    each ref, and writes them as one tar.gz. The release workflow attaches it
    as mige-<tag>-third-party-sources.tar.gz. Needs 'tar' on PATH.

.PARAMETER OutFile
    The tar.gz to write. Its folder is made when missing.

.EXAMPLE
    build\Get-ToolSources.ps1 -OutFile out\mige-v1.0.0-third-party-sources.tar.gz
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$OutFile
)

$ErrorActionPreference = "Stop"
# The progress bar makes Invoke-WebRequest very slow in Windows PowerShell 5.1.
$ProgressPreference = "SilentlyContinue"
# Windows PowerShell 5.1 does not offer TLS 1.2 by itself on every machine.
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12

. (Join-Path $PSScriptRoot "ToolBuild.ps1")

if (-not (Get-Command tar -ErrorAction SilentlyContinue)) {
    throw "'tar' is required to pack the sources but was not found on PATH."
}

$OutFile = $PSCmdlet.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutFile)
$outDir = Split-Path -Parent $OutFile
New-Item -ItemType Directory -Path $outDir -Force | Out-Null

$workName = "tool-sources-" + [guid]::NewGuid().ToString("N")
$workDir = Join-Path $outDir $workName
New-Item -ItemType Directory -Path $workDir | Out-Null
try {
    $entries = @()
    $readme = @(
        "Source of the LGPL libraries in the mige release archives.",
        "The scripts that build them are in the folder 'build' of the mige repository",
        "(https://github.com/pathomas/mige), at the tag of the release.",
        ""
    )
    foreach ($library in @(
            @{ Key = "LibHeif"; Name = "libheif" },
            @{ Key = "LibDe265"; Name = "libde265" },
            @{ Key = "LibRaw"; Name = "libraw" })) {
        $pin = Get-ToolVersion -Name $library.Key
        $repository = $pin.Url -replace '\.git$', ''
        $url = "$repository/archive/$($pin.Ref).tar.gz"
        $fileName = "$($library.Name)-$($pin.Ref).tar.gz"
        $file = Join-Path $workDir $fileName

        Write-Host "Downloading $url ..."
        Invoke-WebRequest -Uri $url -OutFile $file -UseBasicParsing
        if (-not (Test-Path -LiteralPath $file) -or (Get-Item -LiteralPath $file).Length -eq 0) {
            throw "The download of $url is empty."
        }
        $entries += $fileName
        $readme += "$fileName  $($library.Name) at $($pin.Ref), from $repository"
    }

    $overlayName = "vcpkg-overlay-libde265"
    $overlayDir = Join-Path $workDir $overlayName
    New-Item -ItemType Directory -Path $overlayDir | Out-Null
    Copy-Item -Path (Join-Path $PSScriptRoot "vcpkg-overlay\libde265\*") -Destination $overlayDir -Recurse
    $entries += $overlayName
    $readme += "$overlayName/  the vcpkg port that libde265 was built with, including its patches"
    [System.IO.File]::WriteAllText((Join-Path $workDir "README.txt"), ($readme -join "`n") + "`n")
    $entries += "README.txt"

    # Relative names only: GNU tar reads "D:..." as a file on the host D.
    Push-Location -LiteralPath $outDir
    try {
        tar -czf (Split-Path -Leaf $OutFile) -C $workName @entries
        if ($LASTEXITCODE -ne 0) { throw "tar failed with exit code $LASTEXITCODE" }
    } finally {
        Pop-Location
    }
} finally {
    Remove-Item -LiteralPath $workDir -Recurse -Force
}

Write-Host "Sources written to $OutFile"
