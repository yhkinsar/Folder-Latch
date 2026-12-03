#Requires -Version 7
# Shared helpers for the FolderLatch v2 test environment (tools/testenv). Dot-source this file; it runs nothing itself.
# Safety rules enforced here: never drive G:, never a drive root, only roots that carry the .folderlatch-bench marker
# (a root may be created fresh), nothing is ever deleted or changed outside a marked root.

Set-StrictMode -Version Latest

$script:Marker       = '.folderlatch-bench'
$script:StoreName    = '.folderlatch-store'
$script:TestCode     = 'test1234'
$script:Iterations   = 1000
$script:EveryoneSid  = '*S-1-1-0'
$script:RunKeyPath   = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$script:RunSubKey    = 'Software\Microsoft\Windows\CurrentVersion\Run'
$script:RunValueName = 'FolderLatch'   # StartupRegistration.cs: HKCU\...\Run\FolderLatch
$script:DefaultERoot = 'E:\FolderLatch-Test'
$script:DefaultHRoot = 'H:\FolderLatch-Test'
$script:JapaneseName = 'プライベート 写真'

function Get-FullPathSafe([string]$Path) { [IO.Path]::GetFullPath($Path).TrimEnd('\') }

function Assert-NotForbiddenPath([string]$Path) {
    $full = Get-FullPathSafe $Path
    if ($full -notmatch '^[A-Za-z]:\\') { throw "Only local drive-letter paths are allowed: $Path" }
    if ($full[0] -in 'G', 'g') { throw "Drive G: is never used by the test environment: $Path" }
    if ($full.Length -le 3) { throw "A drive root is not allowed: $Path" }
}

function Test-PathInside([string]$Path, [string]$Root) {
    $p = (Get-FullPathSafe $Path) + '\'
    $r = (Get-FullPathSafe $Root) + '\'
    $p.StartsWith($r, [StringComparison]::OrdinalIgnoreCase) -and $p.Length -gt $r.Length
}

function Get-AttrSafe([string]$Path) { try { [IO.File]::GetAttributes($Path) } catch { $null } }
function Test-Exists([string]$Path) { $null -ne (Get-AttrSafe $Path) }
function Test-IsReparse([string]$Path) {
    $a = Get-AttrSafe $Path
    $null -ne $a -and (($a -band [IO.FileAttributes]::ReparsePoint) -ne 0)
}

# Returns the validated full root path. -AllowCreate: a missing or empty root is fine (it gets the marker later).
function Resolve-TestRoot([string]$Path, [switch]$AllowCreate) {
    Assert-NotForbiddenPath $Path
    $full = Get-FullPathSafe $Path
    if (Test-Exists $full) {
        if (Test-IsReparse $full) { throw "Root is a reparse point: $full" }
        if (Test-Path -LiteralPath (Join-Path $full $script:Marker)) { return $full }
        $empty = -not (Get-ChildItem -LiteralPath $full -Force | Select-Object -First 1)
        if ($AllowCreate -and $empty) { return $full }
        throw "Root $full has no $script:Marker marker: not a test-environment root. Refusing."
    }
    if (-not $AllowCreate) { throw "Root $full does not exist." }
    return $full
}

function Get-EnvLayout([string]$ERoot, [string]$HRoot) {
    [pscustomobject]@{
        ERoot   = $ERoot
        HRoot   = $HRoot
        Folders = @(
            [pscustomobject]@{ Name = 'Private-Big';    Root = $ERoot; Path = Join-Path $ERoot 'Private-Big' }
            [pscustomobject]@{ Name = 'Private-Photos'; Root = $ERoot; Path = Join-Path $ERoot 'Private-Photos' }
            [pscustomobject]@{ Name = 'Private-Docs';   Root = $HRoot; Path = Join-Path $HRoot 'Private-Docs' }
        )
        Control = [pscustomobject]@{ Name = 'Not-Latched'; Root = $ERoot; Path = Join-Path $ERoot 'Not-Latched' }
        # Japanese names (functional-test s13, TESTING section JP). Not in the v1.0 settings unless asked
        # (Lock-TestEnvV1.ps1 -WithJapanese), so the other scenarios keep their three folders.
        Japanese = [pscustomobject]@{ Name = $script:JapaneseName; Root = $ERoot; Path = Join-Path $ERoot $script:JapaneseName }
    }
}

function Assert-NoFolderLatchRunning {
    $p = @(Get-Process -Name FolderLatch -ErrorAction SilentlyContinue)
    if ($p.Count) {
        $list = ($p | ForEach-Object { "PID $($_.Id) $($_.Path)" }) -join '; '
        throw "FolderLatch is running ($list). Exit it first (these scripts never kill it), then run again."
    }
}

function Invoke-Icacls([string]$Path, [string[]]$IcaclsArgs) {
    $out = & icacls.exe $Path @IcaclsArgs 2>&1
    if ($LASTEXITCODE -ne 0) { Write-Warning "icacls $Path $IcaclsArgs failed: $($out -join ' ')"; return $false }
    $true
}

# ---- deny / state helpers (read-only) ---------------------------------------------------------------------------
function Get-EveryoneDeny([string]$Path) {
    try { $acl = Get-Acl -LiteralPath $Path -ErrorAction Stop } catch { return @() }
    $sid = [Security.Principal.SecurityIdentifier]::new('S-1-1-0')
    $both = [Security.AccessControl.InheritanceFlags]'ContainerInherit,ObjectInherit'
    @($acl.GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier]) |
        Where-Object { $_.AccessControlType -eq 'Deny' -and $_.IdentityReference -eq $sid } |
        ForEach-Object {
            [pscustomobject]@{
                Rights      = $_.FileSystemRights
                Inheritance = $_.InheritanceFlags
                Inherited   = $_.IsInherited
                OldStyle    = (($_.InheritanceFlags -band $both) -eq $both)
            }
        })
}

# ---- Run key ----------------------------------------------------------------------------------------------------
function Get-RunKeyValueInfo {
    $key = Get-Item -LiteralPath $script:RunKeyPath
    if ($script:RunValueName -notin $key.GetValueNames()) {
        return [pscustomobject]@{ Existed = $false; Value = $null; Kind = $null }
    }
    [pscustomobject]@{
        Existed = $true
        Value   = $key.GetValue($script:RunValueName, $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
        Kind    = $key.GetValueKind($script:RunValueName).ToString()
    }
}

function Save-RunKeyBackup([string]$ERoot, [string[]]$TestRoots) {
    $file = Join-Path $ERoot 'runkey-backup.json'
    $cur = Get-RunKeyValueInfo
    if ((Test-Path -LiteralPath $file) -and $cur.Existed -and $cur.Value) {
        # Don't overwrite a good backup with a value that already points into the test environment.
        foreach ($r in $TestRoots) { if ($cur.Value.IndexOf($r, [StringComparison]::OrdinalIgnoreCase) -ge 0) { return $file } }
    }
    [ordered]@{
        ValueName = $script:RunValueName; Key = $script:RunKeyPath
        Existed = $cur.Existed; Value = $cur.Value; Kind = $cur.Kind; SavedAt = (Get-Date).ToString('s')
    } | ConvertTo-Json | Set-Content -LiteralPath $file -Encoding utf8
    $file
}

# Restores the saved value exactly (or removes it when it did not exist). A current value that does NOT point into a
# test root and differs from the backup is left alone unless -Force (it may be the owner's own newer entry).
function Restore-RunKeyFromBackup([string]$ERoot, [string[]]$TestRoots, [switch]$Force) {
    $file = Join-Path $ERoot 'runkey-backup.json'
    if (-not (Test-Path -LiteralPath $file)) { Write-Host "Run key: no backup at $file, nothing restored."; return }
    $b = Get-Content -LiteralPath $file -Raw | ConvertFrom-Json
    $cur = Get-RunKeyValueInfo
    if (($cur.Existed -eq $b.Existed) -and ($cur.Value -eq $b.Value)) {
        Write-Host "Run key: already equal to the backup ($(if ($b.Existed) { $b.Value } else { 'value absent' }))."
        return
    }
    $ours = $cur.Existed -and @($TestRoots | Where-Object { $cur.Value.IndexOf($_, [StringComparison]::OrdinalIgnoreCase) -ge 0 }).Count -gt 0
    if (-not $ours -and -not $Force) {
        Write-Warning "Run key value differs from the backup and does not point into the test environment ($($cur.Value)). Left alone; use -Force to overwrite."
        return
    }
    $k = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($script:RunSubKey, $true)
    try {
        if ($b.Existed) {
            $k.SetValue($script:RunValueName, $b.Value, [Microsoft.Win32.RegistryValueKind]$b.Kind)
            Write-Host "Run key: restored $($b.Value)"
        } else {
            $k.DeleteValue($script:RunValueName, $false)
            Write-Host 'Run key: value removed (it did not exist before).'
        }
    } finally { $k.Dispose() }
}

# ---- v1.0 settings ----------------------------------------------------------------------------------------------
function Write-V1Settings([string]$Dir, [string[]]$FolderPaths) {
    $salt = [Security.Cryptography.RandomNumberGenerator]::GetBytes(16)
    $hash = [Security.Cryptography.Rfc2898DeriveBytes]::Pbkdf2(
        [Text.Encoding]::UTF8.GetBytes($script:TestCode), $salt, $script:Iterations,
        [Security.Cryptography.HashAlgorithmName]::SHA256, 32)
    [ordered]@{
        SchemaVersion     = 2
        Folders           = @($FolderPaths | ForEach-Object { @{ Path = $_ } })
        TrayName          = 'FolderLatch'
        AutoLockMinutes   = 15
        LockOnWindowsLock = $true
        LockOnStart       = $true
        HotkeyEnabled     = $false
        LockHotkey        = 'Ctrl+Shift+F11'
        CodeSalt          = [Convert]::ToBase64String($salt)
        CodeHash          = [Convert]::ToBase64String($hash)
        CodeIterations    = $script:Iterations
    } | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $Dir 'folderlatch.settings.json') -Encoding utf8
}

# ---- v2 settings (folderlatch2.settings.json, v3 format) --------------------------------------------------------
# The v2 app writes %LOCALAPPDATA%\FolderLatch\folderlatch2.settings.json when its exe folder is not writable, which may be
# the owner's REAL settings. Delete such a file (and its .tmp) only if it lists at least one folder and EVERY folder is
# inside a marked test root. Unparsable, empty or foreign: leave it and warn. Returns the paths it deleted.
function Remove-TestSettingsIfOnlyTestFolders([string]$SettingsPath, [string[]]$TestRoots, [switch]$DryRun) {
    $tmp = "$SettingsPath.tmp"
    if (-not (Test-Path -LiteralPath $SettingsPath) -and -not (Test-Path -LiteralPath $tmp)) { return @() }
    $why = $null
    if (Test-Path -LiteralPath $SettingsPath) {
        try {
            $s = Get-Content -LiteralPath $SettingsPath -Raw | ConvertFrom-Json
            $paths = @($s.Folders | ForEach-Object { $_.Path })
            if (-not $paths.Count) { $why = 'it lists no folders (cannot prove it is a test file)' }
            else {
                $foreign = @($paths | Where-Object { $p = $_; -not $p -or -not @($TestRoots | Where-Object { Test-PathInside $p $_ }).Count })
                if ($foreign.Count) { $why = "it lists folders outside the test roots ($($foreign.Count)); it may be the owner's real settings" }
            }
        } catch { $why = "it could not be parsed ($($_.Exception.Message))" }
    }
    if ($why) { Write-Warning "Left $SettingsPath in place: $why."; return @() }
    $done = @()
    foreach ($f in $SettingsPath, $tmp) {
        if (Test-Path -LiteralPath $f) {
            if (-not $DryRun) { Remove-Item -LiteralPath $f -Force }
            $done += $f
        }
    }
    $done
}

# Status per folder from a v3 settings file: @{ <full path> = <Status text> } ($null if the file is missing or unreadable).
function Read-V3Status([string]$SettingsPath) {
    if (-not (Test-Path -LiteralPath $SettingsPath)) { return $null }
    try {
        $s = Get-Content -LiteralPath $SettingsPath -Raw | ConvertFrom-Json
        $map = @{}
        foreach ($f in @($s.Folders)) {
            $st = if ($f.PSObject.Properties['Status'] -and $f.Status) { [string]$f.Status } else { 'NotAdopted' }
            $hasId = [bool]($f.PSObject.Properties['Id'] -and $f.Id)
            $map[(Get-FullPathSafe $f.Path)] = "$st$(if ($hasId) { ', id saved' } else { '' })"
        }
        $map
    } catch { $null }
}

# ---- content ----------------------------------------------------------------------------------------------------
function New-JpegLikeBytes([int]$Size, [int]$Seed) {
    $rnd = [Random]::new($Seed)
    $b = [byte[]]::new($Size)
    $rnd.NextBytes($b)
    $b[0] = 0xFF; $b[1] = 0xD8; $b[2] = 0xFF; $b[3] = 0xE0; $b[4] = 0; $b[5] = 16
    $b[6] = 0x4A; $b[7] = 0x46; $b[8] = 0x49; $b[9] = 0x46; $b[10] = 0
    $b[$Size - 2] = 0xFF; $b[$Size - 1] = 0xD9
    , $b
}

function New-TextFile([string]$Path, [string]$Text) {
    New-Item -ItemType Directory -Force -Path (Split-Path $Path) | Out-Null
    Set-Content -LiteralPath $Path -Value $Text -Encoding utf8
}

# Real, openable files per folder (the bulk of Private-Big goes under Archive\).
function Get-KnownFiles([string]$Name) {
    switch ($Name) {
        'Private-Big'    { 'Readme-Private.txt', 'Documents\notes.txt', 'Documents\budget.csv', 'Photos\holiday.jpg', 'Tools\timeout.exe', 'Projects\Alpha\Beta\deep.txt' }
        'Private-Photos' { 'Readme-Private.txt', 'Trip\img-0001.jpg', 'Family\img-0001.jpg' }
        'Private-Docs'   { 'Readme-Private.txt', 'Letters\letter1.txt', 'Taxes\2025\summary.txt' }
        'Not-Latched'    { 'Readme-Control.txt', 'public.txt' }
        'プライベート 写真' { 'メモ.txt', '写真 アルバム\旅行 2026\京都の写真.jpg', 'ＦＵＬＬ　ＷＩＤＴＨ　フォルダ\全角　ファイル　１.txt' }
        default          { @() }
    }
}

# Creates the real files (and counts what was made). Returns @{Files;Folders} created (excluding the bulk tree).
function New-RealFiles([string]$Name, [string]$Dir) {
    New-TextFile (Join-Path $Dir $script:Marker) 'Throw-away FolderLatch test folder.'
    switch ($Name) {
        'Private-Big' {
            New-TextFile "$Dir\Readme-Private.txt" "Private-Big: imitates the owner's big private folder. Throw-away data."
            New-TextFile "$Dir\Documents\notes.txt" "Meeting notes.`r`nLine two.`r`nSecret-looking but fake."
            New-TextFile "$Dir\Documents\budget.csv" "item,cost`r`nrent,1000`r`nfood,400"
            New-TextFile "$Dir\Projects\Alpha\Beta\deep.txt" 'A file four levels down.'
            New-Item -ItemType Directory -Force -Path "$Dir\Photos", "$Dir\Tools" | Out-Null
            [IO.File]::WriteAllBytes("$Dir\Photos\holiday.jpg", (New-JpegLikeBytes 40000 1))
            Copy-Item "$env:WINDIR\System32\timeout.exe" "$Dir\Tools\timeout.exe"
            return [pscustomobject]@{ Files = 7; Folders = 6 }   # incl. marker; Documents Projects Alpha Beta Photos Tools
        }
        'Private-Photos' {
            New-TextFile "$Dir\Readme-Private.txt" 'Private-Photos: a few hundred jpg-like files.'
            $n = 0
            foreach ($sub in 'Trip', 'Family', 'Pets', 'Work', 'Misc') {
                New-Item -ItemType Directory -Force -Path "$Dir\$sub" | Out-Null
                1..60 | ForEach-Object {
                    $n++
                    [IO.File]::WriteAllBytes(("$Dir\$sub\img-{0:0000}.jpg" -f $_), (New-JpegLikeBytes (8000 + ($n % 9) * 1000) $n))
                }
            }
            return [pscustomobject]@{ Files = 302; Folders = 5 }
        }
        'Private-Docs' {
            New-TextFile "$Dir\Readme-Private.txt" 'Private-Docs: a few small documents.'
            New-TextFile "$Dir\Letters\letter1.txt" 'Dear nobody, this is a fake letter.'
            New-TextFile "$Dir\Letters\letter2.txt" 'Another fake letter.'
            New-TextFile "$Dir\Taxes\2025\summary.txt" 'Fake tax summary.'
            1..40 | ForEach-Object { New-TextFile ("$Dir\Misc\doc-{0:00}.txt" -f $_) "Document $_" }
            return [pscustomobject]@{ Files = 45; Folders = 4 }
        }
        'プライベート 写真' {
            # Kanji, hiragana, katakana, full-width letters and the ideographic space U+3000, and one file whose full
            # path is 240 characters here (about 280 once it is inside the store).
            New-TextFile "$Dir\メモ.txt" 'プライベート 写真: 日本語の名前のテスト用フォルダ。Throw-away data.'
            $trip = Join-Path $Dir '写真 アルバム\旅行 2026'
            New-Item -ItemType Directory -Force -Path $trip | Out-Null
            [IO.File]::WriteAllBytes((Join-Path $trip '京都の写真.jpg'), (New-JpegLikeBytes 30000 7))
            1..120 | ForEach-Object { [IO.File]::WriteAllBytes((Join-Path $trip ('京都の写真 {0:000}.jpg' -f $_)), (New-JpegLikeBytes (6000 + ($_ % 7) * 500) (1000 + $_))) }
            1..60 | ForEach-Object { New-TextFile (Join-Path $Dir ('ひらがな の てがみ\てがみ {0:00}.txt' -f $_)) "てがみ $_" }
            1..60 | ForEach-Object { New-TextFile (Join-Path $Dir ('カタカナ フォルダ\ファイル {0:00}.txt' -f $_)) "ファイル $_" }
            $wide = Join-Path $Dir 'ＦＵＬＬ　ＷＩＤＴＨ　フォルダ'
            New-TextFile (Join-Path $wide '全角　ファイル　１.txt') '全角のファイル'
            1..20 | ForEach-Object { New-TextFile (Join-Path $wide ('全角　{0:00}.txt' -f $_)) "全角 $_" }
            $fileName = '長いファイル名.txt'
            $pad = 240 - (Join-Path $Dir '長い名前 ').Length - 1 - $fileName.Length
            New-TextFile (Join-Path (Join-Path $Dir ('長い名前 ' + ('長' * $pad))) $fileName) 'long'
            return [pscustomobject]@{ Files = 265; Folders = 6 }   # incl. marker
        }
        'Not-Latched' {
            New-TextFile "$Dir\Readme-Control.txt" 'Control folder: never latched, must stay untouched and always visible.'
            New-TextFile "$Dir\public.txt" 'Public file.'
            1..20 | ForEach-Object { New-TextFile ("$Dir\Sub\p-{0:00}.txt" -f $_) "p$_" }
            return [pscustomobject]@{ Files = 23; Folders = 1 }
        }
    }
}

# Bulk tree for Private-Big under Archive\: about 22 items per folder like the owner's folder
# (527,427 files / 25,013 folders). Returns the planned counts (Archive itself counted as a folder).
function New-BulkTree([string]$Dir, [int]$Items) {
    $folderTarget = [Math]::Max(2, [int][Math]::Round($Items / 22.1))
    $leaves = [Math]::Max(1, [int][Math]::Floor($folderTarget * 25 / 26))
    $groups = [int][Math]::Ceiling($leaves / 25)
    $files = [Math]::Max(0, $Items - $leaves - $groups)
    $archive = Join-Path $Dir 'Archive'
    New-Item -ItemType Directory -Force -Path $archive | Out-Null
    $perLeaf = [int][Math]::Floor($files / $leaves)
    $extra = $files - $perLeaf * $leaves
    1..$groups | ForEach-Object -ThrottleLimit 8 -Parallel {
        $g = $_
        $gdir = Join-Path $using:archive ('g{0:0000}' -f $g)
        [void][IO.Directory]::CreateDirectory($gdir)
        $firstLeaf = ($g - 1) * 25
        $lastLeaf = [Math]::Min($firstLeaf + 25, $using:leaves) - 1
        for ($l = $firstLeaf; $l -le $lastLeaf; $l++) {
            $ldir = Join-Path $gdir ('d{0:0000}' -f $l)
            [void][IO.Directory]::CreateDirectory($ldir)
            $count = $using:perLeaf + $(if ($l -lt $using:extra) { 1 } else { 0 })
            for ($f = 0; $f -lt $count; $f++) {
                [IO.File]::Create((Join-Path $ldir ('f{0:00000}.dat' -f $f))).Dispose()
            }
        }
    }
    [pscustomobject]@{ Files = $files; Folders = $leaves + $groups + 1 }
}

# ---- shortcuts --------------------------------------------------------------------------------------------------
function New-TestShortcut([string]$LnkPath, [string]$Target, [string]$Description) {
    $sh = New-Object -ComObject WScript.Shell
    try {
        $lnk = $sh.CreateShortcut($LnkPath)
        $lnk.TargetPath = $Target
        $lnk.Description = $Description
        $lnk.Save()
    } finally { [void][Runtime.InteropServices.Marshal]::ReleaseComObject($sh) }
}

function Test-LnkHasTracker([string]$LnkPath) {
    $b = [IO.File]::ReadAllBytes($LnkPath)
    # TrackerDataBlock signature 0xA0000003, little endian: 03 00 00 A0
    for ($i = 0; $i -lt $b.Length - 3; $i++) {
        if ($b[$i] -eq 3 -and $b[$i + 1] -eq 0 -and $b[$i + 2] -eq 0 -and $b[$i + 3] -eq 0xA0) { return $true }
    }
    $false
}

function New-RootShortcuts([string]$Root, [object[]]$Folders) {
    $sdir = Join-Path $Root 'Shortcuts'
    New-Item -ItemType Directory -Force -Path $sdir | Out-Null
    foreach ($f in $Folders) {
        foreach ($rel in (Get-KnownFiles $f.Name)) {
            $leaf = ($rel -replace '\\', '-')
            New-TestShortcut (Join-Path $sdir "$($f.Name) - $leaf.lnk") (Join-Path $f.Path $rel) "Test shortcut to $($f.Name)\$rel"
        }
        $sub = switch ($f.Name) { 'Private-Big' { 'Documents' } 'Private-Photos' { 'Trip' } 'Private-Docs' { 'Letters' } }
        New-TestShortcut (Join-Path $sdir "$($f.Name) - folder $sub.lnk") (Join-Path $f.Path $sub) "Test shortcut to folder $($f.Name)\$sub"
    }
}

# ---- deletion ---------------------------------------------------------------------------------------------------
# Deletes one path inside a marked root. A reparse point loses only its link; nothing is deleted through a junction.
function Remove-InsideRoot([string]$Path, [string]$Root) {
    Assert-NotForbiddenPath $Path
    if (-not (Test-PathInside $Path $Root)) { throw "Refusing to delete outside the root: $Path" }
    $attr = Get-AttrSafe $Path
    if ($null -eq $attr) { return }
    if ($attr -band [IO.FileAttributes]::ReparsePoint) {
        & cmd.exe /c rmdir "$Path" | Out-Null
    } elseif ($attr -band [IO.FileAttributes]::Directory) {
        # rd /s removes a junction found inside the tree as a link and does not follow it.
        & cmd.exe /c rd /s /q "$Path" | Out-Null
    } else {
        Remove-Item -LiteralPath $Path -Force
    }
    if (Test-Exists $Path) { Write-Warning "Could not delete $Path" }
}

# ---- unwind: bring every lock state back to plain, unlocked folders ---------------------------------------------
# v2 store: remove denies (store, record targets, id folders), remove junctions (link only), move id folders back to
# their .origin path, delete .origin/.denies, remove the empty store. v1 old-style: remove the inherited Deny Everyone
# and Hidden+System. Idempotent. Returns a list of action strings.
function Invoke-Unwind([string]$Root, [object[]]$Folders) {
    $log = [System.Collections.Generic.List[string]]::new()
    $store = Join-Path $Root $script:StoreName
    $rootFolders = @($Folders | Where-Object { (Get-FullPathSafe $_.Root) -eq (Get-FullPathSafe $Root) })
    if (Test-Exists $store) {
        if (-not (Test-PathInside $store $Root) -or (Test-IsReparse $store)) { throw "Unexpected store at $store" }
        if (@(Get-EveryoneDeny $store).Count) {
            if (Invoke-Icacls $store @('/remove:d', $script:EveryoneSid)) { $log.Add("store deny removed: $store") }
        }
        $items = @(Get-ChildItem -LiteralPath $store -Force -ErrorAction SilentlyContinue)
        # 1. denied shortcut targets from the records (paths must still lie inside this root)
        foreach ($rec in @($items | Where-Object { $_.Name -like '*.denies' })) {
            foreach ($line in Get-Content -LiteralPath $rec.FullName) {
                if ($line -notmatch '^T [FD] ') { continue }
                $parts = $line -split ' ', 4
                if ($parts.Count -lt 4) { continue }
                $t = $parts[3].Trim()
                if (-not (Test-PathInside $t $Root) -or -not (Test-Exists $t) -or (Test-IsReparse $t)) { continue }
                if (@(Get-EveryoneDeny $t).Count) {
                    if (Invoke-Icacls $t @('/remove:d', $script:EveryoneSid)) { $log.Add("target deny removed: $t") }
                }
            }
        }
        # 2. id folders: remove their deny
        foreach ($d in @($items | Where-Object { $_.PSIsContainer })) {
            if (@(Get-EveryoneDeny $d.FullName).Count) {
                if (Invoke-Icacls $d.FullName @('/remove:d', $script:EveryoneSid)) { $log.Add("id folder deny removed: $($d.Name)") }
            }
        }
        # 3. junction -> id folder: remove the link, move the folder home
        foreach ($o in @($items | Where-Object { $_.Name -like '*.origin' })) {
            $id = [IO.Path]::GetFileNameWithoutExtension($o.Name)
            $idDir = Join-Path $store $id
            $origin = (Get-Content -LiteralPath $o.FullName -Raw).Trim()
            if (-not (Test-PathInside $origin $Root)) { Write-Warning "origin outside the test root, skipped: $origin"; continue }
            if (-not (Test-Exists $idDir)) { Write-Warning "id folder missing for $($o.Name)"; continue }
            if (Test-IsReparse $origin) { & cmd.exe /c rmdir "$origin" | Out-Null; $log.Add("junction removed: $origin") }
            # An EMPTY real folder at the path: a junction whose creation was cut off (the folder is made first, the link
            # written into it next). rmdir removes only an empty folder. Since 2.0.2 the app repairs this itself at its next
            # start; kept so a reset without starting the app still moves the folder back.
            if ((Test-Exists $origin) -and -not (Test-IsReparse $origin) -and @(Get-ChildItem -LiteralPath $origin -Force -ErrorAction SilentlyContinue).Count -eq 0) {
                & cmd.exe /c rmdir "$origin" | Out-Null
                if (-not (Test-Exists $origin)) { $log.Add("empty folder at the path removed (cut-off junction): $origin") }
            }
            if (Test-Exists $origin) { Write-Warning "$origin is a real item: not moving the id folder back (conflict)"; continue }
            [IO.Directory]::Move($idDir, $origin)
            $log.Add("moved back: $id -> $origin")
            Remove-Item -LiteralPath $o.FullName -Force
            Remove-Item -LiteralPath (Join-Path $store "$id.denies") -Force -ErrorAction SilentlyContinue
        }
        # stray junctions at known folder paths
        foreach ($f in $rootFolders) {
            if (Test-IsReparse $f.Path) { & cmd.exe /c rmdir "$($f.Path)" | Out-Null; $log.Add("stray junction removed: $($f.Path)") }
        }
        # 4. remove the store when it is empty (rmdir fails safely when it is not)
        $left = @(Get-ChildItem -LiteralPath $store -Force -ErrorAction SilentlyContinue)
        if ($left.Count -eq 0) {
            & attrib.exe -s -h $store | Out-Null
            & cmd.exe /c rmdir "$store" | Out-Null
            $log.Add('store removed')
        } else {
            Write-Warning "Store not empty ($($left.Name -join ', ')); left in place."
        }
    } else {
        foreach ($f in $rootFolders) {
            if (Test-IsReparse $f.Path) { & cmd.exe /c rmdir "$($f.Path)" | Out-Null; $log.Add("stray junction removed: $($f.Path)") }
        }
    }
    # v1.0 old-style locks (and any leftover deny / Hidden+System on the known folders)
    foreach ($f in $rootFolders) {
        if (-not (Test-Exists $f.Path) -or (Test-IsReparse $f.Path)) { continue }
        if (@(Get-EveryoneDeny $f.Path).Count) {
            if (Invoke-Icacls $f.Path @('/remove:d', $script:EveryoneSid)) { $log.Add("deny removed (old-style): $($f.Path)") }
        }
        $a = Get-AttrSafe $f.Path
        if ($a -band ([IO.FileAttributes]::Hidden -bor [IO.FileAttributes]::System)) {
            & attrib.exe -s -h $f.Path | Out-Null
            $log.Add("attributes cleared: $($f.Path)")
        }
    }
    , $log
}

function Read-Manifest([string]$ERoot) {
    $f = Join-Path $ERoot 'testenv.json'
    if (Test-Path -LiteralPath $f) { Get-Content -LiteralPath $f -Raw | ConvertFrom-Json }
}

# Validates the roots that exist (each must carry the marker); returns the layout plus the validated root list.
function Get-ValidatedEnv([string]$ERoot, [string]$HRoot) {
    $roots = @()
    $e = $null; $h = $null
    if (Test-Exists $ERoot) { $e = Resolve-TestRoot $ERoot; $roots += $e } else { Assert-NotForbiddenPath $ERoot; $e = Get-FullPathSafe $ERoot }
    if (Test-Exists $HRoot) { $h = Resolve-TestRoot $HRoot; $roots += $h } else { Assert-NotForbiddenPath $HRoot; $h = Get-FullPathSafe $HRoot }
    $layout = Get-EnvLayout $e $h
    $layout | Add-Member -NotePropertyName ExistingRoots -NotePropertyValue $roots
    $layout
}
