using System;
using System.Linq;
using System.Text.Json.Nodes;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using RevitMcp.Core;
using RevitMcp.Mcp;

namespace RevitMcp.Tools
{
    public static class ProjectTools
    {
        private sealed class LoadOpts : IFamilyLoadOptions
        {
            private readonly bool _o;
            public LoadOpts(bool overwrite) { _o = overwrite; }
            public bool OnFamilyFound(bool familyInUse, out bool overwriteParameterValues) { overwriteParameterValues = _o; return _o; }
            public bool OnSharedFamilyFound(Family sharedFamily, bool familyInUse, out FamilySource source, out bool overwriteParameterValues)
            { source = FamilySource.Family; overwriteParameterValues = _o; return _o; }
        }

        private static JsonObject FamilyJson(Document doc, Family f)
        {
            var types = new JsonArray();
            foreach (var id in f.GetFamilySymbolIds()) types.Add(new JsonObject { ["id"] = id.Value, ["name"] = doc.GetElement(id)?.Name });
            return new JsonObject
            {
                ["id"] = f.Id.Value, ["name"] = f.Name, ["category"] = f.FamilyCategory?.Name,
                ["isInPlace"] = f.IsInPlace, ["isEditable"] = f.IsEditable, ["placement"] = f.FamilyPlacementType.ToString(), ["types"] = types
            };
        }

        public static void Register(ToolRegistry r)
        {
            const string C = "Project";

            r.Add("levels_list", C, "List levels with elevations (mm).", S.Obj(), (c, a) =>
            {
                var arr = new JsonArray();
                foreach (var l in new FilteredElementCollector(c.Doc).OfClass(typeof(Level)).Cast<Level>().OrderBy(l => l.ProjectElevation))
                    arr.Add(new JsonObject { ["id"] = l.Id.Value, ["name"] = l.Name, ["elevationMm"] = U.ToMm(l.Elevation), ["projectElevationMm"] = U.ToMm(l.ProjectElevation) });
                return new JsonObject { ["levels"] = arr };
            });

            r.Add("grids_list", C, "List grids with end points (mm).", S.Obj(), (c, a) =>
            {
                var arr = new JsonArray();
                foreach (var g in new FilteredElementCollector(c.Doc).OfClass(typeof(Grid)).Cast<Grid>().OrderBy(g => g.Name))
                {
                    var cv = g.Curve;
                    arr.Add(new JsonObject { ["id"] = g.Id.Value, ["name"] = g.Name, ["start"] = U.Pt(cv.GetEndPoint(0)), ["end"] = U.Pt(cv.GetEndPoint(1)), ["isCurved"] = g.IsCurved });
                }
                return new JsonObject { ["grids"] = arr };
            });

            r.Add("rooms_list", C, "List rooms with number, name, level, area (m2), perimeter (mm), volume (m3) and placement status.",
                S.Obj(S.P("levelId", S.Id("Only this level")), S.P("unplacedOnly", S.Bool("Only unplaced / not enclosed rooms"))),
                (c, a) =>
                {
                    var lid = Args.Id(a, "levelId");
                    bool bad = Args.Bool(a, "unplacedOnly", false);
                    var arr = new JsonArray();
                    foreach (var rm in new FilteredElementCollector(c.Doc).OfCategory(BuiltInCategory.OST_Rooms).WhereElementIsNotElementType().OfType<Room>())
                    {
                        if (lid != null && rm.LevelId != lid) continue;
                        bool placed = rm.Location != null, enclosed = rm.Area > 0;
                        if (bad && placed && enclosed) continue;
                        arr.Add(new JsonObject
                        {
                            ["id"] = rm.Id.Value, ["number"] = rm.Number,
                            ["name"] = rm.get_Parameter(BuiltInParameter.ROOM_NAME)?.AsString(),
                            ["level"] = rm.Level?.Name, ["areaM2"] = U.ToM2(rm.Area), ["perimeterMm"] = U.ToMm(rm.Perimeter),
                            ["volumeM3"] = U.ToM3(rm.Volume), ["placed"] = placed, ["enclosed"] = enclosed
                        });
                    }
                    return new JsonObject { ["count"] = arr.Count, ["rooms"] = arr };
                });

            r.Add("worksets_list", C, "List user worksets (open/editable/owner/active).", S.Obj(), (c, a) =>
            {
                var doc = c.Doc;
                if (!doc.IsWorkshared) return new JsonObject { ["isWorkshared"] = false, ["worksets"] = new JsonArray() };
                var active = doc.GetWorksetTable().GetActiveWorksetId();
                var arr = new JsonArray();
                foreach (var w in new FilteredWorksetCollector(doc).OfKind(WorksetKind.UserWorkset).ToWorksets())
                    arr.Add(new JsonObject
                    {
                        ["id"] = w.Id.IntegerValue, ["name"] = w.Name, ["isOpen"] = w.IsOpen, ["isEditable"] = w.IsEditable,
                        ["owner"] = w.Owner, ["isActive"] = w.Id.IntegerValue == active.IntegerValue, ["isVisibleByDefault"] = w.IsVisibleByDefault
                    });
                return new JsonObject { ["isWorkshared"] = true, ["worksets"] = arr };
            });

            r.Add("links_list", C, "List Revit links (types and instances, path, load status) and linked/imported CAD.", S.Obj(), (c, a) =>
            {
                var doc = c.Doc;
                var types = new JsonArray();
                foreach (var t in new FilteredElementCollector(doc).OfClass(typeof(RevitLinkType)).Cast<RevitLinkType>())
                {
                    var o = new JsonObject { ["typeId"] = t.Id.Value, ["name"] = t.Name, ["isLoaded"] = RevitLinkType.IsLoaded(doc, t.Id) };
                    try
                    {
                        var ext = ExternalFileUtils.GetExternalFileReference(doc, t.Id);
                        if (ext != null) o["path"] = ModelPathUtils.ConvertModelPathToUserVisiblePath(ext.GetAbsolutePath());
                    }
                    catch { }
                    try { o["attachment"] = t.AttachmentType.ToString(); } catch { }
                    types.Add(o);
                }
                var inst = new JsonArray();
                foreach (var li in new FilteredElementCollector(doc).OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>())
                {
                    var tr = li.GetTotalTransform();
                    inst.Add(new JsonObject
                    {
                        ["id"] = li.Id.Value, ["name"] = li.Name, ["typeId"] = li.GetTypeId().Value,
                        ["linkedDocument"] = li.GetLinkDocument()?.Title, ["origin"] = U.Pt(tr.Origin),
                        ["rotationDeg"] = U.RadToDeg(Math.Atan2(tr.BasisX.Y, tr.BasisX.X))
                    });
                }
                var cad = new JsonArray();
                foreach (var ii in new FilteredElementCollector(doc).OfClass(typeof(ImportInstance)).Cast<ImportInstance>())
                    cad.Add(new JsonObject { ["id"] = ii.Id.Value, ["name"] = ii.Category?.Name, ["isLinked"] = ii.IsLinked, ["viewSpecific"] = ii.ViewSpecific });
                return new JsonObject { ["revitLinkTypes"] = types, ["revitLinkInstances"] = inst, ["cadInstances"] = cad };
            });

            r.Add("materials_list", C, "List materials (name, class, colour, transparency).",
                S.Obj(S.P("nameContains", S.Str("Name contains"))), (c, a) =>
                {
                    var nc = Args.Str(a, "nameContains");
                    var arr = new JsonArray();
                    foreach (var m in new FilteredElementCollector(c.Doc).OfClass(typeof(Material)).Cast<Material>()
                                 .Where(m => nc == null || m.Name.IndexOf(nc, StringComparison.OrdinalIgnoreCase) >= 0).OrderBy(m => m.Name))
                    {
                        var o = new JsonObject { ["id"] = m.Id.Value, ["name"] = m.Name, ["class"] = m.MaterialClass, ["transparency"] = m.Transparency };
                        if (m.Color != null && m.Color.IsValid) o["color"] = new JsonArray(m.Color.Red, m.Color.Green, m.Color.Blue);
                        arr.Add(o);
                    }
                    return new JsonObject { ["materials"] = arr };
                });

            r.Add("families_list", C, "List loadable families and their types (symbol ids) - filter by category or name.",
                S.Obj(S.P("category", S.Str("Category, e.g. OST_Doors")), S.P("nameContains", S.Str("Family name contains")),
                      S.P("limit", S.Int("Max families (default 300)"))),
                (c, a) =>
                {
                    var doc = c.Doc;
                    var catName = Args.Str(a, "category");
                    var cat = catName == null ? null : RevitHelpers.ResolveCategory(doc, catName);
                    var nc = Args.Str(a, "nameContains");
                    var list = new FilteredElementCollector(doc).OfClass(typeof(Family)).Cast<Family>()
                        .Where(f => cat == null || (f.FamilyCategory != null && f.FamilyCategory.Id.Value == cat.Id.Value))
                        .Where(f => nc == null || f.Name.IndexOf(nc, StringComparison.OrdinalIgnoreCase) >= 0)
                        .OrderBy(f => f.Name).ToList();
                    var arr = new JsonArray();
                    foreach (var f in list.Take(Args.Int(a, "limit", 300))) arr.Add(FamilyJson(doc, f));
                    return new JsonObject { ["total"] = list.Count, ["families"] = arr };
                });

            r.Add("family_load", C, "Load a family (.rfa) from disk. overwrite=true reloads and overwrites parameter values if it already exists.",
                S.Obj(S.P("path", S.Str("Full .rfa path"), true), S.P("overwrite", S.Bool("Overwrite existing (default false)"))),
                (c, a) =>
                {
                    var doc = c.Doc;
                    var path = Args.ReqStr(a, "path");
                    if (!System.IO.File.Exists(path)) throw new McpToolException("File not found: " + path);
                    bool loaded = doc.LoadFamily(path, new LoadOpts(Args.Bool(a, "overwrite", false)), out Family fam);
                    if (fam == null)
                    {
                        var name = System.IO.Path.GetFileNameWithoutExtension(path);
                        fam = new FilteredElementCollector(doc).OfClass(typeof(Family)).Cast<Family>()
                            .FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase));
                    }
                    if (fam == null) throw new McpToolException("Family could not be loaded: " + path);
                    var o = FamilyJson(doc, fam);
                    o["newlyLoaded"] = loaded;
                    return o;
                }, ToolMode.Write);
        }
    }
}
