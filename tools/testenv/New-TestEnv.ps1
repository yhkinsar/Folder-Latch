#Requires -Version 7
<#
.SYNOPSIS
  Creates the FolderLatch v2 test environment: throw-away folders that imitate the owner's G:\1, shortcuts, app copies.
.DESCRIPTION
  Layout (default roots E:\FolderLatch-Test and H:\FolderLatch-Test, both marked with .folderlatch-bench):
    E: Private-Big (imitates G:\1), Private-Photos, Not-Latched, Shortcuts\, app-v1\, app-v2\, testenv.json,
       runkey-backup.json
    H: Private-Docs, Shortcuts\
  The v1.0.0 copy (app-v1) gets a v1.0 settings file listing the three private folders, code test1234, 1,000
  iterations (for the migration test). The v2 copy (app-v2) gets NO settings: run Setup in it. If the v2 exe does
  not exist yet, app-v2 is skipped with a message. The HKCU Run value "FolderLatch" is only READ and saved to
  <E root>\runkey-backup.json; Remove-TestEnv.ps1 / Restore-RunKey.ps1 restore it.

  Refuses drive G:, drive roots, and roots without the marker (a missing or empty root is created fresh).
  Refuses when a root already contains an environment: use Reset-TestEnv.ps1 or Remove-TestEnv.ps1.
.PARAMETER ERoot
  Root for the E: (iSCSI HDD) part. Default E:\FolderLatch-Test.
.PARAMETER HRoot
  Root for the H: (local SSD) part. Default H:\FolderLatch-Test.
.PARAMETER BigItems
  Files + folders under Private-Big\Archive (default 50,000; 552,000 imitates G:\1 with ~21 files per folder).
.PARAMETER V2Exe
  The v2 FolderLatch.exe. Default artifacts\publish\FolderLatch.exe of this repo; skipped if missing.
.PARAMETER V1Exe
  A v1.0.0 exe. Default: the cache %TEMP%\folderlatch-testenv\FolderLatch-v1.0.0.exe, built from tag v1.0.0 by
  Build-V1Exe.ps1 when missing.
.EXAMPLE
  ./tools/testenv/New-TestEnv.ps1 -BigItems 552000
#>
[CmdletBinding()]
param(
    [string]$ERoot = 'E:\FolderLatch-Test',
    [string]$HRoot = 'H:\FolderLatch-Test',
    [int]$BigItems = 50000,
    [string]$V2Exe,
    [string]$V1Exe
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'TestEnv.Common.ps1')
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
if (-not $V2Exe) { $V2Exe = Join-Path $repo 'artifacts\publish\FolderLatch.exe' }
if (-not $V1Exe) { $V1Exe = Join-Path $env:TEMP 'folderlatch-testenv\FolderLatch-v1.0.0.exe' }

$ERoot = Resolve-TestRoot $ERoot -AllowCreate
$HRoot = Resolve-TestRoot $HRoot -AllowCreate
if ($ERoot -eq $HRoot) { throw 'ERoot and HRoot must differ.' }
if ((Test-Path -LiteralPath (Join-Path $ERoot 'testenv.json')) -or (Test-Exists (Join-Path $ERoot 'Private-Big'))) {
    throw "A test environment already exists in $ERoot. Use Reset-TestEnv.ps1 (back to fresh) or Remove-TestEnv.ps1."
}
if (Test-Exists (Join-Path $HRoot 'Private-Docs')) { throw "$HRoot already contains Private-Docs. Use Remove-TestEnv.ps1 first." }
Assert-NoFolderLatchRunning
$sw = [Diagnostics.Stopwatch]::StartNew()

foreach ($r in $ERoot, $HRoot) {
    New-Item -ItemType Directory -Force -Path $r | Out-Null
    Set-Content -LiteralPath (Join-Path $r $script:Marker) -Value 'Throw-away FolderLatch test environment. Created by tools/testenv/New-TestEnv.ps1.' -Encoding utf8
}

# Run key: read and save only.
$backup = Save-RunKeyBackup $ERoot @($ERoot, $HRoot)
$rk = Get-RunKeyValueInfo
Write-Host ("Run key HKCU Run\FolderLatch saved to {0}: {1}" -f $backup, $(if ($rk.Existed) { $rk.Value } else { '(value did not exist)' }))

$layout = Get-EnvLayout $ERoot $HRoot
$manifestFolders = @()
foreach ($f in @($layout.Folders) + @($layout.Control) + @($layout.Japanese)) {
    New-Item -ItemType Directory -Force -Path $f.Path | Out-Null
    $real = New-RealFiles $f.Name $f.Path
    $files = $real.Files; $folders = $real.Folders
    if ($f.Name -eq 'Private-Big') {
        Write-Host "Creating $BigItems bulk items in $($f.Path)\Archive ..."
        $bulk = New-BulkTree $f.Path $BigItems
        $files += $bulk.Files; $folders += $bulk.Folders
    }
    Write-Host ("{0}: {1} files, {2} folders" -f $f.Path, $files, $folders)
    $manifestFolders += [ordered]@{
        Name = $f.Name; Root = $f.Root; Path = $f.Path; ExpectedFiles = $files; ExpectedFolders = $folders
        KnownFiles = @(Get-KnownFiles $f.Name)
    }
}

# Shortcuts (IShellLink via WScript.Shell, with link tracking when the shell adds it)
New-RootShortcuts $ERoot @($layout.Folders | Where-Object Root -eq $ERoot)
New-RootShortcuts $HRoot @($layout.Folders | Where-Object Root -eq $HRoot)
$lnks = @(Get-ChildItem -LiteralPath (Join-Path $ERoot 'Shortcuts'), (Join-Path $HRoot 'Shortcuts') -Filter *.lnk)
$tracked = @($lnks | Where-Object { Test-LnkHasTracker $_.FullName }).Count
Write-Host "Shortcuts: $($lnks.Count) .lnk files, $tracked with a link-tracking block."

# App copies
$v1Dir = Join-Path $ERoot 'app-v1'
$v2Dir = Join-Path $ERoot 'app-v2'
if (-not (Test-Path -LiteralPath $V1Exe)) {
    Write-Host 'Building v1.0.0 from the git tag (temporary worktree) ...'
    & (Join-Path $PSScriptRoot 'Build-V1Exe.ps1') -Out $V1Exe
}
New-Item -ItemType Directory -Force -Path $v1Dir | Out-Null
Copy-Item -LiteralPath $V1Exe (Join-Path $v1Dir 'FolderLatch.exe')
Write-V1Settings $v1Dir @($layout.Folders.Path)
$v2Made = $false
if (Test-Path -LiteralPath $V2Exe) {
    New-Item -ItemType Directory -Force -Path $v2Dir | Out-Null
    Copy-Item -LiteralPath $V2Exe (Join-Path $v2Dir 'FolderLatch.exe')
    $v2Made = $true
} else {
    Write-Host "v2 exe not found ($V2Exe): app-v2 skipped. Re-run Reset-TestEnv.ps1 -V2Exe <path> or copy it to $v2Dir later." -ForegroundColor Yellow
}

[ordered]@{
    Version = 1; Created = (Get-Date).ToString('s'); ERoot = $ERoot; HRoot = $HRoot; BigItems = $BigItems
    Code = $script:TestCode; Iterations = $script:Iterations; V2Exe = $(if ($v2Made) { $V2Exe } else { $null })
    Folders = $manifestFolders
    Control = 'Not-Latched'
} | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $ERoot 'testenv.json') -Encoding utf8

Write-Host ''
Write-Host "Test environment ready in $([int]$sw.Elapsed.TotalSeconds) s." -ForegroundColor Green
Write-Host "  E root: $ERoot"
Write-Host "  H root: $HRoot"
Write-Host "  v1.0 copy: $v1Dir\FolderLatch.exe (settings: Private-Big, Private-Photos, Private-Docs)"
Write-Host "  v2 copy:   $(if ($v2Made) { "$v2Dir\FolderLatch.exe (no settings: run Setup)" } else { 'not created (no exe yet)' })"
Write-Host "  Unlock code for every test copy: $script:TestCode" -ForegroundColor Cyan
Write-Host '  Exit your own FolderLatch before testing. Never add G:\1 to a test copy.'
