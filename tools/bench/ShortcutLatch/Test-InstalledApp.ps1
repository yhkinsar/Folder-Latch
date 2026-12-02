<#
.SYNOPSIS
  What happens when a REAL program (VS Code, user installer) is installed inside a FolderLatch "option 1" folder
  (junction swap + shortcut deny, the ShortcutLatch prototype) and the folder is then locked?

.DESCRIPTION
  Case A: adopt an empty test folder first, install through the junction path.
  Case B: install into a plain folder, then adopt it (adoption must fail cleanly while the program runs).
  Both: record what the installer wrote, launch the program, lock (the installer's Start Menu/Desktop shortcuts are the
  shortcut sources), probe launch paths while locked, unlock, probe again, uninstall, clean up.

  Safety (see tools/bench/README.md): throw-away root under E:\flbench-lockscale (marker file), never drive G:, no elevation,
  no registry writes by this script (read-only snapshots; the INSTALLER writes its own entries, the UNINSTALLER removes them),
  Code is always started with --user-data-dir / --extensions-dir inside -Scratch, and only processes this script started are
  ended (by PID tree, never by name). The installer must be verified (Authenticode, Microsoft Corporation) by the caller first;
  this script re-checks the signature and stops if it is not valid.

.EXAMPLE
  pwsh -NoProfile -File Test-InstalledApp.ps1 -Case A -Installer <...>\VSCodeUserSetup.exe -Scratch <scratch> -Root E:\flbench-lockscale\vscA -OutDir docs\benchmarks\2026-12-02
#>
param(
    [Parameter(Mandatory)][ValidateSet('A', 'B')][string]$Case,
    [Parameter(Mandatory)][string]$Installer,
    [Parameter(Mandatory)][string]$Scratch,
    [Parameter(Mandatory)][string]$Root,
    [Parameter(Mandatory)][string]$OutDir,
    [string]$SL = (Join-Path $PSScriptRoot 'bin\Release\net10.0-windows\ShortcutLatch.exe')
)
$ErrorActionPreference = 'Stop'
$null = New-Item -ItemType Directory -Force $OutDir
$Root = [IO.Path]::GetFullPath($Root).TrimEnd('\')
if ($Root -notlike 'E:\flbench-lockscale\*' -or $Root -match '^[gG]:') { throw "Root must be under E:\flbench-lockscale: $Root" }
$notes = Join-Path $OutDir "installed-app-case$Case-notes.txt"
$csv = Join-Path $OutDir "installed-app-case$Case.csv"
Start-Transcript -Path $notes -Force |Stop-AllMine
Stop-Transcript | Out-Null
# Redact the account name and scratch path from the committed notes (localised .NET messages stay as they are).
foreach ($f in $notes, $csv) {
    $t = Get-Content $f -Raw -Encoding utf8
    $t = $t.Replace($env:USERPROFILE, '%USERPROFILE%').Replace($Scratch, '<scratchpad>').Replace($env:USERNAME, '<user>')
    Set-Content $f $t -Encoding utf8 -NoNewline
}
'case,phase,item,result,detail' | Set-Content $csv -Encoding utf8

$Uninst = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{771FD6B0-FA20-440A-A002-3B3BAC16DC50}_is1'
$udd = Join-Path $Scratch 'vsc-data'
$ext = Join-Path $Scratch 'vsc-ext'
$mine = [System.Collections.Generic.List[int]]::new()   # PIDs of Code processes this script started
$tree = Join-Path $Root 'tree'
$inst = Join-Path $tree 'VSCode'

function Rec($phase, $item, $result, $detail = '') {
    $row = '{0},{1},"{2}","{3}","{4}"' -f $Case, $phase, ($item -replace '"', "'"), ($result -replace '"', "'"), (($detail -replace '"', "'") -replace '\r?\n', ' | ')
    Add-Content $csv $row -Encoding utf8
    Write-Host ("[{0}] {1}: {2} -> {3} {4}" -f $phase, $Case, $item, $result, $detail)
}
function Sec($t) { Write-Host "`n===== $t =====" }
function SLrun { & $SL @args 2>&1 | ForEach-Object { Write-Host "  $_" }; return $LASTEXITCODE }

# ---------- read-only snapshots ----------
function Get-Snap {
    $s = [ordered]@{}
    $s.Uninstall = @(Get-ChildItem 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall' -ErrorAction SilentlyContinue | ForEach-Object PSChildName)
    $s.AppPaths = @(Get-ChildItem 'HKCU:\Software\Microsoft\Windows\CurrentVersion\App Paths' -ErrorAction SilentlyContinue | ForEach-Object PSChildName)
    $s.Run = @((Get-Item 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -ErrorAction SilentlyContinue).GetValueNames())
    $s.RunOnce = @((Get-Item 'HKCU:\Software\Microsoft\Windows\CurrentVersion\RunOnce' -ErrorAction SilentlyContinue).GetValueNames())
    $s.RegApps = @((Get-Item 'HKCU:\Software\RegisteredApplications' -ErrorAction SilentlyContinue).GetValueNames())
    $s.Classes = @(Get-ChildItem 'HKCU:\Software\Classes' -ErrorAction SilentlyContinue | ForEach-Object PSChildName)
    $envPath = (Get-ItemProperty 'HKCU:\Environment' -ErrorAction SilentlyContinue).Path
    $s.EnvPathHash = if ($envPath) { [BitConverter]::ToString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($envPath))) } else { 'none' }
    $sm = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs'
    $s.StartMenu = @(Get-ChildItem $sm -Recurse -File -Filter *.lnk -ErrorAction SilentlyContinue | ForEach-Object FullName)
    $s.Desktop = @(Get-ChildItem ([Environment]::GetFolderPath('Desktop')) -File -Filter *.lnk -ErrorAction SilentlyContinue | ForEach-Object FullName)
    $s.PubDesktop = @(Get-ChildItem (Join-Path $env:PUBLIC 'Desktop') -File -Filter *.lnk -ErrorAction SilentlyContinue | ForEach-Object FullName)
    $s.Appx = @(Get-AppxPackage -ErrorAction SilentlyContinue | Where-Object { $_.Name -match 'VSCode|VisualStudioCode|Code' } | ForEach-Object Name)
    $s.OwnerCodeData = (Test-Path (Join-Path $env:APPDATA 'Code')) ? (Get-Item (Join-Path $env:APPDATA 'Code')).LastWriteTimeUtc.ToString('o') : 'absent'
    $s.OwnerDotVscode = (Test-Path (Join-Path $env:USERPROFILE '.vscode')) ? (Get-Item (Join-Path $env:USERPROFILE '.vscode')).LastWriteTimeUtc.ToString('o') : 'absent'
    return $s
}
function Show-Diff($a, $b, $label) {
    $any = $false
    foreach ($k in $a.Keys) {
        $x = $a[$k]; $y = $b[$k]
        if ($x -is [array] -or $y -is [array]) {
            $new = @($y | Where-Object { $_ -notin $x }); $gone = @($x | Where-Object { $_ -notin $y })
            if ($new.Count -or $gone.Count) { $any = $true; Rec $label "diff $k" ("new=" + ($new -join ';') + " removed=" + ($gone -join ';')) }
        }
        elseif ($x -ne $y) { $any = $true; Rec $label "diff $k" "changed" "$x -> $y" }
    }
    if (-not $any) { Rec $label 'registry/shortcut diff' 'no differences' }
}
function Dump-Reg($path) {
    # path like HKCU\Software\Classes\vscode ; prints keys and values of one NEW key tree (installer's own entry)
    (& reg.exe query $path /s 2>&1) | ForEach-Object { Write-Host "    $_" }
}

# ---------- processes (only ones this script started) ----------
function Get-Descendants([int]$ppid) {
    $all = Get-CimInstance Win32_Process -Property ProcessId, ParentProcessId
    $set = [System.Collections.Generic.List[int]]::new(); $queue = [System.Collections.Generic.Queue[int]]::new(); $queue.Enqueue($ppid)
    while ($queue.Count) { $p = $queue.Dequeue(); foreach ($c in $all | Where-Object { $_.ParentProcessId -eq $p }) { $set.Add([int]$c.ProcessId); $queue.Enqueue([int]$c.ProcessId) } }
    return $set
}
function Stop-Mine([int]$procId) {
    $p = Get-Process -Id $procId -ErrorAction SilentlyContinue
    if ($p) { try { [void]$p.CloseMainWindow() } catch {}; [void]$p.WaitForExit(8000) }
    if (Get-Process -Id $procId -ErrorAction SilentlyContinue) { & taskkill.exe /PID $procId /T /F 2>&1 | Out-Null }
}
function Stop-AllMine { foreach ($p in @($mine)) { Stop-Mine $p }; $mine.Clear() }
function Start-Code([string]$exe, [string[]]$more = @()) {
    $a = @('--user-data-dir', $udd, '--extensions-dir', $ext) + $more
    $p = Start-Process -FilePath $exe -ArgumentList $a -PassThru -WindowStyle Minimized
    $mine.Add($p.Id)
    return $p
}
function Try-Launch($phase, $kind, [string]$exe) {
    try {
        $p = Start-Code $exe
        Start-Sleep -Seconds 4
        $alive = -not $p.HasExited
        Rec $phase "launch $kind" 'LAUNCHED' "$exe pid=$($p.Id) alive-after-4s=$alive exit=$(if ($p.HasExited) { $p.ExitCode } else { '-' })"
        Stop-Mine $p.Id; [void]$mine.Remove($p.Id)
    }
    catch { $ne = $_.Exception.InnerException ? $_.Exception.InnerException.NativeErrorCode : $_.Exception.GetType().Name; Rec $phase "launch $kind" 'FAILED' "$exe : Win32 error $ne (2 = not found, 5 = access denied)" }
}
function Probe-Open($phase, $kind, [string]$path) {
    $r = (& $SL probe $path 2>&1) -join ' '
    Rec $phase "open $kind" (($r -split '\s+')[0]) $path
}
function Dir-Exists-Safe([string]$p) { try { return [IO.Directory]::Exists($p) } catch { return $false } }

# ---------- 0. preflight ----------
Sec "Preflight (case $Case)"
if ($env:ELECTRON_RUN_AS_NODE) { Remove-Item Env:ELECTRON_RUN_AS_NODE }   # this process only
$sig = Get-AuthenticodeSignature $Installer
if ($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notmatch 'CN=Microsoft Corporation') { throw "Installer signature not valid/Microsoft: $($sig.Status) $($sig.SignerCertificate.Subject)" }
Rec 'pre' 'installer signature' $sig.Status $sig.SignerCertificate.Subject
if ((Test-Path $Uninst) -or (Get-ChildItem 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall' | Where-Object { (Get-ItemProperty $_.PSPath).DisplayName -like 'Microsoft Visual Studio Code*' })) { throw 'VS Code (user setup) is already installed for this account; refusing.' }
if (Test-Path $Root) { throw "Root already exists: $Root" }
$null = New-Item -ItemType Directory $Root
Set-Content (Join-Path $Root '.folderlatch-bench') 'ShortcutLatch bench root; safe to delete.'
$null = New-Item -ItemType Directory $tree
$null = New-Item -ItemType Directory -Force $udd, $ext
$snap0 = Get-Snap

# ---------- 1. adopt (case A) / plain (case B) ----------
if ($Case -eq 'A') {
    Sec 'Case A: adopt the empty folder first'
    SLrun adopt $Root | Out-Null
    Rec 'setup' 'adopt empty folder' 'done' ((Get-Content (Join-Path $Root 'latched.txt')) -join ' => ')
}
$real = $null
if ($Case -eq 'A') { $real = (Get-Content (Join-Path $Root 'latched.txt'))[1] }

# ---------- 2. install ----------
Sec 'Install (per-user, silent, forbidden tasks off)'
$log = Join-Path $Scratch "inno-case$Case.log"
$tasks = '!runcode,!associatewithfiles,!addcontextmenufiles,!addcontextmenufolders,!addtopath,desktopicon'
$args2 = @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/DIR=`"$inst`"", "/MERGETASKS=`"$tasks`"", "/LOG=`"$log`"")
Write-Host "  installer args: $($args2 -join ' ')"
$sw = [Diagnostics.Stopwatch]::StartNew()
$ip = Start-Process -FilePath $Installer -ArgumentList $args2 -PassThru -Wait
Rec 'install' 'installer exit code' $ip.ExitCode "$([int]$sw.Elapsed.TotalSeconds) s"
Start-Sleep -Seconds 3
if (-not (Test-Path (Join-Path $inst 'Code.exe'))) { throw 'Code.exe not found after install' }
if (Test-Path $log) {
    Write-Host '  --- installer log: task selection lines ---'
    Select-String -Path $log -Pattern 'Selected tasks|Deselected tasks|Selected components|Install target|Directory for uninstall' | ForEach-Object { Write-Host "    $($_.Line)" }
}
$snap1 = Get-Snap
Show-Diff $snap0 $snap1 'install'

Sec 'Uninstall entry values'
$u = Get-ItemProperty $Uninst
foreach ($n in ($u.PSObject.Properties | Where-Object { $_.Name -notmatch '^PS' })) { Rec 'install' "uninstall entry $($n.Name)" "$($n.Value)" }
Sec 'New registry keys (installer-created), full dump'
foreach ($k in ($snap1.AppPaths | Where-Object { $_ -notin $snap0.AppPaths })) { Write-Host "  App Paths\$k"; Dump-Reg "HKCU\Software\Microsoft\Windows\CurrentVersion\App Paths\$k" }
foreach ($k in ($snap1.Classes | Where-Object { $_ -notin $snap0.Classes })) { Write-Host "  Classes\$k"; Dump-Reg "HKCU\Software\Classes\$k" }
foreach ($n in ($snap1.Run | Where-Object { $_ -notin $snap0.Run })) { Write-Host "  Run value $n"; Write-Host "    $((Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run').$n)" }
foreach ($n in ($snap1.RegApps | Where-Object { $_ -notin $snap0.RegApps })) { Write-Host "  RegisteredApplications value $n"; Write-Host "    $((Get-ItemProperty 'HKCU:\Software\RegisteredApplications').$n)" }

Sec 'Shortcuts the installer created (identified by before/after name listing)'
$lnks = @(@($snap1.StartMenu | Where-Object { $_ -notin $snap0.StartMenu }) + @($snap1.Desktop | Where-Object { $_ -notin $snap0.Desktop }) + @($snap1.PubDesktop | Where-Object { $_ -notin $snap0.PubDesktop }))
$lnks | ForEach-Object { Write-Host "  $_" }
if (-not $lnks.Count) { throw 'installer created no shortcuts' }
$lnkHash0 = @{}; foreach ($l in $lnks) { $lnkHash0[$l] = (Get-FileHash $l).Hash }
function Show-Lnks($phase) {
    $out = & $SL lnkinfo @lnks 2>&1
    $out | ForEach-Object { Write-Host "  $_" }
    return ($out -join "`n")
}
$lnkText = Show-Lnks 'install'
foreach ($m in [regex]::Matches($lnkText, 'lnk: (.+)\r?\n(?:  .*\r?\n?)+')) { Rec 'install' "shortcut $([IO.Path]::GetFileName($m.Groups[1].Value))" 'recorded' (($m.Value -replace "\r?\n", ' | ')) }
$resolved = ([regex]::Match($lnkText, 'Windows resolves to : (.+)')).Groups[1].Value.Trim()
$stored = ([regex]::Match($lnkText, 'shell raw path\s+: (.+)')).Groups[1].Value.Trim()

# ---------- 3. case B: run from the plain folder, try to adopt while running ----------
if ($Case -eq 'B') {
    Sec 'Case B: Code running from the plain folder; adoption must fail cleanly'
    $pb = Start-Code (Join-Path $inst 'Code.exe')
    Start-Sleep -Seconds 8
    Rec 'adopt-running' 'Code running from plain folder' ($(if ($pb.HasExited) { 'EXITED' } else { 'running' })) "pid=$($pb.Id) children=$((Get-Descendants $pb.Id).Count)"
    $before = (Get-ChildItem $tree -Force | Measure-Object).Count
    $rc = SLrun adopt $Root
    Rec 'adopt-running' 'adopt while running' "exit=$rc" ''
    $isJ = (Get-Item $tree -Force).Attributes -band [IO.FileAttributes]::ReparsePoint
    Rec 'adopt-running' 'folder still a plain folder, contents intact' (($(if (-not $isJ -and (Test-Path (Join-Path $inst 'Code.exe'))) { 'yes' } else { 'NO' }))) "entries=$before store-exists=$(Test-Path (Join-Path $Root '.latch-store')) latched.txt=$(Test-Path (Join-Path $Root 'latched.txt'))"
    Rec 'adopt-running' 'Code still alive after failed adopt' ($(if ($pb.HasExited) { 'NO' } else { 'yes' })) ''
    Stop-Mine $pb.Id; [void]$mine.Remove($pb.Id)
    Start-Sleep -Seconds 3
    SLrun adopt $Root | Out-Null
    $real = (Get-Content (Join-Path $Root 'latched.txt'))[1]
    Rec 'setup' 'adopt after closing Code' 'done' ((Get-Content (Join-Path $Root 'latched.txt')) -join ' => ')
    $lnkText = Show-Lnks 'after-adopt'
    foreach ($l in $lnks) { Rec 'after-adopt' "shortcut hash unchanged $([IO.Path]::GetFileName($l))" ($(if ((Get-FileHash $l).Hash -eq $lnkHash0[$l]) { 'yes' } else { 'NO' })) '' }
    $resolved = ([regex]::Match($lnkText, 'Windows resolves to : (.+)')).Groups[1].Value.Trim()
    $stored = ([regex]::Match($lnkText, 'shell raw path\s+: (.+)')).Groups[1].Value.Trim()
}
$realInst = Join-Path $real 'VSCode'
Rec 'setup' 'paths' 'info' "junction=$tree real=$real stored-in-lnk=$stored resolved=$resolved"
$recordedReal = @($u.InstallLocation, $u.DisplayIcon, $u.UninstallString, $stored) | Where-Object { $_ -and ($_ -like "*latch-store*") }
Rec 'setup' 'ANY registration/shortcut value containing the real store path' ($(if ($recordedReal) { 'YES' } else { 'no' })) (($recordedReal) -join ';')

# ---------- 4. launch Code from the shortcut's target ----------
Sec 'Launch Code from the shortcut target (junction path)'
$exeJ = $resolved
if ($exeJ -notlike '*Code.exe') { $exeJ = Join-Path $inst 'Code.exe' }
$main = Start-Code $exeJ
Start-Sleep -Seconds 10
Rec 'running' 'launched from shortcut target' ($(if ($main.HasExited) { 'EXITED' } else { 'running' })) "$exeJ pid=$($main.Id) descendants=$((Get-Descendants $main.Id).Count)"
& $SL procpath $main.Id 2>&1 | ForEach-Object { Write-Host "  $_"; Rec 'running' 'Code.exe image path' 'info' $_ }
& $SL finalpath $exeJ 2>&1 | ForEach-Object { Rec 'running' 'final path of launched path' 'info' $_ }
$rgs = @(Get-ChildItem $realInst -Recurse -Filter rg.exe -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty FullName)
Write-Host "  rg.exe (a non-shortcut exe inside the folder, for the 'other exe' probe): $($rgs -join ';')"
$baseDesc = (Get-Descendants $main.Id).Count

# ---------- 5. lock ----------
Sec 'Lock with the installer shortcuts as sources'
$sw.Restart()
$null = SLrun lock $Root @lnks
Rec 'lock' 'lock time incl. process start' 'info' "$([int]$sw.Elapsed.TotalMilliseconds) ms"
$st = (& $SL state $Root 2>&1) -join ' '
Rec 'lock' 'state' 'info' $st
foreach ($l in $lnks) { Rec 'lock' "shortcut hash unchanged $([IO.Path]::GetFileName($l))" ($(if ((Get-FileHash $l).Hash -eq $lnkHash0[$l]) { 'yes' } else { 'NO' })) '' }

Sec 'Running instance for ~30 s'
for ($i = 1; $i -le 6; $i++) {
    Start-Sleep -Seconds 5
    $gp = Get-Process -Id $main.Id -ErrorAction SilentlyContinue
    Rec 'locked-running' "t+$($i * 5)s" ($(if ($gp) { 'alive' } else { 'EXITED' })) "responding=$($gp.Responding) descendants=$((Get-Descendants $main.Id).Count) (at lock: $baseDesc)"
}
$mainLog = Get-ChildItem $udd -Recurse -Filter main.log -ErrorAction SilentlyContinue | Sort-Object LastWriteTime | Select-Object -Last 1
if ($mainLog) { $errs = @(Select-String -Path $mainLog.FullName -Pattern '\[error\]|\[warn\]'); Rec 'locked-running' 'Code main.log error/warn lines' 'info' "$($errs.Count): $((($errs | Select-Object -Last 3 | ForEach-Object Line) -join ' || '))" }

# ---------- 6. launch matrix while locked ----------
function Launch-Matrix($phase) {
    Sec "Launch / open matrix: $phase"
    $disp = ($u.DisplayIcon -replace ',\d+$', '').Trim('"')
    $unp = $u.UninstallString.Trim('"')
    Try-Launch $phase 'shortcut resolved target (what Start Menu would run)' $resolved
    if ($stored -and $stored -ne $resolved) { Try-Launch $phase 'shortcut stored path' $stored }
    Try-Launch $phase 'DisplayIcon path (uninstall entry)' $disp
    Try-Launch $phase 'real store path Code.exe' (Join-Path $realInst 'Code.exe')
    Probe-Open $phase 'UninstallString path (not run)' $unp
    Probe-Open $phase 'real store unins000.exe' (Join-Path $realInst 'unins000.exe')
    Probe-Open $phase 'real store resources\app\package.json' (Join-Path $realInst 'resources\app\package.json')
    Probe-Open $phase 'real store bin\code.cmd' (Join-Path $realInst 'bin\code.cmd')
    Probe-Open $phase 'junction path package.json' (Join-Path $inst 'resources\app\package.json')
    if ($rgs.Count) {
        $rgReal = $rgs[0]
        try { $o = & $rgReal --version 2>&1; Rec $phase 'run real store rg.exe --version' 'RAN' (($o | Select-Object -First 1) -as [string]) } catch { Rec $phase 'run real store rg.exe --version' 'FAILED' $_.Exception.Message.Trim() }
    }
    try { $l = Get-ChildItem $inst -ErrorAction Stop | Measure-Object; Rec $phase 'list junction path folder' 'LISTS' "$($l.Count) entries" } catch { Rec $phase 'list junction path folder' 'FAILED' $_.Exception.Message.Trim() }
    try { $l = Get-ChildItem $realInst -ErrorAction Stop | Measure-Object; Rec $phase 'list real store VSCode folder (exact path)' 'LISTS' "$($l.Count) entries" } catch { Rec $phase 'list real store VSCode folder (exact path)' 'FAILED' $_.Exception.Message.Trim() }
    $gp = Get-Process -Id $main.Id -ErrorAction SilentlyContinue
}
Launch-Matrix 'locked'
$gp = Get-Process -Id $main.Id -ErrorAction SilentlyContinue
Rec 'locked' 'running instance after the launch attempts' ($(if ($gp) { 'alive' } else { 'EXITED' })) "responding=$($gp.Responding)"

# ---------- 7. unlock ----------
Sec 'Unlock'
Stop-Mine $main.Id; [void]$mine.Remove($main.Id)
$null = SLrun unlock $Root
Rec 'unlock' 'state' 'info' ((& $SL state $Root 2>&1) -join ' ')
foreach ($l in $lnks) { Rec 'unlock' "shortcut hash unchanged $([IO.Path]::GetFileName($l))" ($(if ((Get-FileHash $l).Hash -eq $lnkHash0[$l]) { 'yes' } else { 'NO' })) '' }
$ace = & $SL acecheck $real 2>&1
$ace | ForEach-Object { Write-Host "  $_" }
Rec 'unlock' 'FolderLatch ACEs left (acecheck on real folder + store id folder)' 'info' (($ace | Select-Object -Last 1) -as [string])
$storeAce = & $SL acecheck (Join-Path $Root '.latch-store') 2>&1 | Select-Object -Last 3
Rec 'unlock' 'store folder ACE check (the store itself keeps its deny by design)' 'info' (($storeAce) -join ' | ')
Launch-Matrix 'unlocked-after'
# one final launch kept alive to prove the app really runs, then closed
$p2 = Start-Code $exeJ; Start-Sleep -Seconds 8
Rec 'unlocked-after' 'Code runs normally (8 s)' ($(if ($p2.HasExited) { 'EXITED' } else { 'running' })) "pid=$($p2.Id) descendants=$((Get-Descendants $p2.Id).Count)"
Stop-Mine $p2.Id; [void]$mine.Remove($p2.Id)

# ---------- 8. uninstall ----------
Sec 'Uninstall with its own uninstaller'
Stop-AllMine
Start-Sleep -Seconds 2
$unins = Join-Path $inst 'unins000.exe'
$up = Start-Process -FilePath $unins -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART' -PassThru -Wait
Rec 'uninstall' 'unins000 exit code' $up.ExitCode ''
$deadline = (Get-Date).AddSeconds(180)
while ((Test-Path $Uninst) -and (Get-Date) -lt $deadline) { Start-Sleep -Seconds 2 }
Start-Sleep -Seconds 5
Rec 'uninstall' 'uninstall entry gone' ($(if (-not (Test-Path $Uninst)) { 'yes' } else { 'NO' })) ''
$snap2 = Get-Snap
foreach ($l in $lnks) { Rec 'uninstall' "shortcut removed $([IO.Path]::GetFileName($l))" ($(if (-not (Test-Path $l)) { 'yes' } else { 'NO' })) '' }
Show-Diff $snap0 $snap2 'uninstall (vs before install)'
Rec 'uninstall' 'files left under VSCode folder' 'info' "$(if (Test-Path $realInst) { (Get-ChildItem $realInst -Recurse -Force -ErrorAction SilentlyContinue | Measure-Object).Count } else { 0 })"

# ---------- 9. cleanup ----------
Sec 'Cleanup (prototype: junction removed first, never through a junction)'
if (Test-Path $realInst) { Write-Host '  VSCode folder still present; leaving it for cleanup to report'; }
$null = SLrun cleanup $Root
Rec 'cleanup' 'root removed' ($(if (-not (Test-Path $Root)) { 'yes' } else { 'NO (left)' })) $Root
Stop-AllMine
Stop-Transcript | Out-Null
# Redact the account name and scratch path from the committed notes.
foreach ($f in $notes, $csv) {
    $t = Get-Content $f -Raw -Encoding utf8
    $t = $t.Replace($env:USERPROFILE, '%USERPROFILE%').Replace($Scratch, '<scratchpad>').Replace($env:USERNAME, '<user>')
    Set-Content $f $t -Encoding utf8 -NoNewline
}
