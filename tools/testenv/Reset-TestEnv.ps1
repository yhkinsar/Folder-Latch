#Requires -Version 7
<#
.SYNOPSIS
  Puts the test environment back to its fresh state without deleting the big folder: unlocks and releases everything,
  restores the app settings, repairs missing known files and shortcuts, restores the Run key.
.DESCRIPTION
  Safe in any state (v1 old-style lock, v2 locked/unlocked/half-done): see Invoke-Unwind in TestEnv.Common.ps1.
  Order for v2: remove denies (store, recorded targets, id folders), remove junctions (the link only), move id folders
  back to their .origin path, delete .origin/.denies, remove the empty store. For v1: remove the inherited Deny
  Everyone (icacls /remove:d *S-1-1-0) and attrib -s -h. Nothing is deleted through a junction and nothing outside
  the marked roots is touched. Refuses while any FolderLatch is running (never kills it).
  Then: app-v1 gets fresh v1.0 settings (3 folders, code test1234), app-v2's settings (folderlatch*.settings*.json*, also a .damaged copy)
  are deleted (plus %LOCALAPPDATA%\FolderLatch\folderlatch2.settings.json if it lists only test-root folders) so Setup runs again, known real files and shortcuts are recreated if missing, and app-v2's exe is
  refreshed from -V2Exe (default artifacts\publish\FolderLatch.exe) if that exists.
.PARAMETER DryRun
  Validates the roots (marker, not G:, not a drive root), then only reports what settings files would be deleted. Changes nothing.
.EXAMPLE
  ./tools/testenv/Reset-TestEnv.ps1
#>
[CmdletBinding()]
param(
    [string]$ERoot = 'E:\FolderLatch-Test',
    [string]$HRoot = 'H:\FolderLatch-Test',
    [string]$V2Exe,
    [switch]$DryRun   # validate the roots and report the settings files it would delete; changes nothing
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'TestEnv.Common.ps1')
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
if (-not $V2Exe) { $V2Exe = Join-Path $repo 'artifacts\publish\FolderLatch.exe' }

$te = Get-ValidatedEnv $ERoot $HRoot
if ($te.ExistingRoots.Count -eq 0) { throw 'No test environment found.' }
Assert-NoFolderLatchRunning
if ($DryRun) {
    Write-Host "DryRun: roots validated: $($te.ExistingRoots -join ', ')"
    $v2Dir = Join-Path $te.ERoot 'app-v2'
    foreach ($f in @(Get-ChildItem -LiteralPath $v2Dir -Force -Filter 'folderlatch*.settings*.json*' -ErrorAction SilentlyContinue)) { Write-Host "DryRun: would delete $($f.FullName)" }
    $localSettings = Join-Path $env:LOCALAPPDATA 'FolderLatch\folderlatch2.settings.json'
    foreach ($d in @(Remove-TestSettingsIfOnlyTestFolders $localSettings $te.ExistingRoots -DryRun)) { Write-Host "DryRun: would delete $d" }
    return
}
$manifest = Read-Manifest $te.ERoot
$allFolders = @($te.Folders) + @($te.Control) + @($te.Japanese)

foreach ($root in $te.ExistingRoots) {
    $log = Invoke-Unwind $root $allFolders
    foreach ($l in $log) { Write-Host "  $l" }
}

# Recreate what is missing
foreach ($f in $allFolders) {
    if (-not (Test-Exists $f.Root)) { continue }
    $missing = (-not (Test-Exists $f.Path)) -or @(Get-KnownFiles $f.Name | Where-Object { -not (Test-Path -LiteralPath (Join-Path $f.Path $_)) }).Count -gt 0
    if ($missing) {
        Write-Host "Recreating known files in $($f.Path)"
        New-Item -ItemType Directory -Force -Path $f.Path | Out-Null
        [void](New-RealFiles $f.Name $f.Path)
        if ($f.Name -eq 'Private-Big' -and -not (Test-Exists (Join-Path $f.Path 'Archive'))) {
            $items = if ($manifest) { [int]$manifest.BigItems } else { 50000 }
            [void](New-BulkTree $f.Path $items)
        }
    }
}
# The Japanese-named folder came after the first environments: add it to the manifest once (expected counts).
if ($manifest -and (Test-Exists $te.Japanese.Path) -and -not @($manifest.Folders | Where-Object Name -eq $te.Japanese.Name).Count) {
    $all = @(Get-ChildItem -LiteralPath $te.Japanese.Path -Recurse -Force)
    $manifest.Folders += [pscustomobject]@{
        Name = $te.Japanese.Name; Root = $te.Japanese.Root; Path = $te.Japanese.Path
        ExpectedFiles = @($all | Where-Object { -not $_.PSIsContainer }).Count; ExpectedFolders = @($all | Where-Object PSIsContainer).Count
        KnownFiles = @(Get-KnownFiles $te.Japanese.Name)
    }
    $manifest | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $te.ERoot 'testenv.json') -Encoding utf8
    Write-Host "testenv.json: added $($te.Japanese.Path)"
}
foreach ($root in $te.ExistingRoots) {
    New-RootShortcuts $root @($te.Folders | Where-Object { (Get-FullPathSafe $_.Root) -eq $root })
}

# App copies and settings
$v1Dir = Join-Path $te.ERoot 'app-v1'
$v2Dir = Join-Path $te.ERoot 'app-v2'
if (Test-Path -LiteralPath (Join-Path $v1Dir 'FolderLatch.exe')) {
    Write-V1Settings $v1Dir @($te.Folders.Path)
    Write-Host 'app-v1: v1.0 settings rewritten (3 folders, code test1234).'
}
if (Test-Path -LiteralPath $V2Exe) {
    New-Item -ItemType Directory -Force -Path $v2Dir | Out-Null
    Copy-Item -LiteralPath $V2Exe (Join-Path $v2Dir 'FolderLatch.exe') -Force
    Write-Host "app-v2: exe refreshed from $V2Exe"
}
if (Test-Path -LiteralPath $v2Dir) {
    Get-ChildItem -LiteralPath $v2Dir -Force -Filter 'folderlatch*.settings*.json*' | Remove-Item -Force
    Write-Host 'app-v2: settings removed (Setup will run).'
}
# v2 settings in %LOCALAPPDATA%\FolderLatch (used when the exe folder is not writable): may be the owner's real file,
# so only deleted if every folder in it is inside a test root.
$localSettings = Join-Path $env:LOCALAPPDATA 'FolderLatch\folderlatch2.settings.json'
foreach ($d in @(Remove-TestSettingsIfOnlyTestFolders $localSettings $te.ExistingRoots)) {
    Write-Host "  deleted $d"
}
# Since 2.0.2 an existing %LOCALAPPDATA% file wins over a writable exe folder without settings: app-v2 started by hand would
# use it. The functional test always sets FOLDERLATCH_TEST_SETTINGS_DIR (Debug builds) and is not affected.
if ((Test-Path -LiteralPath $localSettings) -or (Test-Path -LiteralPath (Join-Path $env:LOCALAPPDATA 'FolderLatch\folderlatch.settings.json'))) {
    Write-Warning ("A FolderLatch settings file is in $env:LOCALAPPDATA\FolderLatch. app-v2 started by hand would use it (2.0.2 rule). " +
        "Start the Debug test copy with `$env:FOLDERLATCH_TEST_SETTINGS_DIR = '$v2Dir' set, or move that file away first.")
}

Restore-RunKeyFromBackup $te.ERoot $te.ExistingRoots
Write-Host 'Reset done. Run Get-TestEnvState.ps1 to check.' -ForegroundColor Green
