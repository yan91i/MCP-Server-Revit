using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using Autodesk.Revit.UI;

namespace RevitMcp;

public sealed class WorkItem
{
    int state; // 0 queued, 1 running, 2 cancelled
    public WorkItem(JsonElement request)
    {
        Request = request;
        Op = request.TryGetProperty("op", out var o) && o.ValueKind == JsonValueKind.String ? o.GetString() ?? "" : "";
    }
    public JsonElement Request { get; }
    public string Op { get; }
    public TaskCompletionSource<object> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public bool TryStart() => Interlocked.CompareExchange(ref state, 1, 0) == 0;
    public bool TryCancel() => Interlocked.CompareExchange(ref state, 2, 0) == 0;
}

/// <summary>
/// Revit application entry point. Owns the ExternalEvent (created once) and the HTTP listener,
/// which can be started and stopped at any time from the ribbon.
/// </summary>
public sealed class BridgeApp : IExternalApplication
{
    const int MaxBody = 1024 * 1024, MaxQueue = 100;
    static readonly JsonSerializerOptions JsonOut = new() { NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals };

    internal static BridgeApp? Instance { get; private set; }

    readonly ConcurrentQueue<WorkItem> queue = new();
    readonly object gate = new();
    HttpListener? listener;
    CancellationTokenSource? cts;
    ExternalEvent? evt;
    byte[] tokenBytes = Array.Empty<byte>();
    PushButton? toggleButton;

    internal bool IsRunning { get { lock (gate) return listener?.IsListening == true; } }
    internal string Url => $"http://localhost:{Config.Port}/";
    internal string? LastError { get; private set; }
    internal DateTime? StartedAt { get; private set; }

    public Result OnStartup(UIControlledApplication app)
    {
        Instance = this;
        try
        {
            tokenBytes = Encoding.UTF8.GetBytes(Config.LoadOrCreateToken());
            var handler = new RequestHandler(queue);
            evt = ExternalEvent.Create(handler); // must be created in a valid API context (here, or in a command)
            handler.Raise = () => evt?.Raise();
        }
        catch (Exception e) { LastError = e.Message; Log.Write("INIT FAILED: " + e); }

        try { toggleButton = Ribbon.Create(app); }
        catch (Exception e) { Log.Write("Ribbon creation failed: " + e); }

        if (Config.AutoStart) Start();
        else Log.Write("Auto-start disabled (REVIT_MCP_AUTOSTART=0); use the ribbon button to start.");
        UpdateButton();
        return Result.Succeeded;
    }

    /// <summary>Starts the HTTP listener. Returns false and sets LastError on failure.</summary>
    internal bool Start()
    {
        lock (gate)
        {
            if (listener?.IsListening == true) return true;
            if (evt == null || tokenBytes.Length == 0) { LastError ??= "Add-in did not initialise (see bridge.log)"; return false; }
            try
            {
                // "localhost" does not require an admin URL ACL, unlike 127.0.0.1 / + / *. HTTP.sys only listens on loopback.
                var l = new HttpListener();
                l.Prefixes.Add(Url);
                l.Start();
                listener = l;
                cts = new CancellationTokenSource();
                var token = cts.Token;
                _ = Task.Run(() => Listen(l, token));
                LastError = null;
                StartedAt = DateTime.Now;
                Log.Write($"Bridge started on {Url} (v{Config.Version})");
            }
            catch (Exception e)
            {
                LastError = e is HttpListenerException { ErrorCode: 32 or 183 }
                    ? $"Port {Config.Port} is already in use (another Revit session?). Set REVIT_MCP_PORT to use a different port."
                    : e.Message;
                Log.Write("START FAILED: " + e);
                listener = null;
            }
        }
        UpdateButton();
        return IsRunning;
    }

    /// <summary>Stops listening. Requests still queued are answered with "not executed".</summary>
    internal void Stop()
    {
        lock (gate)
        {
            if (listener == null) return;
            cts?.Cancel();
            while (queue.TryDequeue(out var item))
                if (item.TryCancel()) item.Completion.TrySetResult(new { error = "MCP server was stopped in Revit", executed = false });
            try { listener.Stop(); listener.Close(); } catch { }
            listener = null;
            StartedAt = null;
            Log.Write("Bridge stopped");
        }
        UpdateButton();
    }

    void UpdateButton()
    {
        if (toggleButton == null) return;
        bool on = IsRunning;
        toggleButton.ItemText = on ? "MCP Server\nON" : "MCP Server\nOFF";
        toggleButton.ToolTip = on
            ? $"MCP server is running on {Url}.\nClick to stop it (AI clients will lose access to Revit)."
            : $"MCP server is stopped.\nClick to start it on {Url}." + (LastError != null ? $"\n\nLast error: {LastError}" : "");
        toggleButton.LargeImage = Icons.Get(on ? "server_on_32" : "server_off_32");
        toggleButton.Image = Icons.Get(on ? "server_on_16" : "server_off_16");
    }

    async Task Listen(HttpListener l, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && l.IsListening)
        {
            HttpListenerContext ctx;
            try { ctx = await l.GetContextAsync(); }
            catch { break; }
            _ = Task.Run(() => Process(ctx, ct));
        }
    }

    async Task Respond(HttpListenerContext ctx, int status, object body)
    {
        byte[] bytes;
        try { bytes = JsonSerializer.SerializeToUtf8Bytes(body, JsonOut); }
        catch (Exception e) { status = 500; bytes = JsonSerializer.SerializeToUtf8Bytes(new { error = "Serialization failed: " + e.Message }); }
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = "application/json; charset=utf-8";
        ctx.Response.Headers["Cache-Control"] = "no-store";
        ctx.Response.ContentLength64 = bytes.Length;
        await ctx.Response.OutputStream.WriteAsync(bytes);
    }

    async Task Process(HttpListenerContext ctx, CancellationToken ct)
    {
        try
        {
            if (ctx.Request.HttpMethod != "POST" || ctx.Request.Url?.AbsolutePath != "/execute")
            { await Respond(ctx, 404, new { error = "Not found" }); return; }
            var supplied = Encoding.UTF8.GetBytes(ctx.Request.Headers["X-Revit-MCP-Token"] ?? "");
            if (supplied.Length != tokenBytes.Length || !System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(supplied, tokenBytes))
            { await Respond(ctx, 401, new { error = "Invalid token" }); return; }
            if (ctx.Request.ContentLength64 > MaxBody) { await Respond(ctx, 413, new { error = "Request too large" }); return; }
            if (queue.Count >= MaxQueue) { await Respond(ctx, 503, new { error = "Revit bridge queue is full; retry later" }); return; }

            using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
            var text = await reader.ReadToEndAsync(ct);
            if (text.Length > MaxBody) { await Respond(ctx, 413, new { error = "Request too large" }); return; }
            JsonElement root;
            try { using var doc = JsonDocument.Parse(text); root = doc.RootElement.Clone(); }
            catch (JsonException e) { await Respond(ctx, 400, new { error = "Invalid JSON: " + e.Message }); return; }

            int timeout = Math.Clamp(int.TryParse(ctx.Request.Headers["X-Revit-MCP-Timeout"], out var t) ? t : 60, 5, 600);
            var item = new WorkItem(root);
            queue.Enqueue(item);
            var raised = evt?.Raise();
            if (raised is not (ExternalEventRequest.Accepted or ExternalEventRequest.Pending) && item.TryCancel())
            { await Respond(ctx, 503, new { error = $"Revit is not accepting external requests ({raised})", executed = false }); return; }

            var finished = await Task.WhenAny(item.Completion.Task, Task.Delay(TimeSpan.FromSeconds(timeout), ct));
            if (finished == item.Completion.Task) { await Respond(ctx, 200, await item.Completion.Task); return; }
            if (item.TryCancel())
                await Respond(ctx, 504, new { error = "Timed out waiting for Revit (busy, modal dialog or edit mode). The request was NOT executed.", executed = false });
            else
                await Respond(ctx, 504, new { error = "Timed out while Revit was executing. It may still complete: inspect the model before retrying.", executed = (bool?)null });
        }
        catch (Exception e)
        {
            Log.Write("HTTP error: " + e.Message);
            try { await Respond(ctx, 500, new { error = e.Message }); } catch { }
        }
        finally { try { ctx.Response.Close(); } catch { } }
    }

    public Result OnShutdown(UIControlledApplication app)
    {
        Stop();
        evt?.Dispose();
        Instance = null;
        return Result.Succeeded;
    }
}
