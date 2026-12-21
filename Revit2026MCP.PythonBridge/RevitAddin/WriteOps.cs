using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.DB.Plumbing;
using Autodesk.Revit.DB.Structure;

namespace RevitMcp;

/// <summary>
/// One registry for every write operation, used by both single calls and batch,
/// so arguments and validation are identical in both paths.
/// </summary>
internal static class WriteOps
{
    public static readonly Dictionary<string, Func<Document, JsonElement, object>> Ops = new(StringComparer.Ordinal)
    {
        ["set_parameter"] = SetParameter,
        ["delete_elements"] = Delete,
        ["create_level"] = CreateLevel,
        ["move_element"] = Move,
        ["create_wall"] = CreateWall,
        ["create_pipe"] = CreatePipe,
        ["create_duct"] = CreateDuct,
        ["place_equipment"] = PlaceEquipment,
        ["connect_connectors"] = Connect,
        ["create_fitting"] = CreateFitting,
        ["route_mep"] = Route,
    };

    static void RequireConfirm(JsonElement j, bool dry)
    {
        if (!dry && !J.B(j, "confirm"))
            throw new InvalidOperationException("confirm=true is required for committed writes (or set dry_run=true to preview)");
    }

    public static object Single(Document d, string op, JsonElement j)
    {
        bool dry = J.B(j, "dry_run");
        RequireConfirm(j, dry);
        return Tx.Group(d, "MCP: " + op, dry, () =>
        {
            var (result, warnings) = Tx.Run(d, "MCP: " + op, () => Ops[op](d, j));
            return new { ok = true, dryRun = dry, result, warnings };
        });
    }

    /// <summary>
    /// Atomic batch. Any "*_id" argument may reference the element created by an earlier step with "$&lt;stepIndex&gt;",
    /// e.g. {"op":"create_wall","level_id":"$0",...} after step 0 created a level.
    /// </summary>
    public static object Batch(Document d, JsonElement j)
    {
        bool dry = J.B(j, "dry_run");
        RequireConfirm(j, dry);
        if (!j.TryGetProperty("steps", out var s) || s.ValueKind != JsonValueKind.Array) throw new ArgumentException("'steps' array is required");
        var steps = s.EnumerateArray().ToArray();
        if (steps.Length is < 1 or > 50) throw new ArgumentException("batch needs 1-50 steps");
        var created = new List<long?>();
        var results = new List<object>();
        return Tx.Group(d, "MCP batch", dry, () =>
        {
            for (int i = 0; i < steps.Length; i++)
            {
                var step = ResolveRefs(steps[i], created, i);
                var op = J.S(step, "op");
                if (!Ops.TryGetValue(op, out var fn)) throw new ArgumentException($"Step {i}: operation '{op}' is not allowed in batch");
                try
                {
                    var (result, warnings) = Tx.Run(d, $"MCP step {i + 1}: {op}", () => fn(d, step));
                    created.Add((result as ElementSummary)?.id);
                    results.Add(new { index = i, op, result, warnings });
                }
                catch (Exception e)
                {
                    throw new InvalidOperationException($"Step {i} ({op}) failed: {e.Message}. Whole batch rolled back.", e);
                }
            }
            return new { ok = true, dryRun = dry, steps = results };
        });
    }

    static readonly Regex StepRef = new(@"^\$(\d+)$", RegexOptions.Compiled);

    static JsonElement ResolveRefs(JsonElement step, List<long?> created, int index)
    {
        if (step.ValueKind != JsonValueKind.Object) throw new ArgumentException($"Step {index} must be an object");
        var node = JsonNode.Parse(step.GetRawText())!.AsObject();
        foreach (var key in node.Select(p => p.Key).Where(k => k.EndsWith("_id", StringComparison.Ordinal)).ToList())
        {
            if (node[key] is JsonValue v && v.TryGetValue<string>(out var text) && StepRef.Match(text) is { Success: true } m)
            {
                int k = int.Parse(m.Groups[1].Value);
                if (k >= index) throw new ArgumentException($"Step {index}: '{key}' references step {k}, which has not run yet");
                node[key] = created[k] ?? throw new ArgumentException($"Step {index}: step {k} did not create an element");
            }
        }
        using var doc = JsonDocument.Parse(node.ToJsonString());
        return doc.RootElement.Clone();
    }

    // ---------- element operations ----------

    static Parameter FindParameter(Element e, JsonElement j)
    {
        var bip = J.S(j, "builtin_parameter");
        if (bip.Length > 0)
        {
            if (!Enum.TryParse<BuiltInParameter>(bip, out var b)) throw new ArgumentException($"Unknown BuiltInParameter '{bip}'");
            return e.get_Parameter(b) ?? throw new ArgumentException($"Element has no {bip}");
        }
        var name = J.S(j, "parameter");
        if (name.Length == 0) throw new ArgumentException("'parameter' or 'builtin_parameter' is required");
        var matches = e.GetParameters(name);
        if (matches.Count == 0) throw new ArgumentException($"Parameter '{name}' not found");
        if (matches.Count > 1) throw new ArgumentException($"Parameter name '{name}' matches {matches.Count} parameters; use builtin_parameter");
        return matches[0];
    }

    static object SetParameter(Document d, JsonElement j)
    {
        var e = R.E(d, J.Id(j, "element_id"));
        R.EnsureEditable(d, new[] { e.Id }, rejectPinned: false);
        var p = FindParameter(e, j);
        if (p.IsReadOnly) throw new InvalidOperationException($"Parameter '{p.Definition?.Name}' is read-only");
        bool ok;
        if (J.Has(j, "value_string"))
        {
            // Unit-aware, uses the project's display units, e.g. "2400" (mm project) or "2400 mm".
            ok = p.SetValueString(J.S(j, "value_string"));
        }
        else
        {
            if (!j.TryGetProperty("value", out var v)) throw new ArgumentException("'value' or 'value_string' is required");
            ok = p.StorageType switch
            {
                StorageType.String => p.Set(v.ValueKind switch { JsonValueKind.Null => "", JsonValueKind.String => v.GetString()!, _ => v.GetRawText() }),
                StorageType.Integer => p.Set(v.ValueKind switch { JsonValueKind.True => 1, JsonValueKind.False => 0, _ => v.GetInt32() }),
                StorageType.Double => p.Set(v.GetDouble()),
                StorageType.ElementId => p.Set(new ElementId(v.GetInt64())),
                _ => throw new InvalidOperationException("Parameter has no storage type")
            };
        }
        if (!ok) throw new InvalidOperationException("Revit rejected the value");
        return new { elementId = e.Id.Value, parameter = p.Definition?.Name, value = R.ParamValue(p), display = p.AsValueString() };
    }

    static object Delete(Document d, JsonElement j)
    {
        var ids = J.Ids(j, "element_ids", 100);
        R.EnsureEditable(d, ids, rejectPinned: true);
        var deleted = d.Delete(ids);
        return new { requested = ids.Length, totalDeleted = deleted.Count, deletedIds = deleted.Take(500).Select(x => x.Value).ToArray(), note = "Includes dependent elements" };
    }

    static object CreateLevel(Document d, JsonElement j)
    {
        var level = Level.Create(d, J.ReqD(j, "elevation_feet"));
        var name = J.S(j, "name");
        if (name.Length > 0) level.Name = name;
        return R.Sum(level);
    }

    static object Move(Document d, JsonElement j)
    {
        var id = J.Id(j, "element_id");
        R.EnsureEditable(d, new[] { id }, rejectPinned: true);
        ElementTransformUtils.MoveElement(d, id, J.P(j, "translation_feet"));
        return R.Sum(R.E(d, id));
    }

    static object CreateWall(Document d, JsonElement j)
    {
        XYZ a = J.P(j, "start_feet"), b = J.P(j, "end_feet");
        if (a.DistanceTo(b) <= d.Application.ShortCurveTolerance) throw new ArgumentException("Wall is shorter than Revit's short-curve tolerance");
        var level = R.E<Level>(d, J.Id(j, "level_id"), "level_id");
        var line = Line.CreateBound(a, b);
        bool structural = J.B(j, "structural");
        Wall wall;
        if (J.Has(j, "wall_type_id"))
        {
            var type = R.E<WallType>(d, J.Id(j, "wall_type_id"), "wall_type_id");
            wall = Wall.Create(d, line, type.Id, level.Id, J.D(j, "height_feet", 10), J.D(j, "offset_feet", 0), false, structural);
        }
        else wall = Wall.Create(d, line, level.Id, structural);
        return R.Sum(wall);
    }

    // V2 used pipe_type_id / duct_type_id, V3 used type_id: both accepted.
    static ElementId TypeId(JsonElement j, string legacy) => J.Has(j, "type_id") ? J.Id(j, "type_id") : J.Id(j, legacy);

    static object CreatePipe(Document d, JsonElement j)
    {
        var type = R.E<PipeType>(d, TypeId(j, "pipe_type_id"), "type_id");
        var sys = R.E<PipingSystemType>(d, J.Id(j, "system_type_id"), "system_type_id");
        var level = R.E<Level>(d, J.Id(j, "level_id"), "level_id");
        var pipe = Pipe.Create(d, sys.Id, type.Id, level.Id, J.P(j, "start_feet"), J.P(j, "end_feet"));
        if (J.Has(j, "diameter_feet")) pipe.get_Parameter(BuiltInParameter.RBS_PIPE_DIAMETER_PARAM)?.Set(J.ReqD(j, "diameter_feet"));
        return R.Sum(pipe);
    }

    static object CreateDuct(Document d, JsonElement j)
    {
        var type = R.E<DuctType>(d, TypeId(j, "duct_type_id"), "type_id");
        var sys = R.E<MechanicalSystemType>(d, J.Id(j, "system_type_id"), "system_type_id");
        var level = R.E<Level>(d, J.Id(j, "level_id"), "level_id");
        var duct = Duct.Create(d, sys.Id, type.Id, level.Id, J.P(j, "start_feet"), J.P(j, "end_feet"));
        if (J.Has(j, "width_feet")) duct.get_Parameter(BuiltInParameter.RBS_CURVE_WIDTH_PARAM)?.Set(J.ReqD(j, "width_feet"));
        if (J.Has(j, "height_feet")) duct.get_Parameter(BuiltInParameter.RBS_CURVE_HEIGHT_PARAM)?.Set(J.ReqD(j, "height_feet"));
        if (J.Has(j, "diameter_feet")) duct.get_Parameter(BuiltInParameter.RBS_CURVE_DIAMETER_PARAM)?.Set(J.ReqD(j, "diameter_feet"));
        return R.Sum(duct);
    }

    static object PlaceEquipment(Document d, JsonElement j)
    {
        var symbol = R.E<FamilySymbol>(d, J.Id(j, "symbol_id"), "symbol_id");
        var level = R.E<Level>(d, J.Id(j, "level_id"), "level_id");
        if (!symbol.IsActive) { symbol.Activate(); d.Regenerate(); }
        var point = J.P(j, "point_feet");
        var inst = d.Create.NewFamilyInstance(point, symbol, level, StructuralType.NonStructural);
        var deg = J.D(j, "rotation_degrees", 0);
        if (Math.Abs(deg) > 1e-9)
            ElementTransformUtils.RotateElement(d, inst.Id, Line.CreateBound(point, point + XYZ.BasisZ), deg * Math.PI / 180.0);
        return R.Sum(inst);
    }

    static object Connect(Document d, JsonElement j)
    {
        Connector a = R.Connector(d, j, "a_"), b = R.Connector(d, j, "b_");
        R.ValidatePair(a, b);
        double gap = a.Origin.DistanceTo(b.Origin);
        if (gap > 0.01 && !J.B(j, "allow_gap"))
            throw new InvalidOperationException($"Connectors are {gap:F3} ft apart; use create_fitting/route_mep, or allow_gap=true for a logical connection");
        a.ConnectTo(b);
        return new { connected = true, gapFeet = gap, a = a.Owner.Id.Value, b = b.Owner.Id.Value };
    }

    static object CreateFitting(Document d, JsonElement j)
    {
        Connector a = R.Connector(d, j, "a_"), b = R.Connector(d, j, "b_");
        R.ValidatePair(a, b);
        FamilyInstance f = J.S(j, "kind") switch
        {
            "elbow" => d.Create.NewElbowFitting(a, b),
            "union" => d.Create.NewUnionFitting(a, b),
            "transition" => d.Create.NewTransitionFitting(a, b),
            var k => throw new ArgumentException($"Unsupported fitting kind '{k}' (elbow, union, transition)")
        };
        return R.Sum(f);
    }

    static object Route(Document d, JsonElement j)
    {
        Connector a = R.Connector(d, j, "a_"), b = R.Connector(d, j, "b_");
        R.ValidatePair(a, b);
        var level = R.E<Level>(d, J.Id(j, "level_id"), "level_id");
        Element curve = J.S(j, "kind") switch
        {
            "pipe" => Pipe.Create(d, R.E<PipeType>(d, J.Id(j, "type_id"), "type_id").Id, level.Id, a, b),
            "duct" => Duct.Create(d, R.E<DuctType>(d, J.Id(j, "type_id"), "type_id").Id, level.Id, a, b),
            var k => throw new ArgumentException($"kind must be pipe or duct, got '{k}'")
        };
        return R.Sum(curve);
    }
}
