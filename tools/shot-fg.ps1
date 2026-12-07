param([string]$ExePath, [string]$OutPath)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
Add-Type @"
using System;
using System.Runtime.InteropServices;
public class Cap3 {
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr h);
  [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int c);
  [DllImport("user32.dll")] public static extern IntPtr SetActiveWindow(IntPtr h);
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
}
"@
$p = Start-Process -FilePath $ExePath -PassThru
Start-Sleep -Seconds 9
$p.Refresh()
$h = $p.MainWindowHandle
if ($h -eq [IntPtr]::Zero) { Write-Output 'NO_WINDOW'; exit 1 }
[Cap3]::ShowWindow($h, 9) | Out-Null
[Cap3]::BringWindowToTop($h) | Out-Null
[Cap3]::SetForegroundWindow($h) | Out-Null
[Cap3]::SetActiveWindow($h) | Out-Null
Start-Sleep -Milliseconds 1500
$r = New-Object Cap3+RECT
[Cap3]::GetWindowRect($h, [ref]$r) | Out-Null
$wd = $r.Right - $r.Left
$ht = $r.Bottom - $r.Top
Write-Output ('rect=' + $r.Left + ',' + $r.Top + ' ' + $wd + 'x' + $ht)
$bmp = New-Object System.Drawing.Bitmap $wd, $ht
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.CopyFromScreen($r.Left, $r.Top, 0, 0, (New-Object System.Drawing.Size $wd, $ht))
$g.Dispose()
$bmp.Save($OutPath, [System.Drawing.Imaging.ImageFormat]::Png)
$bmp.Dispose()
Write-Output ('saved=' + $OutPath)