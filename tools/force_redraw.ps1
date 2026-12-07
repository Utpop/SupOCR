Add-Type @"
using System;
using System.Runtime.InteropServices;
public class W4 {
  [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
  [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int c);
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll")] public static extern bool InvalidateRect(IntPtr h, IntPtr r, bool erase);
  [DllImport("user32.dll")] public static extern bool UpdateWindow(IntPtr h);
  [DllImport("user32.dll")] public static extern bool RedrawWindow(IntPtr h, IntPtr r, IntPtr region, uint flags);
}
"@
$p = Get-Process SupOCR.App -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
if (-not $p) { Write-Output "NO-WINDOW"; exit 1 }
$h = $p.MainWindowHandle
Write-Output ("responding=" + $p.Responding)
[W4]::ShowWindow($h, 9) | Out-Null
[W4]::SetForegroundWindow($h) | Out-Null
# Shrink then restore: a real size change forces WinUI to re-measure and repaint.
[W4]::SetWindowPos($h, [IntPtr]::Zero, 100, 100, 1400, 860, 0x0004) | Out-Null
Start-Sleep -Milliseconds 1200
[W4]::SetWindowPos($h, [IntPtr]::Zero, 100, 100, 1750, 1025, 0x0004) | Out-Null
Start-Sleep -Milliseconds 1500
[W4]::RedrawWindow($h, [IntPtr]::Zero, [IntPtr]::Zero, 0x0400 -bor 0x0100 -bor 0x0001) | Out-Null
Start-Sleep -Milliseconds 800
Write-Output "resized"