using System.Security.Cryptography;
using System.Text.Json;
using Autodesk.Revit.DB;

namespace RevitMcp;

/// <summary>File log + audit trail in %LOCALAPPDATA%\RevitMcp\bridge.log (never logs secrets or parameter values).</summary>
internal static class Log
{
    static readonly object Gate = new();
    public static readonly string Dir = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RevitMcp");
    public static readonly string FilePath = System.IO.Path.Combine(Dir, "bridge.log");

    public static void Write(string message)
    {
        try
        {
            lock (Gate)
            {
                System.IO.Directory.CreateDirectory(Dir);
                var info = new System.IO.FileInfo(FilePath);
                if (info.Exists && info.Length > 5 * 1024 * 1024)
                    System.IO.File.Move(FilePath, FilePath + ".1", overwrite: true);
                System.IO.File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {message}{Environment.NewLine}");
            }
        }
        catch { /* logging must never break Revit */ }
    }
}

/// <summary>Port/token configuration shared with the Python MCP server.</summary>
internal static class Config
{
    public const string Version = "0.5.0";

    public static int Port =>
        int.TryParse(Environment.GetEnvironmentVariable("REVIT_MCP_PORT"), out var p) && p is > 1024 and < 65536 ? p : 18765;

    /// <summary>Start the bridge automatically when Revit starts (default). Set REVIT_MCP_AUTOSTART=0 to start it from the ribbon only.</summary>
    public static bool AutoStart => Environment.GetEnvironmentVariable("REVIT_MCP_AUTOSTART")?.Trim() != "0";

    /// <summary>Env var REVIT_MCP_TOKEN, else %LOCALAPPDATA%\RevitMcp\token.txt (auto-generated on first run).</summary>
    public static string LoadOrCreateToken()
    {
        var env = Environment.GetEnvironmentVariable("REVIT_MCP_TOKEN");
        if (!string.IsNullOrWhiteSpace(env) && env.Trim().Length >= 24) return env.Trim();
        var file = System.IO.Path.Combine(Log.Dir, "token.txt");
        if (System.IO.File.Exists(file))
        {
            var t = System.IO.File.ReadAllText(file).Trim();
            if (t.Length >= 24) return t;
        }
        System.IO.Directory.CreateDirectory(Log.Dir);
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        System.IO.File.WriteAllText(file, token);
        Log.Write("Generated new token file " + file);
        return token;
    }
}

/// <summary>Strict JSON argument readers. Missing required values raise ArgumentException with the key name.</summary>
internal static class J
{
    public static bool Has(JsonElement j, string k) => j.TryGetProperty(k, out var x) && x.ValueKind != JsonValueKind.Null;
    public static string S(JsonElement j, string k, string d = "") =>
        j.TryGetProperty(k, out var x) && x.ValueKind == JsonValueKind.String ? x.GetString() ?? d : d;
    public static bool B(JsonElement j, string k) => j.TryGetProperty(k, out var x) && x.ValueKind == JsonValueKind.True;
    public static long L(JsonElement j, string k, long d = 0) =>
        j.TryGetProperty(k, out var x) && x.ValueKind == JsonValueKind.Number && x.TryGetInt64(out var v) ? v : d;
    public static long ReqL(JsonElement j, string k) =>
        j.TryGetProperty(k, out var x) && x.ValueKind == JsonValueKind.Number && x.TryGetInt64(out var v)
            ? v : throw new ArgumentException($"'{k}' (integer) is required");
    public static double D(JsonElement j, string k, double d = 0) =>
        j.TryGetProperty(k, out var x) && x.ValueKind == JsonValueKind.Number && x.TryGetDouble(out var v) && double.IsFinite(v) ? v : d;
    public static double ReqD(JsonElement j, string k) =>
        j.TryGetProperty(k, out var x) && x.ValueKind == JsonValueKind.Number && x.TryGetDouble(out var v) && double.IsFinite(v)
            ? v : throw new ArgumentException($"'{k}' (number) is required");
    public static int Clamp(JsonElement j, string k, int d, int min, int max) => (int)Math.Clamp(L(j, k, d), min, max);
    public static ElementId Id(JsonElement j, string k) => new(ReqL(j, k));

    public static ElementId[] Ids(JsonElement j, string k, int max)
    {
        if (!j.TryGetProperty(k, out var a) || a.ValueKind != JsonValueKind.Array) throw new ArgumentException($"'{k}' (array of integers) is required");
        var ids = a.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.Number && x.TryGetInt64(out var v)
            ? new ElementId(v) : throw new ArgumentException($"'{k}' must contain integers")).Distinct().ToArray();
        if (ids.Length == 0 || ids.Length > max) throw new ArgumentException($"'{k}' must contain 1-{max} ids");
        return ids;
    }

    public static XYZ P(JsonElement j, string k)
    {
        if (!j.TryGetProperty(k, out var p) || p.ValueKind != JsonValueKind.Object) throw new ArgumentException($"'{k}' {{x,y,z}} is required");
        return new XYZ(ReqD(p, "x"), ReqD(p, "y"), ReqD(p, "z"));
    }
}
