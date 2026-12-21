using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Autodesk.Revit.DB;
using RevitMcp.Core;
using RevitMcp.Mcp;

namespace RevitMcp.Tools
{
    public static class AnalysisTools
    {
        private static void Walk(GeometryElement ge, ref int solids, ref double vol, ref double area, ref int faces, ref int curves)
        {
            if (ge == null) return;
            foreach (var go in ge)
            {
                switch (go)
                {
                    case Solid s when s.Volume > 1e-9:
                        solids++; vol += s.Volume; area += s.SurfaceArea; faces += s.Faces.Size; break;
                    case GeometryInstance gi:
                        Walk(gi.GetInstanceGeometry(), ref solids, ref vol, ref area, ref faces, ref curves); break;
                    case Curve _:
                        curves++; break;
                }
            }
        }

        public static void Register(ToolRegistry r)
        {
            const string C = "Analysis";

            r.Add("element_geometry", C, "Geometry summary per element: solid count, volume (m3), surface area (m2), face count, bounding box.",
                S.Obj(S.P("ids", S.Ids("Elements"), true),
                      S.P("detailLevel", S.Str("Detail level (default Fine)", "Coarse", "Medium", "Fine"))),
                (c, a) =>
                {
                    var opt = new Options { DetailLevel = Args.Enum(a, "detailLevel", ViewDetailLevel.Fine), ComputeReferences = false, IncludeNonVisibleObjects = false };
                    var arr = new JsonArray();
                    foreach (var id in Args.Ids(a, "ids", true))
                    {
                        var e = c.GetElement(id);
                        int solids = 0, faces = 0, curves = 0; double vol = 0, area = 0;
                        Walk(e.get_Geometry(opt), ref solids, ref vol, ref area, ref faces, ref curves);
                        arr.Add(new JsonObject
                        {
                            ["id"] = id.Value, ["solids"] = solids, ["volumeM3"] = U.ToM3(vol), ["surfaceAreaM2"] = U.ToM2(area),
                            ["faces"] = faces, ["curves"] = curves, ["boundingBox"] = RevitHelpers.BBoxJson(e.get_BoundingBox(null))
                        });
                    }
                    return new JsonObject { ["elements"] = arr };
                });

            const string setDesc = "Element set: same filters as elements_query (ids, categories, className, levelId, parameterFilters...)";
            var setSchema = RevitHelpers.QuerySchemaProps(); setSchema["description"] = setDesc;
            var setSchemaB = RevitHelpers.QuerySchemaProps(); setSchemaB["description"] = setDesc;

            r.Add("clash_detect", C,
                "Quick clash check inside the current model (links are not included) between set A and set B. mode=geometry uses solid intersection " +
                "(ElementIntersectsElementFilter); mode=bbox uses bounding boxes (faster, rougher). toleranceMm expands boxes for clearance checks. " +
                "'point' is the centre of the overlap of the two bounding boxes (approximate). For full coordination use Navisworks.",
                S.Obj(S.P("setA", setSchema, true), S.P("setB", setSchemaB, true),
                      S.P("mode", S.Str("Detection mode (default geometry)", "geometry", "bbox")),
                      S.P("toleranceMm", S.Num("Bounding-box expansion in mm (default 0)")),
                      S.P("limit", S.Int("Max clash pairs (default 300)"))),
                (c, a) =>
                {
                    var doc = c.Doc;
                    var A = RevitHelpers.Query(doc, Args.Get(a, "setA") as JsonObject).ToList();
                    var bIds = RevitHelpers.Query(doc, Args.Get(a, "setB") as JsonObject).Select(e => e.Id).ToList();
                    var res = new JsonObject { ["setACount"] = A.Count, ["setBCount"] = bIds.Count };
                    var pairs = new JsonArray();
                    if (A.Count == 0 || bIds.Count == 0) { res["clashes"] = pairs; return res; }
                    bool geo = Args.Str(a, "mode", "geometry") != "bbox";
                    double tol = U.FromMm(Args.NumOr(a, "toleranceMm", 0));
                    int limit = Args.Int(a, "limit", 300);
                    var seen = new HashSet<(long, long)>();
                    int skipped = 0;
                    var t = new XYZ(tol, tol, tol);
                    foreach (var ea in A)
                    {
                        if (pairs.Count >= limit) break;
                        var bb = ea.get_BoundingBox(null);
                        if (bb == null) continue;
                        var outline = new Outline(bb.Min - t, bb.Max + t);
                        var col = new FilteredElementCollector(doc, bIds).WherePasses(new BoundingBoxIntersectsFilter(outline));
                        IList<Element> hits;
                        if (geo)
                        {
                            try { hits = col.WherePasses(new ElementIntersectsElementFilter(ea)).ToElements(); }
                            catch { skipped++; continue; }
                        }
                        else hits = col.ToElements();
                        foreach (var eb in hits)
                        {
                            if (eb.Id == ea.Id) continue;
                            long x = ea.Id.Value, y = eb.Id.Value;
                            if (!seen.Add((Math.Min(x, y), Math.Max(x, y)))) continue;
                            XYZ pt = null;
                            var bb2 = eb.get_BoundingBox(null);
                            if (bb2 != null)
                            {
                                var lo = new XYZ(Math.Max(bb.Min.X, bb2.Min.X), Math.Max(bb.Min.Y, bb2.Min.Y), Math.Max(bb.Min.Z, bb2.Min.Z));
                                var hi = new XYZ(Math.Min(bb.Max.X, bb2.Max.X), Math.Min(bb.Max.Y, bb2.Max.Y), Math.Min(bb.Max.Z, bb2.Max.Z));
                                pt = (lo + hi) / 2;
                            }
                            pairs.Add(new JsonObject { ["a"] = RevitHelpers.Summary(ea), ["b"] = RevitHelpers.Summary(eb), ["point"] = U.Pt(pt) });
                            if (pairs.Count >= limit) break;
                        }
                    }
                    res["clashCount"] = pairs.Count;
                    res["limitReached"] = pairs.Count >= limit;
                    res["skippedWithoutSolids"] = skipped;
                    res["clashes"] = pairs;
                    return res;
                });

            r.Add("model_statistics", C, "Model health overview: element counts by category, families, views, sheets, warnings, links, file size.",
                S.Obj(S.P("topCategories", S.Int("Number of categories to list (default 30)"))),
                (c, a) =>
                {
                    var doc = c.Doc;
                    var inst = new FilteredElementCollector(doc).WhereElementIsNotElementType().Where(e => e.Category != null).ToList();
                    var by = new JsonObject();
                    foreach (var g in inst.GroupBy(e => e.Category.Name).OrderByDescending(g => g.Count()).Take(Args.Int(a, "topCategories", 30)))
                        by[g.Key] = g.Count();
                    var views = new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>().ToList();
                    var o = new JsonObject
                    {
                        ["title"] = doc.Title,
                        ["elementsWithCategory"] = inst.Count,
                        ["families"] = new FilteredElementCollector(doc).OfClass(typeof(Family)).GetElementCount(),
                        ["inPlaceFamilies"] = new FilteredElementCollector(doc).OfClass(typeof(Family)).Cast<Family>().Count(f => f.IsInPlace),
                        ["views"] = views.Count(v => !v.IsTemplate && !(v is ViewSheet)),
                        ["viewTemplates"] = views.Count(v => v.IsTemplate),
                        ["sheets"] = views.Count(v => v is ViewSheet),
                        ["viewsNotOnSheets"] = views.Count(v => !v.IsTemplate && !(v is ViewSheet) && v.CanBePrinted &&
                                                               string.IsNullOrEmpty(v.get_Parameter(BuiltInParameter.VIEWER_SHEET_NUMBER)?.AsString()?.Trim('-'))),
                        ["warnings"] = doc.GetWarnings().Count,
                        ["revitLinks"] = new FilteredElementCollector(doc).OfClass(typeof(RevitLinkInstance)).GetElementCount(),
                        ["cadImports"] = new FilteredElementCollector(doc).OfClass(typeof(ImportInstance)).GetElementCount(),
                        ["groups"] = new FilteredElementCollector(doc).OfClass(typeof(Group)).GetElementCount(),
                        ["byCategory"] = by
                    };
                    try { if (File.Exists(doc.PathName)) o["fileSizeMB"] = Math.Round(new FileInfo(doc.PathName).Length / 1048576.0, 2); } catch { }
                    return o;
                });
        }
    }
}
