Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$proc = Get-Process SupOCR.App -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
if (-not $proc) { Write-Output "NO-PROCESS"; exit 1 }
$win = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$proc.MainWindowHandle)

$all = $win.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
Write-Output ("descendants: " + $all.Count)
$shown = 0
foreach ($e in $all) {
    try {
        $ct = $e.Current.ControlType.ProgrammaticName
        if ($ct -like "*Button*") {
            Write-Output ("  " + $ct + " name=[" + $e.Current.Name + "] enabled=" + $e.Current.IsEnabled)
            $shown++
            if ($shown -ge 20) { break }
        }
    } catch {}
}
Write-Output ("buttons listed: " + $shown)