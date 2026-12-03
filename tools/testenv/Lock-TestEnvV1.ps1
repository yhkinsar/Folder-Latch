#Requires -Version 7
<#
.SYNOPSIS
  Locks the private test folders the old v1.0 way (app-v1\FolderLatch.exe --lock), for the migration test.
.DESCRIPTION
  Refuses if any FolderLatch process is running (it never kills one), if a root has no marker, or if the v1 settings
  list a folder outside the test roots. Runs the v1.0 copy with --lock and waits. Private-Big at 552k items takes
  about 3.5 minutes. Afterwards run Get-TestEnvState.ps1: Locked-v1 expected. A v1 error box would block the
  process: the wait times out after -TimeoutSeconds and the process is left running (it is reported, not killed).
.EXAMPLE
  ./tools/testenv/Lock-TestEnvV1.ps1
#>
[CmdletBinding()]
param(
    [string]$ERoot = 'E:\FolderLatch-Test',
    [string]$HRoot = 'H:\FolderLatch-Test',
    [int]$TimeoutSeconds = 1800,
    [switch]$WithJapanese   # also lock the Japanese-named folder (rewrites app-v1's settings with four folders first)
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'TestEnv.Common.ps1')
$te = Get-ValidatedEnv $ERoot $HRoot
if ($te.ExistingRoots.Count -ne 2) { throw 'Both roots must exist (run New-TestEnv.ps1).' }
Assert-NoFolderLatchRunning

$exe = Join-Path $te.ERoot 'app-v1\FolderLatch.exe'
$settingsFile = Join-Path $te.ERoot 'app-v1\folderlatch.settings.json'
if (-not (Test-Path -LiteralPath $exe) -or -not (Test-Path -LiteralPath $settingsFile)) { throw "v1 copy or its settings missing in $($te.ERoot)\app-v1." }
if ($WithJapanese) {
    Write-V1Settings (Split-Path $settingsFile) (@($te.Folders.Path) + $te.Japanese.Path)
    Write-Host "app-v1: v1.0 settings rewritten with $($te.Japanese.Path) (4 folders)."
}
$s = Get-Content -LiteralPath $settingsFile -Raw | ConvertFrom-Json
foreach ($f in $s.Folders) {
    Assert-NotForbiddenPath $f.Path
    if (-not @($te.ExistingRoots | Where-Object { Test-PathInside $f.Path $_ }).Count) { throw "v1 settings list a folder outside the test roots: $($f.Path)" }
    if (Test-IsReparse $f.Path) { throw "$($f.Path) is a junction (v2 state). Run Reset-TestEnv.ps1 first." }
}

$sw = [Diagnostics.Stopwatch]::StartNew()
$p = Start-Process -FilePath $exe -ArgumentList '--lock' -PassThru
if (-not $p.WaitForExit($TimeoutSeconds * 1000)) {
    Write-Warning "v1 --lock still running after $TimeoutSeconds s (PID $($p.Id)); not killed. Check for an error box."
    return
}
Write-Host ("v1.0 --lock exit code {0} after {1:N1} s (0 = all locked)" -f $p.ExitCode, $sw.Elapsed.TotalSeconds)
if ($p.ExitCode -ne 0) { exit $p.ExitCode }
