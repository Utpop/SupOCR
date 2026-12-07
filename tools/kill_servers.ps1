$procs = Get-CimInstance Win32_Process -Filter "Name='dotnet.exe'" |
    Where-Object { $_.CommandLine -like '*SupOCR.Mcp*' -or $_.CommandLine -like '*mock_deepseek*' }
foreach ($p in $procs) {
    Write-Output ("stopping " + $p.ProcessId)
    Stop-Process -Id $p.ProcessId -Force -ErrorAction SilentlyContinue
}
$py = Get-CimInstance Win32_Process -Filter "Name='python.exe'" |
    Where-Object { $_.CommandLine -like '*mock_deepseek*' }
foreach ($p in $py) {
    Write-Output ("stopping python " + $p.ProcessId)
    Stop-Process -Id $p.ProcessId -Force -ErrorAction SilentlyContinue
}
Write-Output "done"