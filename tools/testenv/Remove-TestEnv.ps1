#Requires -Version 7
<#
.SYNOPSIS
  Unlocks everything, restores the Run key, and deletes the test environment (both roots).
.DESCRIPTION
  Safe in any state; same unwind as Reset-TestEnv.ps1 (v1 Deny ACE and attributes removed, v2 denies removed,
  junctions removed as links only, id folders moved back from their .origin files), then every top-level item inside
  the marked roots is deleted. A junction that is still present loses only the link. Refuses drive G:, drive roots and
  roots without the .folderlatch-bench marker, and refuses while a FolderLatch is running (never kills it).
  If a folder still has a Deny entry after the unwind, nothing is deleted and the script stops.
.PARAMETER CleanRecent
  Also delete Recent-folder shortcuts (%APPDATA%\Microsoft\Windows\Recent\*.lnk) whose target is inside a test
  root. Off by default (it is the owner's profile); jump lists and Quick Access cannot be cleaned safely.
.EXAMPLE
  ./tools/testenv/Remove-TestEnv.ps1
#>
[CmdletBinding()]
param(
    [string]$ERoot = 'E:\FolderLatch-Test',
    [string]$HRoot = 'H:\FolderLatch-Test',
    [switch]$CleanRecent
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'TestEnv.Common.ps1')
$te = Get-ValidatedEnv $ERoot $HRoot
if ($te.ExistingRoots.Count -eq 0) { Write-Host 'Nothing to remove.'; return }
Assert-NoFolderLatchRunning
$allFolders = @($te.Folders) + @($te.Control) + @($te.Japanese)

foreach ($root in $te.ExistingRoots) {
    foreach ($l in (Invoke-Unwind $root $allFolders)) { Write-Host "  $l" }
}

# Verify nothing is locked or linked any more before deleting
foreach ($f in $allFolders) {
    if (-not (Test-Exists $f.Path)) { continue }
    if (Test-IsReparse $f.Path) { throw "$($f.Path) is still a junction. Not deleting." }
    if (@(Get-EveryoneDeny $f.Path).Count) { throw "$($f.Path) still has a Deny entry. Not deleting." }
}
foreach ($root in $te.ExistingRoots) {
    if (Test-Exists (Join-Path $root $script:StoreName)) { throw "A store is still present in $root. Not deleting (see warnings above)." }
}

# v2 settings in %LOCALAPPDATA% (only if it lists nothing but test-root folders; the real owner's file is left alone)
foreach ($d in @(Remove-TestSettingsIfOnlyTestFolders (Join-Path $env:LOCALAPPDATA 'FolderLatch\folderlatch2.settings.json') $te.ExistingRoots)) { Write-Host "  deleted $d" }

# Run key first (the backup lives in the E root)
Restore-RunKeyFromBackup $te.ERoot $te.ExistingRoots

if ($CleanRecent) {
    $recent = Join-Path $env:APPDATA 'Microsoft\Windows\Recent'
    $sh = New-Object -ComObject WScript.Shell
    try {
        foreach ($l in Get-ChildItem -LiteralPath $recent -Filter *.lnk -File -ErrorAction SilentlyContinue) {
            $t = $sh.CreateShortcut($l.FullName).TargetPath
            if ($t -and ($te.ExistingRoots | Where-Object { Test-PathInside $t $_ })) { Remove-Item -LiteralPath $l.FullName -Force; Write-Host "  Recent entry removed: $($l.Name)" }
        }
    } finally { [void][Runtime.InteropServices.Marshal]::ReleaseComObject($sh) }
}

# Delete the contents of the roots, item by item (E last: it holds the backup and manifest)
foreach ($root in @($te.HRoot, $te.ERoot) | Where-Object { $te.ExistingRoots -contains $_ }) {
    foreach ($item in Get-ChildItem -LiteralPath $root -Force) {
        if ($item.Name -eq $script:Marker) { continue }
        Write-Host "  deleting $($item.FullName)"
        Remove-InsideRoot $item.FullName $root
    }
    Remove-Item -LiteralPath (Join-Path $root $script:Marker) -Force
    & cmd.exe /c rmdir "$root" | Out-Null
    if (Test-Exists $root) { Write-Warning "$root not removed (not empty?)" } else { Write-Host "Removed $root" -ForegroundColor Green }
}
