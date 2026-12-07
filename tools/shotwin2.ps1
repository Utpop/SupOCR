Add-Type -AssemblyName System.Drawing
Add-Type @"
using System;
using System.Runtime.InteropServices;
public class W2 {
  [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr c);
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int c);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
}
"@
[W2]::SetProcessDpiAwarenessContext([IntPtr]-4) | Out-Null
$procs = Get-Process SupOCR.App -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowHandle -ne 0 }
Write-Output ("windows: " + $procs.Count)
foreach ($p in $procs) { Write-Output (" pid=" + $p.Id + " started=" + $p.StartTime + " title=" + $p.MainWindowTitle) }
$p = $procs | Sort-Object StartTime -Descending | Select-Object -First 1
if (-not $p) { Write-Output "NO-WINDOW"; exit 1 }
$h = $p.MainWindowHandle
[W2]::ShowWindow($h, 9) | Out-Null
[W2]::SetForegroundWindow($h) | Out-Null
Start-Sleep -Milliseconds 1500
$r = New-Object W2+RECT
[W2]::GetWindowRect($h, [ref]$r) | Out-Null
$w = $r.R - $r.L; $hh = $r.B - $r.T
$bmp = New-Object System.Drawing.Bitmap $w, $hh
$g = [System.Drawing.Graphics]::FromImage($bmp)
$hdc = $g.GetHdc()
$ok = [W2]::PrintWindow($h, $hdc, 2)
$g.ReleaseHdc($hdc)
$bmp.Save("C:\Users\LocalAcc\Documents\SUPTOSRT\tools\window2.png", [System.Drawing.Imaging.ImageFormat]::Png)
Write-Output ("captured pid=" + $p.Id + " " + $w + "x" + $hh + " ok=" + $ok)