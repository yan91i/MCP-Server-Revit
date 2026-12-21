using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace RevitMcp.Core
{
    /// <summary>Error that is reported back to the MCP client as a tool error (isError = true).</summary>
    public sealed class McpToolException : Exception
    {
        public McpToolException(string message) : base(message) { }
        public McpToolException(string message, Exception inner) : base(message, inner) { }
    }

    public sealed class McpSettings
    {
        public const int CurrentVersion = 2;

        public int SettingsVersion { get; set; } = CurrentVersion;
        /// <summary>First port to try. If busy (e.g. a second Revit session) the next ports are tried.</summary>
        public int Port { get; set; } = 8765;
        public int PortSearchRange { get; set; } = 10;
        public bool AutoStart { get; set; } = true;
        /// <summary>Generic Revit API reflection tools (sandboxed to RevitAPI/RevitAPIUI types).</summary>
        public bool EnableReflectionApi { get; set; } = true;
        /// <summary>csharp_execute: full C# - equivalent to running arbitrary code. Off by default.</summary>
        public bool EnableCSharpScript { get; set; } = false;
        /// <summary>Optional. When set, clients must send "Authorization: Bearer &lt;token&gt;".</summary>
        public string AuthToken { get; set; } = "";
        /// <summary>Browser origins allowed to call the server. Requests with any other Origin header are rejected.</summary>
        public List<string> AllowedOrigins { get; set; } = new List<string>();
        public int DefaultLimit { get; set; } = 200;
        public int TimeoutSeconds { get; set; } = 120;
        public int MaxResultKB { get; set; } = 256;
        public int MaxRequestMB { get; set; } = 10;
        public int HandleCapacity { get; set; } = 5000;
        /// <summary>Delete Revit warnings raised inside MCP transactions (they are still reported to the client).</summary>
        public bool SwallowWarnings { get; set; } = true;

        public static string Folder =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RevitMcp");
        public static string FilePath => Path.Combine(Folder, "settings.json");

        private static readonly JsonSerializerOptions JsonOpts = new JsonSerializerOptions
        {
            TypeInfoResolver = new DefaultJsonTypeInfoResolver(), // see J.Opts
            WriteIndented = true, PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true
        };

        public static McpSettings Load()
        {
            try
            {
                Directory.CreateDirectory(Folder);
                McpSettings s;
                if (File.Exists(FilePath))
                {
                    s = JsonSerializer.Deserialize<McpSettings>(File.ReadAllText(FilePath), JsonOpts) ?? new McpSettings();
                    if (s.SettingsVersion < CurrentVersion)
                    {
                        // v1.0 -> v1.1 migration: scripting is no longer enabled by default.
                        s.EnableCSharpScript = false;
                        if (s.TimeoutSeconds > 120) s.TimeoutSeconds = 120;
                        s.SettingsVersion = CurrentVersion;
                        s.Save();
                        Logger.Info("settings.json migrated to version " + CurrentVersion);
                    }
                }
                else
                {
                    s = new McpSettings();
                    s.Save();
                }
                if (s.AllowedOrigins == null) s.AllowedOrigins = new List<string>();
                return s;
            }
            catch (Exception ex)
            {
                Logger.Error("Failed to load settings, using defaults", ex);
                return new McpSettings();
            }
        }

        public void Save()
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, JsonOpts));
        }
    }

    public static class Logger
    {
        private static readonly object Lock = new object();
        public static string LogPath => Path.Combine(McpSettings.Folder, "revit-mcp.log");

        public static void Info(string msg) => Write("INFO ", msg);
        public static void Error(string msg, Exception ex = null) => Write("ERROR", ex == null ? msg : msg + " :: " + ex);

        private static void Write(string level, string msg)
        {
            try
            {
                lock (Lock)
                {
                    Directory.CreateDirectory(McpSettings.Folder);
                    var fi = new FileInfo(LogPath);
                    if (fi.Exists && fi.Length > 5 * 1024 * 1024) fi.Delete();
                    File.AppendAllText(LogPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {level} {msg}{Environment.NewLine}");
                }
            }
            catch { /* never throw from logging */ }
        }
    }
}
