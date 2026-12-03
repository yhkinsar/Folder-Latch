#Requires -Version 7
<#
.SYNOPSIS
    Runs the automated functional test of FolderLatch (tools/functest/FuncTest) against a DEBUG build.
.DESCRIPTION
    Publishes a Debug single-file FolderLatch.exe (it carries the test seams FOLDERLATCH_TEST_SCAN_SOURCES, FOLDERLATCH_TEST_SETTINGS_DIR and
    FOLDERLATCH_TEST_UI_LOG, which the Release exe does not have), builds the driver and runs the chosen scenarios on the
    shared test environment (tools/testenv). Results are appended to the CSV.
.EXAMPLE
    ./tools/functest/Run-FuncTest.ps1 -Run run1 -Scenarios all
    ./tools/functest/Run-FuncTest.ps1 -Run dev -Scenarios s1,s2 -Csv $env:TEMP\dev.csv -NoBuild
#>
param(
    [Parameter(Mandatory)] [string]$Run,
    [string]$Scenarios = 'all',
    [string]$Csv = (Join-Path $PSScriptRoot '..\..\docs\benchmarks\2026-12-02\functional-test.csv'),
    [switch]$NoBuild,
    [switch]$Visible
)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$dbg = Join-Path $env:TEMP 'folderlatch-functest\dbg'
if (-not $NoBuild) {
    dotnet publish (Join-Path $repo 'src\FolderLatch.App') -c Debug -o $dbg --nologo -v q | Out-Host
    if ($LASTEXITCODE) { throw 'Debug publish failed' }
    dotnet build (Join-Path $PSScriptRoot 'FuncTest') -c Release --nologo -v q | Out-Host
    if ($LASTEXITCODE) { throw 'driver build failed' }
}
$env:FUNCTEST_V2EXE = Join-Path $dbg 'FolderLatch.exe'
if ($Visible) { $env:BENCH_VISIBLE = '1' } else { Remove-Item Env:BENCH_VISIBLE -ErrorAction SilentlyContinue }
& (Join-Path $PSScriptRoot 'FuncTest\bin\Release\net10.0-windows\FuncTest.exe') $Run ([IO.Path]::GetFullPath($Csv)) $Scenarios
exit $LASTEXITCODE
