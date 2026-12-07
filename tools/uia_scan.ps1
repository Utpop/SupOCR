Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$root = [System.Windows.Automation.AutomationElement]::RootElement
$all = $root.FindAll([System.Windows.Automation.TreeScope]::Children, [System.Windows.Automation.Condition]::TrueCondition)
Write-Output ("top-level windows: " + $all.Count)
foreach ($w in $all) {
    try {
        $pid = $w.Current.ProcessId
        $name = $w.Current.Name
        if ($name -like "*SupOCR*" -or $pid -eq 0) { Write-Output ("  pid=" + $pid + " name=" + $name) }
    } catch {}
}
$procs = Get-Process SupOCR.App -ErrorAction SilentlyContinue
Write-Output ("app processes: " + @($procs).Count)
foreach ($p in $procs) { Write-Output ("  id=" + $p.Id + " hwnd=" + $p.MainWindowHandle + " title=" + $p.MainWindowTitle) }