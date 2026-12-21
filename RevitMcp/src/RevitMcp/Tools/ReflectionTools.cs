using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;
using Autodesk.Revit.DB;
using RevitMcp.Core;
using RevitMcp.Mcp;

namespace RevitMcp.Tools
{
    /// <summary>
    /// Generic access to the Revit API (RevitAPI*.dll / RevitAPIUI.dll) through reflection: every public Revit class,
    /// constructor, method, property, field and enum is reachable. Sandboxed by ApiGuard - no access to other .NET types.
    /// </summary>
    public static class ReflectionTools
    {
        private static (object target, Type type) ResolveTarget(ToolContext c, JsonObject a)
        {
            var t = Args.Get(a, "target");
            if (t != null)
            {
                var obj = c.ResolveValue(t) ?? throw new McpToolException("Target resolved to null.");
                ApiGuard.EnsureType(obj.GetType(), "target");
                return (obj, obj.GetType());
            }
            var tn = Args.Str(a, "typeName");
            if (!string.IsNullOrWhiteSpace(tn))
                return (null, ReflectionHelper.ResolveType(tn) ?? throw new McpToolException($"Unknown or blocked type '{tn}'. Use api_search_types."));
            throw new McpToolException("Provide 'target' (\"$doc\", \"$h12\", element id...) or 'typeName' for static members.");
        }

        /// <summary>Run the body; if Revit says a transaction is required, retry inside one (or always use one if requested).</summary>
        private static T WithOptionalTx<T>(ToolContext c, JsonObject a, string defaultName, Func<T> body)
        {
            var tx = Args.Get(a, "transaction");
            string name = null;
            if (tx is JsonValue v)
            {
                if (v.TryGetValue<bool>(out var b)) name = b ? defaultName : null;
                else name = J.AsString(v);
            }
            if (!string.IsNullOrWhiteSpace(name)) return Tx.Run(c.Doc, name, c, body);
            try { return body(); }
            catch (Exception ex) when (ToolExecutor.Unwrap(ex) is Autodesk.Revit.Exceptions.ModificationOutsideTransactionException)
            {
                c.Warnings.Add("Call required a transaction - it was retried automatically inside one.");
                return Tx.Run(c.Doc, defaultName, c, body);
            }
        }

        private static string Kind(Type t) =>
            t.IsEnum ? "enum" : t.IsInterface ? "interface" : t.IsValueType ? "struct" :
            typeof(Delegate).IsAssignableFrom(t) ? "delegate" : t.IsAbstract && t.IsSealed ? "static class" : "class";

        private static IEnumerable<string> BaseChain(Type t)
        {
            for (var b = t.BaseType; b != null && b != typeof(object); b = b.BaseType) yield return b.FullName;
        }

        private static IEnumerable<string> SplitPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) yield break;
            int depth = 0, start = 0;
            for (int i = 0; i < path.Length; i++)
            {
                if (path[i] == '(' || path[i] == '[') depth++;
                else if (path[i] == ')' || path[i] == ']') depth--;
                else if (path[i] == '.' && depth == 0) { yield return path.Substring(start, i - start); start = i + 1; }
            }
            yield return path.Substring(start);
        }

        public static void Register(ToolRegistry r)
        {
            const string C = "API (reflection)";
            JsonObject TxSchema() => S.Any("Transaction control: true or a name = run inside a Transaction; omitted = none, but auto-retried in a transaction if Revit requires one.");

            r.Add("api_search_types", C, "Search all public Revit API types (classes, enums, interfaces) by name/namespace/base type.",
                S.Obj(S.P("query", S.Str("Substring of the type name (case-insensitive)")),
                      S.P("namespace", S.Str("Namespace filter, e.g. Autodesk.Revit.DB.Mechanical")),
                      S.P("kind", S.Str("Kind filter", "class", "enum", "interface", "struct", "static class")),
                      S.P("baseType", S.Str("Only types deriving from this type, e.g. Element, MEPCurve")),
                      S.P("limit", S.Int("Max results (default 100)"))),
                (c, a) =>
                {
                    var q = Args.Str(a, "query"); var ns = Args.Str(a, "namespace"); var kind = Args.Str(a, "kind");
                    Type bt = null; var btName = Args.Str(a, "baseType");
                    if (btName != null) bt = ReflectionHelper.ResolveType(btName) ?? throw new McpToolException("Unknown base type " + btName);
                    var list = ReflectionHelper.AllApiTypes()
                        .Where(t => q == null || t.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                        .Where(t => ns == null || string.Equals(t.Namespace, ns, StringComparison.OrdinalIgnoreCase))
                        .Where(t => kind == null || Kind(t) == kind)
                        .Where(t => bt == null || (bt.IsAssignableFrom(t) && t != bt))
                        .OrderBy(t => t.Name.Length).ThenBy(t => t.FullName).ToList();
                    var arr = new JsonArray();
                    foreach (var t in list.Take(Args.Int(a, "limit", 100)))
                        arr.Add(new JsonObject { ["fullName"] = t.FullName, ["kind"] = Kind(t), ["baseType"] = t.BaseType?.Name });
                    return new JsonObject { ["total"] = list.Count, ["types"] = arr };
                });

            r.Add("api_describe_type", C, "Describe a Revit API type: constructors, methods (signatures), properties (get/set, static), fields and enum values.",
                S.Obj(S.P("typeName", S.Str("Type name, e.g. Wall, Autodesk.Revit.DB.Mechanical.Duct, BuiltInParameter"), true),
                      S.P("filter", S.Str("Only members whose name contains this")),
                      S.P("declaredOnly", S.Bool("Only members declared on this type, not inherited (default false)")),
                      S.P("limit", S.Int("Max members per section (default 300)"))),
                (c, a) =>
                {
                    var tn = Args.ReqStr(a, "typeName");
                    var t = ReflectionHelper.ResolveType(tn) ?? throw new McpToolException($"Unknown or blocked type '{tn}'.");
                    var f = Args.Str(a, "filter");
                    int limit = Args.Int(a, "limit", 300);
                    var flags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static;
                    if (Args.Bool(a, "declaredOnly", false)) flags |= BindingFlags.DeclaredOnly; else flags |= BindingFlags.FlattenHierarchy;
                    bool M(string n) => f == null || n.IndexOf(f, StringComparison.OrdinalIgnoreCase) >= 0;

                    var o = new JsonObject
                    {
                        ["fullName"] = t.FullName, ["kind"] = Kind(t), ["assembly"] = t.Assembly.GetName().Name,
                        ["baseTypes"] = J.Strs(BaseChain(t)),
                        ["interfaces"] = J.Strs(t.GetInterfaces().Select(ReflectionHelper.FriendlyName))
                    };
                    if (t.IsEnum)
                    {
                        var names = Enum.GetNames(t).Where(M).ToList();
                        o["enumValueCount"] = names.Count;
                        o["enumValues"] = J.Strs(names.Take(Math.Max(limit, 1000)));
                        return o;
                    }
                    o["constructors"] = J.Strs(t.GetConstructors().Select(ReflectionHelper.Signature).Take(limit));
                    o["properties"] = new JsonArray(t.GetProperties(flags).Where(p => M(p.Name) && ApiGuard.IsAllowedMember(p)).OrderBy(p => p.Name).Take(limit)
                        .Select(p => (JsonNode)new JsonObject
                        {
                            ["name"] = p.Name,
                            ["type"] = ReflectionHelper.FriendlyName(p.PropertyType),
                            ["get"] = p.GetGetMethod() != null,
                            ["set"] = p.GetSetMethod() != null,
                            ["static"] = (p.GetGetMethod() ?? p.GetSetMethod())?.IsStatic ?? false,
                            ["indexer"] = p.GetIndexParameters().Length > 0
                        }).ToArray());
                    o["methods"] = J.Strs(t.GetMethods(flags).Where(m => !m.IsSpecialName && M(m.Name) && ApiGuard.IsAllowedMember(m))
                        .OrderBy(m => m.Name).Select(ReflectionHelper.Signature).Take(limit));
                    o["fields"] = J.Strs(t.GetFields(flags).Where(x => M(x.Name)).Select(x => (x.IsStatic ? "static " : "") + ReflectionHelper.FriendlyName(x.FieldType) + " " + x.Name).Take(limit));
                    o["events"] = J.Strs(t.GetEvents().Where(e => M(e.Name)).Select(e => e.Name).Take(limit));
                    return o;
                });

            r.Add("api_get", C, "Read a property/field (or zero-arg method with '()') from an object or static type. 'path' may be dotted, e.g. \"ActiveView.Name\", \"Settings.Categories\", \"GetWorksetTable().GetActiveWorksetId()\", \"Items[0]\". Empty path returns the object itself. Values are in Revit internal units (feet, radians).",
                S.Obj(S.P("target", S.Any("Object: \"$doc\", \"$uidoc\", \"$app\", \"$uiapp\", \"$activeView\", \"$selection\", \"$create\", \"$h12\" or an element id")),
                      S.P("typeName", S.Str("Type for static members, e.g. UnitUtils, BuiltInCategory")),
                      S.P("path", S.Str("Member path"))),
                (c, a) =>
                {
                    var (target, type) = ResolveTarget(c, a);
                    var path = Args.Str(a, "path", "");
                    object cur = target; Type curType = type;
                    foreach (var seg in SplitPath(path))
                    {
                        cur = ReflectionHelper.GetMember(cur, curType, seg);
                        if (cur == null) break;
                        curType = cur.GetType();
                    }
                    return new JsonObject { ["value"] = JsonOut.From(cur, c), ["type"] = cur?.GetType().FullName, ["units"] = "internal (feet, radians)" };
                });

            r.Add("api_set", C, "Set a property or field on an object (or static). Value is converted from JSON (numbers in internal units; ElementId as integer; XYZ as [x,y,z] feet; enums by name; \"$hN\" handles).",
                S.Obj(S.P("target", S.Any("Object reference (see api_get)")), S.P("typeName", S.Str("Type for static members")),
                      S.P("member", S.Str("Property or field name"), true), S.P("value", S.Any("New value"), true),
                      S.P("transaction", TxSchema())),
                (c, a) =>
                {
                    var (target, type) = ResolveTarget(c, a);
                    var member = Args.ReqStr(a, "member");
                    var value = Args.Get(a, "value");
                    return WithOptionalTx<JsonNode>(c, a, "MCP: set " + member, () =>
                    {
                        var p = ReflectionHelper.FindProperty(type, member, target == null);
                        if (p != null)
                        {
                            ApiGuard.EnsureMember(p);
                            var setter = p.GetSetMethod() ?? throw new McpToolException($"Property '{member}' is read-only.");
                            ReflectionHelper.InvokeUnwrapped(setter, target, new[] { ReflectionHelper.Convert(value, p.PropertyType, c) });
                            object nv = null;
                            try { nv = p.GetGetMethod() != null ? p.GetValue(target) : null; } catch { }
                            return new JsonObject { ["ok"] = true, ["newValue"] = JsonOut.From(nv, c, 1) };
                        }
                        var f = ReflectionHelper.FindField(type, member, target == null) ?? throw new McpToolException($"No property/field '{member}' on {type.FullName}.");
                        ApiGuard.EnsureMember(f);
                        if (f.IsInitOnly || f.IsLiteral) throw new McpToolException($"Field '{member}' is read-only.");
                        f.SetValue(target, ReflectionHelper.Convert(value, f.FieldType, c));
                        return new JsonObject { ["ok"] = true };
                    });
                }, ToolMode.Manual, allowInBatch: true);

            r.Add("api_invoke", C,
                "Invoke any Revit API method (instance or static) with JSON arguments. Overloads are scored by argument compatibility; if several tie, pass argTypes. " +
                "Revit internal units (feet, radians). Elements: pass the element id. Examples: {target:\"$doc\", method:\"GetElement\", args:[12345]}; " +
                "{typeName:\"ElementTransformUtils\", method:\"MoveElements\", args:[\"$doc\", [1,2], [1,0,0]], transaction:true}; " +
                "{typeName:\"Wall\", method:\"Create\", args:[\"$doc\", \"$h5\", 339, 311, 10, 0, false, false], argTypes:[\"Document\",\"Curve\",\"ElementId\",\"ElementId\",\"double\",\"double\",\"bool\",\"bool\"], transaction:\"Create wall\"}. " +
                "Use api_construct + handles for complex arguments (Line, CurveLoop, options objects).",
                S.Obj(S.P("target", S.Any("Instance (see api_get); omit for static methods")),
                      S.P("typeName", S.Str("Type for static methods")),
                      S.P("method", S.Str("Method name"), true),
                      S.P("args", S.Arr(new JsonObject(), "Arguments in order")),
                      S.P("argTypes", S.StrArr("Optional exact parameter type names to choose an overload")),
                      S.P("genericArgs", S.StrArr("Type arguments for generic methods")),
                      S.P("transaction", TxSchema())),
                (c, a) =>
                {
                    var (target, type) = ResolveTarget(c, a);
                    var name = Args.ReqStr(a, "method");
                    var flags = BindingFlags.Public | (target == null ? BindingFlags.Static | BindingFlags.FlattenHierarchy : BindingFlags.Instance);
                    var methods = type.GetMethods(flags).Where(m => m.Name == name).ToList();
                    if (methods.Count == 0) methods = type.GetMethods(flags).Where(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase)).ToList();
                    if (methods.Count == 0 && target != null)
                        methods = type.GetInterfaces().SelectMany(i => i.GetMethods()).Where(m => m.Name == name).ToList();
                    if (methods.Count == 0)
                    {
                        var similar = type.GetMethods(flags).Select(m => m.Name).Distinct()
                            .Where(n => n.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf(n, StringComparison.OrdinalIgnoreCase) >= 0).Take(20);
                        throw new McpToolException($"No {(target == null ? "static" : "instance")} method '{name}' on {type.FullName}. Similar: {string.Join(", ", similar)}");
                    }
                    var gargs = Args.Strs(a, "genericArgs");
                    var cands = methods.Select(m =>
                    {
                        if (!m.IsGenericMethodDefinition) return (MethodBase)m;
                        if (gargs.Count != m.GetGenericArguments().Length) return null;
                        return m.MakeGenericMethod(gargs.Select(g => ReflectionHelper.ResolveType(g) ?? throw new McpToolException("Unknown or blocked type " + g)).ToArray());
                    }).Where(m => m != null).ToList();
                    var args = Args.Get(a, "args") as JsonArray;
                    var argTypes = Args.Strs(a, "argTypes");
                    return WithOptionalTx<JsonNode>(c, a, "MCP: " + name, () =>
                    {
                        var result = ReflectionHelper.InvokeBest(cands, target, args, argTypes, c, out var outs, out var sig);
                        var o = new JsonObject { ["signature"] = sig, ["result"] = JsonOut.From(result, c) };
                        if (outs != null) o["out"] = outs;
                        return o;
                    });
                }, ToolMode.Manual, allowInBatch: true);

            r.Add("api_construct", C, "Create a new instance of a Revit API type via its public constructor (e.g. XYZ, FilteredElementCollector, IFCExportOptions, OverrideGraphicSettings). Returns a handle.",
                S.Obj(S.P("typeName", S.Str("Type name"), true), S.P("args", S.Arr(new JsonObject(), "Constructor arguments")),
                      S.P("argTypes", S.StrArr("Exact parameter types to choose an overload"))),
                (c, a) =>
                {
                    var tn = Args.ReqStr(a, "typeName");
                    var t = ReflectionHelper.ResolveType(tn) ?? throw new McpToolException($"Unknown or blocked type '{tn}'.");
                    var ctors = t.GetConstructors().Cast<MethodBase>().ToList();
                    if (ctors.Count == 0) throw new McpToolException($"{t.FullName} has no public constructors - look for a static Create method (api_describe_type).");
                    var obj = ReflectionHelper.InvokeBest(ctors, null, Args.Get(a, "args") as JsonArray, Args.Strs(a, "argTypes"), c, out _, out var sig);
                    var handle = c.Handles.Add(obj);
                    return new JsonObject { ["handle"] = handle, ["signature"] = sig, ["value"] = JsonOut.From(obj, c, 1) };
                }, ToolMode.Manual, allowInBatch: true);

            r.Add("api_handles", C, "Manage object handles created by the API tools: list, release specific handles, or clear all.",
                S.Obj(S.P("action", S.Str("Action", "list", "release", "clear"), true), S.P("handles", S.StrArr("Handles to release")),
                      S.P("limit", S.Int("List limit (default 200)"))),
                (c, a) =>
                {
                    switch (Args.ReqStr(a, "action"))
                    {
                        case "release": return new JsonObject { ["released"] = c.Handles.Release(Args.Strs(a, "handles")) };
                        case "clear": return new JsonObject { ["cleared"] = c.Handles.Clear() };
                        default: return new JsonObject { ["count"] = c.Handles.Count, ["capacity"] = c.Handles.Capacity, ["handles"] = c.Handles.List(Args.Int(a, "limit", 200)) };
                    }
                });
        }
    }
}
