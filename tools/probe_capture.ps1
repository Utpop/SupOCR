Add-Type -AssemblyName System.Drawing
Add-Type @"
using System;
using System.Runtime.InteropServices;
public class Cap4 {
  [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr ctx);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint f);
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L,T,R,B; }
}
"@
[void][Cap4]::SetProcessDpiAwarenessContext([IntPtr]-4)
# Capture only: attaches to whatever instance is already running, so the data root under
# test is the one that was launched, not one this script invents.
$proc = Get-Process SupOCR.App -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
if (-not $proc) { "NO-PROCESS"; exit 1 }
$h = [IntPtr]$proc.MainWindowHandle
$r = New-Object Cap4+RECT
[void][Cap4]::GetWindowRect($h, [ref]$r)
$w = $r.R - $r.L; $hh = $r.B - $r.T
$bmp = New-Object System.Drawing.Bitmap $w, $hh
$g = [System.Drawing.Graphics]::FromImage($bmp); $d = $g.GetHdc()
[void][Cap4]::PrintWindow($h, $d, 2)
$g.ReleaseHdc($d); $g.Dispose()
$bmp.Save("tools/probe_live.png")
"captured " + $w + "x" + $hh