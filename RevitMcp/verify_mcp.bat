<# : batch launcher
@echo off
setlocal
rem Usage: verify_mcp.bat [port]     (default 8765)
rem Revit must be running with a TEST model open and the MCP Server button ON.
set "RMCP_PORT=%~1"
powershell -NoProfile -ExecutionPolicy Bypass -Command "iex ((Get-Content -LiteralPath '%~f0') -join [Environment]::NewLine)"
set "RC=%ERRORLEVEL%"
pause
exit /b %RC%
#>
$port = if ($env:RMCP_PORT) { $env:RMCP_PORT } else { '8765' }
$base = "http://localhost:$port"
$url  = "$base/mcp"
$script:pass = 0; $script:fail = 0

function Mcp($method, $params = @{}) {
  $body = @{ jsonrpc = '2.0'; id = 1; method = $method; params = $params } | ConvertTo-Json -Depth 20
  Invoke-RestMethod -Uri $url -Method Post -ContentType 'application/json; charset=utf-8' -Body $body -TimeoutSec 150
}
function Call($name, $arguments = @{}) {
  $r = Mcp 'tools/call' @{ name = $name; arguments = $arguments }
  [pscustomobject]@{ IsError = [bool]$r.result.isError; Text = (($r.result.content | ForEach-Object { $_.text }) -join "`n") }
}
function Check($title, [scriptblock]$test) {
  try {
    $ok, $info = & $test
    if ($ok) { $script:pass++; Write-Host "[PASS] $title  $info" -ForegroundColor Green }
    else     { $script:fail++; Write-Host "[FAIL] $title  $info" -ForegroundColor Red }
  } catch { $script:fail++; Write-Host "[FAIL] $title  $($_.Exception.Message)" -ForegroundColor Red }
}

Write-Host "=== Revit MCP v1.1 - Verification ($url) ===" -ForegroundColor Cyan
Write-Host "Use a TEST model. This script creates levels MCP_TEST / BATCH_A (undo with Ctrl+Z)." -ForegroundColor Yellow

Check 'Health check' { $h = Invoke-RestMethod "$base/health" -TimeoutSec 10; ($h.status -eq 'ok'), "version=$($h.version)" }
Check 'Initialize' { $r = Mcp 'initialize' @{ protocolVersion = '2025-06-18'; capabilities = @{}; clientInfo = @{ name = 'verify'; version = '1' } }
                     ($r.result.serverInfo.name -eq 'revit-mcp'), "protocol=$($r.result.protocolVersion)" }
Check 'tools/list (75, or 76 with C# scripting)' { $n = (Mcp 'tools/list').result.tools.Count; ($n -eq 75 -or $n -eq 76), "count=$n" }
Check 'revit_app_info' { $r = Call 'revit_app_info'; (-not $r.IsError), (($r.Text | ConvertFrom-Json).versionName) }
Check 'elements_query (walls)' { $r = Call 'elements_query' @{ categories = @('OST_Walls'); countOnly = $true }; (-not $r.IsError), ("walls=" + ($r.Text | ConvertFrom-Json).total) }
Check 'api_get $doc.Title' { $r = Call 'api_get' @{ target = '$doc'; path = 'Title' }; (-not $r.IsError), (($r.Text | ConvertFrom-Json).value) }

$rid = 'verify-' + [guid]::NewGuid().ToString('N').Substring(0, 8)
Check 'Write: level_create' { $r = Call 'level_create' @{ elevationMm = 99000; name = "MCP_TEST_$rid"; requestId = $rid }; (-not $r.IsError), $r.Text }
function CountLevels($nameContains) {
  # Uses the Levels category (no className resolution). Returns @(count, diagnosticText).
  $q = Call 'elements_query' @{ categories = @('OST_Levels'); nameContains = $nameContains; countOnly = $true }
  $total = $null
  if (-not $q.IsError) { try { $total = ($q.Text | ConvertFrom-Json).total } catch { } }
  if ($null -eq $total) {
    $t = $q.Text; if ($t.Length -gt 300) { $t = $t.Substring(0, 300) + '...' }
    return @($null, "query error: $t")
  }
  return @([int]$total, '')
}
function Short($t) { if ($null -eq $t) { return '' }; $t = $t -replace '\s+', ' '; if ($t.Length -gt 300) { $t.Substring(0, 300) + '...' } else { $t } }

Check 'requestId not executed twice' {
  $r = Call 'level_create' @{ elevationMm = 99000; name = "MCP_TEST_$rid"; requestId = $rid }
  $count, $diag = CountLevels "MCP_TEST_$rid"
  $reused = $r.Text -match 'earlier call'
  $ok = $reused -and ($count -eq 1)
  $info = "levels=$count reusedFlag=$reused"
  if ($diag) { $info += " | $diag" }
  if (-not $ok) { $info += " | 2nd call: " + (Short $r.Text) }
  $ok, $info }

Check 'Batch rollback' {
  $r = Call 'tools_batch' @{ steps = @(
    @{ tool = 'level_create';    arguments = @{ elevationMm = 98000; name = "BATCH_A_$rid" } },
    @{ tool = 'elements_delete'; arguments = @{ ids = @(999999999) } }) }
  $count, $diag = CountLevels "BATCH_A_$rid"
  $notCommitted = $r.Text -match '"committed"\s*:\s*false'
  $ok = $notCommitted -and ($count -eq 0)
  $info = "BATCH_A levels=$count committed=false:$notCommitted"
  if ($diag) { $info += " | $diag" }
  if (-not $ok) { $info += " | batch: " + (Short $r.Text) }
  $ok, $info }

Check 'Sandbox blocks System.IO' { $r = Call 'api_construct' @{ typeName = 'System.IO.FileInfo'; args = @('C:\temp\x.txt') }
                                   ($r.IsError -and $r.Text -match 'blocked'), '' }

Check 'Foreign Origin -> 403' {
  $code = & curl.exe -s -o NUL -w '%{http_code}' -X POST $url -H 'Origin: http://evil.example' -H 'Content-Type: application/json' -d '{}'
  ($code -eq '403'), "http=$code" }

Write-Host ""
Write-Host "Passed: $script:pass   Failed: $script:fail" -ForegroundColor ($(if ($script:fail -eq 0) { 'Green' } else { 'Red' }))
Write-Host "Manual checks: ON/OFF button toggles; MCP Tools window shows RUNNING and 75 tools; with OFF the health check fails."
Write-Host "Undo the test levels in Revit with Ctrl+Z (MCP_TEST_$rid)."
if ($script:fail -gt 0) { Write-Host "Send the FAIL lines and %AppData%\RevitMcp\revit-mcp.log for fixing." -ForegroundColor Yellow; exit 1 }
exit 0
