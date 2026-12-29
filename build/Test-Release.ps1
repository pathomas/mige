#Requires -Version 7.0
<#
.SYNOPSIS
    Checks that an unpacked release archive works.

.DESCRIPTION
    With PATH cut to the system folders and no MIGE_* variable set:

      1. LICENSE and THIRD-PARTY-NOTICES.md are in AppDir.
      2. Test-Tools.ps1 accepts the tools in AppDir\tools.
      3. "mige --version" prints "mige <ExpectedVersion>".
      4. mige converts build\smoke\linear-raw.dng to PNG, JPEG (jpegli), AVIF
         and JPEG XL, and each output starts with the bytes of its format.

      5. Windows: the folder of mige and the folder of each tool hold every
         Visual C++ runtime DLL that their files need. A machine with Visual
         Studio has them in System32, so checks 2 to 4 cannot show this.

    dcraw_emu and heif-dec are covered by check 2 only: there is no RAW or HEIC
    input here.

    All checks always run. Prints one line per failure and the number of
    failures. Exit code 1 when there is a failure, otherwise 0.

.PARAMETER AppDir
    The folder the archive was unpacked into, which holds mige and tools.

.PARAMETER ExpectedVersion
    The version mige must report, such as 1.2.3.

.EXAMPLE
    build\Test-Release.ps1 -AppDir unpacked -ExpectedVersion 1.2.3
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$AppDir,
    [Parameter(Mandatory)][string]$ExpectedVersion
)

$ErrorActionPreference = "Stop"

. (Join-Path $PSScriptRoot "ToolBuild.ps1")

$AppDir = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($AppDir)
$mige = Join-Path $AppDir $(if ($IsWindows) { "mige.exe" } else { "mige" })
$fixture = Join-Path $PSScriptRoot "smoke" "linear-raw.dng"

$script:failures = 0
function Add-Failure {
    param([string]$Check, [string]$Message)
    $script:failures++
    Write-Host "${Check}: $Message"
}

# Runs mige for at most 120 seconds. Returns its exit code (null when it did not
# start or did not end), its standard output, and Problem: what to report when it
# failed, with the last lines of its error output.
function Invoke-Mige {
    param([string[]]$Arguments, [string]$WorkDir)

    $process = $null
    try {
        $psi = [System.Diagnostics.ProcessStartInfo]::new($mige)
        foreach ($argument in $Arguments) { $psi.ArgumentList.Add($argument) }
        $psi.WorkingDirectory = $WorkDir
        $psi.UseShellExecute = $false
        $psi.CreateNoWindow = $true
        $psi.RedirectStandardInput = $true
        $psi.RedirectStandardOutput = $true
        $psi.RedirectStandardError = $true

        $process = [System.Diagnostics.Process]::Start($psi)
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        $process.StandardInput.Close()
        $ended = $process.WaitForExit(120000)
        if (-not $ended) {
            $process.Kill($true)
            $process.WaitForExit()
        }
        $output = $stdout.GetAwaiter().GetResult()
        $tail = @($stderr.GetAwaiter().GetResult() -split '\r?\n' | Where-Object { $_.Trim() } |
            Select-Object -Last 3) -join ' | '
        $exitCode = if ($ended) { $process.ExitCode } else { $null }
        $state = if ($ended) { "exit code $exitCode" } else { "still running after 120 seconds" }
        return [pscustomobject]@{ ExitCode = $exitCode; Output = $output; Problem = "${state}: $tail" }
    } catch {
        return [pscustomobject]@{ ExitCode = $null; Output = ""; Problem = "did not start: $($_.Exception.Message)" }
    } finally {
        if ($process) { $process.Dispose() }
    }
}

$oldPath = $env:PATH
$oldMige = @(Get-ChildItem Env: | Where-Object Name -like "MIGE_*" | ForEach-Object { @{ Name = $_.Name; Value = $_.Value } })
$outDir = Join-Path ([System.IO.Path]::GetTempPath()) "mige-test-release-$([guid]::NewGuid().ToString('N'))"
try {
    $env:PATH = if ($IsWindows) { "$env:SystemRoot\System32;$env:SystemRoot" } else { "/usr/bin:/bin" }
    foreach ($variable in $oldMige) { Remove-Item -LiteralPath "Env:$($variable.Name)" }
    New-Item -ItemType Directory -Path $outDir | Out-Null

    # 1. The licence files.
    foreach ($name in "LICENSE", "THIRD-PARTY-NOTICES.md") {
        if (-not (Test-Path -LiteralPath (Join-Path $AppDir $name) -PathType Leaf)) {
            Add-Failure "files" "$name is not in $AppDir"
        }
    }

    # 2. The tools.
    try {
        & (Join-Path $PSScriptRoot "Test-Tools.ps1") -ToolsRoot (Join-Path $AppDir "tools")
        if ($LASTEXITCODE -ne 0) { Add-Failure "tools" "Test-Tools.ps1 failed (exit code $LASTEXITCODE)" }
    } catch {
        Add-Failure "tools" "Test-Tools.ps1 failed: $($_.Exception.Message)"
    }

    # 3. The version.
    if (-not (Test-Path -LiteralPath $mige -PathType Leaf)) {
        Add-Failure "mige" "$mige does not exist"
    } elseif (-not $IsWindows) {
        & /bin/sh -c 'test -x "$1"' sh $mige
        if ($LASTEXITCODE -ne 0) { Add-Failure "mige" "$mige is not executable" }
    }
    $run = Invoke-Mige -Arguments "--version" -WorkDir $outDir
    if ($run.ExitCode -ne 0) {
        Add-Failure "version" $run.Problem
    } elseif ($run.Output.Trim() -cne "mige $ExpectedVersion") {
        Add-Failure "version" "expected 'mige $ExpectedVersion', got '$($run.Output.Trim())'"
    }

    # 4. Conversions. Start matches the first bytes of the output, in hex.
    $conversions = @(
        @{ Name = "png";    File = "out.png";  Options = @();                    Start = '^89504E47' }
        @{ Name = "jpegli"; File = "out.jpg";  Options = @("--format", "jpegli"); Start = '^FFD8' }
        # Bytes 4 to 11: "ftypavif".
        @{ Name = "avif";   File = "out.avif"; Options = @();                    Start = '^.{8}6674797061766966' }
        # A bare codestream, or the container's signature box.
        @{ Name = "jxl";    File = "out.jxl";  Options = @();                    Start = '^(FF0A|0000000C4A584C20)' }
    )
    foreach ($conversion in $conversions) {
        $out = Join-Path $outDir $conversion.File
        $run = Invoke-Mige -Arguments (@($fixture, $out) + $conversion.Options) -WorkDir $outDir
        if ($run.ExitCode -ne 0) {
            Add-Failure $conversion.Name $run.Problem
        } elseif (-not (Test-Path -LiteralPath $out -PathType Leaf) -or (Get-Item -LiteralPath $out).Length -eq 0) {
            Add-Failure $conversion.Name "no output; $($run.Problem)"
        } else {
            $hex = [System.Convert]::ToHexString([System.IO.File]::ReadAllBytes($out))
            if ($hex -notmatch $conversion.Start) {
                Add-Failure $conversion.Name "output starts with $($hex.Substring(0, [Math]::Min(24, $hex.Length))); $($run.Problem)"
            }
        }
    }

    # 5. The Visual C++ runtime.
    if ($IsWindows) {
        $folders = @($AppDir) + @(Get-ChildItem -Path (Join-Path $AppDir "tools" "*" "win-x64") -Directory | ForEach-Object FullName)
        foreach ($folder in $folders | Where-Object { Test-Path -LiteralPath $_ }) {
            foreach ($name in Get-MissingVcRuntime -Directory $folder) {
                Add-Failure "runtime" "$name is not in $folder"
            }
        }
    }
} finally {
    $env:PATH = $oldPath
    foreach ($variable in $oldMige) { Set-Item -LiteralPath "Env:$($variable.Name)" -Value $variable.Value }
    Remove-Item -LiteralPath $outDir -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host "Test-Release: $script:failures failure(s)"
exit $(if ($script:failures) { 1 } else { 0 })
