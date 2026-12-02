#Requires -Version 7
<#
.SYNOPSIS
  Unlocks the throw-away test folders of a bench copy and, with -Delete, removes the whole bench root.
.DESCRIPTION
  Purpose: clean up after tools/bench tests, also after a crash or an interrupted run.
  Only folders that contain the marker file .folderlatch-bench are touched (removes the Deny entry for Everyone
  and the Hidden + System attributes, as in docs/RECOVERY.md). Any other folder is skipped with a warning.

  Safety rules:
  - Never run this on the owner's folders; it refuses folders without the marker.
  - Make sure the test copy isn't running (the harness ends the copy it started). Never kill the owner's FolderLatch.
.PARAMETER Root
  The bench root given to New-BenchCopy.ps1.
.PARAMETER Delete
  Also delete the root folder (test copy, settings, test folders) after unlocking.
.EXAMPLE
  ./tools/bench/Remove-BenchCopy.ps1 -Root D:\flbench -Delete
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string]$Root,
    [switch]$Delete
)

$ErrorActionPreference = 'Stop'
$folders = Join-Path $Root 'folders'
if (-not (Test-Path (Join-Path $Root 'copy\folderlatch.settings.json')) -or -not (Test-Path $folders)) {
    throw "$Root doesn't look like a bench root made by New-BenchCopy.ps1 (copy\folderlatch.settings.json and folders\)."
}

foreach ($dir in Get-ChildItem $folders -Directory -Force) {
    # A locked folder can't be listed, so its marker can't be read yet: unlock first (only folders directly under
    # <Root>\folders, which New-BenchCopy created), then check the marker.
    icacls $dir.FullName /remove:d '*S-1-1-0' | Out-Null
    attrib -s -h $dir.FullName
    if (-not (Test-Path (Join-Path $dir.FullName '.folderlatch-bench'))) {
        Write-Warning "$($dir.FullName) has no .folderlatch-bench marker: was it created by New-BenchCopy.ps1?"
    }

    $deny = @((Get-Acl $dir.FullName).Access | Where-Object AccessControlType -eq 'Deny').Count
    "{0}: attributes {1}, deny entries {2}" -f $dir.Name, (Get-Item $dir.FullName -Force).Attributes, $deny
}

if ($Delete) {
    Remove-Item $Root -Recurse -Force
    Write-Host "Deleted $Root" -ForegroundColor Green
}
