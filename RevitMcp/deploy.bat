<# : batch launcher
@echo off
setlocal
rem Usage: deploy.bat [Release|Debug]
rem Copies YOUR manually compiled add-in to %AppData%\Autodesk\Revit\Addins\2026. Does not compile.
set "RMCP_CONFIG=%~1"
cd /d "%~dp0"
powershell -NoProfile -ExecutionPolicy Bypass -Command "iex ((Get-Content -LiteralPath '%~f0') -join [Environment]::NewLine)"
set "RC=%ERRORLEVEL%"
pause
exit /b %RC%
#>
$ErrorActionPreference = 'Stop'
Write-Host "=== Revit MCP v1.1 - Deploy (no build) ===" -ForegroundColor Cyan

if (-not (Test-Path '.\RevitMcp.sln')) { Write-Host "RevitMcp.sln not found. Put this .bat in the RevitMcp project root." -ForegroundColor Red; exit 1 }
if (Get-Process -Name Revit -ErrorAction SilentlyContinue) { Write-Host "Revit is running. Close Revit, then run this script again." -ForegroundColor Red; exit 1 }

$cfg = $env:RMCP_CONFIG
if ([string]::IsNullOrWhiteSpace($cfg)) { $cfg = 'Release' }
$out = Join-Path (Get-Location) "src\RevitMcp\bin\$cfg"
$dll = Join-Path $out 'RevitMcp.dll'
if (-not (Test-Path $dll)) {
  Write-Host "Compiled add-in not found: $dll" -ForegroundColor Red
  Write-Host "Compile first (see GETTING_STARTED.md, section 2), e.g.:" -ForegroundColor Yellow
  Write-Host "  dotnet build RevitMcp.sln -c $cfg" -ForegroundColor Yellow
  exit 1
}
$manifest = '.\src\RevitMcp\RevitMcp.addin'
if (-not (Test-Path $manifest)) { Write-Host "Manifest not found: $manifest" -ForegroundColor Red; exit 1 }

$age = (Get-Date) - (Get-Item $dll).LastWriteTime
Write-Host ("Using build : {0}  (compiled {1:N0} min ago)" -f $dll, $age.TotalMinutes)

$addins = Join-Path $env:APPDATA 'Autodesk\Revit\Addins\2026'
$target = Join-Path $addins 'RevitMcp'
New-Item -ItemType Directory -Force -Path $target | Out-Null

Copy-Item $manifest -Destination $addins -Force
Get-ChildItem -Path $out -Recurse -File | Where-Object { $_.Extension -ne '.addin' } | ForEach-Object {
  $rel  = $_.FullName.Substring($out.Length).TrimStart('\')
  $dest = Join-Path $target $rel
  New-Item -ItemType Directory -Force -Path (Split-Path $dest) | Out-Null
  Copy-Item $_.FullName -Destination $dest -Force
}
Get-ChildItem -Path $addins -Recurse -File -Filter 'RevitMcp*' | Unblock-File

$ok1 = Test-Path (Join-Path $addins 'RevitMcp.addin')
$ok2 = Test-Path (Join-Path $target 'RevitMcp.dll')
Write-Host "RevitMcp.addin deployed : $ok1"
Write-Host "RevitMcp.dll deployed   : $ok2"
if ($ok1 -and $ok2) { Write-Host "OK - start Revit 2026 and choose 'Always Load'." -ForegroundColor Green; exit 0 }
Write-Host "Deployment incomplete." -ForegroundColor Red; exit 1
