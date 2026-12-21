using System.Linq;
using System.Text.Json.Nodes;
using Autodesk.Revit.DB;
using RevitMcp.Core;
using RevitMcp.Mcp;

namespace RevitMcp.Tools
{
    public static class DocumentTools
    {
        public static void Register(ToolRegistry r)
        {
            const string C = "Document";

            r.Add("revit_app_info", C, "Revit application info (version, build, language, user) and the list of open documents.",
                S.Obj(), (c, a) =>
                {
                    var app = c.App;
                    var active = c.UiDoc?.Document;
                    var docs = new JsonArray();
                    foreach (Document d in app.Documents) docs.Add(ToolUtil.DocBrief(d, active));
                    return new JsonObject
                    {
                        ["versionNumber"] = app.VersionNumber,
                        ["versionName"] = app.VersionName,
                        ["versionBuild"] = app.VersionBuild,
                        ["subVersionNumber"] = app.SubVersionNumber,
                        ["language"] = app.Language.ToString(),
                        ["username"] = app.Username,
                        ["activeDocument"] = active?.Title,
                        ["openDocuments"] = docs
                    };
                });

            r.Add("doc_info", C, "Information about the target document: path, worksharing/central model, units, active view, phases and Project Information parameters.",
                S.Obj(), (c, a) =>
                {
                    var doc = c.Doc;
                    var o = ToolUtil.DocBrief(doc, c.UiDoc?.Document);
                    if (doc.IsWorkshared)
                    {
                        try { o["centralPath"] = ModelPathUtils.ConvertModelPathToUserVisiblePath(doc.GetWorksharingCentralModelPath()); } catch { }
                    }
                    try { o["lengthUnit"] = doc.GetUnits().GetFormatOptions(SpecTypeId.Length).GetUnitTypeId().TypeId; } catch { }
                    var av = doc.ActiveView;
                    if (av != null) o["activeView"] = new JsonObject { ["id"] = av.Id.Value, ["name"] = av.Name, ["viewType"] = av.ViewType.ToString() };
                    var phases = new JsonArray();
                    foreach (Phase ph in doc.Phases) phases.Add(new JsonObject { ["id"] = ph.Id.Value, ["name"] = ph.Name });
                    o["phases"] = phases;
                    try { o["activeProjectLocation"] = doc.ActiveProjectLocation?.Name; } catch { }
                    if (!doc.IsFamilyDocument && doc.ProjectInformation != null)
                    {
                        var pi = new JsonObject();
                        foreach (Parameter p in doc.ProjectInformation.Parameters)
                            if (p.Definition != null) pi[p.Definition.Name] = RevitHelpers.ParamDisplay(p);
                        o["projectInformation"] = pi;
                        o["projectInformationId"] = doc.ProjectInformation.Id.Value;
                    }
                    return o;
                });

            r.Add("doc_open", C, "Open a Revit file (.rvt/.rfa). activate=true opens it in the UI and makes it active; false opens it in the background.",
                S.Obj(S.P("path", S.Str("Full file path"), true),
                      S.P("activate", S.Bool("Open in UI and activate (default true)")),
                      S.P("detachFromCentral", S.Bool("Background open only: detach and preserve worksets (default false)"))),
                (c, a) =>
                {
                    var path = Args.ReqStr(a, "path");
                    if (Args.Bool(a, "activate", true))
                    {
                        var ui = c.UiApp.OpenAndActivateDocument(path);
                        return ToolUtil.DocBrief(ui.Document, ui.Document);
                    }
                    Document d;
                    if (Args.Bool(a, "detachFromCentral", false))
                    {
                        var opts = new OpenOptions { DetachFromCentralOption = DetachFromCentralOption.DetachAndPreserveWorksets };
                        d = c.App.OpenDocumentFile(ModelPathUtils.ConvertUserVisiblePathToModelPath(path), opts);
                    }
                    else d = c.App.OpenDocumentFile(path);
                    return ToolUtil.DocBrief(d, c.UiDoc?.Document);
                }, ToolMode.Manual);

            r.Add("doc_close", C, "Close an open (non-active) document by title.",
                S.Obj(S.P("title", S.Str("Document title"), true), S.P("save", S.Bool("Save before closing (default false)"))),
                (c, a) =>
                {
                    var title = Args.ReqStr(a, "title");
                    var d = c.App.Documents.Cast<Document>().FirstOrDefault(x => string.Equals(x.Title, title, System.StringComparison.OrdinalIgnoreCase))
                            ?? throw new McpToolException($"No open document titled '{title}'.");
                    if (c.UiDoc != null && d.Equals(c.UiDoc.Document))
                        throw new McpToolException("The active document cannot be closed through the API. Activate another document first.");
                    var ok = d.Close(Args.Bool(a, "save", false));
                    return new JsonObject { ["closed"] = ok };
                }, ToolMode.Manual, destructive: true);

            r.Add("doc_save", C, "Save the document. If 'path' is given, Save As to that path.",
                S.Obj(S.P("path", S.Str("Optional Save As path")),
                      S.P("overwrite", S.Bool("Overwrite existing file for Save As (default false)")),
                      S.P("compact", S.Bool("Compact file (default false)"))),
                (c, a) =>
                {
                    var doc = c.Doc;
                    var path = Args.Str(a, "path");
                    if (string.IsNullOrWhiteSpace(path))
                    {
                        if (string.IsNullOrEmpty(doc.PathName)) throw new McpToolException("Document has never been saved - provide 'path'.");
                        doc.Save(new SaveOptions { Compact = Args.Bool(a, "compact", false) });
                    }
                    else
                    {
                        var opt = new SaveAsOptions { OverwriteExistingFile = Args.Bool(a, "overwrite", false), Compact = Args.Bool(a, "compact", false) };
                        doc.SaveAs(path, opt);
                    }
                    return new JsonObject { ["saved"] = true, ["path"] = doc.PathName };
                }, ToolMode.Manual);

            r.Add("doc_sync_with_central", C, "Synchronize a workshared document with central.",
                S.Obj(S.P("comment", S.Str("Sync comment")),
                      S.P("relinquishAll", S.Bool("Relinquish all borrowed elements and worksets (default true)")),
                      S.P("compact", S.Bool("Compact central (default false)"))),
                (c, a) =>
                {
                    var doc = c.Doc;
                    if (!doc.IsWorkshared) throw new McpToolException("Document is not workshared.");
                    var s = new SynchronizeWithCentralOptions
                    {
                        Comment = Args.Str(a, "comment", "Synchronized by Revit MCP"),
                        Compact = Args.Bool(a, "compact", false),
                        SaveLocalBefore = true,
                        SaveLocalAfter = true
                    };
                    s.SetRelinquishOptions(new RelinquishOptions(Args.Bool(a, "relinquishAll", true)));
                    doc.SynchronizeWithCentral(new TransactWithCentralOptions(), s);
                    return new JsonObject { ["synchronized"] = true };
                }, ToolMode.Manual);

            r.Add("doc_warnings", C, "List model warnings (Review Warnings) with the failing element ids, grouped by type.",
                S.Obj(S.P("limit", S.Int("Max warnings to list (default 200)")), S.P("contains", S.Str("Only warnings whose text contains this"))),
                (c, a) =>
                {
                    var all = c.Doc.GetWarnings();
                    var filter = Args.Str(a, "contains");
                    var list = all.Where(w => filter == null || (w.GetDescriptionText() ?? "").IndexOf(filter, System.StringComparison.OrdinalIgnoreCase) >= 0).ToList();
                    var arr = new JsonArray();
                    foreach (var w in list.Take(Args.Int(a, "limit", 200)))
                        arr.Add(new JsonObject
                        {
                            ["description"] = w.GetDescriptionText(),
                            ["severity"] = w.GetSeverity().ToString(),
                            ["elementIds"] = J.Ids(w.GetFailingElements()),
                            ["additionalElementIds"] = J.Ids(w.GetAdditionalElements())
                        });
                    var byText = new JsonObject();
                    foreach (var g in list.GroupBy(w => w.GetDescriptionText()).OrderByDescending(g => g.Count())) byText[g.Key ?? "(none)"] = g.Count();
                    return new JsonObject { ["total"] = all.Count, ["matched"] = list.Count, ["byType"] = byText, ["warnings"] = arr };
                });

            r.Add("selection_get", C, "Get the elements currently selected in the Revit UI (active document).",
                S.Obj(S.P("details", S.Bool("Include full details and parameters (default false)"))),
                (c, a) =>
                {
                    var ui = c.RequireActiveUiDoc();
                    var details = Args.Bool(a, "details", false);
                    var arr = new JsonArray();
                    foreach (var id in ui.Selection.GetElementIds())
                    {
                        var e = ui.Document.GetElement(id);
                        if (e != null) arr.Add(details ? RevitHelpers.Detail(e, true, false) : RevitHelpers.Summary(e));
                    }
                    return new JsonObject { ["count"] = arr.Count, ["elements"] = arr };
                });

            r.Add("selection_set", C, "Select elements in the Revit UI (replaces the current selection). Optionally zoom to them.",
                S.Obj(S.P("ids", S.Ids("Elements to select; empty array clears the selection"), true),
                      S.P("zoom", S.Bool("Zoom the active view to the elements (default false)"))),
                (c, a) =>
                {
                    var ui = c.RequireActiveUiDoc();
                    var ids = Args.Ids(a, "ids");
                    ui.Selection.SetElementIds(ids);
                    if (ids.Count > 0 && Args.Bool(a, "zoom", false)) ui.ShowElements(ids);
                    return new JsonObject { ["selected"] = ids.Count };
                });
        }
    }
}
