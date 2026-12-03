<#
.SYNOPSIS
  Times how long FolderLatch takes to handle a move between monitors (SetWindowPos to each monitor in turn, then
  a WM_NULL round trip until the window is idle). Needs two monitors and PowerShell 7; differing scaling shows DPI costs.
.DESCRIPTION
  -Settings opens Settings first (clicks Settings, enters the code 1234, Continue) and measures that window.
  The exe folder needs a test settings file with code 1234 (Capture-Windows.ps1 creates one).
  Results on the owner's PC (125 % + 100 % monitors): PerMonitorV2 Settings ~420 ms, status ~80 ms;
  SystemAware ~3 ms (see docs/BENCHMARKS.md).
.EXAMPLE
  ./Measure-MonitorSwitch.ps1 -Exe D:\fl-test\FolderLatch.exe -Settings -Label 'settings'
#>param([Parameter(Mandatory)] [string]$Exe, [int]$Moves = 6, [string]$Label = 'run', [switch]$Settings)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms
Add-Type -TypeDefinition @'
using System; using System.Collections.Generic; using System.Runtime.InteropServices; using System.Text;
public static class M {
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc f, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr v);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] public static extern IntPtr SendMessageTimeout(IntPtr h, uint m, IntPtr w, IntPtr l, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr p, EnumProc f, IntPtr l);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern IntPtr SendMessage(IntPtr h, uint m, IntPtr w, string l);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    public struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    public static IntPtr Child(IntPtr parent, string text, bool edit) { IntPtr r = IntPtr.Zero; EnumChildWindows(parent, (h, l) => { var c = new StringBuilder(256); GetClassName(h, c, 256); bool match = edit ? c.ToString().ToUpper().Contains("EDIT") : Text(h).Replace("&", "") == text; if (IsWindowVisible(h) && match) { r = h; return false; } return true; }, IntPtr.Zero); return r; }
    public static void Click(IntPtr h) { RECT rc; GetWindowRect(h, out rc); int x = (rc.Right - rc.Left) / 2, y = (rc.Bottom - rc.Top) / 2; IntPtr lp = (IntPtr)((y << 16) | x); PostMessage(h, 0x0201, (IntPtr)1, lp); PostMessage(h, 0x0202, IntPtr.Zero, lp); }
    public static string Text(IntPtr h) { var s = new StringBuilder(256); GetWindowText(h, s, 256); return s.ToString(); }
    public static IntPtr Find(uint pid, string title) { IntPtr r = IntPtr.Zero; EnumWindows((h, l) => { uint p; GetWindowThreadProcessId(h, out p); if (p == pid && IsWindowVisible(h) && Text(h).StartsWith(title)) { r = h; return false; } return true; }, IntPtr.Zero); return r; }
}
'@
[M]::SetProcessDpiAwarenessContext([IntPtr]-4) | Out-Null
$screens = [System.Windows.Forms.Screen]::AllScreens
if ($screens.Count -lt 2) { 'only one monitor'; return }

$proc = Start-Process $Exe -PassThru
try {
    $w = [IntPtr]::Zero
    for ($i = 0; $i -lt 60 -and $w -eq [IntPtr]::Zero; $i++) { Start-Sleep -Milliseconds 250; $w = [M]::Find([uint32]$proc.Id, 'FolderLatch') }
    if ($w -eq [IntPtr]::Zero) { throw 'window not found' }
    Start-Sleep -Milliseconds 800
    if ($Settings) {
        [M]::Click([M]::Child($w, 'Settings', $false)); Start-Sleep -Milliseconds 800
        $prompt = [M]::Find([uint32]$proc.Id, 'FolderLatch settings')
        [M]::SendMessage([M]::Child($prompt, '', $true), 0x000C, [IntPtr]::Zero, '1234') | Out-Null
        [M]::Click([M]::Child($prompt, 'Continue', $false)); Start-Sleep -Milliseconds 1500
        $w = [M]::Find([uint32]$proc.Id, 'FolderLatch settings')
        if ($w -eq [IntPtr]::Zero) { throw 'settings window not found' }
    }
    $times = @()
    for ($i = 0; $i -lt $Moves; $i++) {
        $s = $screens[$i % 2]
        $x = $s.WorkingArea.X + 100; $y = $s.WorkingArea.Y + 100
        $sw = [Diagnostics.Stopwatch]::StartNew()
        [M]::SetWindowPos($w, [IntPtr]::Zero, $x, $y, 0, 0, 0x0001 -bor 0x0004 -bor 0x0010) | Out-Null   # NOSIZE|NOZORDER|NOACTIVATE
        $r = [IntPtr]::Zero
        [M]::SendMessageTimeout($w, 0, [IntPtr]::Zero, [IntPtr]::Zero, 0, 10000, [ref]$r) | Out-Null    # WM_NULL: wait until idle
        $sw.Stop()
        Start-Sleep -Milliseconds 400
        $times += $sw.Elapsed.TotalMilliseconds
        "  move {0}: to {1,-12} window DPI {2,3}  {3,6:N0} ms" -f ($i + 1), $s.DeviceName.Replace('\\.\', ''), [M]::GetDpiForWindow($w), $sw.Elapsed.TotalMilliseconds
    }
    "{0}: average {1:N0} ms, worst {2:N0} ms" -f $Label, ($times | Measure-Object -Average).Average, ($times | Measure-Object -Maximum).Maximum
}
finally { Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue }
