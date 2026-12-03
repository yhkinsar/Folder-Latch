#Requires -Version 7
<#
.SYNOPSIS
  Checks that a bench run wrote nothing to disk: settings file unchanged, no new files next to the exe, nothing
  extracted to %TEMP%\.net.
.DESCRIPTION
  Purpose: the "write nothing unless the user saves" check.
  Run with -Snapshot before a test (saves the state to <Root>\disk-snapshot.json), then without it after the test.
  Read-only apart from the snapshot file.

  Safety rules: bench roots only (New-BenchCopy.ps1); never the owner's install.
.PARAMETER Root
  The bench root given to New-BenchCopy.ps1.
.EXAMPLE
  ./tools/bench/Test-BenchDiskWrites.ps1 -Root D:\flbench -Snapshot
  # ... run the harness ...
  ./tools/bench/Test-BenchDiskWrites.ps1 -Root D:\flbench
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string]$Root,
    [switch]$Snapshot
)

$ErrorActionPreference = 'Stop'
$copy = Join-Path $Root 'copy'
$settings = Join-Path $copy 'folderlatch.settings.json'
$snapFile = Join-Path $Root 'disk-snapshot.json'
$netTemp = Join-Path ([IO.Path]::GetTempPath()) '.net'

$now = [ordered]@{
    SettingsHash  = (Get-FileHash $settings).Hash
    SettingsTime  = (Get-Item $settings).LastWriteTimeUtc.ToString('o')
    CopyFiles     = @(Get-ChildItem $copy -Force -Name | Sort-Object)
    NetTempFolders = @(Get-ChildItem $netTemp -Force -Name -ErrorAction SilentlyContinue | Sort-Object)
}

if ($Snapshot) {
    $now | ConvertTo-Json | Set-Content $snapFile
    "Snapshot saved to $snapFile"
    return
}

$before = Get-Content $snapFile -Raw | ConvertFrom-Json
"Settings file unchanged:   {0}" -f ($before.SettingsHash -eq $now.SettingsHash -and $before.SettingsTime -eq $now.SettingsTime)
"New files next to the exe: {0}" -f ((@($now.CopyFiles | Where-Object { $_ -notin $before.CopyFiles }) -join ', ') | ForEach-Object { if ($_) { $_ } else { 'none' } })
"New folders in %TEMP%\.net: {0}" -f ((@($now.NetTempFolders | Where-Object { $_ -notin $before.NetTempFolders }) -join ', ') | ForEach-Object { if ($_) { $_ } else { 'none' } })
