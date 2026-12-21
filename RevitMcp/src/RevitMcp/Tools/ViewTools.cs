using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Autodesk.Revit.DB;
using RevitMcp.Core;
using RevitMcp.Mcp;

namespace RevitMcp.Tools
{
    public static class ViewTools
    {
        private static ViewFamilyType Vft(Document doc, ViewFamily f) =>
            new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>().FirstOrDefault(t => t.ViewFamily == f)
            ?? throw new McpToolException($"No ViewFamilyType for {f}.");

        private static BoundingBoxXYZ UnionBox(Document doc, IEnumerable<ElementId> ids, double pad)
        {
            XYZ min = null, max = null;
            foreach (var id in ids)
            {
                var bb = doc.GetElement(id)?.get_BoundingBox(null);
                if (bb == null) continue;
                min = min == null ? bb.Min : new XYZ(Math.Min(min.X, bb.Min.X), Math.Min(min.Y, bb.Min.Y), Math.Min(min.Z, bb.Min.Z));
                max = max == null ? bb.Max : new XYZ(Math.Max(max.X, bb.Max.X), Math.Max(max.Y, bb.Max.Y), Math.Max(max.Z, bb.Max.Z));
            }
            if (min == null) throw new McpToolException("Elements have no bounding box.");
            var p = new XYZ(pad, pad, pad);
            return new BoundingBoxXYZ { Min = min - p, Max = max + p };
        }

        private static JsonObject ViewJson(View v)
        {
            var o = new JsonObject
            {
                ["id"] = v.Id.Value, ["name"] = v.Name, ["viewType"] = v.ViewType.ToString(), ["isTemplate"] = v.IsTemplate
            };
            if (v is ViewPlan vp && vp.GenLevel != null) o["level"] = vp.GenLevel.Name;
            try { o["scale"] = v.Scale; } catch { }
            if (v.ViewTemplateId != ElementId.InvalidElementId) o["templateId"] = v.ViewTemplateId.Value;
            var sheet = v.get_Parameter(BuiltInParameter.VIEWER_SHEET_NUMBER)?.AsString();
            if (!string.IsNullOrEmpty(sheet) && sheet != "---") o["sheetNumber"] = sheet;
            return o;
        }

        public static void Register(ToolRegistry r)
        {
            const string C = "Views";

            r.Add("views_list", C, "List views (plans, sections, 3D, schedules, sheets, legends...) with level, scale, template and sheet placement.",
                S.Obj(S.P("viewType", S.Str("ViewType filter, e.g. FloorPlan, CeilingPlan, Section, Elevation, ThreeD, Schedule, DrawingSheet, Legend, EngineeringPlan, AreaPlan")),
                      S.P("nameContains", S.Str("Name contains")),
                      S.P("includeTemplates", S.Bool("Include view templates (default false)")),
                      S.P("templatesOnly", S.Bool("Only view templates")),
                      S.P("limit", S.Int("Max results (default 500)"))),
                (c, a) =>
                {
                    var vt = Args.Str(a, "viewType");
                    ViewType? vtype = vt == null ? (ViewType?)null : Args.Enum(a, "viewType", ViewType.Undefined);
                    bool inclT = Args.Bool(a, "includeTemplates", false), onlyT = Args.Bool(a, "templatesOnly", false);
                    var nc = Args.Str(a, "nameContains");
                    var list = new FilteredElementCollector(c.Doc).OfClass(typeof(View)).Cast<View>()
                        .Where(v => onlyT ? v.IsTemplate : (inclT || !v.IsTemplate))
                        .Where(v => vtype == null || v.ViewType == vtype)
                        .Where(v => nc == null || v.Name.IndexOf(nc, StringComparison.OrdinalIgnoreCase) >= 0)
                        .OrderBy(v => v.ViewType.ToString()).ThenBy(v => v.Name).ToList();
                    var arr = new JsonArray();
                    foreach (var v in list.Take(Args.Int(a, "limit", 500))) arr.Add(ViewJson(v));
                    return new JsonObject { ["total"] = list.Count, ["views"] = arr };
                });

            r.Add("view_create_plan", C, "Create a floor, ceiling or structural plan view for a level. (Area plans need an area scheme: use api_invoke ViewPlan.CreateAreaPlan.)",
                S.Obj(S.P("levelId", S.Id("Level"), true),
                      S.P("viewFamily", S.Str("Plan kind (default FloorPlan)", "FloorPlan", "CeilingPlan", "StructuralPlan")),
                      S.P("name", S.Str("View name")), S.P("templateId", S.Id("View template to assign"))),
                (c, a) =>
                {
                    var doc = c.Doc;
                    var vf = Args.Enum(a, "viewFamily", ViewFamily.FloorPlan);
                    if (vf != ViewFamily.FloorPlan && vf != ViewFamily.CeilingPlan && vf != ViewFamily.StructuralPlan)
                        throw new McpToolException("viewFamily must be FloorPlan, CeilingPlan or StructuralPlan.");
                    var v = ViewPlan.Create(doc, Vft(doc, vf).Id, Args.ReqId(a, "levelId"));
                    var name = Args.Str(a, "name"); if (name != null) v.Name = name;
                    var t = Args.Id(a, "templateId"); if (t != null) v.ViewTemplateId = t;
                    return ViewJson(v);
                }, ToolMode.Write);

            r.Add("view_create_3d", C, "Create an isometric 3D view, optionally with a section box around given elements.",
                S.Obj(S.P("name", S.Str("View name")), S.P("sectionBoxElementIds", S.Ids("Crop a section box to these elements")),
                      S.P("paddingMm", S.Num("Section box padding in mm (default 500)"))),
                (c, a) =>
                {
                    var doc = c.Doc;
                    var v = View3D.CreateIsometric(doc, Vft(doc, ViewFamily.ThreeDimensional).Id);
                    var name = Args.Str(a, "name"); if (name != null) v.Name = name;
                    var ids = Args.Ids(a, "sectionBoxElementIds");
                    if (ids.Count > 0) v.SetSectionBox(UnionBox(doc, ids, U.FromMm(Args.NumOr(a, "paddingMm", 500))));
                    return ViewJson(v);
                }, ToolMode.Write);

            r.Add("view_create_section", C, "Create a section view along a plan line (start->end, mm). The view looks perpendicular to the line; use flip to look the other way.",
                S.Obj(S.P("start", S.Point("Line start"), true), S.P("end", S.Point("Line end"), true),
                      S.P("bottomMm", S.Num("Bottom elevation (default 0)")), S.P("topMm", S.Num("Top elevation (default 10000)")),
                      S.P("depthMm", S.Num("Far clip depth (default 5000)")), S.P("flip", S.Bool("Look the opposite way")),
                      S.P("name", S.Str("View name"))),
                (c, a) =>
                {
                    var doc = c.Doc;
                    var p = Args.PointMm(a, "start"); var q = Args.PointMm(a, "end");
                    if (Args.Bool(a, "flip", false)) { var tmp = p; p = q; q = tmp; }
                    p = new XYZ(p.X, p.Y, 0); q = new XYZ(q.X, q.Y, 0);
                    var w = p.DistanceTo(q);
                    if (w < 1e-6) throw new McpToolException("Start and end must differ.");
                    var dir = (q - p).Normalize(); var up = XYZ.BasisZ; var viewDir = dir.CrossProduct(up);
                    var t = Transform.Identity; t.Origin = (p + q) / 2; t.BasisX = dir; t.BasisY = up; t.BasisZ = viewDir;
                    var box = new BoundingBoxXYZ
                    {
                        Transform = t,
                        Min = new XYZ(-w / 2, U.FromMm(Args.NumOr(a, "bottomMm", 0)), -U.FromMm(Args.NumOr(a, "depthMm", 5000))),
                        Max = new XYZ(w / 2, U.FromMm(Args.NumOr(a, "topMm", 10000)), 0)
                    };
                    var v = ViewSection.CreateSection(doc, Vft(doc, ViewFamily.Section).Id, box);
                    var name = Args.Str(a, "name"); if (name != null) v.Name = name;
                    return ViewJson(v);
                }, ToolMode.Write);

            r.Add("view_duplicate", C, "Duplicate a view.",
                S.Obj(S.P("viewId", S.Id("View"), true),
                      S.P("option", S.Str("Duplicate option (default Duplicate)", "Duplicate", "WithDetailing", "AsDependent")),
                      S.P("name", S.Str("New name"))),
                (c, a) =>
                {
                    var v = c.GetElement<View>(Args.ReqId(a, "viewId"));
                    var opt = Args.Enum(a, "option", ViewDuplicateOption.Duplicate);
                    if (!v.CanViewBeDuplicated(opt)) throw new McpToolException($"View cannot be duplicated with option {opt}.");
                    var nv = (View)c.Doc.GetElement(v.Duplicate(opt));
                    var name = Args.Str(a, "name"); if (name != null) nv.Name = name;
                    return ViewJson(nv);
                }, ToolMode.Write);

            r.Add("view_set_active", C, "Open/activate a view in the Revit UI (active document).",
                S.Obj(S.P("viewId", S.Id("View"), true)),
                (c, a) =>
                {
                    var ui = c.RequireActiveUiDoc();
                    var v = ui.Document.GetElement(Args.ReqId(a, "viewId")) as View ?? throw new McpToolException("View not found in the active document.");
                    if (v.IsTemplate) throw new McpToolException("View templates cannot be opened.");
                    ui.RequestViewChange(v);
                    return new JsonObject { ["requested"] = v.Name };
                });

            r.Add("view_apply_template", C, "Assign (or remove with templateId = -1) a view template on views.",
                S.Obj(S.P("viewIds", S.Ids("Views"), true), S.P("templateId", S.Id("View template, -1 to remove"), true)),
                (c, a) =>
                {
                    var tid = Args.ReqId(a, "templateId");
                    var ids = Args.Ids(a, "viewIds", true);
                    foreach (var id in ids) c.GetElement<View>(id).ViewTemplateId = tid;
                    return new JsonObject { ["updated"] = ids.Count };
                }, ToolMode.Write);

            r.Add("view_visibility", C, "Hide/isolate/unhide elements or categories in a view. Temporary modes match the sunglasses (Temporary Hide/Isolate).",
                S.Obj(S.P("action", S.Str("Operation", "isolate_temporary", "hide_temporary", "isolate_categories_temporary", "hide_categories_temporary",
                          "reset_temporary", "hide", "unhide", "hide_categories", "unhide_categories"), true),
                      S.P("ids", S.Ids("Elements")), S.P("categories", S.StrArr("Categories")),
                      S.P("viewId", S.Id("View (default active view)"))),
                (c, a) =>
                {
                    var doc = c.Doc;
                    var v = RevitHelpers.ResolveView(doc, Args.Id(a, "viewId"));
                    var ids = Args.Ids(a, "ids");
                    var cats = Args.Strs(a, "categories").Select(n => RevitHelpers.ResolveCategory(doc, n).Id).ToList();
                    var action = Args.ReqStr(a, "action");
                    switch (action)
                    {
                        case "isolate_temporary": v.IsolateElementsTemporary(ids); break;
                        case "hide_temporary": v.HideElementsTemporary(ids); break;
                        case "isolate_categories_temporary": v.IsolateCategoriesTemporary(cats); break;
                        case "hide_categories_temporary": v.HideCategoriesTemporary(cats); break;
                        case "reset_temporary": v.DisableTemporaryViewMode(TemporaryViewMode.TemporaryHideIsolate); break;
                        case "hide": v.HideElements(ids); break;
                        case "unhide": v.UnhideElements(ids); break;
                        case "hide_categories": foreach (var cid in cats) v.SetCategoryHidden(cid, true); break;
                        case "unhide_categories": foreach (var cid in cats) v.SetCategoryHidden(cid, false); break;
                        default: throw new McpToolException("Unknown action " + action);
                    }
                    return new JsonObject { ["view"] = v.Name, ["action"] = action };
                }, ToolMode.Write);

            r.Add("view_override_graphics", C, "Override element (or category) graphics in a view: colour (lines + solid surface fill), line weight, transparency, halftone. reset=true clears overrides.",
                S.Obj(S.P("ids", S.Ids("Elements")), S.P("categories", S.StrArr("Categories to override")),
                      S.P("viewId", S.Id("View (default active view)")),
                      S.P("color", S.Any("[r,g,b] or \"#RRGGBB\"")),
                      S.P("solidFill", S.Bool("Apply solid surface/cut fill in the colour (default true)")),
                      S.P("lineWeight", S.Int("Projection line weight 1-16")),
                      S.P("transparency", S.Int("Surface transparency 0-100")),
                      S.P("halftone", S.Bool("Halftone")),
                      S.P("reset", S.Bool("Remove overrides instead"))),
                (c, a) =>
                {
                    var doc = c.Doc;
                    var v = RevitHelpers.ResolveView(doc, Args.Id(a, "viewId"));
                    var ogs = new OverrideGraphicSettings();
                    if (!Args.Bool(a, "reset", false))
                    {
                        var col = RevitHelpers.ParseColor(Args.Get(a, "color"));
                        if (col != null)
                        {
                            ogs.SetProjectionLineColor(col); ogs.SetCutLineColor(col);
                            if (Args.Bool(a, "solidFill", true))
                            {
                                var fill = RevitHelpers.SolidFillPatternId(doc);
                                ogs.SetSurfaceForegroundPatternId(fill); ogs.SetSurfaceForegroundPatternColor(col);
                                ogs.SetCutForegroundPatternId(fill); ogs.SetCutForegroundPatternColor(col);
                            }
                        }
                        if (Args.Has(a, "lineWeight")) ogs.SetProjectionLineWeight(Math.Min(16, Math.Max(1, Args.Int(a, "lineWeight", 1))));
                        if (Args.Has(a, "transparency")) ogs.SetSurfaceTransparency(Math.Min(100, Math.Max(0, Args.Int(a, "transparency", 0))));
                        if (Args.Has(a, "halftone")) ogs.SetHalftone(Args.Bool(a, "halftone", false));
                    }
                    var ids = Args.Ids(a, "ids");
                    foreach (var id in ids) v.SetElementOverrides(id, ogs);
                    var cats = Args.Strs(a, "categories");
                    foreach (var n in cats) v.SetCategoryOverrides(RevitHelpers.ResolveCategory(doc, n).Id, ogs);
                    return new JsonObject { ["view"] = v.Name, ["elements"] = ids.Count, ["categories"] = cats.Count };
                }, ToolMode.Write);

            r.Add("view_zoom_to_elements", C, "Zoom the UI to show elements (switches view if needed). Active document only.",
                S.Obj(S.P("ids", S.Ids("Elements"), true)),
                (c, a) =>
                {
                    var ui = c.RequireActiveUiDoc();
                    var ids = Args.Ids(a, "ids", true);
                    ui.ShowElements(ids);
                    return new JsonObject { ["shown"] = ids.Count };
                });

            r.Add("view_filters_list", C, "List view filters (ParameterFilterElement / SelectionFilterElement) and which views use them.",
                S.Obj(), (c, a) =>
                {
                    var doc = c.Doc;
                    var filters = new FilteredElementCollector(doc).OfClass(typeof(FilterElement)).Cast<FilterElement>().ToList();
                    var usage = new Dictionary<long, List<string>>();
                    foreach (var v in new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>())
                    {
                        if (!v.AreGraphicsOverridesAllowed()) continue;
                        try
                        {
                            foreach (var fid in v.GetFilters())
                            {
                                if (!usage.TryGetValue(fid.Value, out var l)) usage[fid.Value] = l = new List<string>();
                                l.Add(v.Name);
                            }
                        }
                        catch { }
                    }
                    var arr = new JsonArray();
                    foreach (var f in filters)
                        arr.Add(new JsonObject
                        {
                            ["id"] = f.Id.Value, ["name"] = f.Name, ["class"] = f.GetType().Name,
                            ["usedInViews"] = J.Strs(usage.TryGetValue(f.Id.Value, out var lv) ? lv : new List<string>())
                        });
                    return new JsonObject { ["filters"] = arr };
                });
        }
    }
}
