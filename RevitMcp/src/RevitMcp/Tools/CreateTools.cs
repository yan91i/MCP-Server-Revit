using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using RevitMcp.Core;
using RevitMcp.Mcp;

namespace RevitMcp.Tools
{
    public static class CreateTools
    {
        private static XYZ ProjectToViewPlane(View v, XYZ p)
        {
            var n = v.ViewDirection; var o = v.Origin;
            return p - n * (p - o).DotProduct(n);
        }

        private static FamilySymbol ResolveSymbol(Document doc, JsonObject a)
        {
            var sid = Args.Id(a, "symbolId");
            if (sid != null) return doc.GetElement(sid) as FamilySymbol ?? throw new McpToolException($"Element {sid.Value} is not a FamilySymbol.");
            var fam = Args.Str(a, "familyName"); var typ = Args.Str(a, "typeName");
            if (fam == null) throw new McpToolException("Provide 'symbolId' or 'familyName' (+ optional 'typeName').");
            return new FilteredElementCollector(doc).OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>()
                       .FirstOrDefault(s => string.Equals(s.FamilyName, fam, StringComparison.OrdinalIgnoreCase) &&
                                            (typ == null || string.Equals(s.Name, typ, StringComparison.OrdinalIgnoreCase)))
                   ?? throw new McpToolException($"Family type '{fam}:{typ}' is not loaded. Use family_load or families_list.");
        }

        public static void Register(ToolRegistry r)
        {
            const string C = "Create";

            r.Add("level_create", C, "Create a level at an elevation (mm). Optionally create its floor plan view.",
                S.Obj(S.P("elevationMm", S.Num("Elevation in mm"), true), S.P("name", S.Str("Level name")),
                      S.P("createPlanView", S.Bool("Also create a floor plan (default true)"))),
                (c, a) =>
                {
                    var doc = c.Doc;
                    var lvl = Level.Create(doc, U.FromMm(Args.ReqNum(a, "elevationMm")));
                    var name = Args.Str(a, "name"); if (!string.IsNullOrWhiteSpace(name)) lvl.Name = name;
                    var o = new JsonObject { ["levelId"] = lvl.Id.Value, ["name"] = lvl.Name };
                    if (Args.Bool(a, "createPlanView", true))
                    {
                        var vft = new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>().FirstOrDefault(t => t.ViewFamily == ViewFamily.FloorPlan);
                        if (vft != null) o["planViewId"] = ViewPlan.Create(doc, vft.Id, lvl.Id).Id.Value;
                    }
                    return o;
                }, ToolMode.Write);

            r.Add("grid_create", C, "Create a straight grid line between two points (mm).",
                S.Obj(S.P("start", S.Point("Start"), true), S.P("end", S.Point("End"), true), S.P("name", S.Str("Grid label"))),
                (c, a) =>
                {
                    var p0 = Args.PointMm(a, "start"); var p1 = Args.PointMm(a, "end");
                    var g = Grid.Create(c.Doc, Line.CreateBound(new XYZ(p0.X, p0.Y, 0), new XYZ(p1.X, p1.Y, 0)));
                    var name = Args.Str(a, "name"); if (!string.IsNullOrWhiteSpace(name)) g.Name = name;
                    return new JsonObject { ["gridId"] = g.Id.Value, ["name"] = g.Name };
                }, ToolMode.Write);

            r.Add("wall_create", C, "Create straight walls along a polyline (points in mm, z ignored). closed=true joins the last point to the first.",
                S.Obj(S.P("points", S.Points("Wall path"), true), S.P("closed", S.Bool("Close the loop")),
                      S.P("levelId", S.Id("Base level (default: active plan level or lowest)")),
                      S.P("wallTypeId", S.Id("Wall type (default: project default wall type)")),
                      S.P("heightMm", S.Num("Unconnected height in mm (default 3000)")),
                      S.P("baseOffsetMm", S.Num("Base offset in mm (default 0)")),
                      S.P("structural", S.Bool("Structural wall (default false)"))),
                (c, a) =>
                {
                    var doc = c.Doc;
                    var pts = Args.PointsMm(a, "points");
                    if (pts.Count < 2) throw new McpToolException("At least two points are required.");
                    var level = RevitHelpers.ResolveLevel(doc, Args.Id(a, "levelId"));
                    var wt = Args.Id(a, "wallTypeId") ?? doc.GetDefaultElementTypeId(ElementTypeGroup.WallType);
                    double h = U.FromMm(Args.NumOr(a, "heightMm", 3000)), off = U.FromMm(Args.NumOr(a, "baseOffsetMm", 0));
                    bool st = Args.Bool(a, "structural", false), closed = Args.Bool(a, "closed", false);
                    var ids = new JsonArray();
                    int n = closed ? pts.Count : pts.Count - 1;
                    double z = level.ProjectElevation;
                    for (int i = 0; i < n; i++)
                    {
                        var p0 = new XYZ(pts[i].X, pts[i].Y, z);
                        var p1 = new XYZ(pts[(i + 1) % pts.Count].X, pts[(i + 1) % pts.Count].Y, z);
                        if (p0.DistanceTo(p1) < 1e-6) continue;
                        ids.Add(Wall.Create(doc, Line.CreateBound(p0, p1), wt, level.Id, h, off, false, st).Id.Value);
                    }
                    return new JsonObject { ["wallIds"] = ids, ["levelId"] = level.Id.Value };
                }, ToolMode.Write);

            r.Add("floor_create", C, "Create a floor from a closed boundary polygon (points in mm, z ignored).",
                S.Obj(S.P("boundary", S.Points("Boundary polygon (do not repeat the first point)"), true),
                      S.P("levelId", S.Id("Level (default: active plan level or lowest)")),
                      S.P("floorTypeId", S.Id("Floor type (default: project default floor type)")),
                      S.P("offsetMm", S.Num("Height offset from level in mm (default 0)"))),
                (c, a) =>
                {
                    var doc = c.Doc;
                    var pts = Args.PointsMm(a, "boundary");
                    if (pts.Count < 3) throw new McpToolException("A boundary needs at least 3 points.");
                    var level = RevitHelpers.ResolveLevel(doc, Args.Id(a, "levelId"));
                    var ft = Args.Id(a, "floorTypeId") ?? doc.GetDefaultElementTypeId(ElementTypeGroup.FloorType);
                    double z = level.ProjectElevation;
                    var loop = new CurveLoop();
                    for (int i = 0; i < pts.Count; i++)
                    {
                        var p0 = new XYZ(pts[i].X, pts[i].Y, z); var p1 = new XYZ(pts[(i + 1) % pts.Count].X, pts[(i + 1) % pts.Count].Y, z);
                        loop.Append(Line.CreateBound(p0, p1));
                    }
                    var floor = Floor.Create(doc, new List<CurveLoop> { loop }, ft, level.Id);
                    if (Args.Has(a, "offsetMm"))
                        floor.get_Parameter(BuiltInParameter.FLOOR_HEIGHTABOVELEVEL_PARAM)?.Set(U.FromMm(Args.NumOr(a, "offsetMm", 0)));
                    return new JsonObject { ["floorId"] = floor.Id.Value };
                }, ToolMode.Write);

            r.Add("family_instance_place", C,
                "Place a family instance. Hosted families (doors/windows) need hostId (e.g. a wall); level/point-based families (equipment, furniture, columns) need a point and level; " +
                "view-based families (detail items, annotations) are placed in viewId / the active view. Face-, work-plane- and curve-based families are not supported here - use api_invoke with doc.Create.NewFamilyInstance.",
                S.Obj(S.P("symbolId", S.Id("Family type (FamilySymbol)")),
                      S.P("familyName", S.Str("Alternative: family name")), S.P("typeName", S.Str("Alternative: type name")),
                      S.P("point", S.Point("Insertion point"), true),
                      S.P("levelId", S.Id("Level")), S.P("hostId", S.Id("Host element, e.g. wall for a door")),
                      S.P("viewId", S.Id("View for view-based families (default active view)")),
                      S.P("rotationDeg", S.Num("Rotation about Z in degrees")),
                      S.P("structuralType", S.Str("Structural type (default NonStructural)", "NonStructural", "Beam", "Brace", "Column", "Footing", "UnknownFraming"))),
                (c, a) =>
                {
                    var doc = c.Doc;
                    var sym = ResolveSymbol(doc, a);
                    if (!sym.IsActive) { sym.Activate(); doc.Regenerate(); }
                    var p = Args.PointMm(a, "point");
                    var st = Args.Enum(a, "structuralType", StructuralType.NonStructural);
                    var hostId = Args.Id(a, "hostId");
                    var levelId = Args.Id(a, "levelId");
                    var placement = sym.Family.FamilyPlacementType;
                    FamilyInstance fi;
                    if (placement == FamilyPlacementType.ViewBased)
                    {
                        var v = RevitHelpers.ResolveView(doc, Args.Id(a, "viewId"));
                        fi = doc.Create.NewFamilyInstance(ProjectToViewPlane(v, p), sym, v);
                    }
                    else if (placement == FamilyPlacementType.WorkPlaneBased || placement == FamilyPlacementType.CurveBased ||
                             placement == FamilyPlacementType.CurveBasedDetail || placement == FamilyPlacementType.CurveDrivenStructural)
                    {
                        throw new McpToolException($"Family '{sym.FamilyName}' is {placement}. Use api_invoke on \"$create\" with NewFamilyInstance and a face/curve/reference.");
                    }
                    else if (hostId != null)
                    {
                        var host = c.GetElement(hostId);
                        Level lvl = levelId != null ? RevitHelpers.ResolveLevel(doc, levelId) : null;
                        fi = lvl != null ? doc.Create.NewFamilyInstance(p, sym, host, lvl, st) : doc.Create.NewFamilyInstance(p, sym, host, st);
                    }
                    else
                    {
                        var lvl = RevitHelpers.ResolveLevel(doc, levelId);
                        fi = doc.Create.NewFamilyInstance(p, sym, lvl, st);
                    }
                    var rot = Args.NumOr(a, "rotationDeg", 0);
                    if (Math.Abs(rot) > 1e-9)
                        ElementTransformUtils.RotateElement(doc, fi.Id, Line.CreateBound(p, p + XYZ.BasisZ), U.DegToRad(rot));
                    return RevitHelpers.Summary(fi);
                }, ToolMode.Write);

            r.Add("room_create", C, "Create (place) a room on a level at a plan point (mm).",
                S.Obj(S.P("levelId", S.Id("Level"), true), S.P("point", S.Point("Point inside the bounded area"), true),
                      S.P("name", S.Str("Room name")), S.P("number", S.Str("Room number"))),
                (c, a) =>
                {
                    var doc = c.Doc;
                    var lvl = RevitHelpers.ResolveLevel(doc, Args.ReqId(a, "levelId"));
                    var p = Args.PointMm(a, "point");
                    var room = doc.Create.NewRoom(lvl, new UV(p.X, p.Y));
                    var name = Args.Str(a, "name"); if (name != null) room.Name = name;
                    var num = Args.Str(a, "number"); if (num != null) room.Number = num;
                    return new JsonObject { ["roomId"] = room.Id.Value, ["number"] = room.Number, ["areaM2"] = U.ToM2(room.Area) };
                }, ToolMode.Write);

            r.Add("text_note_create", C, "Create a text note in a view.",
                S.Obj(S.P("text", S.Str("Text"), true), S.P("point", S.Point("Position"), true),
                      S.P("viewId", S.Id("View (default active view)")), S.P("textTypeId", S.Id("Text note type"))),
                (c, a) =>
                {
                    var doc = c.Doc;
                    var v = RevitHelpers.ResolveView(doc, Args.Id(a, "viewId"));
                    var tt = Args.Id(a, "textTypeId") ?? doc.GetDefaultElementTypeId(ElementTypeGroup.TextNoteType);
                    var tn = TextNote.Create(doc, v.Id, ProjectToViewPlane(v, Args.PointMm(a, "point")), Args.ReqStr(a, "text"), tt);
                    return new JsonObject { ["textNoteId"] = tn.Id.Value };
                }, ToolMode.Write);

            r.Add("detail_lines_create", C, "Draw detail lines (polyline) in a 2D view (plan, section, elevation, drafting, legend). Points (mm) are projected onto the view plane.",
                S.Obj(S.P("points", S.Points("Polyline"), true), S.P("closed", S.Bool("Close the polyline")),
                      S.P("viewId", S.Id("View (default active view)")), S.P("lineStyle", S.Str("Line style name (optional)"))),
                (c, a) =>
                {
                    var doc = c.Doc;
                    var v = RevitHelpers.ResolveView(doc, Args.Id(a, "viewId"));
                    if (v is View3D || v is ViewSheet || v is ViewSchedule)
                        throw new McpToolException($"Detail lines cannot be drawn in a {v.ViewType} view. Use a plan, section, elevation, drafting or legend view.");
                    var pts = Args.PointsMm(a, "points").Select(p => ProjectToViewPlane(v, p)).ToList();
                    bool closed = Args.Bool(a, "closed", false);
                    var styleName = Args.Str(a, "lineStyle");
                    var ids = new JsonArray();
                    int n = closed ? pts.Count : pts.Count - 1;
                    for (int i = 0; i < n; i++)
                    {
                        var p0 = pts[i]; var p1 = pts[(i + 1) % pts.Count];
                        if (p0.DistanceTo(p1) < 1e-6) continue;
                        var dc = doc.Create.NewDetailCurve(v, Line.CreateBound(p0, p1));
                        if (styleName != null)
                        {
                            var style = dc.GetLineStyleIds().Select(id => doc.GetElement(id)).FirstOrDefault(e => string.Equals(e.Name, styleName, StringComparison.OrdinalIgnoreCase));
                            if (style != null) dc.LineStyle = style;
                            else c.Warnings.Add($"Line style '{styleName}' not found; default style used.");
                        }
                        ids.Add(dc.Id.Value);
                    }
                    return new JsonObject { ["detailCurveIds"] = ids };
                }, ToolMode.Write);

            r.Add("tags_create", C, "Tag elements by category in a view (requires the tag family for that category to be loaded).",
                S.Obj(S.P("ids", S.Ids("Elements to tag"), true), S.P("viewId", S.Id("View (default active view)")),
                      S.P("addLeader", S.Bool("Add leader (default false)")),
                      S.P("offset", S.Point("Tag offset from the element point (mm), default [0,0,0]"))),
                (c, a) =>
                {
                    var doc = c.Doc;
                    var v = RevitHelpers.ResolveView(doc, Args.Id(a, "viewId"));
                    var off = Args.PointMm(a, "offset", XYZ.Zero);
                    bool leader = Args.Bool(a, "addLeader", false);
                    var res = new JsonArray();
                    foreach (var id in Args.Ids(a, "ids", true))
                    {
                        try
                        {
                            var e = c.GetElement(id);
                            var pt = RevitHelpers.ElementPoint(e, v) ?? throw new McpToolException("Element has no location.");
                            var tag = IndependentTag.Create(doc, v.Id, new Reference(e), leader, TagMode.TM_ADDBY_CATEGORY, TagOrientation.Horizontal, pt + off);
                            res.Add(new JsonObject { ["id"] = id.Value, ["tagId"] = tag.Id.Value });
                        }
                        catch (Exception ex) { res.Add(new JsonObject { ["id"] = id.Value, ["error"] = ex.Message }); }
                    }
                    return new JsonObject { ["results"] = res };
                }, ToolMode.Write);
        }
    }
}
