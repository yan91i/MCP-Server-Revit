# Revit MCP Server for Autodesk Revit 2026 (v1.1)

A Revit 2026 add-in that hosts a **Model Context Protocol (MCP) server** inside Revit, so AI clients
(Cherry Studio, VS Code / GitHub Copilot, Cursor, Claude Desktop, ...) can query and drive the Revit API.

**Quick start:** compile manually (`dotnet build RevitMcp.sln -c Release`) -> close Revit -> run `deploy.bat` -> start Revit (Always Load) -> open a test model -> run `verify_mcp.bat`
-> connect your AI tool. Full instructions: **[GETTING_STARTED.md](GETTING_STARTED.md)**.

## Ribbon: Add-Ins tab -> "Revit MCP" panel

| Button | What it does |
|---|---|
| **MCP Server ON / OFF** | Toggles the server. Label and icon show the state (green = running, grey = stopped); the tooltip shows the endpoint URL. If the server cannot start, a dialog shows the reason. |
| **MCP Tools** | Modeless window listing every tool: name, category, mode, batch support, description and input schema. Search, category filter, "Copy endpoint", "Copy tool list (Markdown)", plus server status, startup errors and disabled modules. |

Both buttons are available with no document open.

## Package contents

| Path | Purpose |
|---|---|
| `deploy.bat` | Copies your manually compiled build to `%AppData%\Autodesk\Revit\Addins\2026` (does not compile) |
| `verify_mcp.bat` | Automated test of the running server (11 checks) |
| `uninstall.bat` | Removes the add-in (`/all` also removes settings and log) |
| `GETTING_STARTED.md` | Build, deploy, verify and connect AI tools |
| `TOOLS.md` | Reference of all 76 tools |
| `CHANGELOG.md` | Version history |
| `RevitMcp.sln`, `src\RevitMcp\` | C# source (.NET 8, Revit 2026 API) |
| `config\` | Client configs (Cherry Studio, VS Code, Cursor, Claude Desktop) and a settings sample |
| `bridge\revit-mcp-stdio.js` | stdio <-> HTTP bridge for stdio-only clients |

## How "all API functions" are covered

| Layer | Tools | Purpose |
|---|---|---|
| Curated tools | 67 | Common BIM tasks with mm/degree units and AI-friendly JSON |
| Generic Revit API (reflection) | 7 (`api_*`) | Every public type, constructor, method, property, field and enum in RevitAPI.dll / RevitAPIUI.dll - **sandboxed to the Revit API** |
| C# scripting | 1 (`csharp_execute`) | Full C#; **off by default** |
| Batch | 1 (`tools_batch`) | Several model-editing tools as one undo step |

Revit has tens of thousands of API members, so they are reached through the reflection tools rather than one MCP tool per method.

### Reflection workflow example
```
api_search_types   {"query":"Duct", "namespace":"Autodesk.Revit.DB.Mechanical"}
api_describe_type  {"typeName":"Duct", "filter":"Create"}
api_invoke         {"typeName":"Duct", "method":"Create",
                    "args":["$doc", 123, 456, 789, [0,0,10], [20,0,10]],
                    "argTypes":["Document","ElementId","ElementId","ElementId","XYZ","XYZ"],
                    "transaction":"Create duct"}
api_get            {"target":"$doc", "path":"ActiveView.Name"}
```
* Roots: `$doc`, `$uidoc`, `$app`, `$uiapp`, `$activeView`, `$selection`, `$create`, `$appCreate`.
* Elements are returned as summaries with an `id`; pass that id wherever an `Element` or `ElementId` is expected.
  Other objects get a `$handle` (e.g. `"$h12"`), evicted least-recently-used beyond `HandleCapacity`.
* If several overloads match equally well, the call fails with the list - pass `argTypes`.
* Units: Revit internal units (feet, radians). Curated tools use mm / degrees.

## Design notes
* **Threading**: HTTP runs on background threads; each call is marshalled to the Revit API thread via an `ExternalEvent`.
  An `Idling` handler keeps Revit's idle loop running while work is queued.
* **Timeouts**: a call that Revit has not started before the timeout is cancelled (nothing changed). A call that is already running is
  reported as "may still complete". Write tools accept `requestId`: retrying with the same id returns the original result.
* **Transactions**: Write tools run in one `Transaction` each (one undo step); errors roll back without dialogs.
  `tools_batch` uses a `TransactionGroup` and refuses save/sync/open/close/export steps.
* **Transport**: MCP Streamable HTTP with JSON responses (no SSE). Results include `structuredContent` for JSON objects.
* **Startup isolation**: the ribbon is created first; each tool module registers independently, and problems are listed in the MCP Tools window.

## Security
* Listens on `localhost` only, sends no CORS headers and rejects requests whose `Origin` is not allow-listed (blocks web pages in a browser).
* `api_*` can only resolve, construct and invoke Revit API types plus basic value/collection types. `System.IO`, `System.Diagnostics`,
  reflection, `GetType()`, delegates, macros and add-in loading are blocked.
* `csharp_execute` runs arbitrary C# and is disabled by default.
* Local programs running as your Windows user can still reach `localhost`; set `AuthToken` if that matters.

## Known limits
* `export_nwc` requires the Navisworks NWC exporter for Revit 2026.
* `clash_detect` checks the current model only (no links) and reports approximate points; use Navisworks for coordination.
* Face-, work-plane- and curve-based families: place them with `api_invoke` (`$create` -> `NewFamilyInstance`).
* Area plans: `api_invoke` `ViewPlan.CreateAreaPlan` (needs an area scheme id).
* The source was not compiled in the authoring environment; the first build may surface small Revit 2026 API-signature differences.
