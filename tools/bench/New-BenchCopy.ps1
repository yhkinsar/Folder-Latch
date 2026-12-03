#Requires -Version 7
<#
.SYNOPSIS
  Creates a throw-away FolderLatch test copy: exe + settings with a known code + empty test folders.
.DESCRIPTION
  Purpose: a safe target for tools/bench/Harness (idle, soak, start-up) and manual checks.
  Creates <Root>\copy\FolderLatch.exe (copied from -Exe), <Root>\folders\<names> (each with the marker file
  .folderlatch-bench that the harness requires), and <Root>\copy\folderlatch.settings.json with:
  code -Code hashed with PBKDF2-SHA256 at -Iterations (1,000 by default so prompts are fast; the app reads the count
  from the file), auto-lock -AutoLockMinutes, lock on start, Win+L lock, shortcut Ctrl+Shift+F11 (unlikely to clash).

  Safety rules:
  - Root must be a new or empty throw-away folder. Never point anything here at the owner's real folders.
  - One FolderLatch per Windows session: exit the owner's copy (ask them) before running a test copy; never kill it.
  - Run Remove-BenchCopy.ps1 afterwards to unlock the test folders.
.PARAMETER Root
  New or empty folder for the test copy, e.g. D:\flbench. It must not be a drive root.
.PARAMETER Exe
  The FolderLatch.exe to test (e.g. artifacts\publish\FolderLatch.exe).
.EXAMPLE
  ./tools/bench/New-BenchCopy.ps1 -Root D:\flbench -Exe artifacts\publish\FolderLatch.exe
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string]$Root,
    [Parameter(Mandatory)] [string]$Exe,
    [string[]]$FolderNames = @('Alpha', 'Bravo', 'Charlie'),
    [string]$Code = 'test1234',
    [int]$Iterations = 1000,
    [int]$AutoLockMinutes = 1
)

$ErrorActionPreference = 'Stop'
$Root = [IO.Path]::GetFullPath($Root)
if ([IO.Path]::GetPathRoot($Root).TrimEnd('\') -eq $Root.TrimEnd('\')) { throw "Root must not be a drive root." }
if ((Test-Path $Root) -and (Get-ChildItem $Root -Force | Select-Object -First 1)) { throw "Root $Root is not empty." }

$copy = Join-Path $Root 'copy'
New-Item -ItemType Directory -Force $copy | Out-Null
Copy-Item $Exe (Join-Path $copy 'FolderLatch.exe')

$folders = foreach ($name in $FolderNames) {
    $dir = Join-Path $Root "folders\$name"
    New-Item -ItemType Directory -Force $dir | Out-Null
    Set-Content (Join-Path $dir '.folderlatch-bench') 'Throw-away FolderLatch bench folder.'
    @{ Path = $dir }
}

$salt = [Security.Cryptography.RandomNumberGenerator]::GetBytes(16)
$hash = [Security.Cryptography.Rfc2898DeriveBytes]::Pbkdf2(
    [Text.Encoding]::UTF8.GetBytes($Code), $salt, $Iterations, [Security.Cryptography.HashAlgorithmName]::SHA256, 32)

[ordered]@{
    SchemaVersion     = 2
    Folders           = @($folders)
    TrayName          = 'FolderLatch'
    AutoLockMinutes   = $AutoLockMinutes
    LockOnWindowsLock = $true
    LockOnStart       = $true
    HotkeyEnabled     = $true
    LockHotkey        = 'Ctrl+Shift+F11'
    CodeSalt          = [Convert]::ToBase64String($salt)
    CodeHash          = [Convert]::ToBase64String($hash)
    CodeIterations    = $Iterations
} | ConvertTo-Json -Depth 4 | Set-Content (Join-Path $copy 'folderlatch.settings.json')

Write-Host "Test copy: $(Join-Path $copy 'FolderLatch.exe')  (code: $Code)" -ForegroundColor Green
