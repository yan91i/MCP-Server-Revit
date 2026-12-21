using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using Autodesk.Revit.DB;

namespace RevitMcp.Core
{
    /// <summary>Type resolution, member discovery and JSON &lt;-&gt; .NET conversion for the generic API tools (sandboxed by ApiGuard).</summary>
    public static class ReflectionHelper
    {
        /// <summary>Revit namespaces searched for short type names. (No "System" namespaces: see ApiGuard.)</summary>
        public static readonly string[] DefaultNamespaces =
        {
            "Autodesk.Revit.DB", "Autodesk.Revit.UI", "Autodesk.Revit.ApplicationServices", "Autodesk.Revit.Creation",
            "Autodesk.Revit.DB.Architecture", "Autodesk.Revit.DB.Structure", "Autodesk.Revit.DB.Mechanical",
            "Autodesk.Revit.DB.Plumbing", "Autodesk.Revit.DB.Electrical", "Autodesk.Revit.DB.Analysis",
            "Autodesk.Revit.DB.ExtensibleStorage", "Autodesk.Revit.DB.Visual", "Autodesk.Revit.DB.IFC",
            "Autodesk.Revit.DB.Events", "Autodesk.Revit.DB.Fabrication", "Autodesk.Revit.DB.Steel",
            "Autodesk.Revit.DB.Lighting", "Autodesk.Revit.DB.PointClouds", "Autodesk.Revit.DB.ExternalService",
            "Autodesk.Revit.DB.DirectContext3D", "Autodesk.Revit.UI.Selection", "Autodesk.Revit.UI.Events",
            "Autodesk.Revit.Exceptions"
        };

        private static readonly Dictionary<string, Type> SystemTypeNames = BuildSystemNames();
        private static readonly ConcurrentDictionary<string, Type> Cache = new ConcurrentDictionary<string, Type>(StringComparer.OrdinalIgnoreCase);
        private static List<Type> _allTypes;

        private static Dictionary<string, Type> BuildSystemNames()
        {
            var d = new Dictionary<string, Type>(StringComparer.OrdinalIgnoreCase);
            foreach (var t in ApiGuard.AllowedSystemTypes.Concat(ApiGuard.AllowedGenericDefinitions))
            {
                d[t.Name] = t;
                d[t.FullName] = t;
            }
            d["string"] = typeof(string); d["int"] = typeof(int); d["long"] = typeof(long); d["double"] = typeof(double);
            d["float"] = typeof(float); d["bool"] = typeof(bool); d["object"] = typeof(object); d["byte"] = typeof(byte);
            d["short"] = typeof(short); d["decimal"] = typeof(decimal);
            return d;
        }

        public static IEnumerable<Assembly> ApiAssemblies() =>
            AppDomain.CurrentDomain.GetAssemblies().Where(a => !a.IsDynamic && ApiGuard.IsRevitAssembly(a));

        public static List<Type> AllApiTypes()
        {
            if (_allTypes != null) return _allTypes;
            var list = new List<Type>();
            foreach (var asm in ApiAssemblies())
            {
                try { list.AddRange(asm.GetExportedTypes()); }
                catch (ReflectionTypeLoadException ex) { list.AddRange(ex.Types.Where(t => t != null && t.IsPublic)); }
                catch { }
            }
            _allTypes = list.Distinct().Where(ApiGuard.IsAllowedType).ToList();
            return _allTypes;
        }

        /// <summary>Resolves only Revit API types and the allow-listed system types. Returns null otherwise.</summary>
        public static Type ResolveType(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            name = name.Trim();
            if (Cache.TryGetValue(name, out var cached)) return cached;
            var t = ResolveTypeCore(name);
            if (t != null && !ApiGuard.IsAllowedType(t)) t = null;
            if (t != null) Cache[name] = t;
            return t;
        }

        private static Type ResolveTypeCore(string name)
        {
            if (name.Contains(',')  && !name.Contains('<')) return null; // assembly-qualified names are not accepted
            if (SystemTypeNames.TryGetValue(name, out var st)) return st;
            if (name.EndsWith("[]"))
            {
                var el = ResolveType(name.Substring(0, name.Length - 2));
                return el?.MakeArrayType();
            }
            int lt = name.IndexOf('<');
            if (lt > 0 && name.EndsWith(">"))
            {
                var outer = name.Substring(0, lt);
                var args = SplitGenericArgs(name.Substring(lt + 1, name.Length - lt - 2)).Select(ResolveType).ToArray();
                if (args.Any(a => a == null)) return null;
                var def = ResolveTypeCore(outer + "`" + args.Length);
                return def?.MakeGenericType(args);
            }
            foreach (var asm in ApiAssemblies()) { var t = asm.GetType(name, false, true); if (t != null) return t; }
            foreach (var ns in DefaultNamespaces)
                foreach (var asm in ApiAssemblies()) { var t = asm.GetType(ns + "." + name, false, true); if (t != null) return t; }
            if (name.Contains('.'))
            {
                // nested types written as Outer.Inner
                var alt = name.Substring(0, name.LastIndexOf('.')) + "+" + name.Substring(name.LastIndexOf('.') + 1);
                var t = AllApiTypes().FirstOrDefault(x => x.FullName != null && x.FullName.EndsWith(alt, StringComparison.OrdinalIgnoreCase));
                if (t != null) return t;
            }
            return AllApiTypes().FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
        }

        private static IEnumerable<string> SplitGenericArgs(string s)
        {
            int depth = 0, start = 0;
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] == '<') depth++;
                else if (s[i] == '>') depth--;
                else if (s[i] == ',' && depth == 0) { yield return s.Substring(start, i - start).Trim(); start = i + 1; }
            }
            yield return s.Substring(start).Trim();
        }

        public static string FriendlyName(Type t)
        {
            if (t == null) return "void";
            if (t.IsByRef) return FriendlyName(t.GetElementType());
            if (t.IsArray) return FriendlyName(t.GetElementType()) + "[]";
            if (t == typeof(void)) return "void";
            if (t.IsGenericType)
            {
                var n = t.Name; var i = n.IndexOf('`'); if (i > 0) n = n.Substring(0, i);
                return n + "<" + string.Join(", ", t.GetGenericArguments().Select(FriendlyName)) + ">";
            }
            return t.Name;
        }

        public static string Signature(MethodBase m)
        {
            var sb = new StringBuilder();
            if (m.IsStatic) sb.Append("static ");
            if (m is MethodInfo mi) sb.Append(FriendlyName(mi.ReturnType)).Append(' ').Append(m.Name);
            else sb.Append("new ").Append(FriendlyName(m.DeclaringType));
            if (m.IsGenericMethodDefinition) sb.Append("<" + string.Join(",", m.GetGenericArguments().Select(a => a.Name)) + ">");
            sb.Append('(');
            sb.Append(string.Join(", ", m.GetParameters().Select(p =>
                (p.IsOut ? "out " : p.ParameterType.IsByRef ? "ref " : "") + FriendlyName(p.ParameterType) + " " + p.Name +
                (p.IsOptional ? " = " + (p.DefaultValue ?? "null") : ""))));
            sb.Append(')');
            return sb.ToString();
        }

        private static int Depth(Type t) { int d = 0; while (t != null) { d++; t = t.BaseType; } return d; }

        public static PropertyInfo FindProperty(Type type, string name, bool isStatic)
        {
            var flags = BindingFlags.Public | (isStatic ? BindingFlags.Static | BindingFlags.FlattenHierarchy : BindingFlags.Instance);
            var props = type.GetProperties(flags).Where(p => p.GetIndexParameters().Length == 0).ToList();
            var exact = props.Where(p => p.Name == name).ToList();
            if (exact.Count == 0) exact = props.Where(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)).ToList();
            if (exact.Count == 0 && !isStatic && type.IsInterface)
                exact = type.GetInterfaces().SelectMany(i => i.GetProperties()).Where(p => p.Name == name).ToList();
            return exact.OrderByDescending(p => Depth(p.DeclaringType)).FirstOrDefault();
        }

        public static FieldInfo FindField(Type type, string name, bool isStatic)
        {
            var flags = BindingFlags.Public | BindingFlags.IgnoreCase | (isStatic ? BindingFlags.Static | BindingFlags.FlattenHierarchy : BindingFlags.Instance);
            return type.GetField(name, flags);
        }

        /// <summary>Read one path segment: property, field, zero-arg method ("Name()"), optionally followed by [index].</summary>
        public static object GetMember(object target, Type type, string segment)
        {
            ApiGuard.EnsureType(type, "member access");
            int? index = null;
            var seg = segment.Trim();
            if (seg.EndsWith("]") && seg.Contains('['))
            {
                var i = seg.IndexOf('[');
                if (!int.TryParse(seg.Substring(i + 1, seg.Length - i - 2), out var ix)) throw new McpToolException($"Invalid index in '{segment}'.");
                index = ix;
                seg = seg.Substring(0, i);
            }
            object value;
            bool isStatic = target == null;
            if (seg.EndsWith("()"))
            {
                var mName = seg.Substring(0, seg.Length - 2);
                var flags = BindingFlags.Public | (isStatic ? BindingFlags.Static | BindingFlags.FlattenHierarchy : BindingFlags.Instance);
                var m = type.GetMethods(flags).FirstOrDefault(x => x.Name == mName && x.GetParameters().Length == 0 && !x.IsGenericMethodDefinition)
                        ?? type.GetMethods(flags).FirstOrDefault(x => string.Equals(x.Name, mName, StringComparison.OrdinalIgnoreCase) && x.GetParameters().Length == 0 && !x.IsGenericMethodDefinition)
                        ?? throw new McpToolException($"No parameterless method '{mName}' on {type.FullName}.");
                ApiGuard.EnsureMember(m);
                value = InvokeUnwrapped(m, target, Array.Empty<object>());
            }
            else
            {
                var p = FindProperty(type, seg, isStatic);
                if (p != null)
                {
                    ApiGuard.EnsureMember(p);
                    var getter = p.GetGetMethod() ?? throw new McpToolException($"Property '{seg}' has no public getter.");
                    value = InvokeUnwrapped(getter, target, Array.Empty<object>());
                }
                else
                {
                    var f = FindField(type, seg, isStatic)
                            ?? throw new McpToolException($"No {(isStatic ? "static " : "")}property/field '{seg}' on {type.FullName}. Use api_describe_type to list members.");
                    ApiGuard.EnsureMember(f);
                    value = f.GetValue(target);
                }
            }
            if (index.HasValue)
            {
                if (value is IList list) value = list[index.Value];
                else if (value is IEnumerable en) value = en.Cast<object>().ElementAt(index.Value);
                else throw new McpToolException($"'{seg}' is not indexable.");
            }
            return value;
        }

        public static object InvokeUnwrapped(MethodBase m, object target, object[] args)
        {
            try
            {
                return m is ConstructorInfo ci ? ci.Invoke(args) : m.Invoke(target, args);
            }
            catch (TargetInvocationException tie) when (tie.InnerException != null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(tie.InnerException).Throw();
                throw; // unreachable
            }
        }

        // ---------------- overload resolution ----------------

        /// <summary>How well a JSON value matches a parameter type. -1 = incompatible. Higher = better.</summary>
        private static int MatchScore(JsonNode n, Type pt, ToolContext ctx)
        {
            var under = Nullable.GetUnderlyingType(pt);
            if (under != null) { if (n == null) return 3; pt = under; }
            if (n == null) return pt.IsValueType ? -1 : 1;

            if (n is JsonValue sv && sv.TryGetValue<string>(out var s) && s.StartsWith("$"))
            {
                object o;
                try { o = ctx.ResolveRef(s); } catch { return -1; }
                if (o.GetType() == pt) return 5;
                if (pt.IsInstanceOfType(o)) return pt == typeof(object) ? 1 : 4;
                if (o is Element && pt == typeof(ElementId)) return 2;
                return -1;
            }
            if (n is JsonObject jo && jo["$handle"] != null)
                return MatchScore(jo["$handle"], pt, ctx);

            if (J.IsNumber(n))
            {
                bool integral = J.IsInteger(n);
                if (pt == typeof(double) || pt == typeof(float) || pt == typeof(decimal)) return integral ? 3 : 4;
                if (pt == typeof(int) || pt == typeof(long) || pt == typeof(short) || pt == typeof(byte)) return integral ? 4 : -1;
                if (pt == typeof(ElementId)) return integral ? 3 : -1;
                if (typeof(Element).IsAssignableFrom(pt)) return integral ? 2 : -1;
                if (pt.IsEnum) return integral ? 1 : -1;
                if (pt == typeof(object)) return 0;
                return -1;
            }
            if (n is JsonValue bv && bv.TryGetValue<bool>(out _)) return pt == typeof(bool) ? 5 : pt == typeof(object) ? 0 : -1;
            if (n is JsonValue strv && strv.TryGetValue<string>(out var str))
            {
                if (pt == typeof(string)) return 5;
                if (pt.IsEnum) return Enum.GetNames(pt).Any(x => string.Equals(x, str.Split('|')[0].Trim(), StringComparison.OrdinalIgnoreCase)) ? 4 : -1;
                if (pt == typeof(ForgeTypeId) || pt == typeof(Guid) || pt == typeof(Type) || pt == typeof(Color)) return 3;
                if (pt == typeof(ElementId)) return 1;
                if (pt == typeof(object)) return 0;
                return -1;
            }
            if (n is JsonArray)
            {
                if (pt == typeof(XYZ) || pt == typeof(UV) || pt == typeof(Color)) return 3;
                if (pt.IsArray || typeof(IEnumerable).IsAssignableFrom(pt) || pt.IsGenericType) return 2;
                return 1;
            }
            if (n is JsonObject) return pt == typeof(object) ? 0 : 2;
            return 0;
        }

        /// <summary>
        /// Score every overload, convert arguments for the best one and invoke it.
        /// If several overloads tie for the best score an error lists them so the caller can pass argTypes.
        /// </summary>
        public static object InvokeBest(IEnumerable<MethodBase> candidates, object target, JsonArray args, List<string> argTypes,
                                        ToolContext ctx, out JsonObject outs, out string usedSignature)
        {
            var argList = args?.ToList() ?? new List<JsonNode>();
            var all = candidates.ToList();
            var allowed = all.Where(ApiGuard.IsAllowedMember).ToList();
            if (allowed.Count == 0 && all.Count > 0) throw new McpToolException($"'{all[0].Name}' is blocked by the api_* sandbox.");

            var scored = new List<(MethodBase m, int score)>();
            var problems = new List<string>();
            foreach (var m in allowed)
            {
                var ps = m.GetParameters();
                if (argList.Count > ps.Length) continue;
                if (argTypes != null && argTypes.Count > 0)
                {
                    if (argTypes.Count != ps.Length) continue;
                    bool match = true;
                    for (int i = 0; i < ps.Length && match; i++)
                    {
                        var want = ResolveType(argTypes[i]);
                        var have = ps[i].ParameterType.IsByRef ? ps[i].ParameterType.GetElementType() : ps[i].ParameterType;
                        match = want != null && want == have;
                    }
                    if (!match) continue;
                }
                int total = 0; bool ok = true;
                for (int i = 0; i < ps.Length && ok; i++)
                {
                    var pt = ps[i].ParameterType.IsByRef ? ps[i].ParameterType.GetElementType() : ps[i].ParameterType;
                    if (i < argList.Count && !(ps[i].IsOut && argList[i] == null))
                    {
                        if (pt != typeof(Type) && !ApiGuard.IsAllowedType(pt)) { ok = false; problems.Add($"{Signature(m)}: parameter type {FriendlyName(pt)} is not allowed"); break; }
                        var sc = MatchScore(argList[i], pt, ctx);
                        if (sc < 0) { ok = false; problems.Add($"{Signature(m)}: argument {i} ('{ps[i].Name}') does not match {FriendlyName(pt)}"); }
                        else total += sc;
                    }
                    else if (!ps[i].IsOut && !ps[i].IsOptional) ok = false;
                }
                if (ok) scored.Add((m, total - Math.Max(0, ps.Length - argList.Count)));
            }
            if (scored.Count == 0)
                throw new McpToolException("No overload matched the supplied arguments.\nAvailable:\n  " +
                                           string.Join("\n  ", allowed.Select(Signature)) +
                                           (problems.Count > 0 ? "\nProblems:\n  " + string.Join("\n  ", problems.Take(10)) : ""));

            var best = scored.Max(x => x.score);
            var top = scored.Where(x => x.score == best).Select(x => x.m).ToList();
            if (top.Count > 1 && (argTypes == null || argTypes.Count == 0))
                throw new McpToolException("Ambiguous call - several overloads match equally well. Pass 'argTypes' to choose one:\n  " +
                                           string.Join("\n  ", top.Select(Signature)));
            var method = top[0];

            var parameters = method.GetParameters();
            var values = new object[parameters.Length];
            for (int i = 0; i < parameters.Length; i++)
            {
                var pt = parameters[i].ParameterType.IsByRef ? parameters[i].ParameterType.GetElementType() : parameters[i].ParameterType;
                if (i < argList.Count && !(parameters[i].IsOut && argList[i] == null))
                {
                    try { values[i] = Convert(argList[i], pt, ctx); }
                    catch (Exception ex)
                    {
                        throw new McpToolException($"{Signature(method)}: argument {i} ('{parameters[i].Name}') cannot be converted to {FriendlyName(pt)}: {ex.Message}");
                    }
                }
                else if (parameters[i].IsOut) values[i] = pt.IsValueType ? Activator.CreateInstance(pt) : null;
                else values[i] = parameters[i].HasDefaultValue ? parameters[i].DefaultValue : Type.Missing;
            }

            var result = InvokeUnwrapped(method, target, values);
            outs = null;
            for (int i = 0; i < parameters.Length; i++)
            {
                if (!parameters[i].ParameterType.IsByRef) continue;
                outs = outs ?? new JsonObject();
                outs[parameters[i].Name] = JsonOut.From(values[i], ctx, 1);
            }
            usedSignature = Signature(method);
            return result;
        }

        // ---------------- JSON -> .NET ----------------

        public static object Convert(JsonNode node, Type target, ToolContext ctx)
        {
            var under = Nullable.GetUnderlyingType(target);
            if (under != null) { if (node == null) return null; target = under; }

            if (node == null)
            {
                if (target.IsValueType) throw new InvalidCastException("null for value type");
                return null;
            }

            // references: "$doc", "$h12", {"$handle": ...}
            if (node is JsonValue sv && sv.TryGetValue<string>(out var str) && str.StartsWith("$"))
                return FromRef(ctx.ResolveRef(str), target);
            if (node is JsonObject jo && jo["$handle"] != null)
                return FromRef(ctx.ResolveRef(J.AsString(jo["$handle"])), target);

            if (target == typeof(string)) return J.AsString(node);
            if (target == typeof(object))
            {
                if (node is JsonValue v)
                {
                    if (v.TryGetValue<bool>(out var b)) return b;
                    if (J.IsNumber(v)) return J.ToDouble(v);
                    return J.AsString(v);
                }
                return node.ToJsonString(J.Opts);
            }
            if (target == typeof(bool)) return node is JsonValue bv && bv.TryGetValue<bool>(out var bb) ? bb : bool.Parse(J.AsString(node));
            if (target.IsEnum)
            {
                if (J.IsNumber(node)) return Enum.ToObject(target, J.ToLong(node));
                var s = J.AsString(node);
                if (target.IsDefined(typeof(FlagsAttribute), false) && s.Contains('|'))
                {
                    long acc = 0;
                    foreach (var part in s.Split('|')) acc |= System.Convert.ToInt64(Enum.Parse(target, part.Trim(), true));
                    return Enum.ToObject(target, acc);
                }
                return Enum.Parse(target, s, true);
            }
            if (target == typeof(int) || target == typeof(long) || target == typeof(short) || target == typeof(byte))
            {
                if (!J.IsInteger(node)) throw new InvalidCastException($"{node.ToJsonString(J.Opts)} is not an integer.");
                return System.Convert.ChangeType(J.ToLong(node), target, System.Globalization.CultureInfo.InvariantCulture);
            }
            if (target.IsPrimitive || target == typeof(decimal))
                return System.Convert.ChangeType(J.ToDouble(node), target, System.Globalization.CultureInfo.InvariantCulture);
            if (target == typeof(Guid)) return Guid.Parse(J.AsString(node));
            if (target == typeof(Type)) return ResolveType(J.AsString(node)) ?? throw new InvalidCastException("Unknown or blocked type " + J.AsString(node));

            if (target == typeof(ElementId))
            {
                if (J.IsNumber(node)) return new ElementId(J.ToLong(node));
                if (node is JsonObject o)
                {
                    var v = o["value"] ?? o["id"] ?? o["elementId"];
                    if (v != null) return new ElementId(J.ToLong(v));
                }
                var s = J.AsString(node);
                if (long.TryParse(s, out var l)) return new ElementId(l);
                if (Enum.TryParse<BuiltInCategory>(s, true, out var bic)) return new ElementId(bic);
                if (Enum.TryParse<BuiltInParameter>(s, true, out var bip)) return new ElementId(bip);
                throw new InvalidCastException();
            }
            if (target == typeof(XYZ)) { var t = J.Triple(node); return new XYZ(t.x, t.y, t.z); }
            if (target == typeof(UV))
            {
                if (node is JsonArray a2) return new UV(J.ToDouble(a2[0]), J.ToDouble(a2[1]));
                return new UV(J.ToDouble(node["u"]), J.ToDouble(node["v"]));
            }
            if (target == typeof(Color)) return RevitHelpers.ParseColor(node);
            if (target == typeof(ForgeTypeId))
            {
                if (node is JsonObject fo && fo["typeId"] != null) return new ForgeTypeId(J.AsString(fo["typeId"]));
                return new ForgeTypeId(J.AsString(node));
            }

            // element by id (number or {"id": ...})
            if (typeof(Element).IsAssignableFrom(target) && (J.IsNumber(node) || node is JsonObject))
            {
                var e = ctx.ResolveValue(node);
                if (target.IsInstanceOfType(e)) return e;
                throw new InvalidCastException($"Element is a {e?.GetType().Name}, expected {target.Name}.");
            }

            ApiGuard.EnsureType(target, "argument conversion");

            // collections
            if (node is JsonArray arr)
            {
                if (target.IsArray)
                {
                    var et = target.GetElementType();
                    var a = Array.CreateInstance(et, arr.Count);
                    for (int i = 0; i < arr.Count; i++) a.SetValue(Convert(arr[i], et, ctx), i);
                    return a;
                }
                if (target.IsGenericType)
                {
                    var def = target.GetGenericTypeDefinition();
                    var et = target.GetGenericArguments()[0];
                    Type concrete = null;
                    if (def == typeof(List<>) || def == typeof(IList<>) || def == typeof(ICollection<>) ||
                        def == typeof(IEnumerable<>) || def == typeof(IReadOnlyList<>) || def == typeof(IReadOnlyCollection<>))
                        concrete = typeof(List<>).MakeGenericType(et);
                    else if (def == typeof(ISet<>) || def == typeof(HashSet<>))
                        concrete = typeof(HashSet<>).MakeGenericType(et);
                    if (concrete != null)
                    {
                        var coll = Activator.CreateInstance(concrete);
                        var add = concrete.GetMethod("Add");
                        foreach (var item in arr) add.Invoke(coll, new[] { Convert(item, et, ctx) });
                        return coll;
                    }
                }
                // Revit API collections such as CurveArray, CurveLoop, ReferenceArray...
                var append = target.GetMethods().FirstOrDefault(m => (m.Name == "Append" || m.Name == "Add" || m.Name == "Insert") && m.GetParameters().Length == 1);
                var ctor = target.GetConstructor(Type.EmptyTypes);
                if (append != null && ctor != null)
                {
                    var coll = ctor.Invoke(null);
                    var et = append.GetParameters()[0].ParameterType;
                    foreach (var item in arr) append.Invoke(coll, new[] { Convert(item, et, ctx) });
                    return coll;
                }
            }

            // POCO / options objects: {"Prop": value, ...}
            if (node is JsonObject po)
            {
                var ctor = target.GetConstructor(Type.EmptyTypes);
                if (ctor != null)
                {
                    var obj = ctor.Invoke(null);
                    foreach (var kv in po)
                    {
                        var p = FindProperty(target, kv.Key, false);
                        if (p != null && p.CanWrite && ApiGuard.IsAllowedMember(p)) { p.SetValue(obj, Convert(kv.Value, p.PropertyType, ctx)); continue; }
                        var f = FindField(target, kv.Key, false);
                        if (f != null && ApiGuard.IsAllowedMember(f)) { f.SetValue(obj, Convert(kv.Value, f.FieldType, ctx)); continue; }
                        throw new InvalidCastException($"Unknown member {kv.Key} on {target.Name}");
                    }
                    return obj;
                }
            }
            throw new InvalidCastException($"Cannot convert {node.ToJsonString(J.Opts)} to {target.FullName}");
        }

        private static object FromRef(object obj, Type target)
        {
            if (target.IsInstanceOfType(obj)) return obj;
            if (obj is Element el && target == typeof(ElementId)) return el.Id;
            throw new InvalidCastException($"Reference is a {obj?.GetType().Name}, expected {target.Name}.");
        }
    }

    /// <summary>
    /// .NET -> JSON. Elements are returned as summaries (refer to them by "id"); other non-trivial objects get a handle "$hN".
    /// </summary>
    public static class JsonOut
    {
        private const int MaxItems = 500;

        public static bool IsScalar(Type t) =>
            t.IsPrimitive || t.IsEnum || t == typeof(string) || t == typeof(decimal) || t == typeof(Guid) ||
            t == typeof(ElementId) || t == typeof(XYZ) || t == typeof(UV) || t == typeof(ForgeTypeId) || t == typeof(Color);

        public static JsonNode From(object o, ToolContext ctx, int depth = 0)
        {
            switch (o)
            {
                case null: return null;
                case JsonNode n: return n.Parent == null ? n : n.DeepClone();
                case string s: return s;
                case bool b: return b;
                case int i: return i;
                case long l: return l;
                case short sh: return sh;
                case byte by: return by;
                case uint ui: return ui;
                case ulong ul: return (decimal)ul;
                case float f: return float.IsFinite(f) ? (JsonNode)(double)f : f.ToString(System.Globalization.CultureInfo.InvariantCulture);
                case double d: return double.IsFinite(d) ? (JsonNode)d : d.ToString(System.Globalization.CultureInfo.InvariantCulture);
                case decimal m: return m;
                case Enum e: return e.ToString();
                case Guid g: return g.ToString();
                case Type t: return t.FullName;
                case ElementId id: return new JsonObject { ["$type"] = "ElementId", ["value"] = id.Value };
                case ForgeTypeId ft: return new JsonObject { ["$type"] = "ForgeTypeId", ["typeId"] = ft.TypeId };
                case XYZ p: return new JsonObject { ["$type"] = "XYZ", ["x"] = p.X, ["y"] = p.Y, ["z"] = p.Z };
                case UV uv: return new JsonObject { ["$type"] = "UV", ["u"] = uv.U, ["v"] = uv.V };
                case Color c:
                    return c.IsValid ? new JsonObject { ["$type"] = "Color", ["r"] = c.Red, ["g"] = c.Green, ["b"] = c.Blue }
                                     : new JsonObject { ["$type"] = "Color", ["valid"] = false };
                case Element el:
                {
                    // No handle: pass the "id" back wherever an Element or ElementId is expected.
                    var obj = RevitHelpers.Summary(el);
                    obj["$type"] = el.GetType().FullName;
                    return obj;
                }
                case Category cat:
                {
                    var obj = new JsonObject { ["$type"] = "Category", ["name"] = cat.Name, ["id"] = cat.Id.Value };
                    try { obj["builtInCategory"] = cat.BuiltInCategory.ToString(); } catch { }
                    if (depth == 0) obj["$handle"] = ctx.Handles.Add(cat);
                    return obj;
                }
                case Parameter prm:
                {
                    var obj = RevitHelpers.ParamJson(prm);
                    obj["$type"] = "Parameter";
                    if (depth == 0) obj["$handle"] = ctx.Handles.Add(prm);
                    return obj;
                }
                case IDictionary dict when depth < 3:
                {
                    var obj = new JsonObject();
                    int k = 0;
                    foreach (DictionaryEntry kv in dict)
                    {
                        if (k++ >= MaxItems) { obj["$truncated"] = true; break; }
                        obj[kv.Key?.ToString() ?? "null"] = From(kv.Value, ctx, depth + 1);
                    }
                    return obj;
                }
                case IEnumerable en when depth < 3:
                {
                    var arr = new JsonArray();
                    int k = 0; bool truncated = false;
                    foreach (var item in en)
                    {
                        if (k++ >= MaxItems) { truncated = true; break; }
                        arr.Add(From(item, ctx, depth + 1));
                    }
                    if (depth > 0 && !truncated) return arr;
                    var wrap = new JsonObject
                    {
                        ["$type"] = o.GetType().FullName,
                        ["count"] = truncated ? null : (JsonNode)arr.Count,
                        ["truncated"] = truncated,
                        ["items"] = arr
                    };
                    if (depth == 0) wrap["$handle"] = ctx.Handles.Add(o);
                    return wrap;
                }
                default:
                {
                    var obj = new JsonObject { ["$handle"] = ctx.Handles.Add(o), ["$type"] = o.GetType().FullName };
                    if (depth == 0)
                    {
                        // Shallow preview of scalar properties only (use api_get for anything else).
                        var props = new JsonObject();
                        foreach (var p in o.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
                                     .Where(p => p.CanRead && p.GetIndexParameters().Length == 0 && IsScalar(p.PropertyType) && ApiGuard.IsAllowedMember(p))
                                     .Take(30))
                        {
                            try { props[p.Name] = From(p.GetValue(o), ctx, depth + 1); } catch { }
                        }
                        if (props.Count > 0) obj["props"] = props;
                    }
                    return obj;
                }
            }
        }
    }
}
