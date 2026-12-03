#Requires -Version 7
<#
.SYNOPSIS
  Times Latch.GetState (what the 5 s refresh does per folder) on bench folders.
.DESCRIPTION
  Purpose: cost of one refresh's ACL reads. Loads FolderLatch.Core.dll (build it first: dotnet build -c Release)
  and calls GetState on each folder -Rounds times. Read-only: it changes nothing on disk.
  Needs PowerShell 7 on .NET 10 or later (the dll targets net10.0-windows).

  Safety rules: use only throw-away bench folders (New-BenchCopy.ps1), never the owner's folders, even though this
  script only reads.
.PARAMETER Folders
  Folders to read, e.g. the bench folders.
.EXAMPLE
  ./tools/bench/Measure-GetState.ps1 -Folders (Get-ChildItem D:\flbench\folders -Directory -Force).FullName
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string[]]$Folders,
    [int]$Rounds = 300,
    [string]$CoreDll = (Join-Path $PSScriptRoot '..\..\src\FolderLatch.Core\bin\Release\net10.0-windows\FolderLatch.Core.dll')
)

$ErrorActionPreference = 'Stop'
Add-Type -Path (Resolve-Path $CoreDll)
foreach ($f in $Folders) { "{0}: {1}" -f $f, [FolderLatch.Core.Latch]::GetState($f) } # warm up and show state

$sw = [Diagnostics.Stopwatch]::StartNew()
for ($i = 0; $i -lt $Rounds; $i++) {
    foreach ($f in $Folders) { $null = [FolderLatch.Core.Latch]::GetState($f) }
}

$perRound = $sw.Elapsed.TotalMilliseconds / $Rounds
"Per round ({0} folders): {1:N3} ms, per folder {2:N3} ms (includes PowerShell call overhead)" -f $Folders.Count, $perRound, ($perRound / $Folders.Count)
