# Removes Glance: stops it, deletes the Startup/Start-menu shortcuts and %LOCALAPPDATA%\Glance.
$dst = Join-Path $env:LOCALAPPDATA "Glance"
Get-CimInstance Win32_Process -Filter "Name = 'pythonw.exe' OR Name = 'python.exe'" |
    Where-Object { $_.CommandLine -like "*\Glance\app\glance.py*" } |
    ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
Start-Sleep -Milliseconds 500
Remove-Item (Join-Path ([Environment]::GetFolderPath("Startup")) "Glance.lnk") -ErrorAction SilentlyContinue
Remove-Item (Join-Path ([Environment]::GetFolderPath("Programs")) "Glance.lnk") -ErrorAction SilentlyContinue
if (Test-Path $dst) { Remove-Item $dst -Recurse -Force }
Write-Host "Glance removed."
