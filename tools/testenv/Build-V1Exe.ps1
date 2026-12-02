#Requires -Version 7
<#
.SYNOPSIS
  Builds FolderLatch v1.0.0 from the git tag into a cache file, using a temporary worktree outside this repo folder.
.DESCRIPTION
  New-TestEnv.ps1 calls this when the cache file is missing. It never touches the current worktree's files:
  `git worktree add --detach <temp> v1.0.0`, `build.ps1 -SkipTests` there, copy the exe, `git worktree remove --force`.
.PARAMETER Out
  Where to put the exe. Default: %TEMP%\folderlatch-testenv\FolderLatch-v1.0.0.exe
.EXAMPLE
  ./tools/testenv/Build-V1Exe.ps1
#>
[CmdletBinding()]
param([string]$Out = (Join-Path $env:TEMP 'folderlatch-testenv\FolderLatch-v1.0.0.exe'))

$ErrorActionPreference = 'Stop'
$repo = (& git -C $PSScriptRoot rev-parse --show-toplevel).Trim()
if ($LASTEXITCODE -ne 0) { throw 'Not inside a git repository.' }
& git -C $repo rev-parse --verify --quiet 'v1.0.0^{commit}' | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'Tag v1.0.0 not found.' }

$wt = Join-Path $env:TEMP ('folderlatch-testenv\v100-wt-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Force (Split-Path $Out) | Out-Null
& git -C $repo worktree add --detach $wt v1.0.0
if ($LASTEXITCODE -ne 0) { throw 'git worktree add failed.' }
try {
    & pwsh -NoProfile -File (Join-Path $wt 'build.ps1') -SkipTests
    if ($LASTEXITCODE -ne 0) { throw "v1.0.0 build failed ($LASTEXITCODE)." }
    Copy-Item (Join-Path $wt 'artifacts\publish\FolderLatch.exe') $Out -Force
} finally {
    & git -C $repo worktree remove --force $wt
}
Write-Host "v1.0.0 exe: $Out" -ForegroundColor Green
