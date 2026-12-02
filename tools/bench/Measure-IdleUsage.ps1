#Requires -Version 7
<#
.SYNOPSIS
  Measures FolderLatch's idle cost in the tray: CPU time, private memory, working set, threads, handles,
  GDI/USER objects.
.DESCRIPTION
  Starts the given exe with --tray, waits -WarmupSeconds (start-up plus the one-shot memory trim), then samples
  for -Seconds and prints one line. The exe's folder must contain a test folderlatch.settings.json pointing only
  at throw-away folders (Capture-Windows.ps1 creates such a setup).
  SAFETY: never point it at the owner's folders or settings. Only one FolderLatch runs per Windows session: the
  script refuses to start if any FolderLatch is running, and it stops only the process it started.
  Folders locked during the run (LockOnStart) are unlocked again at the end if listed in -UnlockFolders.
.EXAMPLE
  ./Measure-IdleUsage.ps1 -Exe D:\fl-test\FolderLatch.exe -Label 'v1.0.0' -UnlockFolders D:\fl-test\data\A, D:\fl-test\data\B
#>
param(
    [Parameter(Mandatory)] [string]$Exe,
    [string]$Label = 'run',
    [int]$WarmupSeconds = 20,
    [int]$Seconds = 60,
    [string[]]$UnlockFolders = @()
)
$ErrorActionPreference = 'Stop'
Add-Type -Namespace Bench -Name Gui -MemberDefinition '[DllImport("user32.dll")] public static extern uint GetGuiResources(System.IntPtr h, uint flags);'

if (Get-Process FolderLatch -ErrorAction SilentlyContinue) { 'A FolderLatch is already running - not measuring (exit it first).'; return }

$p = Start-Process $Exe -ArgumentList '--tray' -PassThru
try {
    Start-Sleep -Seconds $WarmupSeconds
    $p.Refresh(); $cpu0 = $p.TotalProcessorTime
    Start-Sleep -Seconds $Seconds
    $p.Refresh(); $cpu1 = $p.TotalProcessorTime
    $gdi = [Bench.Gui]::GetGuiResources($p.Handle, 0); $user = [Bench.Gui]::GetGuiResources($p.Handle, 1)
    "{0,-16} CPU/{1}s {2,5:N0} ms | private {3,5:N1} MB | working set {4,5:N1} MB | threads {5} | handles {6} | GDI {7} | USER {8}" -f
        $Label, $Seconds, ($cpu1 - $cpu0).TotalMilliseconds, ($p.PrivateMemorySize64 / 1MB), ($p.WorkingSet64 / 1MB),
        $p.Threads.Count, $p.HandleCount, $gdi, $user
}
finally {
    Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
    foreach ($d in $UnlockFolders) { if (Test-Path $d) { attrib -s -h $d; icacls $d /remove:d '*S-1-1-0' | Out-Null } }
}
