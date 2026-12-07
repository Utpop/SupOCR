Add-Type -AssemblyName System.Drawing
Add-Type @"
using System;
using System.Runtime.InteropServices;
using System.Text;
public class W5 {
  [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr a, int x, int y, int cx, int cy, uint f);
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int c);
  [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr h, int i);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
}
"@
$p = Get-Process SupOCR.App | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
$h = $p.MainWindowHandle
Write-Output ("iconic=" + [W5]::IsIconic($h) + " visible=" + [W5]::IsWindowVisible($h) + " style=" + [W5]::GetWindowLong($h, -16))

[W5]::ShowWindow($h, 1) | Out-Null          # SW_SHOWNORMAL
[W5]::SetForegroundWindow($h) | Out-Null
Start-Sleep -Milliseconds 600

# A real size change (not a move-only SetWindowPos) is what forces WinUI to recomposite.
[W5]::SetWindowPos($h, [IntPtr]::Zero, 60, 60, 1500, 900, 0x0014) | Out-Null
Start-Sleep -Milliseconds 1200
[W5]::SetWindowPos($h, [IntPtr]::Zero, 60, 60, 1620, 980, 0x0014) | Out-Null
Start-Sleep -Milliseconds 1500

$r = New-Object W5+RECT
[W5]::GetWindowRect($h, [ref]$r) | Out-Null
$w = $r.R - $r.L; $hh = $r.B - $r.T
Add-Type -AssemblyName System.Drawing
$bmp = New-Object System.Drawing.Bitmap $w, $hh
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.CopyFromScreen($r.L, $r.T, 0, 0, (New-Object System.Drawing.Size $w, $hh))
$bmp.Save("C:\Users\LocalAcc\Documents\SUPTOSRT\tools\window4.png", [System.Drawing.Imaging.ImageFormat]::Png)

$nonWhite = 0; $total = 0
for ($y = 60; $y -lt $hh; $y += 15) { for ($x = 0; $x -lt $w; $x += 15) {
  $c = $bmp.GetPixel($x, $y); $total++
  if ($c.R -lt 240 -or $c.G -lt 240 -or $c.B -lt 240) { $nonWhite++ } } }
$bmp.Dispose()
Write-Output ("captured " + $w + "x" + $hh + " nonWhite=$nonWhite/$total")