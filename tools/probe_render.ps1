Add-Type -AssemblyName System.Drawing
Add-Type @"
using System;
using System.Runtime.InteropServices;
public class Cap {
  [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr ctx);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint f);
  [DllImport("user32.dll")] public static extern IntPtr GetWindowDC(IntPtr h);
  [DllImport("user32.dll")] public static extern int ReleaseDC(IntPtr h, IntPtr dc);
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("gdi32.dll")] public static extern bool BitBlt(IntPtr d, int x, int y, int w, int h, IntPtr s, int sx, int sy, int rop);
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L,T,R,B; }
}
"@
# PowerShell is DPI-unaware by default: GetWindowRect then reports the window at 1/1.25
# of its real size and every capture is a downscaled, cropped picture. -4 is per-monitor v2.
[void][Cap]::SetProcessDpiAwarenessContext([IntPtr]-4)
function Sample($bmp, $w, $hh) {
  $set = @{}
  for ($x=0; $x -lt $w; $x += 13) { for ($y=0; $y -lt $hh; $y += 13) { $set[$bmp.GetPixel($x,$y).ToArgb()] = 1 } }
  return $set.Count
}
$exe = "src/SupOCR.App/bin/Debug/net10.0-windows10.0.26100.0/win-x64/SupOCR.App.exe"
$env:SUPOCR_DATA = "data"
$p = Start-Process $exe -PassThru
Start-Sleep -Seconds 10
$p.Refresh()
$h = $p.MainWindowHandle
"handle=" + $h
if ($h -eq 0) { "no main window"; Stop-Process -Id $p.Id -Force; exit 1 }
[void][Cap]::SetForegroundWindow($h)
Start-Sleep -Seconds 2
$r = New-Object Cap+RECT
[void][Cap]::GetWindowRect($h, [ref]$r)
$w = $r.R - $r.L; $hh = $r.B - $r.T
"rect=" + $r.L + "," + $r.T + " size=" + $w + "x" + $hh
$b1 = New-Object System.Drawing.Bitmap $w, $hh
$g1 = [System.Drawing.Graphics]::FromImage($b1); $d1 = $g1.GetHdc()
[void][Cap]::PrintWindow($h, $d1, 2)
$g1.ReleaseHdc($d1); $g1.Dispose()
"printwindow distinct: " + (Sample $b1 $w $hh)
$b1.Save("tools/probe_pw.png")
$b2 = New-Object System.Drawing.Bitmap $w, $hh
$g2 = [System.Drawing.Graphics]::FromImage($b2); $d2 = $g2.GetHdc()
$src = [Cap]::GetWindowDC($h)
$ok = [Cap]::BitBlt($d2, 0, 0, $w, $hh, $src, 0, 0, 0x00CC0020)
[void][Cap]::ReleaseDC($h, $src)
$g2.ReleaseHdc($d2); $g2.Dispose()
"screen blt ok=" + $ok + " distinct: " + (Sample $b2 $w $hh)
$b2.Save("tools/probe_screen.png")
Stop-Process -Id $p.Id -Force