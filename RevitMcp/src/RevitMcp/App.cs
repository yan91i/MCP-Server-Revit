using System;
using System.Collections.Generic;
using System.Reflection;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using RevitMcp.Commands;
using RevitMcp.Core;
using RevitMcp.Mcp;
using RevitMcp.UI;

namespace RevitMcp
{
    public sealed class App : IExternalApplication
    {
        public static App Instance { get; private set; }
        public McpSettings Settings { get; private set; }
        public RevitDispatcher Dispatcher { get; private set; }
        public ToolRegistry Registry { get; private set; }
        public McpHttpServer Server { get; private set; }
        public HandleStore Handles { get; private set; }
        /// <summary>Problems during startup (shown in the Tools window).</summary>
        public List<string> StartupErrors { get; } = new List<string>();
        public string LastServerError { get; private set; }

        private PushButton _toggleButton;

        public bool IsServerRunning => Server != null && Server.IsRunning;

        public Result OnStartup(UIControlledApplication application)
        {
            Instance = this;

            // 1. Ribbon first, so the buttons are always there even if something else fails.
            try { CreateRibbon(application); }
            catch (Exception ex) { Fail("Ribbon could not be created", ex); }

            // 2. Settings / handles
            Settings = McpSettings.Load();
            Handles = new HandleStore(Settings.HandleCapacity);

            // 3. Dispatcher (ExternalEvent must be created in API context = here)
            try
            {
                Dispatcher = new RevitDispatcher();
                Dispatcher.Initialize();
                application.Idling += OnIdling;
            }
            catch (Exception ex) { Fail("Revit dispatcher could not be created", ex); Dispatcher = null; }

            // 4. Tools (never throws - failing modules are skipped and reported)
            Registry = ToolRegistry.CreateDefault(Settings, StartupErrors);

            try { application.ControlledApplication.DocumentClosing += (s, e) => Tools.ScriptTools.OnDocumentClosing(e.Document); }
            catch (Exception ex) { Logger.Error("DocumentClosing subscription failed", ex); }

            // 5. Server
            if (Settings.AutoStart) TryStartServer();
            UpdateToggleButton();
            return Result.Succeeded;
        }

        public Result OnShutdown(UIControlledApplication application)
        {
            try { application.Idling -= OnIdling; } catch { }
            StopServer();
            return Result.Succeeded;
        }

        /// <summary>Keeps Revit's idle loop running while MCP work is queued, so ExternalEvents fire without user input.</summary>
        private void OnIdling(object sender, IdlingEventArgs e)
        {
            if (Dispatcher != null && Dispatcher.HasPending) e.SetRaiseWithoutDelay();
        }

        private void Fail(string what, Exception ex)
        {
            var msg = $"{what}: {ToolExecutor.Unwrap(ex).Message}";
            StartupErrors.Add(msg);
            Logger.Error(msg, ex);
        }

        public bool TryStartServer()
        {
            if (IsServerRunning) return true;
            LastServerError = null;
            if (Dispatcher == null) { LastServerError = "Dispatcher not available (see startup errors)."; UpdateToggleButton(); return false; }
            try
            {
                var server = new McpHttpServer(Settings, Registry, Dispatcher, Handles);
                server.Start();
                Server = server;
                return true;
            }
            catch (Exception ex)
            {
                LastServerError = ToolExecutor.Unwrap(ex).Message;
                Logger.Error("MCP server failed to start", ex);
                return false;
            }
            finally { UpdateToggleButton(); }
        }

        public void StopServer()
        {
            try { Server?.Stop(); } catch (Exception ex) { Logger.Error("Stop failed", ex); }
            Server = null;
            UpdateToggleButton();
        }

        /// <summary>Returns true if the server is running after the toggle.</summary>
        public bool ToggleServer()
        {
            if (IsServerRunning) { StopServer(); return false; }
            return TryStartServer();
        }

        public string StatusLine()
        {
            if (IsServerRunning) return $"RUNNING  {Server.Url}";
            return LastServerError != null ? $"STOPPED  (last error: {LastServerError})" : "STOPPED";
        }

        // ---------------- Ribbon (Add-Ins tab) ----------------

        private void CreateRibbon(UIControlledApplication app)
        {
            // CreateRibbonPanel(name) without a tab name places the panel on the standard "Add-Ins" tab.
            var panel = app.CreateRibbonPanel("Revit MCP");
            var path = Assembly.GetExecutingAssembly().Location;
            var availability = typeof(AlwaysAvailable).FullName;

            var toggle = new PushButtonData("RevitMcp_ToggleServer", "MCP Server\nOFF", path, typeof(ToggleServerCommand).FullName)
            {
                AvailabilityClassName = availability,
                ToolTip = "Start / stop the Revit MCP server.",
                LongDescription = "Click to switch the MCP server on or off. The endpoint is http://localhost:<port>/mcp. " +
                                  "Settings: %AppData%\\RevitMcp\\settings.json",
                LargeImage = RibbonIcons.Power(false, 32),
                Image = RibbonIcons.Power(false, 16)
            };
            _toggleButton = panel.AddItem(toggle) as PushButton;

            var tools = new PushButtonData("RevitMcp_ShowTools", "MCP\nTools", path, typeof(ShowToolsCommand).FullName)
            {
                AvailabilityClassName = availability,
                ToolTip = "Show all MCP tools exposed by this server (name, category, mode, description, input schema).",
                LargeImage = RibbonIcons.ToolList(32),
                Image = RibbonIcons.ToolList(16)
            };
            panel.AddItem(tools);
        }

        public void UpdateToggleButton()
        {
            if (_toggleButton == null) return;
            try
            {
                bool on = IsServerRunning;
                _toggleButton.ItemText = on ? "MCP Server\nON" : "MCP Server\nOFF";
                _toggleButton.LargeImage = RibbonIcons.Power(on, 32);
                _toggleButton.Image = RibbonIcons.Power(on, 16);
                _toggleButton.ToolTip = on
                    ? $"MCP server is RUNNING at {Server.Url}. Click to stop."
                    : "MCP server is STOPPED. Click to start." + (LastServerError != null ? " Last error: " + LastServerError : "");
            }
            catch (Exception ex) { Logger.Error("Updating ribbon button failed", ex); }
        }
    }
}
