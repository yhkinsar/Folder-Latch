#Requires -Version 7
<#
.SYNOPSIS
  Interleaved start-up and idle measurements of several FolderLatch packaging variants (REVIEW-PLAN item F).
.DESCRIPTION
  Expects bench roots made by New-BenchCopy.ps1, one per variant: <Work>\root<Name>\copy\FolderLatch.exe.
  Phase 'startup': for each round, for each variant in turn (A,B,C,D,A,B,...): Harness `startup` (launch -> status window
  visible) and PackagingBench `tray` (launch -> primary thread answers WM_NULL). Rounds 1..ColdRounds delete the variant's
  bundle-extraction folder first (DOTNET_BUNDLE_EXTRACT_BASE_DIR is pointed at <Work>\ext\<Name>), the rest are warm.
  Phase 'idle': Measure-IdleUsage.ps1 per variant, interleaved, on the normal desktop (the tray icon appears briefly).
  Safety: the tools refuse to run while any FolderLatch process exists and end only the process they started.
#>
param(
    [Parameter(Mandatory)] [string]$Work,
    [ValidateSet('startup', 'idle')] [string]$Phase = 'startup',
    [string[]]$Variants = @('A', 'B', 'C', 'D'),
    [int]$Rounds = 10,
    [int]$StartRound = 1,
    [int]$ColdRounds = 3,
    [int]$WarmupSeconds = 20,
    [int]$Seconds = 60
)
$ErrorActionPreference = 'Stop'
$bench = $PSScriptRoot
function Assert-NoFolderLatch {
    # A process we just ended can linger a moment; anything still there after 10 s is not ours.
    for ($i = 0; $i -lt 20 -and (Get-Process FolderLatch -ErrorAction SilentlyContinue); $i++) { Start-Sleep -Milliseconds 500 }
    $p = Get-Process FolderLatch -ErrorAction SilentlyContinue
    if ($p) { throw "A FolderLatch process exists that this script did not start (pid $($p.Id), $($p.Path)) - stopping." }
}

if ($Phase -eq 'startup') {
    $csv = Join-Path $Work 'startup.csv'
    if (-not (Test-Path $csv)) { 'round,variant,temp,windowMs,trayMs,trayCpuMs,trayPrivateMB' | Set-Content $csv }
    for ($r = $StartRound; $r -le $Rounds; $r++) {
        foreach ($v in $Variants) {
            Assert-NoFolderLatch
            $exe = Join-Path $Work "root$v\copy\FolderLatch.exe"
            $ext = Join-Path $Work "ext\$v"
            $cold = $r -le $ColdRounds
            if ($cold -and (Test-Path $ext)) { Remove-Item $ext -Recurse -Force }
            $env:DOTNET_BUNDLE_EXTRACT_BASE_DIR = $ext
            $hcsv = Join-Path $Work 'h.csv'
            $out = & dotnet (Join-Path $Work 'tools\h\Harness.dll') startup $exe $hcsv | Out-String
            if ($out -notmatch 'window after (\d+) ms') { throw "harness failed: $out" }
            $win = [int]$Matches[1]
            Assert-NoFolderLatch
            if ($cold -and (Test-Path $ext)) { Remove-Item $ext -Recurse -Force }
            $tcsv = Join-Path $Work 't.csv'; Remove-Item $tcsv -ErrorAction SilentlyContinue
            & (Join-Path $Work 'tools\pb\PackagingBench.exe') tray $exe $v $tcsv | Out-Null
            $t = (Get-Content $tcsv).Split(',')
            "{0},{1},{2},{3},{4},{5},{6}" -f $r, $v, ($(if ($cold) { 'cold' } else { 'warm' })), $win, $t[1], $t[2], $t[3] | Add-Content $csv
            Write-Host ("round {0} {1} {2}: window {3} ms, tray {4} ms" -f $r, $v, ($(if ($cold) { 'cold' } else { 'warm' })), $win, $t[1])
        }
    }
}
else {
    $res = Join-Path $Work 'idle.txt'
    for ($r = $StartRound; $r -le $Rounds; $r++) {
        foreach ($v in $Variants) {
            Assert-NoFolderLatch
            $env:DOTNET_BUNDLE_EXTRACT_BASE_DIR = Join-Path $Work "ext\$v"
            $exe = Join-Path $Work "root$v\copy\FolderLatch.exe"
            $line = & (Join-Path $bench 'Measure-IdleUsage.ps1') -Exe $exe -Label "$v run$r" -WarmupSeconds $WarmupSeconds -Seconds $Seconds
            $line | Add-Content $res
            Write-Host $line
        }
    }
}
