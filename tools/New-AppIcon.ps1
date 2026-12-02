#Requires -Version 7
<#
.SYNOPSIS
  Regenerates src/FolderLatch.App/FolderLatch.ico (the exe's icon) from src/FolderLatch.App/PadlockArt.cs.
.DESCRIPTION
  The same PadlockArt class draws the tray and window icons at run time, so the exe icon always matches.
  Run this after changing PadlockArt.cs, then commit the .ico. Needs Windows (System.Drawing).
#>
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$source = Get-Content (Join-Path $root 'src/FolderLatch.App/PadlockArt.cs') -Raw
$refs = @('System.Drawing.Common', 'System.Drawing.Primitives')
# PowerShell on .NET 9+ splits GDI+ into extra assemblies that must be referenced too.
$runtimeDir = [System.Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()
$desktopDir = Split-Path ([System.Drawing.Bitmap].Assembly.Location)
foreach ($extra in 'System.Private.Windows.GdiPlus', 'System.Private.Windows.Core') {
    if ((Test-Path (Join-Path $runtimeDir "$extra.dll")) -or (Test-Path (Join-Path $desktopDir "$extra.dll"))) {
        $refs += $extra
    }
}
Add-Type -TypeDefinition $source -ReferencedAssemblies $refs

$sizes = 16, 20, 24, 32, 40, 48, 64, 256
$images = foreach ($size in $sizes) {
    $bmp = [FolderLatch.App.PadlockArt]::Render($size, [FolderLatch.App.PadlockArt]::LockedColor, $false)
    $ms = [System.IO.MemoryStream]::new()
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    , $ms.ToArray()
}

$out = Join-Path $root 'src/FolderLatch.App/FolderLatch.ico'
$fs = [System.IO.File]::Create($out)
$w = [System.IO.BinaryWriter]::new($fs)
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)   # ICONDIR
$offset = 6 + (16 * $sizes.Count)
for ($i = 0; $i -lt $sizes.Count; $i++) {                                  # ICONDIRENTRY
    $dim = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }
    $w.Write([byte]$dim); $w.Write([byte]$dim); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([uint32]$images[$i].Length); $w.Write([uint32]$offset)
    $offset += $images[$i].Length
}
foreach ($img in $images) { $w.Write($img) }
$w.Dispose()
Write-Host "Wrote $out ($((Get-Item $out).Length) bytes)"
