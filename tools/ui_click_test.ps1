<#
    Drives one real click through the running app.

    A screenshot proves the window renders; it does not prove a button is wired. This finds
    the button through UI Automation, invokes it, and then reads task.json to see the
    decision the click produced. Matching is by prefix because the label carries a shortcut
    in parentheses, and comparing the exact string silently misses it.
#>
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes

$repo = "C:\Users\LocalAcc\Documents\SUPTOSRT"
$taskFile = Join-Path $repo ".e2e-agent\tasks\agent-flower\task.json"
$labelPrefix = $args[0]
if (-not $labelPrefix) { $labelPrefix = "确认原文" }

function Get-ManualCount {
    $doc = Get-Content $taskFile -Raw | ConvertFrom-Json
    return @($doc.Manual.PSObject.Properties).Count
}

$proc = Get-Process SupOCR.App -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
if (-not $proc) { Write-Output "NO-PROCESS"; exit 1 }

$win = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$proc.MainWindowHandle)
$before = Get-ManualCount
Write-Output "manual before: $before"

$all = $win.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
$target = $null
foreach ($e in $all) {
    try {
        if ($e.Current.ControlType.ProgrammaticName -notlike "*Button*") { continue }
        if ($e.Current.Name.StartsWith($labelPrefix)) { $target = $e; break }
    } catch {}
}

if (-not $target) { Write-Output "NO-BUTTON"; exit 1 }
Write-Output ("clicking: [" + $target.Current.Name + "] enabled=" + $target.Current.IsEnabled)

$pattern = $target.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
$pattern.Invoke()
Start-Sleep -Milliseconds 1500

$after = Get-ManualCount
Write-Output "manual after: $after"

if ($after -gt $before) {
    Write-Output "RESULT: click recorded a decision"
    $doc = Get-Content $taskFile -Raw | ConvertFrom-Json
    $first = @($doc.Manual.PSObject.Properties)[0]
    Write-Output ("first decision text: " + $first.Value.FinalText)
} else {
    Write-Output "RESULT: no change"
}
