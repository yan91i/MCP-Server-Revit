using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using Autodesk.Revit.DB;

namespace RevitMcp.Core
{
    public static class RevitHelpers
    {
        public static string SafeName(Element e)
        {
            try { return e?.Name; } catch { return null; }
        }

        public static string FamilyName(Element e)
        {
            try
            {
                if (e is FamilyInstance fi) return fi.Symbol?.FamilyName;
                if (e is ElementType et) return et.FamilyName;
                var t = e.Document.GetElement(e.GetTypeId()) as ElementType;
                return t?.FamilyName;
            }
            catch { return null; }
        }

        public static string TypeName(Element e)
        {
            if (e is ElementType) return SafeName(e);
            var tid = e.GetTypeId();
            return tid == ElementId.InvalidElementId ? null : SafeName(e.Document.GetElement(tid));
        }

        public static JsonObject Summary(Element e)
        {
            var o = new JsonObject
            {
                ["id"] = e.Id.Value,
                ["name"] = SafeName(e),
                ["category"] = e.Category?.Name,
                ["class"] = e.GetType().Name
            };
            var tid = e.GetTypeId();
            if (tid != null && tid != ElementId.InvalidElementId)
            {
                o["typeId"] = tid.Value;
                var t = e.Document.GetElement(tid);
                o["typeName"] = SafeName(t);
                if (t is ElementType et) o["familyName"] = et.FamilyName;
            }
            else if (e is ElementType et2) o["familyName"] = et2.FamilyName;
            try
            {
                var lid = e.LevelId;
                if (lid != null && lid != ElementId.InvalidElementId)
                {
                    o["levelId"] = lid.Value;
                    o["level"] = SafeName(e.Document.GetElement(lid));
                }
            }
            catch { }
            return o;
        }

        public static JsonObject Detail(Element e, bool parameters, bool typeParameters)
        {
            var doc = e.Document;
            var o = Summary(e);
            o["uniqueId"] = e.UniqueId;
            try { o["builtInCategory"] = e.Category?.BuiltInCategory.ToString(); } catch { }
            o["pinned"] = e.Pinned;
            o["location"] = LocationJson(e);
            o["boundingBox"] = BBoxJson(e.get_BoundingBox(null));
            if (doc.IsWorkshared)
            {
                try { o["workset"] = doc.GetWorksetTable().GetWorkset(e.WorksetId)?.Name; } catch { }
            }
            try { o["designOption"] = e.DesignOption?.Name; } catch { }
            try { o["createdPhase"] = SafeName(doc.GetElement(e.CreatedPhaseId)); } catch { }
            if (e is FamilyInstance fi)
            {
                if (fi.Host != null) o["hostId"] = fi.Host.Id.Value;
                if (fi.SuperComponent != null) o["superComponentId"] = fi.SuperComponent.Id.Value;
                try { o["subComponentIds"] = J.Ids(fi.GetSubComponentIds()); } catch { }
                try { o["room"] = fi.Room?.Name; } catch { }
            }
            if (parameters) o["parameters"] = ParamsJson(e);
            if (typeParameters)
            {
                var t = doc.GetElement(e.GetTypeId());
                if (t != null) o["typeParameters"] = ParamsJson(t);
            }
            return o;
        }

        public static JsonNode LocationJson(Element e)
        {
            try
            {
                switch (e.Location)
                {
                    case LocationPoint lp:
                        var r = new JsonObject { ["type"] = "point", ["point"] = U.Pt(lp.Point) };
                        try { r["rotationDeg"] = U.RadToDeg(lp.Rotation); } catch { }
                        return r;
                    case LocationCurve lc:
                        var c = lc.Curve;
                        return new JsonObject
                        {
                            ["type"] = "curve",
                            ["curveType"] = c.GetType().Name,
                            ["start"] = U.Pt(c.GetEndPoint(0)),
                            ["end"] = U.Pt(c.GetEndPoint(1)),
                            ["lengthMm"] = U.ToMm(c.Length)
                        };
                }
            }
            catch { }
            return null;
        }

        public static JsonNode BBoxJson(BoundingBoxXYZ bb) =>
            bb == null ? null : new JsonObject { ["min"] = U.Pt(bb.Min), ["max"] = U.Pt(bb.Max) };

        public static XYZ ElementPoint(Element e, View v = null)
        {
            if (e.Location is LocationPoint lp) return lp.Point;
            if (e.Location is LocationCurve lc) return lc.Curve.Evaluate(0.5, true);
            var bb = e.get_BoundingBox(v) ?? e.get_BoundingBox(null);
            return bb == null ? null : (bb.Min + bb.Max) / 2;
        }

        // ---------------- Parameters ----------------

        public static JsonArray ParamsJson(Element e)
        {
            var arr = new JsonArray();
            var list = new List<Parameter>();
            foreach (Parameter p in e.Parameters) list.Add(p);
            foreach (var p in list.OrderBy(x => x.Definition?.Name)) arr.Add(ParamJson(p));
            return arr;
        }

        public static JsonObject ParamJson(Parameter p)
        {
            var o = new JsonObject
            {
                ["name"] = p.Definition?.Name,
                ["storage"] = p.StorageType.ToString(),
                ["readOnly"] = p.IsReadOnly,
                ["hasValue"] = p.HasValue,
                ["id"] = p.Id.Value
            };
            try { if (p.IsShared) o["guid"] = p.GUID.ToString(); } catch { }
            if (p.Definition is InternalDefinition d && d.BuiltInParameter != BuiltInParameter.INVALID)
                o["builtIn"] = d.BuiltInParameter.ToString();
            try { o["dataType"] = p.Definition.GetDataType()?.TypeId; } catch { }
            try
            {
                switch (p.StorageType)
                {
                    case StorageType.Double: o["value"] = p.AsDouble(); o["display"] = p.AsValueString(); break;
                    case StorageType.Integer: o["value"] = p.AsInteger(); o["display"] = p.AsValueString(); break;
                    case StorageType.String: o["value"] = p.AsString(); break;
                    case StorageType.ElementId: o["value"] = p.AsElementId()?.Value; o["display"] = p.AsValueString(); break;
                }
            }
            catch { }
            return o;
        }

        public static string ParamDisplay(Parameter p)
        {
            if (p == null || !p.HasValue) return null;
            try
            {
                switch (p.StorageType)
                {
                    case StorageType.String: return p.AsString();
                    case StorageType.Double: return p.AsValueString() ?? p.AsDouble().ToString(CultureInfo.InvariantCulture);
                    case StorageType.Integer: return p.AsValueString() ?? p.AsInteger().ToString(CultureInfo.InvariantCulture);
                    case StorageType.ElementId: return p.AsValueString() ?? p.AsElementId().Value.ToString(CultureInfo.InvariantCulture);
                }
            }
            catch { }
            return null;
        }

        /// <summary>key = parameter name, BuiltInParameter name (e.g. "ALL_MODEL_MARK") or shared parameter GUID.</summary>
        public static Parameter FindParam(Element e, string key, bool includeType)
        {
            if (e == null || string.IsNullOrWhiteSpace(key)) return null;
            var p = FindParamOn(e, key);
            if (p == null && includeType)
            {
                var t = e.Document.GetElement(e.GetTypeId());
                if (t != null) p = FindParamOn(t, key);
            }
            return p;
        }

        private static Parameter FindParamOn(Element e, string key)
        {
            if (key.Contains('_') && key.ToUpperInvariant() == key &&
                Enum.TryParse<BuiltInParameter>(key, false, out var bip))
            {
                var bp = e.get_Parameter(bip);
                if (bp != null) return bp;
            }
            if (Guid.TryParse(key, out var g))
            {
                var gp = e.get_Parameter(g);
                if (gp != null) return gp;
            }
            return e.LookupParameter(key);
        }

        /// <summary>
        /// Numbers are interpreted in Revit internal units unless "unit" is given (mm, m, m2, m3, deg, or a ForgeTypeId).
        /// Strings for Double/Integer parameters are parsed with Parameter.SetValueString (project display units).
        /// </summary>
        public static void SetParam(Parameter p, JsonNode value, string unit)
        {
            if (p == null) throw new McpToolException("Parameter not found.");
            if (p.IsReadOnly) throw new McpToolException($"Parameter '{p.Definition?.Name}' is read-only.");
            bool ok;
            switch (p.StorageType)
            {
                case StorageType.Double:
                    if (value != null && !J.IsNumber(value))
                        ok = p.SetValueString(J.AsString(value));
                    else
                    {
                        double d = J.ToDouble(value);
                        if (!string.IsNullOrWhiteSpace(unit)) d = UnitUtils.ConvertToInternalUnits(d, U.ParseUnit(unit));
                        ok = p.Set(d);
                    }
                    break;
                case StorageType.Integer:
                    if (value is JsonValue jv && jv.TryGetValue<bool>(out var b)) ok = p.Set(b ? 1 : 0);
                    else if (value != null && !J.IsNumber(value))
                    {
                        var s = J.AsString(value);
                        if (s.Equals("yes", StringComparison.OrdinalIgnoreCase) || s.Equals("true", StringComparison.OrdinalIgnoreCase)) ok = p.Set(1);
                        else if (s.Equals("no", StringComparison.OrdinalIgnoreCase) || s.Equals("false", StringComparison.OrdinalIgnoreCase)) ok = p.Set(0);
                        else ok = p.SetValueString(s);
                    }
                    else ok = p.Set((int)J.ToLong(value));
                    break;
                case StorageType.String:
                    ok = p.Set(value == null ? "" : J.AsString(value));
                    break;
                case StorageType.ElementId:
                    ok = p.Set(value == null ? ElementId.InvalidElementId : new ElementId(J.ToLong(value)));
                    break;
                default:
                    throw new McpToolException($"Parameter '{p.Definition?.Name}' has no storage type.");
            }
            if (!ok) throw new McpToolException($"Revit rejected the value for '{p.Definition?.Name}'.");
        }

        // ---------------- Categories / levels / views ----------------

        public static Category ResolveCategory(Document doc, string s)
        {
            if (string.IsNullOrWhiteSpace(s)) throw new McpToolException("Category name is empty.");
            if (Enum.TryParse<BuiltInCategory>(s, true, out var bic) || Enum.TryParse("OST_" + s.Replace(" ", ""), true, out bic))
            {
                try { var c = Category.GetCategory(doc, bic); if (c != null) return c; } catch { }
            }
            foreach (Category c in doc.Settings.Categories)
            {
                if (string.Equals(c.Name, s, StringComparison.OrdinalIgnoreCase)) return c;
                foreach (Category sub in c.SubCategories)
                    if (string.Equals(c.Name + ":" + sub.Name, s, StringComparison.OrdinalIgnoreCase)) return sub;
            }
            throw new McpToolException($"Unknown category '{s}'. Use a BuiltInCategory name (e.g. OST_Walls) or a category display name. Call categories_list to see all.");
        }

        public static Level ResolveLevel(Document doc, ElementId id)
        {
            if (id != null)
                return doc.GetElement(id) as Level ?? throw new McpToolException($"Element {id.Value} is not a Level.");
            if (doc.ActiveView is ViewPlan vp && vp.GenLevel != null) return vp.GenLevel;
            return new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>()
                       .OrderBy(l => l.ProjectElevation).FirstOrDefault()
                   ?? throw new McpToolException("The document has no levels.");
        }

        public static View ResolveView(Document doc, ElementId id)
        {
            if (id == null) return doc.ActiveView ?? throw new McpToolException("No active view. Pass 'viewId'.");
            return doc.GetElement(id) as View ?? throw new McpToolException($"Element {id.Value} is not a View.");
        }

        public static ElementId SolidFillPatternId(Document doc) =>
            new FilteredElementCollector(doc).OfClass(typeof(FillPatternElement)).Cast<FillPatternElement>()
                .FirstOrDefault(f => f.GetFillPattern().IsSolidFill)?.Id ?? ElementId.InvalidElementId;

        public static Color ParseColor(JsonNode n)
        {
            if (n == null) return null;
            if (n is JsonArray a && a.Count >= 3)
                return new Color((byte)J.ToLong(a[0]), (byte)J.ToLong(a[1]), (byte)J.ToLong(a[2]));
            var s = J.AsString(n).Trim().TrimStart('#');
            if (s.Length == 6)
                return new Color(Convert.ToByte(s.Substring(0, 2), 16), Convert.ToByte(s.Substring(2, 2), 16), Convert.ToByte(s.Substring(4, 2), 16));
            throw new McpToolException("Colour must be [r,g,b] or \"#RRGGBB\".");
        }

        // ---------------- Generic element query ----------------

        /// <summary>
        /// Query spec keys: ids, viewId, categories, className, levelId, elementTypes, familyName, typeName,
        /// nameContains, parameterFilters [{name, op, value, unit}].
        /// </summary>
        public static IEnumerable<Element> Query(Document doc, JsonObject q)
        {
            q = q ?? new JsonObject();
            var ids = Args.Ids(q, "ids");
            var viewId = Args.Id(q, "viewId");
            FilteredElementCollector col;
            if (ids.Count > 0) col = new FilteredElementCollector(doc, ids);
            else if (viewId != null) col = new FilteredElementCollector(doc, viewId);
            else col = new FilteredElementCollector(doc);

            if (ids.Count == 0 || Args.Has(q, "elementTypes"))
            {
                if (Args.Bool(q, "elementTypes", false)) col.WhereElementIsElementType();
                else col.WhereElementIsNotElementType();
            }

            var cats = Args.Strs(q, "categories");
            if (cats.Count > 0)
                col.WherePasses(new ElementMulticategoryFilter(cats.Select(c => ResolveCategory(doc, c).Id).ToList()));

            Type postClass = null;
            var className = Args.Str(q, "className");
            if (!string.IsNullOrWhiteSpace(className))
            {
                var cls = ReflectionHelper.ResolveType(className)
                          ?? throw new McpToolException($"Unknown class '{className}'.");
                if (!typeof(Element).IsAssignableFrom(cls)) throw new McpToolException($"'{className}' is not an Element class.");
                try { col.OfClass(cls); } catch { postClass = cls; } // some subclasses (e.g. Room) are not supported by OfClass
            }

            var levelId = Args.Id(q, "levelId");
            if (levelId != null) col.WherePasses(new ElementLevelFilter(levelId));

            IEnumerable<Element> res = col;
            if (postClass != null) res = res.Where(e => postClass.IsInstanceOfType(e));

            var fam = Args.Str(q, "familyName");
            if (fam != null) res = res.Where(e => string.Equals(FamilyName(e), fam, StringComparison.OrdinalIgnoreCase));
            var typ = Args.Str(q, "typeName");
            if (typ != null) res = res.Where(e => string.Equals(TypeName(e), typ, StringComparison.OrdinalIgnoreCase));
            var nameC = Args.Str(q, "nameContains");
            if (nameC != null) res = res.Where(e => (SafeName(e) ?? "").IndexOf(nameC, StringComparison.OrdinalIgnoreCase) >= 0);

            if (Args.Get(q, "parameterFilters") is JsonArray pf)
                foreach (var f in pf.OfType<JsonObject>())
                {
                    var ff = f;
                    res = res.Where(e => MatchParam(e, ff));
                }
            return res;
        }

        public static JsonObject QuerySchemaProps()
        {
            return S.Obj(
                S.P("ids", S.Ids("Restrict to these elements")),
                S.P("viewId", S.Id("Only elements visible in this view")),
                S.P("categories", S.StrArr("Category names: BuiltInCategory (OST_Walls, OST_Doors, OST_DuctCurves...) or display names")),
                S.P("className", S.Str("Revit API class name, e.g. Wall, FamilyInstance, Floor, Duct, Pipe, Room, ViewPlan")),
                S.P("levelId", S.Id("Only elements on this level")),
                S.P("elementTypes", S.Bool("true = return element types (symbols) instead of instances. Default false")),
                S.P("familyName", S.Str("Exact family name")),
                S.P("typeName", S.Str("Exact type name")),
                S.P("nameContains", S.Str("Element name contains (case-insensitive)")),
                S.P("parameterFilters", S.Arr(S.Obj(
                    S.P("name", S.Str("Parameter name, BuiltInParameter (e.g. ALL_MODEL_MARK) or shared GUID"), true),
                    S.P("op", S.Str("Operator (default eq)", "eq", "neq", "contains", "notContains", "startsWith", "endsWith",
                        "gt", "gte", "lt", "lte", "exists", "notExists", "empty", "notEmpty")),
                    S.P("value", S.Any("Comparison value. Strings compare with the displayed value; numbers compare numerically")),
                    S.P("unit", S.Str("Unit of numeric value: mm, m, m2, m3, deg... (default: Revit internal units)"))),
                    "Parameter filters (AND). Instance parameters first, then type parameters."))
            );
        }

        private static bool MatchParam(Element e, JsonObject f)
        {
            var name = Args.Str(f, "name");
            var op = (Args.Str(f, "op", "eq") ?? "eq").ToLowerInvariant();
            var p = FindParam(e, name, true);
            if (op == "exists") return p != null;
            if (op == "notexists") return p == null;
            if (p == null) return false;
            var disp = ParamDisplay(p) ?? "";
            var vNode = Args.Get(f, "value");
            var unit = Args.Str(f, "unit");

            bool numeric = vNode != null && J.IsNumber(vNode) && p.StorageType != StorageType.String;
            if (numeric || op == "gt" || op == "gte" || op == "lt" || op == "lte")
            {
                double actual;
                switch (p.StorageType)
                {
                    case StorageType.Double:
                        actual = p.AsDouble();
                        if (!string.IsNullOrWhiteSpace(unit)) actual = UnitUtils.ConvertFromInternalUnits(actual, U.ParseUnit(unit));
                        break;
                    case StorageType.Integer: actual = p.AsInteger(); break;
                    case StorageType.ElementId: actual = p.AsElementId().Value; break;
                    default:
                        if (!double.TryParse(disp, NumberStyles.Float, CultureInfo.InvariantCulture, out actual)) return false;
                        break;
                }
                double expected = vNode == null ? 0 : J.ToDouble(vNode);
                double tol = 1e-6 * Math.Max(1, Math.Abs(expected));
                switch (op)
                {
                    case "eq": return Math.Abs(actual - expected) <= tol;
                    case "neq": return Math.Abs(actual - expected) > tol;
                    case "gt": return actual > expected;
                    case "gte": return actual >= expected - tol;
                    case "lt": return actual < expected;
                    case "lte": return actual <= expected + tol;
                }
            }

            var v = vNode == null ? "" : J.AsString(vNode);
            var cmp = StringComparison.OrdinalIgnoreCase;
            switch (op)
            {
                case "eq": return string.Equals(disp, v, cmp);
                case "neq": return !string.Equals(disp, v, cmp);
                case "contains": return disp.IndexOf(v, cmp) >= 0;
                case "notcontains": return disp.IndexOf(v, cmp) < 0;
                case "startswith": return disp.StartsWith(v, cmp);
                case "endswith": return disp.EndsWith(v, cmp);
                case "empty": return string.IsNullOrEmpty(disp);
                case "notempty": return !string.IsNullOrEmpty(disp);
                default: throw new McpToolException($"Unknown parameter filter operator '{op}'.");
            }
        }
    }
}
