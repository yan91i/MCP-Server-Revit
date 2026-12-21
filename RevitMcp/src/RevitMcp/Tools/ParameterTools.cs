using System;
using System.Linq;
using System.Text.Json.Nodes;
using Autodesk.Revit.DB;
using RevitMcp.Core;
using RevitMcp.Mcp;

namespace RevitMcp.Tools
{
    public static class ParameterTools
    {
        public static void Register(ToolRegistry r)
        {
            const string C = "Parameters";

            r.Add("element_get_parameters", C, "Read parameters of elements. Optionally only selected names, and type parameters.",
                S.Obj(S.P("ids", S.Ids("Elements"), true),
                      S.P("names", S.StrArr("Parameter names / BuiltInParameter names / shared GUIDs. Omit for all")),
                      S.P("includeType", S.Bool("Also read the element type's parameters (default false)"))),
                (c, a) =>
                {
                    var names = Args.Strs(a, "names");
                    bool incType = Args.Bool(a, "includeType", false);
                    var arr = new JsonArray();
                    foreach (var id in Args.Ids(a, "ids", true))
                    {
                        var e = c.GetElement(id);
                        var o = new JsonObject { ["id"] = id.Value, ["name"] = RevitHelpers.SafeName(e) };
                        if (names.Count == 0)
                        {
                            o["parameters"] = RevitHelpers.ParamsJson(e);
                            if (incType) { var t = c.Doc.GetElement(e.GetTypeId()); if (t != null) o["typeParameters"] = RevitHelpers.ParamsJson(t); }
                        }
                        else
                        {
                            var po = new JsonArray();
                            foreach (var n in names)
                            {
                                var p = RevitHelpers.FindParam(e, n, incType);
                                po.Add(p == null ? new JsonObject { ["name"] = n, ["found"] = false } : RevitHelpers.ParamJson(p));
                            }
                            o["parameters"] = po;
                        }
                        arr.Add(o);
                    }
                    return new JsonObject { ["elements"] = arr };
                });

            r.Add("element_set_parameters", C,
                "Set parameter values. Either 'items' (per element) or 'ids'+'name'+'value' (same value on many elements). " +
                "Numbers use Revit internal units unless 'unit' is given (mm, m, m2, m3, deg...). Strings for numeric parameters are parsed like the Revit UI (project units, e.g. \"3000\" or \"3000 mm\"). " +
                "Set onType=true to write the element type's parameter. Failures are reported per item; successful items are committed.",
                S.Obj(S.P("items", S.Arr(S.Obj(
                          S.P("id", S.Id("Element"), true),
                          S.P("name", S.Str("Parameter name, BuiltInParameter or GUID"), true),
                          S.P("value", S.Any("New value (string, number, boolean or element id)"), true),
                          S.P("unit", S.Str("Unit of a numeric value")),
                          S.P("onType", S.Bool("Write to the element's type"))), "Individual assignments")),
                      S.P("ids", S.Ids("Elements for a bulk assignment")),
                      S.P("name", S.Str("Parameter for bulk assignment")),
                      S.P("value", S.Any("Value for bulk assignment")),
                      S.P("unit", S.Str("Unit for bulk numeric value")),
                      S.P("onType", S.Bool("Bulk: write to element types"))),
                (c, a) =>
                {
                    var doc = c.Doc;
                    var results = new JsonArray();
                    int ok = 0, failed = 0;
                    void Apply(ElementId id, string name, JsonNode value, string unit, bool onType)
                    {
                        try
                        {
                            Element e = c.GetElement(id);
                            if (onType) e = doc.GetElement(e.GetTypeId()) ?? throw new McpToolException("Element has no type.");
                            var p = RevitHelpers.FindParam(e, name, false) ?? throw new McpToolException($"Parameter '{name}' not found on element {e.Id.Value}.");
                            RevitHelpers.SetParam(p, value, unit);
                            ok++;
                            results.Add(new JsonObject { ["id"] = id.Value, ["name"] = name, ["ok"] = true, ["newValue"] = RevitHelpers.ParamDisplay(p) });
                        }
                        catch (Exception ex)
                        {
                            failed++;
                            results.Add(new JsonObject { ["id"] = id.Value, ["name"] = name, ["ok"] = false, ["error"] = ToolExecutor.Unwrap(ex).Message });
                        }
                    }
                    if (Args.Get(a, "items") is JsonArray items)
                        foreach (var it in items.OfType<JsonObject>())
                            Apply(Args.ReqId(it, "id"), Args.ReqStr(it, "name"), Args.Get(it, "value"), Args.Str(it, "unit"), Args.Bool(it, "onType", false));
                    if (Args.Has(a, "ids"))
                    {
                        var name = Args.ReqStr(a, "name");
                        foreach (var id in Args.Ids(a, "ids"))
                            Apply(id, name, Args.Get(a, "value"), Args.Str(a, "unit"), Args.Bool(a, "onType", false));
                    }
                    if (ok + failed == 0) throw new McpToolException("Provide 'items' or 'ids' + 'name' + 'value'.");
                    return new JsonObject { ["succeeded"] = ok, ["failed"] = failed, ["results"] = results };
                }, ToolMode.Write);

            r.Add("project_parameters_list", C, "List project and shared parameters bound to categories (instance/type binding, data type, group, GUID).",
                S.Obj(), (c, a) =>
                {
                    var doc = c.Doc;
                    var arr = new JsonArray();
                    var it = doc.ParameterBindings.ForwardIterator();
                    while (it.MoveNext())
                    {
                        var def = it.Key;
                        var b = it.Current as ElementBinding;
                        var cats = new JsonArray();
                        if (b?.Categories != null) foreach (Category cat in b.Categories) cats.Add(cat.Name);
                        var o = new JsonObject
                        {
                            ["name"] = def.Name,
                            ["binding"] = b is InstanceBinding ? "Instance" : "Type",
                            ["categories"] = cats
                        };
                        try { o["dataType"] = def.GetDataType()?.TypeId; } catch { }
                        try { o["group"] = def.GetGroupTypeId()?.TypeId; } catch { }
                        if (def is InternalDefinition idf && doc.GetElement(idf.Id) is SharedParameterElement sp)
                            o["sharedGuid"] = sp.GuidValue.ToString();
                        arr.Add(o);
                    }
                    return new JsonObject { ["count"] = arr.Count, ["parameters"] = arr };
                });
        }
    }
}
