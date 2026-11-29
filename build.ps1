# Builds Glance (native .NET build) and the MSI.
#   powershell -ExecutionPolicy Bypass -File build.ps1            -> publish\  and  dist\Glance-<version>.msi
# Requires the .NET 10 SDK (dotnet on PATH, or the user-profile install used below).
$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
$cmd = Get-Command dotnet -ErrorAction SilentlyContinue
$dotnet = if ($cmd) { $cmd.Source } else { $null }
$userSdk = Join-Path $env:LOCALAPPDATA "Microsoft\dotnet-sdk\dotnet.exe"
if (Test-Path $userSdk) { $dotnet = $userSdk }
if (-not $dotnet) { throw ".NET SDK not found. Install from https://dotnet.microsoft.com/download (10.0 or later)." }

$publish = Join-Path $root "publish"
$dist = Join-Path $root "dist"
Write-Host "== publish" -ForegroundColor Cyan
& $dotnet publish (Join-Path $root "src\Glance\Glance.csproj") -c Release -r win-x64 --self-contained false -o $publish --nologo -v q -p:NoWarn=MSB3277
if ($LASTEXITCODE) { throw "publish failed" }
Remove-Item (Join-Path $publish "*.xml") -ErrorAction SilentlyContinue

Write-Host "== msi" -ForegroundColor Cyan
New-Item -ItemType Directory -Force -Path $dist | Out-Null
& $dotnet build (Join-Path $root "installer\Glance.wixproj") -c Release --nologo -v q "-p:PublishDir=$publish" "-p:OutputPath=$dist\"
if ($LASTEXITCODE) { throw "msi build failed" }
$msi = Get-ChildItem $dist -Filter *.msi | Sort-Object LastWriteTime -Descending | Select-Object -First 1
$ver = (Get-Item (Join-Path $publish "Glance.dll")).VersionInfo.ProductVersion
$final = Join-Path $dist "Glance-$ver.msi"
# Copy, not move: the WiX output is hard-linked to obj, so a moved file would be overwritten by the next build.
if ($msi.FullName -ne $final) { Copy-Item $msi.FullName $final -Force; Remove-Item $msi.FullName }
Write-Host ("Built {0} ({1:n1} MB)" -f $final, ((Get-Item $final).Length / 1MB)) -ForegroundColor Green
