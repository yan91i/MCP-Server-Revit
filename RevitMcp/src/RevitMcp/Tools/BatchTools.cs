using System;
using System.Linq;
using System.Text.Json.Nodes;
using Autodesk.Revit.DB;
using RevitMcp.Core;
using RevitMcp.Mcp;

namespace RevitMcp.Tools
{
    public static class BatchTools
    {
        public static void Register(ToolRegistry r)
        {
            r.Add("tools_batch", "Batch",
                "Run several tools in sequence inside one TransactionGroup, so the whole batch is a single Undo step. " +
                "atomic=true (default) rolls everything back if any step fails. Allowed: read and model-editing tools, api_* and csharp_execute. " +
                "Not allowed: doc_open/close/save/sync, exports and tools_batch itself (they cannot run inside a TransactionGroup or cannot be undone).",
                S.Obj(S.P("steps", S.Arr(S.Obj(S.P("tool", S.Str("Tool name"), true), S.P("arguments", S.ObjAny("Tool arguments"))), "Steps"), true),
                      S.P("name", S.Str("Undo name (default 'MCP batch')")),
                      S.P("atomic", S.Bool("Roll back everything on first failure (default true)"))),
                (c, a) =>
                {
                    var doc = c.Doc;
                    var steps = (Args.Get(a, "steps") as JsonArray ?? throw new McpToolException("'steps' is required.")).OfType<JsonObject>().ToList();
                    if (steps.Count == 0) throw new McpToolException("'steps' is empty.");

                    // Validate every step before touching the model.
                    foreach (var s in steps)
                    {
                        var name = Args.ReqStr(s, "tool");
                        var tool = c.Registry.Find(name) ?? throw new McpToolException($"Unknown tool '{name}'.");
                        if (tool.Name == "tools_batch") throw new McpToolException("Nested batches are not allowed.");
                        if (!tool.AllowInBatch) throw new McpToolException($"'{name}' cannot run inside tools_batch. Call it separately.");
                        if (Args.Has(Args.Get(s, "arguments") as JsonObject, "document"))
                            throw new McpToolException("Steps cannot set 'document'; set it on tools_batch instead.");
                    }

                    bool atomic = Args.Bool(a, "atomic", true);
                    var results = new JsonArray();
                    bool failed = false;
                    using (var tg = new TransactionGroup(doc, Args.Str(a, "name", "MCP batch")))
                    {
                        tg.Start();
                        try
                        {
                            for (int i = 0; i < steps.Count; i++)
                            {
                                var name = Args.ReqStr(steps[i], "tool");
                                var tool = c.Registry.Find(name);
                                var stepArgs = (Args.Get(steps[i], "arguments") as JsonObject)?.DeepClone() as JsonObject ?? new JsonObject();
                                try
                                {
                                    var res = ToolExecutor.Run(c, tool, stepArgs);
                                    results.Add(new JsonObject { ["step"] = i, ["tool"] = name, ["ok"] = true, ["result"] = res?.Parent == null ? res : res.DeepClone() });
                                }
                                catch (Exception ex)
                                {
                                    failed = true;
                                    results.Add(new JsonObject { ["step"] = i, ["tool"] = name, ["ok"] = false, ["error"] = ToolExecutor.Unwrap(ex).Message });
                                    if (atomic) break;
                                }
                            }
                        }
                        finally
                        {
                            if (tg.HasStarted() && !tg.HasEnded())
                            {
                                if (failed && atomic) tg.RollBack(); else tg.Assimilate();
                            }
                        }
                    }
                    return new JsonObject { ["committed"] = !(failed && atomic), ["results"] = results };
                }, ToolMode.Manual, allowInBatch: false);
        }
    }
}
