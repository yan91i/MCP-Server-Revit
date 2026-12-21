using System.Text.Json;
using System.Text.RegularExpressions;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;

namespace RevitMcp;

/// <summary>
/// Partial automated subset of AAHK Annex A / Annex C rules. Each rule queries only what it needs.
/// MANUAL_REVIEW is never reported as PASS.
/// </summary>
internal static class AahkChecks
{
    const int MaxIssues = 1500;
    static readonly TimeSpan RxTimeout = TimeSpan.FromMilliseconds(100);
    static readonly Regex FileChars = new(@"^[A-Z0-9_-]+$", RegexOptions.Compiled, RxTimeout);
    static readonly Regex ViewName = new(@"^(AR|ST|EL|ML|PL)\s*-\s*(G|P|W|C|S)\s*-\s*.+$", RegexOptions.Compiled, RxTimeout);
    static readonly HashSet<ViewType> ModelViewTypes = new()
    {
        ViewType.FloorPlan, ViewType.CeilingPlan, ViewType.Elevation, ViewType.Section, ViewType.ThreeD,
        ViewType.Detail, ViewType.DraftingView, ViewType.AreaPlan, ViewType.EngineeringPlan
    };
    static readonly HashSet<string> AutomatedIds = new(StringComparer.OrdinalIgnoreCase) { "B2.1", "B3.1-b", "B3.2-a", "B3.2-d", "C1.4", "AA-5.3", "AA-5.5", "AA-5.2", "AA-CAT" };
    static readonly string[] Manual = { "B3.1-a", "B3.2-b", "B3.2-c", "B3.2-h", "B3.2-k", "B3.2-l", "C1.5", "C1.7", "C2.3", "C2.4", "C2.6", "LOD", "AAMS" };

    /// <summary>Central-model file name for workshared local copies (Title of a local copy carries a _username suffix).</summary>
    static string ModelFileName(Document d)
    {
        if (d.IsWorkshared)
        {
            try
            {
                var mp = d.GetWorksharingCentralModelPath();
                if (mp != null) return System.IO.Path.GetFileNameWithoutExtension(ModelPathUtils.ConvertModelPathToUserVisiblePath(mp));
            }
            catch { }
        }
        return System.IO.Path.GetFileNameWithoutExtension(string.IsNullOrEmpty(d.PathName) ? d.Title : d.PathName);
    }

    public static object Run(Document d, JsonElement j)
    {
        var requested = j.TryGetProperty("rule_ids", out var a) && a.ValueKind == JsonValueKind.Array
            ? a.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>();
        bool On(string id) => requested.Count == 0 || requested.Contains(id);

        var issues = new List<object>();
        var results = new List<object>();
        int dropped = 0;
        void Add(string id, string severity, string message, Element? e = null)
        {
            if (issues.Count < MaxIssues) issues.Add(new { ruleId = id, severity, elementId = e?.Id.Value, elementName = e?.Name, message });
            else dropped++;
        }
        void Rule(string id, string source, Action work)
        {
            if (!On(id)) return;
            int before = issues.Count + dropped;
            try
            {
                work();
                int n = issues.Count + dropped - before;
                results.Add(new { id, source, status = n > 0 ? "FAIL" : "PASS", issues = n });
            }
            catch (Exception ex) { results.Add(new { id, source, status = "ERROR", error = ex.Message }); }
        }

        Rule("B2.1", "Annex C BIM Model B2.1; Annex A 5.1", () =>
        {
            var name = ModelFileName(d);
            if (!FileChars.IsMatch(name)) Add("B2.1", "warning", $"Model name '{name}' contains characters other than A-Z, 0-9, '_' or '-'");
            if (name.Split('-').Length != 6) Add("B2.1", "warning", $"Model name '{name}' should contain six hyphen-separated fields");
        });
        Rule("B3.1-b", "Annex C BIM Model B3.1(b)", () =>
        {
            var unit = d.GetUnits().GetFormatOptions(SpecTypeId.Length).GetUnitTypeId();
            if (unit != UnitTypeId.Millimeters && unit != UnitTypeId.Meters) Add("B3.1-b", "warning", $"Length display unit is {unit.TypeId}, expected mm or m");
        });
        Rule("B3.2-a", "Annex C BIM Model B3.2(a)", () =>
        {
            var info = d.ProjectInformation ?? throw new InvalidOperationException("No Project Information (family document?)");
            if (string.IsNullOrWhiteSpace(info.Name)) Add("B3.2-a", "warning", "Project Name is empty", info);
            if (string.IsNullOrWhiteSpace(info.Number)) Add("B3.2-a", "warning", "Project Number is empty", info);
        });
        Rule("B3.2-d", "Annex C BIM Model B3.2(d)", () =>
        {
            var rooms = new FilteredElementCollector(d).OfCategory(BuiltInCategory.OST_Rooms).WhereElementIsNotElementType().OfType<Room>().ToArray();
            foreach (var g in rooms.Where(r => !string.IsNullOrEmpty(r.Number)).GroupBy(r => r.Number).Where(g => g.Count() > 1))
                foreach (var r in g) Add("B3.2-d", "warning", $"Duplicate room number {r.Number}", r);
            foreach (var r in rooms)
            {
                if (r.Location == null) Add("B3.2-d", "warning", "Room is not placed", r);
                else if (r.Area <= 0) Add("B3.2-d", "warning", "Room is not enclosed / redundant", r);
            }
        });
        Rule("C1.4", "Annex C BIM Model C1.4", () =>
        {
            foreach (var w in d.GetWarnings().Take(500))
            {
                var ids = w.GetFailingElements();
                if (ids.Count == 0) { Add("C1.4", "warning", w.GetDescriptionText()); continue; }
                foreach (var id in ids.Take(5)) Add("C1.4", "warning", w.GetDescriptionText(), d.GetElement(id));
            }
        });
        Rule("AA-5.3", "Annex A 5.3 Family Naming", () =>
        {
            foreach (var f in new FilteredElementCollector(d).OfClass(typeof(Family)).Cast<Family>())
            {
                if (f.IsInPlace) { Add("AA-5.3", "info", "In-place family: review necessity", f); continue; }
                if (!f.Name.StartsWith("AA-", StringComparison.Ordinal)) Add("AA-5.3", "warning", "Family name must start with 'AA-'", f);
            }
        });
        Rule("AA-5.5", "Annex A 5.5 View Naming", () =>
        {
            // Only real model/drafting views: excludes browsers, schedules, legends, sheets, internal views and templates.
            foreach (var v in new FilteredElementCollector(d).OfClass(typeof(View)).Cast<View>()
                         .Where(v => !v.IsTemplate && ModelViewTypes.Contains(v.ViewType)))
                if (!ViewName.IsMatch(v.Name)) Add("AA-5.5", "info", "View name does not follow the AAHK pattern", v);
        });
        Rule("AA-5.2", "Annex A 5.2 Workset Naming", () =>
        {
            if (!d.IsWorkshared) return;
            foreach (var w in new FilteredWorksetCollector(d).OfKind(WorksetKind.UserWorkset))
                if (w.Name.Contains("Annotation", StringComparison.OrdinalIgnoreCase)) Add("AA-5.2", "warning", $"Annotation workset is discouraged: {w.Name}");
        });
        Rule("AA-CAT", "Annex A 3.2 CAT Code; Annex C B3.1(d)", () =>
        {
            int scanned = 0;
            foreach (var e in new FilteredElementCollector(d).WhereElementIsNotElementType().WhereElementIsViewIndependent())
            {
                if (e.Category?.CategoryType != CategoryType.Model) continue;
                if (++scanned > 50000) { Add("AA-CAT", "info", "Scan stopped after 50,000 model elements"); break; }
                var p = e.LookupParameter("CAT Code");
                if (p != null && string.IsNullOrWhiteSpace(p.AsString())) Add("AA-CAT", "warning", "CAT Code is empty", e);
            }
        });
        foreach (var id in Manual.Where(On))
            results.Add(new { id, status = "MANUAL_REVIEW", reason = "Needs project-specific approved settings, external evidence or specialised validation" });

        var unknown = requested.Where(r => !AutomatedIds.Contains(r) && !Manual.Contains(r, StringComparer.OrdinalIgnoreCase)).ToArray();
        return new
        {
            document = d.Title, modelFileName = ModelFileName(d), results, issues,
            truncated = dropped > 0, droppedIssues = dropped, unknownRuleIds = unknown,
            disclaimer = "Automated findings are partial; MANUAL_REVIEW is not PASS."
        };
    }
}
