using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace RevitMcp;

/// <summary>Buttons stay enabled even with no document open (e.g. start the server from the Home screen).</summary>
public sealed class AlwaysAvailable : IExternalCommandAvailability
{
    public bool IsCommandAvailable(UIApplication app, CategorySet selectedCategories) => true;
}

[Transaction(TransactionMode.ReadOnly)]
public sealed class ToggleServerCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
    {
        var app = BridgeApp.Instance;
        if (app == null) { message = "Revit MCP add-in is not initialised. See " + Log.FilePath; return Result.Failed; }

        if (app.IsRunning)
        {
            app.Stop();
            return Result.Succeeded;
        }
        if (!app.Start())
        {
            TaskDialog.Show("Revit MCP", $"The MCP server could not be started.\n\n{app.LastError}\n\nLog: {Log.FilePath}");
            return Result.Cancelled; // we already showed the reason; avoid Revit's generic failure dialog
        }
        return Result.Succeeded;
    }
}

[Transaction(TransactionMode.ReadOnly)]
public sealed class ShowToolsCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
    {
        ToolListForm.ShowSingle(data.Application.MainWindowHandle);
        return Result.Succeeded;
    }
}
