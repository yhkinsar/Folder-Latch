#Requires -Version 7
<#
.SYNOPSIS
  Restores the HKCU Run value "FolderLatch" to what New-TestEnv.ps1 saved in <E root>\runkey-backup.json.
.DESCRIPTION
  Exact restore of value and kind, or removal when the value did not exist. A current value that is not a test copy
  and differs from the backup is left alone unless -Force.
.EXAMPLE
  ./tools/testenv/Restore-RunKey.ps1
#>
[CmdletBinding()]
param(
    [string]$ERoot = 'E:\FolderLatch-Test',
    [string]$HRoot = 'H:\FolderLatch-Test',
    [switch]$Force
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'TestEnv.Common.ps1')
$e = Resolve-TestRoot $ERoot
Restore-RunKeyFromBackup $e @($e, (Get-FullPathSafe $HRoot)) -Force:$Force
