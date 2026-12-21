# Revit 2026 MCP Server v0.5.0 (source)

Python MCP stdio server -> token-protected `http://localhost:18765` -> Revit 2026 add-in (.NET 8) -> ExternalEvent -> Revit API.

**Verification status:** 30 automated Python tests pass (schemas, validation, JSON-RPC over real stdio, HTTP bridge contract, Python<->C# consistency, ribbon wiring, icons, C# delimiter lint). **The C# add-in has not been compiled or run inside Revit** in the build environment (no .NET SDK / Revit API DLLs). Compile and test on a disposable model first.

## Install (Windows)
1. Revit 2026, .NET 8 SDK, Python 3.10+. Close Revit.
2. `powershell -ExecutionPolicy Bypass -File scripts\install.ps1`
3. Start Revit 2026 (choose **Always Load** if asked). The token is created at `%LOCALAPPDATA%\RevitMcp\token.txt`; log at `%LOCALAPPDATA%\RevitMcp\bridge.log`.
4. MCP client config:
```json
{"mcpServers":{"revit2026":{"command":"python","args":["C:\\path\\to\\Revit2026MCP_v5\\McpServer\\server.py"]}}}
```

## Ribbon: Add-Ins tab -> "Revit MCP" panel
| Button | Function |
|---|---|
| **MCP Server ON / OFF** | Starts or stops the local MCP server. The label and icon (green / grey) show the current state; the tooltip shows the URL or the last error. Stopping answers any queued requests with "not executed". |
| **Toolset List** | Opens a window listing all 24 tools by group with read/write access and description. Filter by text or access type, copy tool names (button or Ctrl+C), and see live server status, request count and errors. |

Both buttons work with no model open. The server starts automatically with Revit; set `REVIT_MCP_AUTOSTART=0` to start it only from the ribbon. `REVIT_MCP_PORT` changes the port (set on both sides).

## 24 tools
| Group | Tools |
|---|---|
| Connection | `ping`, `document_info` |
| API | `api_catalog` (paged), `api_methods`, `api_invoke` (allowlisted, read-only) |
| Elements | `list_elements`, `get_element`, `geometry_info`, `set_parameter`, `delete_elements`, `create_level`, `move_element`, `create_wall` |
| MEP | `list_mep`, `mep_connectors`, `create_pipe`, `create_duct`, `place_equipment`, `connect_connectors`, `create_fitting`, `route_mep` |
| Checking | `model_check`, `aahk_check` |
| Transactions | `batch` |

The ribbon window reads `RevitAddin/ToolCatalog.cs`, generated from `McpServer/server.py`. After changing tools run `python scripts/gen_tool_catalog.py` (a test fails if it is out of date).

## Write safety (12 write tools)
- `confirm:true` is required to commit; `dry_run:true` previews and rolls back.
- Revit warnings are returned in `warnings` instead of opening a dialog; errors roll back.
- Pinned elements cannot be moved/deleted; elements owned by another user are refused.
- Lengths are Revit internal feet; `set_parameter` also accepts `value_string` in display units.

## Batch with step references
```json
{"name":"batch","arguments":{"dry_run":true,"steps":[
  {"op":"create_level","elevation_feet":13.12,"name":"L01"},
  {"op":"create_wall","level_id":"$0","start_feet":{"x":0,"y":0,"z":0},"end_feet":{"x":20,"y":0,"z":0}}]}}
```

## Known limits
AAHK checks are a partial subset (MANUAL_REVIEW is not PASS); `route_mep` is a single straight segment without obstacle avoidance; `api_invoke` only runs allowlisted read-only methods; one Revit session per port.
