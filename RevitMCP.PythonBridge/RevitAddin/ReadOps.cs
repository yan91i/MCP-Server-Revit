using System.Reflection;
using System.Text.Json;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace RevitMcp;

internal static class ReadOps
{
    public static object DocumentInfo(UIApplication ui, Document d)
    {
        string? central = null;
        if (d.IsWorkshared)
        {
            try
            {
                var mp = d.GetWorksharingCentralModelPath();
                if (mp != null) central = ModelPathUtils.ConvertModelPathToUserVisiblePath(mp);
            }
            catch { /* cloud or detached models */ }
        }
        return new
        {
            title = d.Title, path = d.PathName, centralPath = central,
            isFamily = d.IsFamilyDocument, isWorkshared = d.IsWorkshared, isModified = d.IsModified, isReadOnly = d.IsReadOnly,
            activeView = ui.ActiveUIDocument?.ActiveView?.Name, revit = ui.Application.VersionNumber
        };
    }

    public static object ListElements(Document d, JsonElement j)
    {
        var cat = J.S(j, "category");
        FilteredElementCollector Make()
        {
            var q = new FilteredElementCollector(d).WhereElementIsNotElementType();
            return cat.Length > 0 ? q.OfCategoryId(R.FindCategory(d, cat).Id) : q;
        }
        int skip = J.Clamp(j, "skip", 0, 0, int.MaxValue), limit = J.Clamp(j, "limit", 100, 1, 500);
        int total = Make().GetElementCount();
        var items = Make().Skip(skip).Take(limit).Select(R.Sum).ToArray();
        return new { total, skip, count = items.Length, nextSkip = skip + items.Length < total ? skip + items.Length : (int?)null, items };
    }

    public static object GetElement(Document d, JsonElement j)
    {
        var e = R.E(d, J.Id(j, "element_id"));
        object? location = e.Location switch
        {
            LocationPoint p => new { point = R.Pt(p.Point) },
            LocationCurve c => new { start = R.Pt(c.Curve.GetEndPoint(0)), end = R.Pt(c.Curve.GetEndPoint(1)) },
            _ => null
        };
        return new
        {
            element = R.Sum(e),
            typeId = e.GetTypeId().Value,
            levelId = e.LevelId.Value,
            worksetId = e.WorksetId.IntegerValue,
            pinned = e.Pinned,
            location,
            parameters = e.Parameters.Cast<Parameter>()
                .OrderBy(p => p.Definition?.Name)
                .Select(p => new
                {
                    name = p.Definition?.Name,
                    id = p.Id.Value,
                    builtIn = p.Definition is InternalDefinition { BuiltInParameter: var b } && b != BuiltInParameter.INVALID ? b.ToString() : null,
                    isShared = p.IsShared,
                    storage = p.StorageType.ToString(),
                    readOnly = p.IsReadOnly,
                    value = R.ParamValue(p),
                    display = p.AsValueString()
                }).ToArray()
        };
    }

    public static object Geometry(Document d, JsonElement j)
    {
        var e = R.E(d, J.Id(j, "element_id"));
        var level = J.S(j, "detail_level", "Medium");
        var opts = new Options
        {
            ComputeReferences = false, IncludeNonVisibleObjects = false,
            DetailLevel = Enum.TryParse<ViewDetailLevel>(level, true, out var dl) ? dl : ViewDetailLevel.Medium
        };
        int solids = 0, faces = 0, edges = 0, curves = 0, meshes = 0;
        double volume = 0, area = 0;
        void Scan(GeometryElement? g, int depth)
        {
            if (g == null || depth > 4) return;
            foreach (GeometryObject o in g)
            {
                switch (o)
                {
                    case Solid s when s.Volume > 1e-9:
                        solids++; faces += s.Faces.Size; edges += s.Edges.Size; volume += s.Volume; area += s.SurfaceArea; break;
                    case Curve: curves++; break;
                    case Mesh: meshes++; break;
                    case GeometryInstance gi: Scan(gi.GetInstanceGeometry(), depth + 1); break;
                }
            }
        }
        Scan(e.get_Geometry(opts), 0);
        var box = e.get_BoundingBox(null);
        return new
        {
            id = e.Id.Value,
            boundingBox = box == null ? null : new { min = R.Pt(box.Min), max = R.Pt(box.Max) },
            solids, faces, edges, curves, meshes,
            volumeCubicFeet = volume, surfaceAreaSquareFeet = area, units = "Revit internal (feet)"
        };
    }

    static readonly BuiltInCategory[] MepCategories =
    {
        BuiltInCategory.OST_PipeCurves, BuiltInCategory.OST_FlexPipeCurves, BuiltInCategory.OST_PipeFitting, BuiltInCategory.OST_PipeAccessory,
        BuiltInCategory.OST_DuctCurves, BuiltInCategory.OST_FlexDuctCurves, BuiltInCategory.OST_DuctFitting, BuiltInCategory.OST_DuctAccessory,
        BuiltInCategory.OST_DuctTerminal, BuiltInCategory.OST_MechanicalEquipment, BuiltInCategory.OST_PlumbingFixtures, BuiltInCategory.OST_Sprinklers,
        BuiltInCategory.OST_CableTray, BuiltInCategory.OST_CableTrayFitting, BuiltInCategory.OST_Conduit, BuiltInCategory.OST_ConduitFitting,
        BuiltInCategory.OST_ElectricalEquipment, BuiltInCategory.OST_ElectricalFixtures, BuiltInCategory.OST_LightingFixtures
    };

    /// <summary>Uses a quick category filter instead of scanning every element with a lambda (much faster on large models).</summary>
    public static object ListMep(Document d, JsonElement j)
    {
        var cat = J.S(j, "category");
        FilteredElementCollector Make()
        {
            var q = new FilteredElementCollector(d).WhereElementIsNotElementType();
            return cat.Length > 0 ? q.OfCategoryId(R.FindCategory(d, cat).Id) : q.WherePasses(new ElementMulticategoryFilter(MepCategories));
        }
        int skip = J.Clamp(j, "skip", 0, 0, int.MaxValue), limit = J.Clamp(j, "limit", 200, 1, 500);
        int total = Make().GetElementCount();
        var items = Make().Skip(skip).Take(limit).Select(R.Sum).ToArray();
        return new { total, skip, count = items.Length, nextSkip = skip + items.Length < total ? skip + items.Length : (int?)null, items };
    }

    public static object MepConnectors(Document d, JsonElement j)
    {
        var e = R.E(d, J.Id(j, "element_id"));
        var set = R.Connectors(e);
        if (set == null) return new { elementId = e.Id.Value, supported = false, connectors = Array.Empty<object>() };
        var list = new List<object>();
        int index = 0;
        foreach (Connector c in set)
        {
            object? direction = null;
            try { direction = R.Pt(c.CoordinateSystem.BasisZ); } catch { /* logical connectors */ }
            var linked = new List<long>();
            if (c.IsConnected)
                foreach (Connector o in c.AllRefs)
                    if (o.Owner.Id != e.Id && o.ConnectorType != ConnectorType.Logical) linked.Add(o.Owner.Id.Value);
            list.Add(new
            {
                index = index++, id = c.Id, origin = R.Pt(c.Origin), direction,
                domain = c.Domain.ToString(), connectorType = c.ConnectorType.ToString(), shape = c.Shape.ToString(),
                radiusFeet = c.Shape == ConnectorProfileType.Round ? c.Radius : (double?)null,
                widthFeet = c.Shape == ConnectorProfileType.Rectangular ? c.Width : (double?)null,
                heightFeet = c.Shape == ConnectorProfileType.Rectangular ? c.Height : (double?)null,
                isConnected = c.IsConnected, connectedTo = linked
            });
        }
        return new { elementId = e.Id.Value, supported = true, note = "Prefer connector 'id' over 'index' in write tools", connectors = list };
    }

    /// <summary>Paged API metadata. Members are opt-in to keep responses small.</summary>
    public static object ApiCatalog(JsonElement j)
    {
        string ns = J.S(j, "namespace", "Autodesk.Revit.DB"), q = J.S(j, "query");
        bool members = J.B(j, "include_members");
        int skip = J.Clamp(j, "skip", 0, 0, int.MaxValue), limit = J.Clamp(j, "limit", members ? 20 : 200, 1, members ? 50 : 500);
        var all = new[] { typeof(Element).Assembly, typeof(UIApplication).Assembly }
            .SelectMany(a => a.GetExportedTypes())
            .Where(t => t.Namespace == ns && t.Name.Contains(q, StringComparison.OrdinalIgnoreCase))
            .OrderBy(t => t.Name).ToArray();
        var page = all.Skip(skip).Take(limit).Select(t => new
        {
            name = t.FullName,
            kind = t.IsEnum ? "enum" : t.IsInterface ? "interface" : t.IsValueType ? "struct" : "class",
            baseType = t.BaseType?.FullName,
            members = members
                ? t.GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
                    .Where(m => m.MemberType is MemberTypes.Method or MemberTypes.Property or MemberTypes.Constructor)
                    .Where(m => m is not MethodInfo { IsSpecialName: true })
                    .Take(200).Select(m => m.ToString()).ToArray()
                : null
        }).ToArray();
        return new { total = all.Length, skip, count = page.Length, types = page };
    }
}
