using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using RevitMcp.Core;

namespace RevitMcp.Mcp
{
    /// <summary>
    /// MCP server using the Streamable HTTP transport (JSON responses, no SSE stream).
    /// Endpoint: POST http://localhost:{port}/mcp  (localhost only)
    /// Security: no CORS headers; requests carrying an Origin header that is not in AllowedOrigins are rejected (403),
    /// which blocks web pages in a browser from calling the server. Optional bearer token.
    /// </summary>
    public sealed class McpHttpServer
    {
        public const string ServerName = "revit-mcp";
        public const string ServerVersion = "1.1.1";
        private static readonly string[] SupportedVersions = { "2025-11-25", "2025-06-18", "2025-03-26", "2024-11-05" };

        private readonly McpSettings _settings;
        private readonly ToolRegistry _registry;
        private readonly RevitDispatcher _dispatcher;
        private readonly HandleStore _handles;
        private HttpListener _listener;
        private CancellationTokenSource _cts;

        private sealed class InFlight { public RevitWorkItem Work; public DateTime Created; }
        private readonly ConcurrentDictionary<string, Lazy<InFlight>> _byRequestId = new ConcurrentDictionary<string, Lazy<InFlight>>();

        public McpHttpServer(McpSettings settings, ToolRegistry registry, RevitDispatcher dispatcher, HandleStore handles)
        {
            _settings = settings; _registry = registry; _dispatcher = dispatcher; _handles = handles;
        }

        public bool IsRunning => _listener != null && _listener.IsListening;
        public int ActualPort { get; private set; }
        public string Url => $"http://localhost:{ActualPort}/mcp";

        /// <summary>Tries Port, Port+1, ... Port+PortSearchRange-1. Throws if none is free.</summary>
        public void Start()
        {
            Exception last = null;
            int range = Math.Max(1, _settings.PortSearchRange);
            for (int port = _settings.Port; port < _settings.Port + range; port++)
            {
                var l = new HttpListener();
                l.Prefixes.Add($"http://localhost:{port}/");
                try
                {
                    l.Start();
                    _listener = l;
                    ActualPort = port;
                    break;
                }
                catch (Exception ex)
                {
                    last = ex;
                    try { l.Close(); } catch { }
                }
            }
            if (_listener == null)
                throw new InvalidOperationException($"No free port in {_settings.Port}-{_settings.Port + range - 1}: {last?.Message}", last);

            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            Task.Run(() => AcceptLoop(token));
            if (ActualPort != _settings.Port)
                Logger.Info($"Port {_settings.Port} busy (another Revit session?) - using {ActualPort}");
            Logger.Info($"MCP server listening on {Url} with {_registry.All.Count} tools");
        }

        public void Stop()
        {
            try { _cts?.Cancel(); } catch { }
            try { _listener?.Stop(); _listener?.Close(); } catch { }
            _listener = null;
            Logger.Info("MCP server stopped");
        }

        private async Task AcceptLoop(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                var l = _listener;
                if (l == null) break;
                HttpListenerContext c;
                try { c = await l.GetContextAsync().ConfigureAwait(false); }
                catch { break; }
                _ = Task.Run(() => Handle(c));
            }
        }

        private bool OriginAllowed(string origin) =>
            string.IsNullOrEmpty(origin) ||
            _settings.AllowedOrigins.Any(o => string.Equals(o.TrimEnd('/'), origin.TrimEnd('/'), StringComparison.OrdinalIgnoreCase));

        private bool Authorized(HttpListenerRequest req)
        {
            if (string.IsNullOrEmpty(_settings.AuthToken)) return true;
            var expected = Encoding.UTF8.GetBytes("Bearer " + _settings.AuthToken);
            var actual = Encoding.UTF8.GetBytes(req.Headers["Authorization"] ?? "");
            return actual.Length == expected.Length && CryptographicOperations.FixedTimeEquals(actual, expected);
        }

        private async Task Handle(HttpListenerContext c)
        {
            var req = c.Request; var res = c.Response;
            try
            {
                // DNS-rebinding / browser protection (MCP spec: servers must validate Origin).
                if (!OriginAllowed(req.Headers["Origin"]))
                {
                    Logger.Info("Rejected request from origin " + req.Headers["Origin"]);
                    Write(res, 403, new JsonObject { ["error"] = "Origin not allowed" });
                    return;
                }
                if (req.HttpMethod == "OPTIONS") { res.StatusCode = 405; res.Close(); return; }

                var path = req.Url.AbsolutePath.TrimEnd('/');
                if (path == "" || path == "/health")
                {
                    Write(res, 200, new JsonObject { ["status"] = "ok", ["server"] = ServerName, ["version"] = ServerVersion });
                    return;
                }
                if (path != "/mcp") { Write(res, 404, new JsonObject { ["error"] = "Not found. Use /mcp" }); return; }
                if (!Authorized(req)) { Write(res, 401, new JsonObject { ["error"] = "Unauthorized" }); return; }

                if (req.HttpMethod == "GET") { res.StatusCode = 405; res.Headers["Allow"] = "POST, DELETE"; res.Close(); return; }
                if (req.HttpMethod == "DELETE") { res.StatusCode = 200; res.Close(); return; }
                if (req.HttpMethod != "POST") { res.StatusCode = 405; res.Close(); return; }

                long maxBytes = Math.Max(1, _settings.MaxRequestMB) * 1024L * 1024L;
                if (req.ContentLength64 > maxBytes) { Write(res, 413, RpcError(null, -32600, "Request too large")); return; }
                string body;
                using (var sr = new StreamReader(req.InputStream, Encoding.UTF8))
                {
                    var buf = new char[64 * 1024];
                    var sb = new StringBuilder();
                    int n;
                    while ((n = await sr.ReadAsync(buf, 0, buf.Length).ConfigureAwait(false)) > 0)
                    {
                        sb.Append(buf, 0, n);
                        if (sb.Length > maxBytes) { Write(res, 413, RpcError(null, -32600, "Request too large")); return; }
                    }
                    body = sb.ToString();
                }

                JsonNode msg;
                try { msg = JsonNode.Parse(body); }
                catch (Exception ex) { Write(res, 400, RpcError(null, -32700, "Parse error: " + ex.Message)); return; }

                if (msg is JsonArray batch)
                {
                    var outArr = new JsonArray();
                    foreach (var m in batch)
                    {
                        var r = await Process(m as JsonObject, res).ConfigureAwait(false);
                        if (r != null) outArr.Add(r);
                    }
                    if (outArr.Count == 0) { res.StatusCode = 202; res.Close(); }
                    else Write(res, 200, outArr);
                }
                else
                {
                    var r = await Process(msg as JsonObject, res).ConfigureAwait(false);
                    if (r == null) { res.StatusCode = 202; res.Close(); }
                    else Write(res, 200, r);
                }
            }
            catch (Exception ex)
            {
                Logger.Error("HTTP handler failed", ex);
                try { Write(res, 500, RpcError(null, -32603, ex.Message)); } catch { }
            }
        }

        private async Task<JsonNode> Process(JsonObject m, HttpListenerResponse res)
        {
            if (m == null) return RpcError(null, -32600, "Invalid request");
            var method = J.AsString(m["method"]);
            if (method == null) return null; // a response from the client - ignore
            bool isNotification = !m.ContainsKey("id");
            var id = m["id"]?.DeepClone();
            var prms = m["params"] as JsonObject;
            try
            {
                JsonNode result;
                switch (method)
                {
                    case "initialize":
                        res.Headers["Mcp-Session-Id"] = Guid.NewGuid().ToString("N");
                        result = Initialize(prms);
                        break;
                    case "ping": result = new JsonObject(); break;
                    case "tools/list": result = ToolsList(); break;
                    case "tools/call": result = await ToolsCall(prms).ConfigureAwait(false); break;
                    case "resources/list": result = new JsonObject { ["resources"] = new JsonArray() }; break;
                    case "resources/templates/list": result = new JsonObject { ["resourceTemplates"] = new JsonArray() }; break;
                    case "prompts/list": result = new JsonObject { ["prompts"] = new JsonArray() }; break;
                    case "logging/setLevel": result = new JsonObject(); break;
                    default:
                        if (method.StartsWith("notifications/")) return null;
                        if (isNotification) return null;
                        return RpcError(id, -32601, "Method not found: " + method);
                }
                if (isNotification) return null;
                return new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result ?? new JsonObject() };
            }
            catch (Exception ex)
            {
                if (isNotification) return null;
                return RpcError(id, -32603, ToolExecutor.Unwrap(ex).Message);
            }
        }

        private JsonObject Initialize(JsonObject prms)
        {
            var requested = J.AsString(prms?["protocolVersion"]);
            var version = SupportedVersions.Contains(requested) ? requested : SupportedVersions[0];
            var instructions =
                "Revit 2026 MCP server. UNITS: curated tools use millimetres, degrees, m2 and m3. " +
                "The api_* tools (and csharp_execute) use Revit INTERNAL units: feet and radians (1 ft = 304.8 mm). " +
                "Element ids are 64-bit integers (ElementId.Value); pass them wherever an Element or ElementId is expected. " +
                "For anything not covered by a curated tool: api_search_types / api_describe_type to discover, then api_get / api_set / " +
                "api_invoke / api_construct. Non-element objects come back with a \"$handle\" (e.g. \"$h12\") that can be used as " +
                "target or argument; roots: $doc, $uidoc, $app, $uiapp, $activeView, $selection, $create, $appCreate. " +
                "If an overload is ambiguous, pass argTypes. tools_batch runs several model-editing tools as one undo step. " +
                "Write tools accept 'requestId': when retrying after a timeout, reuse the same requestId so nothing is executed twice.";
            return new JsonObject
            {
                ["protocolVersion"] = version,
                ["capabilities"] = new JsonObject { ["tools"] = new JsonObject { ["listChanged"] = false } },
                ["serverInfo"] = new JsonObject { ["name"] = ServerName, ["version"] = ServerVersion },
                ["instructions"] = instructions
            };
        }

        private JsonObject ToolsList()
        {
            var arr = new JsonArray();
            foreach (var t in _registry.All.OrderBy(t => t.Category).ThenBy(t => t.Name)) arr.Add(t.ToJson());
            return new JsonObject { ["tools"] = arr };
        }

        private void PurgeRequestCache()
        {
            var cutoff = DateTime.UtcNow.AddMinutes(-30);
            foreach (var kv in _byRequestId)
            {
                if (!kv.Value.IsValueCreated) continue;
                var v = kv.Value.Value;
                if (v.Work.Task.IsCanceled || (v.Created < cutoff && v.Work.Task.IsCompleted)) _byRequestId.TryRemove(kv.Key, out _);
            }
        }

        private async Task<JsonObject> ToolsCall(JsonObject prms)
        {
            var name = J.AsString(prms?["name"]);
            var args = prms?["arguments"] as JsonObject ?? new JsonObject();
            var tool = _registry.Find(name);
            if (tool == null)
                return ToolResult(new JsonObject { ["error"] = $"Unknown tool '{name}'." }, null, true);

            // detach arguments from the request tree so handlers can reuse nodes freely
            var argsCopy = (JsonObject)args.DeepClone();
            var requestId = tool.Mode == ToolMode.Read ? null : Args.Str(argsCopy, "requestId");
            PurgeRequestCache();

            RevitWorkItem work;
            bool reused = false;
            if (!string.IsNullOrWhiteSpace(requestId))
            {
                var key = name + "|" + requestId;
                bool created = false;
                var lazy = _byRequestId.GetOrAdd(key, _ => new Lazy<InFlight>(() =>
                {
                    created = true;
                    return new InFlight
                    {
                        Work = _dispatcher.Enqueue(app => ToolExecutor.Execute(app, tool, argsCopy, _handles, _settings, _registry)),
                        Created = DateTime.UtcNow
                    };
                }));
                work = lazy.Value.Work;
                reused = !created;
            }
            else
            {
                work = _dispatcher.Enqueue(app => ToolExecutor.Execute(app, tool, argsCopy, _handles, _settings, _registry));
            }

            var timeout = TimeSpan.FromSeconds(Math.Max(10, _settings.TimeoutSeconds));
            using (var delayCts = new CancellationTokenSource())
            {
                var done = await Task.WhenAny(work.Task, Task.Delay(timeout, delayCts.Token)).ConfigureAwait(false);
                delayCts.Cancel();
                if (done != work.Task)
                {
                    if (work.TryCancel())
                        return ToolResult(new JsonObject
                        {
                            ["error"] = $"Revit did not start the request within {timeout.TotalSeconds:0}s (busy or showing a modal dialog). " +
                                        "The request was cancelled and nothing was changed. You can retry."
                        }, null, true);
                    return ToolResult(new JsonObject
                    {
                        ["error"] = $"Revit is still executing this request after {timeout.TotalSeconds:0}s. It may still complete. " +
                                    (requestId != null
                                        ? "Retry with the same requestId to receive the result instead of executing it again."
                                        : "Query the model before retrying to avoid executing it twice (use requestId next time)."),
                        ["stillRunning"] = true
                    }, null, true);
                }
            }

            ToolCallResult r;
            try { r = (ToolCallResult)await work.Task.ConfigureAwait(false); }
            catch (Exception ex) { return ToolResult(new JsonObject { ["error"] = ToolExecutor.Unwrap(ex).Message }, null, true); }
            var warnings = r.Warnings;
            if (reused) warnings = new List<string>(warnings ?? new List<string>()) { "Result returned from an earlier call with the same requestId (not executed again)." };
            return ToolResult(r.Result, warnings, r.IsError);
        }

        private JsonObject ToolResult(JsonNode result, List<string> warnings, bool isError)
        {
            var text = J.Ser(result);
            int max = Math.Max(16, _settings.MaxResultKB) * 1024;
            bool truncated = text.Length > max;
            if (truncated)
                text = text.Substring(0, max) +
                       $"\n...[TRUNCATED: result was {text.Length / 1024} KB, limit {max / 1024} KB. Use limit/offset, fewer ids or fewer parameters.]";
            var content = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = text } };
            if (warnings != null && warnings.Count > 0)
                content.Add(new JsonObject { ["type"] = "text", ["text"] = "Revit warnings:\n- " + string.Join("\n- ", warnings.Distinct().Take(100)) });
            var o = new JsonObject { ["content"] = content, ["isError"] = isError };
            if (!truncated && !isError && result is JsonObject obj) o["structuredContent"] = obj.DeepClone();
            return o;
        }

        private static JsonObject RpcError(JsonNode id, int code, string message) => new JsonObject
        {
            ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JsonObject { ["code"] = code, ["message"] = message }
        };

        private static void Write(HttpListenerResponse res, int status, JsonNode body)
        {
            try
            {
                var bytes = Encoding.UTF8.GetBytes(J.Ser(body));
                res.StatusCode = status;
                res.ContentType = "application/json; charset=utf-8";
                res.ContentLength64 = bytes.Length;
                res.OutputStream.Write(bytes, 0, bytes.Length);
            }
            catch (Exception ex) { Logger.Info("Client disconnected before the response was sent: " + ex.Message); }
            finally { try { res.Close(); } catch { } }
        }
    }
}
