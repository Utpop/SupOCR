Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$p = Get-Process SupOCR.App -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
if (-not $p) { Write-Output "NO-PROCESS"; exit 1 }
$win = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$p.MainWindowHandle)
$wr = $win.Current.BoundingRectangle
Write-Output ("window rect: " + $wr)

$all = $win.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
$zero = 0
$shown = 0
foreach ($e in $all) {
    try {
        $r = $e.Current.BoundingRectangle
        $name = $e.Current.Name
        if ($r.Width -le 0 -or $r.Height -le 0) { $zero++; continue }
        if ($shown -lt 8) {
            Write-Output ("  " + $e.Current.ControlType.ProgrammaticName + " [" + $name + "] " + $r.X + "," + $r.Y + " " + $r.Width + "x" + $r.Height)
            $shown++
        }
    } catch {}
}
Write-Output ("elements with zero size: " + $zero + " of " + $all.Count)