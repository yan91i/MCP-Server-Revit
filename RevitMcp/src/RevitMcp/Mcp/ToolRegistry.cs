using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Autodesk.Revit.UI;
using RevitMcp.Core;
using RevitMcp.Tools;

namespace RevitMcp.Mcp
{
    public delegate JsonNode ToolHandler(ToolContext ctx, JsonObject args);

    public enum ToolMode
    {
        /// <summary>Read-only. No transaction.</summary>
        Read,
        /// <summary>Modifies the model. Wrapped automatically in a Transaction.</summary>
        Write,
        /// <summary>Has side effects but manages its own transactions (save, sync, export, reflection, scripts).</summary>
        Manual
    }

    public sealed class McpTool
    {
        public string Name { get; set; }
        public string Category { get; set; }
        public string Description { get; set; }
        public JsonObject InputSchema { get; set; }
        public ToolHandler Handler { get; set; }
        public ToolMode Mode { get; set; }
        public bool Destructive { get; set; }
        /// <summary>May run inside tools_batch (a TransactionGroup). False for save/sync/open/close/export.</summary>
        public bool AllowInBatch { get; set; }

        public JsonObject ToJson()
        {
            return new JsonObject
            {
                ["name"] = Name,
                ["title"] = Name,
                ["description"] = $"[{Category}] {Description}",
                ["inputSchema"] = InputSchema.DeepClone(),
                ["annotations"] = new JsonObject
                {
                    ["readOnlyHint"] = Mode == ToolMode.Read,
                    ["destructiveHint"] = Destructive,
                    ["idempotentHint"] = Mode == ToolMode.Read,
                    ["openWorldHint"] = false
                }
            };
        }
    }

    public sealed class ToolRegistry
    {
        private readonly Dictionary<string, McpTool> _tools = new Dictionary<string, McpTool>(StringComparer.Ordinal);

        public IReadOnlyCollection<McpTool> All => _tools.Values;
        public McpTool Find(string name) => name != null && _tools.TryGetValue(name, out var t) ? t : null;
        /// <summary>Modules that were skipped (disabled in settings) or failed to register.</summary>
        public List<string> Notes { get; } = new List<string>();

        public void Add(string name, string category, string description, JsonObject schema, ToolHandler handler,
                        ToolMode mode = ToolMode.Read, bool destructive = false, bool? allowInBatch = null)
        {
            schema = schema ?? S.Obj();
            if (!(schema["properties"] is JsonObject props)) { props = new JsonObject(); schema["properties"] = props; }
            if (!props.ContainsKey("document"))
                props["document"] = S.Str("Optional: title or full path of an open document to target. Default = active document.");
            if (mode != ToolMode.Read && !props.ContainsKey("requestId"))
                props["requestId"] = S.Str("Optional idempotency key. When retrying after a timeout, send the same value so the call is not executed twice.");
            _tools[name] = new McpTool
            {
                Name = name, Category = category, Description = description, InputSchema = schema,
                Handler = handler, Mode = mode, Destructive = destructive,
                AllowInBatch = allowInBatch ?? mode != ToolMode.Manual
            };
        }

        /// <summary>Never throws: a failing module is skipped and recorded in Notes and in 'errors'.</summary>
        public static ToolRegistry CreateDefault(McpSettings settings, List<string> errors)
        {
            var r = new ToolRegistry();
            void Module(string name, Action<ToolRegistry> register)
            {
                try { register(r); }
                catch (Exception ex)
                {
                    var msg = $"Tool module '{name}' failed to load: {ToolExecutor.Unwrap(ex).Message}";
                    Logger.Error(msg, ex);
                    r.Notes.Add(msg);
                    errors?.Add(msg);
                }
            }
            Module("Document", DocumentTools.Register);
            Module("Query", QueryTools.Register);
            Module("Parameters", ParameterTools.Register);
            Module("Modify", ModifyTools.Register);
            Module("Create", CreateTools.Register);
            Module("Views", ViewTools.Register);
            Module("Sheets & Schedules", SheetScheduleTools.Register);
            Module("Project", ProjectTools.Register);
            Module("Export", ExportTools.Register);
            Module("Analysis", AnalysisTools.Register);
            if (settings.EnableReflectionApi) Module("API (reflection)", ReflectionTools.Register);
            else r.Notes.Add("API (reflection) tools are disabled (EnableReflectionApi = false).");
            if (settings.EnableCSharpScript) Module("Scripting", ScriptTools.Register);
            else r.Notes.Add("csharp_execute is disabled (EnableCSharpScript = false).");
            Module("Batch", BatchTools.Register);
            Logger.Info($"Registered {r.All.Count} tools");
            return r;
        }
    }

    public sealed class ToolCallResult
    {
        public JsonNode Result; public List<string> Warnings; public bool IsError;
    }

    public static class ToolExecutor
    {
        /// <summary>Executes on the Revit API thread.</summary>
        public static ToolCallResult Execute(UIApplication uiapp, McpTool tool, JsonObject args, HandleStore handles,
                                             McpSettings settings, ToolRegistry registry)
        {
            var ctx = new ToolContext(uiapp, handles, settings, registry);
            try
            {
                ctx.SetTarget(Args.Str(args, "document"));
                var result = Run(ctx, tool, args);
                return new ToolCallResult { Result = result, Warnings = ctx.Warnings, IsError = false };
            }
            catch (Exception ex)
            {
                var e = Unwrap(ex);
                Logger.Error($"Tool '{tool.Name}' failed", e);
                var err = new JsonObject { ["error"] = e.Message, ["exceptionType"] = e.GetType().FullName };
                if (e.InnerException != null) err["inner"] = e.InnerException.Message;
                return new ToolCallResult { Result = err, Warnings = ctx.Warnings, IsError = true };
            }
        }

        internal static JsonNode Run(ToolContext ctx, McpTool tool, JsonObject args)
        {
            args = args ?? new JsonObject();
            if (tool.Mode == ToolMode.Write)
                return Tx.Run(ctx.Doc, "MCP: " + tool.Name, ctx, () => tool.Handler(ctx, args));
            return tool.Handler(ctx, args);
        }

        public static Exception Unwrap(Exception ex)
        {
            while ((ex is System.Reflection.TargetInvocationException || ex is AggregateException) && ex.InnerException != null)
                ex = ex.InnerException;
            return ex;
        }
    }
}
