#Requires -Version 7
<#
.SYNOPSIS
  Helper for TESTING section R ("Recover after reinstall", simulated with a second Windows account): makes the test
  folders the old account's own, keeps a copy of that account's FolderLatch settings in E:\FolderLatch-Test\old-settings,
  puts it back in your own account, and cleans up.
.DESCRIPTION
  One mode per run:
    -OwnCopies  In the OLD account (e.g. FLOld), before FolderLatch Setup: FolderLatch can only lock folders the
                account owns, and the test folders were made by your own account. Each private test folder
                (Private-Big, Private-Photos, Private-Docs, プライベート 写真) is copied next to itself (robocopy, data,
                attributes and times only, so the copies belong to this account), the counts are compared, then the
                original is deleted and the copy takes its name. Refuses a folder that is not a plain folder (latched,
                a link) or a count mismatch (then nothing is deleted). Private-Big takes a few minutes.
    -Save       In the OLD account, after exiting FolderLatch: copies the settings file the test copy uses
                (app-v2\folderlatch2.settings.json, or %LOCALAPPDATA%\FolderLatch\... if a settings file is already
                there or app-v2 is not writable; FOLDERLATCH_TEST_SETTINGS_DIR if set) to old-settings. -WithRecent also copies THIS account's Recent *.lnk files whose target is inside a test
                root to old-settings\recent (only this account's own Recent folder is read).
    -Restore    In YOUR account: copies old-settings\folderlatch2.settings.json to where the test copy reads its settings.
                A different settings file already there is first moved to old-settings\backup (with its path noted).
    -Clean      In YOUR account, at the end: puts a backed-up settings file back where it was, then deletes old-settings.
  Never touches drive G:, never anything outside the two marked test roots and the settings files named above, and
  refuses to run while any FolderLatch.exe runs. Needs no administrator rights.
.EXAMPLE
  ./tools/testenv/Save-OldSettings.ps1 -OwnCopies          # FLOld, before Setup
  ./tools/testenv/Save-OldSettings.ps1 -Save -WithRecent   # FLOld, after exiting FolderLatch
  ./tools/testenv/Save-OldSettings.ps1 -Restore            # your account
  ./tools/testenv/Save-OldSettings.ps1 -Clean              # your account, after Reset-TestEnv.ps1
#>
[CmdletBinding(DefaultParameterSetName = 'Save')]
param(
    [Parameter(Mandatory, ParameterSetName = 'OwnCopies')] [switch]$OwnCopies,
    [Parameter(Mandatory, ParameterSetName = 'Save')] [switch]$Save,
    [Parameter(ParameterSetName = 'Save')] [switch]$WithRecent,
    [Parameter(Mandatory, ParameterSetName = 'Restore')] [switch]$Restore,
    [Parameter(Mandatory, ParameterSetName = 'Clean')] [switch]$Clean,
    [string]$ERoot = 'E:\FolderLatch-Test',
    [string]$HRoot = 'H:\FolderLatch-Test'
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'TestEnv.Common.ps1')
Assert-NoFolderLatchRunning
$te = Get-ValidatedEnv $ERoot $HRoot
$oldDir = Join-Path $te.ERoot 'old-settings'
$savedFile = Join-Path $oldDir 'folderlatch2.settings.json'
$backupDir = Join-Path $oldDir 'backup'
$v2Dir = Join-Path $te.ERoot 'app-v2'

# Where app-v2 reads its settings. A Debug copy started with FOLDERLATCH_TEST_SETTINGS_DIR uses that folder only. Else
# SettingsStoreV3.CreateDefault (2.0.2): next to the exe if a settings file is there; else %LOCALAPPDATA%\FolderLatch if a
# settings file is there; else next to the exe if the folder is writable; else %LOCALAPPDATA%\FolderLatch.
function Get-AppSettingsPath {
    if ($env:FOLDERLATCH_TEST_SETTINGS_DIR) { return Join-Path $env:FOLDERLATCH_TEST_SETTINGS_DIR 'folderlatch2.settings.json' }
    $portable = Join-Path $v2Dir 'folderlatch2.settings.json'
    if ((Test-Path -LiteralPath $portable) -or (Test-Path -LiteralPath (Join-Path $v2Dir 'folderlatch.settings.json'))) { return $portable }
    $localDir = Join-Path $env:LOCALAPPDATA 'FolderLatch'
    if ((Test-Path -LiteralPath (Join-Path $localDir 'folderlatch2.settings.json')) -or (Test-Path -LiteralPath (Join-Path $localDir 'folderlatch.settings.json'))) {
        return Join-Path $localDir 'folderlatch2.settings.json'
    }
    try {
        $probe = Join-Path $v2Dir ('.folderlatch-write-test-' + [guid]::NewGuid().ToString('N'))
        [IO.File]::Create($probe, 1, [IO.FileOptions]::DeleteOnClose).Dispose()
        return $portable
    } catch {
        return Join-Path $env:LOCALAPPDATA 'FolderLatch\folderlatch2.settings.json'
    }
}

function Get-Counts([string]$Path) {
    $items = @(Get-ChildItem -LiteralPath $Path -Recurse -Force -Attributes !ReparsePoint)
    [pscustomobject]@{ Files = @($items | Where-Object { -not $_.PSIsContainer }).Count; Dirs = @($items | Where-Object { $_.PSIsContainer }).Count }
}

switch ($PSCmdlet.ParameterSetName) {
    'OwnCopies' {
        $me = [Security.Principal.WindowsIdentity]::GetCurrent().User
        foreach ($f in @($te.Folders) + @($te.Japanese)) {
            if (-not ($te.ExistingRoots -contains $f.Root)) { Write-Warning "$($f.Name): root $($f.Root) missing, skipped."; continue }
            $attr = Get-AttrSafe $f.Path
            if ($null -eq $attr -or -not ($attr -band [IO.FileAttributes]::Directory) -or ($attr -band [IO.FileAttributes]::ReparsePoint)) {
                Write-Warning "$($f.Name): not a plain folder (latched, a link or missing). Run Reset-TestEnv.ps1 in your own account first. Skipped."
                continue
            }
            if (Get-EveryoneDeny $f.Path) { Write-Warning "$($f.Name): has a Deny entry (locked by 1.0?). Skipped."; continue }
            $owner = (Get-Acl -LiteralPath $f.Path).GetOwner([Security.Principal.SecurityIdentifier])
            if ($owner -eq $me) { Write-Host "$($f.Name): already this account's own."; continue }

            $copy = "$($f.Path).own-copy"
            if (Test-Exists $copy) { throw "$copy already exists (an earlier run stopped?). Check it, delete it by hand, run again." }
            Write-Host "$($f.Name): copying as this account..."
            & robocopy.exe $f.Path $copy /E /COPY:DAT /DCOPY:DAT /XJ /R:0 /W:0 /NFL /NDL /NJH /NJS /NP | Out-Null
            if ($LASTEXITCODE -ge 8) { throw "robocopy failed ($LASTEXITCODE) for $($f.Name). The original is untouched; delete $copy by hand." }
            $a = Get-Counts $f.Path; $b = Get-Counts $copy
            if ($a.Files -ne $b.Files -or $a.Dirs -ne $b.Dirs) {
                throw "$($f.Name): counts differ (original $($a.Files)/$($a.Dirs), copy $($b.Files)/$($b.Dirs)). The original is untouched; delete $copy by hand."
            }
            Remove-InsideRoot $f.Path $f.Root
            if (Test-Exists $f.Path) { throw "$($f.Name): the original could not be deleted completely (a file open?). Your data is in $copy; close programs, delete what is left of $($f.Path), rename the copy back." }
            Rename-Item -LiteralPath $copy -NewName $f.Name
            Write-Host "$($f.Name): now this account's own ($($b.Files) files, $($b.Dirs) folders)."
        }
    }
    'Save' {
        $settings = Get-AppSettingsPath
        if (-not (Test-Path -LiteralPath $settings)) { throw "No settings file at $settings. Run FolderLatch Setup in this account first." }
        New-Item -ItemType Directory -Force -Path $oldDir | Out-Null
        Copy-Item -LiteralPath $settings -Destination $savedFile -Force
        Write-Host "Saved $settings -> $savedFile"
        if ($WithRecent) {
            $recent = [Environment]::GetFolderPath('Recent')
            $dest = Join-Path $oldDir 'recent'
            New-Item -ItemType Directory -Force -Path $dest | Out-Null
            $shell = New-Object -ComObject WScript.Shell
            $n = 0
            foreach ($lnk in Get-ChildItem -LiteralPath $recent -Filter '*.lnk' -File -ErrorAction SilentlyContinue) {
                $target = try { $shell.CreateShortcut($lnk.FullName).TargetPath } catch { '' }
                if ($target -and ($te.ExistingRoots | Where-Object { Test-PathInside $target $_ })) {
                    Copy-Item -LiteralPath $lnk.FullName -Destination $dest -Force
                    $n++
                }
            }
            Write-Host "Copied $n Recent shortcut(s) into the test folders -> $dest"
        }
    }
    'Restore' {
        if (-not (Test-Path -LiteralPath $savedFile)) { throw "Nothing saved: $savedFile is missing (run -Save in the old account)." }
        $target = Get-AppSettingsPath
        if (Test-Path -LiteralPath $target) {
            if ((Get-FileHash -LiteralPath $target).Hash -eq (Get-FileHash -LiteralPath $savedFile).Hash) {
                Write-Host "The saved settings are already in place: $target"
                return
            }
            New-Item -ItemType Directory -Force -Path $backupDir | Out-Null
            $stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
            Move-Item -LiteralPath $target -Destination (Join-Path $backupDir "folderlatch2.settings.$stamp.json")
            Set-Content -LiteralPath (Join-Path $backupDir "folderlatch2.settings.$stamp.path.txt") -Value $target -Encoding utf8
            Write-Host "Backed up the settings file that was there -> $backupDir"
        }
        New-Item -ItemType Directory -Force -Path (Split-Path $target) | Out-Null
        Copy-Item -LiteralPath $savedFile -Destination $target
        Write-Host "Restored $savedFile -> $target"
    }
    'Clean' {
        if (Test-Path -LiteralPath $backupDir) {
            foreach ($b in Get-ChildItem -LiteralPath $backupDir -Filter 'folderlatch2.settings.*.json' | Sort-Object Name) {
                $pathFile = $b.FullName -replace '\.json$', '.path.txt'
                $original = (Get-Content -LiteralPath $pathFile -Raw -Encoding utf8).Trim()
                if (Test-Path -LiteralPath $original) {
                    Write-Warning "A settings file is at $original again; the backup is left at $($b.FullName). Compare them by hand."
                    return
                }
                Move-Item -LiteralPath $b.FullName -Destination $original
                Write-Host "Put back your settings file: $original"
            }
        }
        if (Test-Path -LiteralPath $oldDir) {
            Remove-InsideRoot $oldDir $te.ERoot
            Write-Host "Deleted $oldDir"
        }
    }
}
