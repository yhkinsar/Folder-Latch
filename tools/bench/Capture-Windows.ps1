<#
.SYNOPSIS
  Screenshots FolderLatch's real windows (status, wrong-code prompt, folder list, start screen after all locked,
  Settings) in light or dark theme, driving a test copy with Win32 messages. Needs PowerShell 7.
.DESCRIPTION
  Creates a self-contained fixture next to the exe: data\Photos (unlocked), data\Documents (locked), data\Games
  (missing) and a folderlatch.settings.json with code 1234 (PBKDF2, 1000 iterations). Clicks buttons by posting
  WM_LBUTTONDOWN/UP and fills the code box with WM_SETTEXT (UI Automation Invoke blocks while a modal dialog is
  open). Captures with PrintWindow. Set $env:DUMP=1 to print every child control's bounds (margin checks).
  SAFETY: use a throw-away exe folder (e.g. `dotnet build src/FolderLatch.App -c Release -o <dir>`); it overwrites
  that folder's settings file. Don't run while another FolderLatch is running (single instance).
.EXAMPLE
  ./Capture-Windows.ps1 -Exe D:\fl-test\FolderLatch.exe -Out D:\fl-test\shots -Theme dark
#>param(
    [Parameter(Mandatory)] [string]$Exe,
    [Parameter(Mandatory)] [string]$Out,
    [ValidateSet('light', 'dark')] [string]$Theme = 'light'
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
Add-Type -TypeDefinition @'
using System; using System.Collections.Generic; using System.Runtime.InteropServices; using System.Text;
public static class W {
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc f, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr p, EnumProc f, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr dc, uint flags);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern IntPtr SendMessage(IntPtr h, uint m, IntPtr w, string l);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr v);
    public struct RECT { public int Left, Top, Right, Bottom; }
    public static string Text(IntPtr h) { var s = new StringBuilder(512); GetWindowText(h, s, 512); return s.ToString(); }
    public static string Cls(IntPtr h) { var s = new StringBuilder(256); GetClassName(h, s, 256); return s.ToString(); }
    public static List<IntPtr> TopWindows(uint pid) { var r = new List<IntPtr>(); EnumWindows((h, l) => { uint p; GetWindowThreadProcessId(h, out p); if (p == pid && IsWindowVisible(h)) r.Add(h); return true; }, IntPtr.Zero); return r; }
    public static List<IntPtr> Children(IntPtr parent) { var r = new List<IntPtr>(); EnumChildWindows(parent, (h, l) => { if (IsWindowVisible(h)) r.Add(h); return true; }, IntPtr.Zero); return r; }
    public static void Click(IntPtr h) { RECT r; GetWindowRect(h, out r); int x = (r.Right - r.Left) / 2, y = (r.Bottom - r.Top) / 2; IntPtr lp = (IntPtr)((y << 16) | x); PostMessage(h, 0x0201, (IntPtr)1, lp); PostMessage(h, 0x0202, IntPtr.Zero, lp); }
}
'@

$root = Split-Path $Exe
$folders = foreach ($n in 'Photos', 'Documents') { $p = Join-Path $root "data\$n"; New-Item -ItemType Directory -Force $p | Out-Null; Set-Content "$p\x.txt" x; $p }

# Settings: code 1234 (PBKDF2, 1000 iterations), Photos unlocked, Documents locked, Games missing.
$salt = [byte[]](1..16)
$hash = [System.Security.Cryptography.Rfc2898DeriveBytes]::Pbkdf2([Text.Encoding]::UTF8.GetBytes('1234'), $salt, 1000,
    [System.Security.Cryptography.HashAlgorithmName]::SHA256, 32)
@{
    SchemaVersion = 2; Folders = @(@{ Path = $folders[0] }, @{ Path = $folders[1] }, @{ Path = (Join-Path $root 'data\Games') })
    TrayName = 'FolderLatch'; AutoLockMinutes = 15; LockOnStart = $false; HotkeyEnabled = $true; LockHotkey = 'Ctrl+Shift+F9'
    CodeSalt = [Convert]::ToBase64String($salt); CodeHash = [Convert]::ToBase64String($hash); CodeIterations = 1000
} | ConvertTo-Json -Depth 4 | Set-Content (Join-Path $root 'folderlatch.settings.json')
icacls $folders[1] /deny '*S-1-1-0:(OI)(CI)(RD,X)' | Out-Null; attrib +h +s $folders[1]

[W]::SetProcessDpiAwarenessContext([IntPtr]-4) | Out-Null  # per-monitor v2: true pixels
New-Item -ItemType Directory -Force $Out | Out-Null
$env:FOLDERLATCH_THEME = $Theme
$proc = Start-Process $Exe -PassThru

function Get-Window([string]$titleLike, [int]$timeout = 15) {
    $deadline = (Get-Date).AddSeconds($timeout)
    while ((Get-Date) -lt $deadline) {
        $w = [W]::TopWindows([uint32]$proc.Id) | Where-Object { [W]::Text($_) -like $titleLike } | Select-Object -First 1
        if ($w) { Start-Sleep -Milliseconds 800; return $w }
        Start-Sleep -Milliseconds 250
    }
    throw "window '$titleLike' not found (have: $(([W]::TopWindows([uint32]$proc.Id) | ForEach-Object { [W]::Text($_) }) -join ', '))"
}
function Save-Shot([IntPtr]$h, [string]$name) {
    $r = New-Object W+RECT; [W]::GetWindowRect($h, [ref]$r) | Out-Null
    $bmp = [System.Drawing.Bitmap]::new($r.Right - $r.Left, $r.Bottom - $r.Top)
    $g = [System.Drawing.Graphics]::FromImage($bmp); $dc = $g.GetHdc()
    [W]::PrintWindow($h, $dc, 2) | Out-Null
    $g.ReleaseHdc($dc); $g.Dispose(); $bmp.Save((Join-Path $Out "$name.png")); $bmp.Dispose()
    "saved $name ($($r.Right - $r.Left)x$($r.Bottom - $r.Top), window DPI $([W]::GetDpiForWindow($h)))"
}
function Click-Button([IntPtr]$w, [string]$name) {
    $b = [W]::Children($w) | Where-Object { ([W]::Text($_) -replace '&', '') -eq $name } | Select-Object -First 1
    if (-not $b) { throw "button '$name' not found" }
    [W]::Click($b); Start-Sleep -Milliseconds 400
}
function Set-Code([IntPtr]$w, [string]$code) {
    $e = [W]::Children($w) | Where-Object { [W]::Cls($_) -like '*EDIT*' } | Select-Object -First 1
    [W]::SendMessage($e, 0x000C, [IntPtr]::Zero, $code) | Out-Null # WM_SETTEXT
}

function Dump-Controls([IntPtr]$w) {
    $wr = New-Object W+RECT; [W]::GetWindowRect($w, [ref]$wr) | Out-Null
    foreach ($c in [W]::Children($w)) { $r = New-Object W+RECT; [W]::GetWindowRect($c, [ref]$r) | Out-Null
        "{0,-28} x={1,4} y={2,4} w={3,4} h={4,4}" -f ([W]::Text($c)), ($r.Left-$wr.Left), ($r.Top-$wr.Top), ($r.Right-$r.Left), ($r.Bottom-$r.Top) }
}
try {
    $main = Get-Window 'FolderLatch'
    Save-Shot $main "1-status-$Theme"
    if ($env:DUMP) { Dump-Controls $main }

    Click-Button $main 'Unlock…'
    $prompt = Get-Window 'Unlock*'
    Set-Code $prompt '0000'; Click-Button $prompt 'Unlock'; Start-Sleep -Milliseconds 600
    Save-Shot $prompt "2-prompt-wrong-$Theme"
    Set-Code $prompt '1234'; Click-Button $prompt 'Unlock'
    Start-Sleep -Milliseconds 1500
    $main = Get-Window 'FolderLatch'
    Save-Shot $main "3-folders-$Theme"
    if ($env:DUMP) { Dump-Controls $main }

    # Lock the last unlocked folder outside the app: within one refresh (5 s) the list should close.
    icacls $folders[0] /deny '*S-1-1-0:(OI)(CI)(RD,X)' | Out-Null
    Start-Sleep -Seconds 7
    Save-Shot $main "5-after-all-locked-$Theme"

    Click-Button $main 'Settings'
    $prompt = Get-Window '*settings'
    Set-Code $prompt '1234'; Click-Button $prompt 'Continue'
    Start-Sleep -Milliseconds 1500
    $settings = Get-Window '*settings'
    Save-Shot $settings "4-settings-$Theme"
}
finally {
    Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue
    foreach ($f in $folders) { attrib -h -s $f; icacls $f /remove:d '*S-1-1-0' | Out-Null }
}
