#Requires -Version 7.0
<#
.SYNOPSIS
  Automated tests for Recover-FolderLatch.ps1, in Windows PowerShell 5.1 and PowerShell 7.

.DESCRIPTION
  Builds real FolderLatch states with the Debug Core (tools/recovery/TestHarness) in two throw-away roots,
  E:\flbench-recover and H:\flbench-recover (each must hold an empty ".folderlatch-bench" file; create them by hand
  first), runs the recovery script on them with -Path ONLY, and checks the result: file lists and hashes unchanged, no
  FolderLatch Deny ACE left (v2 or v1.0), no store, no link, Hidden/System cleared, settings removed (from a FAKE
  settings folder) with a backup in a fake TEMP.

  Safety:
    - The recovery script is always run with -Path (one of the two roots' case folders), never the all-drive scan.
    - -TestSettingsFolder and -AppFolder point to fake folders in the root; -TestSkipRunKey: the registry is never read
      or changed. TEMP is redirected to the root for the child processes.
    - Nothing outside the two roots is created, changed or deleted. Drive G: is never touched.
    - Elevated and other-account cases are NOT covered (tests never elevate): see tools/recovery/README.md.

  The runner itself needs PowerShell 7 (long paths in the checks); the script under test runs in both shells.

.EXAMPLE
  pwsh -File tools/recovery/Test-RecoverFolderLatch.ps1
.EXAMPLE
  pwsh -File tools/recovery/Test-RecoverFolderLatch.ps1 -Shell pwsh
#>
[CmdletBinding()]
param(
    [ValidateSet('both', 'powershell', 'pwsh')][string]$Shell = 'both',
    [switch]$KeepFiles
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 3.0

$Roots = @('E:\flbench-recover', 'H:\flbench-recover')
$Marker = '.folderlatch-bench'
foreach ($r in $Roots) {
    if (-not (Test-Path -LiteralPath (Join-Path $r $Marker) -PathType Leaf)) {
        throw "Refused: $r must exist and hold an empty $Marker file (create it by hand)."
    }
}
$RootE = $Roots[0]; $RootH = $Roots[1]
$Repo = Resolve-Path (Join-Path $PSScriptRoot '..\..')
$Source = Join-Path $PSScriptRoot 'Recover-FolderLatch.ps1'
$ToolDir = Join-Path $RootH 'tool'
$Script = Join-Path $ToolDir 'Recover-FolderLatch.ps1'
$FakeTemp = Join-Path $RootH 'tmp'
$FakeSettings = Join-Path $RootH 'settings'
$FakeApp = Join-Path $RootH 'app'

# ------------------------------------------------------------------------------------------------ harness

$harnessProject = Join-Path $PSScriptRoot 'TestHarness\TestHarness.csproj'
& dotnet build $harnessProject -c Debug -nologo -v q | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'Could not build the test harness.' }
$Harness = Join-Path $PSScriptRoot 'TestHarness\bin\Debug\net10.0-windows\RecoveryTestHarness.exe'

function Invoke-Harness {
    $out = & $Harness @args 2>&1
    if ($LASTEXITCODE -ne 0) { throw "harness $($args -join ' ') failed: $out" }
    return ($out | Select-Object -Last 1)
}

# ------------------------------------------------------------------------------------------------ results

$script:Pass = 0; $script:Fail = 0
$script:Failures = New-Object System.Collections.Generic.List[string]
$script:Case = ''

function Check([bool]$Condition, [string]$What) {
    if ($Condition) { $script:Pass++; Write-Host "    PASS $What" -ForegroundColor Green }
    else { $script:Fail++; $script:Failures.Add("$($script:Case): $What"); Write-Host "    FAIL $What" -ForegroundColor Red }
}

# ------------------------------------------------------------------------------------------------ disk helpers

function New-Tree([string]$Folder, [string[]]$Files) {
    New-Item -ItemType Directory -Path $Folder -Force | Out-Null
    $i = 0
    foreach ($f in $Files) {
        $i++
        $full = Join-Path $Folder $f
        New-Item -ItemType Directory -Path (Split-Path -Parent $full) -Force | Out-Null
        [System.IO.File]::WriteAllText($full, "content $i of $f " + ('x' * ($i * 37)))
    }
}

# Relative path + SHA-256 of every file, relative path of every folder.
function Get-Snapshot([string]$Folder) {
    $base = $Folder.TrimEnd('\').Length + 1
    Get-ChildItem -LiteralPath $Folder -Recurse -Force | Sort-Object FullName | ForEach-Object {
        $rel = $_.FullName.Substring($base)
        if ($_.PSIsContainer) { "D $rel" } else { "F $rel " + (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash }
    }
}

$Everyone = [System.Security.Principal.SecurityIdentifier]::new('S-1-1-0')
function Get-EveryoneDenies([string]$Folder) {
    $hits = @()
    $all = @(Get-Item -LiteralPath $Folder -Force) + @(Get-ChildItem -LiteralPath $Folder -Recurse -Force)
    foreach ($item in $all) {
        $acl = if ($item.PSIsContainer) { [System.IO.FileSystemAclExtensions]::GetAccessControl([System.IO.DirectoryInfo]$item) }
               else { [System.IO.FileSystemAclExtensions]::GetAccessControl([System.IO.FileInfo]$item) }
        foreach ($rule in $acl.GetAccessRules($true, $true, [System.Security.Principal.SecurityIdentifier])) {
            if ($rule.AccessControlType -eq 'Deny' -and $rule.IdentityReference -eq $Everyone) { $hits += $item.FullName }
        }
    }
    return , $hits
}

function Get-Stores([string]$Folder) {
    return , @(Get-ChildItem -LiteralPath $Folder -Recurse -Force -Directory -Filter '.folderlatch-store' -ErrorAction SilentlyContinue)
}

function Get-Links([string]$Folder) {
    return , @(Get-ChildItem -LiteralPath $Folder -Recurse -Force -ErrorAction SilentlyContinue | Where-Object { $_.Attributes -band [IO.FileAttributes]::ReparsePoint })
}

# The visible state of a case folder's top level: names, attributes, SDDL (store included, its content not).
function Get-TopState([string]$Folder) {
    Get-ChildItem -LiteralPath $Folder -Force | Sort-Object Name | ForEach-Object {
        $sddl = (Get-Acl -LiteralPath $_.FullName).Sddl
        "$($_.Name) [$($_.Attributes)] $sddl"
    }
}

function Assert-Restored([string]$OldPath, $Before, [string]$What) {
    Check (Test-Path -LiteralPath $OldPath -PathType Container) "$What is back at its path"
    $item = Get-Item -LiteralPath $OldPath -Force -ErrorAction SilentlyContinue
    if (-not $item) { return }
    Check (-not ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) "$What is a real folder, not a link"
    Check (-not ($item.Attributes -band ([IO.FileAttributes]::Hidden -bor [IO.FileAttributes]::System))) "$What is not Hidden/System"
    $after = Get-Snapshot $OldPath
    Check ((Compare-Object @($Before) @($after) | Measure-Object).Count -eq 0 -and @($after).Count -eq @($Before).Count) "$What has the same $(@($Before).Count) items and hashes"
    Check ((Get-EveryoneDenies $OldPath).Count -eq 0) "$What has no Deny Everyone ACE on any item"
}

# ------------------------------------------------------------------------------------------------ running the script

function Invoke-Recover([string]$Exe, [string[]]$Paths, [string]$Answer = 'Y', [switch]$WhatIf, [string[]]$AppFolders = @(), [string]$CreateBefore = '') {
    $q = { param($s) "'" + $s.Replace("'", "''") + "'" }
    $cmd = '[Console]::OutputEncoding = [Text.Encoding]::UTF8; & ' + (& $q $Script) +
        ' -Path ' + (($Paths | ForEach-Object { & $q $_ }) -join ',') +
        ' -TestSkipRunKey -TestSettingsFolder ' + (& $q $FakeSettings)
    if ($AppFolders.Count -gt 0) { $cmd += ' -AppFolder ' + (($AppFolders | ForEach-Object { & $q $_ }) -join ',') }
    if ($Answer) { $cmd += " -TestAnswer $Answer" }
    if ($WhatIf) { $cmd += ' -WhatIf' }
    if ($CreateBefore) { $cmd += ' -TestCreateBeforePutBack ' + (& $q $CreateBefore) }
    if ($script:ForceNeeded) { $cmd += ' -Force' }
    $cmd += '; exit $LASTEXITCODE'
    $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($cmd))
    $oldTemp = $env:TEMP; $oldTmp = $env:TMP; $oldEnc = [Console]::OutputEncoding
    try {
        $env:TEMP = $FakeTemp; $env:TMP = $FakeTemp
        [Console]::OutputEncoding = [Text.Encoding]::UTF8
        $output = & $Exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand $encoded 2>&1 | Out-String
        $code = $LASTEXITCODE
    } finally {
        $env:TEMP = $oldTemp; $env:TMP = $oldTmp; [Console]::OutputEncoding = $oldEnc
    }
    Write-Verbose $output
    return [pscustomobject]@{ Exit = $code; Output = $output }
}

function Reset-FakeSettings {
    foreach ($d in @($FakeSettings, $FakeApp)) {
        if (Test-Path -LiteralPath $d) { Remove-Item -LiteralPath $d -Recurse -Force }
    }
    New-Item -ItemType Directory -Path $FakeSettings, $FakeApp -Force | Out-Null
    Set-Content -LiteralPath (Join-Path $FakeSettings 'folderlatch2.settings.json') -Value '{"fake":"v3"}' -Encoding utf8
    Set-Content -LiteralPath (Join-Path $FakeApp 'folderlatch.settings.json') -Value '{"fake":"v1"}' -Encoding utf8
}

function Get-Backups { return , @(Get-ChildItem -LiteralPath $FakeTemp -Directory -Filter 'FolderLatch-settings-backup-*' -ErrorAction SilentlyContinue) }

# Cleans a case folder whatever state it is in: the recovery script itself (pwsh) then delete.
function Remove-CaseFolder([string]$Folder) {
    if (-not (Test-Path -LiteralPath $Folder)) { return }
    $dirty = (Get-Stores $Folder).Count -gt 0
    if (-not $dirty) { try { $dirty = (Get-EveryoneDenies $Folder).Count -gt 0 } catch { $dirty = $true } }
    if ($dirty) { [void](Invoke-Recover 'pwsh.exe' @($Folder) 'Y') }
    Remove-Item -LiteralPath $Folder -Recurse -Force
}

# ------------------------------------------------------------------------------------------------ cases

function Test-MultiTwoDrives([string]$Exe, [string]$Tag) {
    $script:Case = "$Tag multi"
    Write-Host "  case: v2 locked + unlocked, several folders on E: and H:, special names, file and folder targets, settings" -ForegroundColor Cyan
    $pe = Join-Path $RootE "$Tag\multi"; $ph = Join-Path $RootH "$Tag\multi"
    $folders = [ordered]@{
        (Join-Path $ph 'My Photos & Co')   = @('locked', @('a b.txt', 'sub dir\c.txt', 'sub dir\deep\d.txt'), @('a b.txt', 'sub dir'))
        (Join-Path $ph '写真フォルダ')        = @('unlocked', @('写真1.jpg', '中\文.txt'), @())
        (Join-Path $ph '中文资料 & 備份')     = @('locked', @('报告.docx', 'x\y.txt'), @('报告.docx'))
        (Join-Path $pe 'Docs')             = @('locked', @('one.txt', 'two\three.txt'), @('two\three.txt'))
        (Join-Path $pe 'Music')            = @('unlocked', @('song.mp3'), @())
    }
    $before = @{}
    foreach ($f in $folders.Keys) {
        New-Tree $f $folders[$f][1]
        $before[$f] = Get-Snapshot $f
        if ($folders[$f][0] -eq 'locked') { [void](Invoke-Harness locked $f @($folders[$f][2])) } else { [void](Invoke-Harness unlocked $f) }
    }
    foreach ($f in $folders.Keys) {
        if ($folders[$f][0] -eq 'locked') { Check (-not (Test-Path -LiteralPath $f)) "set-up: $(Split-Path -Leaf $f) is hidden" }
        else { Check ((Get-Item -LiteralPath $f -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) "set-up: $(Split-Path -Leaf $f) is a link" }
    }
    Reset-FakeSettings
    # The copies the app keeps of a settings file it could not read (plain-text paths, an old code hash; review 2.0.2 B3).
    Set-Content -LiteralPath (Join-Path $FakeSettings 'folderlatch2.settings.damaged.json') -Value '{ damaged' -Encoding utf8
    Set-Content -LiteralPath (Join-Path $FakeSettings 'folderlatch2.settings.damaged-2.json') -Value '{ damaged 2' -Encoding utf8
    Set-Content -LiteralPath (Join-Path $FakeSettings 'folderlatch2.settings.damaged-notes.json') -Value 'not the app''s' -Encoding utf8
    $backupsBefore = (Get-Backups).Count

    $r = Invoke-Recover $Exe @($ph, $pe) 'Y' -AppFolders @($FakeApp)
    Check ($r.Exit -eq 0) "exit code 0 (was $($r.Exit))"
    Check ($r.Output -match 'Put all 5 folder\(s\) back') 'asked once for all 5 folders'
    foreach ($f in $folders.Keys) { Assert-Restored $f $before[$f] (Split-Path -Leaf $f) }
    Check ((Get-Stores $ph).Count -eq 0 -and (Get-Stores $pe).Count -eq 0) 'no store left on E: or H:'
    Check ((Get-Links $ph).Count -eq 0 -and (Get-Links $pe).Count -eq 0) 'no link left'
    Check (-not (Test-Path -LiteralPath (Join-Path $FakeSettings 'folderlatch2.settings.json'))) 'settings file removed'
    Check (-not (Test-Path -LiteralPath (Join-Path $FakeApp 'folderlatch.settings.json'))) 'old settings file next to the app removed'
    Check (-not (Test-Path -LiteralPath (Join-Path $FakeSettings 'folderlatch2.settings.damaged.json')) -and
        -not (Test-Path -LiteralPath (Join-Path $FakeSettings 'folderlatch2.settings.damaged-2.json'))) 'kept damaged settings copies removed'
    Check (Test-Path -LiteralPath (Join-Path $FakeSettings 'folderlatch2.settings.damaged-notes.json')) 'a file that only looks similar is left alone'
    $backups = Get-Backups
    Check ($backups.Count -eq $backupsBefore + 1) 'one settings backup in TEMP'
    if ($backups.Count -gt 0) {
        $newest = $backups | Sort-Object Name | Select-Object -Last 1
        Check (@(Get-ChildItem -LiteralPath $newest.FullName -Filter '*.json').Count -eq 4) 'backup holds both settings files and both damaged copies'
    }
    Check ($r.Output -match 'copy of the settings is in') 'tells where the backup is'

    # Second run: finds nothing, changes nothing.
    $script:Case = "$Tag multi second run"
    $stateH = Get-TopState $ph; $stateE = Get-TopState $pe
    $snaps = @{}; foreach ($f in $folders.Keys) { $snaps[$f] = Get-Snapshot $f }
    $r2 = Invoke-Recover $Exe @($ph, $pe) 'Y'
    Check ($r2.Exit -eq 0) "second run exit code 0 (was $($r2.Exit))"
    Check ($r2.Output -match 'No folders hidden by FolderLatch were found') 'second run finds nothing'
    Check (-not ($r2.Output -match 'Put all')) 'second run asks nothing'
    Check (((Compare-Object @($stateH) @(Get-TopState $ph)) | Measure-Object).Count -eq 0 -and ((Compare-Object @($stateE) @(Get-TopState $pe)) | Measure-Object).Count -eq 0) 'second run changed no name, attribute or ACL'
    $same = $true; foreach ($f in $folders.Keys) { if ((Compare-Object @($snaps[$f]) @(Get-Snapshot $f) | Measure-Object).Count -ne 0) { $same = $false } }
    Check $same 'second run changed no file'
}

function Test-LongPath([string]$Exe, [string]$Tag) {
    $script:Case = "$Tag long path"
    Write-Host '  case: path near MAX_PATH (files inside longer than 260)' -ForegroundColor Cyan
    $parent = Join-Path $RootH "$Tag\long"
    $old = $parent + '\' + ('L' * (250 - $parent.Length - 1))
    $files = @('f.txt', 'sub folder\deep file name with spaces.txt')
    New-Tree $old $files
    $before = Get-Snapshot $old
    [void](Invoke-Harness locked $old 'sub folder\deep file name with spaces.txt')
    Check ($old.Length -eq 250) "set-up: old path is $($old.Length) characters"
    Check (-not (Test-Path -LiteralPath $old)) 'set-up: hidden'
    Reset-FakeSettings
    $r = Invoke-Recover $Exe @($parent) 'Y'
    Check ($r.Exit -eq 0) "exit code 0 (was $($r.Exit))"
    Assert-Restored $old $before 'long-path folder'
    Check ((Get-Stores $parent).Count -eq 0) 'no store left'
}

function Test-V1AndMigrating([string]$Exe, [string]$Tag) {
    $script:Case = "$Tag v1 + mid-conversion"
    Write-Host '  case: FolderLatch 1.0 lock and a folder mid-conversion (M1 done)' -ForegroundColor Cyan
    $parent = Join-Path $RootE "$Tag\v1"
    $v1 = Join-Path $parent 'Old Lock 旧'; $mig = Join-Path $parent 'Converting & 转换'
    New-Tree $v1 @('a.txt', 'b\c.txt', 'b\d\e.txt')
    New-Tree $mig @('m.txt', 'n\o.txt')
    # A 1.0 lock whose Hidden/System was cleared: the scan reads permissions only of hidden folders and of folders it
    # can't list, so this one is found because it can't be listed.
    $vis = Join-Path $parent 'Old visible'
    New-Tree $vis @('v.txt', 'w\x.txt')
    $b1 = Get-Snapshot $v1; $b2 = Get-Snapshot $mig; $b3 = Get-Snapshot $vis
    [void](Invoke-Harness v1 $v1)
    [void](Invoke-Harness v1 $vis)
    [System.IO.File]::SetAttributes($vis, [IO.FileAttributes]::Directory)
    Check (-not ((Get-Item -LiteralPath $vis -Force).Attributes -band ([IO.FileAttributes]::Hidden -bor [IO.FileAttributes]::System))) 'set-up: second 1.0 folder not Hidden/System'
    [void](Invoke-Harness migrating $mig)
    Check ((Get-Item -LiteralPath $v1 -Force).Attributes -band [IO.FileAttributes]::Hidden) 'set-up: 1.0 folder hidden'
    Check (-not (Test-Path -LiteralPath $mig)) 'set-up: converting folder moved into the store'
    Reset-FakeSettings
    $r = Invoke-Recover $Exe @($parent) 'Y'
    Check ($r.Exit -eq 0) "exit code 0 (was $($r.Exit))"
    Check ($r.Output -match 'FolderLatch 1\.0 lock') 'reported as a 1.0 lock'
    Check ($r.Output -match 'mid-conversion') 'reported as mid-conversion'
    Check ($r.Output -match 'Put all 3 folder\(s\) back') 'all three found (a 1.0 lock without Hidden/System too)'
    Assert-Restored $v1 $b1 '1.0 folder'
    Assert-Restored $vis $b3 '1.0 folder without Hidden/System'
    Assert-Restored $mig $b2 'converting folder'
    Check ((Get-Stores $parent).Count -eq 0) 'no store left'
}

function Test-Occupied([string]$Exe, [string]$Tag) {
    $script:Case = "$Tag occupied"
    Write-Host '  case: something else at the old path (refused, nothing touched)' -ForegroundColor Cyan
    $parent = Join-Path $RootH "$Tag\occupied"
    $old = Join-Path $parent 'Busy'
    New-Tree $old @('mine.txt', 'deep\x.txt')
    $before = Get-Snapshot $old
    $idFolder = Invoke-Harness locked $old 'mine.txt'
    $id = Split-Path -Leaf $idFolder
    New-Tree $old @('intruder.txt')
    $intruder = Get-Snapshot $old
    Reset-FakeSettings
    $top = Get-TopState $parent
    $r = Invoke-Recover $Exe @($parent) 'Y'
    Check ($r.Exit -eq 1) "exit code 1 (was $($r.Exit))"
    Check ($r.Output -match 'something else is now at its old path') 'reports the occupied path'
    Check ($r.Output -match [regex]::Escape($idFolder)) 'says where the folder is'
    Check (((Compare-Object @($top) @(Get-TopState $parent)) | Measure-Object).Count -eq 0) 'store and old path untouched (names, attributes, ACLs)'
    Check (((Compare-Object @($intruder) @(Get-Snapshot $old)) | Measure-Object).Count -eq 0) 'the other folder is unchanged'
    Check ((Invoke-Harness state $old $id) -eq 'Conflict') 'FolderLatch still sees it as before (Conflict)'
    Check (Test-Path -LiteralPath (Join-Path $FakeSettings 'folderlatch2.settings.json')) 'settings kept (something was left behind)'

    # The owner moves the other folder away; the next run puts it back.
    Rename-Item -LiteralPath $old -NewName 'Busy (other)'
    $r2 = Invoke-Recover $Exe @($parent) 'Y'
    Check ($r2.Exit -eq 0) "after moving the other folder away: exit code 0 (was $($r2.Exit))"
    Assert-Restored $old $before 'folder'
    Check ((Get-Stores $parent).Count -eq 0) 'no store left'
}

function Test-EmptyFolderAtPath([string]$Exe, [string]$Tag) {
    $script:Case = "$Tag empty folder at the path"
    Write-Host '  case: an EMPTY folder at the old path (a link cut off while it was made): removed, folder put back' -ForegroundColor Cyan
    $parent = Join-Path $RootE "$Tag\emptyatpath"
    $locked = Join-Path $parent 'Was locked'; $unlocked = Join-Path $parent 'Was unlocked'; $full = Join-Path $parent 'Not empty'
    New-Tree $locked @('a.txt', 'b\c.txt'); New-Tree $unlocked @('u.txt'); New-Tree $full @('f.txt')
    $bl = Get-Snapshot $locked; $bu = Get-Snapshot $unlocked
    $idl = Split-Path -Leaf (Invoke-Harness locked $locked 'a.txt')
    $idu = Split-Path -Leaf (Invoke-Harness unlocked $unlocked)
    $idf = Split-Path -Leaf (Invoke-Harness locked $full)
    New-Item -ItemType Directory -Path $locked | Out-Null                      # empty folder where the locked one was
    [System.IO.Directory]::Delete($unlocked)                                     # the link only
    New-Item -ItemType Directory -Path $unlocked | Out-Null
    New-Tree $full @('someone else.txt')                                         # NOT empty: never touched
    $other = Get-Snapshot $full
    Check ((Invoke-Harness state $locked $idl) -eq 'Conflict' -and (Invoke-Harness state $unlocked $idu) -eq 'Conflict') 'set-up: the app reads both as Conflict'
    Reset-FakeSettings

    $r = Invoke-Recover $Exe @($parent) 'Y'
    Check ($r.Exit -eq 1) "exit code 1: the occupied one is left behind (was $($r.Exit))"
    Check ($r.Output -match 'Put all 2 folder\(s\) back') 'both empty-folder cases are listed to put back'
    Check (([regex]::Matches($r.Output, 'an EMPTY folder is at its old path')).Count -eq 2) 'the list says an empty folder is at their old path'
    Check ($r.Output -match 'something else is now at its old path') 'the not-empty one is reported, not changed'
    Assert-Restored $locked $bl 'locked folder'
    Assert-Restored $unlocked $bu 'unlocked folder'
    Check (((Compare-Object @($other) @(Get-Snapshot $full)) | Measure-Object).Count -eq 0) 'the not-empty folder at the path is unchanged'
    Check ((Invoke-Harness state $full $idf) -eq 'Conflict') 'its own folder stays in the store'
    Rename-Item -LiteralPath $full -NewName 'Not empty (other)'
    $r2 = Invoke-Recover $Exe @($parent) 'Y'
    Check ($r2.Exit -eq 0) "after moving it away: exit code 0 (was $($r2.Exit))"
    Check ((Get-Stores $parent).Count -eq 0) 'no store left'
}

function Test-EmptyFolderChanged([string]$Exe, [string]$Tag) {
    $script:Case = "$Tag empty folder changed"
    Write-Host '  case: the listed empty folder gets a file before the put-back, or can''t be removed (in use): left alone' -ForegroundColor Cyan
    $parent = Join-Path $RootH "$Tag\emptychanged"
    $a = Join-Path $parent 'Gets a file'; $b = Join-Path $parent 'In use'
    New-Tree $a @('a.txt', 'x\y.txt'); New-Tree $b @('b.txt')
    $ba = Get-Snapshot $a; $bb = Get-Snapshot $b
    $ida = Split-Path -Leaf (Invoke-Harness locked $a 'a.txt')
    $idb = Split-Path -Leaf (Invoke-Harness locked $b)
    New-Item -ItemType Directory -Path $a, $b | Out-Null
    Reset-FakeSettings
    # b: a process (no children) whose current folder is the empty folder: it holds a handle, so RemoveDirectory fails.
    $holder = Start-Process -FilePath "$env:SystemRoot\System32\PING.EXE" -ArgumentList '-n', '120', '127.0.0.1' -WorkingDirectory $b -WindowStyle Hidden -PassThru
    try {
        Start-Sleep -Milliseconds 500
        $r = Invoke-Recover $Exe @($parent) 'Y' -CreateBefore (Join-Path $a 'put in meanwhile.txt')
    } finally {
        if (-not $holder.HasExited) { $holder.Kill() }
        $holder.WaitForExit(5000) | Out-Null
    }
    Check ($r.Exit -eq 1) "exit code 1: both left behind (was $($r.Exit))"
    Check ($r.Output -match 'Put all 2 folder\(s\) back') 'both were listed to put back'
    Check ($r.Output -match 'something was put into the empty folder|something else is now at its old path') 'the changed one is reported and left alone'
    Check ((Test-Path -LiteralPath (Join-Path $a 'put in meanwhile.txt')) -and @(Get-ChildItem -LiteralPath $a -Force).Count -eq 1) 'the file put in meanwhile is untouched'
    Check ((Test-Path -LiteralPath $b -PathType Container) -and @(Get-ChildItem -LiteralPath $b -Force).Count -eq 0) 'the folder in use is still there'
    Check ((Invoke-Harness state $a $ida) -eq 'Conflict' -and (Invoke-Harness state $b $idb) -eq 'Conflict') 'both folders still in their storage'
    Check (Test-Path -LiteralPath (Join-Path $FakeSettings 'folderlatch2.settings.json')) 'settings kept (something was left behind)'

    Remove-Item -LiteralPath (Join-Path $a 'put in meanwhile.txt')
    $r2 = Invoke-Recover $Exe @($parent) 'Y'
    Check ($r2.Exit -eq 0) "then: exit code 0 (was $($r2.Exit))"
    Assert-Restored $a $ba 'folder that got a file'
    Assert-Restored $b $bb 'folder that was in use'
    Check ((Get-Stores $parent).Count -eq 0) 'no store left'
}

function Test-SystemOnly([string]$Exe, [string]$Tag) {
    $script:Case = "$Tag System only"
    Write-Host '  case: a folder with its own System and Read-only attributes (no Hidden): both kept' -ForegroundColor Cyan
    $parent = Join-Path $RootE "$Tag\systemonly"
    $old = Join-Path $parent 'Own system'
    New-Tree $old @('s.txt', 'd\t.txt')
    [System.IO.File]::SetAttributes($old, [IO.FileAttributes]::Directory -bor [IO.FileAttributes]::System -bor [IO.FileAttributes]::ReadOnly)
    $before = Get-Snapshot $old
    [void](Invoke-Harness locked $old 's.txt')
    Reset-FakeSettings
    $r = Invoke-Recover $Exe @($parent) 'Y'
    Check ($r.Exit -eq 0) "exit code 0 (was $($r.Exit))"
    $item = Get-Item -LiteralPath $old -Force -ErrorAction SilentlyContinue
    Check ($null -ne $item -and -not ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) 'back at its path as a real folder'
    if ($item) {
        Check ([bool]($item.Attributes -band [IO.FileAttributes]::System) -and [bool]($item.Attributes -band [IO.FileAttributes]::ReadOnly) -and -not ($item.Attributes -band [IO.FileAttributes]::Hidden)) "own System and Read-only kept, not Hidden ($($item.Attributes))"
        [System.IO.File]::SetAttributes($old, [IO.FileAttributes]::Directory)
    }
    Check ((Compare-Object @($before) @(Get-Snapshot $old) | Measure-Object).Count -eq 0) 'same items and hashes'
    Check ((Get-EveryoneDenies $old).Count -eq 0) 'no Deny Everyone left'
    Check ((Get-Stores $parent).Count -eq 0) 'no store left'
}

function Test-HardLinkAndHidden([string]$Exe, [string]$Tag) {
    $script:Case = "$Tag hard link + Hidden"
    Write-Host '  case: an old deny on a hard-linked target (its ID opens under the outside name); the folder''s own Hidden stays' -ForegroundColor Cyan
    $parent = Join-Path $RootH "$Tag\hardlink"
    $old = Join-Path $parent 'Own hidden'
    New-Tree $old @('a.txt', 'linked.txt', 'd\e.txt')
    [System.IO.File]::SetAttributes($old, [IO.FileAttributes]::Directory -bor [IO.FileAttributes]::Hidden)
    $before = Get-Snapshot $old
    $id = Split-Path -Leaf (Invoke-Harness locked $old 'a.txt')
    $outside = Join-Path $parent 'outside-name.txt'
    [void](Invoke-Harness hardlink-deny $old $id 'linked.txt' $outside)
    $blocked = $false; try { [void][System.IO.File]::ReadAllText($outside) } catch { $blocked = $true }
    Check $blocked 'set-up: the outside name is blocked too'
    Reset-FakeSettings

    $r = Invoke-Recover $Exe @($parent) 'Y'
    Check ($r.Exit -eq 0) "exit code 0 (was $($r.Exit))"
    Check (Test-Path -LiteralPath $old -PathType Container) 'folder is back at its path'
    $item = Get-Item -LiteralPath $old -Force
    Check (-not ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) 'a real folder, not a link'
    Check ([bool]($item.Attributes -band [IO.FileAttributes]::Hidden)) 'the folder''s own Hidden attribute is kept'
    Check (-not ($item.Attributes -band [IO.FileAttributes]::System)) 'not System'
    Check ((Compare-Object @($before) @(Get-Snapshot $old) | Measure-Object).Count -eq 0) 'same items and hashes'
    Check ((Get-EveryoneDenies $parent).Count -eq 0) 'no Deny Everyone left (the hard-linked file included)'
    Check ([System.IO.File]::ReadAllText($outside) -eq [System.IO.File]::ReadAllText((Join-Path $old 'linked.txt'))) 'the outside name opens'
    Check ((Get-Stores $parent).Count -eq 0) 'no store left'
}

function Test-MissingOrigin([string]$Exe, [string]$Tag) {
    $script:Case = "$Tag missing origin"
    Write-Host '  case: origin file missing (never guessed, left where it is)' -ForegroundColor Cyan
    $parent = Join-Path $RootE "$Tag\noorigin"
    $old = Join-Path $parent 'Lost name'
    New-Tree $old @('a.txt', 'b\c.txt')
    $before = Get-Snapshot $old
    $idFolder = Invoke-Harness locked $old 'a.txt'
    $id = Split-Path -Leaf $idFolder
    [void](Invoke-Harness drop-origin $old $id)
    Reset-FakeSettings
    $top = Get-TopState $parent
    $r = Invoke-Recover $Exe @($parent) 'Y'
    Check ($r.Exit -eq 1) "exit code 1 (was $($r.Exit))"
    Check ($r.Output -match 'is missing') 'reports the missing origin'
    Check ($r.Output -match [regex]::Escape($idFolder)) 'says where the folder is'
    Check (-not (Test-Path -LiteralPath $old)) 'no folder made up at any path'
    Check (((Compare-Object @($top) @(Get-TopState $parent)) | Measure-Object).Count -eq 0) 'store untouched'
    Check ((Invoke-Harness state $old $id) -eq 'Locked') 'folder still locked in its store'

    [void](Invoke-Harness write-origin $old $id)
    $r2 = Invoke-Recover $Exe @($parent) 'Y'
    Check ($r2.Exit -eq 0) "with the origin back: exit code 0 (was $($r2.Exit))"
    Assert-Restored $old $before 'folder'
    Check ((Get-Stores $parent).Count -eq 0) 'no store left'
}

function Test-DamagedRecord([string]$Exe, [string]$Tag) {
    $script:Case = "$Tag damaged record"
    Write-Host '  case: deny record damaged (every item checked; file and folder targets unblocked)' -ForegroundColor Cyan
    $parent = Join-Path $RootH "$Tag\damaged"
    $old = Join-Path $parent 'Record gone'
    New-Tree $old @('t1.txt', 'keep.txt', 'td\t2.txt', 'td\deeper\t3.txt')
    $before = Get-Snapshot $old
    $idFolder = Invoke-Harness locked $old 't1.txt' 'td' 'td\deeper\t3.txt'
    $id = Split-Path -Leaf $idFolder
    [void](Invoke-Harness damage-record $old $id)
    Reset-FakeSettings
    $r = Invoke-Recover $Exe @($parent) 'Y'
    Check ($r.Exit -eq 0) "exit code 0 (was $($r.Exit))"
    Check ($r.Output -match 'list of blocked files is damaged') 'reports the damaged record'
    Assert-Restored $old $before 'folder'
    Check ((Get-Stores $parent).Count -eq 0) 'no store left'
}

function Test-TornRecord([string]$Exe, [string]$Tag) {
    $script:Case = "$Tag torn record"
    Write-Host '  case: deny record whose last line is cut inside a multi-byte character (read leniently, no sweep)' -ForegroundColor Cyan
    $parent = Join-Path $RootH "$Tag\torn"
    $old = Join-Path $parent 'Torn list'
    New-Tree $old @('t1.txt', 'keep.txt', 'td\t2.txt')
    $before = Get-Snapshot $old
    $idFolder = Invoke-Harness locked $old 't1.txt' 'td'
    $id = Split-Path -Leaf $idFolder
    [void](Invoke-Harness tear-record $old $id)
    Reset-FakeSettings
    $r = Invoke-Recover $Exe @($parent) 'Y'
    Check ($r.Exit -eq 0) "exit code 0 (was $($r.Exit))"
    Check (-not ($r.Output -match 'list of blocked files is damaged')) 'the torn record is not reported as damaged'
    Assert-Restored $old $before 'folder'
    Check ((Get-Stores $parent).Count -eq 0) 'no store left'
}

function Test-DamagedRecordUnlocked([string]$Exe, [string]$Tag) {
    $script:Case = "$Tag damaged record, unlocked"
    Write-Host '  case: deny record damaged on a folder with a link at its path (swept before the record is deleted)' -ForegroundColor Cyan
    $parent = Join-Path $RootE "$Tag\damaged-unlocked"
    $old = Join-Path $parent 'Link and denies'
    New-Tree $old @('t1.txt', 'keep.txt', 'td\t2.txt')
    $before = Get-Snapshot $old
    $idFolder = Invoke-Harness locked $old 't1.txt' 'td'
    $id = Split-Path -Leaf $idFolder
    [void](Invoke-Harness relink $old $id)
    [void](Invoke-Harness damage-record $old $id)
    Reset-FakeSettings
    $r = Invoke-Recover $Exe @($parent) 'Y'
    Check ($r.Exit -eq 0) "exit code 0 (was $($r.Exit))"
    Check ($r.Output -match 'list of blocked files is damaged') 'reports the damaged record'
    Assert-Restored $old $before 'folder'
    Check ((Get-Stores $parent).Count -eq 0) 'no store left'
}

function Test-MigratingBeforeMove([string]$Exe, [string]$Tag) {
    $script:Case = "$Tag mid-conversion before the move"
    Write-Host '  case: conversion from 1.0 cut off after the origin file, before the move' -ForegroundColor Cyan
    $parent = Join-Path $RootH "$Tag\m1cut"
    $old = Join-Path $parent 'Half way'
    New-Tree $old @('p.txt', 'q\r.txt')
    $before = Get-Snapshot $old
    [void](Invoke-Harness migrating-before-move $old)
    Check ((Get-Stores $parent).Count -eq 1) 'set-up: store with an origin, folder still at its path'
    Reset-FakeSettings
    $r = Invoke-Recover $Exe @($parent) 'Y'
    Check ($r.Exit -eq 0) "exit code 0 (was $($r.Exit))"
    Check ($r.Output -match 'mid-conversion from FolderLatch 1\.0 \(not moved yet\)') 'reported as mid-conversion (not moved yet)'
    Assert-Restored $old $before 'folder'
    Check ((Get-Stores $parent).Count -eq 0) 'store and origin removed'
}

function Test-DuplicateOrigin([string]$Exe, [string]$Tag) {
    $script:Case = "$Tag duplicate origin"
    Write-Host '  case: two storage folders claim the same old path (never guessed)' -ForegroundColor Cyan
    $parent = Join-Path $RootE "$Tag\dup"
    $a = Join-Path $parent 'Alpha'; $b = Join-Path $parent 'Beta'
    New-Tree $a @('a.txt'); New-Tree $b @('b.txt')
    $ba = Get-Snapshot $a; $bb = Get-Snapshot $b
    $ida = Split-Path -Leaf (Invoke-Harness locked $a 'a.txt')
    $idb = Split-Path -Leaf (Invoke-Harness locked $b)
    [void](Invoke-Harness write-origin $a $idb)   # Beta's origin now also names Alpha
    Reset-FakeSettings
    $top = Get-TopState $parent
    $r = Invoke-Recover $Exe @($parent) 'Y'
    Check ($r.Exit -eq 1) "exit code 1 (was $($r.Exit))"
    Check ($r.Output -match '2 storage folders claim this same old path') 'reports the duplicate'
    Check (((Compare-Object @($top) @(Get-TopState $parent)) | Measure-Object).Count -eq 0) 'nothing changed'
    Check ((Invoke-Harness state $a $ida) -eq 'Locked' -and (Invoke-Harness state $b $idb) -eq 'Locked') 'both still locked in the store'
    Check (Test-Path -LiteralPath (Join-Path $FakeSettings 'folderlatch2.settings.json')) 'settings kept'

    [void](Invoke-Harness write-origin $b $idb)
    $r2 = Invoke-Recover $Exe @($parent) 'Y'
    Check ($r2.Exit -eq 0) "with the origin fixed: exit code 0 (was $($r2.Exit))"
    Assert-Restored $a $ba 'Alpha'; Assert-Restored $b $bb 'Beta'
    Check ((Get-Stores $parent).Count -eq 0) 'no store left'
}

function Test-QuickPass([string]$Exe, [string]$Tag) {
    $script:Case = "$Tag quick pass"
    Write-Host '  case: quick check of the places the settings name (in scope only; a damaged settings file is skipped)' -ForegroundColor Cyan
    $base = Join-Path $RootE "$Tag\quick"
    $scope = Join-Path $base 'in'
    $listed = Join-Path $scope 'Listed 写真'; $old = Join-Path $scope 'Old one'
    $elsewhere = Join-Path $base 'out\Elsewhere'
    New-Tree $listed @('p.txt', 'q\r.txt'); New-Tree $old @('o.txt'); New-Tree $elsewhere @('e.txt')
    $bl = Get-Snapshot $listed; $bo = Get-Snapshot $old
    [void](Invoke-Harness locked $listed 'p.txt')
    [void](Invoke-Harness v1 $old)
    $ide = Split-Path -Leaf (Invoke-Harness locked $elsewhere)
    Reset-FakeSettings
    # As the app writes it (non-ASCII escaped); the out-of-scope folder is listed too. The old settings file is damaged.
    $json = [ordered]@{ SchemaVersion = 3; Folders = @(@{ Path = $listed; Status = 'Adopted' }, @{ Path = $old; Status = 'NotAdopted' }, @{ Path = $elsewhere; Status = 'Adopted' }) } |
        ConvertTo-Json -Depth 4 -EscapeHandling EscapeNonAscii
    [System.IO.File]::WriteAllText((Join-Path $FakeSettings 'folderlatch2.settings.json'), $json)
    [System.IO.File]::WriteAllText((Join-Path $FakeApp 'folderlatch.settings.json'), '{ not json')

    $r = Invoke-Recover $Exe @($scope) 'Y' -AppFolders @($FakeApp)
    Check ($r.Exit -eq 0) "exit code 0 (was $($r.Exit))"
    Check ($r.Output -match 'Quick check \(2 settings file\(s\), drive roots\): 1 FolderLatch storage folder\(s\), 1 1\.0 lock\(s\)') 'quick check found the store and the 1.0 lock the settings name (in scope only)'
    Check ($r.Output -match 'Put all 2 folder\(s\) back') 'each folder listed once (quick check and full scan merged)'
    Check ($r.Output -match '\b[EH]: scanned in ') 'reports the scan time per drive'
    Assert-Restored $listed $bl 'listed folder'
    Assert-Restored $old $bo 'listed 1.0 folder'
    Check ((Invoke-Harness state $elsewhere $ide) -eq 'Locked') 'a listed folder outside -Path is left alone'
    Check ((Get-Stores $scope).Count -eq 0) 'no store left in scope'
}

function Test-WhatIfAndNo([string]$Exe, [string]$Tag) {
    $script:Case = "$Tag WhatIf / No"
    Write-Host '  case: -WhatIf and answering N change nothing' -ForegroundColor Cyan
    $parent = Join-Path $RootE "$Tag\whatif"
    $a = Join-Path $parent 'Locked one'; $b = Join-Path $parent 'Unlocked one'; $c = Join-Path $parent 'Old one'
    New-Tree $a @('1.txt'); New-Tree $b @('2.txt'); New-Tree $c @('3.txt')
    $ba = Get-Snapshot $a; $bb = Get-Snapshot $b; $bc = Get-Snapshot $c
    $ida = Split-Path -Leaf (Invoke-Harness locked $a '1.txt')
    $idb = Split-Path -Leaf (Invoke-Harness unlocked $b)
    [void](Invoke-Harness v1 $c)
    Reset-FakeSettings
    $top = Get-TopState $parent

    $r = Invoke-Recover $Exe @($parent) '' -WhatIf
    Check ($r.Exit -eq 0) "-WhatIf exit code 0 (was $($r.Exit))"
    Check ($r.Output -match '-WhatIf: would put back: .*Locked one' -and $r.Output -match '-WhatIf: nothing was changed') '-WhatIf shows what it would do'
    Check (((Compare-Object @($top) @(Get-TopState $parent)) | Measure-Object).Count -eq 0) '-WhatIf changed nothing at the top level (names, attributes, ACLs)'
    Check ((Invoke-Harness state $a $ida) -eq 'Locked' -and (Invoke-Harness state $b $idb) -eq 'Unlocked') '-WhatIf: FolderLatch states unchanged'
    Check (Test-Path -LiteralPath (Join-Path $FakeSettings 'folderlatch2.settings.json')) '-WhatIf: settings kept'

    $r = Invoke-Recover $Exe @($parent) 'N'
    Check ($r.Exit -eq 1) "answer N: exit code 1 (found, not done; was $($r.Exit))"
    Check ($r.Output -match 'Nothing was changed') 'answer N: says nothing was changed'
    Check (((Compare-Object @($top) @(Get-TopState $parent)) | Measure-Object).Count -eq 0) 'answer N changed nothing'
    Check ((Invoke-Harness state $a $ida) -eq 'Locked' -and (Invoke-Harness state $b $idb) -eq 'Unlocked') 'answer N: FolderLatch states unchanged'
    Check (Test-Path -LiteralPath (Join-Path $FakeSettings 'folderlatch2.settings.json')) 'answer N: settings kept'

    $r = Invoke-Recover $Exe @($parent) 'Y'
    Check ($r.Exit -eq 0) "then Y: exit code 0 (was $($r.Exit))"
    Assert-Restored $a $ba 'locked one'; Assert-Restored $b $bb 'unlocked one'; Assert-Restored $c $bc 'old one'
}

# ------------------------------------------------------------------------------------------------ main

$script:ForceNeeded = @(Get-Process -Name 'FolderLatch' -ErrorAction SilentlyContinue).Count -gt 0
if ($script:ForceNeeded) {
    Write-Host 'Note: a FolderLatch is running (the owner''s). The script is run with -Force; it only ever sees the test roots.' -ForegroundColor Yellow
}

New-Item -ItemType Directory -Path $ToolDir, $FakeTemp -Force | Out-Null
Copy-Item -LiteralPath $Source -Destination $Script -Force

$shells = switch ($Shell) { 'both' { @('powershell.exe', 'pwsh.exe') } 'powershell' { @('powershell.exe') } 'pwsh' { @('pwsh.exe') } }
$totals = [ordered]@{}
foreach ($exe in $shells) {
    $tag = if ($exe -eq 'powershell.exe') { 'ps51' } else { 'ps7' }
    $version = & $exe -NoProfile -Command '$PSVersionTable.PSVersion.ToString()'
    Write-Host "== $exe ($version)" -ForegroundColor Cyan
    foreach ($r in $Roots) { $d = Join-Path $r $tag; if (Test-Path -LiteralPath $d) { Remove-CaseFolder $d } }
    $p0 = $script:Pass; $f0 = $script:Fail
    foreach ($case in @('Test-MultiTwoDrives', 'Test-LongPath', 'Test-V1AndMigrating', 'Test-Occupied', 'Test-EmptyFolderAtPath', 'Test-EmptyFolderChanged', 'Test-SystemOnly', 'Test-HardLinkAndHidden', 'Test-MissingOrigin', 'Test-DamagedRecord', 'Test-TornRecord', 'Test-DamagedRecordUnlocked', 'Test-MigratingBeforeMove', 'Test-DuplicateOrigin', 'Test-QuickPass', 'Test-WhatIfAndNo')) {
        try {
            & $case $exe $tag
        } catch {
            Check $false "$case threw: $($_.Exception.Message)"
        }
    }
    $totals[$exe] = "$($script:Pass - $p0) PASS, $($script:Fail - $f0) FAIL"
    if (-not $KeepFiles) { foreach ($r in $Roots) { Remove-CaseFolder (Join-Path $r $tag) } }
}

if (-not $KeepFiles) {
    foreach ($d in @($ToolDir, $FakeTemp, $FakeSettings, $FakeApp)) { if (Test-Path -LiteralPath $d) { Remove-Item -LiteralPath $d -Recurse -Force } }
}

Write-Host ''
foreach ($k in $totals.Keys) { Write-Host "$k : $($totals[$k])" }
if ($script:Failures.Count -gt 0) {
    Write-Host 'Failures:' -ForegroundColor Red
    $script:Failures | ForEach-Object { Write-Host "  $_" -ForegroundColor Red }
    exit 1
}
Write-Host "All $($script:Pass) checks passed." -ForegroundColor Green
exit 0
