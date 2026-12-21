# Builds the add-in and registers it for Revit 2026 (current user). Close Revit first.
param([string]$RevitDir = "D:\Users\LI_Y1\Program Files\Autodesk\Revit 2026")
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
if (Get-Process Revit -ErrorAction SilentlyContinue) { throw "Close Revit before building (the add-in DLL is locked while Revit runs)." }
dotnet build "$root\RevitAddin\RevitMcp.csproj" -c Release -p:RevitInstallDir="$RevitDir"
$dll = Resolve-Path "$root\RevitAddin\bin\Release\net8.0-windows\RevitMcp.dll"
$addinDir = "$env:APPDATA\Autodesk\Revit\Addins\2026"
New-Item -ItemType Directory -Force -Path $addinDir | Out-Null
$escaped = [System.Security.SecurityElement]::Escape($dll.Path)
(Get-Content "$root\RevitAddin\RevitMcp.addin.template" -Raw).Replace("__DLL_PATH__", $escaped) |
    Set-Content -Encoding UTF8 "$addinDir\RevitMcp.addin"
Write-Host "Installed manifest: $addinDir\RevitMcp.addin"
Write-Host "Start Revit 2026 -> Add-Ins tab -> 'Revit MCP' panel (MCP Server / Toolset List)."
Write-Host "MCP client: python `"$root\McpServer\server.py`""
