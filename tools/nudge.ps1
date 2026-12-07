Add-Type -AssemblyName System.Drawing
Add-Type @"
using System;
using System.Runtime.InteropServices;
public class W7 {
  [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr a, int x, int y, int cx, int cy, uint f);
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
}
"@
$p = Get-Process SupOCR.App | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
$h = $p.MainWindowHandle
[W7]::SetForegroundWindow($h) | Out-Null

# WinUI composites on a frame clock. A DPI or size change restarts that clock; a plain
# refresh does not. This nudges the size by one pixel twice to force a recomposite.
for ($i = 0; $i -lt 2; $i++) {
  [W7]::SetWindowPos($h, [IntPtr]::Zero, 0, 0, 1500 + $i, 900 + $i, 0x0016) | Out-Null
  Start-Sleep -Milliseconds 700
}
Start-Sleep -Milliseconds 1500

$r = New-Object W7+RECT
[W7]::GetWindowRect($h, [ref]$r) | Out-Null
$w = $r.R - $r.L; $hh = $r.B - $r.T
$bmp = New-Object System.Drawing.Bitmap $w, $hh
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.CopyFromScreen($r.L, $r.T, 0, 0, (New-Object System.Drawing.Size $w, $hh))
$bmp.Save("C:\Users\LocalAcc\Documents\SUPTOSRT\tools\window5.png", [System.Drawing.Imaging.ImageFormat]::Png)

$nonWhite = 0; $total = 0
for ($y = 60; $y -lt $hh; $y += 12) { for ($x = 0; $x -lt $w; $x += 12) {
  $c = $bmp.GetPixel($x, $y); $total++
  if ($c.R -lt 240 -or $c.G -lt 240 -or $c.B -lt 240) { $nonWhite++ } } }
$bmp.Dispose()
Write-Output ("after nudge " + $w + "x" + $hh + " nonWhite=$nonWhite/$total")