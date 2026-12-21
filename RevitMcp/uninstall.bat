<# : batch launcher
@echo off
setlocal
rem Removes the Revit MCP add-in from %AppData%\Autodesk\Revit\Addins\2026.
rem Optional: uninstall.bat /all   also deletes %AppData%\RevitMcp (settings + log).
set "RMCP_ALL=%~1"
powershell -NoProfile -ExecutionPolicy Bypass -Command "iex ((Get-Content -LiteralPath '%~f0') -join [Environment]::NewLine)"
set "RC=%ERRORLEVEL%"
pause
exit /b %RC%
#>
Write-Host "=== Revit MCP - Uninstall ===" -ForegroundColor Cyan
if (Get-Process -Name Revit -ErrorAction SilentlyContinue) {
  Write-Host "Revit is running. Close Revit, then run this script again." -ForegroundColor Red; exit 1
}
$addins = Join-Path $env:APPDATA 'Autodesk\Revit\Addins\2026'
$manifest = Join-Path $addins 'RevitMcp.addin'
$folder = Join-Path $addins 'RevitMcp'
if (Test-Path $manifest) { Remove-Item $manifest -Force; Write-Host "Removed $manifest" } else { Write-Host "Not found: $manifest" }
if (Test-Path $folder) { Remove-Item $folder -Recurse -Force; Write-Host "Removed $folder" } else { Write-Host "Not found: $folder" }
if ($env:RMCP_ALL -eq '/all') {
  $data = Join-Path $env:APPDATA 'RevitMcp'
  if (Test-Path $data) { Remove-Item $data -Recurse -Force; Write-Host "Removed $data (settings and log)" }
} else {
  Write-Host "Settings and log kept in %AppData%\RevitMcp (run 'uninstall.bat /all' to remove them)."
}
Write-Host "Done." -ForegroundColor Green
exit 0
