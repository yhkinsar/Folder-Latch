#Requires -Version 5.1
<#
.SYNOPSIS
  Runs the tests, then publishes a single-file, self-contained FolderLatch.exe to artifacts\publish.
.DESCRIPTION
  Self-contained means the .NET runtime is bundled: the exe runs on any Windows 10/11 x64 PC
  with nothing to install. Publish settings live in src/FolderLatch.App/FolderLatch.App.csproj,
  so a plain `dotnet publish` produces the same result.
.EXAMPLE
  ./build.ps1             # tests + self-contained exe
  ./build.ps1 -SkipTests  # publish only
#>
[CmdletBinding()]
param(
    [string]$Configuration = 'Release',
    [switch]$SkipTests
)

$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

function Invoke-Dotnet {
    & dotnet @args
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($args -join ' ') failed with exit code $LASTEXITCODE" }
}

if (-not $SkipTests) {
    Invoke-Dotnet test FolderLatch.slnx -c $Configuration
}

$out = Join-Path $PSScriptRoot 'artifacts\publish'
Invoke-Dotnet publish src/FolderLatch.App/FolderLatch.App.csproj -c $Configuration -o $out

Write-Host "Published: $(Join-Path $out 'FolderLatch.exe')" -ForegroundColor Green
