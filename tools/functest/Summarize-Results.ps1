#Requires -Version 7
<#
.SYNOPSIS
    PASS / FAIL totals per run and scenario from the functional-test CSV.
.EXAMPLE
    ./tools/functest/Summarize-Results.ps1
#>
param([string]$Csv = (Join-Path $PSScriptRoot '..\..\docs\benchmarks\2026-12-02\functional-test.csv'))
$rows = Import-Csv -LiteralPath $Csv
$rows | Group-Object run, scenario | ForEach-Object {
    [pscustomobject]@{
        Run      = $_.Group[0].run
        Scenario = $_.Group[0].scenario
        Pass     = @($_.Group | Where-Object result -eq 'PASS').Count
        Fail     = @($_.Group | Where-Object result -eq 'FAIL').Count
    }
} | Sort-Object Run, Scenario | Format-Table -AutoSize
$rows | Where-Object result -eq 'FAIL' | Select-Object run, scenario, step, actual | Format-Table -AutoSize -Wrap
