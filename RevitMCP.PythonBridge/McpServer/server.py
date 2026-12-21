"""Revit 2026 MCP server (stdio, JSON-RPC 2.0). Python 3.10+, no third-party dependencies.

Forwards validated tool calls to the Revit add-in bridge on http://localhost:<port>/execute.
Token: REVIT_MCP_TOKEN env var, else %LOCALAPPDATA%/RevitMcp/token.txt (written by the add-in on first start).
"""
from __future__ import annotations

import json
import math
import os
import sys
import urllib.error
import urllib.request
from pathlib import Path

VERSION = "0.5.0"
SUPPORTED_PROTOCOLS = ("2025-06-18", "2025-03-26", "2024-11-05")
PORT = int(os.getenv("REVIT_MCP_PORT", "18765"))
URL = f"http://localhost:{PORT}/execute"
TOKEN_FILE = Path(os.getenv("LOCALAPPDATA", str(Path.home()))) / "RevitMcp" / "token.txt"
# Long-running tools get longer bridge timeouts (seconds).
TIMEOUTS = {"aahk_check": 300, "model_check": 300, "batch": 300, "api_catalog": 120, "list_mep": 120}
DEFAULT_TIMEOUT = 60
_state = {"protocol": SUPPORTED_PROTOCOLS[1]}
# Corporate HTTP(S)_PROXY settings must never intercept loopback traffic.
_OPENER = urllib.request.build_opener(urllib.request.ProxyHandler({}))


def load_token() -> str:
    env = os.getenv("REVIT_MCP_TOKEN", "").strip()
    if len(env) >= 24:
        return env
    try:
        tok = TOKEN_FILE.read_text(encoding="utf-8").strip()
        return tok if len(tok) >= 24 else ""
    except OSError:
        return ""


# ---------------------------------------------------------------- schemas
def obj(props=None, required=(), extra=False):
    return {"type": "object", "properties": props or {}, "required": list(required), "additionalProperties": extra}


I, S, B, N = {"type": "integer"}, {"type": "string"}, {"type": "boolean"}, {"type": "number"}
ANY = {}
def arr(item, max_items=None):
    d = {"type": "array", "items": item}
    if max_items:
        d["maxItems"] = max_items
    return d
def enum(*values):
    return {"type": "string", "enum": list(values)}

P = obj({"x": N, "y": N, "z": N}, ["x", "y", "z"])
PAGE = {"skip": I, "limit": I}
WRITE = {"confirm": B, "dry_run": B}
CONN = {"a_element_id": I, "a_connector_id": I, "a_connector_index": I,
        "b_element_id": I, "b_connector_id": I, "b_connector_index": I}
W = "Write tool: requires confirm=true unless dry_run=true (preview, rolled back). Lengths in feet."

REG: dict[str, tuple[str, dict]] = {
    # --- connection / document
    "ping": ("Check the Revit bridge connection, Revit version and active document.", obj()),
    "document_info": ("Active document: title, path, central path, family/workshared flags, active view.", obj()),
    # --- API metadata / invocation
    "api_catalog": ("Paged discovery of public Revit API types; set include_members for signatures (metadata only).",
                    obj({"namespace": S, "query": S, "include_members": B, **PAGE})),
    "api_methods": ("List allowlisted read-only API methods; omit type_name to see the allowlist.", obj({"type_name": S})),
    "api_invoke": ("Invoke an allowlisted read-only API method with typed JSON args and overload resolution.",
                   obj({"type_name": S, "method": S, "element_id": I, "parameter": S, "args": arr(ANY, 10)},
                       ["type_name", "method", "element_id"])),
    # --- elements / geometry
    "list_elements": ("Paged element listing. category accepts BuiltInCategory (OST_Walls) or display name.",
                      obj({"category": S, **PAGE})),
    "get_element": ("Element summary, type, level, location and all parameters (raw + display values).",
                    obj({"element_id": I}, ["element_id"])),
    "geometry_info": ("Bounding box, solid/face/edge/curve/mesh counts, volume and area (internal feet).",
                      obj({"element_id": I, "detail_level": enum("Coarse", "Medium", "Fine")}, ["element_id"])),
    "set_parameter": (W + " Set by 'parameter' name or 'builtin_parameter'; 'value' uses internal units, 'value_string' uses display units.",
                      obj({**WRITE, "element_id": I, "parameter": S, "builtin_parameter": S, "value": ANY, "value_string": S}, ["element_id"])),
    "delete_elements": (W + " Deletes up to 100 elements plus dependents; pinned elements are refused.",
                        obj({**WRITE, "element_ids": arr(I, 100)}, ["element_ids"])),
    "create_level": (W, obj({**WRITE, "elevation_feet": N, "name": S}, ["elevation_feet"])),
    "move_element": (W, obj({**WRITE, "element_id": I, "translation_feet": P}, ["element_id", "translation_feet"])),
    "create_wall": (W + " Optional wall_type_id/height_feet/offset_feet.",
                    obj({**WRITE, "start_feet": P, "end_feet": P, "level_id": I, "wall_type_id": I,
                         "height_feet": N, "offset_feet": N, "structural": B}, ["start_feet", "end_feet", "level_id"])),
    # --- MEP
    "list_mep": ("Paged MEP elements (pipes, ducts, fittings, accessories, equipment, terminals, cable tray, conduit).",
                 obj({"category": S, **PAGE})),
    "mep_connectors": ("Connectors with stable id, index, origin, direction, size, domain and connected elements.",
                       obj({"element_id": I}, ["element_id"])),
    "create_pipe": (W + " type_id (or legacy pipe_type_id), PipingSystemType system_type_id.",
                    obj({**WRITE, "start_feet": P, "end_feet": P, "system_type_id": I, "type_id": I, "pipe_type_id": I,
                         "level_id": I, "diameter_feet": N}, ["start_feet", "end_feet", "system_type_id", "level_id"])),
    "create_duct": (W + " type_id (or legacy duct_type_id), MechanicalSystemType system_type_id.",
                    obj({**WRITE, "start_feet": P, "end_feet": P, "system_type_id": I, "type_id": I, "duct_type_id": I,
                         "level_id": I, "width_feet": N, "height_feet": N, "diameter_feet": N},
                        ["start_feet", "end_feet", "system_type_id", "level_id"])),
    "place_equipment": (W + " Places a loaded, level-based FamilySymbol; optional rotation about Z.",
                        obj({**WRITE, "symbol_id": I, "level_id": I, "point_feet": P, "rotation_degrees": N},
                            ["symbol_id", "level_id", "point_feet"])),
    "connect_connectors": (W + " Connect two free, coincident connectors (allow_gap for logical links).",
                           obj({**WRITE, **CONN, "allow_gap": B}, ["a_element_id", "b_element_id"])),
    "create_fitting": (W + " Elbow, union or transition fitting between two free connectors.",
                       obj({**WRITE, **CONN, "kind": enum("elbow", "union", "transition")}, ["a_element_id", "b_element_id", "kind"])),
    "route_mep": (W + " Single straight pipe/duct between two connectors (no obstacle avoidance).",
                  obj({**WRITE, **CONN, "kind": enum("pipe", "duct"), "type_id": I, "level_id": I},
                      ["a_element_id", "b_element_id", "kind", "type_id", "level_id"])),
    # --- checking / transactions
    "model_check": ("Generic JSON rules: name_regex, parameter_required, parameter_regex; optional category.",
                    obj({"rules": arr(obj({"id": S, "kind": enum("name_regex", "parameter_required", "parameter_regex"),
                                           "category": S, "pattern": S, "parameter": S}, ["id", "kind"]), 100)}, ["rules"])),
    "aahk_check": ("AAHK BIM Standard subset; results are PASS/FAIL/ERROR/MANUAL_REVIEW (MANUAL_REVIEW is not PASS).",
                   obj({"rule_ids": arr(S)})),
    "batch": ("Atomic multi-step write (max 50) in one undo group; any *_id may be '$<step>' to use an element created earlier. "
              + "Requires confirm=true unless dry_run=true.",
              obj({**WRITE, "steps": arr(obj({"op": S}, ["op"], extra=True), 50)}, ["steps"])),
}
WRITE_TOOLS = {k for k, (_, s) in REG.items() if "confirm" in s["properties"]}

# Display groups (also used to generate RevitAddin/ToolCatalog.cs for the ribbon "Toolset List" window).
GROUPS = {
    "Connection": ["ping", "document_info"],
    "API": ["api_catalog", "api_methods", "api_invoke"],
    "Elements": ["list_elements", "get_element", "geometry_info", "set_parameter", "delete_elements",
                 "create_level", "move_element", "create_wall"],
    "MEP": ["list_mep", "mep_connectors", "create_pipe", "create_duct", "place_equipment",
            "connect_connectors", "create_fitting", "route_mep"],
    "Checking": ["model_check", "aahk_check"],
    "Transactions": ["batch"],
}


def tools():
    out = []
    for name, (desc, schema) in REG.items():
        t = {"name": name, "description": desc, "inputSchema": schema}
        if _state["protocol"] >= "2025-03-26":
            t["annotations"] = {"readOnlyHint": name not in WRITE_TOOLS,
                                "destructiveHint": name in ("delete_elements", "batch", "set_parameter", "move_element")}
        out.append(t)
    return out


# ---------------------------------------------------------------- validation
def validate(schema: dict, value, path: str = "arguments") -> None:
    t = schema.get("type")
    if t == "object":
        if not isinstance(value, dict):
            raise ValueError(f"{path} must be an object")
        for r in schema.get("required", []):
            if r not in value:
                raise ValueError(f"{path}.{r} is required")
        props = schema.get("properties", {})
        if schema.get("additionalProperties") is False:
            extra = sorted(set(value) - set(props))
            if extra:
                raise ValueError(f"{path}: unknown argument(s) {extra}")
        for k, v in value.items():
            if k in props:
                validate(props[k], v, f"{path}.{k}")
    elif t == "array":
        if not isinstance(value, list):
            raise ValueError(f"{path} must be an array")
        if "maxItems" in schema and len(value) > schema["maxItems"]:
            raise ValueError(f"{path} allows at most {schema['maxItems']} items")
        for i, v in enumerate(value):
            validate(schema.get("items", {}), v, f"{path}[{i}]")
    elif t == "integer":
        if isinstance(value, bool) or not isinstance(value, int):
            raise ValueError(f"{path} must be an integer")
    elif t == "number":
        if isinstance(value, bool) or not isinstance(value, (int, float)) or not math.isfinite(value):
            raise ValueError(f"{path} must be a finite number")
    elif t == "string":
        if not isinstance(value, str):
            raise ValueError(f"{path} must be a string")
        if "enum" in schema and value not in schema["enum"]:
            raise ValueError(f"{path} must be one of {schema['enum']}")
    elif t == "boolean":
        if not isinstance(value, bool):
            raise ValueError(f"{path} must be a boolean")


def build_payload(name: str, args: dict) -> bytes:
    # 'op' is applied last so arguments can never redirect a call to a different operation.
    return json.dumps({**args, "op": name}).encode("utf-8")


def bridge(name: str, args: dict, token: str | None = None, url: str | None = None):
    if name not in REG:
        raise ValueError(f"Unknown tool '{name}'")
    validate(REG[name][1], args)
    token = load_token() if token is None else token
    if len(token) < 24:
        raise RuntimeError(f"No bridge token. Start Revit once with the add-in (creates {TOKEN_FILE}) or set REVIT_MCP_TOKEN.")
    timeout = TIMEOUTS.get(name, DEFAULT_TIMEOUT)
    req = urllib.request.Request(url or URL, data=build_payload(name, args), method="POST", headers={
        "Content-Type": "application/json; charset=utf-8", "X-Revit-MCP-Token": token, "X-Revit-MCP-Timeout": str(timeout)})
    try:
        with _OPENER.open(req, timeout=timeout + 15) as resp:
            return json.loads(resp.read().decode("utf-8"))
    except urllib.error.HTTPError as e:
        body = e.read().decode("utf-8", "replace")
        try:
            data = json.loads(body)
        except ValueError:
            data = {"error": body or e.reason}
        if isinstance(data, dict):
            data.setdefault("httpStatus", e.code)
            return data
        return {"error": str(data), "httpStatus": e.code}
    except urllib.error.URLError as e:
        raise RuntimeError(f"Revit bridge not reachable at {url or URL} ({e.reason}). Is Revit 2026 running with the add-in "
                           f"and the MCP Server button ON? See %LOCALAPPDATA%\\RevitMcp\\bridge.log") from None


# ---------------------------------------------------------------- JSON-RPC
class RpcError(Exception):
    def __init__(self, code: int, message: str):
        super().__init__(message)
        self.code = code


def call_tool(params: dict) -> dict:
    name, args = params.get("name"), params.get("arguments") or {}
    try:
        result = bridge(name, args)
        is_error = isinstance(result, dict) and "error" in result
        text = json.dumps(result, ensure_ascii=False)
        out = {"content": [{"type": "text", "text": text}], "isError": is_error}
        if _state["protocol"] >= "2025-06-18" and not is_error:
            out["structuredContent"] = result if isinstance(result, dict) else {"items": result}
        return out
    except Exception as e:  # tool errors are reported to the model, not as protocol errors
        return {"content": [{"type": "text", "text": f"{type(e).__name__}: {e}"}], "isError": True}


def handle(msg: dict):
    method = msg.get("method")
    if method == "initialize":
        requested = (msg.get("params") or {}).get("protocolVersion")
        _state["protocol"] = requested if requested in SUPPORTED_PROTOCOLS else SUPPORTED_PROTOCOLS[0]
        return {"protocolVersion": _state["protocol"], "capabilities": {"tools": {"listChanged": False}},
                "serverInfo": {"name": "revit-2026-mcp", "version": VERSION}}
    if method == "ping":
        return {}
    if method == "tools/list":
        return {"tools": tools()}
    if method == "tools/call":
        return call_tool(msg.get("params") or {})
    raise RpcError(-32601, f"Method not found: {method}")


def serve(stdin, stdout) -> None:
    for line in stdin:
        line = line.strip()
        if not line:
            continue
        try:
            msg = json.loads(line)
        except ValueError as e:
            stdout.write(json.dumps({"jsonrpc": "2.0", "id": None, "error": {"code": -32700, "message": f"Parse error: {e}"}}) + "\n")
            stdout.flush()
            continue
        if not isinstance(msg, dict) or "id" not in msg:
            continue  # notifications (e.g. notifications/initialized) need no response
        try:
            response = {"jsonrpc": "2.0", "id": msg["id"], "result": handle(msg)}
        except RpcError as e:
            response = {"jsonrpc": "2.0", "id": msg["id"], "error": {"code": e.code, "message": str(e)}}
        except Exception as e:
            response = {"jsonrpc": "2.0", "id": msg["id"], "error": {"code": -32603, "message": f"Internal error: {e}"}}
        stdout.write(json.dumps(response, ensure_ascii=False) + "\n")
        stdout.flush()


def main() -> None:
    # Windows consoles default to cp1252/cp950; MCP requires UTF-8 (Chinese parameter values would otherwise crash output).
    for stream in (sys.stdin, sys.stdout):
        try:
            stream.reconfigure(encoding="utf-8")
        except AttributeError:
            pass
    serve(sys.stdin, sys.stdout)


if __name__ == "__main__":
    main()
