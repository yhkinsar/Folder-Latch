<#
.SYNOPSIS
  Starts a test copy with no settings file (first-run Setup), prints the left/right margins of the widest
  controls relative to the client area, and saves a screenshot. Needs PowerShell 7.
.DESCRIPTION
  The exe's folder must NOT contain folderlatch.settings.json. Equal left and right margins (or right = left +
  scrollbar width when the page scrolls) mean the layout is centred.
.EXAMPLE
  ./Capture-Setup.ps1 -Exe D:\fl-setup\FolderLatch.exe -Out D:\fl-setup\shots
#>param([Parameter(Mandatory)] [string]$Exe, [Parameter(Mandatory)] [string]$Out)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
Add-Type -TypeDefinition @'
using System; using System.Collections.Generic; using System.Runtime.InteropServices; using System.Text;
public static class W2 {
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc f, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr p, EnumProc f, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr dc, uint flags);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool ClientToScreen(IntPtr h, ref POINT p);
    public struct RECT { public int Left, Top, Right, Bottom; }
    public struct POINT { public int X, Y; }
    public static string Text(IntPtr h) { var s = new StringBuilder(512); GetWindowText(h, s, 512); return s.ToString(); }
    public static List<IntPtr> TopWindows(uint pid) { var r = new List<IntPtr>(); EnumWindows((h, l) => { uint p; GetWindowThreadProcessId(h, out p); if (p == pid && IsWindowVisible(h)) r.Add(h); return true; }, IntPtr.Zero); return r; }
    public static List<IntPtr> Children(IntPtr parent) { var r = new List<IntPtr>(); EnumChildWindows(parent, (h, l) => { if (IsWindowVisible(h)) r.Add(h); return true; }, IntPtr.Zero); return r; }
}
'@
New-Item -ItemType Directory -Force $Out | Out-Null
$proc = Start-Process $Exe -PassThru
try {
    $w = $null
    for ($i = 0; $i -lt 60 -and -not $w; $i++) {
        Start-Sleep -Milliseconds 250
        $w = [W2]::TopWindows([uint32]$proc.Id) | Where-Object { [W2]::Text($_) -like 'Set up*' } | Select-Object -First 1
    }
    if (-not $w) { throw 'Setup window not found' }
    Start-Sleep -Milliseconds 800

    $cr = New-Object W2+RECT; [W2]::GetClientRect($w, [ref]$cr) | Out-Null
    $origin = New-Object W2+POINT; [W2]::ClientToScreen($w, [ref]$origin) | Out-Null
    "client width: $($cr.Right)"
    # Margins of the widest visible children (cards, buttons) relative to the client area.
    $rows = foreach ($c in [W2]::Children($w)) {
        $r = New-Object W2+RECT; [W2]::GetWindowRect($c, [ref]$r) | Out-Null
        [pscustomobject]@{ Text = [W2]::Text($c); Left = $r.Left - $origin.X; Right = $cr.Right - ($r.Right - $origin.X); Width = $r.Right - $r.Left }
    }
    $rows | Where-Object { $_.Width -ge 300 -and $_.Width -lt $cr.Right } | Sort-Object Width -Descending | Select-Object -First 6 |
        ForEach-Object { "  {0,-14} left margin {1,3}  right margin {2,3}  width {3}" -f ($_.Text.Substring(0, [Math]::Min(14, $_.Text.Length))), $_.Left, $_.Right, $_.Width }

    $wr = New-Object W2+RECT; [W2]::GetWindowRect($w, [ref]$wr) | Out-Null
    $bmp = [System.Drawing.Bitmap]::new($wr.Right - $wr.Left, $wr.Bottom - $wr.Top)
    $g = [System.Drawing.Graphics]::FromImage($bmp); $dc = $g.GetHdc(); [W2]::PrintWindow($w, $dc, 2) | Out-Null
    $g.ReleaseHdc($dc); $g.Dispose(); $bmp.Save((Join-Path $Out 'setup.png')); $bmp.Dispose()
    'saved setup.png'
}
finally { Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue }
