#Requires -Version 7
<#
.SYNOPSIS
  Read-only report of the test environment: per folder what is at its path, lock style, attributes, store, file counts.
.DESCRIPTION
  Never changes anything and never lists a locked folder: a folder with a Deny entry (old style) or a store with a
  Deny entry is reported from its attributes and ACL only. Counting is by the known layout (known files present, the
  top level); -Full also counts every file and folder (slow on Private-Big) and compares with the expected numbers
  from testenv.json. States: Unlocked, Locked-v1 (old-style inherited Deny Everyone), Junction (v2 unlocked: a junction to
  the store), Absent+store (v2 locked or released from outside: path missing, store present), Missing, Odd.
.NOTES
  Status column: the folder's Status (NotAdopted, Pending, Adopted, Migrating, plus 'id saved' when the DPAPI-protected
  Id is present) from app-v2\folderlatch2.settings.json, if that file exists. The Id itself is never decoded; paths
  still come from the state of the disk and the store's .origin/.denies files.
.PARAMETER Full
  Count all files and folders in listable folders.
.PARAMETER Quiet
  Print nothing; return an object with Folders, Stores, Running, RunKey (for tests).
#>
[CmdletBinding()]
param(
    [string]$ERoot = 'E:\FolderLatch-Test',
    [string]$HRoot = 'H:\FolderLatch-Test',
    [switch]$Full,
    [switch]$Quiet
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'TestEnv.Common.ps1')
$te = Get-ValidatedEnv $ERoot $HRoot
$manifest = Read-Manifest $te.ERoot
$expected = @{}
if ($manifest) { foreach ($m in $manifest.Folders) { $expected[$m.Name] = $m } }

function Get-FolderReport($f) {
    $path = $f.Path
    $attr = Get-AttrSafe $path
    $storePath = Join-Path $f.Root $script:StoreName
    $storeAttr = Get-AttrSafe $storePath
    $r = [ordered]@{
        Name = $f.Name; Path = $path; State = ''; Status = ''; Attributes = ''; Deny = ''; Junction = ''; Listable = $false
        KnownFiles = ''; TopLevel = ''; Files = ''; Folders = ''; Note = ''
    }
    if ($null -eq $attr) {
        $r.State = if ($null -ne $storeAttr) { 'Absent+store' } else { 'Missing' }
        $r.Note = if ($null -ne $storeAttr) { 'path absent, store present: v2 locked (or released from outside)' } else { '' }
        return [pscustomobject]$r
    }
    $r.Attributes = ($attr.ToString() -replace 'Directory, ?', '' -replace '^Directory$', 'Normal')
    $isLink = ($attr -band [IO.FileAttributes]::ReparsePoint) -ne 0
    $deny = @(Get-EveryoneDeny $path)
    if ($deny.Count) { $r.Deny = (($deny | ForEach-Object { "{0}{1}" -f $_.Rights, $(if ($_.OldStyle) { ' (OI)(CI)' } else { '' }) }) -join '; ') }
    if ($isLink) {
        $t = (Get-Item -LiteralPath $path -Force).Target
        $r.Junction = "-> $($t -join ',')"
        $r.State = if ($deny.Count) { 'Junction (denied?)' } else { 'Junction' }
    } elseif ($deny | Where-Object OldStyle) {
        $r.State = 'Locked-v1'
    } elseif ($deny.Count) {
        $r.State = 'Odd (v2-style deny on real folder)'
    } elseif ($attr -band ([IO.FileAttributes]::Hidden -bor [IO.FileAttributes]::System)) {
        $r.State = 'Odd (hidden/system, no deny)'
    } else {
        $r.State = 'Unlocked'
    }
    $listable = ($r.State -in 'Unlocked', 'Junction')
    $r.Listable = $listable
    if ($listable) {
        try {
            $known = @(Get-KnownFiles $f.Name)
            $present = @($known | Where-Object { Test-Path -LiteralPath (Join-Path $path $_) }).Count
            $r.KnownFiles = "$present/$($known.Count)"
            $r.TopLevel = @(Get-ChildItem -LiteralPath $path -Force -ErrorAction Stop).Count
            if ($Full) {
                $all = @(Get-ChildItem -LiteralPath $path -Recurse -Force -ErrorAction SilentlyContinue)
                $r.Files = @($all | Where-Object { -not $_.PSIsContainer }).Count
                $r.Folders = @($all | Where-Object { $_.PSIsContainer }).Count
                if ($expected.ContainsKey($f.Name)) {
                    $e = $expected[$f.Name]
                    $ok = ($r.Files -eq $e.ExpectedFiles -and $r.Folders -eq $e.ExpectedFolders)
                    $r.Note = if ($ok) { 'counts match testenv.json' } else { "expected $($e.ExpectedFiles) files / $($e.ExpectedFolders) folders" }
                }
            }
        } catch {
            $r.Listable = $false
            $r.Note = "cannot list: $($_.Exception.Message)"
        }
    }
    [pscustomobject]$r
}

function Get-StoreReport($root) {
    $store = Join-Path $root $script:StoreName
    $a = Get-AttrSafe $store
    if ($null -eq $a) { return [pscustomobject]@{ Store = $store; Exists = $false; Attributes = ''; Deny = ''; Entries = '' } }
    $deny = @(Get-EveryoneDeny $store)
    $entries = if ($deny.Count) { '(hidden by deny: not listed)' }
               else { (@(Get-ChildItem -LiteralPath $store -Force | ForEach-Object { $_.Name }) -join ', ') }
    [pscustomobject]@{ Store = $store; Exists = $true; Attributes = $a.ToString(); Deny = ($deny.Count -gt 0); Entries = $entries }
}

$v3Status = Read-V3Status (Join-Path $te.ERoot 'app-v2\folderlatch2.settings.json')
$reports = @()
foreach ($f in @($te.Folders) + @($te.Control) + @($te.Japanese)) {
    if (Test-Exists $f.Root) {
        $rep = Get-FolderReport $f
        if ($v3Status) { $rep.Status = $(if ($v3Status.ContainsKey((Get-FullPathSafe $f.Path))) { $v3Status[(Get-FullPathSafe $f.Path)] } else { '(not in app-v2 settings)' }) }
        $reports += $rep
    }
}
$stores = @()
foreach ($r in $te.ExistingRoots) { $stores += Get-StoreReport $r }
$running = @(Get-Process -Name FolderLatch -ErrorAction SilentlyContinue | ForEach-Object { "PID $($_.Id) $($_.Path)" })
$rk = Get-RunKeyValueInfo

if (-not $Quiet) {
    Write-Host "Roots: $($te.ExistingRoots -join ', ')"
    $reports | Format-Table Name, State, Status, Attributes, Deny, Junction, KnownFiles, TopLevel, Files, Folders, Note -AutoSize | Out-Host
    $stores | Format-Table Store, Exists, Attributes, Deny, Entries -AutoSize | Out-Host
    Write-Host ("FolderLatch running: {0}" -f $(if ($running) { $running -join '; ' } else { 'no' }))
    Write-Host ("Run key FolderLatch: {0}" -f $(if ($rk.Existed) { $rk.Value } else { '(absent)' }))
    foreach ($app in 'app-v1', 'app-v2') {
        $d = Join-Path $te.ERoot $app
        Write-Host ("{0}: exe {1}, settings {2}" -f $app, (Test-Path "$d\FolderLatch.exe"),
            ((@(Get-ChildItem -LiteralPath $d -Filter 'folderlatch*.settings.json' -ErrorAction SilentlyContinue) | ForEach-Object Name) -join ', '))
    }
}
if ($Quiet) { [pscustomobject]@{ Folders = $reports; Stores = $stores; Running = $running; RunKey = $rk } }
