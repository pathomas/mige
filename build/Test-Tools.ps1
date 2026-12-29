#Requires -Version 7.0
<#
.SYNOPSIS
    Checks that each codec tool under a tools folder is complete and runs from
    its own folder.

.DESCRIPTION
    For each of the five tools (<ToolsRoot>\<codec>\<rid>\):

      1. The executable exists and, outside Windows, is executable.
      2. licenses\ has at least one file, and VERSION.txt names every source
         built into the folder as build\tool-versions.psd1 pins it.
      3. Started with no arguments from a new empty folder, with PATH cut to the
         system folders and no library path variables, it prints something and
         does not fail to load a shared library.
      4. Linux and macOS: no library is missing or taken from the build tree,
         and only libraries that every system has come from outside the tool's
         folder. The machine that built the tools may have more than a user's.
      5. avif holds no libde265, and heif holds no x265, aom or kvazaar.
      6. No two files directly in a tool's folder have the same content: a
         library is there once, under the name the loader asks for.

    Prints one line per failure and the number of failures. Exit code 1 when
    there is a failure, otherwise 0.

.PARAMETER ToolsRoot
    The folder that holds avif, heif, jpegli, jpegxl and libraw.

.PARAMETER Rid
    The runtime identifier folder to check. Defaults to this machine's.

.EXAMPLE
    build\Test-Tools.ps1 -ToolsRoot tools
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$ToolsRoot,
    [string]$Rid = ""
)

$ErrorActionPreference = "Stop"

. (Join-Path $PSScriptRoot "ToolBuild.ps1")
if (-not $Rid) { $Rid = Get-MigeRid }
$ToolsRoot = (Resolve-Path -LiteralPath $ToolsRoot).ProviderPath

$tools = @(
    @{ Codec = "jpegli"; Exe = "cjpegli";   Sources = @("Jpegli");                       Unwanted = @() }
    @{ Codec = "libraw"; Exe = "dcraw_emu"; Sources = @("LibRaw");                       Unwanted = @() }
    @{ Codec = "jpegxl"; Exe = "cjxl";      Sources = @("LibJxl");                       Unwanted = @() }
    @{ Codec = "heif";   Exe = "heif-dec";  Sources = @("LibHeif", "LibDe265", "Vcpkg"); Unwanted = @("x265", "aom", "kvazaar") }
    @{ Codec = "avif";   Exe = "avifenc";   Sources = @("LibAvif", "Vcpkg");             Unwanted = @("de265") }
)

$script:failures = 0
function Add-Failure {
    param([string]$Codec, [string]$Message)
    $script:failures++
    Write-Host "${Codec}: $Message"
}

# Runs the tool without arguments in a bare environment. Returns its output and
# exit code, or TimedOut when it is still running after 30 seconds.
function Invoke-BareTool {
    param([string]$Exe)

    $workDir = Join-Path ([System.IO.Path]::GetTempPath()) "mige-test-tools-$([guid]::NewGuid().ToString('N'))"
    New-Item -ItemType Directory -Path $workDir | Out-Null
    $process = $null
    try {
        $psi = [System.Diagnostics.ProcessStartInfo]::new($Exe)
        $psi.WorkingDirectory = $workDir
        $psi.UseShellExecute = $false
        $psi.CreateNoWindow = $true
        $psi.RedirectStandardInput = $true
        $psi.RedirectStandardOutput = $true
        $psi.RedirectStandardError = $true
        $psi.Environment["PATH"] = if ($IsWindows) { "$env:SystemRoot\System32;$env:SystemRoot" } else { "/usr/bin:/bin" }
        foreach ($name in "LD_LIBRARY_PATH", "DYLD_LIBRARY_PATH", "DYLD_FALLBACK_LIBRARY_PATH") {
            $psi.Environment.Remove($name) | Out-Null
        }

        $process = [System.Diagnostics.Process]::Start($psi)
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        $process.StandardInput.Close()
        if (-not $process.WaitForExit(30000)) {
            $process.Kill($true)
            $process.WaitForExit()
            return [pscustomobject]@{ TimedOut = $true; ExitCode = 0; Output = "" }
        }
        $output = $stdout.GetAwaiter().GetResult() + $stderr.GetAwaiter().GetResult()
        return [pscustomobject]@{ TimedOut = $false; ExitCode = $process.ExitCode; Output = $output }
    } finally {
        if ($process) { $process.Dispose() }
        Remove-Item -LiteralPath $workDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}

foreach ($tool in $tools) {
    $codec = $tool.Codec
    $dir = Join-Path $ToolsRoot $codec $Rid
    $exe = Join-Path $dir $(if ($Rid.StartsWith("win-")) { "$($tool.Exe).exe" } else { $tool.Exe })
    if (-not (Test-Path -LiteralPath $dir -PathType Container)) {
        Add-Failure $codec "$dir does not exist"
        continue
    }

    # 1. The executable.
    $canRun = $true
    if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) {
        Add-Failure $codec "$exe does not exist"
        $canRun = $false
    } elseif (-not $IsWindows) {
        & /bin/sh -c 'test -x "$1"' sh $exe
        if ($LASTEXITCODE -ne 0) {
            Add-Failure $codec "$exe is not executable"
            $canRun = $false
        }
    }

    # 2. Licences and versions.
    $licenses = Join-Path $dir "licenses"
    if (-not (Test-Path -LiteralPath $licenses) -or -not (Get-ChildItem -LiteralPath $licenses -Recurse -File)) {
        Add-Failure $codec "no licence files in $licenses"
    }
    $versionFile = Join-Path $dir "VERSION.txt"
    if (-not (Test-Path -LiteralPath $versionFile)) {
        Add-Failure $codec "$versionFile does not exist"
    } else {
        $lines = @(Get-Content -LiteralPath $versionFile | Where-Object { $_ })
        $expected = @(foreach ($key in $tool.Sources) {
            $pin = Get-ToolVersion -Name $key
            "$key $($pin.Url) $($pin.Ref)"
        })
        foreach ($line in $expected) {
            if ($lines -cnotcontains $line) { Add-Failure $codec "VERSION.txt has no line '$line'" }
        }
        foreach ($line in $lines) {
            if ($expected -cnotcontains $line) { Add-Failure $codec "VERSION.txt line '$line' does not match tool-versions.psd1" }
        }
    }

    # 3. It starts and loads its libraries.
    if ($canRun) {
        try {
            $run = Invoke-BareTool -Exe $exe
            if ($run.TimedOut) {
                Add-Failure $codec "still running after 30 seconds without arguments"
            } else {
                $loadError = @("error while loading shared libraries", "Library not loaded", "dyld[") |
                    Where-Object { $run.Output.Contains($_) } | Select-Object -First 1
                if ($loadError) {
                    Add-Failure $codec "a shared library did not load: $(($run.Output -split '\r?\n' | Where-Object { $_ } | Select-Object -First 3) -join ' | ')"
                } elseif ($IsWindows -and $run.ExitCode -eq -1073741515) {
                    Add-Failure $codec "a DLL was not found (exit code $($run.ExitCode))"
                } elseif (-not $run.Output.Trim()) {
                    Add-Failure $codec "printed nothing (exit code $($run.ExitCode))"
                }
            }
        } catch {
            Add-Failure $codec "did not start: $($_.Exception.Message)"
        }
    }

    # 4. Where the libraries come from.
    if (-not $IsWindows) {
        # What a clean Linux has: the C and C++ runtime and the loader.
        $systemLibrary = '^(linux-vdso|ld-linux[^.]*|libc|libm|libdl|libpthread|librt|libstdc\+\+|libgcc_s)\.so(\.|$)'
        $bareEnv = @("-u", "LD_LIBRARY_PATH", "-u", "DYLD_LIBRARY_PATH", "-u", "DYLD_FALLBACK_LIBRARY_PATH")
        $binaries = @($exe | Where-Object { Test-Path -LiteralPath $_ }) +
            @(Get-ChildItem -LiteralPath $dir -File | Where-Object { $_.Name -match '\.(dylib|so(\.\d+)*)$' } | ForEach-Object FullName)
        foreach ($binary in $binaries) {
            if ($IsMacOS) {
                # The first line is the path of the file itself.
                $links = @(& env @bareEnv otool -L $binary 2>&1 | Select-Object -Skip 1 | ForEach-Object { "$_".Trim() })
                if ($LASTEXITCODE -ne 0) { Add-Failure $codec "otool -L failed for $binary" }
                # The id a library gives itself is listed among its links.
                $ownId = "$(& otool -D $binary 2>&1 | Select-Object -Skip 1 | Select-Object -Last 1)".Trim()
                $outside = @(foreach ($link in $links) {
                    if ($link -notmatch '^(.+) \(compatibility version') { continue }
                    $library = $Matches[1]
                    if ($library -cne $ownId -and
                        $library -cnotmatch '^(/usr/lib/|/System/Library/|@rpath/|@loader_path/|@executable_path/)') { $library }
                })
            } else {
                # Its exit code is 1 for a static executable, which is fine.
                $links = @(& env @bareEnv ldd $binary 2>&1 | ForEach-Object { "$_".Trim() })
                if ($LASTEXITCODE -eq 127) { Add-Failure $codec "ldd was not found" }
                $realDir = "$(& readlink -f $dir)"
                $outside = @(foreach ($link in $links) {
                    # "name => path (0x...)", or "path (0x...)" for the loader.
                    if ($link -notmatch '^(.+?)( => (.+))? \(0x[0-9a-f]+\)$') { continue }
                    $library = Split-Path -Leaf $Matches[1]
                    $path = if ($Matches[3]) { $Matches[3] } else { $Matches[1] }
                    if ($library -cmatch $systemLibrary) { continue }
                    if (-not "$(& readlink -f $path)".StartsWith("$realDir/", [StringComparison]::Ordinal)) { $library }
                })
            }
            foreach ($link in $links | Where-Object { $_ -match 'not found|build/vendor' }) {
                Add-Failure $codec "$(Split-Path -Leaf $binary) links to: $link"
            }
            foreach ($library in $outside) {
                Add-Failure $codec "$(Split-Path -Leaf $binary) takes $library from the system"
            }
        }
    }

    # 5. Libraries of another codec, or ones that must not ship.
    foreach ($file in Get-ChildItem -LiteralPath $dir -Recurse -File) {
        foreach ($word in $tool.Unwanted) {
            if ($file.Name -like "*$word*") { Add-Failure $codec "holds $($file.Name)" }
        }
    }

    # 6. The same file under several names.
    $seen = @{}
    foreach ($file in Get-ChildItem -LiteralPath $dir -File | Sort-Object Name) {
        $hash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
        if ($seen.ContainsKey($hash)) { Add-Failure $codec "$($file.Name) is a copy of $($seen[$hash])" } else { $seen[$hash] = $file.Name }
    }
}

Write-Host "Test-Tools: $script:failures failure(s)"
exit $(if ($script:failures) { 1 } else { 0 })
