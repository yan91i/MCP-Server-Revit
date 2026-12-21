using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevitMcp.Core;
using RevitMcp.Mcp;
using RevitApplication = Autodesk.Revit.ApplicationServices.Application;

namespace RevitMcp.Tools
{
    /// <summary>Globals available inside csharp_execute scripts.</summary>
    public sealed class ScriptGlobals
    {
        public UIApplication uiapp { get; set; }
        public UIDocument uidoc { get; set; }
        public Document doc { get; set; }
        public RevitApplication app { get; set; }
        /// <summary>Dictionary kept between script calls for the same document (cleared when it closes).</summary>
        public Dictionary<string, object> vars { get; set; }
        public List<string> output { get; } = new List<string>();
        public void Print(object o) => output.Add(o?.ToString() ?? "null");
        public double Mm(double mm) => UnitUtils.ConvertToInternalUnits(mm, UnitTypeId.Millimeters);
        public double ToMm(double ft) => UnitUtils.ConvertFromInternalUnits(ft, UnitTypeId.Millimeters);
    }

    /// <summary>
    /// csharp_execute registration. This class does not reference Roslyn types, so loading it never loads
    /// Microsoft.CodeAnalysis; only ScriptEngine does, and only when a script is actually executed.
    /// </summary>
    public static class ScriptTools
    {
        private static readonly Dictionary<string, Dictionary<string, object>> VarsByDoc = new Dictionary<string, Dictionary<string, object>>();
        private static readonly Regex AwaitPattern = new Regex(@"\bawait\b", RegexOptions.Compiled);

        private static string DocKey(Document d) => d == null ? "(none)" : (string.IsNullOrEmpty(d.PathName) ? d.Title : d.PathName);

        public static void OnDocumentClosing(Document d)
        {
            try { VarsByDoc.Remove(DocKey(d)); } catch { }
        }

        public static void Register(ToolRegistry r)
        {
            r.Add("csharp_execute", "Scripting",
                "Compile and run C# against the full Revit 2026 API (Roslyn script, NOT sandboxed). Globals: uiapp, uidoc, doc, app, vars (per-document dictionary), Print(obj), Mm(mm)->feet, ToMm(feet). " +
                "The value of the last expression (or 'return x;') is returned as JSON. 'await' is not allowed (the script runs on the Revit UI thread). " +
                "Set 'transaction' to wrap the script in a Transaction; otherwise create your own. " +
                "Example: return new FilteredElementCollector(doc).OfClass(typeof(Wall)).Count();",
                S.Obj(S.P("code", S.Str("C# script body"), true),
                      S.P("transaction", S.Str("Optional transaction name; when set the script runs inside a Transaction"))),
                (c, a) =>
                {
                    var code = Args.ReqStr(a, "code");
                    if (AwaitPattern.IsMatch(code))
                        throw new McpToolException("'await' is not supported: scripts run synchronously on the Revit UI thread.");
                    Document doc = null;
                    try { doc = c.Doc; } catch { /* no document open - allowed */ }
                    var key = DocKey(doc);
                    if (!VarsByDoc.TryGetValue(key, out var vars)) VarsByDoc[key] = vars = new Dictionary<string, object>();
                    var g = new ScriptGlobals { uiapp = c.UiApp, uidoc = c.UiDoc, app = c.App, doc = doc, vars = vars };

                    var txName = Args.Str(a, "transaction");
                    object result = string.IsNullOrWhiteSpace(txName)
                        ? ScriptEngine.Run(code, g)
                        : Tx.Run<object>(c.Doc, txName, c, () => ScriptEngine.Run(code, g));
                    return new JsonObject
                    {
                        ["result"] = JsonOut.From(result, c),
                        ["output"] = J.Strs(g.output)
                    };
                }, ToolMode.Manual, allowInBatch: true);
        }
    }

    /// <summary>Roslyn-backed compiler with a small cache (compiled scripts cannot be unloaded, so identical code is reused).</summary>
    internal static class ScriptEngine
    {
        private const int MaxCache = 50;
        private static Microsoft.CodeAnalysis.Scripting.ScriptOptions _options;
        private static readonly Dictionary<string, Microsoft.CodeAnalysis.Scripting.ScriptRunner<object>> Cache =
            new Dictionary<string, Microsoft.CodeAnalysis.Scripting.ScriptRunner<object>>();
        private static readonly Queue<string> CacheOrder = new Queue<string>();

        private static Microsoft.CodeAnalysis.Scripting.ScriptOptions Options()
        {
            if (_options != null) return _options;
            var refs = new List<Microsoft.CodeAnalysis.MetadataReference>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void AddPath(string p)
            {
                if (string.IsNullOrEmpty(p) || !File.Exists(p)) return;
                if (!seen.Add(Path.GetFileName(p))) return;
                try { refs.Add(Microsoft.CodeAnalysis.MetadataReference.CreateFromFile(p)); } catch { }
            }
            var tpa = AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string;
            if (tpa != null) foreach (var p in tpa.Split(Path.PathSeparator)) AddPath(p);
            AddPath(typeof(object).Assembly.Location);
            AddPath(typeof(Enumerable).Assembly.Location);
            AddPath(typeof(JsonNode).Assembly.Location);
            AddPath(typeof(Document).Assembly.Location);        // RevitAPI.dll
            AddPath(typeof(UIApplication).Assembly.Location);   // RevitAPIUI.dll
            AddPath(typeof(ScriptGlobals).Assembly.Location);   // this add-in
            _options = Microsoft.CodeAnalysis.Scripting.ScriptOptions.Default
                .WithReferences(refs)
                .WithImports("System", "System.Linq", "System.Text", "System.Collections.Generic", "System.IO",
                    "Autodesk.Revit.DB", "Autodesk.Revit.UI", "Autodesk.Revit.UI.Selection",
                    "Autodesk.Revit.DB.Architecture", "Autodesk.Revit.DB.Structure", "Autodesk.Revit.DB.Mechanical",
                    "Autodesk.Revit.DB.Plumbing", "Autodesk.Revit.DB.Electrical", "Autodesk.Revit.DB.ExtensibleStorage")
                .WithOptimizationLevel(Microsoft.CodeAnalysis.OptimizationLevel.Release)
                .WithAllowUnsafe(false);
            return _options;
        }

        private static string Hash(string code)
        {
            using (var sha = SHA256.Create())
                return Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(code)));
        }

        public static object Run(string code, ScriptGlobals globals)
        {
            var key = Hash(code);
            if (!Cache.TryGetValue(key, out var runner))
            {
                var script = Microsoft.CodeAnalysis.CSharp.Scripting.CSharpScript.Create<object>(code, Options(), typeof(ScriptGlobals));
                var errors = script.Compile().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToList();
                if (errors.Count > 0)
                    throw new McpToolException("Compilation failed:\n" + string.Join("\n", errors.Take(20).Select(d => d.ToString())));
                runner = script.CreateDelegate();
                Cache[key] = runner;
                CacheOrder.Enqueue(key);
                while (CacheOrder.Count > MaxCache) Cache.Remove(CacheOrder.Dequeue());
            }
            // Runs synchronously: without 'await' the returned task is already completed.
            return runner(globals).GetAwaiter().GetResult();
        }
    }
}
