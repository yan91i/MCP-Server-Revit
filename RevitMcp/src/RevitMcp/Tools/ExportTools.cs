using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Autodesk.Revit.DB;
using RevitMcp.Core;
using RevitMcp.Mcp;

namespace RevitMcp.Tools
{
    /// <summary>Exports write files that cannot be rolled back, so they are not allowed inside tools_batch.</summary>
    public static class ExportTools
    {
        private static JsonArray NewFiles(string folder, DateTime since) =>
            J.Strs(Directory.Exists(folder)
                ? Directory.GetFiles(folder).Where(f => File.GetLastWriteTime(f) >= since.AddSeconds(-2)).OrderBy(f => f)
                : Enumerable.Empty<string>());

        private static List<ElementId> ViewIdsOrActive(ToolContext c, JsonObject a, string key)
        {
            var ids = Args.Ids(a, key);
            if (ids.Count == 0) ids.Add((c.Doc.ActiveView ?? throw new McpToolException("No active view. Pass viewIds.")).Id);
            return ids;
        }

        public static void Register(ToolRegistry r)
        {
            const string C = "Export";

            r.Add("export_ifc", C, "Export the model (or the elements visible in a view) to IFC.",
                S.Obj(S.P("folder", S.Str("Output folder"), true), S.P("fileName", S.Str("File name without extension"), true),
                      S.P("version", S.Str("IFC version (default IFC4). Any IFCVersion enum name, e.g. IFC2x3CV2, IFC4, IFC4RV, IFC4DTV")),
                      S.P("viewId", S.Id("Export only elements visible in this view")),
                      S.P("exportBaseQuantities", S.Bool("Export base quantities (default false)"))),
                (c, a) =>
                {
                    var doc = c.Doc;
                    var folder = Args.ReqStr(a, "folder"); Directory.CreateDirectory(folder);
                    var start = DateTime.Now;
                    var opt = new IFCExportOptions
                    {
                        FileVersion = Args.Enum(a, "version", IFCVersion.IFC4),
                        ExportBaseQuantities = Args.Bool(a, "exportBaseQuantities", false)
                    };
                    var vid = Args.Id(a, "viewId"); if (vid != null) opt.FilterViewId = vid;
                    bool ok = Tx.Run(doc, "MCP: IFC export", c, () => doc.Export(folder, Args.ReqStr(a, "fileName"), opt));
                    return new JsonObject { ["ok"] = ok, ["files"] = NewFiles(folder, start) };
                }, ToolMode.Manual);

            r.Add("export_dwg", C, "Export views/sheets to DWG. Optionally use a named export setup.",
                S.Obj(S.P("folder", S.Str("Output folder"), true), S.P("prefix", S.Str("File name prefix")),
                      S.P("viewIds", S.Ids("Views or sheets (default active view)")), S.P("setupName", S.Str("DWG export setup name")),
                      S.P("mergedViews", S.Bool("Merge views on sheets into one file (default false)"))),
                (c, a) =>
                {
                    var doc = c.Doc;
                    var folder = Args.ReqStr(a, "folder"); Directory.CreateDirectory(folder);
                    var start = DateTime.Now;
                    var setup = Args.Str(a, "setupName");
                    var opt = (setup != null ? DWGExportOptions.GetPredefinedOptions(doc, setup) : null) ?? new DWGExportOptions();
                    opt.MergedViews = Args.Bool(a, "mergedViews", false);
                    bool ok = doc.Export(folder, Args.Str(a, "prefix", doc.Title), ViewIdsOrActive(c, a, "viewIds"), opt);
                    return new JsonObject { ["ok"] = ok, ["files"] = NewFiles(folder, start) };
                }, ToolMode.Manual);

            r.Add("export_pdf", C, "Export views/sheets to PDF (native Revit PDF exporter).",
                S.Obj(S.P("folder", S.Str("Output folder"), true), S.P("viewIds", S.Ids("Views or sheets (default active view)")),
                      S.P("fileName", S.Str("File name for combined output")), S.P("combine", S.Bool("Combine into one PDF (default true)"))),
                (c, a) =>
                {
                    var doc = c.Doc;
                    var folder = Args.ReqStr(a, "folder"); Directory.CreateDirectory(folder);
                    var start = DateTime.Now;
                    var opt = new PDFExportOptions { Combine = Args.Bool(a, "combine", true) };
                    var fn = Args.Str(a, "fileName"); if (fn != null) opt.FileName = fn;
                    bool ok = doc.Export(folder, ViewIdsOrActive(c, a, "viewIds"), opt);
                    return new JsonObject { ["ok"] = ok, ["files"] = NewFiles(folder, start) };
                }, ToolMode.Manual);

            r.Add("export_nwc", C, "Export to Navisworks NWC (requires the Navisworks NWC exporter for Revit 2026 to be installed).",
                S.Obj(S.P("folder", S.Str("Output folder"), true), S.P("fileName", S.Str("File name without extension"), true),
                      S.P("viewId", S.Id("Export only this 3D view (default: whole model)")),
                      S.P("sharedCoordinates", S.Bool("Use shared coordinates (default true)")),
                      S.P("exportLinks", S.Bool("Include linked models (default false)")),
                      S.P("convertElementProperties", S.Bool("Convert element properties (default true)"))),
                (c, a) =>
                {
                    var doc = c.Doc;
                    if (!OptionalFunctionalityUtils.IsNavisworksExporterAvailable())
                        throw new McpToolException("The Navisworks NWC exporter is not installed for this Revit version.");
                    var folder = Args.ReqStr(a, "folder"); Directory.CreateDirectory(folder);
                    var start = DateTime.Now;
                    var opt = new NavisworksExportOptions
                    {
                        ExportLinks = Args.Bool(a, "exportLinks", false),
                        ConvertElementProperties = Args.Bool(a, "convertElementProperties", true),
                        Coordinates = Args.Bool(a, "sharedCoordinates", true) ? NavisworksCoordinates.Shared : NavisworksCoordinates.Internal
                    };
                    var vid = Args.Id(a, "viewId");
                    if (vid != null) { opt.ExportScope = NavisworksExportScope.View; opt.ViewId = vid; }
                    else opt.ExportScope = NavisworksExportScope.Model;
                    doc.Export(folder, Args.ReqStr(a, "fileName"), opt);
                    return new JsonObject { ["ok"] = true, ["files"] = NewFiles(folder, start) };
                }, ToolMode.Manual);

            r.Add("export_image", C, "Export views/sheets to image files (PNG default).",
                S.Obj(S.P("folder", S.Str("Output folder"), true), S.P("prefix", S.Str("File name prefix (default 'view')")),
                      S.P("viewIds", S.Ids("Views (default active view)")), S.P("pixelSize", S.Int("Image width in pixels (default 1920)")),
                      S.P("format", S.Str("Image format (default PNG)", "PNG", "JPEGLossless", "JPEGMedium", "BMP", "TIFF"))),
                (c, a) =>
                {
                    var doc = c.Doc;
                    var folder = Args.ReqStr(a, "folder"); Directory.CreateDirectory(folder);
                    var start = DateTime.Now;
                    var fmt = Args.Enum(a, "format", ImageFileType.PNG);
                    var opt = new ImageExportOptions
                    {
                        ExportRange = ExportRange.SetOfViews,
                        FilePath = Path.Combine(folder, Args.Str(a, "prefix", "view")),
                        ZoomType = ZoomFitType.FitToPage,
                        PixelSize = Math.Min(10000, Math.Max(64, Args.Int(a, "pixelSize", 1920))),
                        FitDirection = FitDirectionType.Horizontal,
                        ImageResolution = ImageResolution.DPI_150,
                        HLRandWFViewsFileType = fmt,
                        ShadowViewsFileType = fmt
                    };
                    opt.SetViewsAndSheets(ViewIdsOrActive(c, a, "viewIds"));
                    doc.ExportImage(opt);
                    return new JsonObject { ["files"] = NewFiles(folder, start) };
                }, ToolMode.Manual);
        }
    }
}
