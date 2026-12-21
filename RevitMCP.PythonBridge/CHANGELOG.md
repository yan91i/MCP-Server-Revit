# Changelog

## 0.5.0 - 2026-12-21 - Ribbon buttons
### Added
- **Add-Ins tab -> "Revit MCP" panel** with two buttons (available even with no model open):
  - **MCP Server ON/OFF**: starts/stops the HTTP bridge at runtime. Label, green/grey icon and tooltip follow the state; start failures (e.g. port in use) are shown in a dialog and the tooltip.
  - **Toolset List**: modeless window (owned by Revit) listing all 24 tools by group with Read/Write access and descriptions; text and access filters; copy names (button / Ctrl+C); live status line (URL, uptime, request and error counts) refreshed every 2 s.
- `REVIT_MCP_AUTOSTART=0` to keep the server off until started from the ribbon.
- `scripts/gen_tool_catalog.py` generates `ToolCatalog.cs` from `server.py`, so the window always matches the MCP tool registry.
- 7 new tests (30 total): catalog in sync, button-to-command wiring, start/stop paths, icon resources, version match, no WinForms/WPF namespace clashes with Revit DB types, lint self-check.

### Changed
- Bridge refactored to `Start()` / `Stop()`; the ExternalEvent is created once at startup and reused across restarts.
- Stopping the server answers queued requests with `executed:false`.
- csproj enables WPF (ribbon icons) and WinForms (window) and removes their implicit usings to avoid `View`/`Point`/`Color` ambiguity with `Autodesk.Revit.DB`.
- `install.ps1` refuses to build while Revit is running (locked DLL).
- "Bridge not reachable" message now reminds to check the MCP Server button.

## 0.4.0 - 2026-12-21 - Review & optimisation of the V2+V3 merge
- Fixed: tool arguments could override the operation; missing schema validation; batch/single argument divergence; lost V2 features; Revit warning dialogs blocking requests; late execution after timeout; stalled queue; lost HTTP error details; `127.0.0.1` URL ACL issue; proxy interception; Windows console encoding; JSON-RPC error codes; several AAHK rule accuracy issues.
- Optimised: per-rule queries in `aahk_check`, quick category filter in `list_mep`, compiled regexes in `model_check`, paged `api_catalog`, per-tool timeouts, unified C# code base.
- Added: token file, audit log, connector ids, batch step references, MCP 2025-06-18 support, install script.
- Behaviour changes: list tools return `{total, skip, count, nextSkip, items}`; all writes need `confirm:true` unless `dry_run:true`.
