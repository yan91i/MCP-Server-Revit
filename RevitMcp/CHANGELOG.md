# Changelog

## 1.1.1
### Fixes
- Fixed Revit error "JsonSerializerOptions instance must specify a TypeInfoResolver setting before being marked as
  read-only". Revit 2026 (or another loaded add-in) can disable reflection-based System.Text.Json defaults; all
  `JsonSerializerOptions` (tool results, MCP Tools window schema preview, settings.json) now set
  `TypeInfoResolver = new DefaultJsonTypeInfoResolver()`, and all `ToJsonString()` calls use these options.
- `verify_mcp.bat`: level counts use the Levels category, and failures print the server response for diagnosis.

## 1.1.0
### Build / deploy
- Building no longer deploys automatically; fixed output folder `src\RevitMcp\bin\<Configuration>\`.
  Opt-in auto deploy: `/p:DeployAfterBuild=true`.

### Ribbon / UI
- Panel on the standard **Add-Ins** tab with exactly two buttons:
  - **MCP Server ON/OFF** toggle (state shown by label, icon and tooltip; start errors shown in a dialog).
  - **MCP Tools** window: all tools with search, category filter, schema preview, copy endpoint / copy Markdown list,
    server status, startup errors and disabled modules.
- Buttons are available in the zero-document state.
- Icons drawn in code (no image files to deploy).

### Security
- No CORS headers; requests with a non-allow-listed `Origin` are rejected (403). New setting `AllowedOrigins`.
- `api_*` sandbox (`Core/ApiGuard.cs`): only Revit API types + basic value/collection types; blocks System.IO, Process,
  reflection, `GetType()`, delegates, macros, `LoadAddIn`.
- `csharp_execute` disabled by default; existing settings are migrated to turn it off.
- Bearer token compared in constant time; request body limited (`MaxRequestMB`).

### Reliability
- Startup: ribbon first, then each tool module registered in isolation; a server start failure never breaks startup.
- Port fallback (`PortSearchRange`) for multiple Revit sessions.
- `Idling` + `SetRaiseWithoutDelay` while work is queued.
- Timeouts: queued work is cancelled; running work is reported as "may still complete".
- `requestId` idempotency for Write/Manual tools (race-safe, 30-minute cache).
- `tools_batch`: tool whitelist, all steps validated before the TransactionGroup starts, group always closed.

### Reflection
- Overload resolution scores every candidate; ties raise an "ambiguous" error asking for `argTypes`.
- Non-integer numbers are no longer rounded into integer parameters.
- Elements are returned by id (no handle); handles use LRU eviction and are validated with `IsValidObject`.

### Tools
- `view_create_plan`: removed the unsupported `AreaPlan` option.
- `family_instance_place`: supports view-based families; clear error for face/work-plane/curve-based families.
- `detail_lines_create`: rejects 3D/sheet/schedule views with a clear message.
- `clash_detect`: point = centre of the bounding-box overlap; default limit 300.
- `schedule_get_data`: paging (`offset`, `hasMore`). `doc_warnings` default 200.
- UI-bound tools refuse a non-active `document`.
- Results larger than `MaxResultKB` are truncated with a paging hint; `structuredContent` for object results.
- All source strings are ASCII-only.

### Build & tooling
- `UseWPF`; the deploy step no longer fails the build when Revit locks the DLL.
- Added `deploy.bat` (deploy only; compiling is manual), `verify_mcp.bat`, `uninstall.bat` and `GETTING_STARTED.md`.
- Added Cursor client config.

## 1.0.0
- Initial release: in-process MCP server (Streamable HTTP), curated tools, reflection tools, C# scripting, batch, stdio bridge.
