using System.Text.Json;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace RevitMcp;

internal sealed record ElementSummary(long id, string name, string? category, string className, string uniqueId);

internal static class R
{
    public static Document Doc(UIApplication ui) =>
        ui.ActiveUIDocument?.Document ?? throw new InvalidOperationException("No active Revit document. Open a model first.");

    public static Element E(Document d, ElementId id) =>
        d.GetElement(id) ?? throw new ArgumentException($"Element {id.Value} not found");

    public static T E<T>(Document d, ElementId id, string what) where T : Element =>
        d.GetElement(id) as T ?? throw new ArgumentException($"{what}: element {id.Value} is missing or not a {typeof(T).Name}");

    public static ElementSummary Sum(Element e) => new(e.Id.Value, e.Name, e.Category?.Name, e.GetType().Name, e.UniqueId);

    public static object Pt(XYZ p) => new { x = p.X, y = p.Y, z = p.Z };

    /// <summary>Accepts BuiltInCategory names (OST_Walls, language independent) or localized display names.</summary>
    public static Category FindCategory(Document d, string name)
    {
        if (name.StartsWith("OST_", StringComparison.Ordinal) && Enum.TryParse<BuiltInCategory>(name, out var bic))
            return Category.GetCategory(d, bic) ?? throw new ArgumentException($"Category {name} not available in this document");
        foreach (Category c in d.Settings.Categories)
            if (c.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) return c;
        throw new ArgumentException($"Category '{name}' not found (tip: use a BuiltInCategory such as OST_Walls)");
    }

    public static ConnectorSet? Connectors(Element e) => e switch
    {
        MEPCurve m => m.ConnectorManager?.Connectors,
        FamilyInstance f => f.MEPModel?.ConnectorManager?.Connectors,
        _ => null
    };

    /// <summary>Selects a connector by stable connector id (preferred) or by enumeration index.</summary>
    public static Connector Connector(Document d, JsonElement j, string prefix)
    {
        var e = E(d, J.Id(j, prefix + "element_id"));
        var set = Connectors(e) ?? throw new ArgumentException($"Element {e.Id.Value} has no MEP connectors");
        bool byId = J.Has(j, prefix + "connector_id");
        long wanted = byId ? J.ReqL(j, prefix + "connector_id") : J.L(j, prefix + "connector_index", -1);
        if (wanted < 0) throw new ArgumentException($"'{prefix}connector_id' or '{prefix}connector_index' is required");
        string mode = byId ? "id" : "index";
        int i = 0;
        foreach (Connector c in set)
        {
            if (byId ? c.Id == wanted : i == wanted) return c;
            i++;
        }
        throw new ArgumentException($"Connector {mode} {wanted} not found on element {e.Id.Value}");
    }

    public static void ValidatePair(Connector a, Connector b)
    {
        if (a.Owner.Id == b.Owner.Id) throw new ArgumentException("Connectors must belong to different elements");
        if (a.Domain != b.Domain) throw new ArgumentException($"Connector domains differ ({a.Domain} vs {b.Domain})");
        if (a.IsConnected) throw new InvalidOperationException("Connector A is already connected");
        if (b.IsConnected) throw new InvalidOperationException("Connector B is already connected");
    }

    /// <summary>Rejects elements owned by other users (worksharing) and, optionally, pinned elements.</summary>
    public static void EnsureEditable(Document d, IEnumerable<ElementId> ids, bool rejectPinned)
    {
        foreach (var id in ids)
        {
            var e = E(d, id);
            if (rejectPinned && e.Pinned) throw new InvalidOperationException($"Element {id.Value} is pinned; unpin it in Revit first");
            if (d.IsWorkshared && WorksharingUtils.GetCheckoutStatus(d, id) == CheckoutStatus.OwnedByOtherUser)
                throw new InvalidOperationException($"Element {id.Value} is owned by another user");
        }
    }

    public static object? ParamValue(Parameter p) => p.StorageType switch
    {
        StorageType.String => p.AsString(),
        StorageType.Integer => p.AsInteger(),
        StorageType.Double => p.AsDouble(),
        StorageType.ElementId => p.AsElementId()?.Value,
        _ => null
    };
}
