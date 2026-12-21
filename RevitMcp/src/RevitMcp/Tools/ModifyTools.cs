using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Autodesk.Revit.DB;
using RevitMcp.Core;
using RevitMcp.Mcp;

namespace RevitMcp.Tools
{
    public static class ModifyTools
    {
        private static XYZ CenterOf(Document doc, ICollection<ElementId> ids)
        {
            XYZ min = null, max = null;
            foreach (var id in ids)
            {
                var bb = doc.GetElement(id)?.get_BoundingBox(null);
                if (bb == null) continue;
                min = min == null ? bb.Min : new XYZ(Math.Min(min.X, bb.Min.X), Math.Min(min.Y, bb.Min.Y), Math.Min(min.Z, bb.Min.Z));
                max = max == null ? bb.Max : new XYZ(Math.Max(max.X, bb.Max.X), Math.Max(max.Y, bb.Max.Y), Math.Max(max.Z, bb.Max.Z));
            }
            if (min == null) throw new McpToolException("Cannot determine a centre: elements have no bounding box. Provide 'center'.");
            return (min + max) / 2;
        }

        public static void Register(ToolRegistry r)
        {
            const string C = "Modify";

            r.Add("elements_delete", C, "Delete elements (dependent elements are deleted too). Returns all deleted ids.",
                S.Obj(S.P("ids", S.Ids("Elements to delete"), true)),
                (c, a) =>
                {
                    var deleted = c.Doc.Delete(Args.Ids(a, "ids", true));
                    return new JsonObject { ["deletedCount"] = deleted.Count, ["deletedIds"] = J.Ids(deleted.Take(2000)) };
                }, ToolMode.Write, destructive: true);

            r.Add("elements_move", C, "Move elements by a vector in millimetres.",
                S.Obj(S.P("ids", S.Ids("Elements"), true), S.P("vector", S.Point("Translation"), true)),
                (c, a) =>
                {
                    var ids = Args.Ids(a, "ids", true);
                    ElementTransformUtils.MoveElements(c.Doc, ids, Args.PointMm(a, "vector"));
                    return new JsonObject { ["moved"] = ids.Count };
                }, ToolMode.Write);

            r.Add("elements_copy", C, "Copy elements by a vector (mm). 'count' > 1 creates an array of copies, each offset by vector x n.",
                S.Obj(S.P("ids", S.Ids("Elements"), true), S.P("vector", S.Point("Offset of each copy"), true),
                      S.P("count", S.Int("Number of copies (default 1, max 500)"))),
                (c, a) =>
                {
                    var ids = Args.Ids(a, "ids", true);
                    var v = Args.PointMm(a, "vector");
                    var all = new JsonArray();
                    int count = Math.Min(500, Math.Max(1, Args.Int(a, "count", 1)));
                    for (int i = 1; i <= count; i++)
                        all.Add(J.Ids(ElementTransformUtils.CopyElements(c.Doc, ids, v * i)));
                    return new JsonObject { ["copies"] = all };
                }, ToolMode.Write);

            r.Add("elements_rotate", C, "Rotate elements about a vertical (or given) axis through 'center' (mm). Default centre = bounding-box centre of the elements.",
                S.Obj(S.P("ids", S.Ids("Elements"), true), S.P("angleDeg", S.Num("Angle in degrees, counter-clockwise"), true),
                      S.P("center", S.Point("Axis point")), S.P("axis", S.Point("Axis direction (unitless), default [0,0,1]"))),
                (c, a) =>
                {
                    var ids = Args.Ids(a, "ids", true);
                    var center = Args.Has(a, "center") ? Args.PointMm(a, "center") : CenterOf(c.Doc, ids);
                    var axis = Args.Has(a, "axis") ? J.VectorRaw(a["axis"]).Normalize() : XYZ.BasisZ;
                    ElementTransformUtils.RotateElements(c.Doc, ids, Line.CreateBound(center, center + axis), U.DegToRad(Args.ReqNum(a, "angleDeg")));
                    return new JsonObject { ["rotated"] = ids.Count, ["center"] = U.Pt(center) };
                }, ToolMode.Write);

            r.Add("elements_mirror", C, "Mirror elements about a plane given by an origin (mm) and normal. copy=true keeps the originals.",
                S.Obj(S.P("ids", S.Ids("Elements"), true), S.P("origin", S.Point("Point on the mirror plane"), true),
                      S.P("normal", S.Point("Plane normal (unitless), e.g. [1,0,0] mirrors across the YZ plane"), true),
                      S.P("copy", S.Bool("Mirror a copy (default true)"))),
                (c, a) =>
                {
                    var ids = Args.Ids(a, "ids", true);
                    if (!ElementTransformUtils.CanMirrorElements(c.Doc, ids)) throw new McpToolException("These elements cannot be mirrored.");
                    var plane = Plane.CreateByNormalAndOrigin(J.VectorRaw(a["normal"]).Normalize(), Args.PointMm(a, "origin"));
                    var created = ElementTransformUtils.MirrorElements(c.Doc, ids, plane, Args.Bool(a, "copy", true));
                    return new JsonObject { ["createdIds"] = J.Ids(created) };
                }, ToolMode.Write);

            r.Add("element_change_type", C, "Change the type of elements (e.g. swap wall type, door type).",
                S.Obj(S.P("ids", S.Ids("Elements"), true), S.P("typeId", S.Id("New type"), true)),
                (c, a) =>
                {
                    var tid = Args.ReqId(a, "typeId");
                    var res = new JsonArray();
                    foreach (var id in Args.Ids(a, "ids", true))
                    {
                        try { c.GetElement(id).ChangeTypeId(tid); res.Add(new JsonObject { ["id"] = id.Value, ["ok"] = true }); }
                        catch (Exception ex) { res.Add(new JsonObject { ["id"] = id.Value, ["ok"] = false, ["error"] = ex.Message }); }
                    }
                    return new JsonObject { ["results"] = res };
                }, ToolMode.Write);

            r.Add("elements_pin", C, "Pin or unpin elements.",
                S.Obj(S.P("ids", S.Ids("Elements"), true), S.P("pinned", S.Bool("true = pin, false = unpin"), true)),
                (c, a) =>
                {
                    bool pin = Args.Bool(a, "pinned", true);
                    var ids = Args.Ids(a, "ids", true);
                    foreach (var id in ids) c.GetElement(id).Pinned = pin;
                    return new JsonObject { ["count"] = ids.Count, ["pinned"] = pin };
                }, ToolMode.Write);

            r.Add("elements_join_geometry", C, "Join, unjoin or switch join order of geometry between element A and elements B.",
                S.Obj(S.P("a", S.Id("First element"), true), S.P("b", S.Ids("Second element(s)"), true),
                      S.P("action", S.Str("Operation (default join)", "join", "unjoin", "switch"))),
                (c, a) =>
                {
                    var doc = c.Doc;
                    var ea = c.GetElement(Args.ReqId(a, "a"));
                    var action = Args.Str(a, "action", "join");
                    var res = new JsonArray();
                    foreach (var id in Args.Ids(a, "b", true))
                    {
                        var eb = c.GetElement(id);
                        try
                        {
                            switch (action)
                            {
                                case "unjoin": JoinGeometryUtils.UnjoinGeometry(doc, ea, eb); break;
                                case "switch": JoinGeometryUtils.SwitchJoinOrder(doc, ea, eb); break;
                                default:
                                    if (!JoinGeometryUtils.AreElementsJoined(doc, ea, eb)) JoinGeometryUtils.JoinGeometry(doc, ea, eb);
                                    break;
                            }
                            res.Add(new JsonObject { ["b"] = id.Value, ["ok"] = true });
                        }
                        catch (Exception ex) { res.Add(new JsonObject { ["b"] = id.Value, ["ok"] = false, ["error"] = ex.Message }); }
                    }
                    return new JsonObject { ["results"] = res };
                }, ToolMode.Write);

            r.Add("elements_set_workset", C, "Move elements to a user workset (by id or name). Workshared models only.",
                S.Obj(S.P("ids", S.Ids("Elements"), true), S.P("worksetId", S.Int("Workset id")), S.P("worksetName", S.Str("Workset name"))),
                (c, a) =>
                {
                    var doc = c.Doc;
                    if (!doc.IsWorkshared) throw new McpToolException("Document is not workshared.");
                    var ws = new FilteredWorksetCollector(doc).OfKind(WorksetKind.UserWorkset).ToWorksets();
                    Workset target;
                    if (Args.Has(a, "worksetId")) target = ws.FirstOrDefault(w => w.Id.IntegerValue == Args.Int(a, "worksetId", -1));
                    else target = ws.FirstOrDefault(w => string.Equals(w.Name, Args.ReqStr(a, "worksetName"), StringComparison.OrdinalIgnoreCase));
                    if (target == null) throw new McpToolException("Workset not found. Call worksets_list.");
                    var res = new JsonArray();
                    foreach (var id in Args.Ids(a, "ids", true))
                    {
                        var p = c.GetElement(id).get_Parameter(BuiltInParameter.ELEM_PARTITION_PARAM);
                        bool ok = p != null && !p.IsReadOnly && p.Set(target.Id.IntegerValue);
                        res.Add(new JsonObject { ["id"] = id.Value, ["ok"] = ok });
                    }
                    return new JsonObject { ["workset"] = target.Name, ["results"] = res };
                }, ToolMode.Write);
        }
    }
}
