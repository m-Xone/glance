# Glance installer: copies the app to %LOCALAPPDATA%\Glance, creates a private Python venv,
# installs dependencies, registers a Startup shortcut and launches Glance.
# Usage:  powershell -ExecutionPolicy Bypass -File install.ps1
$ErrorActionPreference = "Stop"
$src  = $PSScriptRoot
$dst  = Join-Path $env:LOCALAPPDATA "Glance"
$app  = Join-Path $dst "app"
$venv = Join-Path $dst "venv"
$py   = Join-Path $venv "Scripts\python.exe"
$pyw  = Join-Path $venv "Scripts\pythonw.exe"

Write-Host "Installing Glance to $dst"

# 1. Stop a running instance
Get-CimInstance Win32_Process -Filter "Name = 'pythonw.exe' OR Name = 'python.exe'" |
    Where-Object { $_.CommandLine -like "*\Glance\app\glance.py*" } |
    ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
Start-Sleep -Milliseconds 300

# 2. Copy sources
New-Item -ItemType Directory -Force -Path $app | Out-Null
foreach ($f in @("glance.py", "viewers.py", "convert.py", "explorer.py", "keyhook.py", "requirements.txt", "README.md")) {
    Copy-Item (Join-Path $src $f) $app -Force
}

# 3. Python venv + deps
if (-not (Test-Path $py)) {
    $sysPy = (Get-Command python -ErrorAction SilentlyContinue).Source
    if (-not $sysPy) { throw "Python 3.10+ is required (https://www.python.org/downloads/). 'python' was not found on PATH." }
    Write-Host "Creating virtual environment with $sysPy"
    & $sysPy -m venv $venv
}
Write-Host "Installing dependencies (first run downloads ~300 MB for Qt)..."
& $py -m pip install --quiet --upgrade pip
& $py -m pip install --quiet -r (Join-Path $app "requirements.txt")

# 4. Startup shortcut
$startup = [Environment]::GetFolderPath("Startup")
$lnk = Join-Path $startup "Glance.lnk"
$ws = New-Object -ComObject WScript.Shell
$sc = $ws.CreateShortcut($lnk)
$sc.TargetPath = $pyw
$sc.Arguments = "`"$app\glance.py`""
$sc.WorkingDirectory = $app
$sc.Description = "Glance - press Space in Explorer to preview files"
$sc.Save()

# 5. Start-menu shortcut (so it can be launched by hand too)
$programs = [Environment]::GetFolderPath("Programs")
$sc2 = $ws.CreateShortcut((Join-Path $programs "Glance.lnk"))
$sc2.TargetPath = $pyw
$sc2.Arguments = "`"$app\glance.py`""
$sc2.WorkingDirectory = $app
$sc2.Save()

# 6. Launch now
Start-Process -FilePath $pyw -ArgumentList "`"$app\glance.py`"" -WorkingDirectory $app
Write-Host ""
Write-Host "Glance is running (look for the blue eye icon in the tray) and will start with Windows."
Write-Host "Select a file in Explorer or on the desktop and press Space."
