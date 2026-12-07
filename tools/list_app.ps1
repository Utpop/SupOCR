$procs = Get-Process SupOCR.App -ErrorAction SilentlyContinue
Write-Output ("count=" + @($procs).Count)
foreach ($p in $procs) {
  Write-Output ("  pid=" + $p.Id + " start=" + $p.StartTime.ToString("HH:mm:ss") + " hwnd=" + $p.MainWindowHandle + " title=[" + $p.MainWindowTitle + "] responding=" + $p.Responding)
}