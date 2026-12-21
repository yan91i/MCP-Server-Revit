using System;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevitMcp.Core;
using RevitMcp.UI;

namespace RevitMcp.Commands
{
    /// <summary>Buttons stay enabled with no document open (zero-document state) and in every view.</summary>
    public sealed class AlwaysAvailable : IExternalCommandAvailability
    {
        public bool IsCommandAvailable(UIApplication applicationData, CategorySet selectedCategories) => true;
    }

    [Transaction(TransactionMode.Manual)]
    public sealed class ToggleServerCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            var app = App.Instance;
            if (app == null) { message = "Revit MCP is not initialised."; return Result.Failed; }
            try
            {
                bool wasRunning = app.IsServerRunning;
                bool running = app.ToggleServer();
                if (!wasRunning && !running)
                {
                    TaskDialog.Show("Revit MCP", "The MCP server could not be started.\n\n" + (app.LastServerError ?? "Unknown error") +
                                                 "\n\nLog: " + Logger.LogPath);
                    return Result.Failed;
                }
                ToolsWindow.RefreshIfOpen();
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                message = ex.Message;
                Logger.Error("Toggle failed", ex);
                return Result.Failed;
            }
        }
    }

    [Transaction(TransactionMode.Manual)]
    public sealed class ShowToolsCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                ToolsWindow.ShowSingleton(commandData.Application.MainWindowHandle);
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                message = ex.Message;
                Logger.Error("Show tools failed", ex);
                return Result.Failed;
            }
        }
    }
}
