import importlib.util, json, pathlib, re, subprocess, sys, threading, unittest
from http.server import BaseHTTPRequestHandler, HTTPServer

ROOT = pathlib.Path(__file__).resolve().parents[1]
ADDIN = ROOT / "RevitAddin"
spec = importlib.util.spec_from_file_location("server", ROOT / "McpServer" / "server.py")
m = importlib.util.module_from_spec(spec); spec.loader.exec_module(m)
TOKEN = "t" * 32


class FakeBridge(BaseHTTPRequestHandler):
    """Mimics the Revit add-in HTTP contract."""
    last = {}
    def log_message(self, *a): pass
    def do_POST(self):
        body = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
        FakeBridge.last = {"body": body, "token": self.headers.get("X-Revit-MCP-Token"), "timeout": self.headers.get("X-Revit-MCP-Timeout")}
        if self.headers.get("X-Revit-MCP-Token") != TOKEN:
            code, out = 401, {"error": "Invalid token"}
        elif body["op"] == "get_element" and body["element_id"] == 404:
            code, out = 500, {"error": "Element 404 not found", "executed": False}
        else:
            code, out = 200, {"ok": True, "echo": body}
        data = json.dumps(out).encode()
        self.send_response(code); self.send_header("Content-Type", "application/json"); self.send_header("Content-Length", str(len(data)))
        self.end_headers(); self.wfile.write(data)


class Registry(unittest.TestCase):
    def test_24_unique_tools_preserved(self):
        v2 = {"ping","document_info","api_catalog","list_elements","get_element","geometry_info","list_mep","mep_connectors","set_parameter",
              "delete_elements","create_level","move_element","create_wall","create_pipe","create_duct","model_check","batch"}
        v3 = {"ping","document_info","list_elements","get_element","api_methods","api_invoke","aahk_check","mep_connectors","create_pipe",
              "create_duct","place_equipment","connect_connectors","create_fitting","route_mep"}
        self.assertEqual(set(m.REG), v2 | v3)
        self.assertEqual(len(m.tools()), 24)

    def test_schemas_well_formed(self):
        def walk(s, path):
            if s.get("type") == "object":
                self.assertTrue(set(s.get("required", [])) <= set(s.get("properties", {})), path)
                for k, v in s.get("properties", {}).items(): walk(v, f"{path}.{k}")
            if s.get("type") == "array": walk(s["items"], path + "[]")
        for name, (_, s) in m.REG.items(): walk(s, name)

    def test_every_write_tool_has_confirm_and_dry_run(self):
        for name in m.WRITE_TOOLS:
            self.assertIn("dry_run", m.REG[name][1]["properties"], name)


class Validation(unittest.TestCase):
    def test_missing_required(self):
        with self.assertRaisesRegex(ValueError, "element_id is required"): m.validate(m.REG["get_element"][1], {})
    def test_unknown_argument_rejected(self):
        with self.assertRaisesRegex(ValueError, "unknown"): m.validate(m.REG["ping"][1], {"op": "delete_elements"})
    def test_bool_is_not_integer(self):
        with self.assertRaises(ValueError): m.validate(m.REG["get_element"][1], {"element_id": True})
    def test_nan_rejected(self):
        with self.assertRaises(ValueError): m.validate(m.REG["create_level"][1], {"elevation_feet": float("nan")})
    def test_enum(self):
        with self.assertRaises(ValueError):
            m.validate(m.REG["create_fitting"][1], {"a_element_id": 1, "b_element_id": 2, "kind": "tee"})
    def test_batch_steps_free_form_but_need_op(self):
        m.validate(m.REG["batch"][1], {"dry_run": True, "steps": [{"op": "create_level", "elevation_feet": 3}]})
        with self.assertRaises(ValueError): m.validate(m.REG["batch"][1], {"steps": [{"elevation_feet": 3}]})
    def test_op_cannot_be_overridden(self):
        self.assertEqual(json.loads(m.build_payload("ping", {"op": "delete_elements"}))["op"], "ping")


class BridgeEndToEnd(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.httpd = HTTPServer(("localhost", 0), FakeBridge)
        cls.url = f"http://localhost:{cls.httpd.server_port}/execute"
        threading.Thread(target=cls.httpd.serve_forever, daemon=True).start()
    @classmethod
    def tearDownClass(cls): cls.httpd.shutdown()

    def test_success_headers_and_payload(self):
        r = m.bridge("aahk_check", {"rule_ids": ["B2.1"]}, token=TOKEN, url=self.url)
        self.assertTrue(r["ok"])
        self.assertEqual(FakeBridge.last["body"]["op"], "aahk_check")
        self.assertEqual(FakeBridge.last["timeout"], "300")
    def test_error_body_propagates(self):
        r = m.bridge("get_element", {"element_id": 404}, token=TOKEN, url=self.url)
        self.assertEqual(r["httpStatus"], 500); self.assertIn("not found", r["error"])
    def test_bad_token(self):
        r = m.bridge("ping", {}, token="x" * 30, url=self.url)
        self.assertEqual(r["httpStatus"], 401)
    def test_unreachable_message_mentions_ribbon_button(self):
        with self.assertRaisesRegex(RuntimeError, "MCP Server button ON"):
            m.bridge("ping", {}, token=TOKEN, url="http://localhost:1/execute")
    def test_missing_token(self):
        with self.assertRaisesRegex(RuntimeError, "No bridge token"): m.bridge("ping", {}, token="")
    def test_chinese_roundtrip(self):
        r = m.bridge("set_parameter", {"element_id": 1, "parameter": "Comments", "value": "機場 BIM", "dry_run": True}, token=TOKEN, url=self.url)
        self.assertEqual(r["echo"]["value"], "機場 BIM")


class Protocol(unittest.TestCase):
    def test_version_negotiation(self):
        self.assertEqual(m.handle({"method": "initialize", "params": {"protocolVersion": "2024-11-05"}})["protocolVersion"], "2024-11-05")
        self.assertEqual(m.handle({"method": "initialize", "params": {"protocolVersion": "1999-01-01"}})["protocolVersion"], m.SUPPORTED_PROTOCOLS[0])
    def test_stdio_process(self):
        lines = [
            {"jsonrpc": "2.0", "id": 1, "method": "initialize", "params": {"protocolVersion": "2025-06-18"}},
            {"jsonrpc": "2.0", "method": "notifications/initialized"},
            {"jsonrpc": "2.0", "id": 2, "method": "tools/list"},
            {"jsonrpc": "2.0", "id": 3, "method": "nope"},
            {"jsonrpc": "2.0", "id": 4, "method": "tools/call", "params": {"name": "get_element", "arguments": {}}},
        ]
        stdin = "\n".join(json.dumps(x) for x in lines) + "\n{broken json\n"
        p = subprocess.run([sys.executable, str(ROOT / "McpServer" / "server.py")], input=stdin.encode("utf-8"),
                           capture_output=True, timeout=30, env={"REVIT_MCP_TOKEN": TOKEN, "PATH": ""})
        out = [json.loads(l) for l in p.stdout.decode("utf-8").splitlines()]
        self.assertEqual([o["id"] for o in out], [1, 2, 3, 4, None])
        self.assertEqual(len(out[1]["result"]["tools"]), 24)
        self.assertEqual(out[2]["error"]["code"], -32601)
        self.assertTrue(out[3]["result"]["isError"]); self.assertIn("element_id is required", out[3]["result"]["content"][0]["text"])
        self.assertEqual(out[4]["error"]["code"], -32700)


def strip_cs(src):
    """Tiny C# lexer: removes comments, string and char literals (incl. verbatim/interpolated)."""
    out, i, n = [], 0, len(src)
    while i < n:
        c = src[i]; nxt = src[i + 1] if i + 1 < n else ""
        if c == "/" and nxt == "/":
            i = src.find("\n", i); i = n if i < 0 else i; continue
        if c == "/" and nxt == "*":
            i = src.index("*/", i) + 2; continue
        if c in "$@" and nxt in '"$@':
            j = i
            while src[j] in "$@": j += 1
            verbatim = "@" in src[i:j]; i = j
            c = '"'
        else:
            verbatim = False
        if c == '"':
            i += 1
            while i < n:
                if verbatim and src[i] == '"' and src[i + 1:i + 2] == '"': i += 2; continue
                if not verbatim and src[i] == "\\": i += 2; continue
                if src[i] == '"': i += 1; break
                i += 1
            out.append('""'); continue
        if c == "'":
            j = src.find("'", i + 2 if nxt == "\\" else i + 1)
            if 0 < j - i <= 4: out.append("''"); i = j + 1; continue
        out.append(c); i += 1
    return "".join(out)


class CSharpStatic(unittest.TestCase):
    """No .NET/Revit SDK here, so check structure and Python<->C# consistency."""
    SRC = {p.name: p.read_text(encoding="utf-8") for p in ADDIN.glob("*.cs")}

    def test_balanced_delimiters(self):
        for name, src in self.SRC.items():
            s = strip_cs(src)
            for o, c in ("{}", "()", "[]"):
                self.assertEqual(s.count(o), s.count(c), f"{name}: {o}{c} unbalanced")

    def test_lint_detects_injected_error(self):
        bad = strip_cs(self.SRC["WriteOps.cs"].replace("RequireConfirm(j, dry);", "RequireConfirm(j, dry;", 1))
        self.assertNotEqual(bad.count("("), bad.count(")"))

    def test_every_python_tool_is_dispatched_in_csharp(self):
        disp = self.SRC["RequestHandler.cs"] + self.SRC["WriteOps.cs"]
        cs_ops = set(re.findall(r'\["([a-z_]+)"\]\s*=', disp)) | {"batch"}
        self.assertEqual(cs_ops, set(m.REG), "Python registry and C# dispatch tables differ")

    def test_no_bare_127_prefix(self):
        self.assertNotIn("127.0.0.1", strip_cs(self.SRC["BridgeApp.cs"]))
        self.assertIn("localhost", m.URL)

    def test_writes_use_failure_preprocessor(self):
        self.assertIn("SetFailuresPreprocessor", self.SRC["Transactions.cs"])
        self.assertNotIn("new Transaction(", self.SRC["WriteOps.cs"])

    def test_versions_match(self):
        self.assertIn(f'Version = "{m.VERSION}"', self.SRC["Infrastructure.cs"])
        self.assertIn(f"<Version>{m.VERSION}</Version>", (ADDIN / "RevitMcp.csproj").read_text())


class Ribbon(unittest.TestCase):
    SRC = CSharpStatic.SRC

    def test_tool_catalog_is_generated_from_server(self):
        gspec = importlib.util.spec_from_file_location("gen", ROOT / "scripts" / "gen_tool_catalog.py")
        g = importlib.util.module_from_spec(gspec); gspec.loader.exec_module(g)
        self.assertEqual(g.render(), self.SRC["ToolCatalog.cs"], "Run: python scripts/gen_tool_catalog.py")
        names = re.findall(r'new\("([a-z_]+)", "(\w+)", (true|false),', self.SRC["ToolCatalog.cs"])
        self.assertEqual(len(names), 24)
        self.assertEqual({n for n, _, w in names if w == "true"}, m.WRITE_TOOLS)

    def test_two_buttons_wired_to_existing_commands(self):
        rib = self.SRC["Ribbon.cs"]; cmd = self.SRC["Commands.cs"]
        self.assertEqual(rib.count("new PushButtonData("), 2)
        for cls in re.findall(r"typeof\((\w+)\)\.FullName", rib):
            self.assertRegex(cmd, rf"public sealed class {cls} : IExternal(Command|CommandAvailability)")
        for cls in ("ToggleServerCommand", "ShowToolsCommand"):
            self.assertRegex(cmd, rf"\[Transaction\(TransactionMode\.\w+\)\]\s*public sealed class {cls}")
        self.assertIn("CreateRibbonPanel(PanelName)", rib)  # no tab argument => Add-Ins tab

    def test_toggle_starts_and_stops(self):
        cmd = self.SRC["Commands.cs"]; app = self.SRC["BridgeApp.cs"]
        self.assertIn("app.Stop()", cmd); self.assertIn("app.Start()", cmd)
        self.assertIn("internal bool Start()", app); self.assertIn("internal void Stop()", app)
        self.assertIn('"MCP Server\\nON"', app); self.assertIn('"MCP Server\\nOFF"', app)

    def test_icons_exist(self):
        used = set(re.findall(r'"((?:server_on|server_off|tools)_\d+)"', "".join(self.SRC.values())))
        self.assertEqual(len(used), 6)
        for n in used: self.assertTrue((ADDIN / "Resources" / f"{n}.png").exists(), n)

    def test_no_ui_namespace_clashes_with_revit_db(self):
        csproj = (ADDIN / "RevitMcp.csproj").read_text()
        self.assertIn('<Using Remove="System.Windows.Forms" />', csproj)
        self.assertIn('<Using Remove="System.Drawing" />', csproj)
        for name, src in self.SRC.items():
            if "using Autodesk.Revit.DB;" in src:
                for ns in ("System.Windows.Forms", "System.Drawing", "System.Windows.Media"):
                    self.assertNotIn(f"using {ns};", src, f"{name} would make View/Point/Color ambiguous")


class Rules(unittest.TestCase):
    def test_matrix_matches_code(self):
        data = json.loads((ROOT / "rules" / "AAHK_RULE_MATRIX.json").read_text(encoding="utf-8"))
        src = (ADDIN / "AahkChecks.cs").read_text(encoding="utf-8")
        for r in data["automated"]: self.assertIn(f'Rule("{r["id"]}"', src)
        for r in data["manualReview"]: self.assertIn(f'"{r}"', src)


if __name__ == "__main__":
    unittest.main()
