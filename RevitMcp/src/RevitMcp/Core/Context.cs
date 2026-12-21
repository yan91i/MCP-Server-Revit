using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevitMcp.Mcp;
using RevitApplication = Autodesk.Revit.ApplicationServices.Application;

namespace RevitMcp.Core
{
    /// <summary>
    /// Live API objects referenced by the client as "$h123". Least-recently-used entries are evicted one at a time
    /// (never a full wipe). Elements are not stored: they are referenced by element id instead.
    /// </summary>
    public sealed class HandleStore
    {
        private sealed class Entry { public string Id; public object Obj; }

        private readonly object _lock = new object();
        private readonly int _capacity;
        private readonly Dictionary<string, LinkedListNode<Entry>> _map = new Dictionary<string, LinkedListNode<Entry>>();
        private readonly LinkedList<Entry> _lru = new LinkedList<Entry>();
        private static readonly ConcurrentDictionary<Type, PropertyInfo> ValidProps = new ConcurrentDictionary<Type, PropertyInfo>();
        private long _next = 1;

        public HandleStore(int capacity) { _capacity = Math.Max(100, capacity); }

        public string Add(object o)
        {
            if (o == null) return null;
            lock (_lock)
            {
                var id = "$h" + (_next++);
                _map[id] = _lru.AddFirst(new Entry { Id = id, Obj = o });
                while (_map.Count > _capacity)
                {
                    var last = _lru.Last;
                    _lru.RemoveLast();
                    _map.Remove(last.Value.Id);
                }
                return id;
            }
        }

        public object Get(string id)
        {
            if (!id.StartsWith("$")) id = "$" + id;
            object obj;
            lock (_lock)
            {
                if (!_map.TryGetValue(id, out var node))
                    throw new McpToolException($"Unknown or expired handle '{id}'. Handles are evicted when more than {_capacity} exist, and cleared when Revit restarts.");
                _lru.Remove(node);
                _lru.AddFirst(node);
                obj = node.Value.Obj;
            }
            if (!IsValid(obj))
            {
                Release(new[] { id });
                throw new McpToolException($"Handle '{id}' refers to an object that is no longer valid (document closed, element deleted or undo).");
            }
            return obj;
        }

        private static bool IsValid(object o)
        {
            var p = ValidProps.GetOrAdd(o.GetType(), t =>
            {
                var pi = t.GetProperty("IsValidObject", BindingFlags.Public | BindingFlags.Instance);
                return pi != null && pi.PropertyType == typeof(bool) ? pi : null;
            });
            if (p == null) return true;
            try { return (bool)p.GetValue(o); } catch { return false; }
        }

        public int Release(IEnumerable<string> ids)
        {
            int n = 0;
            lock (_lock)
            {
                foreach (var raw in ids)
                {
                    var id = raw.StartsWith("$") ? raw : "$" + raw;
                    if (_map.TryGetValue(id, out var node)) { _lru.Remove(node); _map.Remove(id); n++; }
                }
            }
            return n;
        }

        public int Clear() { lock (_lock) { var n = _map.Count; _map.Clear(); _lru.Clear(); return n; } }

        public JsonArray List(int limit)
        {
            var a = new JsonArray();
            lock (_lock)
            {
                foreach (var e in _lru.Take(limit))
                {
                    string text;
                    try { text = e.Obj.ToString(); } catch { text = null; }
                    a.Add(new JsonObject { ["handle"] = e.Id, ["type"] = e.Obj.GetType().FullName, ["text"] = text });
                }
            }
            return a;
        }

        public int Count { get { lock (_lock) return _map.Count; } }
        public int Capacity => _capacity;
    }

    /// <summary>Per-call context. Always used on the Revit API thread.</summary>
    public sealed class ToolContext
    {
        public UIApplication UiApp { get; }
        public HandleStore Handles { get; }
        public McpSettings Settings { get; }
        public ToolRegistry Registry { get; }
        public List<string> Warnings { get; } = new List<string>();
        private Document _target;

        public ToolContext(UIApplication uiapp, HandleStore handles, McpSettings settings, ToolRegistry registry)
        {
            UiApp = uiapp; Handles = handles; Settings = settings; Registry = registry;
        }

        public RevitApplication App => UiApp.Application;
        public UIDocument UiDoc => UiApp.ActiveUIDocument;
        public bool IsTargetingActiveDocument => _target == null || (UiDoc != null && _target.Equals(UiDoc.Document));

        public Document Doc
        {
            get
            {
                if (_target != null) return _target;
                var d = UiApp.ActiveUIDocument?.Document;
                if (d == null) throw new McpToolException("No active document. Open a model in Revit first.");
                return d;
            }
        }

        /// <summary>Select an open document by title or path (from the optional "document" argument).</summary>
        public void SetTarget(string titleOrPath)
        {
            if (string.IsNullOrWhiteSpace(titleOrPath)) return;
            foreach (Document d in App.Documents)
            {
                if (string.Equals(d.Title, titleOrPath, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(d.PathName, titleOrPath, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(System.IO.Path.GetFileNameWithoutExtension(d.PathName ?? ""), titleOrPath, StringComparison.OrdinalIgnoreCase))
                { _target = d; return; }
            }
            throw new McpToolException($"No open document matches '{titleOrPath}'.");
        }

        /// <summary>UI-bound tools (selection, view activation, zoom) only work on the active document.</summary>
        public UIDocument RequireActiveUiDoc()
        {
            var ui = UiDoc ?? throw new McpToolException("No active UI document.");
            if (!IsTargetingActiveDocument)
                throw new McpToolException("This tool works on the active document only. Remove the 'document' argument or activate that document first.");
            return ui;
        }

        /// <summary>Resolve "$doc", "$uidoc", "$app", "$uiapp", "$activeView", "$selection", "$create", "$appCreate" or "$hN".</summary>
        public object ResolveRef(string s)
        {
            switch (s.ToLowerInvariant())
            {
                case "$doc": return Doc;
                case "$uidoc": return RequireActiveUiDoc();
                case "$app": return App;
                case "$uiapp": return UiApp;
                case "$activeview": return Doc.ActiveView ?? throw new McpToolException($"Document '{Doc.Title}' has no active view (it is not open in the UI).");
                case "$selection": return RequireActiveUiDoc().Selection;
                case "$create": return Doc.Create;
                case "$appcreate": return App.Create;
                default: return Handles.Get(s);
            }
        }

        /// <summary>Resolve a JSON reference: "$ref" string, element id number, {"$handle":..} or {"elementId":..}.</summary>
        public object ResolveValue(JsonNode n)
        {
            if (n == null) return null;
            if (n is JsonValue v && v.TryGetValue<string>(out var s))
            {
                if (s.StartsWith("$")) return ResolveRef(s);
                if (long.TryParse(s, out var l)) return GetElement(new ElementId(l));
                throw new McpToolException($"Cannot resolve '{s}'. Use \"$doc\", \"$h12\" or an element id.");
            }
            if (J.IsNumber(n)) return GetElement(new ElementId(J.ToLong(n)));
            if (n is JsonObject o)
            {
                if (o["$handle"] != null) return ResolveRef(J.AsString(o["$handle"]));
                if (o["elementId"] != null) return GetElement(new ElementId(J.ToLong(o["elementId"])));
                if (o["id"] != null) return GetElement(new ElementId(J.ToLong(o["id"])));
            }
            throw new McpToolException("Cannot resolve reference: " + n.ToJsonString(J.Opts));
        }

        public Element GetElement(ElementId id) =>
            Doc.GetElement(id) ?? throw new McpToolException($"Element {id.Value} not found in '{Doc.Title}'.");

        public T GetElement<T>(ElementId id) where T : Element =>
            GetElement(id) as T ?? throw new McpToolException($"Element {id.Value} is not a {typeof(T).Name}.");
    }

    /// <summary>Collects (and optionally deletes) warnings; rolls back on errors instead of showing dialogs.</summary>
    public sealed class FailureCollector : IFailuresPreprocessor
    {
        private readonly List<string> _warnings;
        private readonly bool _swallow;
        public List<string> Errors { get; } = new List<string>();

        public FailureCollector(List<string> warnings, bool swallow) { _warnings = warnings; _swallow = swallow; }

        public FailureProcessingResult PreprocessFailures(FailuresAccessor fa)
        {
            bool hasError = false;
            foreach (var f in fa.GetFailureMessages())
            {
                var text = f.GetDescriptionText();
                var ids = f.GetFailingElementIds();
                if (ids != null && ids.Count > 0) text += " [elements: " + string.Join(",", ids.Select(i => i.Value)) + "]";
                if (f.GetSeverity() == FailureSeverity.Warning)
                {
                    _warnings.Add(text);
                    if (_swallow) fa.DeleteWarning(f);
                }
                else { hasError = true; Errors.Add(text); }
            }
            return hasError ? FailureProcessingResult.ProceedWithRollBack : FailureProcessingResult.Continue;
        }
    }

    public static class Tx
    {
        public static T Run<T>(Document doc, string name, ToolContext ctx, Func<T> body)
        {
            if (doc.IsModifiable)
            {
                // Already inside a transaction (script or nested call): the outer transaction owns failure handling.
                ctx.Warnings.Add($"'{name}' ran inside an existing transaction; its warnings are handled by the outer transaction.");
                return body();
            }
            if (doc.IsReadOnly) throw new McpToolException($"Document '{doc.Title}' is read-only.");
            using (var t = new Transaction(doc, name))
            {
                var collector = new FailureCollector(ctx.Warnings, ctx.Settings.SwallowWarnings);
                var opts = t.GetFailureHandlingOptions();
                opts.SetFailuresPreprocessor(collector);
                opts.SetClearAfterRollback(true);
                t.SetFailureHandlingOptions(opts);
                t.Start();
                try
                {
                    var result = body();
                    var status = t.Commit();
                    if (status != TransactionStatus.Committed)
                        throw new McpToolException($"Transaction '{name}' was not committed ({status}). " +
                                                   string.Join(" | ", collector.Errors));
                    return result;
                }
                catch
                {
                    if (t.HasStarted() && !t.HasEnded()) t.RollBack();
                    throw;
                }
            }
        }
    }
}
