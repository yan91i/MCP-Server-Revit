using System.Text.Json;
using System.Text.RegularExpressions;
using Autodesk.Revit.DB;

namespace RevitMcp;

/// <summary>Generic JSON rule engine (model_check). Rules are validated and regexes compiled once before scanning.</summary>
internal static class RuleEngine
{
    const int MaxIssues = 1000;
    static readonly string[] Kinds = { "name_regex", "parameter_required", "parameter_regex" };

    public static object Run(Document d, JsonElement j)
    {
        if (!j.TryGetProperty("rules", out var arr) || arr.ValueKind != JsonValueKind.Array) throw new ArgumentException("'rules' array is required");
        var rules = arr.EnumerateArray().ToArray();
        if (rules.Length is < 1 or > 100) throw new ArgumentException("1-100 rules allowed");

        var issues = new List<object>();
        var summary = new List<object>();
        foreach (var r in rules)
        {
            string id = J.S(r, "id", "?"), kind = J.S(r, "kind"), cat = J.S(r, "category"), param = J.S(r, "parameter");
            if (!Kinds.Contains(kind)) { summary.Add(new { id, status = "ERROR", error = $"Unknown kind '{kind}' ({string.Join(", ", Kinds)})" }); continue; }
            if (kind != "name_regex" && param.Length == 0) { summary.Add(new { id, status = "ERROR", error = "'parameter' is required" }); continue; }
            Regex? regex = null;
            try
            {
                if (kind != "parameter_required") regex = new Regex(J.S(r, "pattern"), RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
                var q = new FilteredElementCollector(d).WhereElementIsNotElementType();
                if (cat.Length > 0) q = q.OfCategoryId(R.FindCategory(d, cat).Id);
                int checkedCount = 0, failed = 0;
                foreach (var e in q)
                {
                    checkedCount++;
                    string? value = kind == "name_regex" ? e.Name : ReadParam(e, param);
                    bool bad = kind switch
                    {
                        "name_regex" => !regex!.IsMatch(value ?? ""),
                        "parameter_required" => string.IsNullOrWhiteSpace(value),
                        _ => value == null || !regex!.IsMatch(value)
                    };
                    if (!bad) continue;
                    failed++;
                    if (issues.Count < MaxIssues)
                        issues.Add(new { rule = id, elementId = e.Id.Value, elementName = e.Name, value, message = kind == "parameter_required" ? "Parameter empty or missing" : "Value does not match pattern" });
                }
                summary.Add(new { id, status = failed > 0 ? "FAIL" : checkedCount == 0 ? "NOT_APPLICABLE" : "PASS", checkedElements = checkedCount, failed });
            }
            catch (Exception ex) { summary.Add(new { id, status = "ERROR", error = ex.Message }); }
        }
        return new { rules = summary, issues, truncated = issues.Count >= MaxIssues };
    }

    static string? ReadParam(Element e, string name)
    {
        var p = e.LookupParameter(name);
        if (p == null || !p.HasValue) return null;
        return p.StorageType == StorageType.String ? p.AsString() : p.AsValueString();
    }
}
