# Revit MCP Server v1.1 - Build, Deploy, Verify and Connect AI Tools

This guide takes you from the source package to a working connection between Revit 2026 and an AI client.

| Step | What you do | Script |
|---|---|---|
| 1 | Check prerequisites | - |
| 2 | Compile manually, then deploy | you compile; then `deploy.bat` |
| 3 | Check the ribbon buttons in Revit | manual |
| 4 | Verify the MCP service automatically | `verify_mcp.bat` |
| 5 | Connect an AI tool | config files in `config\` |
| - | Remove the add-in | `uninstall.bat` |

All `.bat` files run PowerShell internally with `-ExecutionPolicy Bypass`, so no PowerShell policy changes are needed.
They must stay in the project root (the folder that contains `RevitMcp.sln`).

---

## 1. Prerequisites (one-time)

| Item | Requirement | How to check |
|---|---|---|
| Windows | 10 or 11, 64-bit | - |
| Revit | Autodesk Revit 2026 | `C:\Program Files\Autodesk\Revit 2026\RevitAPI.dll` exists |
| .NET SDK | 8.0.x (also installed with Visual Studio 2022 17.8+) | `dotnet --list-sdks` shows a line starting with `8.0.` |
| Internet | First build downloads one NuGet package (Roslyn scripting) | see Troubleshooting if you are behind a proxy |
| Node.js 18+ | Only for stdio-only clients such as Claude Desktop | `node --version` |

Unblock the downloaded ZIP **before** extracting it, otherwise Windows may block the files:

```powershell
Unblock-File "$env:USERPROFILE\Downloads\RevitMcp_2026_v1.1.zip"
Expand-Archive "$env:USERPROFILE\Downloads\RevitMcp_2026_v1.1.zip" -DestinationPath C:\Dev
```

The project root is then `C:\Dev\RevitMcp`. (`deploy.bat` also unblocks the deployed files.)

---

## 2. Compile (manual) and deploy

Compiling is done by you. No script compiles the project, and building does **not** copy anything into Revit.

### 2.1 Compile

**Option A - command line**

```powershell
cd C:\Dev\RevitMcp
dotnet build RevitMcp.sln -c Release
```

If Revit is not installed in the default folder:

```powershell
dotnet build RevitMcp.sln -c Release /p:RevitInstallDir="D:\Autodesk\Revit 2026"
```

**Option B - Visual Studio 2022 (17.8+)**

1. Open `RevitMcp.sln`.
2. Select **Release** and **x64** in the toolbar.
3. If Revit is not in `C:\Program Files\Autodesk\Revit 2026`, edit `RevitInstallDir` in `src\RevitMcp\RevitMcp.csproj`.
4. **Build > Build Solution** (Ctrl+Shift+B).

Expected result: `Build succeeded` and the output in:

```
src\RevitMcp\bin\Release\RevitMcp.dll   (+ dependencies)
```

> **Build errors:** copy every `error CS....` line (warnings can be ignored). The source has not been compiled
> against Revit 2026 by the author, so small API-signature differences are possible.

### 2.2 Deploy

1. **Close Revit completely** (a running Revit locks the DLL).
2. Double-click **`deploy.bat`** (use `deploy.bat Debug` for a Debug build).

The script only copies your compiled output; it stops if `src\RevitMcp\bin\Release\RevitMcp.dll` does not exist.
It deploys to:

```
%AppData%\Autodesk\Revit\Addins\2026\RevitMcp.addin
%AppData%\Autodesk\Revit\Addins\2026\RevitMcp\RevitMcp.dll   (+ dependencies)
```

Expected end of output:

```
RevitMcp.addin deployed : True
RevitMcp.dll deployed   : True
OK - start Revit 2026 and choose 'Always Load'.
```

Optional: compile and deploy in one step with `/p:DeployAfterBuild=true` added to the `dotnet build` command.

---

## 3. Check the ribbon buttons in Revit

1. Start Revit 2026. When the security dialog appears, choose **Always Load**.
2. Open the **Add-Ins** tab. A **Revit MCP** panel with two buttons is shown.

| Check | Expected result |
|---|---|
| No document open | Both buttons are clickable |
| Left button | **MCP Server ON** with a green icon (auto-start is on by default) |
| Click the left button | Changes to **OFF** with a grey icon; click again to return to **ON** |
| Hover over the left button | Tooltip shows the endpoint, e.g. `http://localhost:8765/mcp` |
| Click **MCP Tools** | Window opens; header shows `RUNNING` and `Tools: 75`; no orange `Error:` lines |
| Search `wall` / pick a category | List filters; selecting a tool shows its input schema |
| **Copy endpoint** button | Copies the URL to use in AI clients |

If the panel is missing or the tool count is wrong, read the log: `%AppData%\RevitMcp\revit-mcp.log`.

---

## 4. Verify the MCP service

1. Open a **test model** in Revit (not a production model).
2. Make sure the button shows **MCP Server ON**.
3. Double-click **`verify_mcp.bat`** (or run `verify_mcp.bat 8766` if the server uses another port - the port is shown in the MCP Tools window).

| # | Test | Expected |
|---|---|---|
| 1 | Health check | `status = ok` |
| 2 | MCP handshake | server name `revit-mcp` |
| 3 | `tools/list` | 75 tools (76 if C# scripting is enabled) |
| 4 | `revit_app_info` | Revit version is returned |
| 5 | `elements_query` | Wall count of the model |
| 6 | `api_get` | Title of the active document |
| 7 | Write: `level_create` | A test level `MCP_TEST_xxxx` is created |
| 8 | Same `requestId` again | Not executed twice - still exactly 1 level |
| 9 | `tools_batch` with a failing step | Whole batch rolled back - level `BATCH_A_xxxx` does not exist |
| 10 | Reflection sandbox | `System.IO.FileInfo` is blocked |
| 11 | Request with a foreign `Origin` header | HTTP `403` |

Each line prints `[PASS]` or `[FAIL]`, followed by a summary. Afterwards press **Ctrl+Z** in Revit to remove the test level.

Manual checks that the script cannot do:

- The ON/OFF button toggles; with OFF, `http://localhost:8765/health` no longer answers.
- The MCP Tools window shows `RUNNING` and the tool count.

---

## 5. Connect an AI tool

The server speaks **MCP Streamable HTTP** at:

```
http://localhost:8765/mcp
```

Use `localhost`, not `127.0.0.1`. If a second Revit session is open, it uses the next free port (8766, 8767, ...).
Revit must be running with the server **ON** whenever the AI client uses the tools.

### 5.1 Cherry Studio

1. **Settings -> MCP Servers -> Add Server**.
2. Name: `revit`; Type: **Streamable HTTP** (`streamableHttp`); URL: `http://localhost:8765/mcp`.
3. Save and enable the server. The tool list should show 75 tools.
4. In a chat, enable the `revit` MCP server and use a model that supports tool calling.

Reference config: `config\cherry-studio.json`.

### 5.2 VS Code (GitHub Copilot Chat, agent mode)

Create `.vscode\mcp.json` in your workspace (or use **MCP: Add Server** -> HTTP):

```json
{
  "servers": {
    "revit": { "type": "http", "url": "http://localhost:8765/mcp" }
  }
}
```

Start the server from the `mcp.json` editor, then select the Revit tools in Copilot Chat (agent mode).
Reference config: `config\vscode-mcp.json`.

### 5.3 Cursor

Add to `%USERPROFILE%\.cursor\mcp.json` (global) or `.cursor\mcp.json` (project):

```json
{
  "mcpServers": {
    "revit": { "url": "http://localhost:8765/mcp" }
  }
}
```

Reference config: `config\cursor-mcp.json`.

### 5.4 Claude Desktop (stdio only - uses the bridge)

Claude Desktop starts local servers over stdio, so use the included Node.js bridge.

1. Install Node.js 18 or later.
2. Edit `%APPDATA%\Claude\claude_desktop_config.json`:

```json
{
  "mcpServers": {
    "revit": {
      "command": "node",
      "args": ["C:\\Dev\\RevitMcp\\bridge\\revit-mcp-stdio.js", "http://localhost:8765/mcp"],
      "env": { "REVIT_MCP_TOKEN": "" }
    }
  }
}
```

3. Restart Claude Desktop.

Reference config: `config\claude-desktop.json` (adjust the path to where you extracted the project).

### 5.5 Other clients

- Clients with Streamable HTTP support: use the URL above.
- Clients that only support stdio: use `node bridge\revit-mcp-stdio.js http://localhost:8765/mcp`.

### 5.6 Optional: bearer token

To require a token, set `AuthToken` in `%AppData%\RevitMcp\settings.json` and restart Revit. Then:

- HTTP clients: add header `Authorization: Bearer <token>` (Cherry Studio "headers", VS Code `"headers"`).
- Claude Desktop bridge: set `REVIT_MCP_TOKEN` in `env`.
- `verify_mcp.bat` does not send a token; leave `AuthToken` empty while verifying.

### 5.7 First prompts to try

- "Which Revit version is running and which documents are open?"
- "Count the walls, doors and windows in the current model."
- "List all levels with their elevations in mm."
- "Show me the 10 most frequent warnings in this model."
- "Create a 3D view with a section box around the selected elements."

The AI can reach any Revit API member through the `api_*` tools (`api_search_types` -> `api_describe_type` -> `api_invoke`).
These use Revit internal units (feet, radians).

---

## 6. Settings

`%AppData%\RevitMcp\settings.json` is created on first start (sample: `config\settings.sample.json`). Settings are read when Revit starts.

| Key | Default | Meaning |
|---|---|---|
| Port / PortSearchRange | 8765 / 10 | First port and how many following ports to try |
| AutoStart | true | Start the server when Revit starts |
| EnableReflectionApi | true | `api_*` tools (sandboxed to the Revit API) |
| EnableCSharpScript | false | `csharp_execute` (full C#, not sandboxed) - enable only if you trust every client |
| AuthToken | "" | Require `Authorization: Bearer <token>` |
| AllowedOrigins | [] | Browser origins allowed to call the server; any other `Origin` gets 403 |
| DefaultLimit | 200 | Default page size for queries |
| TimeoutSeconds | 120 | Max wait for Revit to process a call |
| MaxResultKB | 256 | Larger results are truncated with a paging hint |
| MaxRequestMB | 10 | Max request body |
| HandleCapacity | 5000 | Max live `$h` object handles |
| SwallowWarnings | true | Delete Revit warnings raised in MCP transactions (still reported to the client) |

---

## 7. Troubleshooting

| Symptom | Fix |
|---|---|
| Reference errors for `Autodesk.Revit.*` | Revit is not in the default folder: add `/p:RevitInstallDir="D:\Autodesk\Revit 2026"` or edit the `.csproj` |
| `deploy.bat`: compiled add-in not found | Compile first (section 2.1) with the same configuration (Release/Debug) |
| `.NET 8 SDK not found` | Install the .NET 8 SDK (x64) or Visual Studio 2022 17.8+ |
| NuGet restore fails or times out | Corporate proxy: `set HTTPS_PROXY=http://proxy:port` then build again, or ask IT to allow `api.nuget.org` |
| "Revit is running" | Close Revit; end `Revit.exe` in Task Manager if needed |
| Panel missing in Add-Ins | Check both deployed files exist, the ZIP was unblocked, then read `%AppData%\RevitMcp\revit-mcp.log` |
| Button OFF with a port error | Another program uses ports 8765-8774. Change `Port` in `settings.json` and restart Revit |
| `verify_mcp.bat`: connection refused | Server is OFF, a different port is used, or Revit is not running |
| Calls time out | Revit shows a dialog or is in an edit mode. Close it / press Esc and retry |
| AI client sees no tools | Revit not running or server OFF; URL must use `localhost`; check token settings |
| Claude Desktop: server fails to start | Node.js missing or wrong path to `revit-mcp-stdio.js` in the config |

## 8. Uninstall

Close Revit and double-click **`uninstall.bat`**. It removes the add-in files from `%AppData%\Autodesk\Revit\Addins\2026`.
Run `uninstall.bat /all` to also delete settings and the log (`%AppData%\RevitMcp`).
