using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Autodesk.Revit.UI;
using System.Threading;

namespace RevitMcp;

/// <summary>Runs queued requests on the Revit API thread. Single dispatch table for all 24 tools.</summary>
public sealed class RequestHandler(ConcurrentQueue<WorkItem> queue) : IExternalEventHandler
{
    const int MaxPerTick = 25;
    static long handled, failed;
    internal static long Handled => Interlocked.Read(ref handled);
    internal static long Failed => Interlocked.Read(ref failed);
    internal Action? Raise { get; set; }

    // Tools that do not need an open document.
    static readonly Dictionary<string, Func<UIApplication, JsonElement, object>> NoDoc = new(StringComparer.Ordinal)
    {
        ["ping"] = (ui, _) => new { ok = true, revit = ui.Application.VersionNumber, build = ui.Application.VersionBuild, bridge = Config.Version, document = ui.ActiveUIDocument?.Document.Title },
        ["api_catalog"] = (_, j) => ReadOps.ApiCatalog(j),
        ["api_methods"] = (_, j) => SafeApi.Methods(j),
    };

    static readonly Dictionary<string, Func<UIApplication, JsonElement, object>> Read = new(StringComparer.Ordinal)
    {
        ["document_info"] = (ui, _) => ReadOps.DocumentInfo(ui, R.Doc(ui)),
        ["list_elements"] = (ui, j) => ReadOps.ListElements(R.Doc(ui), j),
        ["get_element"] = (ui, j) => ReadOps.GetElement(R.Doc(ui), j),
        ["geometry_info"] = (ui, j) => ReadOps.Geometry(R.Doc(ui), j),
        ["list_mep"] = (ui, j) => ReadOps.ListMep(R.Doc(ui), j),
        ["mep_connectors"] = (ui, j) => ReadOps.MepConnectors(R.Doc(ui), j),
        ["api_invoke"] = (ui, j) => SafeApi.Invoke(R.Doc(ui), j),
        ["aahk_check"] = (ui, j) => AahkChecks.Run(R.Doc(ui), j),
        ["model_check"] = (ui, j) => RuleEngine.Run(R.Doc(ui), j),
    };

    public string GetName() => "Revit MCP Bridge";

    public void Execute(UIApplication ui)
    {
        int n = 0;
        while (n < MaxPerTick && queue.TryDequeue(out var item))
        {
            if (!item.TryStart()) continue; // timed out / stopped before it started: never execute late
            n++;
            var sw = Stopwatch.StartNew();
            try
            {
                item.Completion.TrySetResult(Dispatch(ui, item.Op, item.Request));
                Interlocked.Increment(ref handled);
                Log.Write($"OK    {item.Op} {sw.ElapsedMilliseconds}ms");
            }
            catch (Exception e)
            {
                var inner = e is TargetInvocationException { InnerException: not null } t ? t.InnerException! : e;
                item.Completion.TrySetResult(new { error = inner.Message, type = inner.GetType().Name, executed = false });
                Interlocked.Increment(ref handled);
                Interlocked.Increment(ref failed);
                Log.Write($"ERROR {item.Op} {sw.ElapsedMilliseconds}ms {inner.GetType().Name}: {inner.Message}");
            }
        }
        if (!queue.IsEmpty) Raise?.Invoke();
    }

    static object Dispatch(UIApplication ui, string op, JsonElement j)
    {
        if (NoDoc.TryGetValue(op, out var f)) return f(ui, j);
        if (Read.TryGetValue(op, out var r)) return r(ui, j);
        if (op == "batch") return WriteOps.Batch(R.Doc(ui), j);
        if (WriteOps.Ops.ContainsKey(op)) return WriteOps.Single(R.Doc(ui), op, j);
        throw new ArgumentException($"Unknown operation '{op}'");
    }
}
