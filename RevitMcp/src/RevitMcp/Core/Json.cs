using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Autodesk.Revit.DB;

namespace RevitMcp.Core
{
    /// <summary>Unit helpers. Curated tools use millimetres (lengths), m2 (areas), m3 (volumes), degrees (angles).</summary>
    public static class U
    {
        public static double FromMm(double mm) => UnitUtils.ConvertToInternalUnits(mm, UnitTypeId.Millimeters);
        public static double ToMm(double ft) => Math.Round(UnitUtils.ConvertFromInternalUnits(ft, UnitTypeId.Millimeters), 3);
        public static double ToM2(double v) => Math.Round(UnitUtils.ConvertFromInternalUnits(v, UnitTypeId.SquareMeters), 4);
        public static double ToM3(double v) => Math.Round(UnitUtils.ConvertFromInternalUnits(v, UnitTypeId.CubicMeters), 4);
        public static double DegToRad(double d) => d * Math.PI / 180.0;
        public static double RadToDeg(double r) => Math.Round(r * 180.0 / Math.PI, 6);

        public static JsonArray Pt(XYZ p) => p == null ? null : new JsonArray(ToMm(p.X), ToMm(p.Y), ToMm(p.Z));
        public static XYZ PtFromMm(double x, double y, double z) => new XYZ(FromMm(x), FromMm(y), FromMm(z));

        public static ForgeTypeId ParseUnit(string u)
        {
            switch ((u ?? "").Trim().ToLowerInvariant())
            {
                case "mm": return UnitTypeId.Millimeters;
                case "cm": return UnitTypeId.Centimeters;
                case "m": return UnitTypeId.Meters;
                case "ft": return UnitTypeId.Feet;
                case "in": return UnitTypeId.Inches;
                case "mm2": return UnitTypeId.SquareMillimeters;
                case "m2": case "sqm": return UnitTypeId.SquareMeters;
                case "m3": return UnitTypeId.CubicMeters;
                case "deg": case "degree": case "degrees": return UnitTypeId.Degrees;
                case "rad": return UnitTypeId.Radians;
                default: return new ForgeTypeId(u);
            }
        }
    }

    public static class J
    {
        // Revit 2026 (or another add-in) can disable reflection-based System.Text.Json defaults
        // (IsReflectionEnabledByDefault = false). Every options instance must therefore set
        // TypeInfoResolver explicitly, otherwise .NET throws "JsonSerializerOptions instance must
        // specify a TypeInfoResolver setting before being marked as read-only".
        public static readonly JsonSerializerOptions Opts = new JsonSerializerOptions
        {
            TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
            WriteIndented = false,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        public static readonly JsonSerializerOptions Pretty = new JsonSerializerOptions
        {
            TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        public static string Ser(JsonNode n) => n == null ? "null" : n.ToJsonString(Opts);

        public static string AsString(JsonNode n)
        {
            if (n == null) return null;
            if (n is JsonValue v && v.TryGetValue<string>(out var s)) return s;
            return n.ToJsonString(J.Opts);
        }

        public static double ToDouble(JsonNode n)
        {
            if (n is JsonValue v)
            {
                if (v.TryGetValue<double>(out var d)) return d;
                if (v.TryGetValue<long>(out var l)) return l;
                if (v.TryGetValue<int>(out var i)) return i;
                if (v.TryGetValue<float>(out var f)) return f;
                if (v.TryGetValue<string>(out var s) &&
                    double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) return d;
            }
            throw new McpToolException("Expected a number but got: " + (n?.ToJsonString(J.Opts) ?? "null"));
        }

        public static bool IsNumber(JsonNode n) =>
            n is JsonValue v && v.GetValueKind() == JsonValueKind.Number;

        public static bool IsInteger(JsonNode n)
        {
            if (!IsNumber(n)) return false;
            var d = ToDouble(n);
            return Math.Abs(d - Math.Round(d)) < 1e-9;
        }

        public static long ToLong(JsonNode n) => (long)Math.Round(ToDouble(n));

        public static (double x, double y, double z) Triple(JsonNode n)
        {
            if (n is JsonArray a && a.Count >= 2)
                return (ToDouble(a[0]), ToDouble(a[1]), a.Count > 2 ? ToDouble(a[2]) : 0);
            if (n is JsonObject o)
                return (ToDouble(o["x"]), ToDouble(o["y"]), o["z"] != null ? ToDouble(o["z"]) : 0);
            throw new McpToolException("Expected a point [x,y,z] or {x,y,z}, got: " + n?.ToJsonString(J.Opts));
        }

        public static XYZ PointMm(JsonNode n) { var t = Triple(n); return U.PtFromMm(t.x, t.y, t.z); }
        public static XYZ VectorRaw(JsonNode n) { var t = Triple(n); return new XYZ(t.x, t.y, t.z); }

        public static JsonArray Ids(IEnumerable<ElementId> ids)
        {
            var a = new JsonArray();
            if (ids != null) foreach (var id in ids) a.Add(id.Value);
            return a;
        }

        public static JsonArray Strs(IEnumerable<string> s)
        {
            var a = new JsonArray();
            if (s != null) foreach (var x in s) a.Add(x);
            return a;
        }
    }

    /// <summary>Argument readers for tool input (JSON object).</summary>
    public static class Args
    {
        public static JsonNode Get(JsonObject a, string k) =>
            a != null && a.TryGetPropertyValue(k, out var v) ? v : null;

        public static bool Has(JsonObject a, string k) => Get(a, k) != null;

        public static string Str(JsonObject a, string k, string def = null)
        {
            var v = Get(a, k);
            return v == null ? def : J.AsString(v);
        }

        public static string ReqStr(JsonObject a, string k)
        {
            var s = Str(a, k);
            if (string.IsNullOrWhiteSpace(s)) throw new McpToolException($"Missing required argument '{k}'.");
            return s;
        }

        public static double? Num(JsonObject a, string k) { var v = Get(a, k); return v == null ? (double?)null : J.ToDouble(v); }
        public static double NumOr(JsonObject a, string k, double def) => Num(a, k) ?? def;
        public static double ReqNum(JsonObject a, string k) =>
            Num(a, k) ?? throw new McpToolException($"Missing required numeric argument '{k}'.");
        public static int Int(JsonObject a, string k, int def) { var v = Num(a, k); return v.HasValue ? (int)Math.Round(v.Value) : def; }

        public static bool Bool(JsonObject a, string k, bool def)
        {
            var v = Get(a, k);
            if (v is JsonValue jv)
            {
                if (jv.TryGetValue<bool>(out var b)) return b;
                if (bool.TryParse(J.AsString(v), out b)) return b;
            }
            return def;
        }

        public static ElementId Id(JsonObject a, string k)
        {
            var v = Get(a, k);
            return v == null ? null : new ElementId(J.ToLong(v));
        }

        public static ElementId ReqId(JsonObject a, string k) =>
            Id(a, k) ?? throw new McpToolException($"Missing required element id argument '{k}'.");

        public static List<ElementId> Ids(JsonObject a, string k, bool required = false)
        {
            var v = Get(a, k);
            var list = new List<ElementId>();
            if (v is JsonArray arr) foreach (var x in arr) { if (x != null) list.Add(new ElementId(J.ToLong(x))); }
            else if (v != null) list.Add(new ElementId(J.ToLong(v)));
            if (required && list.Count == 0) throw new McpToolException($"Argument '{k}' must contain at least one element id.");
            return list;
        }

        public static List<string> Strs(JsonObject a, string k)
        {
            var v = Get(a, k);
            var list = new List<string>();
            if (v is JsonArray arr) foreach (var x in arr) { if (x != null) list.Add(J.AsString(x)); }
            else if (v != null) list.Add(J.AsString(v));
            return list;
        }

        public static XYZ PointMm(JsonObject a, string k, XYZ def = null)
        {
            var v = Get(a, k);
            if (v == null)
            {
                if (def != null) return def;
                throw new McpToolException($"Missing required point argument '{k}' ([x,y,z] in mm).");
            }
            return J.PointMm(v);
        }

        public static List<XYZ> PointsMm(JsonObject a, string k)
        {
            if (!(Get(a, k) is JsonArray arr)) throw new McpToolException($"Argument '{k}' must be an array of points [[x,y,z],...] in mm.");
            return arr.Select(J.PointMm).ToList();
        }

        public static TEnum Enum<TEnum>(JsonObject a, string k, TEnum def) where TEnum : struct
        {
            var s = Str(a, k);
            if (string.IsNullOrWhiteSpace(s)) return def;
            if (System.Enum.TryParse<TEnum>(s, true, out var r)) return r;
            throw new McpToolException($"Invalid value '{s}' for '{k}'. Allowed: {string.Join(", ", System.Enum.GetNames(typeof(TEnum)))}");
        }
    }

    /// <summary>JSON-schema builders used for tool definitions.</summary>
    public static class S
    {
        public sealed class Prop
        {
            public string Name; public JsonObject Schema; public bool Required;
        }

        public static Prop P(string name, JsonObject schema, bool required = false) =>
            new Prop { Name = name, Schema = schema, Required = required };

        public static JsonObject Obj(params Prop[] props)
        {
            var p = new JsonObject();
            var req = new JsonArray();
            foreach (var x in props) { p[x.Name] = x.Schema; if (x.Required) req.Add(x.Name); }
            var o = new JsonObject { ["type"] = "object", ["properties"] = p };
            if (req.Count > 0) o["required"] = req;
            return o;
        }

        public static JsonObject Str(string d, params string[] values)
        {
            var o = new JsonObject { ["type"] = "string", ["description"] = d };
            if (values != null && values.Length > 0) o["enum"] = J.Strs(values);
            return o;
        }

        public static JsonObject Num(string d) => new JsonObject { ["type"] = "number", ["description"] = d };
        public static JsonObject Int(string d) => new JsonObject { ["type"] = "integer", ["description"] = d };
        public static JsonObject Bool(string d) => new JsonObject { ["type"] = "boolean", ["description"] = d };
        public static JsonObject Id(string d) => new JsonObject { ["type"] = "integer", ["description"] = d + " (ElementId value)" };
        public static JsonObject Ids(string d) => new JsonObject
        {
            ["type"] = "array", ["items"] = new JsonObject { ["type"] = "integer" }, ["description"] = d + " (ElementId values)"
        };
        public static JsonObject StrArr(string d) => new JsonObject
        {
            ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" }, ["description"] = d
        };
        public static JsonObject Point(string d) => new JsonObject
        {
            ["type"] = "array", ["items"] = new JsonObject { ["type"] = "number" }, ["minItems"] = 2, ["maxItems"] = 3,
            ["description"] = d + " [x, y, z] in millimetres (project internal origin)."
        };
        public static JsonObject Points(string d) => new JsonObject
        {
            ["type"] = "array",
            ["items"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "number" } },
            ["description"] = d + " Array of [x, y, z] points in millimetres."
        };
        public static JsonObject Arr(JsonObject items, string d) => new JsonObject { ["type"] = "array", ["items"] = items, ["description"] = d };
        public static JsonObject Any(string d) => new JsonObject { ["description"] = d };
        public static JsonObject ObjAny(string d) => new JsonObject { ["type"] = "object", ["description"] = d, ["additionalProperties"] = true };
    }
}
