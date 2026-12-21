using System;
using System.Linq;
using System.Text.Json.Nodes;
using Autodesk.Revit.DB;
using RevitMcp.Core;
using RevitMcp.Mcp;

namespace RevitMcp.Tools
{
    public static class SheetScheduleTools
    {
        public static void Register(ToolRegistry r)
        {
            const string C = "Sheets & Schedules";

            r.Add("sheets_list", C, "List sheets with number, name and placed views.",
                S.Obj(S.P("nameContains", S.Str("Sheet number or name contains"))),
                (c, a) =>
                {
                    var doc = c.Doc;
                    var nc = Args.Str(a, "nameContains");
                    var arr = new JsonArray();
                    foreach (var s in new FilteredElementCollector(doc).OfClass(typeof(ViewSheet)).Cast<ViewSheet>()
                                 .Where(s => !s.IsTemplate)
                                 .Where(s => nc == null || (s.SheetNumber + " " + s.Name).IndexOf(nc, StringComparison.OrdinalIgnoreCase) >= 0)
                                 .OrderBy(s => s.SheetNumber))
                    {
                        var views = new JsonArray();
                        foreach (var vid in s.GetAllPlacedViews())
                        {
                            var v = doc.GetElement(vid) as View;
                            views.Add(new JsonObject { ["id"] = vid.Value, ["name"] = v?.Name, ["viewType"] = v?.ViewType.ToString() });
                        }
                        arr.Add(new JsonObject { ["id"] = s.Id.Value, ["number"] = s.SheetNumber, ["name"] = s.Name, ["isPlaceholder"] = s.IsPlaceholder, ["views"] = views });
                    }
                    return new JsonObject { ["count"] = arr.Count, ["sheets"] = arr };
                });

            r.Add("sheet_create", C, "Create a sheet. Title block defaults to the first loaded title block type.",
                S.Obj(S.P("number", S.Str("Sheet number"), true), S.P("name", S.Str("Sheet name"), true),
                      S.P("titleBlockTypeId", S.Id("Title block type"))),
                (c, a) =>
                {
                    var doc = c.Doc;
                    var tb = Args.Id(a, "titleBlockTypeId") ??
                             new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_TitleBlocks).WhereElementIsElementType().FirstElementId() ??
                             ElementId.InvalidElementId;
                    var s = ViewSheet.Create(doc, tb);
                    s.SheetNumber = Args.ReqStr(a, "number");
                    s.Name = Args.ReqStr(a, "name");
                    return new JsonObject { ["sheetId"] = s.Id.Value, ["number"] = s.SheetNumber, ["name"] = s.Name };
                }, ToolMode.Write);

            r.Add("sheet_place_view", C, "Place a view (or schedule) on a sheet. Point is in sheet coordinates (mm); default = sheet centre.",
                S.Obj(S.P("sheetId", S.Id("Sheet"), true), S.P("viewId", S.Id("View or schedule"), true), S.P("point", S.Point("Location on sheet"))),
                (c, a) =>
                {
                    var doc = c.Doc;
                    var sheet = c.GetElement<ViewSheet>(Args.ReqId(a, "sheetId"));
                    var view = c.GetElement<View>(Args.ReqId(a, "viewId"));
                    XYZ pt;
                    if (Args.Has(a, "point")) pt = Args.PointMm(a, "point");
                    else { var o = sheet.Outline; pt = new XYZ((o.Min.U + o.Max.U) / 2, (o.Min.V + o.Max.V) / 2, 0); }
                    if (view is ViewSchedule)
                        return new JsonObject { ["scheduleInstanceId"] = ScheduleSheetInstance.Create(doc, sheet.Id, view.Id, pt).Id.Value };
                    if (!Viewport.CanAddViewToSheet(doc, sheet.Id, view.Id))
                        throw new McpToolException("This view cannot be placed on the sheet (already placed elsewhere, or a template).");
                    return new JsonObject { ["viewportId"] = Viewport.Create(doc, sheet.Id, view.Id, pt).Id.Value };
                }, ToolMode.Write);

            r.Add("schedules_list", C, "List schedules (excluding revision schedules on title blocks).",
                S.Obj(), (c, a) =>
                {
                    var arr = new JsonArray();
                    foreach (var vs in new FilteredElementCollector(c.Doc).OfClass(typeof(ViewSchedule)).Cast<ViewSchedule>()
                                 .Where(v => !v.IsTemplate && !v.IsTitleblockRevisionSchedule).OrderBy(v => v.Name))
                    {
                        var cat = Category.GetCategory(c.Doc, vs.Definition.CategoryId);
                        arr.Add(new JsonObject { ["id"] = vs.Id.Value, ["name"] = vs.Name, ["category"] = cat?.Name, ["fields"] = vs.Definition.GetFieldCount() });
                    }
                    return new JsonObject { ["schedules"] = arr };
                });

            r.Add("schedule_get_data", C, "Read the displayed table of a schedule (header + body cells as text), with paging.",
                S.Obj(S.P("scheduleId", S.Id("Schedule view"), true),
                      S.P("maxRows", S.Int("Max body rows (default 500)")), S.P("offset", S.Int("First body row to return (default 0)"))),
                (c, a) =>
                {
                    var vs = c.GetElement<ViewSchedule>(Args.ReqId(a, "scheduleId"));
                    var td = vs.GetTableData();
                    var res = new JsonObject { ["name"] = vs.Name };
                    var header = td.GetSectionData(SectionType.Header);
                    if (header != null && header.NumberOfRows > 0)
                        res["title"] = vs.GetCellText(SectionType.Header, header.FirstRowNumber, header.FirstColumnNumber);
                    var body = td.GetSectionData(SectionType.Body);
                    int max = Args.Int(a, "maxRows", 500), offset = Math.Max(0, Args.Int(a, "offset", 0));
                    var rows = new JsonArray();
                    for (int r0 = body.FirstRowNumber + offset; r0 <= body.LastRowNumber && rows.Count < max; r0++)
                    {
                        var row = new JsonArray();
                        for (int c0 = body.FirstColumnNumber; c0 <= body.LastColumnNumber; c0++) row.Add(vs.GetCellText(SectionType.Body, r0, c0));
                        rows.Add(row);
                    }
                    res["rowCount"] = body.NumberOfRows;
                    res["columnCount"] = body.NumberOfColumns;
                    res["offset"] = offset;
                    res["hasMore"] = offset + rows.Count < body.NumberOfRows;
                    res["rows"] = rows;
                    return res;
                });

            r.Add("schedule_create", C, "Create a schedule for a category with the given field names (as shown in the Revit Fields dialog).",
                S.Obj(S.P("category", S.Str("Category, e.g. OST_Doors"), true), S.P("name", S.Str("Schedule name")),
                      S.P("fields", S.StrArr("Field names in order"), true)),
                (c, a) =>
                {
                    var doc = c.Doc;
                    var cat = RevitHelpers.ResolveCategory(doc, Args.ReqStr(a, "category"));
                    var vs = ViewSchedule.CreateSchedule(doc, cat.Id);
                    var name = Args.Str(a, "name"); if (name != null) vs.Name = name;
                    var def = vs.Definition;
                    var available = def.GetSchedulableFields();
                    var missing = new JsonArray();
                    foreach (var f in Args.Strs(a, "fields"))
                    {
                        var sf = available.FirstOrDefault(x => string.Equals(x.GetName(doc), f, StringComparison.OrdinalIgnoreCase));
                        if (sf == null) missing.Add(f); else def.AddField(sf);
                    }
                    var res = new JsonObject { ["scheduleId"] = vs.Id.Value, ["name"] = vs.Name, ["missingFields"] = missing };
                    if (missing.Count > 0) res["availableFields"] = J.Strs(available.Select(x => x.GetName(doc)).Distinct().OrderBy(x => x).Take(300));
                    return res;
                }, ToolMode.Write);
        }
    }
}
