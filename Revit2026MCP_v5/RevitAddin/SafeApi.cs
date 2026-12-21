using System.Collections;
using System.Reflection;
using System.Text.Json;
using Autodesk.Revit.DB;

namespace RevitMcp;

/// <summary>
/// Allowlisted, read-only reflection invocation with typed argument conversion and overload scoring.
/// No constructors, static methods, setters or arbitrary code. Extend Allow only after reviewing side effects.
/// </summary>
internal static class SafeApi
{
    static readonly Dictionary<string, HashSet<string>> Allow = new(StringComparer.Ordinal)
    {
        ["Autodesk.Revit.DB.Element"] = new() { "GetTypeId", "GetDependentElements", "GetMaterialIds", "GetMaterialArea", "GetMaterialVolume", "GetEntitySchemaGuids", "GetValidTypes", "GetPhaseStatus" },
        ["Autodesk.Revit.DB.FamilyInstance"] = new() { "GetSubComponentIds", "GetTransform", "GetTotalTransform" },
        ["Autodesk.Revit.DB.Wall"] = new() { "GetMaterialIds" },
        ["Autodesk.Revit.DB.Parameter"] = new() { "AsString", "AsValueString", "AsInteger", "AsDouble", "AsElementId", "HasValue" },
    };

    static Type Resolve(string name) =>
        typeof(Element).Assembly.GetType(name, false) ?? throw new ArgumentException($"Unknown type {name}");

    static IEnumerable<MethodInfo> Candidates(Type t, string method) =>
        t.GetMethods(BindingFlags.Public | BindingFlags.Instance)
         .Where(m => m.Name == method && !m.IsGenericMethod && !m.IsSpecialName && m.GetParameters().All(p => !p.IsOut && !p.ParameterType.IsByRef));

    public static object Methods(JsonElement j)
    {
        var type = J.S(j, "type_name");
        if (type.Length == 0) return new { allowlist = Allow.ToDictionary(k => k.Key, v => v.Value.OrderBy(x => x).ToArray()) };
        if (!Allow.TryGetValue(type, out var names)) throw new ArgumentException($"{type} is not allowlisted. Allowed: {string.Join(", ", Allow.Keys)}");
        var t = Resolve(type);
        return names.SelectMany(n => Candidates(t, n)).Select(m => new
        {
            name = m.Name, signature = m.ToString(), returns = m.ReturnType.FullName,
            parameters = m.GetParameters().Select(p => new { name = p.Name, type = p.ParameterType.FullName }).ToArray()
        }).ToArray();
    }

    // cost 0 = exact primitive, 1 = Revit value conversion, 2 = element lookup, 3 = null for reference type
    static (object? value, int cost) ConvertArg(Document d, JsonElement v, Type t)
    {
        if (v.ValueKind == JsonValueKind.Null && (!t.IsValueType || Nullable.GetUnderlyingType(t) != null)) return (null, 3);
        if (t == typeof(string) && v.ValueKind == JsonValueKind.String) return (v.GetString(), 0);
        if (t == typeof(int) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i)) return (i, 0);
        if (t == typeof(long) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var l)) return (l, 0);
        if (t == typeof(double) && v.ValueKind == JsonValueKind.Number) return (v.GetDouble(), 0);
        if (t == typeof(bool) && v.ValueKind is JsonValueKind.True or JsonValueKind.False) return (v.GetBoolean(), 0);
        if (t == typeof(ElementId) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var id)) return (new ElementId(id), 1);
        if (t == typeof(XYZ) && v.ValueKind == JsonValueKind.Object) return (new XYZ(J.ReqD(v, "x"), J.ReqD(v, "y"), J.ReqD(v, "z")), 1);
        if (t.IsEnum && v.ValueKind == JsonValueKind.String && Enum.TryParse(t, v.GetString(), false, out var en)) return (en, 1);
        if (typeof(Element).IsAssignableFrom(t) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var eid))
        {
            var e = R.E(d, new ElementId(eid));
            if (!t.IsInstanceOfType(e)) throw new ArgumentException($"Element {eid} is not a {t.Name}");
            return (e, 2);
        }
        throw new ArgumentException($"Cannot convert JSON {v.ValueKind} to {t.FullName}");
    }

    static object? ToJson(object? x, int depth = 0) => x switch
    {
        null => null,
        string or bool or int or long or double or Guid => x,
        Enum en => en.ToString(),
        ElementId id => id.Value,
        Element e => new { id = e.Id.Value, name = e.Name, category = e.Category?.Name },
        XYZ p => R.Pt(p),
        Transform tr => new { origin = R.Pt(tr.Origin), basisX = R.Pt(tr.BasisX), basisY = R.Pt(tr.BasisY), basisZ = R.Pt(tr.BasisZ) },
        IEnumerable seq when depth < 2 => seq.Cast<object?>().Take(1000).Select(o => ToJson(o, depth + 1)).ToArray(),
        _ => x.ToString()
    };

    public static object Invoke(Document d, JsonElement j)
    {
        string type = J.S(j, "type_name"), method = J.S(j, "method");
        if (!Allow.TryGetValue(type, out var names) || !names.Contains(method))
            throw new InvalidOperationException($"{type}.{method} is not allowlisted (see api_methods)");
        var element = R.E(d, J.Id(j, "element_id"));
        object target;
        if (type == "Autodesk.Revit.DB.Parameter")
        {
            var pname = J.S(j, "parameter");
            target = element.LookupParameter(pname) ?? throw new ArgumentException($"Parameter '{pname}' not found");
        }
        else
        {
            var t = Resolve(type);
            if (!t.IsInstanceOfType(element)) throw new ArgumentException($"Element {element.Id.Value} is {element.GetType().Name}, not {t.Name}");
            target = element;
        }
        var args = j.TryGetProperty("args", out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray().ToArray() : Array.Empty<JsonElement>();

        var matches = new List<(MethodInfo m, object?[] args, int cost)>();
        var reasons = new List<string>();
        foreach (var m in Candidates(target.GetType(), method))
        {
            var ps = m.GetParameters();
            if (ps.Length != args.Length) { reasons.Add($"{m}: expects {ps.Length} args"); continue; }
            try
            {
                var conv = ps.Select((p, i) => ConvertArg(d, args[i], p.ParameterType)).ToArray();
                matches.Add((m, conv.Select(c => c.value).ToArray(), conv.Sum(c => c.cost)));
            }
            catch (ArgumentException ex) { reasons.Add($"{m}: {ex.Message}"); }
        }
        if (matches.Count == 0) throw new ArgumentException("No matching overload. " + string.Join(" | ", reasons));
        var ordered = matches.OrderBy(c => c.cost).ToArray();
        if (ordered.Length > 1 && ordered[0].cost == ordered[1].cost)
            throw new ArgumentException($"Ambiguous overloads: {ordered[0].m} / {ordered[1].m}");
        try { return new { method = ordered[0].m.ToString(), result = ToJson(ordered[0].m.Invoke(target, ordered[0].args)) }; }
        catch (TargetInvocationException ex) { throw new InvalidOperationException(ex.InnerException?.Message ?? ex.Message, ex.InnerException); }
    }
}
