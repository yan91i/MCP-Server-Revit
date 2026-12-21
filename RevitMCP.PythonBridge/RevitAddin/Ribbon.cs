using Autodesk.Revit.UI;

namespace RevitMcp;

/// <summary>Creates the "Revit MCP" panel on the Add-Ins tab with two buttons.</summary>
internal static class Ribbon
{
    public const string PanelName = "Revit MCP";

    /// <returns>The server toggle button, so its text and icon can follow the server state.</returns>
    public static PushButton Create(UIControlledApplication app)
    {
        var panel = app.CreateRibbonPanel(PanelName); // no tab name => Add-Ins tab
        string asm = typeof(Ribbon).Assembly.Location;
        string always = typeof(AlwaysAvailable).FullName!;

        var toggle = (PushButton)panel.AddItem(new PushButtonData("RevitMcp.ToggleServer", "MCP Server\nOFF", asm, typeof(ToggleServerCommand).FullName)
        {
            AvailabilityClassName = always,
            ToolTip = "Start or stop the local MCP server used by AI clients.",
            LongDescription = "When ON, AI clients (e.g. Cherry Studio) can call Revit tools through the MCP server. When OFF, all calls are refused.",
            LargeImage = Icons.Get("server_off_32"),
            Image = Icons.Get("server_off_16"),
        });

        panel.AddItem(new PushButtonData("RevitMcp.ShowTools", "Toolset\nList", asm, typeof(ShowToolsCommand).FullName)
        {
            AvailabilityClassName = always,
            ToolTip = $"Show the {ToolCatalog.All.Length} MCP tools, their groups and read/write access, plus server status.",
            LargeImage = Icons.Get("tools_32"),
            Image = Icons.Get("tools_16"),
        });
        return toggle;
    }
}
