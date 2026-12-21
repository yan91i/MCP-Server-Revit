using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Autodesk.Revit.DB;
using RevitMcp.Core;
using RevitMcp.Mcp;

namespace RevitMcp.Tools
{
    public static class QueryTools
    {
        public static void Register(ToolRegistry r)
        {
            const string C = "Query";

            r.Add("elements_query", C,
                "Find elements with filters (category, class, level, view, family/type name, parameter conditions). Returns summaries, optional parameter values, and paging. Use countOnly for statistics.",
                ToolUtil.With(RevitHelpers.QuerySchemaProps(),
                    S.P("parameters", S.StrArr("Parameter names whose display values should be returned for each element")),
                    S.P("limit", S.Int("Max elements to return (default 200)")),
                    S.P("offset", S.Int("Skip this many results (paging)")),
                    S.P("countOnly", S.Bool("Return only total and counts per category"))),
                (c, a) =>
                {
                    var all = RevitHelpers.Query(c.Doc, a).ToList();
                    var res = new JsonObject { ["total"] = all.Count };
                    if (Args.Bool(a, "countOnly", false))
                    {
                        var by = new JsonObject();
                        foreach (var g in all.GroupBy(e => e.Category?.Name ?? "(none)").OrderByDescending(g => g.Count())) by[g.Key] = g.Count();
                        res["byCategory"] = by;
                        return res;
                    }
                    int limit = Args.Int(a, "limit", c.Settings.DefaultLimit), offset = Args.Int(a, "offset", 0);
                    var names = Args.Strs(a, "parameters");
                    var arr = new JsonArray();
                    foreach (var e in all.Skip(offset).Take(limit))
                    {
                        var o = RevitHelpers.Summary(e);
                        if (names.Count > 0)
                        {
                            var po = new JsonObject();
                            foreach (var n in names) po[n] = RevitHelpers.ParamDisplay(RevitHelpers.FindParam(e, n, true));
                            o["parameters"] = po;
                        }
                        arr.Add(o);
                    }
                    res["offset"] = offset;
                    res["returned"] = arr.Count;
                    res["hasMore"] = offset + arr.Count < all.Count;
                    res["elements"] = arr;
                    return res;
                });

            r.Add("element_get", C, "Full details of elements: location, bounding box, workset, host, phase, and all instance (optionally type) parameters. Request at most ~20 ids per call.",
                S.Obj(S.P("ids", S.Ids("Elements"), true),
                      S.P("includeParameters", S.Bool("Include instance parameters (default true)")),
                      S.P("includeTypeParameters", S.Bool("Include type parameters (default false)"))),
                (c, a) =>
                {
                    var arr = new JsonArray();
                    foreach (var id in Args.Ids(a, "ids", true))
                    {
                        var e = c.Doc.GetElement(id);
                        arr.Add(e == null ? new JsonObject { ["id"] = id.Value, ["error"] = "not found" }
                                          : RevitHelpers.Detail(e, Args.Bool(a, "includeParameters", true), Args.Bool(a, "includeTypeParameters", false)));
                    }
                    return new JsonObject { ["elements"] = arr };
                });

            r.Add("element_types_list", C, "List element types (family symbols / system types) e.g. wall types, door types, duct types. Use the returned ids for creation or change-type tools.",
                S.Obj(S.P("categories", S.StrArr("Category names, e.g. OST_Walls, OST_Doors")),
                      S.P("className", S.Str("Type class, e.g. WallType, FloorType, FamilySymbol, DuctType, PipeType, ViewFamilyType")),
                      S.P("familyName", S.Str("Exact family name")),
                      S.P("nameContains", S.Str("Type name contains")),
                      S.P("limit", S.Int("Max results (default 500)"))),
                (c, a) =>
                {
                    var q = (JsonObject)a.DeepClone();
                    q["elementTypes"] = true;
                    var arr = new JsonArray();
                    var list = RevitHelpers.Query(c.Doc, q).ToList();
                    foreach (var e in list.Take(Args.Int(a, "limit", 500)))
                    {
                        var o = new JsonObject
                        {
                            ["id"] = e.Id.Value, ["name"] = RevitHelpers.SafeName(e), ["familyName"] = (e as ElementType)?.FamilyName,
                            ["category"] = e.Category?.Name, ["class"] = e.GetType().Name
                        };
                        if (e is FamilySymbol fs) o["isActive"] = fs.IsActive;
                        arr.Add(o);
                    }
                    return new JsonObject { ["total"] = list.Count, ["types"] = arr };
                });

            r.Add("categories_list", C, "List document categories with BuiltInCategory names, type (Model/Annotation/AnalyticalModel/Internal) and optional element counts.",
                S.Obj(S.P("withCounts", S.Bool("Count placed instances per category (slower, default false)")),
                      S.P("categoryType", S.Str("Filter by category type", "Model", "Annotation", "AnalyticalModel", "Internal"))),
                (c, a) =>
                {
                    var doc = c.Doc;
                    bool counts = Args.Bool(a, "withCounts", false);
                    var typeFilter = Args.Str(a, "categoryType");
                    Dictionary<long, int> map = null;
                    if (counts)
                        map = new FilteredElementCollector(doc).WhereElementIsNotElementType()
                            .Where(e => e.Category != null).GroupBy(e => e.Category.Id.Value).ToDictionary(g => g.Key, g => g.Count());
                    var arr = new JsonArray();
                    foreach (Category cat in doc.Settings.Categories)
                    {
                        if (typeFilter != null && !string.Equals(cat.CategoryType.ToString(), typeFilter, StringComparison.OrdinalIgnoreCase)) continue;
                        var o = new JsonObject { ["name"] = cat.Name, ["id"] = cat.Id.Value, ["categoryType"] = cat.CategoryType.ToString() };
                        try { o["builtInCategory"] = cat.BuiltInCategory.ToString(); } catch { }
                        if (map != null) o["count"] = map.TryGetValue(cat.Id.Value, out var n) ? n : 0;
                        arr.Add(o);
                    }
                    return new JsonObject { ["categories"] = arr };
                });
        }
    }
}
